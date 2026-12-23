using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using NewDay.Modules.Finance.Tests;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Reporting;
using NewDay.Modules.Sales;
using static NewDay.Modules.TaxReturns.Tests.Reconciliation.ReconciliationKit;
using static NewDay.Modules.TaxReturns.Tests.TaxReturnTestData;

namespace NewDay.Modules.TaxReturns.Tests.Reconciliation;

/// <summary>
/// Books of a company without a country pack, for the core rules of the VAT reconciliation (docs/specs/standard-reports.md
/// section 5): its own chart, tax categories and posting setup, fiscal years 2025 to 2027, one customer and one vendor, and
/// the test returns of <see cref="ReconciliationReturnsModule"/>. Its returns' first periods are the definitions' own.
/// </summary>
public static class NeutralBooks
{
    public const string Bank = "1010";
    public const string Receivables = "1210";
    public const string InputTax = "1320";
    public const string Authority = "1360";
    public const string Payables = "2110";
    public const string OutputTax = "2420";
    public const string SelfAssessedTax = "2421";
    public const string Revenue = "3010";
    public const string Costs = "4010";
    public const string Rounding = "4910";

    /// <summary>24 %, declared by every test return.</summary>
    public const string Standard = "STD";

    /// <summary>25 %, declared only by version 2 of <see cref="ReconciliationReturnsModule.Versioned"/>.</summary>
    public const string High = "HIGH";

    /// <summary>24 % self-assessed by the buyer: output tax on 2421 and input tax on 1320.</summary>
    public const string SelfAssessed = "SELF";

    private const string Group = "HOME";

    private const string Product = "WORK";

    public static readonly Guid Buyer = new("00000000-0000-4000-8000-0000000a0001");

    public static readonly Guid Seller = new("00000000-0000-4000-8000-0000000b0001");

    /// <summary>The day the reads run on.</summary>
    public static readonly DateOnly Today = new(2026, 12, 15);

    public static DateOnly Day(int month, int day, int year = 2026) => new(year, month, day);

    public static IModule[] Modules(TaxReturnReadOptions? options = null) =>
    [
        new FinanceModule(), new MadeUpCountries(), new SalesModule(), new PurchasingModule(), options is null ? new TaxReturnsModule() : new TaxReturnsModule(options),
        new ReportingModule(), new ReconciliationReturnsModule(), new LedgerPostingModule(),
    ];

    public static Command[] Setup() =>
    [
        new CreateCompany(Id(), Company.Value, "Example Ltd", "100", "EUR", "XX", Day(1, 1, 2025)),
        new OpenFiscalYear(Id(), Day(1, 1)),
        new OpenFiscalYear(Id(), Day(1, 1, 2027)),
        new CreateAccount(Id(), Bank, "Bank", AccountCategory.Asset),
        new CreateAccount(Id(), Receivables, "Receivables", AccountCategory.Asset, DirectPosting: false),
        new CreateAccount(Id(), InputTax, "Input tax", AccountCategory.Asset),
        new CreateAccount(Id(), Authority, "Tax authority", AccountCategory.Asset),
        new CreateAccount(Id(), Payables, "Payables", AccountCategory.Liability, DirectPosting: false),
        new CreateAccount(Id(), OutputTax, "Output tax", AccountCategory.Liability),
        new CreateAccount(Id(), SelfAssessedTax, "Self-assessed tax", AccountCategory.Liability),
        new CreateAccount(Id(), Revenue, "Revenue", AccountCategory.Income),
        new CreateAccount(Id(), Costs, "Costs", AccountCategory.Expense),
        new CreateAccount(Id(), Rounding, "Rounding", AccountCategory.Expense),
        new DefineNumberSeries(Id(), SalesNumberSeries.Invoice, "SI-", 0),
        new DefineNumberSeries(Id(), SalesNumberSeries.CreditMemo, "SC-", 0),
        new DefineNumberSeries(Id(), SalesNumberSeries.Customer, "C-", 0),
        new DefineNumberSeries(Id(), PurchaseNumberSeries.Invoice, "PI-", 0),
        new DefineNumberSeries(Id(), PurchaseNumberSeries.CreditMemo, "PC-", 0),
        new DefineNumberSeries(Id(), PurchaseNumberSeries.Vendor, "V-", 0),
        Category(Standard, 24m),
        Category(High, 25m),
        new CreateTaxCategory(Id(), SelfAssessed, "Self-assessed", TaxTreatment.ReverseCharge, [new TaxRate(Day(1, 1, 2025), 24m)],
            new TaxPointRule(TaxPointBasis.DocumentDate), DeductibleAccount: InputTax, ReverseChargePayableAccount: SelfAssessedTax),
        new CreateCustomerPostingGroup(Id(), Group, "Home", Receivables),
        new CreateVendorPostingGroup(Id(), Group, "Home", Payables),
        new CreateProductPostingGroup(Id(), Product, "Work", Standard),
        new SetGeneralPostingSetup(Id(), Group, Product, Revenue, Costs),
        new CreateCustomer(Id(), Buyer, "Alpha Ltd", Group, 14, "101", VatTreatment: PartyVatTreatment.Domestic),
        new CreateVendor(Id(), Seller, "Omega Ltd", Group, 14, "102", VatTreatment: PartyVatTreatment.Domestic),
    ];

    private static CreateTaxCategory Category(string code, decimal rate) =>
        new(Id(), code, code, TaxTreatment.Normal, [new TaxRate(Day(1, 1, 2025), rate)], new TaxPointRule(TaxPointBasis.DocumentDate), OutputTax, InputTax);

    public static async Task<InMemoryKernel> KernelAsync(params Command[] more)
    {
        var kernel = new InMemoryKernel(ModuleCatalog.Build(Modules()));
        await GivenAsync(kernel, Company, [.. Setup(), .. more]);
        return kernel;
    }

    // ---- Documents and entries ---------------------------------------------------------------------------------------

    /// <summary>One line of <paramref name="net"/> sold; its tax date is the document date (the posting date when not given).</summary>
    public static PostSalesInvoice Sold(DateOnly postingDate, decimal net, DateOnly? documentDate = null, string category = Standard, Guid? id = null) =>
        new(id ?? Id(), Buyer, postingDate, [new SalesLine("Work", 1m, net, Product, category)], DocumentDate: documentDate);

    /// <summary>One line of <paramref name="net"/> bought; its tax date is the document date (the posting date when not given).</summary>
    public static PostPurchaseInvoice BoughtFrom(DateOnly postingDate, decimal net, string number, DateOnly? documentDate = null, string category = Standard, Guid? id = null) =>
        new(id ?? Id(), Seller, number, documentDate ?? postingDate, postingDate, [new PurchaseLine("Parts", 1m, net, Costs, category)]);

    /// <summary>An entry no document carries: <paramref name="amount"/> on <paramref name="account"/> against the bank.</summary>
    public static PostLedgerEntry Entry(DateOnly postingDate, string account, decimal amount, DateOnly? taxDate = null, string documentNo = "X-1", string text = "Correction", Guid? id = null) =>
        new(id ?? Id(), postingDate, documentNo, text, [new LedgerLine(account, amount, taxDate), new LedgerLine(Bank, -amount)]);

    /// <summary>
    /// An entry that adds <paramref name="amount"/> to the <c>out</c> check's ledger side: a credit on the output tax account.
    /// </summary>
    public static PostLedgerEntry OutputEntry(DateOnly postingDate, decimal amount, DateOnly? taxDate = null, string documentNo = "X-1", string text = "Correction") =>
        Entry(postingDate, OutputTax, -amount, taxDate, documentNo, text);

    // ---- Reads -------------------------------------------------------------------------------------------------------

    public static TaxReturnReader Reader(InMemoryKernel kernel, TaxReturnReadOptions? options = null) =>
        options is null ? new(kernel.Catalog, Scope(kernel, Today)) : new(kernel.Catalog, Scope(kernel, Today), options);

    public static Task<VatReconciliationReport> ReadAsync(InMemoryKernel kernel, string returnCode, DateOnly from, DateOnly to) =>
        Reader(kernel).ReconciliationAsync(returnCode, from, to, Ct);

    /// <summary>The first days of the periods read.</summary>
    public static DateOnly[] Starts(VatReconciliationReport report) => [.. report.Periods.Select(p => p.Start)];

    /// <summary>The figures of one check in one period.</summary>
    public static VatReconciliationCheckRow Row(VatReconciliationReport report, DateOnly start, string check) =>
        Assert.Single(Assert.Single(report.Periods, p => p.Start == start).Checks, c => c.Code == check);

    public static VatReconciliationAccounts AccountsOf(VatReconciliationReport report, string check) => Assert.Single(report.Accounts, a => a.Code == check);

    public static VatReconciliationTotal TotalOf(VatReconciliationReport report, string check) => Assert.Single(report.Totals, t => t.Code == check);

    /// <summary>What <c>get_tax_period</c> answers for each period of the result, rendered as the result's periods are.</summary>
    public static async Task<string[]> PagesAsync(TaxReturnReader reader, VatReconciliationReport report)
    {
        var lines = new List<string>();
        foreach (var period in report.Periods)
        {
            lines.AddRange(Rendered.Of(await reader.PeriodAsync(report.ReturnCode, period.Start, Ct)));
        }

        return [.. lines];
    }
}

/// <summary>
/// Test returns for the reconciliation over a range, written as a localization would write them: data only. Each but
/// <see cref="Unchecked"/> has a settlement setup with the checks <c>out</c> (output and self-assessed tax, sign −1) and
/// <c>in</c> (input tax, sign +1). The output box is a rate times a base, rounded once over the period, so it can differ from
/// the booked tax by cents.
/// </summary>
public sealed class ReconciliationReturnsModule : IModule
{
    /// <summary>Monthly from 1 March 2026.</summary>
    public const string Monthly = "TMON";

    /// <summary>Quarterly from 1 January 2026.</summary>
    public const string Quarterly = "TQTR";

    /// <summary>Monthly in two versions: from 1 January 2026 it declares 24 % sales, from 1 July 2026 also 25 % sales.</summary>
    public const string Versioned = "TVER";

    /// <summary>Monthly from 1 January 2026, without a settlement setup, so without checks.</summary>
    public const string Unchecked = "TNON";

    public const string Out = "out";

    public const string In = "in";

    /// <summary>The electronic channel of the tests; nothing submits through it.</summary>
    public const string Wire = "wire";

    /// <summary>The <c>out</c> check's accounts as rendered.</summary>
    public const string OutAccounts = NeutralBooks.OutputTax + ", " + NeutralBooks.SelfAssessedTax;

    public string Name => "reconciliation-returns";

    private static Dictionary<string, string> Labels(string en, string et) => new(StringComparer.Ordinal) { ["en"] = en, ["et"] = et };

    private static TaxReturnBox Lines(string code, params TaxReturnLineRule[] rules) => new(code, Labels(code, code), rules);

    private static TaxReturnBox Sum(string code, TaxReturnClamp clamp, params TaxReturnTerm[] terms) => new(code, Labels(code, code), Formula: terms, Clamp: clamp);

    private static TaxReturnLineRule SalesAt(decimal rate) => new(TaxDirection.Sales, TaxReturnMeasure.Base, [TaxTreatment.Normal], Rate: rate);

    private static TaxReturnDefinition Definition(string code, int months, DateOnly from, bool declaresHigh = false) => new(
        code,
        Labels($"Test return {code}", $"Testdeklaratsioon {code}"),
        months,
        from,
        TestReturnModule.FormatCode,
        [
            Lines("BASE", SalesAt(24m)),
            Lines("BASE-HIGH", SalesAt(25m)),
            Lines("SELF", new TaxReturnLineRule(TaxDirection.Purchase, TaxReturnMeasure.Base, [TaxTreatment.ReverseCharge])),
            Sum("OUT", TaxReturnClamp.None, [new("BASE", 0.24m), new("SELF", 0.24m), .. declaresHigh ? new TaxReturnTerm[] { new("BASE-HIGH", 0.25m) } : []]),
            Lines("IN", new TaxReturnLineRule(TaxDirection.Purchase, TaxReturnMeasure.Tax, [TaxTreatment.Normal, TaxTreatment.ReverseCharge])),
            Sum("PAY", TaxReturnClamp.PositivePart, new("OUT", 1m), new("IN", -1m)),
            Sum("REF", TaxReturnClamp.NegativePart, new("OUT", 1m), new("IN", -1m)),
        ],
        []);

    private static readonly TaxReturnDefinition[] All =
    [
        Definition(Monthly, 1, new DateOnly(2026, 3, 1)),
        Definition(Quarterly, 3, new DateOnly(2026, 1, 1)),
        Definition(Versioned, 1, new DateOnly(2026, 1, 1)),
        Definition(Versioned, 1, new DateOnly(2026, 7, 1), declaresHigh: true),
        Definition(Unchecked, 1, new DateOnly(2026, 1, 1)),
    ];

    private static readonly TaxSettlementSetup Settlement = new(
        NeutralBooks.Authority,
        NeutralBooks.Rounding,
        [new TaxReturnTerm("PAY", 1m), new TaxReturnTerm("REF", -1m)],
        [
            new TaxReconciliationRule(Out, Labels("Output tax", "Väljundmaks"), [new TaxReturnTerm("OUT", 1m)], [NeutralBooks.OutputTax, NeutralBooks.SelfAssessedTax], -1m),
            new TaxReconciliationRule(In, Labels("Input tax", "Sisendmaks"), [new TaxReturnTerm("IN", 1m)], [NeutralBooks.InputTax], 1m),
        ]);

    public void Register(IModuleBuilder builder) => builder
        .Provide(TaxReturnSlots.Definitions, new Definitions())
        .Provide(TaxReturnSlots.Format, new Formats())
        .Provide(TaxReturnSlots.Channels, new Channels())
        .Provide(TaxReturnSlots.Settlement, new Setups());

    private sealed class Definitions : IChainedProvider<TaxReturnDefinitionRequest, IReadOnlyList<TaxReturnDefinition>>
    {
        public IReadOnlyList<TaxReturnDefinition> Provide(TaxReturnDefinitionRequest request, IReadOnlyList<TaxReturnDefinition> previous, IReadContext reads) => [.. previous, .. All];
    }

    private sealed class Formats : IChainedProvider<TaxReturnFormatRequest, ITaxReturnFormat?>
    {
        public ITaxReturnFormat? Provide(TaxReturnFormatRequest request, ITaxReturnFormat? previous, IReadContext reads) =>
            request.Code == TestReturnModule.FormatCode ? new TestJsonFormat() : previous;
    }

    private sealed class Channels : IChainedProvider<TaxFilingChannelRequest, IReadOnlyList<TaxFilingChannelInfo>>
    {
        public IReadOnlyList<TaxFilingChannelInfo> Provide(TaxFilingChannelRequest request, IReadOnlyList<TaxFilingChannelInfo> previous, IReadContext reads) =>
            [.. previous, new TaxFilingChannelInfo(Wire, true, [TestReturnModule.FormatCode])];
    }

    private sealed class Setups : IChainedProvider<TaxSettlementRequest, TaxSettlementSetup?>
    {
        public TaxSettlementSetup? Provide(TaxSettlementRequest request, TaxSettlementSetup? previous, IReadContext reads) =>
            request.ReturnCode is Monthly or Quarterly or Versioned ? Settlement : previous;
    }
}
