using System.Text.Json;
using NewDay.Kernel.Testing;
using NewDay.Kernel.Tests.Toy;

namespace NewDay.Kernel.Tests.Scheduling;

/// <summary>A clock the test moves by hand (spec §2: time comes from an injected clock).</summary>
public sealed class ManualClock(DateTimeOffset start) : TimeProvider
{
    /// <summary>The current instant.</summary>
    public DateTimeOffset Now { get; set; } = start;

    /// <inheritdoc />
    public override DateTimeOffset GetUtcNow() => Now;
}

/// <summary>Allows every principal and builds its context, recording each question.</summary>
public sealed class AllowingPrincipals : ISchedulePrincipals
{
    private readonly List<(Actor RunAs, Actor? OnBehalfOf, string Command, CompanyId Company)> _asked = [];

    /// <summary>Every authorization asked for, in order.</summary>
    public IReadOnlyList<(Actor RunAs, Actor? OnBehalfOf, string Command, CompanyId Company)> Asked
    {
        get
        {
            lock (_asked)
            {
                return [.. _asked];
            }
        }
    }

    /// <inheritdoc />
    public Task<AccessDecision> AuthorizeAsync(TenantId tenant, CompanyId company, Actor runAs, Actor? onBehalfOf, string contractName, CancellationToken cancellationToken = default)
    {
        lock (_asked)
        {
            _asked.Add((runAs, onBehalfOf, contractName, company));
        }

        return Task.FromResult(AccessDecision.Allow(new CommandContext(tenant, company, runAs, OnBehalfOf: onBehalfOf)));
    }
}

/// <summary>Refuses every principal as identity does for a principal without a role in the company.</summary>
public sealed class DenyingPrincipals : ISchedulePrincipals
{
    /// <summary>The error it refuses with.</summary>
    public static readonly TypedError NotPermitted = new(AccessErrorCodes.NotPermitted, "No role of the caller in the company allows the command.", null, "role");

    /// <inheritdoc />
    public Task<AccessDecision> AuthorizeAsync(TenantId tenant, CompanyId company, Actor runAs, Actor? onBehalfOf, string contractName, CancellationToken cancellationToken = default) =>
        Task.FromResult(AccessDecision.Deny(AccessDenial.Forbidden, NotPermitted));
}

/// <summary>
/// Givens and helpers for scheduler tests: the toy module (its deposit is the scheduled work), the
/// scheduler module, an in-memory kernel on a <see cref="ManualClock"/>, and a runner over both.
/// 9 Nov 2026 is a Monday; Europe/Berlin is UTC+1 in November, so 17:00 Berlin is 16:00Z.
/// </summary>
public sealed class SchedulingKit
{
    /// <summary>Monday 9 Nov 2026, 10:00Z: when the standard schedule is created.</summary>
    public static readonly DateTimeOffset Monday10 = new(2026, 11, 9, 10, 0, 0, TimeSpan.Zero);

    /// <summary>17:00 Berlin on weekdays.</summary>
    public static readonly Recurrence WeekdaysAt17Berlin = new("0 17 * * 1-5", "Europe/Berlin");

    /// <summary>The schedule code of the standard schedule.</summary>
    public const string Code = "nightly-deposit";

    /// <summary>The tenant of the default test context.</summary>
    public static TenantId Tenant => TestContexts.Default.Tenant;

    /// <summary>The company of the default test context.</summary>
    public static CompanyId Company => TestContexts.Default.Company;

    /// <summary>The person of the default test context.</summary>
    public static Actor Person => TestContexts.Default.Actor;

    /// <summary>Creates a kit.</summary>
    /// <param name="principals">The principal check; allows everyone by default.</param>
    /// <param name="inputs">Scheduled inputs.</param>
    /// <param name="start">The clock's start; <see cref="Monday10"/> by default.</param>
    public SchedulingKit(ISchedulePrincipals? principals = null, IEnumerable<IScheduledInput>? inputs = null, DateTimeOffset? start = null)
    {
        Clock = new ManualClock(start ?? Monday10);
        Catalog = ModuleCatalog.Build([new ToyModule(), new SchedulerModule()]);
        Kernel = new InMemoryKernel(Catalog, Clock);
        Principals = principals ?? new AllowingPrincipals();
        Runner = NewRunner(inputs);
        _inputs = inputs;
    }

    private readonly IEnumerable<IScheduledInput>? _inputs;

    /// <summary>The clock (also the kernel's commit clock).</summary>
    public ManualClock Clock { get; }

    /// <summary>The catalog.</summary>
    public ModuleCatalog Catalog { get; }

    /// <summary>The kernel.</summary>
    public InMemoryKernel Kernel { get; }

    /// <summary>The principal check.</summary>
    public ISchedulePrincipals Principals { get; }

    /// <summary>The runner.</summary>
    public ScheduleRunner Runner { get; }

    /// <summary>Another runner over the same kernel and clock, as a second worker would be.</summary>
    /// <param name="inputs">Scheduled inputs; the kit's by default.</param>
    public ScheduleRunner NewRunner(IEnumerable<IScheduledInput>? inputs = null) =>
        new(Kernel, Catalog, Kernel, Kernel, Principals, Clock, inputs ?? _inputs);

    /// <summary>JSON text as an element.</summary>
    /// <param name="json">The JSON.</param>
    public static JsonElement Json(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    /// <summary>A step depositing into a toy account.</summary>
    /// <param name="account">The account.</param>
    /// <param name="amount">The amount, as JSON number text.</param>
    public static ScheduledStep DepositStep(string account = "A1", string amount = "10") =>
        new("toy.deposit", Json($$"""{"accountNo":"{{account}}","amount":{{amount}}}"""));

    /// <summary>The standard schedule: deposit 10 into A1 at 17:00 Berlin on weekdays.</summary>
    /// <param name="steps">Other steps.</param>
    /// <param name="recurrence">Another recurrence.</param>
    /// <param name="code">Another code.</param>
    public static CreateSchedule NewSchedule(IReadOnlyList<ScheduledStep>? steps = null, Recurrence? recurrence = null, string code = Code) =>
        new(Guid.NewGuid(), code, "Nightly deposit", steps ?? [DepositStep()], recurrence ?? WeekdaysAt17Berlin);

    /// <summary>Executes commands in the default context at the clock's current time; each must commit.</summary>
    /// <param name="commands">The commands.</param>
    public SchedulingKit Given(params Command[] commands) => GivenAs(TestContexts.Default, commands);

    /// <summary>Executes commands in a context at the clock's current time; each must commit.</summary>
    /// <param name="context">The context.</param>
    /// <param name="commands">The commands.</param>
    public SchedulingKit GivenAs(CommandContext context, params Command[] commands)
    {
        foreach (var command in commands)
        {
            var result = Kernel.Execute(context, CommandPlan.Of(command));
            Assert.True(result.Succeeded, $"Given {command.GetType().Name} was refused: {string.Join("; ", result.Errors.Select(e => e.Code + " " + e.Field))}");
        }

        return this;
    }

    /// <summary>Opens toy account A1 and creates the standard schedule at <see cref="Monday10"/>.</summary>
    public SchedulingKit WithStandardSchedule()
    {
        Given(new OpenAccount(Guid.NewGuid(), "A1", "Account A1"));
        return Given(NewSchedule());
    }

    /// <summary>Moves the clock and ticks once.</summary>
    /// <param name="at">The new time.</param>
    public IReadOnlyList<ScheduleRunReport> TickAt(DateTimeOffset at)
    {
        Clock.Now = at;
        return Runner.RunDueAsync(Tenant, TestContext.Current.CancellationToken).GetAwaiter().GetResult();
    }

    /// <summary>The balance of toy account A1.</summary>
    public decimal Balance(string account = "A1") => Kernel.State<ToyAccount>(ToyModule.Account(account))?.Balance ?? 0m;

    /// <summary>The run events of a schedule, in order.</summary>
    /// <param name="code">The code.</param>
    public IReadOnlyList<ScheduleRunRecorded> Runs(string code = Code) =>
        [.. Kernel.Log.Where(e => e.Stream == Schedules.Runs(Company, code)).Select(e => e.Event).OfType<ScheduleRunRecorded>()];

    /// <summary>A UTC instant on a day of November 2026.</summary>
    /// <param name="day">The day of the month.</param>
    /// <param name="hour">The hour (UTC).</param>
    /// <param name="minute">The minute.</param>
    /// <param name="second">The second.</param>
    public static DateTimeOffset Nov(int day, int hour, int minute = 0, int second = 0) => new(2026, 11, day, hour, minute, second, TimeSpan.Zero);
}
