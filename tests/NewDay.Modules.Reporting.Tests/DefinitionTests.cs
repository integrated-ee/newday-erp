using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using static NewDay.Modules.Reporting.Tests.ReportingTestData;

namespace NewDay.Modules.Reporting.Tests;

/// <summary>
/// Spec docs/specs/slice-4/reporting.md section 1 (R1–R13): <c>reporting.define-report</c> saves a versioned
/// definition and refuses malformed ones. Every scenario runs through <see cref="Scenario"/>, which also proves that
/// simulate returns what execute does and writes nothing (K3).
/// </summary>
public sealed class DefinitionTests
{
    private static Scenario Chart() => Scenario.For(AllModules()).GivenExecuted(Setup());

    private static readonly StreamId PlRecord = ReportingStreams.Definition(Company, "PL");

    private static ReportDefinitionState StateOf(DefineReport c) => new(c.Code, c.Name, c.Rows, c.Columns, c.Coverage, c.BalanceCheck, c.Translations);

    [Fact]
    public void R1_define_report_saves_version_1_with_exactly_the_definition()
    {
        var command = Pl();
        var result = Chart().When(command);

        Assert.True(result.Executed.Committed && result.Executed.Succeeded, Json(result.Executed.Errors));
        var saved = Assert.Single(result.Executed.Records);
        Assert.Equal(PlRecord, saved.Record);
        Assert.Equal(1, saved.Version);
        Assert.Equal(Json(StateOf(command)), Json(saved.State));

        // The simulation previewed the same version and state (and Scenario proved it saved nothing).
        var previewed = Assert.Single(result.Simulated.Records);
        Assert.Equal((PlRecord, 1L, Json(StateOf(command))), (previewed.Record, previewed.Version, Json(previewed.State)));
        Assert.Equal(Json(StateOf(command)), Json(result.Kernel.State<ReportDefinitionState>(PlRecord)));
    }

    [Fact]
    public void R1_the_record_key_is_the_company_and_the_code()
    {
        Assert.Equal("reporting.definition", PlRecord.Category);
        Assert.Equal(Company.Value.ToString("D") + ":PL", PlRecord.Key);
    }

    [Fact]
    public void R2_defining_the_same_code_again_makes_version_2_and_keeps_version_1()
    {
        var v1 = Pl(name: "P and L");
        var v2 = Pl(name: "Profit and loss");
        var result = Chart().GivenExecuted(v1).When(v2);

        var saved = Assert.Single(result.Executed.Records);
        Assert.Equal(2, saved.Version);
        Assert.Equal("Profit and loss", Assert.IsType<ReportDefinitionState>(saved.State).Name);

        var versions = result.Kernel.RecordVersions.Where(v => v.Record == PlRecord).OrderBy(v => v.Version).ToArray();
        Assert.Equal([1L, 2L], versions.Select(v => v.Version));
        Assert.Equal(Json(StateOf(v1)), Json(versions[0].State));
        Assert.Equal(Json(StateOf(v1)), Json(result.Kernel.LoadVersion(PlRecord, 1).State));
    }

    [Fact]
    public void R3_the_same_command_again_is_a_duplicate_with_one_version()
    {
        var kernel = WithChart();
        var command = Pl();
        var first = kernel.Execute(TestContexts.Default, CommandPlan.Of(command));
        var again = kernel.Execute(TestContexts.Default, CommandPlan.Of(command));

        Assert.True(first.Committed && first.Succeeded, Json(first.Errors));
        Assert.True(again.Duplicate);
        Assert.Single(kernel.RecordVersions, v => v.Record == PlRecord);
    }

    [Theory]
    [InlineData("pl")]
    [InlineData("")]
    [InlineData("ABCDEFGHIJKLMNOPQRSTU")]
    [InlineData("P L")]
    [InlineData("P.L")]
    public void R4_a_malformed_report_code_is_refused(string code) =>
        Chart().When(Pl() with { Code = code }).ThenRefused(ReportingErrors.CodeInvalid, "code");

    [Theory]
    [InlineData("PL-2026_A")]
    [InlineData("ABCDEFGHIJKLMNOPQRST")]
    public void R4_codes_with_dashes_underscores_and_20_characters_are_fine(string code)
    {
        var result = Chart().When(Pl() with { Code = code });
        Assert.True(result.Executed.Succeeded, Json(result.Executed.Errors));
        Assert.Equal(ReportingStreams.Definition(Company, code), Assert.Single(result.Executed.Records).Record);
    }

    [Theory]
    [InlineData("TB")]
    [InlineData("IS")]
    [InlineData("BS")]
    public void R4_a_standard_report_code_is_reserved(string code) =>
        Chart().When(Pl() with { Code = code }).ThenRefused(ReportingErrors.CodeReserved, "code");

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void R4_a_report_needs_a_name(string name) =>
        Chart().When(Pl() with { Name = name }).ThenRefused(ReportingErrors.NameRequired, "name");

    [Fact]
    public void R5_a_report_needs_rows_and_columns()
    {
        Chart().When(Pl() with { Rows = [] }).ThenRefused(ReportingErrors.NoRows, "rows");
        Chart().When(Pl() with { Columns = [] }).ThenRefused(ReportingErrors.NoColumns, "columns");
    }

    [Theory]
    [InlineData("1A")]
    [InlineData("a")]
    [InlineData("A-B")]
    [InlineData("")]
    [InlineData("ABCDEFGHIJKLMNOPQRSTU")]
    public void R6_a_malformed_row_code_is_refused(string code) =>
        Chart().When(Define("X", [AccountsRow("REV", "3*"), AccountsRow(code, "4*")], [Column("P")]))
            .ThenRefused(ReportingErrors.LineCodeInvalid, "rows[1].code");

    [Fact]
    public void R6_a_malformed_column_code_is_refused() =>
        Chart().When(Define("X", [AccountsRow("REV", "3*")], [Column("P"), Column("C 1")]))
            .ThenRefused(ReportingErrors.LineCodeInvalid, "columns[1].code");

    [Fact]
    public void R6_codes_must_be_unique_among_rows_and_among_columns()
    {
        Chart().When(Define("X", [AccountsRow("REV", "3*"), AccountsRow("REV", "4*")], [Column("P")]))
            .ThenRefused(ReportingErrors.DuplicateCode, "rows[1].code");
        Chart().When(Define("X", [AccountsRow("REV", "3*")], [Column("P"), Column("P", ReportColumnType.Balance)]))
            .ThenRefused(ReportingErrors.DuplicateCode, "columns[1].code");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("1000...1999")]
    [InlineData("1999..1000")]
    [InlineData("category:Assets")]
    [InlineData("10 00")]
    [InlineData(",")]
    [InlineData("1000..")]
    [InlineData("..1999")]
    public void R7_an_account_row_needs_a_valid_selector(string? selector) =>
        Chart().When(Define("X", [AccountsRow("REV", "3*"), new ReportRowDefinition("BAD", "Bad", ReportRowType.Accounts, Accounts: selector)], [Column("P")]))
            .ThenRefused(ReportingErrors.SelectorInvalid, "rows[1].accounts");

    [Theory]
    [InlineData("1000..1999, 2410")]
    [InlineData("24*")]
    [InlineData("category:asset,category:Liability")]
    [InlineData("*")]
    [InlineData("1200")]
    public void R7_valid_selectors_are_accepted(string selector)
    {
        var result = Chart().When(Define("X", [AccountsRow("A", selector)], [Column("P")]));
        Assert.True(result.Executed.Succeeded, Json(result.Executed.Errors));
    }

    [Fact]
    public void R7_a_selector_on_a_formula_or_heading_row_is_refused()
    {
        Chart().When(Define("X", [AccountsRow("REV", "3*"), new ReportRowDefinition("F", "F", ReportRowType.Formula, Accounts: "4*", Formula: "REV")], [Column("P")]))
            .ThenRefused(ReportingErrors.SelectorInvalid, "rows[1].accounts");
        Chart().When(Define("X", [new ReportRowDefinition("H", "H", ReportRowType.Heading, Accounts: "4*"), AccountsRow("REV", "3*")], [Column("P")]))
            .ThenRefused(ReportingErrors.SelectorInvalid, "rows[0].accounts");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("REV -")]
    [InlineData("(REV")]
    [InlineData("REV EXP")]
    [InlineData("sum(REV..)")]
    [InlineData("max(REV)")]
    [InlineData("REV + * EXP")]
    [InlineData("divnz(REV)")]
    public void R8_a_formula_row_needs_a_formula_that_parses(string? formula) =>
        Chart().When(Define("X", [AccountsRow("REV", "3*"), AccountsRow("EXP", "4*"), new ReportRowDefinition("NET", "Net", ReportRowType.Formula, Formula: formula)], [Column("P")]))
            .ThenRefused(ReportingErrors.FormulaInvalid, "rows[2].formula");

    [Fact]
    public void R8_a_total_row_needs_a_formula_too_and_an_account_row_may_not_have_one()
    {
        Chart().When(Define("X", [AccountsRow("REV", "3*"), new ReportRowDefinition("T", "T", ReportRowType.Total)], [Column("P")]))
            .ThenRefused(ReportingErrors.FormulaInvalid, "rows[1].formula");
        Chart().When(Define("X", [new ReportRowDefinition("REV", "R", ReportRowType.Accounts, Accounts: "3*", Formula: "1")], [Column("P")]))
            .ThenRefused(ReportingErrors.FormulaInvalid, "rows[0].formula");
    }

    [Fact]
    public void R8_a_formula_column_needs_a_formula_and_another_column_may_not_have_one()
    {
        Chart().When(Define("X", [AccountsRow("REV", "3*")], [Column("P"), new ReportColumnDefinition("F", "F", ReportColumnType.Formula)]))
            .ThenRefused(ReportingErrors.FormulaInvalid, "columns[1].formula");
        Chart().When(Define("X", [AccountsRow("REV", "3*")], [Column("P"), new ReportColumnDefinition("Q", "Q", ReportColumnType.NetChange, Formula: "P")]))
            .ThenRefused(ReportingErrors.FormulaInvalid, "columns[1].formula");
    }

    [Theory]
    [InlineData("REV - EXP")]
    [InlineData("-REV + (EXP * 2) / 4")]
    [InlineData("sum(REV..EXP)")]
    [InlineData("sum(REV, EXP)")]
    [InlineData("abs(REV) - divnz(REV, EXP) * 100.5")]
    [InlineData("REV-EXP")]
    public void R8_well_formed_formulas_are_accepted(string formula)
    {
        var result = Chart().When(Define("X", [AccountsRow("REV", "3*"), AccountsRow("EXP", "4*"), FormulaRow("NET", formula)], [Column("P")]));
        Assert.True(result.Executed.Succeeded, Json(result.Executed.Errors));
    }

    [Fact]
    public void R9_a_formula_naming_an_unknown_row_a_heading_or_an_unknown_column_is_refused()
    {
        Chart().When(Define("X", [AccountsRow("REV", "3*"), FormulaRow("NET", "REV - XYZ")], [Column("P")]))
            .ThenRefused(ReportingErrors.FormulaUnknownCode, "rows[1].formula");
        Chart().When(Define("X", [Heading("H"), AccountsRow("REV", "3*"), FormulaRow("NET", "REV - H")], [Column("P")]))
            .ThenRefused(ReportingErrors.FormulaUnknownCode, "rows[2].formula");
        Chart().When(Define("X", [AccountsRow("REV", "3*")], [Column("P"), FormulaColumn("V", "P - Q")]))
            .ThenRefused(ReportingErrors.FormulaUnknownCode, "columns[1].formula");
        // A row code is not a column code: P names a column, not a row.
        Chart().When(Define("X", [AccountsRow("REV", "3*"), FormulaRow("NET", "P")], [Column("P")]))
            .ThenRefused(ReportingErrors.FormulaUnknownCode, "rows[1].formula");
    }

    [Fact]
    public void R10_circular_formulas_are_refused()
    {
        var circle = Chart().When(Define("X", [AccountsRow("REV", "3*"), FormulaRow("A", "B + 1"), FormulaRow("B", "A * 2")], [Column("P")]))
            .ThenRefused(ReportingErrors.FormulaCircular);
        Assert.Contains(circle.Executed.Errors, e => e.Code == ReportingErrors.FormulaCircular && e.Field is "rows[1].formula" or "rows[2].formula");

        Chart().When(Define("X", [AccountsRow("REV", "3*"), FormulaRow("A", "A")], [Column("P")]))
            .ThenRefused(ReportingErrors.FormulaCircular, "rows[1].formula");
        Chart().When(Define("X", [AccountsRow("REV", "3*")], [Column("P"), FormulaColumn("V", "W"), FormulaColumn("W", "V + P")]))
            .ThenRefused(ReportingErrors.FormulaCircular);
    }

    [Fact]
    public void R10_a_formula_may_name_a_formula_row_further_down_when_there_is_no_circle()
    {
        var result = Chart().When(Define("X", [AccountsRow("REV", "3*"), FormulaRow("A", "B + 1"), FormulaRow("B", "REV * 2")], [Column("P")]));
        Assert.True(result.Executed.Succeeded, Json(result.Executed.Errors));
    }

    [Fact]
    public void R11_a_balance_sheet_coverage_names_each_account_no_row_maps()
    {
        var result = Chart().When(Define("BSX", [AccountsRow("A", "1000..1999"), AccountsRow("L", "2100..2499")], [Column("B", ReportColumnType.Balance)], ReportCoverage.BalanceSheet))
            .ThenRefused(ReportingErrors.AccountNotCovered, "rows");

        var missing = result.Executed.Errors.Where(e => e.Code == ReportingErrors.AccountNotCovered).Select(e => e.Args?["account"]).ToArray();
        Assert.Equal(["2900"], missing); // income and expense accounts are not the balance sheet's
    }

    [Fact]
    public void R11_an_account_two_rows_map_is_refused_on_the_second_row()
    {
        var result = Chart().When(Define("BSX", [AccountsRow("A", "1*"), AccountsRow("R", "1200"), AccountsRow("L", "2*")], [Column("B", ReportColumnType.Balance)], ReportCoverage.BalanceSheet))
            .ThenRefused(ReportingErrors.AccountCoveredTwice, "rows[1].accounts");

        var twice = Assert.Single(result.Executed.Errors, e => e.Code == ReportingErrors.AccountCoveredTwice);
        Assert.Equal("1200", twice.Args?["account"]);
        Assert.DoesNotContain(result.Executed.Errors, e => e.Code == ReportingErrors.AccountNotCovered);
    }

    [Fact]
    public void R11_formula_and_total_rows_map_no_account()
    {
        var result = Chart().When(Define("BSX", [AccountsRow("A", "1*"), AccountsRow("L", "21*,24*"), FormulaRow("T", "A + L", ReportRowType.Total)], [Column("B", ReportColumnType.Balance)], ReportCoverage.BalanceSheet))
            .ThenRefused(ReportingErrors.AccountNotCovered, "rows");
        Assert.Equal(["2900"], result.Executed.Errors.Select(e => e.Args?["account"]));
    }

    [Fact]
    public void R11_income_statement_coverage_ignores_balance_sheet_accounts_and_all_needs_every_account()
    {
        var income = Chart().When(Define("ISX", [AccountsRow("I", "3*"), AccountsRow("E", "4*")], [Column("P")], ReportCoverage.IncomeStatement));
        Assert.True(income.Executed.Succeeded, Json(income.Executed.Errors));

        var all = Chart().When(Define("ALL", [AccountsRow("I", "3*"), AccountsRow("E", "4*")], [Column("P")], ReportCoverage.All))
            .ThenRefused(ReportingErrors.AccountNotCovered, "rows");
        Assert.Equal(
            ["1000", "1200", "2100", "2410", "2900"],
            all.Executed.Errors.Where(e => e.Code == ReportingErrors.AccountNotCovered).Select(e => e.Args?["account"]).Order(StringComparer.Ordinal));

        var everything = Chart().When(Define("ALL", [AccountsRow("ALLACC", "*")], [Column("P")], ReportCoverage.All));
        Assert.True(everything.Executed.Succeeded, Json(everything.Executed.Errors));
    }

    [Fact]
    public void R11_a_covered_definition_is_saved()
    {
        var result = Chart().When(Define("BSX", [AccountsRow("A", "1*"), AccountsRow("L", "2*")], [Column("B", ReportColumnType.Balance)], ReportCoverage.BalanceSheet));
        Assert.True(result.Executed.Succeeded, Json(result.Executed.Errors));
        Assert.Equal(ReportCoverage.BalanceSheet, Assert.IsType<ReportDefinitionState>(Assert.Single(result.Executed.Records).State).Coverage);
    }

    [Fact]
    public async Task R12_an_account_created_after_the_definition_is_listed_as_unmapped_in_each_run()
    {
        var kernel = WithChart();
        Given(kernel, Define("BSX", [AccountsRow("A", "1*"), AccountsRow("L", "2*")], [Column("B", ReportColumnType.Balance)], ReportCoverage.BalanceSheet));
        Given(kernel, Account("1300", "Prepayments", AccountCategory.Asset), Account("5000", "Odd asset", AccountCategory.Asset));

        var result = await Run(kernel, "BSX", Period(D(1, 1), D(3, 31)));

        Assert.Equal(["5000"], result.Checks.UnmappedAccounts);
        Assert.Empty(result.Checks.AccountsMappedTwice);
    }

    [Fact]
    public void R13_a_row_or_column_dimension_filter_must_name_a_global_dimension()
    {
        Chart().When(Define("X", [AccountsRow("REV", "3*", dimension: new DimensionFilter("NOPE", "X"))], [Column("P")]))
            .ThenRefused(ReportingErrors.DimensionNotFound, "rows[0].dimension.dimension");
        Chart().When(Define("X", [AccountsRow("REV", "3*", dimension: new DimensionFilter("PROJ", "P1"))], [Column("P")]))
            .ThenRefused(ReportingErrors.DimensionNotGlobal, "rows[0].dimension.dimension");
        Chart().When(Define("X", [AccountsRow("REV", "3*")], [Column("P"), Column("Q", dimension: new DimensionFilter("PROJ", "P1"))]))
            .ThenRefused(ReportingErrors.DimensionNotGlobal, "columns[1].dimension.dimension");
        Chart().When(Define("X", [AccountsRow("REV", "3*")], [Column("P", dimension: new DimensionFilter("NOPE", "X"))]))
            .ThenRefused(ReportingErrors.DimensionNotFound, "columns[0].dimension.dimension");
    }

    [Fact]
    public void Every_reporting_error_code_has_an_english_and_an_estonian_text()
    {
        var fields = typeof(ReportingErrors).GetFields().Where(f => f.IsLiteral).ToArray();
        Assert.True(fields.Length >= 20);
        foreach (var field in fields)
        {
            var texts = field.GetCustomAttributes(typeof(TextAttribute), false).Cast<TextAttribute>().Select(t => t.Language).Order().ToArray();
            Assert.True(texts.SequenceEqual(["en", "et"]), $"{field.Name} needs [Text] in en and et.");
        }
    }
}
