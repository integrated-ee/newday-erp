using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using CsCheck;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Contracts.Tests.Toy;
using NewDay.Host;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Contracts.Tests.JsonRead;
using static NewDay.Contracts.Tests.ToyHost;

namespace NewDay.Contracts.Tests;

/// <summary>
/// Spec docs/specs/slice-4/policy-engine.md decision 19, PE104–PE110, PE113, PE115–PE117 and PE-P6 (#940), on the real host over REST and MCP:
/// whoever may run the steps of a schedule approves a run of it that waits for a person. The scheduler ends the plan of a run with its
/// own record of that run, which no surface offers. The plans come from a real <see cref="ScheduleRunner"/>, except those a test
/// makes by hand.
/// </summary>
public sealed class ScheduledApprovalSurfaceTests
{
    private const string Approve = "approval.approve";

    private const string Open = "toy.open-account";

    private const string DepositMoney = "toy.deposit";

    private const string Issue = "toy.issue-invoice";

    private const string RecordRun = "schedule.record-run";

    private const string Code = "monthly-fee";

    private const ScheduleRunOutcome Waits = ScheduleRunOutcome.AwaitingApproval;

    private const ScheduleRunOutcome Succeeded = ScheduleRunOutcome.Succeeded;

    private const ScheduleRunOutcome Refused = ScheduleRunOutcome.Refused;

    private static readonly string[] AllWays = ["REST", "REST plan", "MCP", "MCP plan"];

    /// <summary>The ways to send a command: its own route or tool, or a plan with it.</summary>
    public static TheoryData<string> Ways => new(AllWays);

    /// <summary>The run of a day, counted from 1 November 2026: the schedules of these tests run at 04:00 UTC.</summary>
    private static DateTimeOffset Due(int day) => new DateTimeOffset(2026, 11, 1, 4, 0, 0, TimeSpan.Zero).AddDays(day - 1);

    private static Guid PlanId(int day, string code = Code) => Schedules.PlanId(FakeCallerContext.Tenant, FakeCallerContext.Company, code, Due(day));

    private static Guid ApprovalId(Guid plan) => Approvals.Id(FakeCallerContext.Tenant, FakeCallerContext.Company, plan);

    private static CommandContext Scheduler => new(FakeCallerContext.Tenant, FakeCallerContext.Company, ScheduleRunner.SystemActor);

    private static Deposit NewDeposit(decimal amount = 25m) => new(Guid.NewGuid(), "A-1", amount);

    private static RecordScheduleRun Record(int day, ScheduleRunOutcome outcome, Guid plan) => new(Guid.NewGuid(), Code, Due(day), outcome, plan, []);

    private static ScheduledStep Step(string command, string arguments) => new(command, JsonElement.Parse(arguments));

    private static readonly ScheduledStep DepositStep = Step(DepositMoney, """{"accountNo":"A-1","amount":10}""");

    private static readonly ScheduledStep InvoiceStep = Step(Issue, """{"accountNo":"A-1","invoiceDate":"2026-11-30","lines":[{"description":"Fee","quantity":1,"unitPrice":12}]}""");

    /// <summary>What each person may run now; whoever is not listed may run everything. It answers for the caller and for the principal of a schedule or a waiting plan.</summary>
    private sealed class Rights : ICommandAccessPolicy, ISchedulePrincipals
    {
        private readonly Dictionary<string, string[]> _of = new(StringComparer.Ordinal);

        /// <summary>The command the policy calls guarded, about access or a person's data (spec identity I61).</summary>
        public string? Guarded { get; set; }

        public void Give(string person, params string[] commands) => _of[person] = commands;

        public bool IsGuarded(string command) => command == Guarded;

        public TypedError? Check(Caller caller, CommandContract command) =>
            May(caller.Context.Actor.Id, command.Name) ? null : AllowOnlyPolicy.Refusal(command.Name);

        public Task<AccessDecision> AuthorizeAsync(
            TenantId tenant, CompanyId company, Actor runAs, Actor? onBehalfOf, string contractName, CancellationToken cancellationToken = default) =>
            Task.FromResult(May(runAs.Id, contractName)
                ? AccessDecision.Allow(new CommandContext(tenant, company, runAs, OnBehalfOf: onBehalfOf))
                : AccessDecision.Deny(AccessDenial.Forbidden, AllowOnlyPolicy.Refusal(contractName)));

        private bool May(string person, string command) => !_of.TryGetValue(person, out var allowed) || allowed.Contains(command, StringComparer.Ordinal);
    }

    /// <summary>The kernel's states as the surfaces read them; <see cref="After"/> runs right after a stream was read, as another request may.</summary>
    private sealed class Reads(IStateStore kernel) : IStateStore
    {
        public Func<StreamId, Task>? After { get; set; }

        public async Task<StateRow?> GetStateAsync(TenantId tenant, StreamId stream, CancellationToken cancellationToken = default)
        {
            var row = await kernel.GetStateAsync(tenant, stream, cancellationToken);
            await (After?.Invoke(stream) ?? Task.CompletedTask);
            return row;
        }

        public Task<IReadOnlyList<StateRow>> ListStatesAsync(TenantId tenant, string category, string keyPrefix, string? after, int limit, CancellationToken cancellationToken = default) =>
            kernel.ListStatesAsync(tenant, category, keyPrefix, after, limit, cancellationToken);
    }

    /// <summary>The kernel as the scheduler has it; with <see cref="Stops"/> the server stops before a run that waits is recorded.</summary>
    private sealed class SchedulersKernel(IKernel kernel) : IKernel
    {
        public bool Stops { get; set; }

        public Task<ExecutionResult> SimulateAsync(CommandContext context, CommandPlan plan, CancellationToken cancellationToken = default) =>
            kernel.SimulateAsync(context, plan, cancellationToken);

        public Task<ExecutionResult> ExecuteAsync(CommandContext context, CommandPlan plan, CancellationToken cancellationToken = default) =>
            Stops && plan.Commands is [RecordScheduleRun { Outcome: Waits }]
                ? throw new InvalidOperationException("The server stops.")
                : kernel.ExecuteAsync(context, plan, cancellationToken);
    }

    private sealed record Answer(string Way, bool Simulated, HttpStatusCode? Status, bool Accepted, JsonObject Body)
    {
        public TypedError[] Errors => Body["errors"] is JsonArray errors ? JsonSerializer.Deserialize<TypedError[]>(errors.ToJsonString(), ContractJson.Options)! : [];

        public bool Committed => Accepted && Bool(Body["committed"]);

        public bool Duplicate => Accepted && Bool(Body["duplicate"]);

        public override string ToString() => $"{Way}{(Simulated ? ", simulated" : "")}: {(int?)Status} {Body.ToJsonString()}";
    }

    /// <summary>
    /// The toy company on a clock moved by hand, 10 Nov 2026 at first: every toy command of a person or an agent waits for approval,
    /// account A-1 is open, and "owner" saved a schedule that deposits 10 and issues an invoice every day.
    /// </summary>
    private sealed class World(
        WebApplication app, InMemoryKernel kernel, SchedulersKernel schedulers, Reads reads, Rights rights, ScheduleQueueWorld.ManualTime clock, Action<string> signIn) : IAsyncDisposable
    {
        private readonly HttpClient _client = app.GetTestClient();

        private readonly ScheduleRunner _scheduler = new(schedulers, kernel.Catalog, kernel, kernel, rights, clock);

        private McpTestClient? _mcp;

        public InMemoryKernel Kernel => kernel;

        public Reads Reads => reads;

        public Rights Rights => rights;

        public int Deposits => Count("toy.deposited");

        public int Count(string contract) => kernel.Log.Count(e => e.ContractName == contract);

        public static async Task<World> StartAsync()
        {
            IModule[] modules = [new ToyModule(), new SchedulerModule(), new PolicyModule()];
            var clock = new ScheduleQueueWorld.ManualTime(Due(10).AddHours(6));
            var kernel = new InMemoryKernel(ModuleCatalog.Build(modules), clock)
                .DefineNumberSeries(new NumberSeriesDefinition(ToyModule.InvoiceSeries, "INV-", 4))
                .Seed(ToyModule.Account("A-1"), new AccountOpened("A-1", "Alice", AccountKind.Current));
            var (rights, reads, signedIn) = (new Rights(), new Reads(kernel), "nobody");
            var builder = NewDayHost.CreateBuilder(["--environment=Testing"], modules);
            builder.WebHost.UseTestServer();
            builder.Services.AddSingleton<IKernel>(kernel);
            builder.Services.AddSingleton<IStateStore>(reads);
            builder.Services.AddSingleton<ICommandAccessPolicy>(rights);
            builder.Services.AddSingleton<ISchedulePrincipals>(rights);
            builder.Services.AddSingleton<ICallerContext>(new FakeCallerContext(_ => new Caller(Person(signedIn, clock.Now), FakeCallerContext.Scopes("approval.decide"))));
            var app = builder.Build();
            app.MapNewDay();
            await app.StartAsync(Ct);
            var world = new World(app, kernel, new SchedulersKernel(kernel), reads, rights, clock, person => signedIn = person);
            world.Given(new UpdatePolicy(
                Guid.NewGuid(),
                [new PolicyRule("people", ActorKind.Person, "toy.*", AutonomyLevel.ApprovalRequired), new PolicyRule("agents", ActorKind.Agent, "toy.*", AutonomyLevel.ApprovalRequired)]));
            world.Given(NewSchedule(Code, DepositStep, InvoiceStep));
            return world;
        }

        public static CreateSchedule NewSchedule(string code, params ScheduledStep[] steps) =>
            new(Guid.NewGuid(), code, "Monthly fee", steps, new Recurrence("0 4 * * *", "UTC"));

        public CommandContext As(string person) => Person(person, clock.Now);

        /// <summary>The owner, or whoever is given, runs a command that needs nobody's approval.</summary>
        public void Given(Command command, CommandContext? context = null)
        {
            var result = kernel.Execute(context ?? As("owner"), CommandPlan.Of(command));
            Assert.True(result.Succeeded && result.Policy?.ApprovalId is null, $"Given {command.GetType().Name}: {KernelJson.Canonical(result.Errors)}");
        }

        /// <summary>The scheduler looks for due runs, half a minute after 04:00 UTC of that day or some minutes later.</summary>
        public Task<IReadOnlyList<ScheduleRunReport>> PollAsync(int day, int minutes = 0)
        {
            clock.Now = Due(day).AddMinutes(minutes).AddSeconds(30);
            return _scheduler.RunDueAsync(FakeCallerContext.Tenant, Ct);
        }

        public Task<IReadOnlyList<ScheduleRunReport>> PollLaterAsync(TimeSpan by)
        {
            clock.Now += by;
            return _scheduler.RunDueAsync(FakeCallerContext.Tenant, Ct);
        }

        /// <summary>The run of that day is due, and the policy holds it: the approval it waits for.</summary>
        public async Task<Guid> WaitingAsync(int day)
        {
            _ = await PollAsync(day);
            Assert.Equal((day, Waits), Runs()[^1]);
            Assert.Equal(ApprovalStatus.Pending, Status(ApprovalId(PlanId(day))));
            return ApprovalId(PlanId(day));
        }

        /// <summary>The run of that day is stored for approval, and the server stops before the schedule says that it waits.</summary>
        public async Task<Guid> StoppedAsync(int day)
        {
            schedulers.Stops = true;
            await Assert.ThrowsAsync<ScheduleRunException>(() => PollAsync(day));
            schedulers.Stops = false;
            Assert.Equal(ApprovalStatus.Pending, Status(ApprovalId(PlanId(day))));
            return ApprovalId(PlanId(day));
        }

        /// <summary>What the scheduler recorded, in order.</summary>
        public (int Day, ScheduleRunOutcome Outcome)[] Runs(string code = Code) =>
            [.. kernel.Log.Where(e => e.Stream == Schedules.Runs(FakeCallerContext.Company, code)).Select(e => (ScheduleRunRecorded)e.Event).Select(r => ((r.Occurrence - Due(1)).Days + 1, r.Outcome))];

        public ApprovalStatus? Status(Guid approval) =>
            ((ApprovalState?)kernel.Load(Approvals.Stream(FakeCallerContext.Company, approval)).State)?.Status;

        /// <summary>A plan over REST, as this person.</summary>
        public async Task<Answer> SendPlanAsync(string person, params JsonObject[] steps)
        {
            signIn(person);
            using var response = await PostAsync(_client, "/plans", Payloads.Plan(steps));
            return new Answer("REST plan", false, response.StatusCode, response.IsSuccessStatusCode, await BodyAsync(response));
        }

        /// <summary>Sends one command as this person. A tool of its own only executes, so MCP simulates through a plan either way.</summary>
        public async Task<Answer> SendAsync(string way, string person, string command, JsonObject input, bool simulate = false)
        {
            signIn(person);
            var plan = Payloads.Plan(Payloads.Step(command, input));
            if (way.StartsWith("MCP", StringComparison.Ordinal))
            {
                _mcp ??= await McpTestClient.ConnectAsync(app);
                var result = simulate ? await _mcp.CallAsync(McpToolSchema.SimulateTool, plan)
                    : way == "MCP" ? await _mcp.CallAsync(McpToolSchema.ToolName(command), input)
                    : await _mcp.CallAsync(McpToolSchema.ExecutePlanTool, plan);
                return new Answer(way, simulate, null, result.IsError != true, McpTestClient.Structured(result));
            }

            using var response = way == "REST"
                ? await PostAsync(_client, $"/commands/{command}{(simulate ? "/simulate" : "")}", input)
                : await PostAsync(_client, simulate ? "/simulate" : "/plans", plan);
            return new Answer(way, simulate, response.StatusCode, response.IsSuccessStatusCode, await BodyAsync(response));
        }

        public Task<Answer> ApproveAsync(string way, string person, Guid approval, bool simulate = false, Guid? commandId = null) =>
            SendAsync(way, person, Approve, new JsonObject { ["commandId"] = commandId ?? Guid.NewGuid(), ["approvalId"] = approval }, simulate);

        public async Task ApprovedAsync(string way, string person, Guid approval, Guid? commandId = null)
        {
            var answer = await ApproveAsync(way, person, approval, commandId: commandId);
            Assert.True(answer.Committed && !answer.Duplicate, answer.ToString());
            Assert.Equal(ApprovalStatus.Approved, Status(approval));
        }

        public async Task RejectedAsync(string person, Guid approval)
        {
            var answer = await SendAsync("REST", person, "approval.reject", new JsonObject { ["commandId"] = Guid.NewGuid(), ["approvalId"] = approval, ["reason"] = "incorrect" });
            Assert.True(answer.Committed, answer.ToString());
        }

        /// <summary>The errors with which every way of approving is refused, simulated and executed; nothing is written.</summary>
        public async Task<TypedError[]> RefusedAsync(string person, Guid approval, HttpStatusCode status)
        {
            var (log, answers) = (kernel.Log.Count, new List<Answer>());
            foreach (var way in AllWays)
            {
                answers.Add(await ApproveAsync(way, person, approval, simulate: true));
                answers.Add(await ApproveAsync(way, person, approval));
            }

            Assert.All(answers, a => Assert.True(!a.Accepted && a.Errors.Length > 0 && (a.Status ?? status) == status, a.ToString()));
            Assert.Single(answers.Select(a => Wire(a.Errors)).Distinct());
            Assert.Equal(log, kernel.Log.Count);
            return answers[0].Errors;
        }

        public async ValueTask DisposeAsync()
        {
            if (_mcp is not null)
            {
                await _mcp.DisposeAsync();
            }

            _client.Dispose();
            await app.DisposeAsync();
        }
    }

    private static CommandContext Person(string id, DateTimeOffset signedInAt) => new(
        FakeCallerContext.Tenant, FakeCallerContext.Company, new Actor(id, ActorKind.Person), Provenance: new Provenance(Payloads.Reason), SignedInAt: signedInAt);

    /// <summary>The access policy's own errors, naming exactly these commands in this order.</summary>
    private static void Lacks(TypedError[] errors, params string[] commands) =>
        Assert.Equal(commands.Select(c => (AllowOnlyPolicy.Code, (string?)("scope:" + c))), errors.Select(e => (e.Code, e.Rule)));

    private static void NotPending(TypedError[] errors, string status)
    {
        var error = Assert.Single(errors);
        Assert.Equal((ApprovalErrorCodes.NotPending, status), (error.Code, error.Args?["status"]));
    }

    /// <summary>Nobody runs this command themselves, so nobody approves it.</summary>
    private static void RefusedForTheRecord(TypedError[] errors)
    {
        var error = Assert.Single(errors);
        Assert.Equal((ContractErrorCodes.UnknownCommand, "approver-may-run-the-commands"), (error.Code, error.Rule));
        Assert.Contains(RecordRun, error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(Ways))]
    public async Task PE104_whoever_may_run_the_steps_approves_a_run_that_waits(string way)
    {
        // [SCENARIO] PE104, the issue: Y may approve, deposit and invoice, and has no right of the scheduler's.
        await using var w = await World.StartAsync();
        var approval = await w.WaitingAsync(11);
        w.Rights.Give("y", Approve, DepositMoney, Issue);
        var log = w.Kernel.Log.Count;

        var simulated = await w.ApproveAsync(way, "y", approval, simulate: true);

        Assert.True(simulated.Accepted, simulated.ToString());
        Assert.Equal((log, ApprovalStatus.Pending), (w.Kernel.Log.Count, w.Status(approval)));

        await w.ApprovedAsync(way, "y", approval);

        Assert.Equal((1, 1), (w.Deposits, w.Count("toy.invoice-issued")));
        Assert.Equal([(11, Waits), (11, Succeeded)], w.Runs());
        Assert.Empty(await w.PollAsync(11, minutes: 5));
    }

    [Fact]
    public async Task PE105_an_approver_who_may_not_run_a_step_reads_which_one_and_nothing_of_the_schedulers_record()
    {
        // [SCENARIO] PE105
        await using var w = await World.StartAsync();
        var approval = await w.WaitingAsync(11);

        w.Rights.Give("y", Approve, DepositMoney);
        Lacks(await w.RefusedAsync("y", approval, HttpStatusCode.Forbidden), Issue);
        w.Rights.Give("y", Approve);
        Lacks(await w.RefusedAsync("y", approval, HttpStatusCode.Forbidden), DepositMoney, Issue);
        Assert.Equal((ApprovalStatus.Pending, 0), (w.Status(approval), w.Deposits));

        w.Rights.Give("y", Approve, DepositMoney, Issue);
        await w.ApprovedAsync("REST", "y", approval);
    }

    [Fact]
    public async Task PE106_a_run_is_approved_after_later_ones_and_recorded_once()
    {
        // [SCENARIO] PE106: three days wait; the third is approved, then the first. The second goes on waiting.
        await using var w = await World.StartAsync();
        var (first, second, third) = (await w.WaitingAsync(11), await w.WaitingAsync(12), await w.WaitingAsync(13));

        await w.ApprovedAsync("REST", "y", third);
        await w.ApprovedAsync("MCP", "y", first);

        Assert.Equal([(11, Waits), (12, Waits), (13, Waits), (13, Succeeded), (11, Succeeded)], w.Runs());
        Assert.Equal((ApprovalStatus.Pending, 2), (w.Status(second), w.Deposits));
        Assert.Empty(await w.PollAsync(13, minutes: 5));
    }

    [Theory]
    [MemberData(nameof(Ways))]
    public async Task PE107_approved_again_it_answers_with_the_stored_result_or_that_it_is_answered(string way)
    {
        // [SCENARIO] PE107: the same command sent again, then other ones for the same approval.
        await using var w = await World.StartAsync();
        var (approval, commandId) = (await w.WaitingAsync(11), Guid.NewGuid());
        await w.ApprovedAsync(way, "y", approval, commandId);

        var again = await w.ApproveAsync(way, "y", approval, commandId: commandId);

        Assert.True(again.Duplicate, again.ToString());
        NotPending(await w.RefusedAsync("y", approval, HttpStatusCode.UnprocessableEntity), "approved");
        Assert.Equal((1, 1), (w.Deposits, w.Count("toy.invoice-issued")));
        Assert.Equal([(11, Waits), (11, Succeeded)], w.Runs());

        // The stored result is for whoever may run what ran.
        w.Rights.Give("z", Approve, DepositMoney);
        Lacks(await w.RefusedAsync("z", approval, HttpStatusCode.Forbidden), Issue);
    }

    [Fact]
    public async Task PE107_after_a_rejection_it_is_answered_and_the_run_is_recorded_refused_once()
    {
        // [SCENARIO] PE107: before and after the scheduler recorded the rejection.
        await using var w = await World.StartAsync();
        var approval = await w.WaitingAsync(11);
        await w.RejectedAsync("z", approval);

        NotPending(await w.RefusedAsync("y", approval, HttpStatusCode.UnprocessableEntity), "rejected");
        Assert.Equal([(11, Waits)], w.Runs());

        _ = await w.PollAsync(11, minutes: 5);
        NotPending(await w.RefusedAsync("y", approval, HttpStatusCode.UnprocessableEntity), "rejected");
        Assert.Empty(await w.PollAsync(11, minutes: 10));
        Assert.Equal([(11, Waits), (11, Refused)], w.Runs());
        Assert.Equal(0, w.Deposits);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PE107_answered_by_somebody_else_while_it_is_checked_it_is_answered(bool approved)
    {
        // [SCENARIO] PE107: Z answers right after the gateway read the approval, so the schedule waits for it no longer.
        await using var w = await World.StartAsync();
        var (approval, answered) = (await w.WaitingAsync(11), 0);
        w.Reads.After = async stream =>
        {
            if (stream == Approvals.Stream(FakeCallerContext.Company, approval) && answered++ == 0)
            {
                Command answer = approved ? new ApproveApproval(Guid.NewGuid(), approval) : new RejectApproval(Guid.NewGuid(), approval, RejectionReason.Incorrect);
                Assert.True(w.Kernel.Execute(w.As("z"), CommandPlan.Of(answer)).Committed);
                _ = await w.PollAsync(11, minutes: 5);
            }
        };

        var refused = await w.ApproveAsync("REST", "y", approval);

        Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.Status);
        NotPending(refused.Errors, approved ? "approved" : "rejected");
        Assert.Equal([(11, Waits), (11, approved ? Succeeded : Refused)], w.Runs());
    }

    [Fact]
    public async Task PE108_a_plan_that_approves_a_run_asks_everyone_for_its_steps_only()
    {
        // [SCENARIO] PE108: X asks for a plan that approves the run and opens an account; the policy holds that plan too.
        await using var w = await World.StartAsync();
        var run = await w.WaitingAsync(11);
        Task<Answer> AskAsync() => w.SendPlanAsync(
            "x",
            Payloads.Step(Approve, new JsonObject { ["commandId"] = Guid.NewGuid(), ["approvalId"] = run }),
            Payloads.Step(Open, Payloads.OpenAccount(Guid.NewGuid(), "N-1", "New")));

        // Nobody wraps what they could not approve.
        w.Rights.Give("x", Approve, Open, DepositMoney);
        Lacks((await AskAsync()).Errors, Issue);

        w.Rights.Give("x", Approve, Open, DepositMoney, Issue);
        var asked = await AskAsync();
        Assert.True(asked.Accepted && !asked.Committed, asked.ToString());
        var plan = Guid.Parse(Str(Obj(asked.Body["policy"])["approvalId"]));

        // X has lost a right since; then Y lacks it.
        w.Rights.Give("x", Approve, Open, DepositMoney);
        w.Rights.Give("y", Approve, Open, DepositMoney, Issue);
        var theirs = Assert.Single(await w.RefusedAsync("y", plan, HttpStatusCode.Forbidden));
        Assert.Equal((ApprovalErrorCodes.AskerNotPermitted, Issue), (theirs.Code, theirs.Args?["command"]));
        w.Rights.Give("x", Approve, Open, DepositMoney, Issue);
        w.Rights.Give("y", Approve, Open, DepositMoney);
        Lacks(await w.RefusedAsync("y", plan, HttpStatusCode.Forbidden), Issue);

        w.Rights.Give("y", Approve, Open, DepositMoney, Issue);
        await w.ApprovedAsync("MCP plan", "y", plan);
        Assert.Equal((ApprovalStatus.Approved, 1, 1), (w.Status(run), w.Deposits, w.Count("toy.account-opened") - 1));
        Assert.Equal([(11, Waits), (11, Succeeded)], w.Runs());
    }

    /// <summary>A plan made by hand, as the kernel stores it for approval.</summary>
    private static Guid ByHand(World w, Guid plan, params Command[] commands)
    {
        var asked = w.Kernel.Execute(w.As("owner"), new CommandPlan(plan, commands));
        Assert.Equal(ApprovalId(plan), asked.Policy?.ApprovalId);
        return ApprovalId(plan);
    }

    [Theory]
    [InlineData("its own")]
    [InlineData("another company's")]
    [InlineData("tomorrow's")]
    public async Task PE109_a_plan_by_hand_that_ends_like_a_run_is_not_approved(string id)
    {
        // [SCENARIO] PE109: with an id of its own, the id of another company's run, or the guessed one of tomorrow's. Y has every right.
        await using var w = await World.StartAsync();
        var guessed = id == "tomorrow's";
        var plan = guessed ? PlanId(11)
            : id == "its own" ? Guid.NewGuid()
            : Schedules.PlanId(FakeCallerContext.Tenant, new CompanyId(Guid.NewGuid()), Code, Due(11));
        var approval = ByHand(w, plan, NewDeposit(999m), Record(11, Succeeded, plan));

        RefusedForTheRecord(await w.RefusedAsync("y", approval, HttpStatusCode.Forbidden));

        // The scheduler finds its id taken and records that; with another id its own run waits. Neither lets the plan through.
        var report = Assert.Single(await w.PollAsync(11));
        (ScheduleRunOutcome, string?) recorded = guessed ? (Refused, KernelErrorCodes.CommandIdReused) : (Waits, null);
        Assert.Equal(recorded, (report.Outcome, report.Errors.SingleOrDefault()?.Code));
        RefusedForTheRecord(await w.RefusedAsync("y", approval, HttpStatusCode.Forbidden));
        Assert.Equal((ApprovalStatus.Pending, 0), (w.Status(approval), w.Deposits));
    }

    [Fact]
    public async Task PE109_the_id_of_a_run_that_waits_is_taken()
    {
        // [SCENARIO] PE109: no second plan can be stored under it, so what waits is what the scheduler sent.
        await using var w = await World.StartAsync();
        var approval = await w.WaitingAsync(11);

        var asked = w.Kernel.Execute(w.As("owner"), new CommandPlan(PlanId(11), [NewDeposit(999m), Record(11, Succeeded, PlanId(11))]));

        Assert.Equal(KernelErrorCodes.CommandIdReused, Assert.Single(asked.Errors).Code);
        await w.ApprovedAsync("REST", "y", approval);
        Assert.Equal(10m, w.Kernel.State<ToyAccount>(ToyModule.Account("A-1"))?.Balance);
    }

    [Theory]
    [InlineData("the record last", true)]
    [InlineData("the record first", false)]
    [InlineData("the record twice", false)]
    [InlineData("the record of another day last", false)]
    public async Task PE109_only_the_last_step_is_the_schedulers_own(string shape, bool approved)
    {
        // [SCENARIO] PE109: plans by hand with the guessed id, for each of which the scheduler's own record says that the run waits.
        await using var w = await World.StartAsync();
        var record = Record(12, Succeeded, PlanId(12));
        var approval = ByHand(w, PlanId(12), shape switch
        {
            "the record last" => [NewDeposit(), record],
            "the record first" => [record, NewDeposit()],
            "the record twice" => [Record(11, Succeeded, PlanId(11)), NewDeposit(), record],
            _ => [NewDeposit(), Record(13, Succeeded, PlanId(12))],
        });
        Assert.True(w.Kernel.Execute(Scheduler, CommandPlan.Of(Record(12, Waits, PlanId(12)))).Committed);

        if (approved)
        {
            await w.ApprovedAsync("REST", "y", approval);
            return;
        }

        RefusedForTheRecord(await w.RefusedAsync("y", approval, HttpStatusCode.Forbidden));
    }

    [Theory]
    [MemberData(nameof(Ways))]
    public async Task PE110_nobody_sends_the_schedulers_record(string way)
    {
        // [SCENARIO] PE110: not alone and not for a run that waits, whatever the caller may run.
        await using var w = await World.StartAsync();
        _ = await w.WaitingAsync(11);
        var log = w.Kernel.Log.Count;
        foreach (var simulate in new[] { true, false })
        {
            var input = Obj(JsonSerializer.SerializeToNode(Record(11, Succeeded, PlanId(11)), ContractJson.Options));

            var answer = await w.SendAsync(way, "y", RecordRun, input, simulate);

            Assert.False(answer.Accepted, answer.ToString());
            Assert.Equal(ContractErrorCodes.UnknownCommand, Assert.Single(answer.Errors).Code);
        }

        Assert.Equal(log, w.Kernel.Log.Count);
    }

    [Fact]
    public async Task PE113_a_run_of_a_paused_schedule_is_approved_once_the_schedule_goes_on()
    {
        // [SCENARIO] PE113: a paused schedule runs nothing (X25), and says so.
        await using var w = await World.StartAsync();
        var approval = await w.WaitingAsync(11);
        w.Given(new PauseSchedule(Guid.NewGuid(), Code));

        Assert.Equal(ScheduleErrorCodes.Paused, Assert.Single(await w.RefusedAsync("y", approval, HttpStatusCode.UnprocessableEntity)).Code);
        Assert.Equal((ApprovalStatus.Pending, 0), (w.Status(approval), w.Deposits));

        w.Given(new ResumeSchedule(Guid.NewGuid(), Code));
        await w.ApprovedAsync("MCP", "y", approval);
        Assert.Equal([(11, Waits), (11, Succeeded)], w.Runs());
    }

    [Fact]
    public async Task PE115_after_a_stop_the_next_poll_says_that_the_run_waits()
    {
        // [SCENARIO] PE115: the plan is stored, and the schedule does not say so yet. The next poll of that day builds the same plan.
        await using var w = await World.StartAsync();
        var approval = await w.StoppedAsync(11);
        RefusedForTheRecord(await w.RefusedAsync("y", approval, HttpStatusCode.Forbidden));
        Assert.Empty(w.Runs());

        _ = await w.PollAsync(11, minutes: 1);

        Assert.Equal([(11, Waits)], w.Runs());
        await w.ApprovedAsync("REST", "y", approval);
        Assert.Equal([(11, Waits), (11, Succeeded)], w.Runs());
    }

    [Fact]
    public async Task PE115_after_a_stop_a_run_that_was_missed_since_can_only_be_rejected()
    {
        // [SCENARIO] PE115: by the next poll the run of the 12th is due, so that of the 11th is recorded missed. Its approval stays.
        await using var w = await World.StartAsync();
        var approval = await w.StoppedAsync(11);

        _ = await w.PollAsync(12);

        (int, ScheduleRunOutcome)[] runs = [(11, ScheduleRunOutcome.Missed), (12, Waits)];
        Assert.Equal(runs, w.Runs());
        RefusedForTheRecord(await w.RefusedAsync("y", approval, HttpStatusCode.Forbidden));
        await w.RejectedAsync("y", approval);
        Assert.Empty(await w.PollAsync(12, minutes: 1));
        Assert.Equal(runs, w.Runs());
        await w.ApprovedAsync("REST", "y", ApprovalId(PlanId(12)));
    }

    [Fact]
    public async Task PE116_whoever_saved_the_schedule_or_whose_agent_did_does_not_approve_its_run()
    {
        // [SCENARIO] PE116: four eyes (decision 8). Each of the two is somebody else for the other's run.
        await using var w = await World.StartAsync();
        const string Agents = "agents-fee";
        w.Given(World.NewSchedule(Agents, DepositStep), w.As("bot") with { Actor = new Actor("bot", ActorKind.Agent), OnBehalfOf = new Actor("ann", ActorKind.Person) });
        _ = await w.PollAsync(11);
        var (owners, agents) = (ApprovalId(PlanId(11)), ApprovalId(PlanId(11, Agents)));

        foreach (var (person, run) in new[] { ("owner", owners), ("ann", agents) })
        {
            var error = Assert.Single(await w.RefusedAsync(person, run, HttpStatusCode.UnprocessableEntity));
            Assert.Equal((ApprovalErrorCodes.SelfApproval, "four-eyes"), (error.Code, error.Rule));
        }

        Assert.Equal([(11, Waits)], w.Runs());
        Assert.Equal([(11, Waits)], w.Runs(Agents));
        await w.ApprovedAsync("REST", "ann", owners);
        await w.ApprovedAsync("MCP", "owner", agents);
        Assert.Equal([(11, Waits), (11, Succeeded)], w.Runs(Agents));
    }

    [Fact]
    public async Task PE117_a_guarded_step_asks_for_its_own_right()
    {
        // [SCENARIO] PE117, identity I61: the policy guards the second step. The right to the other one is not enough, and nothing
        // of the scheduler's record is asked for beside it.
        await using var w = await World.StartAsync();
        w.Rights.Guarded = Issue;
        var approval = await w.WaitingAsync(11);

        w.Rights.Give("y", Approve, DepositMoney);
        Lacks(await w.RefusedAsync("y", approval, HttpStatusCode.Forbidden), Issue);

        w.Rights.Give("y", Approve, DepositMoney, Issue);
        await w.ApprovedAsync("REST", "y", approval);
    }

    // --- PE-P6 ---------------------------------------------------------------------------------------------------------------------------

    private enum Turn
    {
        NextDay,
        Poll,
        Approve,
        Reject,
        SendAgain,
        Pause,
        Resume,
    }

    private static readonly Gen<(Turn What, int Which, int Way)[]> Stories = Gen.Select(
        Gen.Frequency(
            (6, Gen.Const(Turn.NextDay)), (2, Gen.Const(Turn.Poll)), (6, Gen.Const(Turn.Approve)), (3, Gen.Const(Turn.Reject)),
            (2, Gen.Const(Turn.SendAgain)), (2, Gen.Const(Turn.Pause)), (3, Gen.Const(Turn.Resume))),
        Gen.Int[0, 5],
        Gen.Int[0, 3]).Array[10, 30];

    /// <summary>A run of a story: its approval, and whether its answer is recorded in the schedule.</summary>
    private sealed record Run(int Day, Guid Approval)
    {
        public ApprovalStatus Status { get; set; }

        public bool Recorded { get; set; }
    }

    [Fact]
    public async Task PE_P6_every_run_is_recorded_once_whatever_the_order_of_answers_and_polls()
    {
        // [INVARIANT] PE-P6: random stories of one schedule: days that pass, answers over any way, the same request again, pauses. Each
        // answer is what the state of the run asks for. In the end every approved run is recorded succeeded and every rejected one
        // refused, once each; the money of exactly the approved ones moved; and what still waits is recorded as waiting only.
        await using var w = await World.StartAsync();
        w.Given(new PauseSchedule(Guid.NewGuid(), Code));
        var (story, day) = (0, 10);
        var (approved, late, paused, again, answered) = (0, 0, 0, 0, 0);
        await Stories.SampleAsync(async turns =>
        {
            var code = $"story-{story++}";
            var runs = new List<Run>();
            var expected = new List<(int Day, ScheduleRunOutcome Outcome)>();
            var enabled = true;
            (string Way, Guid Approval, Guid CommandId)? last = null;
            var deposits = w.Deposits;
            w.Given(World.NewSchedule(code, DepositStep));

            void Polled(int? due)
            {
                foreach (var run in runs.Where(r => r.Status == ApprovalStatus.Rejected && !r.Recorded))
                {
                    run.Recorded = true;
                    expected.Add((run.Day, Refused));
                }

                if (due is { } today && enabled)
                {
                    runs.Add(new Run(today, ApprovalId(PlanId(today, code))));
                    expected.Add((today, Waits));
                }
            }

            foreach (var (what, which, way) in turns)
            {
                var run = runs.Count > 0 ? runs[which % runs.Count] : null;
                switch (what)
                {
                    case Turn.NextDay:
                        _ = await w.PollAsync(++day);
                        Polled(day);
                        break;
                    case Turn.Poll:
                        _ = await w.PollLaterAsync(TimeSpan.FromMinutes(1));
                        Polled(null);
                        break;
                    case Turn.Approve when run is not null:
                        var commandId = Guid.NewGuid();
                        var answer = await w.ApproveAsync(AllWays[way], "y", run.Approval, commandId: commandId);
                        if (run.Status == ApprovalStatus.Pending && enabled)
                        {
                            Assert.True(answer.Committed && !answer.Duplicate, answer.ToString());
                            (run.Status, run.Recorded, last) = (ApprovalStatus.Approved, true, (AllWays[way], run.Approval, commandId));
                            expected.Add((run.Day, Succeeded));
                            approved++;
                            late += run == runs[^1] ? 0 : 1;
                            break;
                        }

                        Assert.Equal(run.Status == ApprovalStatus.Pending ? ScheduleErrorCodes.Paused : ApprovalErrorCodes.NotPending, Assert.Single(answer.Errors).Code);
                        paused += run.Status == ApprovalStatus.Pending ? 1 : 0;
                        answered += run.Status == ApprovalStatus.Pending ? 0 : 1;
                        break;
                    case Turn.Reject when run is { Status: ApprovalStatus.Pending }:
                        await w.RejectedAsync("z", run.Approval);
                        run.Status = ApprovalStatus.Rejected;
                        break;
                    case Turn.SendAgain when last is { } sent:
                        var stored = await w.ApproveAsync(sent.Way, "y", sent.Approval, commandId: sent.CommandId);
                        Assert.True(stored.Duplicate, stored.ToString());
                        again++;
                        break;
                    case Turn.Pause or Turn.Resume:
                        enabled = what == Turn.Resume;
                        w.Given(enabled ? new ResumeSchedule(Guid.NewGuid(), code) : new PauseSchedule(Guid.NewGuid(), code));
                        break;
                }
            }

            w.Given(new PauseSchedule(Guid.NewGuid(), code));
            _ = await w.PollLaterAsync(TimeSpan.FromMinutes(1));
            Polled(null);
            Assert.Equal(expected, w.Runs(code));
            Assert.Equal(runs.Count(r => r.Status == ApprovalStatus.Approved), w.Deposits - deposits);
            Assert.All(runs, r => Assert.Equal(r.Status, w.Status(r.Approval)));
        }, iter: 100, threads: 1);

        // So many stories of such a length reach each number at least twice over.
        Assert.True(
            approved > 20 && late > 5 && paused > 3 && again > 3 && answered > 3,
            $"The stories must reach every answer: {approved} approved, {late} of them after later runs; {paused} while paused; {again} sent again; {answered} answered before.");
    }
}
