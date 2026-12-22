using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Reporting.Tests.AnnualReports.ArFilingData;
using static NewDay.Modules.Reporting.Tests.AnnualReports.ArTestData;
using static NewDay.Modules.Reporting.Tests.ReportingTestData;

namespace NewDay.Modules.Reporting.Tests.AnnualReports;

/// <summary>
/// AR65 with decision 9 (docs/specs/annual-report.md, #89): the filing asks the company's bound line rule like the read, so a
/// company with an outside rule can file, and what the rule refuses is refused here too.
/// </summary>
public sealed class ArFilingRuleTests
{
    private const string LineSlot = "reporting.annual-report-line";

    [Fact]
    public async Task AR65_the_filing_follows_a_bound_line_rule_and_not_the_company_row_it_overrides()
    {
        // The company maps the bank to RECEIVABLES; the bound rule puts it on CASH.
        var kernel = Givens(new ArSetup(Extra: [new TestLineRuleModule()]));
        Run(kernel, new SetAnnualReportMapping(Id(), Definition, [new(Bank, "RECEIVABLES")]));
        var unbound = await CurrentFileAsync(kernel);
        Run(kernel, new SetRuleBinding(Id(), LineSlot, TestLineRuleModule.Provider));
        var file = await CurrentFileAsync(kernel);
        Assert.NotEqual(unbound.Sha256, file.Sha256);

        var filed = Filed(SimulateThenFile(kernel, FilingOf(file.Sha256)));

        Assert.Equal((file.Content, file.Sha256), (filed.Content, filed.Sha256));
    }

    [Fact]
    public void AR27_a_rule_answer_on_the_wrong_statement_refuses_the_filing()
    {
        var kernel = Givens(new ArSetup(Extra: [new TestLineRuleModule(mapRevenueToCash: true)]));
        Run(kernel, new SetRuleBinding(Id(), LineSlot, TestLineRuleModule.Provider));

        var error = Refused(kernel, FilingOf(OtherHash));

        Assert.Equal(KernelErrorCodes.RuleResultInvalid, error.Code);
    }
}
