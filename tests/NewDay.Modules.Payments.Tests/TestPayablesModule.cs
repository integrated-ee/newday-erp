using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Modules.Payments.Tests;

// A stand-in for the purchases module (#66) while it is built: vendors and vendor bills posted to the
// payables account 2100, plugged into payments exactly as purchases will be, through the public payments
// API only: the PaymentSlots.Parties slot answers for vendors, and a contributor on the bill command opens
// the bill's open item with OpenItems.Open. Spec "Model": vendors work the same way as customers.

/// <summary>Creates a test vendor.</summary>
[ContractName("test-payables.create-vendor")]
public sealed record CreateTestVendor(Guid CommandId, Guid VendorId, string Name) : Command(CommandId);

/// <summary>Posts a vendor bill: purchases 4000 debit, payables 2100 credit naming the vendor, at the rate of the posting date.</summary>
[ContractName("test-payables.post-bill")]
public sealed record PostTestBill(
    Guid CommandId,
    Guid VendorId,
    string No,
    DateOnly PostingDate,
    decimal Amount,
    string? Currency = null,
    string? Reference = null) : Command(CommandId);

[ContractName("test-payables.vendor-created")]
public sealed record TestVendorCreated(Guid VendorId, string Name) : Event;

[ContractName("test-payables.bill-posted")]
public sealed record TestBillPosted(
    string No,
    Guid VendorId,
    string VendorName,
    DateOnly PostingDate,
    string Currency,
    decimal ExchangeRate,
    decimal Amount,
    decimal AmountAccounting,
    string? Reference) : Event;

public sealed record TestVendorState(Guid VendorId, string Name);

public sealed record TestBillState(TestBillPosted Bill);

public sealed class TestPayablesModule : IModule
{
    public const string PurchasesAccount = "4000";
    public const string PayablesAccount = "2100";
    public const string BillKind = "test-bill";
    public const int TermsDays = 30;

    public string Name => "test-payables";

    public static StreamId Vendor(CompanyId company, Guid vendorId) => StreamId.For("test-payables.vendor", company.Value.ToString("D") + ":" + vendorId.ToString("D"));

    public static StreamId Bill(CompanyId company, string no) => StreamId.For("test-payables.bill", company.Value.ToString("D") + ":" + Uri.EscapeDataString(no));

    public void Register(IModuleBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder
            .Event<TestVendorCreated>()
            .Event<TestBillPosted>()
            .Projection<TestVendorState>("test-payables.vendor", (state, e) => e is TestVendorCreated c ? new TestVendorState(c.VendorId, c.Name) : state)
            .Projection<TestBillState>("test-payables.bill", (state, e) => e is TestBillPosted b ? new TestBillState(b) : state)
            .Handle<CreateTestVendor>(CreateVendor)
            .Handle<PostTestBill>(PostBill)
            .Contribute(new BillOpenItem())
            .Provide(PaymentSlots.Parties, new VendorParties());
    }

    private static Decision CreateVendor(CreateTestVendor c, IReadContext reads) =>
        reads.Get<TestVendorState>(Vendor(reads.Context.Company, c.VendorId)) is not null
            ? Decision.Refuse(new TypedError("test-payables.vendor-exists", "The vendor exists.", "vendorId"))
            : Decision.Emit(Vendor(reads.Context.Company, c.VendorId), new TestVendorCreated(c.VendorId, c.Name));

    private static Decision PostBill(PostTestBill c, IReadContext reads)
    {
        var company = reads.Context.Company;
        var vendor = reads.Get<TestVendorState>(Vendor(company, c.VendorId));
        if (vendor is null)
        {
            return Decision.Refuse(new TypedError("test-payables.vendor-not-found", "No such vendor.", "vendorId"));
        }

        var companyState = reads.Get<CompanyState>(FinanceStreams.Company(company))
            ?? throw new InvalidOperationException("Test setup: the company must exist.");
        var currency = ExchangeRates.Lookup(company, c.Currency, c.PostingDate, "currency", reads);
        if (!currency.Found)
        {
            return Decision.Refuse(currency.Error!);
        }

        var accounting = companyState.AccountingCurrency();
        var amountAccounting = decimal.Round(c.Amount * currency.Rate, accounting.Decimals, MidpointRounding.AwayFromZero);
        var foreign = !currency.IsBaseCurrency;
        var party = PaymentStreams.Vendor(c.VendorId);
        var entry = new JournalEntryBuilder(c.PostingDate, accounting)
            .DocumentNo(c.No)
            .Debit(PurchasesAccount, amountAccounting, sourceAmount: foreign ? new Money(c.Amount, currency.Currency) : null)
            .Credit(PayablesAccount, amountAccounting, sourceAmount: foreign ? new Money(-c.Amount, currency.Currency) : null, party: party)
            .Build();
        return Decision
            .Emit(Bill(company, c.No), new TestBillPosted(c.No, c.VendorId, vendor.Name, c.PostingDate, currency.Currency.Code, currency.Rate, c.Amount, amountAccounting, c.Reference))
            .AndPost(entry);
    }

    /// <summary>Opens the bill's open item in the bill's transaction, as purchases will for purchase invoices.</summary>
    private sealed class BillOpenItem : IContributor<PostTestBill>
    {
        public Contribution Contribute(PostTestBill command, Decision decision, IReadContext reads)
        {
            var bill = decision.Events.Select(e => e.Event).OfType<TestBillPosted>().Single();
            return OpenItems.Open(
                new OpenItemOpened(
                    bill.No,
                    BillKind,
                    OpenItemRole.Invoice,
                    PaymentStreams.Vendor(bill.VendorId),
                    bill.VendorName,
                    PayablesAccount,
                    bill.PostingDate,
                    bill.PostingDate,
                    bill.PostingDate.AddDays(TermsDays),
                    bill.Currency,
                    bill.ExchangeRate,
                    -bill.Amount,
                    -bill.AmountAccounting,
                    bill.Reference),
                reads);
        }
    }

    /// <summary>Answers for vendors this module knows; passes everything else on.</summary>
    private sealed class VendorParties : IChainedProvider<PartyRequest, PartyLookup?>
    {
        public PartyLookup? Provide(PartyRequest request, PartyLookup? previous, IReadContext reads)
        {
            if (request.Party.Kind != PaymentStreams.VendorPartyKind || !Guid.TryParse(request.Party.Id, out var id))
            {
                return previous;
            }

            var vendor = reads.Get<TestVendorState>(Vendor(reads.Context.Company, id));
            return vendor is null ? previous : new PartyLookup(vendor.Name, PayablesAccount, null);
        }
    }
}

/// <summary>A setup pack "TEST" with the Estonian pack's steps but no country and no payment defaults (spec Y63).</summary>
public sealed class TestPackModule : IModule
{
    public const string PackCode = "TEST";

    public string Name => "test-pack";

    public void Register(IModuleBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Provide(SetupPacks.Content, new Pack());
    }

    private sealed class Pack : IChainedProvider<SetupPackRequest, SetupPack?>
    {
        public SetupPack? Provide(SetupPackRequest request, SetupPack? previous, IReadContext reads) =>
            request.PackCode == PackCode
                ? new SetupPack(PackCode, 1, null, Localization.EE.EstonianSetup.Pack.Steps)
                : previous;
    }
}
