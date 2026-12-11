using NewDay.Kernel;
using static NewDay.Modules.Orders.Tests.NumberingRules.NumberingKit;
using static NewDay.Modules.Orders.Tests.NumberingRules.NumberingPersonKit;
using static NewDay.Modules.Orders.Tests.OrdersTestData;

namespace NewDay.Modules.Orders.Tests.NumberingRules;

/// <summary>
/// Invariant RDN215 of docs/specs/reservation-due-date-numbering-rules.md (decision 26, #549): only a person defines members
/// and continued series. Random defines (base or member codes, valid, invalid or null, <c>lastSequence</c> 0 to 1000) by
/// random actors (person, agent with a reason, plugin, system), submitted alone, in plans of two, as sync-reactor
/// follow-ups (<see cref="SeriesStepsToy"/>) and as schedule occurrences, on G-NUM in memory.
/// <para>
/// The oracle is decision 26, not the kernel: an execution by an agent or a plugin of a code containing "." or a
/// <c>lastSequence</c> above 0 is refused <c>number-series.needs-person</c> (field <c>code</c> for a member, else
/// <c>lastSequence</c>) at the first such step the person's run would reach, and writes nothing; every other execution
/// gives the person's outcome, which a twin world run by P alone decides (the same events, records, numbers and errors), with
/// the caller as the audit actor. A simulation by any actor gives exactly P's simulation, plus the warning on each step the
/// rule names (also a refused one). Nothing throws.
/// </para>
/// </summary>
public sealed class NumberingPersonPropertyTests
{
    private const int Seeds = 10;

    private const int ActionsPerSeed = 10;

    private static readonly string?[] Codes =
    [
        "RA", "RB", "RC", "RD", "SI", "PI", // bases, two of them existing
        "SI.2026", "SI.2027", "SO.SHOP", "XX.1", "RA.1", "SI.abcdefghijklmnopqrst", // members (valid)
        // invalid. A null code is not generated: a non-nullable member cannot be null on the API (the JSON contract refuses
        // it) and the kernel's fingerprint serializes commands strictly; PersonRequired with null is unit-tested.
        "SI.", ".X", "SI.a b", "SI.a.b", "", "A/B",
    ];

    private static readonly string[] PrefixPool = ["RA-", "RB-", "RC-", "Q-", "Q7", "X1-", "SI-", "SI-2026-", "SO-SHOP-", "SI-2027-", ""];

    private enum Path { Alone, Plan, FollowUp }

    private static readonly (string Name, CommandContext Context, bool Checked)[] Actors =
    [
        ("person", AsP, false),
        ("agent", G, true),
        ("plugin", Plugin, true),
        ("system", Sys, false),
    ];

    private static long NextLastSequence(Random rng) => rng.Next(4) switch
    {
        0 or 1 => 0,
        2 => rng.Next(1, 1001),
        _ => rng.Next(0, 1001),
    };

    private static DefineNumberSeries NextDefine(Random rng) =>
        DefineFrom(Codes[rng.Next(Codes.Length)], PrefixPool[rng.Next(PrefixPool.Length)], NextLastSequence(rng));

    /// <summary>Decision 26's rule for one define: the refusal's field, or null when it needs no person.</summary>
    private static string? PersonField(string? code, long lastSequence) =>
        code is not null && code.Contains('.', StringComparison.Ordinal) ? "code" : lastSequence > 0 ? "lastSequence" : null;

    /// <summary>The define a step decides: the command itself, or the follow-up a <c>toy.series-step</c> adds.</summary>
    private static (string? Code, long LastSequence)? DefineOf(Command command) => command switch
    {
        DefineNumberSeries d => (d.Code, d.LastSequence),
        _ => null,
    };

    [Fact]
    public void RDN215_only_a_person_defines_members_and_continued_series_on_every_path_and_simulation_is_the_persons_plus_the_warning()
    {
        for (var seed = 1; seed <= Seeds; seed++)
        {
            var rng = new Random(seed);
            var world = PersonWorld();
            var twin = PersonWorld();
            for (var i = 0; i < ActionsPerSeed; i++)
            {
                var (who, context, isChecked) = Actors[rng.Next(Actors.Length)];
                var path = (Path)rng.Next(3);
                Command[] commands = path switch
                {
                    Path.Alone => [NextDefine(rng)],
                    Path.Plan => [NextDefine(rng), NextDefine(rng)],
                    _ => [FollowUpOf(NextDefine(rng))],
                };
                var what = $"seed {seed}, action {i}: {who} {path} {string.Join("; ", commands.Select(c => c.ToString()))}";
                try
                {
                    Check(world, twin, context, isChecked, commands, what);
                }
                catch (Exception e) when (e is not Xunit.Sdk.XunitException)
                {
                    throw new Xunit.Sdk.XunitException($"{what} threw {e}");
                }
            }
        }
    }

    private static SeriesStep FollowUpOf(DefineNumberSeries define) => new(Id(), define.Code, define.Prefix, define.LastSequence);

    /// <summary>
    /// P's result as the caller's must equal it. For the system actor that is P's result without the archive gate's read of
    /// company A's archive record: docs/specs/company-archive.md (Model, "The gate"; decision 3) does not gate the system
    /// actor, and a read set lists only what a decision used (Model, "Reading"), so the system's steps never read the
    /// record, while P's, G's and the plugin's do. Everything else (events, records, numbers, errors, every other read)
    /// stays P's.
    /// </summary>
    private static ExecutionResult AsSeenBy(CommandContext caller, ExecutionResult byPerson)
    {
        if (caller.Actor.Kind != ActorKind.System)
        {
            return byPerson;
        }

        var archive = CompanyArchive.RecordOf(caller.Company);
        return byPerson with
        {
            Steps = [.. byPerson.Steps.Select(s => s with { Reads = [.. s.Reads.Where(r => r.Stream != archive)] })],
        };
    }

    private static void Check(NumWorld world, NumWorld twin, CommandContext context, bool isChecked, Command[] commands, string what)
    {
        var plan = CommandPlan.Of(commands);
        var footprint = Footprint(world.Kernel);
        var prefixes = Entries(Prefixes(world));

        // Simulations: P's and the caller's on the same state; neither writes.
        var byPerson = world.Kernel.Simulate(AsP, plan);
        var byCaller = world.Kernel.Simulate(context, plan);
        Assert.True(footprint == Footprint(world.Kernel), $"{what}: a simulation wrote.");
        Assert.True(Shape(AsSeenBy(context, byPerson)) == Shape(byCaller), $"{what}: the caller's simulation differs from P's.\nP: {Shape(byPerson)}\ncaller: {Shape(byCaller)}");
        Assert.True(byPerson.Steps.Count == byCaller.Steps.Count, what);

        // Which steps the rule names: each step that is a define (submitted or a follow-up), when the caller is checked.
        var named = byPerson.Steps.Select(s => isChecked && DefineOf(s.Command) is { } d ? PersonField(d.Code, d.LastSequence) : null).ToArray();
        for (var s = 0; s < byCaller.Steps.Count; s++)
        {
            var expected = named[s] is null ? WarningCodes(byPerson.Steps[s]) : [.. WarningCodes(byPerson.Steps[s]), NeedsPerson];
            Assert.True(
                expected.SequenceEqual(WarningCodes(byCaller.Steps[s])),
                $"{what}: step {s} warnings {Json(WarningCodes(byCaller.Steps[s]))}, expected {Json(expected)}.");
            if (named[s] is { } field)
            {
                var warning = byCaller.Steps[s].Warnings[^1];
                Assert.True((warning.Field, warning.Rule) == (field, PersonRequiredRule), $"{what}: step {s} warning {Json(warning)}.");
            }
        }

        // The first step the rule names that P's run reaches (P's run stops at its first refused step).
        var reached = byPerson.Steps.Count;
        var refusedAt = Array.FindIndex(named, f => f is not null);
        var executed = world.Kernel.Execute(context, plan);
        if (refusedAt >= 0 && refusedAt < reached)
        {
            Assert.False(executed.Committed, $"{what}: committed although step {refusedAt} needs a person.");
            var error = Assert.Single(executed.Errors);
            Assert.True(
                (error.Code, error.Field, error.Rule, error.Suggestion) == (NeedsPerson, named[refusedAt], PersonRequiredRule, null),
                $"{what}: refused with {Json(error)}.");
            Assert.True(executed.Steps.Count == refusedAt + 1, $"{what}: {executed.Steps.Count} steps ran; the refusal is at step {refusedAt}.");
            Assert.Empty(executed.Steps[refusedAt].Reads);
            Assert.Empty(executed.Numbers);
            Assert.True(footprint == Footprint(world.Kernel), $"{what}: a refusal wrote.");
            Assert.Equal(prefixes, Entries(Prefixes(world)));
            return;
        }

        // Every other execution gives P's outcome; the twin runs the same plan as P.
        var asPerson = twin.Kernel.Execute(AsP, plan);
        Assert.True(executed.Committed == asPerson.Committed, $"{what}: committed {executed.Committed}, P's {asPerson.Committed}: {Json(executed.Errors)} / {Json(asPerson.Errors)}");
        Assert.True(Shape(AsSeenBy(context, asPerson)) == Shape(executed), $"{what}: the outcome differs from P's.\nP: {Shape(asPerson)}\ncaller: {Shape(executed)}");
        Assert.Equal(Entries(Prefixes(twin)), Entries(Prefixes(world)));
        if (executed.Committed)
        {
            var audits = world.Kernel.Audit.Where(a => a.PlanId == executed.PlanId).ToArray();
            Assert.NotEmpty(audits);
            Assert.All(audits, a => Assert.Equal(context.Actor, a.Actor));
        }
    }

    [Fact]
    public async Task RDN215_schedule_occurrences_follow_the_same_rule()
    {
        // RDN215 "as schedule occurrences": the occurrence runs as the schedule's RunAs. Each case saves one schedule with one
        // define, as P or as G, in a world and as P in a twin, and runs the first occurrence: every saver with a member, a
        // continued base and a plain base (random codes, prefixes and last sequences of that kind), twice. Plugins are covered
        // on the other paths: whether a plugin may save a schedule is not this spec's (no scheduler scenario has one).
        string[] members = ["SI.2026", "SI.2027", "SO.SHOP", "XX.1", "SI."];
        string[] bases = ["RA", "RB", "RC", "SI"];
        var seed = 0;
        foreach (var saver in new[] { "person", "agent" })
        foreach (var kind in new[] { "member", "continued", "plain", "member", "continued", "plain" })
        {
            var rng = new Random(1000 + ++seed);
            var context = saver == "person" ? AsP : G;
            var define = kind switch
            {
                "member" => DefineFrom(members[rng.Next(members.Length)], PrefixPool[rng.Next(PrefixPool.Length)], NextLastSequence(rng)),
                "continued" => DefineFrom(bases[rng.Next(bases.Length)], PrefixPool[rng.Next(PrefixPool.Length)], rng.Next(1, 1001)),
                _ => DefineFrom(bases[rng.Next(bases.Length)], PrefixPool[rng.Next(PrefixPool.Length)], 0),
            };

            var what = $"seed {seed}: {saver} schedules {Json(define)}";
            var clock = new SeriesClock(Monday10);
            var w = PersonWorld(clock);
            var twinClock = new SeriesClock(Monday10);
            var twin = PersonWorld(twinClock);
            var step = DefineStep(define.Code, define.Prefix, define.LastSequence);
            var save = new CreateSchedule(Id(), "rdn215", "RDN215", [step], WeekdaysAt17Berlin, Enabled: true, Reason: "Property RDN215");
            Assert.True(w.Kernel.Execute(context, CommandPlan.Of(save)).Committed, what + ": the schedule must be saved.");
            Assert.True(twin.Kernel.Execute(AsP, CommandPlan.Of(save)).Committed, what + ": the twin's schedule must be saved.");
            var prefixes = Entries(Prefixes(w));
            var definition = Json(Definition(w, define.Code));

            clock.Now = FirstOccurrence;
            twinClock.Now = FirstOccurrence;
            var report = Assert.Single(await Runner(w, clock).RunDueAsync(context.Tenant, Ct));
            var asPerson = Assert.Single(await Runner(twin, twinClock).RunDueAsync(AsP.Tenant, Ct));

            var field = saver == "person" ? null : PersonField(define.Code, define.LastSequence);
            if (field is not null)
            {
                Assert.True(report.Outcome == ScheduleRunOutcome.Refused, $"{what}: {report.Outcome} {Json(report.Errors)}");
                var error = Assert.Single(report.Errors);
                Assert.True((error.Code, error.Field) == (NeedsPerson, field), $"{what}: {Json(error)}");
                Assert.Equal(definition, Json(Definition(w, define.Code)));
                Assert.Equal(prefixes, Entries(Prefixes(w)));
            }
            else
            {
                Assert.True(report.Outcome == asPerson.Outcome, $"{what}: {report.Outcome} {Json(report.Errors)}, P's {asPerson.Outcome} {Json(asPerson.Errors)}");
                Assert.Equal(Json(asPerson.Errors), Json(report.Errors));
                Assert.Equal(Json(Definition(twin, define.Code)), Json(Definition(w, define.Code)));
                Assert.Equal(Entries(Prefixes(twin)), Entries(Prefixes(w)));
            }
        }
    }
}
