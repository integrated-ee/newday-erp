using System.Globalization;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Localization.EU;
using NewDay.Modules.Finance;
using NewDay.Modules.Payments;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;

namespace NewDay.Modules.Ledger.Tests;

/// <summary>
/// Shared givens of the month-end scenarios (docs/specs/slice-4/month-end.md): company "Demo OÜ" (EUR, fiscal year
/// 2026 with monthly periods open), the Estonian pack applied, customer C on receivables 1200, vendor V on payables
/// 2100, and USD at 0.92 from 1 Nov when asked for.
/// </summary>
public static class LedgerTestData
{
    public static readonly CompanyId Company = TestContexts.Default.Company;

    public static readonly Guid CustomerC = new("00000000-0000-4000-8000-00000000c0c1");
    public static readonly Guid VendorV = new("00000000-0000-4000-8000-00000000d0e1");

    public const string CustomerName = "Acme OÜ";
    public const string VendorName = "Tarnija AS";

    public const string Eur = "EUR";
    public const string Usd = "USD";

    public static readonly Currency EurCurrency = new(Eur, 2);
    public static readonly Currency UsdCurrency = new(Usd, 2);

    // Accounts of the Estonian pack the scenarios use.
    public const string Bank = EstonianAccounts.Bank;                 // 1020
    public const string Loans = "2000";                               // short-term loans
    public const string Expenses = "4100";                            // miscellaneous operating expenses
    public const string OtherReceivables = "1300";
    public const string Receivables = EstonianAccounts.Receivables;   // 1200, customer control account
    public const string Payables = EstonianAccounts.Payables;         // 2100, vendor control account
    public const string VatPayable = EstonianAccounts.VatPayable;     // 2410
    public const string VatDeductible = EstonianAccounts.VatDeductible; // 1310
    public const string ReverseChargeVat = EstonianAccounts.ReverseChargeVatPayable; // 2411
    public const string RealizedGains = EstonianAccounts.RealizedExchangeGains;      // 3510
    public const string UnrealizedGains = "3520";
    public const string UnrealizedLosses = "4520";

    public static DateOnly Nov(int day) => new(2026, 11, day);

    public static DateOnly Dec(int day) => new(2026, 12, day);

    public static DateOnly Oct(int day) => new(2026, 10, day);

    public static readonly DateOnly Nov30 = Nov(30);
    public static readonly DateOnly Dec1 = Dec(1);

    /// <summary>The modules of a company that sells, buys, gets paid and closes its month, in hook order.</summary>
    public static IModule[] AllModules() =>
        [new FinanceModule(), new SalesModule(), new PurchasingModule(), new PaymentsModule(), new PurchasePaymentsModule(), new LedgerModule(), new EuLocalizationModule(), new EstonianLocalizationModule()];

    public static Guid Id() => Guid.NewGuid();

    public static CreateCompany NewCompany(Guid? commandId = null) =>
        new(commandId ?? Id(), Company.Value, "Demo OÜ", "12345678", Eur, "EE", new DateOnly(2026, 1, 1));

    public static ApplyCountryPack ApplyPack(Guid? commandId = null) => new(commandId ?? Id(), EstonianLocalizationModule.PackCode);

    public static CreateCustomer NewCustomer(Guid? commandId = null) =>
        new(commandId ?? Id(), CustomerC, CustomerName, EstonianPostingGroups.Domestic, 14, "10000001", "EE100000001", "Tartu mnt 1, Tallinn", VatTreatment: PartyVatTreatment.Domestic);

    public static CreateVendor NewVendor(Guid? commandId = null) =>
        new(commandId ?? Id(), VendorV, VendorName, EstonianPostingGroups.Domestic, 14, VatTreatment: PartyVatTreatment.Domestic);

    public static CreateCurrency CreateUsd(Guid? commandId = null) => new(commandId ?? Id(), Usd, "US dollar", 2);

    public static SetExchangeRate UsdRate(DateOnly validFrom, decimal rate, Guid? commandId = null) => new(commandId ?? Id(), Usd, validFrom, rate);

    /// <summary>A journal line.</summary>
    public static JournalLineInput L(string account, decimal amount, string? description = null, params DimensionValueRef[] dimensions) =>
        new(account, amount, description, dimensions.Length == 0 ? null : dimensions);

    /// <summary>Spec G1: the November rent accrual, 4100 +500.00 "Office rent" / 2000 −500.00, on 30 Nov (unless given).</summary>
    public static PostJournal RentAccrual(DateOnly? postingDate = null, DateOnly? reverseOn = null, Guid? commandId = null, decimal amount = 500.00m) =>
        new(commandId ?? Id(), postingDate ?? Nov30, "November rent accrual", [L(Expenses, amount, "Office rent"), L(Loans, -amount)], reverseOn);

    /// <summary>A balanced two-line journal from <paramref name="debit"/> to <paramref name="credit"/>.</summary>
    public static PostJournal Journal(string debit, string credit, decimal amount, DateOnly? postingDate = null, string description = "Reclassification") =>
        new(Id(), postingDate ?? Nov30, description, [L(debit, amount), L(credit, -amount)]);

    /// <summary>Spec G20: template RENT "Office rent", 4100 +500.00 / 1020 −500.00.</summary>
    public static CreateRecurringJournal RentTemplate(bool reverseNextDay = false, decimal amount = 500.00m, string code = "RENT") =>
        new(Id(), code, "Office rent", [L(Expenses, amount), L(Bank, -amount)], reverseNextDay);

    public static PostRecurringJournal PostRent(DateOnly date, Guid? commandId = null, string code = "RENT") => new(commandId ?? Id(), code, date);

    /// <summary>1 × <paramref name="net"/> at 24 % (124.00 for 100.00), to customer C in <paramref name="currency"/>, posted 5 Nov unless given.</summary>
    public static PostSalesInvoice SalesInvoice(decimal net = 100.00m, string? currency = Usd, DateOnly? postingDate = null, Guid? commandId = null) =>
        new(commandId ?? Id(), CustomerC, postingDate ?? Nov(5), [new SalesLine("Consulting", 1m, net, EstonianPostingGroups.Services, EstonianTaxCategories.Standard)], Currency: currency);

    /// <summary>A purchase invoice of vendor V whose total on 2100 is <paramref name="total"/> (exempt, so no VAT), posted 5 Nov unless given.</summary>
    public static PostPurchaseInvoice PurchaseInvoice(decimal total, string? currency = Usd, DateOnly? postingDate = null, string vendorInvoiceNo = "V-1") =>
        new(Id(), VendorV, vendorInvoiceNo, postingDate ?? Nov(5), postingDate ?? Nov(5),
            [new PurchaseLine("Goods", 1m, total, EstonianAccounts.Purchases, EstonianTaxCategories.Exempt)], Currency: currency);

    /// <summary>A payment from customer C into 1020, in USD unless given, applied to <paramref name="applyTo"/> when given.</summary>
    public static RecordReceivedPayment Receive(decimal amount, DateOnly postingDate, string? applyTo = null, decimal? applyAmount = null, string? currency = Usd, Guid? commandId = null) =>
        new(commandId ?? Id(), CustomerC, postingDate, Bank, amount, currency, null, applyTo is null ? null : [new PaymentApplication(applyTo, applyAmount)]);

    /// <summary>The party of customer C on lines and items.</summary>
    public static PartyRef C => SalesStreams.Party(CustomerC);

    /// <summary>The party of vendor V on lines and items.</summary>
    public static PartyRef V => PurchaseStreams.Party(VendorV);

    /// <summary>Company EE with the Estonian pack applied, no parties.</summary>
    public static Scenario WithPack() => Scenario.For(AllModules()).GivenExecuted(NewCompany(), ApplyPack());

    /// <summary>The pack, customer C and vendor V.</summary>
    public static Scenario WithParties() => WithPack().GivenExecuted(NewCustomer(), NewVendor());

    /// <summary>The parties and USD at 0.92 from 1 Nov, then the given rates.</summary>
    public static Scenario WithUsd(params SetExchangeRate[] rates) => WithParties().GivenExecuted([CreateUsd(), UsdRate(Nov(1), 0.92m), .. rates]);

    /// <summary>Spec §4 givens: SI-1 to C, 124.00 USD, and PI-1 from V, 1000.00 USD, both posted 5 Nov at 0.92; USD 0.95 from 30 Nov.</summary>
    public static Scenario WithRevaluationGivens() =>
        WithUsd(UsdRate(Nov30, 0.95m)).GivenExecuted(SalesInvoice(), PurchaseInvoice(1000.00m));

    /// <summary>A kernel with company EE and the pack applied, then <paramref name="more"/> executed each as its own plan.</summary>
    public static InMemoryKernel NewKernel(params Command[] more)
    {
        var kernel = new InMemoryKernel(ModuleCatalog.Build(AllModules()));
        foreach (var command in new Command[] { NewCompany(), ApplyPack() }.Concat(more))
        {
            _ = Run(kernel, command);
        }

        return kernel;
    }

    /// <summary>Executes one command as a plan; fails the test unless it commits.</summary>
    public static ExecutionResult Run(InMemoryKernel kernel, Command command)
    {
        var result = kernel.Execute(TestContexts.Default, CommandPlan.Of(command));
        Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())} must commit, but got {KernelJson.Canonical(result.Errors)}");
        return result;
    }

    /// <summary>An account's balance over every committed entry (primary ledger).</summary>
    public static decimal Balance(InMemoryKernel kernel, string account) =>
        kernel.Journal.SelectMany(e => e.Entry.Lines).Where(l => l.Account == account && l.Ledger is null).Sum(l => l.Amount.Amount);

    /// <summary>An account's balance over the committed entries posted on or before <paramref name="date"/>.</summary>
    public static decimal BalanceOn(InMemoryKernel kernel, string account, DateOnly date) =>
        kernel.Journal.Where(e => e.Entry.PostingDate <= date).SelectMany(e => e.Entry.Lines).Where(l => l.Account == account && l.Ledger is null).Sum(l => l.Amount.Amount);

    /// <summary>A party's balance on an account over the committed entries posted on or before <paramref name="date"/>.</summary>
    public static decimal PartyBalanceOn(InMemoryKernel kernel, string account, PartyRef party, DateOnly date) =>
        kernel.Journal.Where(e => e.Entry.PostingDate <= date).SelectMany(e => e.Entry.Lines).Where(l => l.Account == account && l.Party == party && l.Ledger is null).Sum(l => l.Amount.Amount);

    /// <summary>The committed entries with this document number, in journal order.</summary>
    public static JournalEntry[] Entries(InMemoryKernel kernel, string documentNo) =>
        [.. kernel.Journal.Where(e => string.Equals(e.Entry.DocumentNo, documentNo, StringComparison.Ordinal)).Select(e => e.Entry)];

    public static (string Account, decimal Amount)[] AccountsAndAmounts(JournalEntry entry) =>
        [.. entry.Lines.Select(l => (l.Account, l.Amount.Amount))];

    /// <summary>The events of the result of one type, in order.</summary>
    public static T[] EventsOf<T>(ExecutionResult result)
        where T : Event => [.. result.Events.Select(e => e.Event).OfType<T>()];

    /// <summary>The one error of the plan with this code.</summary>
    public static TypedError Error(ScenarioResult result, string code) => Assert.Single(result.Executed.Errors, e => e.Code == code);

    public static string Json(object? value) => KernelJson.Canonical(value);

    public static decimal Dec(string text) => decimal.Parse(text, NumberStyles.Number, CultureInfo.InvariantCulture);

    public static CancellationToken Ct => TestContext.Current.CancellationToken;
}
