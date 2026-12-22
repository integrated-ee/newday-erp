using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Reporting.Tests.AnnualReports.ArFilingData;
using static NewDay.Modules.Reporting.Tests.AnnualReports.ArTestData;

namespace NewDay.Modules.Reporting.Tests.AnnualReports;

/// <summary>
/// Issue #813 with the real command (the orchestrator's scenarios on #813): <c>annual-report.record-filing</c> is declared
/// person-only and keeps its code <c>annual-report.person-required</c>, rule <c>file-by-person</c>, no field (AR66). It
/// runs for a person signed in now, however long ago, and is refused, in simulate and execute and with nothing written,
/// for a person whose sign-in time is not known and for an agent or a plugin even with a sign-in time. The givens' clock
/// is fixed (<see cref="ArTestData.LaterAt"/>).
/// </summary>
public sealed class ArPersonOnlyTests
{
    /// <summary>The person signed in a day before the givens' clock stops.</summary>
    private static CommandContext SignedInPerson => TestContexts.SignedIn(LaterAt.AddDays(-1));

    [Fact]
    public async Task A_person_without_a_sign_in_time_cannot_record_the_filing()
    {
        // [SCENARIO] The hole of #813: a schedule or a follow-up runs as a person whose sign-in time is not known.
        var kernel = Givens();
        var file = await CurrentFileAsync(kernel);

        var error = Refused(kernel, FilingOf(file.Sha256), TestContexts.Default);

        Assert.Equal((AnnualReportErrors.PersonRequired, null, "file-by-person"), (error.Code, error.Field, error.Rule));
    }

    [Theory]
    [InlineData(ActorKind.Agent)]
    [InlineData(ActorKind.Plugin)]
    public async Task Anyone_but_a_person_is_refused_even_with_a_sign_in_time(ActorKind kind)
    {
        var kernel = Givens();
        var file = await CurrentFileAsync(kernel);
        var context = (kind == ActorKind.Agent ? TestContexts.AgentForUser : TestContexts.Default with { Actor = new Actor("test-" + kind, kind), OnBehalfOf = null })
            with { SignedInAt = LaterAt };

        var error = Refused(kernel, FilingOf(file.Sha256), context);

        Assert.Equal((AnnualReportErrors.PersonRequired, null, "file-by-person"), (error.Code, error.Field, error.Rule));
    }

    [Fact]
    public async Task A_person_signed_in_now_records_the_filing_in_simulate_and_execute()
    {
        // [SCENARIO] The positive case.
        var kernel = Givens();
        var file = await CurrentFileAsync(kernel);

        var filed = Filed(SimulateThenFile(kernel, FilingOf(file.Sha256), SignedInPerson));

        Assert.Equal((1, file.Sha256), (filed.FilingNo, filed.Sha256));
    }
}
