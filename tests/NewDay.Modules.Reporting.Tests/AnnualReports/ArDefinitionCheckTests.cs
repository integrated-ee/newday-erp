using NewDay.Kernel;
using static NewDay.Modules.Reporting.Tests.AnnualReports.ArFilingData;
using static NewDay.Modules.Reporting.Tests.AnnualReports.ArTestData;
using static NewDay.Modules.Reporting.Tests.ReportingTestData;

namespace NewDay.Modules.Reporting.Tests.AnnualReports;

/// <summary>
/// docs/specs/annual-report.md decision 2 (#89): a total is a formula over other lines of its statement with <c>+ - *</c>,
/// <c>sum</c> and parentheses, "no division". A localization that offers anything else is told which line is wrong, in the
/// style of the report definition check (<c>report-definition.formula-invalid</c>, <c>.formula-circular</c>), because
/// the browser computes the same formulas and must never meet one the server alone understands.
/// </summary>
public sealed class ArDefinitionCheckTests
{
    private static AnnualReportDefinition With(params (string Line, string Formula)[] formulas) =>
        TestAnnualReportModule.WithFormulas(TestAnnualReportModule.Definition2020(), formulas.ToDictionary(f => f.Line, f => f.Formula, StringComparer.Ordinal));

    [Fact]
    public void Decision2_the_test_definitions_have_no_problem()
    {
        Assert.Empty(AnnualReportDefinitionCheck.Check(TestAnnualReportModule.Definition2020()));
        Assert.Empty(AnnualReportDefinitionCheck.Check(TestAnnualReportModule.Definition2027()));
        Assert.Empty(AnnualReportDefinitionCheck.Check(TestAnnualReportModule.OtherDefinition()));
    }

    [Theory]
    [InlineData("-CASH + RECEIVABLES")]
    [InlineData("((CASH - (RECEIVABLES + PAYABLES)) * 2)")]
    [InlineData("sum(CASH - RECEIVABLES, PAYABLES * 2)")]
    [InlineData("sum(RECEIVABLES..CASH)")]
    public void Decision2_every_formula_the_shared_cases_cover_is_accepted(string formula) =>
        Assert.Empty(AnnualReportDefinitionCheck.Check(With(("ASSETS", formula))));

    [Theory]
    [InlineData("CASH / 2")]
    [InlineData("(CASH + RECEIVABLES) / RECEIVABLES")]
    [InlineData("abs(CASH)")]
    [InlineData("CASH + sum(abs(RECEIVABLES), CASH)")]
    [InlineData("divnz(CASH, RECEIVABLES)")]
    [InlineData("CASH +")]
    [InlineData("(CASH")]
    [InlineData("CASH RECEIVABLES")]
    [InlineData("max(CASH)")]
    public void Decision2_a_total_with_a_formula_the_annual_report_does_not_have_is_refused_and_named(string formula)
    {
        var error = Assert.Single(AnnualReportDefinitionCheck.Check(With(("ASSETS", formula))));

        AssertError(error, AnnualReportErrors.FormulaInvalid, "statements[0].lines[2].formula", null, ("definition", "T-AR"), ("line", "ASSETS"), ("formula", formula));
        Assert.Contains("ASSETS", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Decision2_totals_in_a_circle_are_refused()
    {
        // EQUITY needs LIAB_EQ, which needs EQUITY; and a total of itself.
        var circle = AnnualReportDefinitionCheck.Check(With(("EQUITY", "CAPITAL + LIAB_EQ")));
        var itself = AnnualReportDefinitionCheck.Check(With(("PROFIT", "REVENUE + PROFIT")));

        Assert.NotEmpty(circle);
        Assert.All(circle, e =>
        {
            Assert.Equal(AnnualReportErrors.FormulaCircular, e.Code);
            Assert.Contains(e.Field, new[] { "statements[0].lines[7].formula", "statements[0].lines[8].formula" });
            Assert.Contains(Arg(e, "line"), new[] { "EQUITY", "LIAB_EQ" });
        });
        AssertError(Assert.Single(itself), AnnualReportErrors.FormulaCircular, "statements[1].lines[4].formula", null, ("definition", "T-AR"), ("line", "PROFIT"));
    }

    [Fact]
    public void Decision2_every_unusable_total_is_reported_not_only_the_first()
    {
        var errors = AnnualReportDefinitionCheck.Check(With(("ASSETS", "CASH / 2"), ("PROFIT", "abs(REVENUE)")));

        Assert.Equal(["ASSETS", "PROFIT"], errors.Select(e => Arg(e, "line")));
    }

    [Theory]
    [InlineData("ASSETS", "CASH / 2", AnnualReportErrors.FormulaInvalid)]
    [InlineData("ASSETS", "(CASH", AnnualReportErrors.FormulaInvalid)]
    [InlineData("PROFIT", "REVENUE + PROFIT", AnnualReportErrors.FormulaCircular)]
    public async Task Decision2_the_read_and_the_filing_refuse_an_unusable_definition_with_its_error(string line, string formula, string code)
    {
        var kernel = Givens(new ArSetup(new ArModuleOptions { Formulas = new Dictionary<string, string>(StringComparer.Ordinal) { [line] = formula } }));

        var read = Assert.Single(await RefusedAsync(() => Ar1(kernel)));
        var filing = Refused(kernel, FilingOf(OtherHash));

        Assert.Equal((code, line), (read.Code, Arg(read, "line")));
        Assert.Equal((read.Code, read.Field, Arg(read, "line")), (filing.Code, filing.Field, Arg(filing, "line")));
    }

    [Theory]
    [InlineData(AnnualReportErrors.FormulaInvalid)]
    [InlineData(AnnualReportErrors.FormulaCircular)]
    public void AR73_the_definition_errors_have_a_text_and_a_next_step_in_english_and_estonian(string code)
    {
        var field = Assert.Single(typeof(AnnualReportErrors).GetFields(), f => f.IsLiteral && (string?)f.GetRawConstantValue() == code);
        var texts = field.GetCustomAttributes(typeof(TextAttribute), false).Cast<TextAttribute>().ToDictionary(t => t.Language, t => t.Text, StringComparer.Ordinal);
        var steps = field.GetCustomAttributes(typeof(NextStepAttribute), false).Cast<NextStepAttribute>().ToDictionary(t => t.Language, t => t.Text, StringComparer.Ordinal);

        Assert.Equal(["en", "et"], texts.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(["en", "et"], steps.Keys.Order(StringComparer.Ordinal));
        Assert.All(texts.Values, t => Assert.Contains("{line}", t, StringComparison.Ordinal));
    }
}
