using System.Globalization;
using System.Xml.Linq;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EU;
using NewDay.Modules.Finance;
using NewDay.Modules.Inventory;
using NewDay.Modules.Ledger;
using NewDay.Modules.Manufacturing;
using NewDay.Modules.Orders;
using NewDay.Modules.Payments;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Reporting;
using NewDay.Modules.Reporting.Tests;
using NewDay.Modules.Sales;

namespace NewDay.Localization.EE.Tests.AnnualReports;

/// <summary>
/// Gives the format other values of the portal's file than the shipped module does (docs/specs/annual-report.md section 6):
/// the test values, so that only EE19 and EE28 depend on the shipped ones (E15), or empty ones (EE12).
/// </summary>
public sealed class TestPortalValuesModule(EstonianAnnualReportPortalValues values) : IModule
{
    public string Name => "test-annual-report-portal-values";

    public void Register(IModuleBuilder builder) => builder.Provide(AnnualReportSlots.Format, new Formats(values));

    private sealed class Formats(EstonianAnnualReportPortalValues values) : IChainedProvider<AnnualReportFormatRequest, IAnnualReportFormat?>
    {
        public IAnnualReportFormat? Provide(AnnualReportFormatRequest request, IAnnualReportFormat? previous, IReadContext reads) =>
            request.Code == "ee-xbrl" ? new EstonianAnnualReportFormat(values) : previous;
    }
}

/// <summary>
/// The givens and helpers of docs/specs/annual-report.md section 6 (#89, increment B): an Estonian company with the EE pack,
/// its made-up entries of 2026, and the reads. Shared with NewDay.Conformance.EE.Tests, which validates the same files.
/// Entries are posted by the reporting tests' journal module, so a test controls every line.
/// </summary>
public static class EeAnnualReportKit
{
    public const string Definition = "EE-ANNUAL";

    public const string RegistryCode = "12345678";

    public const string SchemaRef = "http://xbrl.eesti.ee/taxonomy/et-gaap_2026-01-01/et-gaap-cor_2026-01-01.xsd";

    public const string Namespace = "http://xbrl.eesti.ee/taxonomy/et-gaap_2026-01-01/";

    /// <summary>TEST VALUES of the portal's file (spec section 6), not the shipped ones (E15).</summary>
    public static readonly EstonianAnnualReportPortalValues TestPortal = new("http://example.test/registry", "application/xml", "xbrl");

    public static readonly DateOnly V2026 = new(2026, 1, 1);

    public static readonly DateOnly Y2026 = new(2026, 1, 1);

    public static readonly DateOnly Y2027 = new(2027, 1, 1);

    /// <summary>The company's today, and the date of filing unless a test gives another.</summary>
    public static readonly DateOnly Today = new(2027, 3, 15);

    private static readonly PartyRef Customer = new("customer", "C1");

    private static readonly PartyRef Vendor = new("vendor", "V1");

    /// <summary>The mapped lines of Givens EE with an amount (worked out from the givens by hand).</summary>
    public static readonly IReadOnlyDictionary<string, decimal> Ee2Mapped = new Dictionary<string, decimal>(StringComparer.Ordinal)
    {
        ["CASH"] = 6420.00m, // 2500 + 12400 - 3000 - 1200 - 4220 (wages and taxes paid) - 60
        ["PPE"] = 800.00m, // 1700 1200.00 + 1790 -400.00
        ["ST_PAYABLES"] = 3500.00m, // 2410 2400.00 + December's taxes 1100.00
        ["ISSUED_CAPITAL"] = 2500.00m,
        ["REVENUE"] = 10000.00m,
        ["MATERIALS"] = -3000.00m,
        ["STAFF"] = -5320.00m,
        ["DEPRECIATION"] = -400.00m,
        ["OTHER_FINANCE"] = -60.00m,
    };

    /// <summary>The mapped lines of Givens EE with cents with an amount (E17's table, worked out by hand).</summary>
    public static readonly IReadOnlyDictionary<string, decimal> CentsMapped = new Dictionary<string, decimal>(StringComparer.Ordinal)
    {
        ["CASH"] = 1519.80m, // 2500 - 100.40 - 800.05 - 79.40 - 0.35
        ["ST_RECEIVABLES"] = 620.25m,
        ["PPE"] = 900.45m,
        ["ST_PAYABLES"] = 220.45m, // 2410 120.05 + 2100 100.40
        ["ISSUED_CAPITAL"] = 2500.00m,
        ["REVENUE"] = 500.20m,
        ["MATERIALS"] = -100.40m,
        ["OTHER_OPEX"] = -79.40m,
        ["OTHER_FINANCE"] = -0.35m,
    };

    public static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static Guid Id() => Guid.NewGuid();

    public static DateOnly D(int month, int day, int year = 2026) => new(year, month, day);

    // ---- The company ----------------------------------------------------------------------------------------------

    /// <summary>The shipped modules a report needs, the EE pack, and (unless <paramref name="portal"/> is null) the test values of the file.</summary>
    /// <param name="portal">The portal's values the format gets; null for the format as shipped (EE19).</param>
    public static IModule[] ModulesWith(EstonianAnnualReportPortalValues? portal) =>
    [
        new FinanceModule(), new LedgerModule(), new PaymentsModule(), new PurchasePaymentsModule(), new PurchasingModule(), new SalesModule(),
        new InventoryModule(), new OrdersModule(), new ManufacturingModule(), new ReportingModule(), new TestJournalModule(),
        new EuLocalizationModule(), new EstonianLocalizationModule(),
        .. portal is null ? [] : new IModule[] { new TestPortalValuesModule(portal) },
    ];

    /// <summary>A new Estonian company with the EE pack and nothing posted; the test values of the file unless as shipped.</summary>
    public static InMemoryKernel NewCompany(
        string? registryCode = RegistryCode,
        DateOnly? firstFiscalYear = null,
        bool asShipped = false,
        CommandContext? context = null,
        string baseCurrency = "EUR",
        EstonianAnnualReportPortalValues? portal = null)
    {
        context ??= TestContexts.Default;
        var kernel = new InMemoryKernel(ModulesWith(asShipped ? null : portal ?? TestPortal));
        RunIn(
            kernel,
            context,
            new CreateCompany(Id(), context.Company.Value, "Näidis OÜ", registryCode, baseCurrency, "EE", firstFiscalYear ?? Y2026),
            new ApplyCountryPack(Id(), EstonianLocalizationModule.PackCode));
        return kernel;
    }

    /// <summary>Givens EE of the spec: the new company with its entries of 2026.</summary>
    public static InMemoryKernel Givens(
        string? registryCode = RegistryCode,
        bool asShipped = false,
        CommandContext? context = null,
        EstonianAnnualReportPortalValues? portal = null)
    {
        var kernel = NewCompany(registryCode, asShipped: asShipped, context: context, portal: portal);
        RunIn(kernel, context ?? TestContexts.Default, Entries());
        return kernel;
    }

    /// <summary>The entries of 2026 of Givens EE.</summary>
    public static Command[] Entries() =>
    [
        Entry(D(1, 12), "CAP-1", new("1020", 2500.00m), new("2800", -2500.00m)),
        Entry(D(3, 10), "INV-1", new("1200", 12400.00m, Party: Customer), new("3000", -10000.00m), new("2410", -2400.00m)),
        Entry(D(3, 25), "RCP-1", new("1020", 12400.00m), new("1200", -12400.00m, Party: Customer)),
        Entry(D(4, 8), "BILL-1", new("4000", 3000.00m), new("2100", -3000.00m, Party: Vendor)),
        Entry(D(4, 20), "PAY-1", new("2100", 3000.00m, Party: Vendor), new("1020", -3000.00m)),
        Entry(D(5, 5), "BILL-2", new("1700", 1200.00m), new("2100", -1200.00m, Party: Vendor)),
        Entry(D(5, 20), "PAY-2", new("2100", 1200.00m, Party: Vendor), new("1020", -1200.00m)),
        Entry(D(12, 30), "SAL-1", new("4200", 4000.00m), new("2200", -3200.00m), new("2430", -640.00m), new("2440", -80.00m), new("2450", -80.00m)),
        Entry(D(12, 30), "SAL-2", new("4210", 1320.00m), new("2420", -1320.00m)),
        // Everything but December's taxes is paid: 2420 660.00, 2430 320.00, 2440 40.00 and 2450 80.00 stay (1100.00).
        Entry(D(12, 30), "PAY-3", new("2200", 3200.00m), new("2420", 660.00m), new("2430", 320.00m), new("2440", 40.00m), new("1020", -4220.00m)),
        Entry(D(12, 31), "DEP-1", new("4300", 400.00m), new("1790", -400.00m)),
        Entry(D(12, 31), "FEE-1", new("4500", 60.00m), new("1020", -60.00m)),
    ];

    /// <summary>EE5: Givens EE with January-November closed, then <c>year-end.close</c> of 2026 (the result goes to 2990).</summary>
    public static InMemoryKernel Closed2026()
    {
        var kernel = Givens();
        Close2026(kernel);
        return kernel;
    }

    public static void Close2026(InMemoryKernel kernel) =>
        Run(kernel, [.. Enumerable.Range(1, 11).Select(m => (Command)new ClosePeriod(Id(), D(m, 1))), new CloseFiscalYear(Id(), Y2026)]);

    /// <summary>EE6: EE5, and 2027 with one sale of 1000.00 + VAT 240.00.</summary>
    public static InMemoryKernel With2027()
    {
        var kernel = Closed2026();
        Run(
            kernel,
            new OpenFiscalYear(Id(), Y2027),
            Entry(D(2, 3, 2027), "INV-2", new("1200", 1240.00m, Party: Customer), new("3000", -1000.00m), new("2410", -240.00m)));
        return kernel;
    }

    /// <summary>Givens EE with cents (EE23): the new company with amounts that are not whole euros.</summary>
    public static InMemoryKernel WithCents()
    {
        var kernel = NewCompany();
        Run(
            kernel,
            Entry(D(1, 12), "CAP-1", new("1020", 2500.00m), new("2800", -2500.00m)),
            Entry(D(3, 10), "INV-1", new("1200", 620.25m, Party: Customer), new("3000", -500.20m), new("2410", -120.05m)),
            Entry(D(4, 8), "MAT-1", new("4000", 100.40m), new("1020", -100.40m)),
            Entry(D(5, 5), "BILL-1", new("1700", 900.45m), new("1020", -800.05m), new("2100", -100.40m, Party: Vendor)),
            Entry(D(10, 1), "OFF-1", new("4100", 79.40m), new("1020", -79.40m)),
            Entry(D(12, 31), "FEE-1", new("4500", 0.35m), new("1020", -0.35m)));
        return kernel;
    }

    /// <summary>EE24: Givens EE with cents, 2026 closed, and 2027 with one cash sale of 10.60.</summary>
    public static InMemoryKernel WithCents2027()
    {
        var kernel = WithCents();
        Close2026(kernel);
        Run(kernel, new OpenFiscalYear(Id(), Y2027), Entry(D(2, 3, 2027), "INC-1", new("1020", 10.60m), new("3000", -10.60m)));
        return kernel;
    }

    /// <summary>
    /// EE9: the company moved to New Day on 10 Dec 2026: an opening balance journal instead of the share capital entry, the
    /// year's other entries of Givens EE as monthly summaries for January-November and daily postings from 10 Dec (the same
    /// totals), and 2025 entered as comparatives.
    /// </summary>
    /// <param name="opening">The opening balance journal's date.</param>
    /// <param name="summaries">False to leave the monthly summaries out.</param>
    public static InMemoryKernel MovedInDecember(DateOnly opening, bool summaries)
    {
        var kernel = NewCompany();
        Run(kernel, Entry(opening, "OPEN", new("1020", 2900.00m), new("2200", -200.00m), new("2800", -2500.00m), new("2900", -200.00m)));
        if (summaries)
        {
            Run(
                kernel,
                [.. Enumerable.Range(1, 11).Select(m => (Command)Entry(
                    D(m, DateTime.DaysInMonth(2026, m)),
                    string.Create(CultureInfo.InvariantCulture, $"SUM-{m}"),
                    new("3000", -800.00m), new("2410", -192.00m), new("4000", 250.00m), new("4200", 200.00m), new("4210", 66.00m), new("4500", 5.00m), new("1020", 471.00m)))]);
        }

        Run(
            kernel,
            Entry(D(12, 10), "INV-1", new("1200", 1488.00m, Party: Customer), new("3000", -1200.00m), new("2410", -288.00m)),
            Entry(D(12, 14), "RCP-1", new("1020", 1488.00m), new("1200", -1488.00m, Party: Customer)),
            Entry(D(12, 15), "BILL-1", new("4000", 250.00m), new("1700", 1200.00m), new("2100", -1450.00m, Party: Vendor)),
            Entry(D(12, 18), "PAY-1", new("2100", 1450.00m, Party: Vendor), new("1020", -1450.00m)),
            Entry(D(12, 30), "SAL-1", new("4200", 1800.00m), new("2200", -1294.00m), new("2430", -360.00m), new("2440", -60.00m), new("2450", -86.00m)),
            Entry(D(12, 30), "SAL-2", new("4210", 594.00m), new("2420", -594.00m)),
            Entry(D(12, 30), "PAY-2", new("2200", 1294.00m), new("1020", -1294.00m)),
            Entry(D(12, 31), "DEP-1", new("4300", 400.00m), new("1790", -400.00m)),
            Entry(D(12, 31), "FEE-1", new("4500", 5.00m), new("1020", -5.00m)),
            new SetAnnualReportComparatives(Id(), Definition, Y2026, new DateOnly(2025, 1, 1),
            [
                new("CASH", 2900.00m), new("ST_PAYABLES", 200.00m), new("ISSUED_CAPITAL", 2500.00m), new("YEAR_RESULT", 200.00m),
                new("REVENUE", 1000.00m), new("OTHER_OPEX", -800.00m),
            ]));
        return kernel;
    }

    public static PostTestEntry Entry(DateOnly date, string documentNo, params TestLine[] lines) => new(Id(), date, documentNo, lines);

    /// <summary>Executes each command as its own plan; fails the test unless each commits.</summary>
    public static void Run(InMemoryKernel kernel, params Command[] commands) => RunIn(kernel, TestContexts.Default, commands);

    public static void RunIn(InMemoryKernel kernel, CommandContext context, params Command[] commands)
    {
        foreach (var command in commands)
        {
            var result = kernel.Execute(context, CommandPlan.Of(command));
            Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())} must commit, but got {KernelJson.Canonical(result.Errors)}");
        }
    }

    // ---- Reads -----------------------------------------------------------------------------------------------------

    public static AnnualReportReader Reader(InMemoryKernel kernel, DateOnly? today = null)
    {
        var context = TestContexts.Default;
        return new AnnualReportReader(new ReadScope(context.Tenant, context.Company, kernel, kernel, kernel.Explainer())
        {
            Committed = kernel,
            Rules = ReadSideRules.For(kernel.Catalog, kernel, context),
            Today = today ?? Today,
        });
    }

    /// <summary><c>get_annual_report</c> <c>EE-ANNUAL</c>, 2026 filed on 15 Mar 2027 unless given.</summary>
    public static Task<AnnualReportPreview> Report(InMemoryKernel kernel, DateOnly? year = null, DateOnly? on = null) =>
        Reader(kernel).GetAsync(Definition, year ?? Y2026, on ?? Today, null, Ct);

    /// <summary>The definitions the slot offers a company of <paramref name="country"/>.</summary>
    public static Task<IReadOnlyList<AnnualReportDefinition>> Offered(InMemoryKernel kernel, string country = "EE") =>
        kernel.ReadCommittedAsync(TestContexts.Default, reads => reads.Provide(AnnualReportSlots.Definitions, new AnnualReportDefinitionRequest(TestContexts.Default.Company, country)), Ct);

    /// <summary>The definition <c>EE-ANNUAL</c>, version 2026-01-01, as the slot offers it.</summary>
    public static async Task<AnnualReportDefinition> OfferedDefinition()
    {
        var offered = await Offered(new InMemoryKernel(ModulesWith(TestPortal)));
        return Assert.Single(offered, d => d.Code == Definition && d.ValidFrom == V2026);
    }

    public static IEnumerable<AnnualReportLineView> Lines(AnnualReportPreview preview) => preview.Statements.SelectMany(s => s.Lines);

    public static decimal? Current(AnnualReportPreview preview, string code) => Assert.Single(Lines(preview), l => l.Code == code).Current?.Value;

    public static decimal? Prior(AnnualReportPreview preview, string code) => Assert.Single(Lines(preview), l => l.Code == code).Prior?.Value;

    /// <summary>Asserts that a column shows exactly these mapped amounts, zero on every other mapped line, and the totals of the table.</summary>
    public static void AssertColumn(AnnualReportPreview preview, IReadOnlyDictionary<string, decimal> mapped, bool prior = false)
    {
        var expected = EeAnnualReportTable.Amounts(mapped);
        Assert.Equal(
            string.Join(Environment.NewLine, EeAnnualReportTable.Rows.Select(r => $"{r.Code} = {Text(expected[r.Code])}")),
            string.Join(Environment.NewLine, Lines(preview).Select(l => $"{l.Code} = {Text((prior ? l.Prior : l.Current)?.Value)}")));
    }

    /// <summary><see cref="Ee2Mapped"/> with some amounts replaced.</summary>
    public static Dictionary<string, decimal> Ee2With(params (string Code, decimal Amount)[] changes)
    {
        var result = new Dictionary<string, decimal>(Ee2Mapped, StringComparer.Ordinal);
        foreach (var (code, amount) in changes)
        {
            result[code] = amount;
        }

        return result;
    }

    public static string Text(decimal? amount) => amount is { } a ? a.ToString("0.00", CultureInfo.InvariantCulture) : "none";

    public static string[] Codes(IEnumerable<TypedError> errors) => [.. errors.Select(e => e.Code).Order(StringComparer.Ordinal)];

    public static string? Arg(TypedError error, string name) => error.Args is { } args && args.TryGetValue(name, out var value) ? value : null;

    // ---- The file --------------------------------------------------------------------------------------------------

    /// <summary>
    /// The facts the file must hold, in its order (decision 15): statement and line order, current before prior, an
    /// amount in whole euros (E17) that is not zero or a required line. Written <c>element@context=amount</c>.
    /// </summary>
    public static string[] ExpectedFacts(IReadOnlyDictionary<string, decimal> mapped, IReadOnlyDictionary<string, decimal>? priorMapped = null)
    {
        var current = EeAnnualReportTable.WholeEuros(EeAnnualReportTable.Amounts(mapped));
        var prior = priorMapped is null ? null : EeAnnualReportTable.WholeEuros(EeAnnualReportTable.Amounts(priorMapped));
        var facts = new List<string>();
        foreach (var row in EeAnnualReportTable.Rows)
        {
            var (now, before) = row.Statement == "BS" ? ("CY_END", "PY_END") : ("CY", "PY");
            Add(row, now, current[row.Code]);
            if (prior is not null)
            {
                Add(row, before, prior[row.Code]);
            }
        }

        return [.. facts];

        void Add(EeRow row, string context, decimal amount)
        {
            if (amount != 0 || row.Required)
            {
                facts.Add(string.Create(CultureInfo.InvariantCulture, $"et-gaap:{row.Element}@{context}={amount:0}"));
            }
        }
    }

    /// <summary>The facts of an instance in document order, written as <see cref="ExpectedFacts"/>; the prefix is the document's own.</summary>
    public static string[] Facts(string xml)
    {
        var root = XDocument.Parse(xml).Root!;
        return
        [
            .. root.Elements()
                .Where(e => e.Name.NamespaceName is not ("http://www.xbrl.org/2003/instance" or "http://www.xbrl.org/2003/linkbase"))
                .Select(e => $"{root.GetPrefixOfNamespace(e.Name.Namespace)}:{e.Name.LocalName}@{(string?)e.Attribute("contextRef")}={e.Value}"),
        ];
    }

    // ---- A format input that is not from books (EE22) ------------------------------------------------------------

    /// <summary>
    /// EE22's input: a non-zero amount on every line, in both columns, the totals by the definition's formulas. All amounts
    /// differ, in cents and in the file's whole euros, except that YEAR_RESULT = PROFIT and ASSETS = LIAB_EQUITY.
    /// </summary>
    public static async Task<(AnnualReportFormatInput Input, IReadOnlyDictionary<string, decimal> Current, IReadOnlyDictionary<string, decimal> Prior)> EveryLine()
    {
        var definition = await OfferedDefinition();
        var current = EveryLineMapped(1);
        var prior = EveryLineMapped(2);
        foreach (var written in new Func<IReadOnlyDictionary<string, decimal>, IReadOnlyDictionary<string, decimal>>[] { exact => exact, EeAnnualReportTable.WholeEuros })
        {
            var all = new[] { current, prior }.SelectMany(column => written(EeAnnualReportTable.Amounts(column)))
                .Where(a => a.Key is not ("YEAR_RESULT" or "LIAB_EQUITY"))
                .Select(a => a.Value).ToArray();
            Assert.Equal(116, all.Length);
            Assert.Equal(all.Length, all.Distinct().Count());
            Assert.DoesNotContain(0m, all);
        }

        return (Input(definition, current, prior), current, prior);
    }

    /// <summary>
    /// A format input over the definition's lines, 2026 with 2025 as the prior year: the mapped amounts given, the year's
    /// result their sum, and every total computed by the definition's own formula.
    /// </summary>
    public static AnnualReportFormatInput Input(
        AnnualReportDefinition definition,
        IReadOnlyDictionary<string, decimal> mapped,
        IReadOnlyDictionary<string, decimal>? priorMapped = null,
        string? registryCode = RegistryCode,
        AnnualReportYear? year = null,
        string currency = "EUR")
    {
        year ??= new AnnualReportYear(Y2026, D(12, 31));
        var priorYear = priorMapped is null ? null : new AnnualReportYear(year.Start.AddYears(-1), year.Start.AddDays(-1));
        var computed = AnnualReportComputation.Compute(new AnnualReportComputationInput(
            definition,
            [],
            new Dictionary<string, AnnualReportLineResult>(StringComparer.Ordinal),
            Column(year, mapped),
            priorMapped is null ? null : Column(priorYear!, priorMapped),
            null));
        return new AnnualReportFormatInput(
            definition,
            year,
            priorYear,
            computed.Statements,
            new AnnualReportFiler("Näidis OÜ", registryCode, "EE"),
            Today,
            currency);

        static AnnualReportColumnInput Column(AnnualReportYear year, IReadOnlyDictionary<string, decimal> mapped)
        {
            var amounts = EeAnnualReportTable.Amounts(mapped);
            return new AnnualReportColumnInput(
                year,
                AnnualReportComparativesSource.Entered,
                null,
                [.. EeAnnualReportTable.Rows.Where(r => r.Kind != AnnualReportLineKind.Total).Select(r => new AnnualReportComparativeAmount(r.Code, amounts[r.Code]))]);
        }
    }

    private static Dictionary<string, decimal> EveryLineMapped(int column)
    {
        // Distinct, unrounded and not in line order; costs negative (E3). RETAINED makes the balance sheet balance.
        var mapped = EeAnnualReportTable.Mapped
            .Select((row, i) => (row.Code, Amount: (row.Statement == "BS" ? 100m : 1000m) + (i * i * 37.13m) + (column * 0.29m) + (column * i * 5.07m)))
            .ToDictionary(x => x.Code, x => Negative.Contains(x.Code) ? -x.Amount : x.Amount, StringComparer.Ordinal);
        var amounts = EeAnnualReportTable.Amounts(mapped);
        mapped["RETAINED"] += amounts["ASSETS"] - amounts["LIAB_EQUITY"];
        return mapped;
    }

    /// <summary>The lines EE15 debits although they carry the credit sign: the cost lines and the two that reduce equity.</summary>
    public static readonly string[] Negative =
    [
        "MATERIALS", "OTHER_OPEX", "STAFF", "DEPRECIATION", "CURRENT_IMPAIRMENT", "OTHER_EXPENSES", "INTEREST_EXPENSE", "INCOME_TAX", "UNPAID_CAPITAL", "TREASURY_SHARES",
    ];
}
