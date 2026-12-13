using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using static NewDay.Modules.Reporting.Tests.AnnualReports.ArTestData;
using static NewDay.Modules.Reporting.Tests.ReportingTestData;

namespace NewDay.Modules.Reporting.Tests.AnnualReports;

/// <summary>
/// Unit tests of the pure parts of docs/specs/annual-report.md increment A: the line rule's built-in answer and check
/// (decisions 3 and 6), the version choice (decision 11), the file hash, the computation (decisions 7, 8, 10 and 13), the
/// fact builder and the canonical XBRL writer (decisions 4 and 15).
/// </summary>
public sealed class ArUnitTests
{
    private static readonly MappableLine[] T2020Lines =
    [
        new("CASH", StatementKind.BalanceAtEnd), new("RECEIVABLES", StatementKind.BalanceAtEnd), new("PAYABLES", StatementKind.BalanceAtEnd),
        new("CAPITAL", StatementKind.BalanceAtEnd), new("RETAINED", StatementKind.BalanceAtEnd), new("RESULT", StatementKind.BalanceAtEnd),
        new("REVENUE", StatementKind.ChangeOverYear), new("OTHER_INCOME", StatementKind.ChangeOverYear), new("MATERIALS", StatementKind.ChangeOverYear), new("STAFF", StatementKind.ChangeOverYear),
    ];

    private static AnnualReportLineRequest Request(string account, AccountCategory category, string? companyLine, string? defaultLine) =>
        new(Company, Definition, TestAnnualReportModule.V2020, account, "Name " + account, category, companyLine, defaultLine, T2020Lines);

    // ---- The line rule (decision 3) --------------------------------------------------------------------------------

    [Fact]
    public void Decision3_the_built_in_rule_answers_the_company_row_then_the_default_then_none()
    {
        Assert.Equal(new AnnualReportLineResult("CAPITAL", AnnualReportLineSource.Company), AnnualReportLineRule.BuiltIn(Request("2950", AccountCategory.Equity, "CAPITAL", "RETAINED")));
        Assert.Equal(new AnnualReportLineResult("RETAINED", AnnualReportLineSource.Default), AnnualReportLineRule.BuiltIn(Request("2950", AccountCategory.Equity, null, "RETAINED")));
        Assert.Equal(new AnnualReportLineResult(null, AnnualReportLineSource.None), AnnualReportLineRule.BuiltIn(Request("1700", AccountCategory.Asset, null, null)));
        // The built-in answer is not checked: a company row that no longer fits is still the answer (AR33).
        Assert.Equal(new AnnualReportLineResult("CASH", AnnualReportLineSource.Company), AnnualReportLineRule.BuiltIn(Request("1700", AccountCategory.Expense, "CASH", null)));
    }

    [Fact]
    public void AR27_the_check_refuses_a_line_of_the_wrong_statement_or_not_mappable_and_lets_the_rest_through()
    {
        var revenue = Request("3000", AccountCategory.Income, null, "REVENUE");

        Assert.NotNull(AnnualReportLineRule.Check(revenue, new AnnualReportLineResult("CASH", AnnualReportLineSource.Rule)));
        Assert.NotNull(AnnualReportLineRule.Check(revenue, new AnnualReportLineResult("PROFIT", AnnualReportLineSource.Rule)));
        Assert.NotNull(AnnualReportLineRule.Check(revenue, new AnnualReportLineResult("NOPE", AnnualReportLineSource.Rule)));
        Assert.Null(AnnualReportLineRule.Check(revenue, new AnnualReportLineResult("OTHER_INCOME", AnnualReportLineSource.Rule)));
        Assert.Null(AnnualReportLineRule.Check(revenue, new AnnualReportLineResult(null, AnnualReportLineSource.None)));
        Assert.Null(AnnualReportLineRule.Check(Request("1200", AccountCategory.Asset, null, null), new AnnualReportLineResult("RESULT", AnnualReportLineSource.Rule)));
    }

    [Fact]
    public void AR33c_the_check_lets_the_built_in_company_row_or_default_through_even_when_it_does_not_fit()
    {
        var stale = Request("1700", AccountCategory.Expense, "CASH", null);
        var retired = Request("2950", AccountCategory.Equity, "RETAINED", null) with { Lines = [.. T2020Lines.Where(l => l.Code != "RETAINED")] };
        var oddDefault = Request("1700", AccountCategory.Expense, null, "CASH");

        Assert.Null(AnnualReportLineRule.Check(stale, new AnnualReportLineResult("CASH", AnnualReportLineSource.Company)));
        Assert.Null(AnnualReportLineRule.Check(retired, new AnnualReportLineResult("RETAINED", AnnualReportLineSource.Company)));
        Assert.Null(AnnualReportLineRule.Check(oddDefault, new AnnualReportLineResult("CASH", AnnualReportLineSource.Default)));
        // A different wrong line from the provider is still refused.
        Assert.NotNull(AnnualReportLineRule.Check(stale, new AnnualReportLineResult("RECEIVABLES", AnnualReportLineSource.Rule)));
    }

    [Theory]
    [InlineData(AccountCategory.Asset, StatementKind.BalanceAtEnd)]
    [InlineData(AccountCategory.Liability, StatementKind.BalanceAtEnd)]
    [InlineData(AccountCategory.Equity, StatementKind.BalanceAtEnd)]
    [InlineData(AccountCategory.Income, StatementKind.ChangeOverYear)]
    [InlineData(AccountCategory.Expense, StatementKind.ChangeOverYear)]
    public void Decision6_balance_sheet_categories_feed_balance_at_end_and_income_and_expense_change_over_year(AccountCategory category, StatementKind statement) =>
        Assert.Equal(statement, AnnualReportLineRule.StatementOf(category));

    [Fact]
    public void Decision3_the_line_slot_is_a_decision_rule_and_the_other_two_are_not()
    {
        var catalog = ModuleCatalog.Build([new FinanceModule(), new ReportingModule(), new TestAnnualReportModule()]);

        Assert.Equal(("reporting.annual-report-definitions", "reporting.annual-report-format", "reporting.annual-report-line"), (AnnualReportSlots.Definitions.Name, AnnualReportSlots.Format.Name, AnnualReportSlots.Line.Name));
        Assert.True(catalog.DescribeSlot("reporting.annual-report-line")?.IsRule, "reporting.annual-report-line must be declared with IModuleBuilder.DecisionRule.");
        Assert.False(catalog.DescribeSlot("reporting.annual-report-definitions")?.IsRule ?? false);
        Assert.False(catalog.DescribeSlot("reporting.annual-report-format")?.IsRule ?? false);
    }

    // ---- Versions (decision 11) and the file hash ------------------------------------------------------------------

    [Fact]
    public void Decision11_the_version_in_force_on_the_filing_date_is_used()
    {
        IReadOnlyList<AnnualReportDefinition> offered = [TestAnnualReportModule.Definition2020(), TestAnnualReportModule.Definition2027(), TestAnnualReportModule.Definition2020() with { Code = "OTHER", ValidFrom = new DateOnly(2028, 1, 1) }];

        Assert.Equal(TestAnnualReportModule.V2027, AnnualReportVersions.Pick(offered, Definition, new DateOnly(2027, 3, 15))?.ValidFrom);
        Assert.Equal(TestAnnualReportModule.V2027, AnnualReportVersions.Pick(offered, Definition, new DateOnly(2027, 1, 1))?.ValidFrom);
        Assert.Equal(TestAnnualReportModule.V2020, AnnualReportVersions.Pick(offered, Definition, new DateOnly(2026, 12, 31))?.ValidFrom);
        Assert.Null(AnnualReportVersions.Pick(offered, Definition, new DateOnly(2019, 12, 31)));
        Assert.Null(AnnualReportVersions.Pick(offered, "NOPE", new DateOnly(2027, 3, 15)));
        Assert.Equal(TestAnnualReportModule.V2027, AnnualReportVersions.Pick(offered, Definition, new DateOnly(2030, 1, 1))?.ValidFrom);
    }

    [Fact]
    public void Decision15_a_files_hash_is_sha256_of_its_utf8_bytes_in_lowercase_hex()
    {
        const string content = "<a>Õ</a>\n";
        var file = AnnualReportFile.Of("x.xbrl", "application/xml", content);

        Assert.Equal(("x.xbrl", "application/xml", content), (file.FileName, file.MediaType, file.Content));
        Assert.Equal("sha256:" + Convert.ToHexStringLower(SHA256.HashData(new UTF8Encoding(false).GetBytes(content))), file.Sha256);
    }

    // ---- The computation (decisions 7, 8, 10, 13) ----------------------------------------------------------------

    private static readonly AnnualReportAccount[] ComputeChart =
    [
        new(Bank, "Bank", AccountCategory.Asset), new(Receivables, "Receivables", AccountCategory.Asset), new("1290", "Allowance", AccountCategory.Asset),
        new("1700", "Equipment", AccountCategory.Asset), new(Payables, "Payables", AccountCategory.Liability), new(Vat, "VAT payable", AccountCategory.Liability),
        new(Capital, "Share capital", AccountCategory.Equity), new(Retained, "Retained earnings", AccountCategory.Equity),
        new(Revenue, "Revenue", AccountCategory.Income), new(OtherIncome, "Other income", AccountCategory.Income),
        new(Purchases, "Purchases", AccountCategory.Expense), new(Salaries, "Salaries", AccountCategory.Expense),
    ];

    private static readonly Dictionary<string, string> DefaultLines = new(StringComparer.Ordinal)
    {
        [Bank] = "CASH", [Receivables] = "RECEIVABLES", ["1290"] = "RECEIVABLES", [Payables] = "PAYABLES", [Vat] = "PAYABLES", [Capital] = "CAPITAL",
        [Retained] = "RETAINED", [Revenue] = "REVENUE", [OtherIncome] = "OTHER_INCOME", [Purchases] = "MATERIALS", [Salaries] = "STAFF",
    };

    private static readonly DateTimeOffset ReadInstant = new(2027, 3, 15, 8, 0, 0, TimeSpan.Zero);

    private static AnnualReportAccountNet[] Nets(params (string Account, decimal Net)[] nets) => [.. nets.OrderBy(n => n.Account, StringComparer.Ordinal).Select(n => new AnnualReportAccountNet(n.Account, n.Net))];

    private static AnnualReportComputationInput Input(
        (string, decimal)[] opening,
        (string, decimal)[] movement,
        AnnualReportColumnInput? prior = null,
        Dictionary<string, AnnualReportLineResult>? answers = null,
        AnnualReportDefinition? definition = null)
    {
        var asked = opening.Concat(movement).Select(n => n.Item1).Distinct(StringComparer.Ordinal);
        var defaults = asked.Where(DefaultLines.ContainsKey).ToDictionary(a => a, a => new AnnualReportLineResult(DefaultLines[a], AnnualReportLineSource.Default), StringComparer.Ordinal);
        foreach (var (account, answer) in answers ?? [])
        {
            defaults[account] = answer;
        }

        return new AnnualReportComputationInput(
            definition ?? TestAnnualReportModule.Definition2020(),
            ComputeChart,
            defaults,
            new AnnualReportColumnInput(new AnnualReportYear(Y2026, D(12, 31)), AnnualReportComparativesSource.Books, new AnnualReportLegTotals(Nets(opening), Nets(movement)), null),
            prior,
            ReadInstant);
    }

    private static AnnualReportLineView ComputedLine(AnnualReportComputed computed, string code) => Assert.Single(computed.Statements.SelectMany(s => s.Lines), l => l.Code == code);

    private static decimal? Cur(AnnualReportComputed computed, string code) => ComputedLine(computed, code).Current?.Value;

    [Fact]
    public void Decision7_a_balance_sheet_line_is_opening_plus_movement_signed_and_the_result_is_the_flipped_income_and_expense_movement()
    {
        var computed = AnnualReportComputation.Compute(Input(
            opening: [(Bank, 100.00m), (Capital, -100.00m)],
            movement: [(Bank, 50.00m), (Revenue, -80.00m), (Salaries, 30.00m)]));

        Assert.Empty(computed.Errors);
        Assert.Equal((150.00m, 100.00m, 50.00m, 150.00m, 150.00m), (Cur(computed, "CASH"), Cur(computed, "CAPITAL"), Cur(computed, "RESULT"), Cur(computed, "ASSETS"), Cur(computed, "LIAB_EQ")));
        Assert.Equal((80.00m, -30.00m, 50.00m), (Cur(computed, "REVENUE"), Cur(computed, "STAFF"), Cur(computed, "PROFIT")));

        // Decision 8's legs: two for a balance sheet Mapped line, one for an income statement line, one for the result
        // without mapped accounts, none for a total; every leg carries the read instant.
        var cash = ComputedLine(computed, "CASH").Current!;
        Assert.Equal([ClosingEntries.Include, ClosingEntries.Exclude], cash.Legs.Select(l => l.ClosingEntries));
        Assert.Equal([((DateOnly?)null, new DateOnly(2025, 12, 31)), ((DateOnly?)Y2026, D(12, 31))], cash.Legs.Select(l => (l.From, l.To)));
        Assert.All(cash.Legs, l => Assert.Equal(["1000"], l.Accounts));
        var revenue = Assert.Single(ComputedLine(computed, "REVENUE").Current!.Legs);
        Assert.True(revenue.FlipSign, "A Credit line's leg is flipped so it explains to the amount shown.");
        Assert.Equal(ClosingEntries.Exclude, revenue.ClosingEntries);
        Assert.Single(ComputedLine(computed, "RESULT").Current!.Legs);
        Assert.Empty(ComputedLine(computed, "PROFIT").Current!.Legs);
        Assert.All(computed.Statements.SelectMany(s => s.Lines).SelectMany(l => l.Current?.Legs ?? []), leg => Assert.Equal(ReadInstant, leg.KnownAt));
    }

    [Fact]
    public void Decision6_a_contra_account_feeds_its_asset_line_and_reduces_it()
    {
        var computed = AnnualReportComputation.Compute(Input(
            opening: [],
            movement: [(Receivables, 200.00m), ("1290", -30.00m), (Capital, -170.00m)]));

        Assert.Empty(computed.Errors);
        Assert.Equal((170.00m, 170.00m), (Cur(computed, "RECEIVABLES"), Cur(computed, "ASSETS")));
        Assert.Equal(["1200", "1290"], ComputedLine(computed, "RECEIVABLES").Current!.Legs[0].Accounts);
    }

    [Fact]
    public void Decision8_the_year_result_line_with_mapped_accounts_has_three_legs()
    {
        var computed = AnnualReportComputation.Compute(Input(
            opening: [(Receivables, 10.00m), (Capital, -10.00m)],
            movement: [(Revenue, -50.00m), (Bank, 50.00m)],
            answers: new() { [Receivables] = new AnnualReportLineResult("RESULT", AnnualReportLineSource.Company) }));

        var result = ComputedLine(computed, "RESULT").Current!;
        Assert.Equal(3, result.Legs.Count);
        Assert.Equal(40.00m, result.Value);
    }

    [Fact]
    public void Decision10_an_unmapped_account_is_one_error_per_account_and_the_columns_checks_are_skipped()
    {
        var computed = AnnualReportComputation.Compute(Input(opening: [], movement: [("1700", 100.00m), (Bank, -100.00m)]));

        var error = Assert.Single(computed.Errors);
        AssertError(error, AnnualReportErrors.AccountUnmapped, "mapping", "account-mapped", ("account", "1700"), ("name", "Equipment"), ("amount", "100.00"), ("column", "current"));
        Assert.Equal("annual-report.set-mapping", error.Suggestion?.Command);
        Assert.NotEqual(Cur(computed, "ASSETS"), Cur(computed, "LIAB_EQ"));
    }

    [Fact]
    public void Decision7_income_and_expense_balances_at_the_first_day_are_an_earlier_result_not_closed()
    {
        var computed = AnnualReportComputation.Compute(Input(opening: [(Bank, 100.00m), (OtherIncome, -100.00m)], movement: []));

        var error = Assert.Single(computed.Errors);
        AssertError(error, AnnualReportErrors.EarlierResultNotClosed, "fiscalYearStart", "earlier-years-closed", ("amount", "-100.00"), ("asOf", "2026-01-01"), ("column", "current"));
        Assert.Equal("year-end.close", error.Suggestion?.Command);
    }

    [Fact]
    public void Decision9_an_entered_column_totals_by_the_formulas_without_legs_and_fails_its_check_when_it_does_not_balance()
    {
        var prior = new AnnualReportColumnInput(
            new AnnualReportYear(Y2025, new DateOnly(2025, 12, 31)),
            AnnualReportComparativesSource.Entered,
            null,
            [new("CASH", 900.00m), new("PAYABLES", 200.00m), new("CAPITAL", 2500.00m), new("RETAINED", -2000.00m), new("RESULT", 100.00m), new("REVENUE", 1000.00m), new("MATERIALS", -900.00m)]);

        var computed = AnnualReportComputation.Compute(Input(opening: [], movement: [(Bank, 10.00m), (Capital, -10.00m)], prior: prior));

        Assert.Equal((900.00m, 600.00m, 800.00m, 100.00m), (ComputedLine(computed, "ASSETS").Prior?.Value, ComputedLine(computed, "EQUITY").Prior?.Value, ComputedLine(computed, "LIAB_EQ").Prior?.Value, ComputedLine(computed, "PROFIT").Prior?.Value));
        Assert.All(computed.Statements.SelectMany(s => s.Lines).Where(l => l.Prior is not null), l => Assert.Empty(l.Prior!.Legs));
        var failed = Assert.Single(computed.Errors);
        AssertError(failed, AnnualReportErrors.CheckFailed, "statements", "balance-sheet-balances", ("check", "balance-sheet-balances"), ("left", "900.00"), ("right", "800.00"), ("difference", "100.00"), ("column", "prior"));
    }

    [Fact]
    public void AR33_the_computation_reports_a_company_row_that_does_not_fit_or_names_a_retired_line()
    {
        var wrong = AnnualReportComputation.Compute(Input(
            opening: [],
            movement: [(Salaries, 100.00m), (Bank, -100.00m)],
            answers: new() { [Salaries] = new AnnualReportLineResult("CASH", AnnualReportLineSource.Company) }));
        var retired = AnnualReportComputation.Compute(Input(
            opening: [(Retained, -100.00m), (Bank, 100.00m)],
            movement: [],
            answers: new() { [Retained] = new AnnualReportLineResult("RETAINED", AnnualReportLineSource.Company) },
            definition: TestAnnualReportModule.Definition2027()));

        AssertError(Assert.Single(wrong.Errors), AnnualReportErrors.MappingWrongStatement, "mapping", "mapping-fits-statement", ("account", Salaries), ("category", "expense"), ("line", "CASH"), ("statement", "BS"));
        AssertError(Assert.Single(retired.Errors), AnnualReportErrors.MappingLineRetired, "mapping", "line-mappable", ("account", Retained), ("line", "RETAINED"), ("version", "2027-01-01"));
    }

    // ---- Facts and the writer (decisions 4 and 15) ------------------------------------------------------------------

    private static AnnualReportAmount A(decimal value) => new(value, []);

    private static AnnualReportLineView View(string code, string? element, AnnualReportLineKind kind, decimal? current, decimal? prior, bool required = false, params XbrlMember[] members) =>
        new(code, TestAnnualReportModule.Labels(code, code), element, kind, AnnualReportSign.Debit, required, current is { } c ? A(c) : null, prior is { } p ? A(p) : null, [])
        {
            Members = members,
        };

    private static AnnualReportFormatInput FormatInput(bool withPrior) => new(
        TestAnnualReportModule.Definition2020(),
        new AnnualReportYear(Y2026, D(12, 31)),
        withPrior ? new AnnualReportYear(Y2025, new DateOnly(2025, 12, 31)) : null,
        [
            new("BS", TestAnnualReportModule.Labels("BS", "BS"), StatementKind.BalanceAtEnd,
            [
                View("HEAD", null, AnnualReportLineKind.Heading, null, null),
                View("CASH", "t:Cash", AnnualReportLineKind.Mapped, 10.00m, withPrior ? 0.00m : null),
                View("RESULT", "t:YearResult", AnnualReportLineKind.YearResult, 5.00m, withPrior ? 7.00m : null, false, TestAnnualReportModule.ScopeMember),
                View("ASSETS", "t:Assets", AnnualReportLineKind.Total, 0.00m, withPrior ? 0.00m : null, required: true),
            ]),
            new("IS", TestAnnualReportModule.Labels("IS", "IS"), StatementKind.ChangeOverYear,
            [
                View("OTHER_INCOME", "t:OtherIncome", AnnualReportLineKind.Mapped, 0.00m, withPrior ? 3.00m : null),
                View("PROFIT", "t:Profit", AnnualReportLineKind.Total, 0.00m, withPrior ? 0.00m : null, required: true),
            ]),
        ],
        new AnnualReportFiler("Demo", Registration, "EE"),
        On);

    [Fact]
    public void Decision15_facts_follow_statement_and_line_order_current_before_prior_and_skip_zeros_unless_required()
    {
        var facts = AnnualReportXbrl.Facts(FormatInput(withPrior: true));

        Assert.Equal(
            [
                "t:Cash@CY_END=10.00",
                "t:YearResult@CY_END[t:ScopeAxis=t:Separate]=5.00", "t:YearResult@PY_END[t:ScopeAxis=t:Separate]=7.00",
                "t:Assets@CY_END=0.00", "t:Assets@PY_END=0.00",
                "t:OtherIncome@PY=3.00",
                "t:Profit@CY=0.00", "t:Profit@PY=0.00",
            ],
            facts.Select(f => $"{f.Element}@{f.ContextBase}{(f.Members.Count == 0 ? "" : "[" + string.Join(";", f.Members.Select(m => m.Dimension + "=" + m.Member)) + "]")}={Amount(f.Value)}"));
    }

    [Fact]
    public void Decision15_a_column_that_does_not_exist_has_no_facts_even_for_required_lines()
    {
        var facts = AnnualReportXbrl.Facts(FormatInput(withPrior: false));

        Assert.DoesNotContain(facts, f => f.ContextBase is XbrlContextBases.PriorEnd or XbrlContextBases.Prior);
        Assert.Equal(["t:Cash", "t:YearResult", "t:Assets", "t:Profit"], facts.Select(f => f.Element));
    }

    private static XbrlInstance Instance(XbrlPeriod? prior, params XbrlFact[] facts) => new(
        "http://example.test/s.xsd",
        [new XbrlNamespace("t", TestAnnualReportModule.Namespace)],
        "http://example.test/id",
        "ID-1",
        new XbrlPeriod(Y2026, D(12, 31)),
        prior,
        facts);

    private static string Write(XbrlInstance instance)
    {
        var bytes = XbrlInstanceWriter.Write(instance);
        Assert.False(bytes.AsSpan().StartsWith(new byte[] { 0xEF, 0xBB, 0xBF }), "No BOM.");
        var text = new UTF8Encoding(false).GetString(bytes);
        Assert.DoesNotContain('\r', text);
        return text;
    }

    [Fact]
    public void Decision15_member_contexts_are_numbered_by_first_use_after_their_base_and_members_sorted_by_dimension()
    {
        XbrlMember[] b = [new("t:ZAxis", "t:Z1"), new("t:AAxis", "t:A1")];
        XbrlMember[] a = [new("t:ScopeAxis", "t:Separate")];
        var text = Write(Instance(
            new XbrlPeriod(Y2025, new DateOnly(2025, 12, 31)),
            new XbrlFact("t:One", XbrlContextBases.CurrentEnd, b, 1.00m),
            new XbrlFact("t:Two", XbrlContextBases.CurrentEnd, a, 2.00m),
            new XbrlFact("t:Three", XbrlContextBases.Current, [], 3.00m),
            new XbrlFact("t:Four", XbrlContextBases.CurrentEnd, b, 4.00m)));

        // No plain CY_END fact: only contexts some fact uses are written; no PY facts, no PY contexts.
        Assert.Equal(
            [("CY_END-2", "2026-12-31", "t:AAxis=t:A1;t:ZAxis=t:Z1"), ("CY_END-3", "2026-12-31", "t:ScopeAxis=t:Separate"), ("CY", "2026-01-01..2026-12-31", "")],
            Contexts(text));
        Assert.Equal([("t:One", "CY_END-2", "1.00"), ("t:Two", "CY_END-3", "2.00"), ("t:Three", "CY", "3.00"), ("t:Four", "CY_END-2", "4.00")], Facts(text));
        var root = XDocument.Parse(text).Root!;
        Assert.Equal(["xbrli", "link", "xlink", "iso4217", "xbrldi", "t"], root.Attributes().Where(x => x.IsNamespaceDeclaration).Select(x => x.Name.LocalName));
    }

    [Fact]
    public void Decision15_amounts_are_invariant_with_exactly_two_decimals_and_every_fact_has_unit_and_decimals()
    {
        var text = Write(Instance(
            null,
            new XbrlFact("t:A", XbrlContextBases.CurrentEnd, [], 1234567.5m),
            new XbrlFact("t:B", XbrlContextBases.CurrentEnd, [], -0.5m),
            new XbrlFact("t:C", XbrlContextBases.Current, [], 0m)));

        Assert.Equal(["1234567.50", "-0.50", "0.00"], Facts(text).Select(f => f.Value));
        var root = XDocument.Parse(text).Root!;
        Assert.All(root.Elements().Where(e => e.Name.Namespace == TestAnnualReportModule.Namespace), f =>
            Assert.Equal(("EUR", "2"), ((string?)f.Attribute("unitRef"), (string?)f.Attribute("decimals"))));
        Assert.Equal(["xbrli", "link", "xlink", "iso4217", "t"], root.Attributes().Where(x => x.IsNamespaceDeclaration).Select(x => x.Name.LocalName));
        Assert.Equal(
            [Link + "schemaRef", Xbrli + "context", Xbrli + "context", Xbrli + "unit", XName.Get("A", TestAnnualReportModule.Namespace)],
            root.Elements().Take(5).Select(e => e.Name));
    }

    [Fact]
    public void Decision15_the_writer_escapes_text_and_writes_the_same_bytes_for_the_same_instance()
    {
        var instance = Instance(null, new XbrlFact("t:A", XbrlContextBases.Current, [], 1m)) with { EntityIdentifier = "A<&>\"B" };

        var text = Write(instance);

        Assert.Equal("A<&>\"B", XDocument.Parse(text).Root!.Descendants(Xbrli + "identifier").First().Value);
        Assert.Equal(XbrlInstanceWriter.Write(instance), XbrlInstanceWriter.Write(instance));
    }
}
