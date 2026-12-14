using System.Text.Json;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Contracts.Tests.ContractTestData;

namespace NewDay.Modules.Contracts.Tests;

/// <summary>A clock the test moves by hand.</summary>
public sealed class ManualClock(DateTimeOffset start) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = start;

    public override DateTimeOffset GetUtcNow() => Now;
}

/// <summary>Allows every principal and records what it was asked.</summary>
public sealed class AllowingPrincipals : ISchedulePrincipals
{
    private readonly List<(Actor RunAs, string Command)> _asked = [];

    public IReadOnlyList<(Actor RunAs, string Command)> Asked
    {
        get
        {
            lock (_asked)
            {
                return [.. _asked];
            }
        }
    }

    public Task<AccessDecision> AuthorizeAsync(TenantId tenant, CompanyId company, Actor runAs, Actor? onBehalfOf, string contractName, CancellationToken cancellationToken = default)
    {
        lock (_asked)
        {
            _asked.Add((runAs, contractName));
        }

        return Task.FromResult(AccessDecision.Allow(new CommandContext(tenant, company, runAs, OnBehalfOf: onBehalfOf)));
    }
}

/// <summary>Refuses every principal, as identity does for one without a role in the company.</summary>
public sealed class DenyingPrincipals : ISchedulePrincipals
{
    public static readonly TypedError NotPermitted = new(AccessErrorCodes.NotPermitted, "No role of the caller in the company allows the command.", null, "role");

    public Task<AccessDecision> AuthorizeAsync(TenantId tenant, CompanyId company, Actor runAs, Actor? onBehalfOf, string contractName, CancellationToken cancellationToken = default) =>
        Task.FromResult(AccessDecision.Deny(AccessDenial.Forbidden, NotPermitted));
}

/// <summary>
/// Spec contracts §5, C28–C33: billing as a scheduled plan. The schedule <c>contract-billing</c> runs
/// <c>contract.run-billing</c> with arguments <c>{}</c> daily at 06:00 Europe/Tallinn (04:00Z in November, EET), created
/// by the person <c>test-user</c>; it runs as that principal (#194 item 35).
/// </summary>
public sealed class ScheduledBillingTests
{
    private const string Code = "contract-billing";

    /// <summary>Saturday 31 Oct 2026, 10:00Z: when the schedule is created.</summary>
    private static readonly DateTimeOffset Created = new(2026, 10, 31, 10, 0, 0, TimeSpan.Zero);

    private static DateTimeOffset At0600Tallinn(int novemberDay) => new(2026, 11, novemberDay, 4, 0, 0, TimeSpan.Zero);

    private static CreateSchedule NewSchedule(string arguments = "{}") =>
        new(Id(), Code, "Contract billing", [new ScheduledStep("contract.run-billing", JsonElement.Parse(arguments))], new Recurrence("0 6 * * *", "Europe/Tallinn"));

    private sealed record Kit(InMemoryKernel Kernel, ManualClock Clock, ModuleCatalog Catalog)
    {
        public ScheduleRunner Runner(ISchedulePrincipals principals) =>
            new(Kernel, Catalog, Kernel, Kernel, principals, Clock, [new ContractBillingInput()]);

        public async Task<IReadOnlyList<ScheduleRunReport>> TickAsync(ScheduleRunner runner, DateTimeOffset at)
        {
            Clock.Now = at;
            return await runner.RunDueAsync(Tenant, Ct);
        }
    }

    /// <summary>Company EE, the pack, C and D, CT-1 and the schedule (saved by test-user), then <paramref name="more"/>.</summary>
    private static Kit NewKit(params Command[] more)
    {
        var clock = new ManualClock(Created);
        var catalog = ModuleCatalog.Build(ScheduledModules());
        var kernel = new InMemoryKernel(catalog, clock);
        Given(kernel, TestContexts.Default, [NewCompany(), ApplyPack(), CustomerCCommand(), CustomerDCommand(), Ct1Contract(), NewSchedule(), .. more]);
        return new Kit(kernel, clock, catalog);
    }

    [Fact]
    public async Task C28_the_morning_run_bills_november_in_the_occurrences_plan_as_the_schedules_principal()
    {
        // [SCENARIO] C28
        var kit = NewKit();
        var principals = new AllowingPrincipals();

        var report = Assert.Single(await kit.TickAsync(kit.Runner(principals), At0600Tallinn(1).AddSeconds(30)));

        Assert.Equal((At0600Tallinn(1), ScheduleRunOutcome.Succeeded), (report.Occurrence, report.Outcome));
        Assert.Empty(report.Errors);
        var invoice = Invoice(kit.Kernel, "SI-1");
        Assert.Equal((CustomerC, Nov(1), Nov(1), 349.90m), (invoice.CustomerId, invoice.PostingDate, invoice.VatDate, invoice.Net));
        Assert.Equal("SI-1", Assert.Single(Billing(kit.Kernel, Ct1)!.Periods).InvoiceNo);

        var plan = Schedules.PlanId(Tenant, Company, Code, At0600Tallinn(1));
        Assert.Equal(plan, report.PlanId);
        var audited = kit.Kernel.Audit.Where(a => a.PlanId == plan).ToArray();
        Assert.Equal(["contract.run-billing", "sales.post-invoice", "schedule.record-run"], audited.OrderBy(a => a.Step).Select(a => a.CommandName).ToArray());
        var billing = audited.Where(a => a.CommandName != "schedule.record-run").ToArray();
        Assert.All(billing, a => Assert.Equal(TestContexts.Default.Actor, a.Actor));
        var run = Assert.IsType<RunContractBilling>(audited.Single(a => a.CommandName == "contract.run-billing").Command);
        Assert.Equal((Nov(1), (string?)null), (run.BillingDate, run.ContractCode));
        Assert.Contains((TestContexts.Default.Actor, "contract.run-billing"), principals.Asked);
    }

    [Fact]
    public async Task C29_the_next_mornings_run_succeeds_with_nothing_to_bill()
    {
        // [SCENARIO] C29
        var kit = NewKit();
        var runner = kit.Runner(new AllowingPrincipals());
        await kit.TickAsync(runner, At0600Tallinn(1).AddSeconds(30));

        var report = Assert.Single(await kit.TickAsync(runner, At0600Tallinn(2).AddSeconds(30)));

        Assert.Equal((At0600Tallinn(2), ScheduleRunOutcome.Succeeded), (report.Occurrence, report.Outcome));
        Assert.Equal(1L, LastInvoiceNo(kit.Kernel));
        Assert.Single(LoggedEvents<ContractPeriodInvoiced>(kit.Kernel));
    }

    [Fact]
    public async Task C30_a_principal_without_the_right_is_refused_and_nothing_is_billed()
    {
        // [SCENARIO] C30
        var kit = NewKit();

        var report = Assert.Single(await kit.TickAsync(kit.Runner(new DenyingPrincipals()), At0600Tallinn(1).AddSeconds(30)));

        Assert.Equal(ScheduleRunOutcome.Refused, report.Outcome);
        Assert.Contains(report.Errors, e => e.Code == AccessErrorCodes.NotPermitted);
        Assert.Equal(0L, LastInvoiceNo(kit.Kernel));
        Assert.Null(Billing(kit.Kernel, Ct1));
    }

    [Fact]
    public async Task C31_a_refused_run_bills_nothing_and_the_next_run_catches_up()
    {
        // [SCENARIO] C31, open question 3: November is closed on 1 Nov, so the run is refused with period.closed; after it
        // is reopened, the 2 Nov run bills November, posted 2 Nov with VAT date 2 Nov (EE pack: November has not ended).
        var kit = NewKit(new ClosePeriod(Id(), Nov(1)));
        var runner = kit.Runner(new AllowingPrincipals());

        var refused = Assert.Single(await kit.TickAsync(runner, At0600Tallinn(1).AddSeconds(30)));

        Assert.Equal(ScheduleRunOutcome.Refused, refused.Outcome);

        // Amended by §9.6 (#304): from the run's own check, on billingDate (not a sales.post-invoice step's postingDate).
        Assert.Contains(refused.Errors, e => e.Code == PeriodErrorCodes.Closed && e.Field == "billingDate");
        Assert.Equal(0L, LastInvoiceNo(kit.Kernel));
        Assert.Null(Billing(kit.Kernel, Ct1));

        Run(kit.Kernel, new ReopenPeriod(Id(), Nov(1)));
        var next = Assert.Single(await kit.TickAsync(runner, At0600Tallinn(2).AddSeconds(30)));

        Assert.Equal(ScheduleRunOutcome.Succeeded, next.Outcome);
        var invoice = Invoice(kit.Kernel, "SI-1");
        Assert.Equal((Nov(2), Nov(2)), (invoice.PostingDate, invoice.VatDate));
    }

    [Fact]
    public async Task C32_the_scheduled_input_sets_the_billing_date_to_the_occurrence_date_and_keeps_the_contract()
    {
        // [SCENARIO] C32, open question 12: a stale billing date in the arguments is overwritten.
        var input = new ContractBillingInput();
        var stepId = Guid.NewGuid();
        var request = new ScheduledInputRequest(TestContexts.Default, Code, 0, At0600Tallinn(1), Nov(1), new RunContractBilling(stepId, new DateOnly(2020, 1, 1), Ct1));

        var result = await input.PrepareAsync(request, Ct);

        Assert.Equal("contract.run-billing", input.Command);
        Assert.Empty(result.Errors);
        var command = Assert.IsType<RunContractBilling>(result.Command);
        Assert.Equal((stepId, Nov(1), (string?)Ct1), (command.CommandId, command.BillingDate, command.ContractCode));
        Assert.Null(command.Refused); // Amended by §9 (#304): a run for one contract is not pre-checked.
        Assert.True(result.Preceding is null || result.Preceding.Count == 0);
    }

    [Fact]
    public async Task C32_the_scheduled_input_uses_the_local_date_not_the_utc_date()
    {
        // 23:30Z on 31 Oct is already 1 Nov 01:30 in Tallinn: the scheduler passes the local date, which the input uses.
        var input = new ContractBillingInput();
        var request = new ScheduledInputRequest(TestContexts.Default, Code, 0, new DateTimeOffset(2026, 10, 31, 23, 30, 0, TimeSpan.Zero), Nov(1), new RunContractBilling(Guid.NewGuid(), default));

        var command = Assert.IsType<RunContractBilling>((await input.PrepareAsync(request, Ct)).Command);

        Assert.Equal(Nov(1), command.BillingDate);
        Assert.Null(command.ContractCode);
        Assert.Null(command.Refused); // Amended by §9 (#304): new ContractBillingInput() without a kernel never pre-checks.
    }

    [Fact]
    public async Task C32_the_scheduled_input_refuses_another_command()
    {
        var input = new ContractBillingInput();
        var request = new ScheduledInputRequest(TestContexts.Default, Code, 2, At0600Tallinn(1), Nov(1), new IndexContractPrices(Guid.NewGuid(), Ct1, 3.5m, Dec(1)));

        var result = await input.PrepareAsync(request, Ct);

        Assert.Null(result.Command);
        var error = Assert.Single(result.Errors);
        Assert.Equal(ScheduleErrorCodes.InvalidArguments, error.Code);
        Assert.StartsWith("steps[2].arguments", error.Field, StringComparison.Ordinal);
    }

    [Fact]
    public async Task C32_a_schedule_for_one_contract_bills_only_that_contract()
    {
        var clock = new ManualClock(Created);
        var catalog = ModuleCatalog.Build(ScheduledModules());
        var kernel = new InMemoryKernel(catalog, clock);
        Given(kernel, TestContexts.Default, [NewCompany(), ApplyPack(), CustomerCCommand(), CustomerDCommand(), Ct1Contract(), Ct3Contract(), NewSchedule("""{"contractCode":"CT-3"}""")]);
        var kit = new Kit(kernel, clock, catalog);

        var report = Assert.Single(await kit.TickAsync(kit.Runner(new AllowingPrincipals()), At0600Tallinn(1).AddSeconds(30)));

        Assert.Equal(ScheduleRunOutcome.Succeeded, report.Outcome);
        Assert.All(LoggedEvents<ContractPeriodInvoiced>(kernel), e => Assert.Equal(Ct3, e.Code));
        Assert.Equal(3, LoggedEvents<ContractPeriodInvoiced>(kernel).Length);
        Assert.Null(Billing(kernel, Ct1));
    }

    [Fact]
    public async Task C33_a_second_worker_ticking_at_the_same_moment_bills_nothing_more()
    {
        // [SCENARIO] C33: the occurrence is recorded once, so the second worker finds nothing due.
        var kit = NewKit();
        var principals = new AllowingPrincipals();
        var first = kit.Runner(principals);
        var second = kit.Runner(principals);

        var a = await kit.TickAsync(first, At0600Tallinn(1).AddSeconds(30));
        var b = await kit.TickAsync(second, At0600Tallinn(1).AddSeconds(30));

        Assert.Single(a);
        Assert.Empty(b);
        Assert.Equal(1L, LastInvoiceNo(kit.Kernel));
        Assert.Single(LoggedEvents<ContractPeriodInvoiced>(kit.Kernel));
    }

    [Fact]
    public void The_module_declares_the_billing_date_as_filled_by_its_scheduled_input()
    {
        // A schedule step with arguments {} saves only because the module declares BillingDate as filled (spec X8).
        var catalog = ModuleCatalog.Build(ScheduledModules());

        Assert.Contains(typeof(RunContractBilling), catalog.ScheduledInputCommands);
    }

    [Fact]
    public void A_schedule_with_a_contract_billing_step_saves_with_empty_arguments()
    {
        var kernel = new InMemoryKernel(ModuleCatalog.Build(ScheduledModules()), new ManualClock(Created));
        Given(kernel, TestContexts.Default, NewCompany(), ApplyPack());

        var result = Try(kernel, NewSchedule());

        Assert.True(result.Committed, Json(result.Errors));
        Assert.Equal("contract.run-billing", kernel.State<ScheduleState>(Schedules.Record(Company, Code))!.Steps[0].Command);
    }
}
