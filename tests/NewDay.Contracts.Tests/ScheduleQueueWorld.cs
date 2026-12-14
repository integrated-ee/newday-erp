using System.Text.Json;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;

namespace NewDay.Contracts.Tests;

/// <summary>
/// The givens of spec currencies §8.3–8.4 (#740, #741) on the in-memory kernel with every shipped module: person P saves
/// every schedule in company A (and B); <c>ecb-rates</c> "ECB exchange rates" at <c>0 17-22 * * 1-5</c> Europe/Berlin and
/// <c>bill-ct-m</c> "Bill CT-M" at <c>0 6 * * *</c> Europe/Tallinn (04:00Z in November), both saved on Tue 10 Nov 2026
/// 10:00Z (version 1). Their step is <c>currency.set-exchange-rate</c>; a scripted input decides each occurrence as the
/// feed (the 503) or the contract's invoice step (<c>customer.blocked</c>) would. The scheduler runs them through
/// <see cref="ScheduleRunner"/>, so each refusal is recorded as the shipped scheduler records it.
/// </summary>
public sealed class ScheduleQueueWorld
{
    public const string Ecb = "ecb-rates";
    public const string EcbName = "ECB exchange rates";
    public const string Bill = "bill-ct-m";
    public const string BillName = "Bill CT-M";
    public const string MariMaasikas = "Mari Maasikas";

    /// <summary>X75's refusal: the feed answered 503; no suggestion.</summary>
    public static readonly TypedError FeedUnavailable = new(
        FinanceErrors.CurrencySourceUnavailable,
        "The exchange rate source ECB could not be read: 503 Service Unavailable.",
        "steps[0].arguments.source",
        "source-available");

    /// <summary>The refusal of CT-M's invoice step: customer M is blocked; suggests <c>customer.update</c>.</summary>
    public static readonly TypedError CustomerBlocked = new(
        "customer.blocked",
        $"Customer {MariMaasikas} is blocked: no new invoices.",
        "customerId",
        "customer-not-blocked",
        new SuggestedCommand("customer.update", "Unblock the customer if new invoices are allowed again."));

    public static TenantId Tenant => DevelopmentCallerContext.Tenant;

    public static CompanyId A => DevelopmentCallerContext.Company;

    public static readonly CompanyId B = new(new Guid("00000000-0000-4000-8000-0000000740b0"));

    public static readonly Actor P = ReaderCallerContext.P;

    public static readonly Actor Ben = new("person-ben", ActorKind.Person);

    /// <summary>Tue 10 Nov 2026 10:00Z: the schedules are saved.</summary>
    public static readonly DateTimeOffset Saved = Nov(10, 10);

    private static readonly Lazy<ModuleCatalog> ShippedCatalog = new(() => ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules()));

    private static readonly Lazy<ErrorTexts> ShippedTexts = new(() => ErrorTexts.For(ShippedCatalog.Value));

    private ScheduleQueueWorld(ModuleCatalog catalog, ManualTime clock, InMemoryKernel kernel, ScriptedRateInput input)
    {
        Catalog = catalog;
        Clock = clock;
        Kernel = kernel;
        Input = input;
        _source = new Lazy<ScheduleQueueSource>(() => new ScheduleQueueSource(ShippedTexts.Value));
    }

    private readonly Lazy<ScheduleQueueSource> _source;

    public ModuleCatalog Catalog { get; }

    public ManualTime Clock { get; }

    public InMemoryKernel Kernel { get; }

    public ScriptedRateInput Input { get; }

    public ScheduleQueueSource Source => _source.Value;

    public static ErrorTexts Texts => ShippedTexts.Value;

    public static DateTimeOffset Nov(int day, int hour, int minute = 0, int second = 0) => new(2026, 11, day, hour, minute, second, TimeSpan.Zero);

    public static CommandContext As(Actor actor, CompanyId? company = null, DateTimeOffset? signedInAt = null) =>
        new(Tenant, company ?? A, actor, Provenance: new Provenance("test of #740"), SignedInAt: signedInAt);

    public static CommandContext Scheduler(CompanyId? company = null) => new(Tenant, company ?? A, ScheduleRunner.SystemActor);

    public static ScheduledStep RateStep() =>
        new("currency.set-exchange-rate", JsonElement.Parse("""{"currency":"USD","validFrom":"2026-11-01","rate":0.95}"""));

    public static CreateSchedule EcbSchedule() => new(Guid.NewGuid(), Ecb, EcbName, [RateStep()], new Recurrence("0 17-22 * * 1-5", "Europe/Berlin"));

    public static CreateSchedule BillSchedule() => new(Guid.NewGuid(), Bill, BillName, [RateStep()], new Recurrence("0 6 * * *", "Europe/Tallinn"));

    /// <summary>An empty world at <see cref="Saved"/>: USD in A and B, no schedule.</summary>
    /// <param name="keys">The personal-data key store (X80 reads key status); null uses the kernel's own.</param>
    public static ScheduleQueueWorld Empty(InMemoryPersonalDataKeyStore? keys = null)
    {
        var clock = new ManualTime(Saved);
        var kernel = keys is null
            ? new InMemoryKernel(ShippedCatalog.Value, clock)
            : new InMemoryKernel(ShippedCatalog.Value, clock, keys, new InMemoryPersonalDataErasureLog());
        var world = new ScheduleQueueWorld(ShippedCatalog.Value, clock, kernel, new ScriptedRateInput());
        world.Given(As(P), new CreateCompany(Guid.NewGuid(), A.Value, "Company A", "12345678", "EUR", "EE", new DateOnly(2026, 1, 1)));
        world.Given(As(P, B), new CreateCompany(Guid.NewGuid(), B.Value, "Company B", "87654321", "EUR", "EE", new DateOnly(2026, 1, 1)));
        world.Given(As(P), new CreateCurrency(Guid.NewGuid(), "USD", "US dollar"));
        world.Given(As(P, B), new CreateCurrency(Guid.NewGuid(), "USD", "US dollar"));
        return world;
    }

    /// <summary><see cref="Empty"/> with <c>ecb-rates</c> and <c>bill-ct-m</c> saved by P in A.</summary>
    /// <param name="keys">The personal-data key store, as for <see cref="Empty"/>.</param>
    public static ScheduleQueueWorld Build(InMemoryPersonalDataKeyStore? keys = null)
    {
        var world = Empty(keys);
        world.Given(As(P), EcbSchedule(), BillSchedule());
        return world;
    }

    /// <summary>Executes commands; each must commit.</summary>
    public ScheduleQueueWorld Given(CommandContext context, params Command[] commands)
    {
        foreach (var command in commands)
        {
            var result = Kernel.Execute(context, CommandPlan.Of(command));
            Assert.True(result.Committed && result.Succeeded, $"Given {ContractNameAttribute.Of(command.GetType())} must commit: {KernelJson.Canonical(result.Errors)}");
        }

        return this;
    }

    /// <summary>Executes a command and returns the result.</summary>
    public ExecutionResult Run(CommandContext context, Command command) => Kernel.Execute(context, CommandPlan.Of(command));

    /// <summary>Moves the clock and runs one scheduler tick for the tenant.</summary>
    public IReadOnlyList<ScheduleRunReport> TickAt(DateTimeOffset at)
    {
        Clock.Now = at;
        return new ScheduleRunner(Kernel, Catalog, Kernel, Kernel, new AllowAll(), Clock, [Input]).RunDueAsync(Tenant, ToyHost.Ct).GetAwaiter().GetResult();
    }

    /// <summary>The queue source's items for a company, by id.</summary>
    public IReadOnlyList<QueueItemResponse> Items(CompanyId? company = null) =>
        [.. Source.ItemsAsync(new ReadScope(Tenant, company ?? A, Kernel, Kernel, Kernel.Explainer()), ToyHost.Ct).GetAwaiter().GetResult().OrderBy(i => i.Id, StringComparer.Ordinal)];

    /// <summary>The run records of a schedule, in order.</summary>
    public IReadOnlyList<ScheduleRunRecorded> Runs(string code, CompanyId? company = null) =>
        [.. Kernel.Log.Where(e => e.Stream == Schedules.Runs(company ?? A, code)).Select(e => e.Event).OfType<ScheduleRunRecorded>()];

    /// <summary>An old-shape refusal of <c>bill-ct-m</c> (before #740 and #741): the whole typed error, no stamp.</summary>
    public static ScheduleRunRecorded OldBillRefusal(string code = "customer.blocked") => new(
        Bill,
        Nov(11, 4),
        ScheduleRunOutcome.Refused,
        Schedules.PlanId(Tenant, A, Bill, Nov(11, 4)),
        [new ScheduleRunError(code, CustomerBlocked.Field, CustomerBlocked.Rule, null, null, CustomerBlocked.Message, CustomerBlocked.Suggestion)]);

    /// <summary>A clock the test moves by hand.</summary>
    public sealed class ManualTime(DateTimeOffset start) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = start;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class AllowAll : ISchedulePrincipals
    {
        public Task<AccessDecision> AuthorizeAsync(TenantId tenant, CompanyId company, Actor runAs, Actor? onBehalfOf, string contractName, CancellationToken cancellationToken = default) =>
            Task.FromResult(AccessDecision.Allow(new CommandContext(tenant, company, runAs, OnBehalfOf: onBehalfOf)));
    }
}

/// <summary>
/// The input of <c>currency.set-exchange-rate</c> in <see cref="ScheduleQueueWorld"/>: per schedule code, refuse with
/// errors, skip with a reason, or pass (a new rate dated on the occurrence's date, so every pass commits).
/// </summary>
public sealed class ScriptedRateInput : IScheduledInput
{
    private readonly Dictionary<string, Func<ScheduledInputRequest, ScheduledInputResult>> _answers = new(StringComparer.Ordinal);

    public string Command => "currency.set-exchange-rate";

    public ScriptedRateInput Refuse(string code, params TypedError[] errors)
    {
        _answers[code] = _ => new ScheduledInputResult(null, errors);
        return this;
    }

    public ScriptedRateInput Skip(string code, TypedError reason)
    {
        _answers[code] = _ => ScheduledInputResult.Nothing(reason);
        return this;
    }

    public ScriptedRateInput Pass(string code)
    {
        _answers.Remove(code);
        return this;
    }

    public Task<ScheduledInputResult> PrepareAsync(ScheduledInputRequest request, CancellationToken cancellationToken = default)
    {
        if (_answers.TryGetValue(request.Schedule, out var answer))
        {
            return Task.FromResult(answer(request));
        }

        var rate = 0.9m + (request.Occurrence.Hour * 60 + request.Occurrence.Minute) / 100_000m;
        return Task.FromResult(new ScheduledInputResult(new SetExchangeRate(request.Command.CommandId, "USD", request.OccurrenceDate, rate), []));
    }
}
