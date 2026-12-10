using NewDay.Kernel.Testing;
using static NewDay.Modules.Reporting.Tests.ReportingTestData;

namespace NewDay.Modules.Reporting.Tests;

/// <summary>
/// Spec docs/specs/slice-4/reporting.md R14 (review of #88: a 4,000-character nested formula overflowed the stack and
/// killed the server). A formula has at most 1,000 characters, 500 tokens and 32 levels of brackets and unary minus;
/// a definition at most 500 rows and 50 columns; a formula depends on a chain of at most 32 formulas. Each limit is
/// accepted at the bound and refused one over it, by <c>reporting.define-report</c> and by a preview alike.
/// </summary>
public sealed class LimitTests
{
    private static Scenario Chart() => Scenario.For(AllModules()).GivenExecuted(Setup());

    /// <summary>A definition with REV and EXP and a formula row NET with <paramref name="formula"/> (field rows[2].formula).</summary>
    private static DefineReport WithFormula(string formula) =>
        Define("LIM", [AccountsRow("REV", "3*"), AccountsRow("EXP", "4*"), FormulaRow("NET", formula)], [Column("P")]);

    /// <summary>"REV + REV + … " padded with spaces to exactly <paramref name="length"/> characters (about a third are tokens).</summary>
    private static string OfLength(int length)
    {
        var text = "REV";
        while (text.Length + 6 <= length)
        {
            text += " + REV";
        }

        return text.PadRight(length);
    }

    /// <summary>A formula of exactly <paramref name="tokens"/> tokens: "1+1+…+1", with a leading unary minus when the count is even.</summary>
    private static string OfTokens(int tokens)
    {
        var ones = (tokens + 1) / 2;
        var sum = string.Join("+", Enumerable.Repeat("1", ones));
        return tokens % 2 == 0 ? "-" + sum : sum;
    }

    private static string Brackets(int depth) => new string('(', depth) + "REV" + new string(')', depth);

    private static string Minuses(int depth) => new string('-', depth) + "REV";

    private static string Functions(int depth) => string.Concat(Enumerable.Repeat("abs(", depth)) + "REV" + new string(')', depth);

    private static string Mixed(int pairs) => string.Concat(Enumerable.Repeat("(-", pairs)) + "REV" + new string(')', pairs);

    private static async Task Accepted(DefineReport definition)
    {
        var result = Chart().When(definition);
        Assert.True(result.Executed.Succeeded, Json(result.Executed.Errors));
        var preview = await Reports(WithChart()).PreviewAsync(definition, March(KnownAt), Ct);
        Assert.Equal(definition.Code, preview.Code);
    }

    private static async Task Refused(DefineReport definition, string code, string field)
    {
        Chart().When(definition).ThenRefused(code, field);
        var refused = await Assert.ThrowsAsync<ReportException>(() => Reports(WithChart()).PreviewAsync(definition, March(KnownAt), Ct));
        Assert.Contains(refused.Errors, e => e.Code == code && e.Field == field);
    }

    private static readonly DateTimeOffset KnownAt = new(2026, 11, 1, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task R14_a_formula_of_1000_characters_is_accepted_and_1001_refused()
    {
        Assert.Equal(1000, OfLength(1000).Length);
        await Accepted(WithFormula(OfLength(1000)));
        await Refused(WithFormula(OfLength(1001)), ReportingErrors.FormulaInvalid, "rows[2].formula");
    }

    [Fact]
    public async Task R14_a_formula_column_has_the_same_length_limit() =>
        await Refused(
            Define("LIM", [AccountsRow("REV", "3*")], [Column("P"), FormulaColumn("F", "P" + new string(' ', 1000))]),
            ReportingErrors.FormulaInvalid,
            "columns[1].formula");

    [Fact]
    public async Task R14_a_formula_of_500_tokens_is_accepted_and_501_refused()
    {
        Assert.True(OfTokens(501).Length < 1000);
        await Accepted(WithFormula(OfTokens(500)));
        await Refused(WithFormula(OfTokens(501)), ReportingErrors.FormulaInvalid, "rows[2].formula");
    }

    [Fact]
    public async Task R14_brackets_nest_32_deep_and_not_33()
    {
        await Accepted(WithFormula(Brackets(32)));
        await Refused(WithFormula(Brackets(33)), ReportingErrors.FormulaInvalid, "rows[2].formula");
    }

    [Fact]
    public async Task R14_unary_minus_nests_32_deep_and_not_33()
    {
        await Accepted(WithFormula(Minuses(32)));
        await Refused(WithFormula(Minuses(33)), ReportingErrors.FormulaInvalid, "rows[2].formula");
    }

    [Fact]
    public async Task R14_function_brackets_and_mixed_nesting_count_too()
    {
        await Accepted(WithFormula(Functions(32)));
        await Refused(WithFormula(Functions(33)), ReportingErrors.FormulaInvalid, "rows[2].formula");
        await Accepted(WithFormula(Mixed(16)));
        await Refused(WithFormula(Mixed(17)), ReportingErrors.FormulaInvalid, "rows[2].formula");
    }

    [Theory]
    [InlineData(2000)]
    [InlineData(100_000)]
    public async Task R14_the_review_s_deeply_nested_formulas_are_refused_without_harming_the_process(int depth)
    {
        await Refused(WithFormula(Brackets(depth)), ReportingErrors.FormulaInvalid, "rows[2].formula");
        await Refused(WithFormula(Minuses(depth)), ReportingErrors.FormulaInvalid, "rows[2].formula");

        // The process is still fine: the next definition saves.
        await Accepted(WithFormula("REV - EXP"));
    }

    [Fact]
    public async Task R14_a_definition_has_at_most_500_rows()
    {
        ReportRowDefinition[] Rows(int n) => [.. Enumerable.Range(1, n).Select(i => AccountsRow("R" + i, "1000"))];

        await Accepted(Define("LIM", Rows(500), [Column("P")]));
        await Refused(Define("LIM", Rows(501), [Column("P")]), ReportingErrors.TooManyRows, "rows");
    }

    [Fact]
    public async Task R14_a_definition_has_at_most_50_columns()
    {
        ReportColumnDefinition[] Columns(int n) => [.. Enumerable.Range(1, n).Select(i => Column("C" + i))];

        await Accepted(Define("LIM", [AccountsRow("REV", "3*")], Columns(50)));
        await Refused(Define("LIM", [AccountsRow("REV", "3*")], Columns(51)), ReportingErrors.TooManyColumns, "columns");
    }

    /// <summary>REV, then F1 = REV, F2 = F1, …: Fk depends on a chain of k formulas.</summary>
    private static DefineReport Chain(int formulas) =>
        Define("LIM", [AccountsRow("REV", "3*"), .. Enumerable.Range(1, formulas).Select(i => FormulaRow("F" + i, i == 1 ? "REV" : "F" + (i - 1)))], [Column("P")]);

    [Fact]
    public async Task R14_a_formula_row_chain_is_32_deep_at_most()
    {
        await Accepted(Chain(32));
        await Refused(Chain(33), ReportingErrors.FormulaTooDeep, "rows[33].formula");
    }

    [Fact]
    public async Task R14_a_formula_column_chain_is_32_deep_at_most()
    {
        ReportColumnDefinition[] Columns(int n) =>
            [Column("P"), .. Enumerable.Range(1, n).Select(i => FormulaColumn("F" + i, i == 1 ? "P" : "F" + (i - 1)))];

        await Accepted(Define("LIM", [AccountsRow("REV", "3*")], Columns(32)));
        await Refused(Define("LIM", [AccountsRow("REV", "3*")], Columns(33)), ReportingErrors.FormulaTooDeep, "columns[33].formula");
    }

    [Fact]
    public async Task R14_a_chain_at_the_bound_still_computes()
    {
        var kernel = WithEntries();
        Given(kernel, Chain(32));

        var result = await Run(kernel, "LIM", March(KnownAt));

        Assert.Equal(-1000.00m, Amount(result, "F32", "P"));
    }
}
