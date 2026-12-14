using System.Collections.Concurrent;
using System.Text.Json;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Sales;
using static NewDay.Modules.Contracts.Tests.ContractTestData;

namespace NewDay.Modules.Contracts.Tests;

/// <summary>
/// Givens of spec contracts §9 (#304, "Givens of 9.3–9.5"): customer E "Gamma OÜ" (DOMESTIC, 14 days) and CT-8
/// "Support" for E, monthly in advance from 1 Nov, 1 × 100.00, saved while E was not blocked; then E is blocked with
/// <c>customer.update</c> by the person <c>test-user</c>, so <c>customer.blocked</c> (<c>customerId</c>, rule
/// <c>customer-not-blocked</c>, no args) suggests <c>customer.update</c>.
/// </summary>
public static class RefusalData
{
    public static readonly Guid CustomerE = new("00000000-0000-4000-8000-00000000c0e1");

    public const string Ct8 = "CT-8";

    /// <summary>The daily schedule of §5: <c>contract-billing</c>, 06:00 Europe/Tallinn.</summary>
    public const string Schedule = "contract-billing";

    /// <summary>Saturday 31 Oct 2026, 10:00Z: when the givens are saved.</summary>
    public static readonly DateTimeOffset Created = new(2026, 10, 31, 10, 0, 0, TimeSpan.Zero);

    /// <summary>06:00 in Tallinn on <paramref name="date"/> (EET, UTC+2, from November to March).</summary>
    public static DateTimeOffset At0600(DateOnly date) => new(date.Year, date.Month, date.Day, 4, 0, 0, TimeSpan.Zero);

    public static CreateCustomer CustomerECommand() => NewCustomer(CustomerE, "Gamma OÜ");

    public static UpdateCustomer Block(Guid customer) => new(Id(), customer, Blocked: true);

    public static UpdateCustomer Unblock(Guid customer) => new(Id(), customer, Blocked: false);

    /// <summary>CT-8 "Support" for E: monthly in advance from 1 Nov, 1 × 100.00 (SERVICES, STANDARD).</summary>
    public static CreateContract Ct8Contract() =>
        new(Id(), Ct8, CustomerE, "Support", Nov(1), BillingInterval.Monthly, BillingTiming.InAdvance, [Line("Support", 1m, 100.00m)]);

    /// <summary>A monthly in-advance contract with one line for <paramref name="customer"/>.</summary>
    public static CreateContract ContractFor(string code, Guid customer, DateOnly start, decimal unitPrice = 10.00m, decimal quantity = 1m, string description = "Seat", string? currency = null) =>
        new(Id(), code, customer, "Contract " + code, start, BillingInterval.Monthly, BillingTiming.InAdvance, [Line(description, quantity, unitPrice)], Currency: currency);

    /// <summary>The schedule <c>contract-billing</c> with one <c>contract.run-billing</c> step.</summary>
    public static CreateSchedule BillingSchedule(string arguments = "{}", string code = Schedule) =>
        new(Id(), code, "Contract billing", [new ScheduledStep("contract.run-billing", JsonElement.Parse(arguments))], new Recurrence("0 6 * * *", "Europe/Tallinn"));

    /// <summary>The stored form of <c>customer.blocked</c> for a person's run: <c>customerId</c>, <c>customer-not-blocked</c>, no args, <c>customer.update</c>.</summary>
    public static BillingError CustomerBlocked => new(SalesErrors.CustomerBlocked, "customerId", "customer-not-blocked", null, "customer.update");

    public static ContractRefusal Refusal(string code, params BillingError[] errors) => new(code, errors);

    /// <summary>A kernel-derived (version 8) id, as the scheduler's step ids are; only in-process code can submit one.</summary>
    public static Guid DerivedId() => DerivedIds.For(Tenant, "test-occurrence", Guid.NewGuid().ToString("D"));

    /// <summary>A run for all contracts as the scheduler submits it: a derived id and the given <c>refused</c>.</summary>
    public static RunContractBilling SchedulerRun(DateOnly billingDate, IReadOnlyList<ContractRefusal>? refused, string? contractCode = null) =>
        new(DerivedId(), billingDate, contractCode, refused);

    public static string Code2(string prefix, int n) => FormattableString.Invariant($"{prefix}{n:D2}");

    /// <summary>The args of an error as sorted <c>name=value</c> texts; empty for none.</summary>
    public static string[] ArgsOf(IReadOnlyDictionary<string, string>? args) =>
        [.. (args ?? new Dictionary<string, string>()).OrderBy(a => a.Key, StringComparer.Ordinal).Select(a => a.Key + "=" + a.Value)];

    /// <summary>Asserts a stored error has exactly the expected code, field, rule, args (null and empty alike) and suggested command.</summary>
    public static void AssertError(BillingError expected, BillingError actual)
    {
        Assert.Equal((expected.Code, expected.Field, expected.Rule, expected.SuggestedCommand), (actual.Code, actual.Field, actual.Rule, actual.SuggestedCommand));
        Assert.Equal(ArgsOf(expected.Args), ArgsOf(actual.Args));
    }

    /// <summary>Asserts a list of stored errors is exactly <paramref name="expected"/>, in order.</summary>
    public static void AssertErrors(IReadOnlyList<BillingError> expected, IReadOnlyList<BillingError>? actual)
    {
        Assert.NotNull(actual);
        Assert.Equal(expected.Count, actual.Count);
        for (var i = 0; i < expected.Count; i++)
        {
            AssertError(expected[i], actual[i]);
        }
    }

    /// <summary>The events on a contract's billing stream, oldest first.</summary>
    public static Event[] BillingStream(InMemoryKernel kernel, string code) =>
        [.. kernel.Log.Where(e => e.Stream == ContractStreams.Billing(Company, code)).Select(e => e.Event)];

    /// <summary>Every <c>contract.billing-refused</c> in the kernel's log, oldest first.</summary>
    public static ContractBillingRefused[] Refusals(InMemoryKernel kernel) => LoggedEvents<ContractBillingRefused>(kernel);

    /// <summary>The contract record as <c>GET /records/contract/{code}</c> reads it (spec C39).</summary>
    public static async Task<ContractView> RecordAsync(InMemoryKernel kernel, string code)
    {
        var read = Assert.Single(kernel.Catalog.RecordReads, r => r.Entity == ContractReadNames.Contract);
        var snapshot = await read.Read(new ReadScope(Tenant, Company, kernel, kernel, kernel.Explainer()), code, Ct);
        Assert.NotNull(snapshot);
        return Assert.IsType<ContractView>(snapshot.Values);
    }

    /// <summary>The (contract, period start, invoice) of every <c>contract.period-invoiced</c> in the log, in order.</summary>
    public static (string Code, DateOnly Start, string Invoice)[] Invoiced(InMemoryKernel kernel) =>
        [.. LoggedEvents<ContractPeriodInvoiced>(kernel).Select(e => (e.Code, e.PeriodStart, e.InvoiceNo))];

    /// <summary>Asserts the SI numbers drawn are exactly SI-1…SI-n.</summary>
    public static void AssertGapless(InMemoryKernel kernel, long n)
    {
        Assert.Equal(n, LastInvoiceNo(kernel));
        var posted = LoggedEvents<SalesInvoicePosted>(kernel).Select(i => i.No).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(Enumerable.Range(1, (int)n).Select(i => FormattableString.Invariant($"SI-{i}")).Order(StringComparer.Ordinal).ToArray(), posted);
    }
}

/// <summary>Wraps the kernel the scheduled input pre-checks with, and records what it simulated and whether it executed.</summary>
public sealed class SimulationSpy(IKernel inner) : IKernel
{
    private readonly ConcurrentQueue<(CommandContext Context, CommandPlan Plan)> _simulated = new();
    private int _executed;

    /// <summary>Every simulation asked for, in order.</summary>
    public IReadOnlyList<(CommandContext Context, CommandPlan Plan)> Simulated => [.. _simulated];

    /// <summary>How many executions were asked for (the input never writes, so 0).</summary>
    public int Executed => Volatile.Read(ref _executed);

    /// <summary>The <c>contract.run-billing</c> commands simulated, with their contexts, in order.</summary>
    public (CommandContext Context, RunContractBilling Run)[] SimulatedRuns() =>
        [.. Simulated.SelectMany(s => s.Plan.Commands.OfType<RunContractBilling>().Select(r => (s.Context, r)))];

    /// <summary>The contract codes of the simulated runs, in order (null for a run over all contracts).</summary>
    public string?[] SimulatedCodes() => [.. SimulatedRuns().Select(s => s.Run.ContractCode)];

    public void Clear() => _simulated.Clear();

    public Task<ExecutionResult> SimulateAsync(CommandContext context, CommandPlan plan, CancellationToken cancellationToken = default)
    {
        _simulated.Enqueue((context, plan));
        return inner.SimulateAsync(context, plan, cancellationToken);
    }

    public Task<ExecutionResult> ExecuteAsync(CommandContext context, CommandPlan plan, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _executed);
        return inner.ExecuteAsync(context, plan, cancellationToken);
    }
}

/// <summary>
/// A scheduled-billing company for spec §9: company EE, the pack, customers C, D and E, the givens, and (unless told
/// otherwise) the daily schedule <c>contract-billing</c> with arguments <c>{}</c> saved by <c>test-user</c>. The input
/// is built with a kernel factory that hands out <see cref="Spy"/>.
/// </summary>
public sealed class RefusalKit
{
    private RefusalKit(InMemoryKernel kernel, ManualClock clock)
    {
        Kernel = kernel;
        Clock = clock;
        Spy = new SimulationSpy(kernel);
    }

    public InMemoryKernel Kernel { get; }

    public ManualClock Clock { get; }

    public SimulationSpy Spy { get; }

    public ModuleCatalog Catalog => Kernel.Catalog;

    /// <summary>The kit with the schedule of arguments <c>{}</c> saved after <paramref name="more"/>.</summary>
    public static RefusalKit Start(params Command[] more) => StartWith("{}", more);

    /// <summary>The kit with the schedule of <paramref name="arguments"/> (none when null) saved after <paramref name="more"/>.</summary>
    public static RefusalKit StartWith(string? arguments, params Command[] more)
    {
        var clock = new ManualClock(RefusalData.Created);
        var kernel = new InMemoryKernel(ModuleCatalog.Build(ScheduledModules()), clock);
        Command[] schedule = arguments is null ? [] : [RefusalData.BillingSchedule(arguments)];
        Given(kernel, TestContexts.Default, [NewCompany(), ApplyPack(), CustomerCCommand(), CustomerDCommand(), RefusalData.CustomerECommand(), .. more, .. schedule]);
        return new RefusalKit(kernel, clock);
    }

    /// <summary>Executes each command as its own plan as <c>test-user</c>; fails unless each commits.</summary>
    public void Do(params Command[] commands) => Given(Kernel, TestContexts.Default, commands);

    /// <summary>The input as <c>ServerApp</c> registers it: with a kernel factory.</summary>
    public ContractBillingInput Input() => new(() => Spy);

    public ScheduleRunner Runner(IScheduledInput? input = null, ISchedulePrincipals? principals = null) =>
        new(Kernel, Catalog, Kernel, Kernel, principals ?? new AllowingPrincipals(), Clock, [input ?? Input()]);

    /// <summary>Moves the clock to 06:00:30 Tallinn on <paramref name="date"/>, runs what is due and returns that occurrence's report.</summary>
    public async Task<ScheduleRunReport> TickAsync(DateOnly date, IScheduledInput? input = null, string schedule = RefusalData.Schedule)
    {
        Clock.Now = RefusalData.At0600(date).AddSeconds(30);
        var reports = await Runner(input).RunDueAsync(Tenant, Ct);
        return Assert.Single(reports, r => r.Code == schedule && r.Occurrence == RefusalData.At0600(date));
    }

    public static Guid PlanOf(DateOnly date, string schedule = RefusalData.Schedule) => Schedules.PlanId(Tenant, Company, schedule, RefusalData.At0600(date));

    /// <summary>The audit records of the occurrence's plan, in step order.</summary>
    public AuditRecord[] Audited(DateOnly date, string schedule = RefusalData.Schedule)
    {
        var plan = PlanOf(date, schedule);
        return [.. Kernel.Audit.Where(a => a.PlanId == plan).OrderBy(a => a.Step)];
    }

    public AuditRecord RunAuditOf(DateOnly date, string schedule = RefusalData.Schedule) =>
        Assert.Single(Audited(date, schedule), a => a.CommandName == "contract.run-billing");

    /// <summary>The <c>contract.run-billing</c> the occurrence committed.</summary>
    public RunContractBilling RunOf(DateOnly date, string schedule = RefusalData.Schedule) => Assert.IsType<RunContractBilling>(RunAuditOf(date, schedule).Command);

    /// <summary>What the input prepares for an occurrence on <paramref name="date"/> of a step decoded as <paramref name="step"/>.</summary>
    public Task<ScheduledInputResult> PrepareAsync(DateOnly date, RunContractBilling? step = null, bool withState = true, IScheduledInput? input = null, int index = 0) =>
        (input ?? Input()).PrepareAsync(
            new ScheduledInputRequest(TestContexts.Default, RefusalData.Schedule, index, RefusalData.At0600(date), date, step ?? new RunContractBilling(RefusalData.DerivedId(), default), withState ? Kernel : null),
            Ct);
}

/// <summary>Runs the real input, then changes state before the scheduler commits what it prepared (spec §9 decision 8).</summary>
public sealed class ChangingAfterPrepare(IScheduledInput inner, Action change) : IScheduledInput
{
    public string Command => inner.Command;

    public async Task<ScheduledInputResult> PrepareAsync(ScheduledInputRequest request, CancellationToken cancellationToken = default)
    {
        var prepared = await inner.PrepareAsync(request, cancellationToken);
        change();
        return prepared;
    }
}

/// <summary>Runs the real input and keeps what it returned.</summary>
public sealed class CapturingInput(IScheduledInput inner) : IScheduledInput
{
    private readonly ConcurrentQueue<ScheduledInputResult> _results = new();

    public IReadOnlyList<ScheduledInputResult> Results => [.. _results];

    public string Command => inner.Command;

    public async Task<ScheduledInputResult> PrepareAsync(ScheduledInputRequest request, CancellationToken cancellationToken = default)
    {
        var prepared = await inner.PrepareAsync(request, cancellationToken);
        _results.Enqueue(prepared);
        return prepared;
    }
}
