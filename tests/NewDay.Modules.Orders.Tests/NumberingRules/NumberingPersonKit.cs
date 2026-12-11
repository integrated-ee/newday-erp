using System.Text.Json;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Orders.Tests.NumberingRules.NumberingKit;
using static NewDay.Modules.Orders.Tests.OrdersTestData;

namespace NewDay.Modules.Orders.Tests.NumberingRules;

/// <summary>A clock the test moves by hand (the scheduler's occurrences).</summary>
public sealed class SeriesClock(DateTimeOffset start) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = start;

    public override DateTimeOffset GetUtcNow() => Now;
}

/// <summary>Allows every schedule principal and builds its context, as identity does for a principal with the role.</summary>
public sealed class AllowingSchedulePrincipals : ISchedulePrincipals
{
    public Task<AccessDecision> AuthorizeAsync(TenantId tenant, CompanyId company, Actor runAs, Actor? onBehalfOf, string contractName, CancellationToken cancellationToken = default) =>
        Task.FromResult(AccessDecision.Allow(new CommandContext(tenant, company, runAs, OnBehalfOf: onBehalfOf)));
}

/// <summary>
/// The actors and helpers of section 9 of docs/specs/reservation-due-date-numbering-rules.md (decision 26, #549): person P
/// with <c>setup.admin</c>, agent G acting for P with a reason (G-CO, provenance-and-activity-log PV22), a plugin, the system,
/// and a second person Q who approves what G proposes. The worlds are G-NUM with the test module <c>toy.series-steps</c>
/// (<see cref="SeriesStepsToy"/>) and the scheduler.
/// </summary>
public static class NumberingPersonKit
{
    public const string NeedsPerson = "number-series.needs-person";

    public const string PersonRequiredRule = "person-required";

    /// <summary>Monday 9 Nov 2026, 10:00Z; the weekday 17:00 Berlin schedule is next due at 16:00Z the same day.</summary>
    public static readonly DateTimeOffset Monday10 = new(2026, 11, 9, 10, 0, 0, TimeSpan.Zero);

    /// <summary>Just after the first occurrence of <see cref="WeekdaysAt17Berlin"/>.</summary>
    public static readonly DateTimeOffset FirstOccurrence = new(2026, 11, 9, 16, 0, 30, TimeSpan.Zero);

    public static readonly Recurrence WeekdaysAt17Berlin = new("0 17 * * 1-5", "Europe/Berlin");

    /// <summary>Person P (setup.admin) in company A: the default test user.</summary>
    public static CommandContext AsP => Person;

    /// <summary>Agent G acting for P, with a reason.</summary>
    public static CommandContext G => TestContexts.AgentForUser;

    /// <summary>A plugin (a service client maps to Plugin; decision 26).</summary>
    public static CommandContext Plugin => Person with { Actor = new Actor("plugin-1", ActorKind.Plugin), OnBehalfOf = null };

    /// <summary>The system (the host, the seeds, the pack update worker).</summary>
    public static CommandContext Sys => HostContext(Company);

    /// <summary>Person Q, signed in at <paramref name="at"/>: approves what G proposes (four eyes: not the person G acts for, PE59).</summary>
    public static CommandContext Q(DateTimeOffset at) =>
        TestContexts.Default with { Actor = new Actor("ann", ActorKind.Person), OnBehalfOf = null, SignedInAt = at };

    /// <summary><c>number-series.define</c> with a last sequence.</summary>
    public static DefineNumberSeries DefineFrom(string? code, string prefix, long lastSequence, int width = 0) => new(Id(), code!, prefix, width, lastSequence);

    /// <summary>The modules of the section 9 worlds: the orders givens' modules, <c>toy.series-steps</c> and the scheduler.</summary>
    public static IModule[] Modules() => [.. TestModules(), new SeriesStepsToy(), new SchedulerModule()];

    /// <summary>G-NUM in company A on <paramref name="clock"/> (the system clock when null), with <c>toy.series-steps</c>.</summary>
    public static NumWorld PersonWorld(TimeProvider? clock = null)
    {
        var kernel = new InMemoryKernel(ModuleCatalog.Build(Modules()), clock);
        GivenNum(kernel, Company, Person);
        return new NumWorld(kernel, new NumberingSpy());
    }

    /// <summary>The definition state of <paramref name="code"/> in company A, or null.</summary>
    public static NumberSeriesState? Definition(NumWorld w, string code) =>
        w.Kernel.State<NumberSeriesState>(NumberSeries.Definition(Company, code));

    /// <summary>Draws the next number of <paramref name="series"/> as P (toy.series-draw); must commit.</summary>
    public static string DrawFrom(NumWorld w, string series) =>
        Drawn(Run(w.Kernel, new DrawFromSeries(Id(), series), AsP)).Value;

    /// <summary>
    /// What a simulation by another actor must equal (decision 26: "exactly the events, read set and records of P's"):
    /// per step the command, events, numbers, errors and read set (<see cref="NumberingKit.Outcome"/>), plus the records
    /// saved. Warnings are compared on their own.
    /// </summary>
    public static string Shape(ExecutionResult result) => Json(new
    {
        outcome = Outcome(result),
        records = result.Steps.Select(s => s.Records.Select(r => new { record = r.Record.ToString(), r.Version, r.State })),
        result.Succeeded,
    });

    /// <summary>The warning codes of one step.</summary>
    public static string[] WarningCodes(StepResult step) => [.. step.Warnings.Select(w => w.Code)];

    /// <summary>Asserts a step's warnings are <paramref name="person"/>'s followed by <c>number-series.needs-person</c> on <paramref name="field"/>.</summary>
    public static void AssertWarnedAfter(StepResult person, StepResult other, string field)
    {
        Assert.DoesNotContain(NeedsPerson, WarningCodes(person));
        Assert.Equal([.. WarningCodes(person), NeedsPerson], WarningCodes(other));
        var warning = other.Warnings[^1];
        Assert.Equal((NeedsPerson, field, PersonRequiredRule), (warning.Code, warning.Field, warning.Rule));
        Assert.Null(warning.Suggestion);
    }

    /// <summary>
    /// "Refused number-series.needs-person" of section 9: the field, rule person-required, no suggestion, an empty read set
    /// on the refused step, nothing written, no number drawn and the prefixes record unchanged. Returns the refused step.
    /// </summary>
    public static StepResult AssertNeedsPerson(NumWorld w, ExecutionResult result, string field, string footprintBefore, string[] prefixesBefore)
    {
        Assert.False(result.Committed, "The define must be refused number-series.needs-person, but it committed.");
        var error = Assert.Single(result.Errors);
        Assert.Equal((NeedsPerson, field, PersonRequiredRule), (error.Code, error.Field, error.Rule));
        Assert.Null(error.Suggestion);
        var refused = Assert.Single(result.Steps, s => s.Errors.Count > 0);
        Assert.IsType<DefineNumberSeries>(refused.Command);
        Assert.Empty(refused.Reads);
        Assert.Empty(refused.Events);
        Assert.Empty(result.Numbers);
        Assert.Equal(footprintBefore, Footprint(w.Kernel));
        Assert.Equal(prefixesBefore, Entries(Prefixes(w)));
        return refused;
    }

    /// <summary>A schedule's step as its contract form (camelCase JSON), the way a schedule stores it.</summary>
    public static ScheduledStep DefineStep(string code, string prefix, long lastSequence = 0) =>
        new("number-series.define", JsonSerializer.SerializeToElement(new { code, prefix, width = 0, lastSequence }));

    /// <summary>A runner over the world's kernel on <paramref name="clock"/>, allowing every principal.</summary>
    public static ScheduleRunner Runner(NumWorld w, TimeProvider clock) =>
        new(w.Kernel, w.Kernel.Catalog, w.Kernel, w.Kernel, new AllowingSchedulePrincipals(), clock);

    /// <summary>The run records of a schedule, in order.</summary>
    public static ScheduleRunRecorded[] Runs(NumWorld w, string code) =>
        [.. w.Kernel.Log.Where(e => e.Stream == Schedules.Runs(Company, code)).Select(e => e.Event).OfType<ScheduleRunRecorded>()];
}
