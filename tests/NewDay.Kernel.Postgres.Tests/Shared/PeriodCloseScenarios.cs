using System.Globalization;
using CsCheck;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// #70 period close (spec docs/specs/slice-4/period-close.md §1, PC1–PC9, and the kernel invariants): modules report
/// close blockers through <see cref="PeriodSlots.CloseBlockers"/>; <c>period.close</c> refuses while a hard one remains
/// (<c>period.close-blocked</c> first, then each hard blocker's own error, sorted by code and subject) and records the
/// warnings on <see cref="PeriodClosed"/> otherwise; the simulation is the preview. On both kernels.
/// </summary>
public abstract class PeriodCloseScenarios(IKernelFactory factory, PropertyBudget budget)
{
    private static readonly DateOnly Oct1 = new(2026, 10, 1);
    private static readonly DateOnly Oct10 = new(2026, 10, 10);
    private static readonly DateOnly Oct31 = new(2026, 10, 31);
    private static readonly DateOnly Nov1 = new(2026, 11, 1);
    private static readonly DateOnly Nov10 = new(2026, 11, 10);
    private static readonly DateOnly Nov15 = new(2026, 11, 15);
    private static readonly DateOnly Nov30 = new(2026, 11, 30);

    private static Guid Id() => Guid.NewGuid();

    private static StreamId Calendar => Periods.Calendar(Ctx.Company);

    private static RaiseBlocker Hard(string code, string subject, DateOnly date, string owner = "a", string rule = "step-done", string suggestion = "close-test.clear") =>
        new(Id(), owner, code, true, subject, date, rule, suggestion);

    private static RaiseBlocker Warn(string code, string subject, DateOnly date, string owner = "a") =>
        new(Id(), owner, code, false, subject, date);

    private static RaisedBlocker Raised(RaiseBlocker r) => new(r.Owner, r.Code, r.Hard, r.Subject, r.Date, r.Rule, r.Suggestion);

    /// <summary>A kernel with modules A then B (or B then A), October and November open.</summary>
    private async Task<IKernelUnderTest> TwoMonthsAsync(bool bFirst = false)
    {
        IModule[] modules = bFirst ? [new CloseTestSecondModule(), new CloseTestModule()] : [new CloseTestModule(), new CloseTestSecondModule()];
        var kernel = await factory.StartAsync(modules);
        await kernel.GivenAsync(new OpenPeriod(Id(), Oct1, Oct31), new OpenPeriod(Id(), Nov1, Nov30));
        return kernel;
    }

    private static string Day(DateOnly d) => d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static IEnumerable<RaisedBlocker> Sorted(IEnumerable<RaisedBlocker> blockers) =>
        blockers.OrderBy(b => b.Code, StringComparer.Ordinal).ThenBy(b => b.Subject, StringComparer.Ordinal);

    /// <summary>
    /// What the spec says a close of [from, to] gives for these blockers in the period: the refusal's errors, or the
    /// <see cref="PeriodClosed"/> event with the sorted warnings (null when none).
    /// </summary>
    private static (IReadOnlyList<TypedError>? Errors, PeriodClosed? Event) Expected(DateOnly from, DateOnly to, IEnumerable<RaisedBlocker> inPeriod)
    {
        var sorted = Sorted(inPeriod).ToArray();
        var hard = sorted.Where(b => b.Hard).ToArray();
        var warnings = sorted.Where(b => !b.Hard).ToArray();
        if (hard.Length == 0)
        {
            return (null, new PeriodClosed(from, warnings.Length == 0 ? null : [.. warnings.Select(w => w.Error())]));
        }

        var first = hard[0].Error();
        var args = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["from"] = Day(from),
            ["to"] = Day(to),
            ["count"] = hard.Length.ToString(CultureInfo.InvariantCulture),
            ["blockers"] = string.Join(",", hard.Select(b => b.Code)),
        };
        if (warnings.Length > 0)
        {
            args["warnings"] = string.Join(",", warnings.Select(w => w.Code));
        }

        // The message is the kernel's own text; everything else of errors[0] is specified.
        var blocked = new TypedError(PeriodErrorCodes.CloseBlocked, "(message not compared)", "start", first.Rule, first.Suggestion, args);
        return ([blocked, .. hard.Select(b => b.Error())], null);
    }

    /// <summary>Asserts the close result is exactly what <see cref="Expected"/> says.</summary>
    private static void AssertClose(ExecutionResult result, DateOnly from, DateOnly to, IEnumerable<RaisedBlocker> inPeriod)
    {
        var (errors, closed) = Expected(from, to, inPeriod);
        if (closed is not null)
        {
            // Succeeded, not Committed: a simulation (the preview) succeeds without committing.
            Assert.True(result.Succeeded, $"The close must succeed, but was refused: {Canon.Json(result.Errors)}");
            var emitted = Assert.Single(result.Events);
            Assert.Equal(Calendar, emitted.Stream);
            Assert.Equal(Canon.Json(closed), Canon.Json(emitted.Event));
            return;
        }

        Assert.False(result.Succeeded || result.Committed, "A close with a hard blocker must be refused and not commit.");
        Assert.Empty(result.Events);
        Assert.Equal(errors!.Count, result.Errors.Count);
        var blocked = result.Errors[0];
        Assert.Equal(PeriodErrorCodes.CloseBlocked, blocked.Code);
        Assert.Equal(("start", errors[0].Rule), (blocked.Field, blocked.Rule));
        Assert.Equal(errors[0].Suggestion, blocked.Suggestion);
        Assert.Equal(Canon.Json(errors[0].Args), Canon.Json(blocked.Args));
        Assert.Equal(Canon.Json(errors.Skip(1).ToArray()), Canon.Json(result.Errors.Skip(1).ToArray()));
    }

    private static async Task<PeriodStatus> StatusAsync(IKernelUnderTest kernel, DateOnly start) =>
        Assert.Single((await kernel.StateAsync<PeriodCalendar>(Calendar))!.Periods, p => p.Start == start).Status;

    // ---- PC1–PC8 -----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task PC1_a_close_without_blockers_emits_period_closed_with_no_warnings()
    {
        // [SCENARIO] PC1: the event is the same as before #70 (warnings null), so old closes compare equal.
        await using var kernel = await TwoMonthsAsync();

        var result = await kernel.ExecuteAsync(new ClosePeriod(Id(), Nov1));

        Assert.Equal([new EmittedEvent(Calendar, new PeriodClosed(Nov1))], result.Events);
        Assert.Null(((PeriodClosed)result.Events[0].Event).Warnings);
        Assert.Equal(PeriodStatus.Closed, await StatusAsync(kernel, Nov1));
    }

    [Fact]
    public async Task PC2_one_hard_blocker_refuses_the_close_with_period_close_blocked_then_the_blockers_own_error()
    {
        // [SCENARIO] PC2: errors[0] carries the first blocker's field, rule and suggestion and every code in args;
        // errors[1] is the module's error exactly. Nothing is written; November stays open.
        await using var kernel = await TwoMonthsAsync();
        var raise = Hard("close-a.cost-pending", "ITEM-1", Nov10, rule: "cost-adjusted", suggestion: "cost.adjust");
        await kernel.GivenAsync(raise);
        var before = await Canon.StateAsync(kernel);

        var result = await kernel.ExecuteAsync(new ClosePeriod(Id(), Nov1));

        AssertClose(result, Nov1, Nov30, [Raised(raise)]);
        var blocked = result.Errors[0];
        Assert.Equal("cost-adjusted", blocked.Rule);
        Assert.Equal("cost.adjust", blocked.Suggestion?.Command);
        Assert.Equal("2026-11-01", blocked.Args!["from"]);
        Assert.Equal("2026-11-30", blocked.Args["to"]);
        Assert.Equal("1", blocked.Args["count"]);
        Assert.Equal("close-a.cost-pending", blocked.Args["blockers"]);
        Assert.False(blocked.Args.ContainsKey("warnings"), "There are no warnings, so the args must not name any.");
        Assert.Equal(Canon.Json(Raised(raise).Error()), Canon.Json(result.Errors[1]));
        Assert.Equal(before, await Canon.StateAsync(kernel));
        Assert.Equal(PeriodStatus.Open, await StatusAsync(kernel, Nov1));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PC3_blockers_of_several_modules_are_sorted_by_code_then_subject_whatever_the_module_order(bool bFirst)
    {
        // [SCENARIO] PC3: A reports close-b.zeta (Z) and the warning close-a.note; B reports close-a.alpha Y and X.
        // The first blocker is close-a.alpha X, though A registered first and X was raised last.
        await using var kernel = await TwoMonthsAsync(bFirst);
        RaiseBlocker[] raised =
        [
            Hard("close-b.zeta", "Z", Nov10, owner: "a", rule: "zeta-rule", suggestion: "close-test.zeta"),
            Hard("close-a.alpha", "Y", Nov10, owner: "b", rule: "alpha-y", suggestion: "close-test.alpha-y"),
            Warn("close-a.note", "N", Nov15, owner: "a"),
            Hard("close-a.alpha", "X", Nov15, owner: "b", rule: "alpha-x", suggestion: "close-test.alpha-x"),
        ];
        await kernel.GivenAsync(raised);

        var result = await kernel.ExecuteAsync(new ClosePeriod(Id(), Nov1));

        AssertClose(result, Nov1, Nov30, raised.Select(Raised));
        Assert.Equal(("alpha-x", "close-test.alpha-x"), (result.Errors[0].Rule, result.Errors[0].Suggestion?.Command));
        Assert.Equal("3", result.Errors[0].Args!["count"]);
        Assert.Equal("close-a.alpha,close-a.alpha,close-b.zeta", result.Errors[0].Args!["blockers"]);
        Assert.Equal("close-a.note", result.Errors[0].Args!["warnings"]);
        Assert.Equal(["X", "Y", "Z"], result.Errors.Skip(1).Select(e => e.Args!["subject"]));
    }

    [Fact]
    public async Task PC4_warnings_only_close_the_period_and_are_recorded_on_the_event_in_order()
    {
        // [SCENARIO] PC4: warnings never refuse; the event lists them sorted (memo before note).
        await using var kernel = await TwoMonthsAsync();
        RaiseBlocker[] raised = [Warn("close-a.note", "2", Nov10), Warn("close-a.memo", "1", Nov15, owner: "b")];
        await kernel.GivenAsync(raised);

        var result = await kernel.ExecuteAsync(new ClosePeriod(Id(), Nov1));

        AssertClose(result, Nov1, Nov30, raised.Select(Raised));
        var warnings = ((PeriodClosed)result.Events[0].Event).Warnings!;
        Assert.Equal(["close-a.memo", "close-a.note"], warnings.Select(w => w.Code));
        Assert.Equal(PeriodStatus.Closed, await StatusAsync(kernel, Nov1));
        Assert.Equal(Canon.Streams(await kernel.StreamsAsync()), Canon.Streams(await kernel.ReplayAsync()));
    }

    [Fact]
    public async Task PC5_the_simulation_is_the_preview_it_equals_the_execution_and_writes_nothing()
    {
        // [SCENARIO] PC5: simulate period.close shows the refusal; after the blocker is cleared it shows the event with
        // the warning, and executing then commits exactly that.
        await using var kernel = await TwoMonthsAsync();
        var hard = Hard("close-a.cost-pending", "ITEM-1", Nov10);
        var warning = Warn("close-a.note", "N", Nov10);
        await kernel.GivenAsync(hard, warning);
        var before = await Canon.StateAsync(kernel);

        var preview = await kernel.SimulateAsync(new ClosePeriod(Id(), Nov1));

        AssertClose(preview, Nov1, Nov30, [Raised(hard), Raised(warning)]);
        Assert.Equal(before, await Canon.StateAsync(kernel));
        var close = new ClosePeriod(Id(), Nov1);
        var refused = await kernel.ExecuteAsync(close);
        Assert.Equal(Canon.Json(preview.Errors), Canon.Json(refused.Errors));

        await kernel.GivenAsync(new ClearBlocker(Id(), hard.Code, hard.Subject));
        var cleared = new ClosePeriod(Id(), Nov1);
        var secondPreview = await kernel.SimulateAsync(cleared);
        AssertClose(secondPreview, Nov1, Nov30, [Raised(warning)]);
        var executed = await kernel.ExecuteAsync(cleared);
        Assert.Equal(Canon.Steps(secondPreview), Canon.Steps(executed));
        Assert.True(executed.Committed);
    }

    [Fact]
    public async Task PC6_the_slot_is_asked_for_the_period_being_closed_only()
    {
        // [SCENARIO] PC6: a blocker dated in October does not block November; it blocks October.
        await using var kernel = await TwoMonthsAsync();
        var october = Hard("close-a.cost-pending", "OCT", Oct10);
        await kernel.GivenAsync(october);

        var november = await kernel.ExecuteAsync(new ClosePeriod(Id(), Nov1));
        var octoberClose = await kernel.ExecuteAsync(new ClosePeriod(Id(), Oct1));

        AssertClose(november, Nov1, Nov30, []);
        AssertClose(octoberClose, Oct1, Oct31, [Raised(october)]);
    }

    [Fact]
    public async Task PC7_soft_close_and_reopen_are_never_blocked()
    {
        // [SCENARIO] PC7: soft close is the step before the close steps that must still post.
        await using var kernel = await TwoMonthsAsync();
        await kernel.GivenAsync(Hard("close-a.cost-pending", "ITEM-1", Nov10));

        var soft = await kernel.ExecuteAsync(new SoftClosePeriod(Id(), Nov1, ["x.y"]));
        var reopened = await kernel.ExecuteAsync(new ReopenPeriod(Id(), Nov1));

        Assert.Equal(Canon.Json(new PeriodSoftClosed(Nov1, ["x.y"])), Canon.Json(Assert.Single(soft.Events).Event));
        Assert.Equal([new EmittedEvent(Calendar, new PeriodReopened(Nov1))], reopened.Events);
    }

    [Fact]
    public async Task PC8_a_closed_or_unknown_period_is_refused_for_that_not_for_blockers()
    {
        // [SCENARIO] PC8: period.already-closed and period.not-found come before the blockers.
        await using var kernel = await TwoMonthsAsync();
        await kernel.GivenAsync(new ClosePeriod(Id(), Nov1), Hard("close-a.cost-pending", "ITEM-1", Nov10));

        var again = await kernel.ExecuteAsync(new ClosePeriod(Id(), Nov1));
        var unknown = await kernel.ExecuteAsync(new ClosePeriod(Id(), Nov15));

        var already = Assert.Single(again.Errors);
        Assert.Equal((PeriodErrorCodes.AlreadyClosed, "start"), (already.Code, already.Field));
        var notFound = Assert.Single(unknown.Errors);
        Assert.Equal((PeriodErrorCodes.NotFound, "start"), (notFound.Code, notFound.Field));
    }

    // ---- invariants ---------------------------------------------------------------------------------------------------

    private static readonly string[] Codes = ["close-a.alpha", "close-a.beta", "close-b.gamma"];
    private static readonly string[] Subjects = ["S1", "S2"];
    private static readonly DateOnly[] Dates = [Oct10, Oct31, Nov1, Nov15, Nov30];
    private static readonly DateOnly[] Starts = [Oct1, Nov1];

    private static readonly Gen<Command> RaiseGen =
        Gen.Select(Gen.OneOf(Codes), Gen.OneOf(Subjects), Gen.OneOf(Dates), Gen.Bool, Gen.OneOf("a", "b"), (code, subject, date, hard, owner) =>
            (Command)new RaiseBlocker(Guid.NewGuid(), owner, code, hard, subject, date, "rule-" + subject, "fix." + code.Replace('.', '-')));

    private static readonly Gen<Command> ClearGen =
        Gen.Select(Gen.OneOf(Codes), Gen.OneOf(Subjects), (code, subject) => (Command)new ClearBlocker(Guid.NewGuid(), code, subject));

    private static readonly Gen<Command> PeriodGen = Gen.OneOf(Starts).SelectMany(start => Gen.OneOf(
        Gen.Const<Command>(new ClosePeriod(Guid.Empty, start)),
        Gen.Const<Command>(new SoftClosePeriod(Guid.Empty, start, ["x.y"])),
        Gen.Const<Command>(new ReopenPeriod(Guid.Empty, start))));

    private static readonly Gen<Command[]> Sequences =
        Gen.Frequency((3, RaiseGen), (1, ClearGen), (3, PeriodGen)).Array[1, 20];

    [Fact]
    public Task Closing_never_succeeds_while_a_hard_blocker_exists_and_the_preview_equals_the_close() =>
        Check.SampleAsync(Sequences, async commands =>
        {
            // [SCENARIO] Invariants "closing never succeeds while a hard blocker exists" and "the preview equals what
            // close does": a test model of the raised blockers says, before each close, exactly what it must give.
            await using var kernel = await TwoMonthsAsync();
            var model = new List<RaisedBlocker>();
            var status = new Dictionary<DateOnly, PeriodStatus> { [Oct1] = PeriodStatus.Open, [Nov1] = PeriodStatus.Open };

            foreach (var template in commands)
            {
                var command = template with { CommandId = Guid.NewGuid() };
                var simulated = await kernel.SimulateAsync(command);
                var executed = await kernel.ExecuteAsync(command);
                Assert.Equal(Canon.Steps(simulated), Canon.Steps(executed));

                switch (command)
                {
                    case RaiseBlocker r:
                        model.RemoveAll(b => b.Code == r.Code && b.Subject == r.Subject);
                        model.Add(Raised(r));
                        break;
                    case ClearBlocker c:
                        model.RemoveAll(b => b.Code == c.Code && b.Subject == c.Subject);
                        break;
                    case ClosePeriod close when status[close.Start] == PeriodStatus.Closed:
                        Assert.Equal(PeriodErrorCodes.AlreadyClosed, Assert.Single(executed.Errors).Code);
                        break;
                    case ClosePeriod close:
                        var end = close.Start == Oct1 ? Oct31 : Nov30;
                        var inPeriod = model.Where(b => close.Start <= b.Date && b.Date <= end).ToArray();
                        AssertClose(executed, close.Start, end, inPeriod);
                        if (executed.Committed)
                        {
                            Assert.DoesNotContain(inPeriod, b => b.Hard);
                            status[close.Start] = PeriodStatus.Closed;
                        }

                        break;
                    case SoftClosePeriod soft when executed.Committed:
                        status[soft.Start] = PeriodStatus.SoftClosed;
                        break;
                    case ReopenPeriod reopen when executed.Committed:
                        status[reopen.Start] = PeriodStatus.Open;
                        break;
                }
            }

            Assert.Equal(Canon.Streams(await kernel.StreamsAsync()), Canon.Streams(await kernel.ReplayAsync()));
        }, iter: budget.Iterations, threads: budget.Threads);

    [Fact]
    public async Task PC9_a_blocker_committed_before_a_concurrent_close_always_refuses_it()
    {
        // [SCENARIO] PC9: the provider's reads are in the close's read set, so a blocker that commits between deciding
        // and committing the close reruns it. If both commit, the blocker came after the close.
        await using var kernel = await TwoMonthsAsync();
        for (var round = 0; round < budget.MaxLength; round++)
        {
            var subject = "R" + round.ToString(CultureInfo.InvariantCulture);
            var raise = Hard("close-a.race", subject, Nov10);
            var close = new ClosePeriod(Id(), Nov1);
            var results = await Task.WhenAll(
                Task.Run(() => kernel.ExecuteAsync(raise)),
                Task.Run(() => kernel.ExecuteAsync(close)));

            Assert.True(results[0].Committed, "Raising a blocker is never refused.");
            var log = await kernel.LogAsync();
            var raisedAt = Assert.Single(log, e => e.CommandId == raise.CommandId).Position;
            if (results[1].Committed)
            {
                var closedAt = Assert.Single(log, e => e.CommandId == close.CommandId).Position;
                Assert.True(closedAt < raisedAt, $"Round {round}: the close committed after a hard blocker it never saw.");
                await kernel.GivenAsync(new ReopenPeriod(Id(), Nov1));
            }
            else
            {
                Assert.Equal(PeriodErrorCodes.CloseBlocked, results[1].Errors[0].Code);
            }

            await kernel.GivenAsync(new ClearBlocker(Id(), raise.Code, subject));
        }
    }
}

public sealed class InMemoryPeriodCloseScenarios()
    : PeriodCloseScenarios(new InMemoryKernelFactory(), new PropertyBudget(Iterations: 100, MaxLength: 5, Threads: Environment.ProcessorCount));

[Collection(PostgresCollectionDefinition.Name)]
public sealed class PostgresPeriodCloseScenarios(PostgresServer server)
    : PeriodCloseScenarios(new PostgresKernelFactory(server), new PropertyBudget(Iterations: 8, MaxLength: 20, Threads: 1));
