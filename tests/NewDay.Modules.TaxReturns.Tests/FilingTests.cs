using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using static NewDay.Modules.TaxReturns.Tests.TaxReturnTestData;

namespace NewDay.Modules.TaxReturns.Tests;

/// <summary>
/// Spec slice-3/tax-returns §2 (K11–K17): the simulation is the preview of the exact file, the filing is refused when
/// the file changed since, a period is filed once (then amended), the typed errors of a filing, only a person files,
/// a nil return, and the period's state.
/// </summary>
public sealed class FilingTests
{
    [Fact]
    public void K11_the_simulation_is_exactly_the_filing_and_the_previewed_hash_files()
    {
        // [SCENARIO] K11: the person sees the return and the file in the simulation, then files that exact file.
        var kernel = NovemberKernel();

        var preview = Filed(Simulate(kernel, File(Test, November)));
        var result = Run(kernel, File(Test, November, expectedHash: preview.File.Hash));

        Assert.Equal(Json(preview), Json(Filed(result)));
        Assert.Equal(Sha256(preview.File.Content), preview.File.Hash);
    }

    [Fact]
    public void K11_simulate_and_execute_agree_through_the_scenario_runner()
    {
        // The DSL simulates, checks nothing changed, executes and compares both (design rule 3).
        Scenario.For(CoreModules())
            .As(DefaultContext)
            .GivenExecuted([NewCompany(), ApplyPack(), .. Parties(), .. NovemberDocuments()])
            .When(File(Test, November))
            .ThenEventsIn(TaxReturnStreams.Period(Company, Test, November), Filed(Simulate(NovemberKernel(), File(Test, November))));
    }

    [Fact]
    public void K12_a_file_that_changed_since_the_preview_is_refused()
    {
        // [SCENARIO] K12: a November invoice posted after the preview changes the file; filing with the old hash is refused.
        var kernel = NovemberKernel();
        var preview = Filed(Simulate(kernel, File(Test, November)));
        Run(kernel, Sale(CustomerD, Nov(28), Services(1m, 10.00m)));
        var log = kernel.Log.Count;

        var refused = Try(kernel, File(Test, November, expectedHash: preview.File.Hash));

        Assert.False(refused.Committed);
        var error = Assert.Single(refused.Errors);
        Assert.Equal((TaxReturnErrors.ReturnChanged, "expectedHash", "filed-as-previewed"), (error.Code, error.Field, error.Rule));
        Assert.Equal("vat.file-return", error.Suggestion?.Command);
        Assert.Equal(log, kernel.Log.Count);
        Assert.Null(Period(kernel, Test, November));
    }

    [Fact]
    public void K13_a_period_is_filed_once_and_a_retry_returns_the_stored_result()
    {
        // [SCENARIO] K13: a second vat.file-return is refused and points at vat.amend-return; the same command id again is
        // the kernel's duplicate (idempotent retry) and files nothing more.
        var kernel = NovemberKernel();
        var command = File(Test, November);
        var first = Run(kernel, command);

        var retry = kernel.Execute(TestContexts.Default, CommandPlan.Of(command));
        var again = Try(kernel, File(Test, November));

        Assert.True(retry.Duplicate);
        Assert.Equal(Json(Filed(first)), Json(Filed(retry)));
        var error = Assert.Single(again.Errors);
        Assert.Equal((TaxReturnErrors.AlreadyFiled, "periodStart", "vat.amend-return"), (error.Code, error.Field, error.Suggestion?.Command));
        Assert.Single(Period(kernel, Test, November)!.Filings);
    }

    public static TheoryData<string, string, string> Refusals() => new()
    {
        { "NOPE|2026-11-01|", TaxReturnErrors.ReturnUnknown, "returnCode" },
        { "TEST|2026-11-15|", TaxReturnErrors.PeriodStartInvalid, "periodStart" },
        { "TEST|2025-12-01|", TaxReturnErrors.PeriodBeforeDefinition, "periodStart" },
        { "TEST|2026-11-01|nope", TaxReturnErrors.ChannelUnknown, "channel" },
        { "KMD|2026-11-01|fake", TaxReturnErrors.ChannelUnknown, "channel" },
    };

    [Theory]
    [MemberData(nameof(Refusals))]
    public void K14_typed_errors_of_a_filing(string command, string code, string field)
    {
        // [SCENARIO] K14: unknown return; a date that starts no period; a period before the definition applies; an unknown
        // channel; a channel that does not carry the definition's format (fake carries test-json, KMD is kmd6).
        var parts = command.Split('|');
        var kernel = NovemberKernel();

        var refused = Try(kernel, File(parts[0], DateOnly.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture), parts[2].Length == 0 ? null : parts[2]));

        Assert.False(refused.Committed);
        Assert.Contains(refused.Errors, e => e.Code == code && e.Field == field);
        Assert.Equal(Json(refused.Errors), Json(Simulate(kernel, File(parts[0], DateOnly.Parse(parts[1], System.Globalization.CultureInfo.InvariantCulture), parts[2].Length == 0 ? null : parts[2])).Errors));
    }

    [Theory]
    [InlineData(ActorKind.Agent)]
    [InlineData(ActorKind.System)]
    [InlineData(ActorKind.Plugin)]
    public void K15_only_a_signed_in_person_files_or_amends(ActorKind kind)
    {
        // [SCENARIO] K15: an agent acting for a person, the system or a plugin may not file or amend; the person can.
        var kernel = NovemberKernel();
        var context = kind == ActorKind.Agent ? TestContexts.AgentForUser : As(kind);

        var file = Try(kernel, File(Test, November), context);
        Run(kernel, File(Test, November));
        var amend = Try(kernel, Amend(Test, November), context);

        foreach (var refused in new[] { file, amend })
        {
            Assert.False(refused.Committed);
            var error = Assert.Single(refused.Errors);
            Assert.Equal((TaxReturnErrors.PersonRequired, "file-by-person"), (error.Code, error.Rule));
        }
    }

    [Fact]
    public void K16_a_nil_return_is_filed_with_every_box_zero()
    {
        // [SCENARIO] K16: no December postings; the nil return must still be filed.
        var kernel = NovemberKernel();

        var filed = Filed(Run(kernel, File(Test, December)));

        Assert.All(filed.Return.Boxes, b => Assert.Equal((0.00m, 0), (b.Amount, b.Sources.Count)));
        Assert.All(filed.Return.Annexes, a => Assert.Empty(a.Rows));
        Assert.Equal(TaxPeriodStatus.Filed, Period(kernel, Test, December)!.Status);
    }

    [Fact]
    public void K17_the_period_state_after_filing()
    {
        // [SCENARIO] K17: status filed, one original filing filed by hand with the return and file as filed, no late documents.
        var kernel = NovemberKernel();
        var filed = Filed(Run(kernel, File(Test, November)));

        var period = Period(kernel, Test, November)!;

        Assert.Equal((Test, November, Nov(30), TaxPeriodStatus.Filed), (period.ReturnCode, period.Start, period.End, period.Status));
        var filing = Assert.Single(period.Filings);
        Assert.Equal(
            Json(new TaxReturnFiling(1, TaxFilingKind.Original, TaxFilingChannels.Manual, TaxFilingStatus.FiledByHand, null, [], filed.Return, filed.File, null, [])),
            Json(filing));
        Assert.Empty(period.LateDocuments);
        Assert.Null(Period(kernel, Test, October));
    }

    [Fact]
    public void Filing_one_return_does_not_file_another_return_of_the_same_period()
    {
        // The period is per return: filing TEST November leaves KMD November open.
        var kernel = NovemberKernel();
        Run(kernel, File(Test, November));

        Assert.Null(Period(kernel, Kmd, November));
        Assert.Equal(KmdReturn.Code, Filed(Run(kernel, File(Kmd, November))).ReturnCode);
    }
}
