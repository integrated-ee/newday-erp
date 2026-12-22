using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using NewDay.Modules.Ledger;
using NewDay.Modules.Reporting;
using static NewDay.Localization.EE.Tests.AnnualReports.EeAnnualReportKit;

namespace NewDay.Localization.EE.Tests.AnnualReports;

/// <summary>
/// docs/specs/annual-report.md section 6 (#89, increment B): the statements, mapping and errors of an Estonian company's
/// annual report, EE1, EE2, EE4, EE6-EE13. In memory, over the shipped modules and the EE pack.
/// </summary>
public sealed class EeAnnualReportTests
{
    /// <summary>The spec's EE4, EE12 and EE13 errors.</summary>
    public const string RegistryCodeRequired = "localization.ee.annual-report-registry-code-required";

    public const string RegistryCodeInvalid = "localization.ee.annual-report-registry-code-invalid";

    public const string FormatUnconfirmed = "localization.ee.annual-report-format-unconfirmed";

    public const string YearBeforeTaxonomy = "localization.ee.annual-report-year-before-taxonomy";

    private static CreateAccount Account(string no, string name, AccountCategory category) => new(Id(), no, name, category);

    /// <summary>Simulates (which writes nothing), then executes <c>annual-report.set-mapping</c>; both must accept.</summary>
    private static void Map(InMemoryKernel kernel, params (string Account, string Line)[] rows)
    {
        var plan = CommandPlan.Of(new SetAnnualReportMapping(Id(), Definition, [.. rows.Select(r => new AnnualReportMappingRowInput(r.Account, r.Line))]));
        var before = kernel.RecordVersions.Count;
        var simulated = kernel.Simulate(TestContexts.Default, plan);
        Assert.Equal(before, kernel.RecordVersions.Count);
        var executed = kernel.Execute(TestContexts.Default, plan);
        Assert.True(executed.Committed, KernelJson.Canonical(executed.Errors));
        Assert.Equal(before + 1, kernel.RecordVersions.Count);
        Assert.Equal(KernelJson.Canonical(simulated.Records.Select(r => r.State)), KernelJson.Canonical(executed.Records.Select(r => r.State)));
    }

    private static void AssertArgs(TypedError error, params (string Name, string Value)[] args) =>
        Assert.Equal(args.OrderBy(a => a.Name, StringComparer.Ordinal).Select(a => $"{a.Name}={a.Value}"), (error.Args ?? new Dictionary<string, string>()).Select(a => $"{a.Key}={a.Value}"));

    [Fact]
    public async Task EE1_the_list_offers_EE_ANNUAL_and_shows_2026_ended_and_open()
    {
        // [SCENARIO] EE1.
        var list = await Reader(Givens()).ListAsync(Ct);

        var definition = Assert.Single(list.Definitions);
        Assert.Equal(Definition, definition.Code);
        Assert.Equal("Annual report (private limited company)", definition.Labels["en"]);
        Assert.Equal("Majandusaasta aruanne (osaühing)", definition.Labels["et"]);
        Assert.Equal([new AnnualReportVersionSummary(V2026, "et-gaap 2026-01-01")], definition.Versions);
        var year = Assert.Single(list.FiscalYears);
        Assert.Equal((Y2026, D(12, 31), true), (year.Start, year.End, year.Ended));
        Assert.Equal("open", year.LedgerStatus, ignoreCase: true);
        Assert.Empty(year.Filings);
    }

    [Fact]
    public async Task EE2_every_account_is_mapped_by_default_and_the_statements_have_the_givens_amounts()
    {
        // [SCENARIO] EE2.
        var preview = await Report(Givens());

        Assert.Empty(Codes(preview.Errors));
        AssertColumn(preview, Ee2Mapped);
        // The totals by hand, so the test's own table arithmetic is checked too.
        Assert.Equal((7220.00m, 7220.00m), (Current(preview, "ASSETS"), Current(preview, "LIAB_EQUITY")));
        Assert.Equal((1220.00m, 1220.00m), (Current(preview, "YEAR_RESULT"), Current(preview, "PROFIT")));
        Assert.Equal(1280.00m, Current(preview, "OPERATING_PROFIT"));
        Assert.Equal(800.00m, Current(preview, "PPE"));
        Assert.Equal(3500.00m, Current(preview, "ST_PAYABLES"));
        Assert.Equal((V2026, "et-gaap 2026-01-01"), (preview.Version, preview.Taxonomy));
        Assert.Equal(AnnualReportComparativesSource.None, preview.PriorYear.Source);
        Assert.Equal([AnnualReportErrors.NoComparatives, AnnualReportErrors.YearNotClosed, EeAnnualReportShippedTests.AcceptanceUnproven], Codes(preview.Warnings));
        Assert.NotNull(preview.File);
    }

    [Theory]
    [InlineData(null, RegistryCodeRequired)]
    [InlineData("1234567", RegistryCodeInvalid)]
    [InlineData("123456789", RegistryCodeInvalid)]
    [InlineData("1234567X", RegistryCodeInvalid)]
    public async Task EE4_without_a_registry_code_of_8_digits_the_statements_come_without_a_file(string? registryCode, string code)
    {
        // [SCENARIO] EE4; the last two are the same rule (not 8 digits).
        var preview = await Report(Givens(registryCode));

        var error = Assert.Single(preview.Errors);
        Assert.Equal((code, "registrationNumber"), (error.Code, error.Field));
        Assert.Equal("company.set-details", error.Suggestion?.Command);
        Assert.Null(preview.File);
        AssertColumn(preview, Ee2Mapped);
    }

    [Fact]
    public async Task EE6_the_next_year_shows_2026_from_the_books_and_its_result_in_retained_earnings()
    {
        // [SCENARIO] EE6.
        var preview = await Report(With2027(), Y2027, new DateOnly(2028, 3, 15));

        Assert.Empty(Codes(preview.Errors));
        Assert.Equal(new AnnualReportPriorYear(Y2026, D(12, 31), AnnualReportComparativesSource.Books), preview.PriorYear);
        AssertColumn(preview, Ee2Mapped, prior: true);
        AssertColumn(preview, new Dictionary<string, decimal>
        {
            ["CASH"] = 6420.00m,
            ["ST_RECEIVABLES"] = 1240.00m,
            ["PPE"] = 800.00m,
            ["ST_PAYABLES"] = 3740.00m,
            ["ISSUED_CAPITAL"] = 2500.00m,
            ["RETAINED"] = 1220.00m, // 2990, credited by the close of 2026
            ["REVENUE"] = 1000.00m,
        });
        Assert.Equal((1000.00m, 1000.00m), (Current(preview, "YEAR_RESULT"), Current(preview, "PROFIT")));
        Assert.Equal((0.00m, 1220.00m), (Prior(preview, "RETAINED"), Prior(preview, "YEAR_RESULT")));
    }

    [Fact]
    public async Task EE7_an_added_account_inside_a_range_is_mapped_by_default()
    {
        // [SCENARIO] EE7, first half: 1550 is not in the chart; the range 1500..1599 maps it.
        var kernel = Givens();
        Run(kernel, Account("1550", "Ettemaksed varude eest", AccountCategory.Asset), Entry(D(11, 2), "PRE-1", new("1550", 100.00m), new("1020", -100.00m)));

        var preview = await Report(kernel);

        Assert.Empty(Codes(preview.Errors));
        AssertColumn(preview, Ee2With(("CASH", 6320.00m), ("INVENTORIES", 100.00m)));
    }

    [Fact]
    public async Task EE7_an_added_account_outside_every_range_is_reported_as_unmapped()
    {
        // [SCENARIO] EE7, second half.
        var kernel = Givens();
        Run(kernel, Account("5000", "Projektikulud", AccountCategory.Expense), Entry(D(11, 2), "PRJ-1", new("5000", 75.00m), new("1020", -75.00m)));

        var preview = await Report(kernel);

        var error = Assert.Single(preview.Errors);
        Assert.Equal((AnnualReportErrors.AccountUnmapped, "mapping"), (error.Code, error.Field));
        AssertArgs(error, ("account", "5000"), ("name", "Projektikulud"), ("amount", "75.00"), ("column", "current"));
        Assert.Equal("annual-report.set-mapping", error.Suggestion?.Command);
        Assert.Null(preview.File);
    }

    [Fact]
    public async Task EE8_the_company_moves_office_costs_to_other_expenses()
    {
        // [SCENARIO] EE8.
        var kernel = Givens();
        Run(kernel, Entry(D(10, 1), "OFF-1", new("4100", 200.00m), new("1020", -200.00m)));
        var before = await Report(kernel);
        AssertColumn(before, Ee2With(("CASH", 6220.00m), ("OTHER_OPEX", -200.00m)));

        Map(kernel, ("4100", "OTHER_EXPENSES"));
        var after = await Report(kernel);

        Assert.Empty(Codes(after.Errors));
        AssertColumn(after, Ee2With(("CASH", 6220.00m), ("OTHER_EXPENSES", -200.00m)));
        Assert.Equal((1020.00m, 1020.00m), (Current(before, "PROFIT"), Current(after, "PROFIT")));
    }

    [Fact]
    public async Task EE9_a_company_that_moved_in_december_has_entered_comparatives_and_no_warning_about_its_books()
    {
        // [SCENARIO] EE9: the opening balance journal of 1 Jan and monthly summaries cover the year.
        var preview = await Report(MovedInDecember(Y2026, summaries: true));

        Assert.Empty(Codes(preview.Errors));
        Assert.Equal(new AnnualReportPriorYear(new DateOnly(2025, 1, 1), new DateOnly(2025, 12, 31), AnnualReportComparativesSource.Entered), preview.PriorYear);
        AssertColumn(preview, Ee9Prior, prior: true);
        Assert.Equal((2900.00m, 2900.00m), (Prior(preview, "ASSETS"), Prior(preview, "LIAB_EQUITY")));
        Assert.Equal((200.00m, 200.00m), (Prior(preview, "PROFIT"), Prior(preview, "YEAR_RESULT")));
        // The year is Givens EE's, with the opening balances on top.
        AssertColumn(preview, Ee2With(("CASH", 6820.00m), ("ST_PAYABLES", 3700.00m), ("RETAINED", 200.00m)));
        Assert.Equal([AnnualReportErrors.YearNotClosed, EeAnnualReportShippedTests.AcceptanceUnproven], Codes(preview.Warnings));
    }

    [Fact]
    public async Task EE9_with_the_opening_journal_in_december_and_no_summaries_the_year_is_partly_booked()
    {
        // [SCENARIO] EE9, last sentence.
        var preview = await Report(MovedInDecember(D(12, 10), summaries: false));

        var warning = Assert.Single(preview.Warnings, w => w.Code == AnnualReportErrors.YearPartlyBooked);
        AssertArgs(warning, ("firstEntry", "2026-12-10"));
        Assert.Equal([AnnualReportErrors.YearNotClosed, AnnualReportErrors.YearPartlyBooked, EeAnnualReportShippedTests.AcceptanceUnproven], Codes(preview.Warnings));
    }

    /// <summary>The entered 2025 of EE9, as mapped lines (YEAR_RESULT 200.00 equals the entered result).</summary>
    private static readonly Dictionary<string, decimal> Ee9Prior = new(StringComparer.Ordinal)
    {
        ["CASH"] = 2900.00m,
        ["ST_PAYABLES"] = 200.00m,
        ["ISSUED_CAPITAL"] = 2500.00m,
        ["REVENUE"] = 1000.00m,
        ["OTHER_OPEX"] = -800.00m,
    };

    [Fact]
    public async Task EE10_tax_owed_on_1350_shows_as_a_negative_receivable_until_the_company_remaps_it()
    {
        // [SCENARIO] EE10.
        var kernel = Givens();
        Run(kernel, Entry(D(12, 31), "TAX-12", new("2420", 660.00m), new("2430", 320.00m), new("2440", 40.00m), new("2450", 80.00m), new("1350", -1100.00m)));

        var first = await Report(kernel);
        Assert.Empty(Codes(first.Errors));
        AssertColumn(first, Ee2With(("ST_RECEIVABLES", -1100.00m), ("ST_PAYABLES", 2400.00m)));
        Assert.Equal(6120.00m, Current(first, "ASSETS"));

        Map(kernel, ("1350", "ST_PAYABLES"));
        var second = await Report(kernel);
        Assert.Empty(Codes(second.Errors));
        AssertColumn(second, Ee2Mapped);
        Assert.Equal(7220.00m, Current(second, "ASSETS"));
    }

    [Fact]
    public async Task EE11_exchange_differences_are_operating_items_and_can_be_shown_net()
    {
        // [SCENARIO] EE11 (E12).
        var kernel = Givens();
        Run(
            kernel,
            Entry(D(12, 1), "FX-1", new("1020", 40.00m), new("3510", -40.00m)),
            Entry(D(12, 31), "FX-2", new("4520", 15.00m), new("2100", -15.00m)));

        var first = await Report(kernel);
        Assert.Empty(Codes(first.Errors));
        AssertColumn(first, Ee2With(("CASH", 6460.00m), ("ST_PAYABLES", 3515.00m), ("OTHER_INCOME", 40.00m), ("OTHER_EXPENSES", -15.00m)));

        Map(kernel, ("4510", "OTHER_INCOME"), ("4520", "OTHER_INCOME"));
        var second = await Report(kernel);
        Assert.Empty(Codes(second.Errors));
        AssertColumn(second, Ee2With(("CASH", 6460.00m), ("ST_PAYABLES", 3515.00m), ("OTHER_INCOME", 25.00m)));

        foreach (var preview in new[] { first, second })
        {
            Assert.Equal((-60.00m, 1305.00m, 1245.00m), (Current(preview, "OTHER_FINANCE"), Current(preview, "OPERATING_PROFIT"), Current(preview, "PROFIT")));
        }
    }

    [Fact]
    public async Task EE12_the_format_without_the_portals_values_writes_no_file_and_says_what_is_missing()
    {
        // [SCENARIO] EE12: a format with none of the three values, as shipped until E15. The route is EeAnnualReportRouteTests.
        var preview = await Report(Givens(portal: new EstonianAnnualReportPortalValues("", "", "")));

        AssertUnconfirmed(Assert.Single(preview.Errors));
        Assert.Null(preview.File);
        AssertColumn(preview, Ee2Mapped);
    }

    /// <summary>EE12's error with all three values missing.</summary>
    internal static void AssertUnconfirmed(TypedError error)
    {
        Assert.Equal((FormatUnconfirmed, "definition", "format-confirmed"), (error.Code, error.Field, error.Rule));
        Assert.Null(error.Suggestion);
        var missing = Arg(error, "missing");
        Assert.NotNull(missing);
        Assert.Equal(["entity-scheme", "extension", "media-type"], missing.Split([',', ' ', ';'], StringSplitOptions.RemoveEmptyEntries).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task EE13_a_year_that_began_before_2025_has_statements_but_no_file()
    {
        // [SCENARIO] EE13, calendar years 2024 and 2025.
        var kernel = NewCompany(firstFiscalYear: new DateOnly(2024, 1, 1));
        Run(
            kernel,
            new OpenFiscalYear(Id(), new DateOnly(2025, 1, 1)),
            Entry(D(1, 15, 2024), "CAP-1", new("1020", 2500.00m), new("2800", -2500.00m)),
            Entry(D(1, 20, 2025), "INC-1", new("1020", 300.00m), new("3000", -300.00m)));
        var on = new DateOnly(2026, 3, 15);

        var y2024 = await Report(kernel, new DateOnly(2024, 1, 1), on);
        AssertBeforeTaxonomy(Assert.Single(y2024.Errors), "2024-01-01");
        Assert.Null(y2024.File);
        AssertColumn(y2024, new Dictionary<string, decimal> { ["CASH"] = 2500.00m, ["ISSUED_CAPITAL"] = 2500.00m });

        // Only the fiscal year counts: 2025 may have a 2024 prior column.
        var y2025 = await Report(kernel, new DateOnly(2025, 1, 1), on);
        Assert.Empty(Codes(y2025.Errors));
        Assert.NotNull(y2025.File);
        Assert.Equal(AnnualReportComparativesSource.Books, y2025.PriorYear.Source);
        AssertColumn(y2025, new Dictionary<string, decimal> { ["CASH"] = 2500.00m, ["ISSUED_CAPITAL"] = 2500.00m }, prior: true);
        AssertColumn(y2025, new Dictionary<string, decimal> { ["CASH"] = 2800.00m, ["ISSUED_CAPITAL"] = 2500.00m, ["REVENUE"] = 300.00m });

        var refused = await Assert.ThrowsAsync<AnnualReportReadException>(() => Report(kernel, new DateOnly(2024, 1, 1), new DateOnly(2025, 6, 30)));
        var error = Assert.Single(refused.Errors);
        Assert.Equal(AnnualReportErrors.NoVersion, error.Code);
        AssertArgs(error, ("definition", Definition), ("first", "2026-01-01"), ("on", "2025-06-30"));
    }

    [Fact]
    public async Task EE13_a_year_from_july_2024_to_june_2025_is_refused_the_same_way()
    {
        // [SCENARIO] EE13: the year's first day decides, although the year ends in 2025.
        var kernel = NewCompany(firstFiscalYear: new DateOnly(2024, 7, 1));

        var preview = await Report(kernel, new DateOnly(2024, 7, 1), new DateOnly(2026, 3, 15));

        Assert.Equal(new DateOnly(2025, 6, 30), preview.FiscalYear.End);
        AssertBeforeTaxonomy(Assert.Single(preview.Errors), "2024-07-01");
        Assert.Null(preview.File);
    }

    private static void AssertBeforeTaxonomy(TypedError error, string start)
    {
        Assert.Equal((YearBeforeTaxonomy, "fiscalYearStart", "taxonomy-period"), (error.Code, error.Field, error.Rule));
        Assert.Null(error.Suggestion);
        AssertArgs(error, ("start", start), ("first", "2025-01-01"));
    }

    [Fact]
    public void The_four_errors_have_texts_and_a_next_step_in_english_and_estonian()
    {
        // Spec "EE checks": English and Estonian texts; the next steps of the last two point to the portal.
        var constants = typeof(EstonianLocalizationModule).Assembly.GetTypes()
            .SelectMany(t => t.GetFields(System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic))
            .Where(f => f is { IsLiteral: true } && f.FieldType == typeof(string))
            .ToLookup(f => (string)f.GetRawConstantValue()!, StringComparer.Ordinal);
        foreach (var code in new[] { RegistryCodeRequired, RegistryCodeInvalid, FormatUnconfirmed, YearBeforeTaxonomy })
        {
            var constant = Assert.Single(constants[code]);
            var texts = constant.GetCustomAttributes(typeof(TextAttribute), false).Cast<TextAttribute>().ToDictionary(t => t.Language, t => t.Text, StringComparer.Ordinal);
            var steps = constant.GetCustomAttributes(typeof(NextStepAttribute), false).Cast<NextStepAttribute>().ToDictionary(t => t.Language, t => t.Text, StringComparer.Ordinal);
            Assert.Equal(["en", "et"], texts.Keys.Order(StringComparer.Ordinal));
            Assert.Equal(["en", "et"], steps.Keys.Order(StringComparer.Ordinal));
            Assert.NotEqual(texts["en"], texts["et"]);
            if (code is FormatUnconfirmed or YearBeforeTaxonomy)
            {
                Assert.Contains("portal", steps["en"], StringComparison.OrdinalIgnoreCase);
                Assert.Contains("portaal", steps["et"], StringComparison.OrdinalIgnoreCase);
            }
        }
    }

    [Fact]
    public async Task EE16_every_account_of_the_chart_has_the_specs_default_line()
    {
        // [SCENARIO] EE16.
        var view = await Reader(NewCompany()).GetMappingAsync(Definition, Y2026, Ct);

        var expected = new (string Line, string[] Accounts)[]
        {
            ("CASH", ["1000", "1020"]),
            ("ST_RECEIVABLES", ["1200", "1210", "1300", "1310", "1350", "1400"]),
            ("INVENTORIES", ["1500", "1510", "1520", "1530"]),
            ("PPE", ["1700", "1790"]),
            ("ST_LOANS", ["2000"]),
            ("ST_PAYABLES", ["2100", "2110", "2200", "2300", "2410", "2411", "2420", "2430", "2440", "2450", "2460"]),
            ("LT_LOANS", ["2500"]),
            ("ISSUED_CAPITAL", ["2800"]),
            ("STATUTORY_RESERVE", ["2850"]),
            ("RETAINED", ["2900", "2990"]),
            ("REVENUE", ["3000"]),
            ("OTHER_INCOME", ["3100", "3510", "3520"]),
            ("OTHER_FINANCE", ["3500", "4500"]),
            ("MATERIALS", ["4000", "4030", "4040", "4050", "4060", "4070", "4080"]),
            ("OTHER_OPEX", ["4100"]),
            ("STAFF", ["4200", "4210"]),
            ("DEPRECIATION", ["4300"]),
            ("INVENTORY_CHANGE", ["4400"]),
            ("OTHER_EXPENSES", ["4510", "4520", "4900"]),
            ("INCOME_TAX", ["4800"]),
        };
        var lines = expected.SelectMany(e => e.Accounts.Select(a => (Account: a, e.Line))).OrderBy(x => x.Account, StringComparer.Ordinal).ToArray();
        Assert.Equal(53, lines.Length);
        Assert.Equal(
            lines.Select(x => $"{x.Account} {x.Line} {AnnualReportLineSource.Default}"),
            view.Accounts.Select(a => $"{a.Account} {a.Line} {a.Source}"));
        Assert.All(view.Accounts, a => Assert.False(a.UnmappedWithAmount));
    }
}
