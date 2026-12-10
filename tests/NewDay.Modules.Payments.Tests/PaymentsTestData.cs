using System.Globalization;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Localization.EU;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;

namespace NewDay.Modules.Payments.Tests;

/// <summary>
/// Shared givens of the payments scenarios (docs/specs/slice-2/payments.md): company EE (fiscal year 2026,
/// periods open), the Estonian pack applied (which with payments installed also gives the payment setup
/// EE-731 / 3510 / 4510 and series PR and PM), customer C "Acme OÜ" (DOMESTIC, 14 days), customer D, and vendor
/// V on 2100 (from <see cref="PurchasesGiven"/>, the seam to purchases #66). SI-1 is Slice 1's V1 invoice: 434.00 posted 5 Nov 2026.
/// </summary>
public static class PaymentsTestData
{
    public static readonly CompanyId Company = TestContexts.Default.Company;

    public static readonly Guid CustomerC = new("00000000-0000-4000-8000-00000000c0c1");
    public static readonly Guid CustomerD = new("00000000-0000-4000-8000-00000000c0d1");
    public static readonly Guid VendorV = new("00000000-0000-4000-8000-00000000d0e1");

    public const string CustomerName = "Acme OÜ";
    public const string CustomerDName = "Beta AS";
    public const string VendorName = "Tarnija AS";

    public const string Eur = "EUR";
    public const string Usd = "USD";

    public const string Bank = EstonianAccounts.Bank;
    public const string Cash = EstonianAccounts.Cash;
    public const string Receivables = EstonianAccounts.Receivables;
    public const string Payables = PurchasesGiven.PayablesAccount;
    public const string Gains = EstonianAccounts.RealizedExchangeGains;
    public const string Losses = EstonianAccounts.RealizedExchangeLosses;

    public static readonly DateOnly Nov1 = new(2026, 11, 1);
    public static readonly DateOnly Nov3 = new(2026, 11, 3);
    public static readonly DateOnly Nov5 = new(2026, 11, 5);
    public static readonly DateOnly Nov10 = new(2026, 11, 10);
    public static readonly DateOnly Nov11 = new(2026, 11, 11);
    public static readonly DateOnly Nov12 = new(2026, 11, 12);
    public static readonly DateOnly Nov13 = new(2026, 11, 13);
    public static readonly DateOnly Nov19 = new(2026, 11, 19);
    public static readonly DateOnly Nov20 = new(2026, 11, 20);
    public static readonly DateOnly Nov21 = new(2026, 11, 21);
    public static readonly DateOnly Nov30 = new(2026, 11, 30);

    /// <summary>
    /// The modules of a company that sells, buys and gets paid: finance, sales, purchases (<see cref="PurchasesGiven"/>),
    /// payments, the country packs, the test payables module (another module that opens items) and the test pack, in hook order.
    /// </summary>
    public static IModule[] AllModules() =>
        [new FinanceModule(), new SalesModule(), .. PurchasesGiven.Modules(), new PaymentsModule(), new EuLocalizationModule(), new EstonianLocalizationModule(), new TestPayablesModule(), new TestPackModule()];

    public static Guid Id() => Guid.NewGuid();

    public static CreateCompany NewCompany(Guid? commandId = null) =>
        new(commandId ?? Id(), Company.Value, "Demo OÜ", "12345678", Eur, "EE", new DateOnly(2026, 1, 1));

    public static ApplyCountryPack ApplyPack(Guid? commandId = null, string pack = EstonianLocalizationModule.PackCode) => new(commandId ?? Id(), pack);

    public static CreateCustomer NewCustomer(Guid? customerId = null, string name = CustomerName, Guid? commandId = null) =>
        new(commandId ?? Id(), customerId ?? CustomerC, name, EstonianPostingGroups.Domestic, 14, "10000001", "EE100000001", "Tartu mnt 1, Tallinn", VatTreatment: global::NewDay.Modules.Finance.PartyVatTreatment.Domestic);

    /// <summary>Vendor V (unless given), through <see cref="PurchasesGiven"/>.</summary>
    public static Command NewVendor(Guid? vendorId = null, string name = VendorName) => PurchasesGiven.Vendor(vendorId ?? VendorV, name);

    /// <summary>
    /// A purchase invoice of vendor V (unless given) with <paramref name="total"/> on 2100, posted 5 Nov (unless given),
    /// through <see cref="PurchasesGiven"/>. <paramref name="no"/> is the number series PI gives it: PI-1, PI-2, … in posting order.
    /// </summary>
    public static Command PurchaseInvoice(string no, decimal total, DateOnly? postingDate = null, string? currency = null, Guid? vendorId = null) =>
        PurchasesGiven.Invoice(no, vendorId ?? VendorV, total, postingDate ?? Nov5, currency);

    public static SalesLine Line(decimal quantity, decimal unitPrice, string description = "Consulting") =>
        new(description, quantity, unitPrice, EstonianPostingGroups.Services, EstonianTaxCategories.Standard);

    /// <summary>Spec V1 of Slice 1: 3 × 100.00 and 1 × 50.00 at 24 % = 434.00, posted 5 Nov 2026 to customer C (unless given).</summary>
    public static PostSalesInvoice V1Invoice(Guid? customerId = null, Guid? commandId = null) =>
        new(commandId ?? Id(), customerId ?? CustomerC, Nov5, [Line(3m, 100.00m, "Consulting"), Line(1m, 50.00m, "Travel")]);

    /// <summary>1 × 100.00 at 24 % = 124.00 (in <paramref name="currency"/> when given), posted 5 Nov to customer C (unless given).</summary>
    public static PostSalesInvoice Invoice124(Guid? customerId = null, string? currency = null, DateOnly? postingDate = null) =>
        new(Id(), customerId ?? CustomerC, postingDate ?? Nov5, [Line(1m, 100.00m)], Currency: currency);

    public static PostSalesCreditMemo CreditMemo(string invoiceNo, DateOnly postingDate, Guid? commandId = null) => new(commandId ?? Id(), invoiceNo, postingDate);

    public static PaymentApplication Apply(string documentNo, decimal? amount = null) => new(documentNo, amount);

    /// <summary>A payment received from customer C (unless given) into bank 1020 on 10 Nov (unless given).</summary>
    public static RecordReceivedPayment Receive(
        decimal amount,
        DateOnly? postingDate = null,
        string? currency = null,
        string? reference = null,
        Guid? customerId = null,
        string bankAccount = Bank,
        Guid? commandId = null,
        params PaymentApplication[] applications) =>
        new(commandId ?? Id(), customerId ?? CustomerC, postingDate ?? Nov10, bankAccount, amount, currency, reference, applications.Length == 0 ? null : applications);

    /// <summary>A payment received from customer C on 10 Nov applying the given items.</summary>
    public static RecordReceivedPayment ReceiveFor(decimal amount, params PaymentApplication[] applications) => Receive(amount, applications: applications);

    /// <summary>A payment made to vendor V (unless given) from bank 1020 on 10 Nov (unless given).</summary>
    public static RecordMadePayment Pay(
        decimal amount,
        DateOnly? postingDate = null,
        string? currency = null,
        Guid? vendorId = null,
        Guid? commandId = null,
        params PaymentApplication[] applications) =>
        new(commandId ?? Id(), vendorId ?? VendorV, postingDate ?? Nov10, Bank, amount, currency, null, applications.Length == 0 ? null : applications);

    public static ApplyPayment ApplyPaymentTo(string paymentNo, DateOnly postingDate, params PaymentApplication[] applications) =>
        new(Id(), paymentNo, postingDate, applications);

    public static UnapplySettlement Unapply(Guid settlementId, DateOnly postingDate) => new(Id(), settlementId, postingDate);

    public static CreateCurrency CreateUsd() => new(Id(), Usd, "US dollar", 2);

    public static SetExchangeRate UsdRate(DateOnly validFrom, decimal rate) => new(Id(), Usd, validFrom, rate);

    /// <summary>A vendor of the test payables module itself (not of purchases): "some other module that opens items" through <see cref="OpenItems.Open"/>.</summary>
    public static readonly Guid OtherModuleVendor = new("00000000-0000-4000-8000-00000000d0f1");

    public const string OtherModuleVendorName = "Muu Tarnija OÜ";

    public static CreateTestVendor OtherModuleVendorCreated() => new(Id(), OtherModuleVendor, OtherModuleVendorName);

    /// <summary>A document of the other module, posted 5 Nov with <paramref name="amount"/> on 2100 and its item opened with <paramref name="reference"/>.</summary>
    public static PostTestBill OtherModuleBill(string no, decimal amount, string? reference = null) =>
        new(Id(), OtherModuleVendor, no, Nov5, amount, Reference: reference);

    /// <summary>The party of customer C on lines and items.</summary>
    public static PartyRef C => SalesStreams.Party(CustomerC);

    /// <summary>The party of vendor V on lines and items.</summary>
    public static PartyRef V => PurchasesGiven.Party(VendorV);

    /// <summary>Company EE with the Estonian pack applied, no parties.</summary>
    public static Scenario WithPack() => Scenario.For(AllModules()).GivenExecuted(NewCompany(), ApplyPack());

    /// <summary>The pack, customers C and D, vendor V.</summary>
    public static Scenario WithParties() => WithPack().GivenExecuted(NewCustomer(), NewCustomer(CustomerD, CustomerDName), NewVendor());

    /// <summary>The parties and SI-1 (434.00) posted.</summary>
    public static Scenario WithSi1() => WithParties().GivenExecuted(V1Invoice());

    /// <summary>The parties, USD at 0.92 from 1 Nov and the given later rates.</summary>
    public static Scenario WithUsd(params SetExchangeRate[] rates) => WithParties().GivenExecuted([CreateUsd(), UsdRate(Nov1, 0.92m), .. rates]);

    /// <summary>The open item SI-1 as Y1 opens it (reference 13 under EE-731).</summary>
    public static OpenItemOpened Si1Opened(string? reference = "13") =>
        new("SI-1", OpenItemKinds.SalesInvoice, OpenItemRole.Invoice, C, CustomerName, Receivables, Nov5, Nov5, Nov19, Eur, 1m, 434.00m, 434.00m, reference);

    /// <summary>A payment item received from C in EUR.</summary>
    public static OpenItemOpened ReceivedItem(string no, decimal amount, DateOnly postingDate) =>
        new(no, OpenItemKinds.Payment, OpenItemRole.Payment, C, CustomerName, Receivables, postingDate, postingDate, postingDate, Eur, 1m, -amount, -amount, null);

    /// <summary>A kernel with company EE and the pack applied, then <paramref name="more"/> executed each as its own plan.</summary>
    public static InMemoryKernel NewKernel(params Command[] more)
    {
        var kernel = new InMemoryKernel(ModuleCatalog.Build(AllModules()));
        Given(kernel, TestContexts.Default, [NewCompany(), ApplyPack(), .. more]);
        return kernel;
    }

    /// <summary>Executes each command as its own plan in <paramref name="context"/>; fails the test unless each commits.</summary>
    public static void Given(InMemoryKernel kernel, CommandContext context, params Command[] commands)
    {
        foreach (var command in commands)
        {
            _ = Run(kernel, context, command);
        }
    }

    /// <summary>Executes one command as a plan; fails the test unless it commits.</summary>
    public static ExecutionResult Run(InMemoryKernel kernel, CommandContext context, Command command)
    {
        var result = kernel.Execute(context, CommandPlan.Of(command));
        Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())} must commit, but got {KernelJson.Canonical(result.Errors)}");
        return result;
    }

    public static ExecutionResult Run(InMemoryKernel kernel, Command command) => Run(kernel, TestContexts.Default, command);

    /// <summary>The open item with this number; fails when there is none.</summary>
    public static OpenItemState Item(InMemoryKernel kernel, string documentNo)
    {
        var item = kernel.State<OpenItemState>(PaymentStreams.OpenItem(Company, documentNo));
        Assert.True(item is not null, $"Open item {documentNo} must exist.");
        return item;
    }

    public static OpenItemState Item(ScenarioResult result, string documentNo) => Item(result.Kernel, documentNo);

    /// <summary>The events the payments module emitted (and only those), in order.</summary>
    public static Event[] PaymentEvents(ExecutionResult result) =>
        [.. result.Events.Select(e => e.Event).Where(e => e.GetType().Assembly == typeof(PaymentsModule).Assembly)];

    /// <summary>The events of the result in one stream, in order.</summary>
    public static Event[] EventsIn(ExecutionResult result, StreamId stream) =>
        [.. result.Events.Where(e => e.Stream == stream).Select(e => e.Event)];

    /// <summary>A party's balance on an account over every committed entry.</summary>
    public static decimal Balance(InMemoryKernel kernel, string account, PartyRef party) =>
        kernel.Journal.SelectMany(e => e.Entry.Lines).Where(l => l.Account == account && l.Party == party && l.Ledger is null).Sum(l => l.Amount.Amount);

    /// <summary>The committed entries with this document number, in journal order.</summary>
    public static PostedEntry[] Entries(InMemoryKernel kernel, string documentNo) =>
        [.. kernel.Journal.Where(e => string.Equals(e.Entry.DocumentNo, documentNo, StringComparison.Ordinal))];

    public static (string Account, decimal Amount)[] AccountsAndAmounts(JournalEntry entry) =>
        [.. entry.Lines.Select(l => (l.Account, l.Amount.Amount))];

    public static string Json(object? value) => KernelJson.Canonical(value);

    public static decimal Dec(string text) => decimal.Parse(text, NumberStyles.Number, CultureInfo.InvariantCulture);

    public static TypedError Error(ScenarioResult result, string code) => Assert.Single(result.Executed.Errors, e => e.Code == code);

    public static CancellationToken Ct => TestContext.Current.CancellationToken;
}
