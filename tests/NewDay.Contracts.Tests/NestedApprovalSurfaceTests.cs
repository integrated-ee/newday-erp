using System.Net;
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
/// Spec docs/specs/slice-4/policy-engine.md decision 16, PE74–PE79 and PE-P5 (#921) on the real host: when an approval's plan
/// approves another approval, the person who approves must be allowed every command that will run, at any depth, and so must
/// everyone whose plan approves it on the way there, with the rights they have at that moment. The kernel's part is in <c>NestedApprovalScenarios</c>.
/// </summary>
public sealed class NestedApprovalSurfaceTests
{
    private const string Approve = "approval.approve";

    private const string Open = "toy.open-account";

    private const string DepositMoney = "toy.deposit";

    private const string Issue = "toy.issue-invoice";

    /// <summary>
    /// What each person may run now; a test changes it to take a right away, and whoever is not listed may run everything. It
    /// answers for the caller and, as the identity store does for a schedule's principal, for a person who is not calling.
    /// </summary>
    private sealed class Rights : ICommandAccessPolicy, ISchedulePrincipals
    {
        private readonly Dictionary<string, string[]> _of = new(StringComparer.Ordinal);

        public void Give(string person, params string[] commands) => _of[person] = commands;

        public TypedError? Check(Caller caller, CommandContract command) =>
            May(caller.Context.Actor.Id, command.Name) ? null : AllowOnlyPolicy.Refusal(command.Name);

        public Task<AccessDecision> AuthorizeAsync(
            TenantId tenant, CompanyId company, Actor runAs, Actor? onBehalfOf, string contractName, CancellationToken cancellationToken = default) =>
            Task.FromResult(May(runAs.Id, contractName)
                ? AccessDecision.Allow(new CommandContext(tenant, company, runAs, OnBehalfOf: onBehalfOf))
                : AccessDecision.Deny(AccessDenial.Forbidden, AllowOnlyPolicy.Refusal(contractName)));

        private bool May(string person, string command) => !_of.TryGetValue(person, out var allowed) || allowed.Contains(command, StringComparer.Ordinal);
    }

    private sealed record Started(WebApplication App, HttpClient Client, InMemoryKernel Kernel, Rights Rights, Action<string> SignIn) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await App.DisposeAsync();
        }
    }

    private static CommandContext Person(string id, string reason = Payloads.Reason) => new(
        FakeCallerContext.Tenant, FakeCallerContext.Company, new Actor(id, ActorKind.Person), Provenance: new Provenance(reason), SignedInAt: DateTimeOffset.UtcNow);

    /// <summary>The toy company where every toy command waits for approval, whoever asks; account A-1 is open.</summary>
    private static async Task<Started> StartAsync()
    {
        IModule[] modules = [new ToyModule(), new PolicyModule(), new MachineModule()];
        var kernel = new InMemoryKernel(modules)
            .DefineNumberSeries(new NumberSeriesDefinition(ToyModule.InvoiceSeries, "INV-", 4))
            .Seed(ToyModule.Account("A-1"), new AccountOpened("A-1", "Alice", AccountKind.Current));
        PolicyRule[] rules =
        [
            new("people", ActorKind.Person, "toy.*", AutonomyLevel.ApprovalRequired),
            new("agents", ActorKind.Agent, "toy.*", AutonomyLevel.ApprovalRequired),
            new("machine", ActorKind.Person, "machine.*", AutonomyLevel.ApprovalRequired),
        ];
        var saved = kernel.Execute(Person("owner"), CommandPlan.Of(new UpdatePolicy(Guid.NewGuid(), rules)));
        Assert.True(saved.Committed, KernelJson.Canonical(saved.Errors));

        var rights = new Rights();
        var signedIn = "nobody";
        var builder = NewDayHost.CreateBuilder(["--environment=Testing"], modules);
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton<IKernel>(kernel);
        builder.Services.AddSingleton<ICommandAccessPolicy>(rights);
        builder.Services.AddSingleton<ISchedulePrincipals>(rights);
        builder.Services.AddSingleton<ICallerContext>(new FakeCallerContext(_ => new Caller(Person(signedIn), FakeCallerContext.Scopes("toy.accounting", "approval.decide"))));
        var app = builder.Build();
        app.MapNewDay();
        await app.StartAsync(Ct);
        return new Started(app, app.GetTestClient(), kernel, rights, person => signedIn = person);
    }

    private static Guid Ask(Started s, CommandContext who, params Command[] commands)
    {
        var asked = s.Kernel.Execute(who, new CommandPlan(Guid.NewGuid(), commands));
        Assert.False(asked.Committed);
        return asked.Policy?.ApprovalId ?? throw new InvalidOperationException($"Given: {who.Actor.Id}'s plan must wait for approval, got {KernelJson.Canonical(asked.Errors)}.");
    }

    private static OpenAccount NewAccount() => new(Guid.NewGuid(), "N-" + Guid.NewGuid().ToString("N"), "New", AccountKind.Current);

    private static Deposit NewDeposit(decimal amount = 25.00m) => new(Guid.NewGuid(), "A-1", amount);

    private static IssueInvoice NewInvoice() => new(Guid.NewGuid(), "A-1", new DateOnly(2026, 11, 30), [new InvoiceLine("Consulting", 1m, 10m)]);

    private static JsonObject ApproveBody(Guid approval) => new() { ["commandId"] = Guid.NewGuid(), ["approvalId"] = approval };

    private static ApprovalStatus Status(Started s, Guid approval) =>
        ((ApprovalState?)s.Kernel.Load(Approvals.Stream(FakeCallerContext.Company, approval)).State)?.Status ?? throw new InvalidOperationException("No such approval.");

    /// <summary>
    /// The errors every way of approving answers with: the command route and a plan, simulated and executed. Nothing is
    /// written and the approval still waits.
    /// </summary>
    private static async Task<(TypedError[] Errors, string Body)> RefusedAsync(Started s, string person, Guid approval, HttpStatusCode status)
    {
        s.SignIn(person);
        var log = s.Kernel.Log.Count;
        var answers = new List<(string Errors, string Body)>();
        TypedError[] errors = [];
        foreach (var route in new[] { "/commands/approval.approve/simulate", "/simulate", "/commands/approval.approve", "/plans" })
        {
            var body = route.StartsWith("/commands", StringComparison.Ordinal) ? ApproveBody(approval) : Payloads.Plan(Payloads.Step(Approve, ApproveBody(approval)));
            using var response = await PostAsync(s.Client, route, body);
            var text = await response.Content.ReadAsStringAsync(Ct);
            Assert.True(status == response.StatusCode, $"{route}: expected {(int)status}, got {(int)response.StatusCode}: {text}");
            errors = await ErrorsOfAsync(response);
            Assert.NotEmpty(errors);
            answers.Add((Wire(errors), text));
        }

        Assert.Single(answers.Select(a => a.Errors).Distinct());
        Assert.Equal(log, s.Kernel.Log.Count);
        Assert.Equal(ApprovalStatus.Pending, Status(s, approval));
        return (errors, string.Join('\n', answers.Select(a => a.Body)));
    }

    /// <summary>The errors of an error response (403) or of a refused result (422): both have the member <c>errors</c>.</summary>
    private static async Task<TypedError[]> ErrorsOfAsync(HttpResponseMessage response) =>
        System.Text.Json.JsonSerializer.Deserialize<TypedError[]>(Arr((await BodyAsync(response))["errors"]).ToJsonString(), ContractJson.Options)!;

    private static async Task ApprovedAsync(Started s, string person, Guid approval)
    {
        s.SignIn(person);
        using var response = await PostAsync(s.Client, "/commands/approval.approve", ApproveBody(approval));
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{(int)response.StatusCode}: {text}");
        Assert.True(Bool(Obj(JsonNode.Parse(text))["committed"]), text);
        Assert.Equal(ApprovalStatus.Approved, Status(s, approval));
    }

    /// <summary>The access policy's own errors, naming exactly these commands in this order (a command named twice counts once).</summary>
    private static void Lacks(IEnumerable<TypedError> errors, params string[] commands) =>
        Assert.Equal(commands.Select(c => (AllowOnlyPolicy.Code, (string?)("scope:" + c))), errors.Select(e => (e.Code, e.Rule)).Distinct());

    /// <summary>What an error says of one command: the access policy's own code for the approver, one code for whoever asked for a plan around it.</summary>
    private static (string Code, string? Rule, string? Command) Refusal(string command, bool approverLacksIt) => approverLacksIt
        ? (AllowOnlyPolicy.Code, "scope:" + command, null)
        : (ApprovalErrorCodes.AskerNotPermitted, "asker-may-run-the-commands", command);

    /// <summary>These refusals in this order (a command named twice counts once), each asker's with the command as its argument.</summary>
    private static void Refuses(IEnumerable<TypedError> errors, params (string Code, string? Rule, string? Command)[] expected) =>
        Assert.Equal(expected, errors.Select(e => (e.Code, e.Rule, e.Code == ApprovalErrorCodes.AskerNotPermitted ? e.Args?["command"] : null)).Distinct());

    /// <summary>The approver may run them all; someone who asked for a plan around these commands may not.</summary>
    private static void AskerLacks(IEnumerable<TypedError> errors, params string[] commands) =>
        Refuses(errors, [.. commands.Select(c => Refusal(c, approverLacksIt: false))]);

    private static int Count(Started s, string contract) => s.Kernel.Log.Count(e => e.ContractName == contract);

    [Fact]
    public async Task PE74_the_approver_and_whoever_wrapped_the_approval_both_need_the_right_when_it_is_approved()
    {
        // [SCENARIO] PE74, the issue's X and Y. A deposit waits. X, who may deposit, sends one plan over REST: approve it, and open
        // an account; the plan waits as a whole. X loses the right. Y, who never had it, approves X's plan.
        await using var s = await StartAsync();
        var waiting = Ask(s, Person("asker"), NewDeposit());
        s.Rights.Give("x", Approve, Open, DepositMoney);
        s.Rights.Give("y", Approve, Open);
        s.SignIn("x");
        var open = NewAccount();
        Guid wrapped;
        using (var response = await PostAsync(s.Client, "/plans", Payloads.Plan(
            Payloads.Step(Approve, ApproveBody(waiting)), Payloads.Step(Open, Payloads.OpenAccount(open.CommandId, open.AccountNo, open.Name)))))
        {
            var body = await BodyAsync(response);
            Assert.False(Bool(body["committed"]));
            wrapped = Guid.Parse(Str(Obj(body["policy"])["approvalId"]));
        }

        s.Rights.Give("x", Approve, Open);

        var (errors, _) = await RefusedAsync(s, "y", wrapped, HttpStatusCode.Forbidden);

        // Both lack it: the approver reads about their own right.
        Lacks(errors, DepositMoney);
        Assert.Equal(ApprovalStatus.Pending, Status(s, waiting));
        Assert.Equal(0, Count(s, "toy.deposited"));

        // Y's right alone is not enough: the plan approves the deposit in X's name, and X may not deposit any more.
        s.Rights.Give("y", Approve, Open, DepositMoney);
        AskerLacks((await RefusedAsync(s, "y", wrapped, HttpStatusCode.Forbidden)).Errors, DepositMoney);

        // Decided when approving, with the rights of that moment: once both have it, Y approves the same plan.
        s.Rights.Give("x", Approve, Open, DepositMoney);
        await ApprovedAsync(s, "y", wrapped);
        Assert.Equal(ApprovalStatus.Approved, Status(s, waiting));
        Assert.Equal(1, Count(s, "toy.deposited"));
    }

    [Fact]
    public async Task PE74_nobody_wraps_an_approval_they_could_not_give()
    {
        // [SCENARIO] PE74, the asking side, one level further in: X may not deposit, so X cannot ask for a plan that approves a plan that deposits.
        await using var s = await StartAsync();
        var waiting = Ask(s, Person("asker"), NewDeposit());
        var middle = Ask(s, Person("other"), new ApproveApproval(Guid.NewGuid(), waiting), NewAccount());
        s.Rights.Give("x", Approve, Open);
        s.SignIn("x");
        var log = s.Kernel.Log.Count;

        using var response = await PostAsync(s.Client, "/plans", Payloads.Plan(
            Payloads.Step(Approve, ApproveBody(middle)), Payloads.Step(Open, Payloads.OpenAccount(Guid.NewGuid(), "N-1", "New"))));

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Lacks([await SingleErrorAsync(response)], DepositMoney);
        Assert.Equal(log, s.Kernel.Log.Count);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(12)]
    public async Task PE75_the_missing_right_is_found_at_any_depth(int wrappers)
    {
        // [SCENARIO] PE75: only the innermost approval holds the deposit.
        await using var s = await StartAsync();
        var approval = Ask(s, Person("asker"), NewDeposit());
        for (var i = 1; i <= wrappers; i++)
        {
            approval = Ask(s, Person("wrapper-" + i), new ApproveApproval(Guid.NewGuid(), approval), NewAccount());
        }

        s.Rights.Give("y", Approve, Open);

        Lacks((await RefusedAsync(s, "y", approval, HttpStatusCode.Forbidden)).Errors, DepositMoney);

        s.Rights.Give("y", Approve, Open, DepositMoney);
        await ApprovedAsync(s, "y", approval);
        Assert.Equal((1, wrappers + 1), (Count(s, "toy.deposited"), Count(s, "toy.account-opened")));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task PE75a_a_wrapper_at_any_level_who_lost_the_right_refuses_it_for_an_approver_who_has_it(int lost)
    {
        // [SCENARIO] PE75a: three wrappers; one of them may not deposit now.
        await using var s = await StartAsync();
        var approval = Ask(s, Person("asker"), NewDeposit());
        for (var i = 1; i <= 3; i++)
        {
            approval = Ask(s, Person("wrapper-" + i), new ApproveApproval(Guid.NewGuid(), approval), NewAccount());
        }

        s.Rights.Give("y", Approve, Open, DepositMoney);
        s.Rights.Give("wrapper-" + lost, Approve, Open);

        AskerLacks((await RefusedAsync(s, "y", approval, HttpStatusCode.Forbidden)).Errors, DepositMoney);

        s.Rights.Give("wrapper-" + lost, Approve, DepositMoney);
        if (lost > 1)
        {
            // The accounts of the levels inside theirs are theirs to answer for too.
            AskerLacks((await RefusedAsync(s, "y", approval, HttpStatusCode.Forbidden)).Errors, Open);
            s.Rights.Give("wrapper-" + lost, Approve, DepositMoney, Open);
        }

        // Wrapper 1 approves the deposit only; their own account is what they asked for, which Y answers for, as for any request.
        await ApprovedAsync(s, "y", approval);
        Assert.Equal(1, Count(s, "toy.deposited"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PE76_every_inner_approval_is_followed_and_the_missing_commands_are_named_in_the_order_they_would_run(bool innerFirst)
    {
        // [SCENARIO] PE76: the plan approves two approvals and issues an invoice. Y may open accounts (the first inner approval), but
        // neither deposit (the second) nor invoice (the plan's own).
        await using var s = await StartAsync();
        var opens = Ask(s, Person("asker"), NewAccount());
        var deposits = Ask(s, Person("asker"), NewDeposit());
        Command[] inner = [new ApproveApproval(Guid.NewGuid(), opens), new ApproveApproval(Guid.NewGuid(), deposits)];
        var plan = Ask(s, Person("x"), innerFirst ? [.. inner, NewInvoice()] : [NewInvoice(), .. inner]);
        s.Rights.Give("y", Approve, Open);

        Lacks((await RefusedAsync(s, "y", plan, HttpStatusCode.Forbidden)).Errors, innerFirst ? [DepositMoney, Issue] : [Issue, DepositMoney]);

        s.Rights.Give("y", Approve, Open, Issue);
        Lacks((await RefusedAsync(s, "y", plan, HttpStatusCode.Forbidden)).Errors, DepositMoney);
        s.Rights.Give("y", Approve, DepositMoney, Issue);
        Lacks((await RefusedAsync(s, "y", plan, HttpStatusCode.Forbidden)).Errors, Open);
    }

    [Fact]
    public async Task PE77_the_refusal_names_the_command_and_the_right_and_nothing_of_what_it_would_do()
    {
        // [SCENARIO] PE77: the four answers together hold nothing of the inner deposit but its command's name.
        await using var s = await StartAsync();
        var agent = Person("person-9", "SECRET-REASON") with { Actor = new Actor("SECRET-AGENT", ActorKind.Agent), OnBehalfOf = new Actor("SECRET-PERSON", ActorKind.Person), SignedInAt = null };
        var waiting = Ask(s, agent, new Deposit(Guid.NewGuid(), "A-1", 987654.32m, "SECRET-NOTE"));
        var wrapped = Ask(s, Person("x"), new ApproveApproval(Guid.NewGuid(), waiting), NewAccount());
        s.Rights.Give("y", Approve, Open);

        var (errors, bodies) = await RefusedAsync(s, "y", wrapped, HttpStatusCode.Forbidden);

        Lacks(errors, DepositMoney);
        Assert.Contains(DepositMoney, errors[0].Message, StringComparison.Ordinal);
        foreach (var hidden in new[] { "SECRET", "987654", "A-1", waiting.ToString("D") })
        {
            Assert.DoesNotContain(hidden, bodies, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task PE78_an_internal_command_in_an_inner_approval_is_refused_as_in_the_approval_itself()
    {
        // [SCENARIO] PE78: a command no person may send is not approved through a wrapper either, whatever the approver may run.
        await using var s = await StartAsync();
        var direct = Ask(s, Person("asker"), new MachineOnly(Guid.NewGuid(), "k"));
        var wrapped = Ask(s, Person("x"), new ApproveApproval(Guid.NewGuid(), direct), NewAccount());
        s.Rights.Give("y", Approve, Open, "machine.only");

        var expected = (await RefusedAsync(s, "y", direct, HttpStatusCode.Forbidden)).Errors.Select(e => (e.Code, e.Rule));
        var actual = (await RefusedAsync(s, "y", wrapped, HttpStatusCode.Forbidden)).Errors.Select(e => (e.Code, e.Rule));

        Assert.Equal(expected, actual);
        Assert.Equal(0, Count(s, "machine.done"));
    }

    private static async Task Within(Func<Task> check) =>
        await Task.Run(check, Ct).WaitAsync(TimeSpan.FromSeconds(60), Ct);

    /// <summary>Stores an approval with these steps as if it had been asked for, which the kernel itself refuses for these (PE86).</summary>
    private static void Seed(Started s, Guid id, string asker, params Command[] commands)
    {
        var template = (ApprovalRequested)s.Kernel.Log.First(e => e.Event is ApprovalRequested).Event;
        s.Kernel.Seed(Approvals.Stream(FakeCallerContext.Company, id), template with
        {
            ApprovalId = id,
            PlanId = Guid.NewGuid(),
            RequestedBy = new Actor(asker, ActorKind.Person),
            OnBehalfOf = null,
            Steps = [.. commands.Select(c => new ProposedStep(ContractNameAttribute.Of(c.GetType())!, System.Text.Json.JsonElement.Parse(KernelJson.Canonical((object)c))))],
        });
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task PE79_a_cycle_ends_in_a_typed_refusal(int length)
    {
        // [SCENARIO] PE79: the check follows each approval once. A right missing inside the cycle is still found; with every right the
        // kernel refuses what cannot run.
        await using var s = await StartAsync();
        _ = Ask(s, Person("asker"), NewDeposit());
        var ids = Enumerable.Range(0, length).Select(_ => Guid.NewGuid()).ToArray();
        for (var i = 0; i < length; i++)
        {
            Command last = i == length - 1 ? NewDeposit() : NewAccount();
            Seed(s, ids[i], "asker-" + i, new ApproveApproval(Guid.NewGuid(), ids[(i + 1) % length]), last);
        }

        s.Rights.Give("y", Approve, Open);
        await Within(async () => Lacks((await RefusedAsync(s, "y", ids[0], HttpStatusCode.Forbidden)).Errors, DepositMoney));

        s.Rights.Give("y", Approve, Open, DepositMoney);
        await Within(async () => Assert.Equal(ApprovalErrorCodes.NotPending, Assert.Single((await RefusedAsync(s, "y", ids[0], HttpStatusCode.UnprocessableEntity)).Errors).Code));
    }

    [Theory]
    [InlineData("missing", ApprovalErrorCodes.NotFound)]
    [InlineData("rejected", ApprovalErrorCodes.NotPending)]
    [InlineData("approved", ApprovalErrorCodes.NotPending)]
    public async Task PE79_an_inner_approval_that_cannot_be_approved_is_a_typed_refusal(string inner, string code)
    {
        // [SCENARIO] PE79, for a person with every right.
        await using var s = await StartAsync();
        var waiting = Ask(s, Person("asker"), NewDeposit());
        var plan = Guid.NewGuid();
        if (inner == "missing")
        {
            Seed(s, plan, "x", new ApproveApproval(Guid.NewGuid(), Guid.NewGuid()), NewAccount());
        }
        else
        {
            plan = Ask(s, Person("x"), new ApproveApproval(Guid.NewGuid(), waiting), NewAccount());
            Command answer = inner == "approved" ? new ApproveApproval(Guid.NewGuid(), waiting) : new RejectApproval(Guid.NewGuid(), waiting, RejectionReason.Incorrect);
            Assert.True(s.Kernel.Execute(Person("z"), CommandPlan.Of(answer)).Committed);
        }

        s.Rights.Give("y", Approve, Open, DepositMoney);

        var error = Assert.Single((await RefusedAsync(s, "y", plan, HttpStatusCode.UnprocessableEntity)).Errors);
        Assert.Equal((code, "approvalId"), (error.Code, error.Field));
    }

    // --- PE-P5 ---------------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// One approval of a random tree: its own commands, before which of them it approves how many of the approvals still loose, and
    /// what the person who asked for it may run now.
    /// </summary>
    private sealed record Level(string[] Own, int Takes, int At, bool[] May);

    private static readonly string[] Everything = [Open, DepositMoney, Issue];

    /// <summary>True four times out of five, so that both answers are reached.</summary>
    private static readonly Gen<bool[]> MayGen = Gen.Int[0, 4].Select(i => i > 0).Array[3];

    private static readonly Gen<(Level[] Levels, bool[] May)> TreeGen = Gen.Select(
        Gen.Select(Gen.Int[0, 2].Select(i => Everything[i]).Array[1, 3], Gen.Int[0, 2], Gen.Int[0, 3], MayGen, (own, takes, at, may) => new Level(own, takes, at, may)).Array[1, 6],
        MayGen);

    /// <summary>A command of the tree and the people whose approval it needs: everyone who asked for a plan around its own.</summary>
    private sealed record Run(string Command, string[] Through);

    [Fact]
    public async Task PE_P5_an_approval_runs_only_when_everyone_who_approves_it_may_run_everything_in_it()
    {
        // [INVARIANT] PE-P5: random trees of approvals and random rights. Approving, simulated and executed, is refused naming the
        // commands that would run and that the approver or a wrapper around them may not run, in the order they would run: with the
        // access policy's error where the approver lacks the right, else with approval.asker-not-permitted; without any, exactly the
        // tree's commands run, each once.
        await using var s = await StartAsync();
        var (refused, byWrapper, both, ran, nested) = (0, 0, 0, 0, 0);
        await TreeGen.SampleAsync(async sample =>
        {
            var loose = new List<(Guid Id, Run[] Runs)>();
            var may = new Dictionary<string, string[]>(StringComparer.Ordinal);
            foreach (var (level, i) in sample.Levels.Select((l, i) => (l, i)))
            {
                var asker = "asker-" + i;
                may[asker] = [.. Everything.Where((_, c) => level.May[c])];
                s.Rights.Give(asker, [Approve, .. may[asker]]);
                var takes = Math.Min(level.Takes, loose.Count);
                var taken = loose[^takes..];
                loose.RemoveRange(loose.Count - takes, takes);
                var at = Math.Min(level.At, level.Own.Length);
                Command[] own = [.. level.Own.Select(c => (Command)(c switch { Open => NewAccount(), Issue => NewInvoice(), _ => NewDeposit() }))];
                var id = Ask(s, Person(asker), [.. own[..at], .. taken.Select(t => new ApproveApproval(Guid.NewGuid(), t.Id)), .. own[at..]]);
                Run[] ownRuns = [.. level.Own.Select(c => new Run(c, []))];
                loose.Add((id, [.. ownRuns[..at], .. taken.SelectMany(t => t.Runs).Select(run => run with { Through = [.. run.Through, asker] }), .. ownRuns[at..]]));
                nested += takes;
            }

            var (approval, runs) = loose[^1];
            may["y"] = [.. Everything.Where((_, c) => sample.May[c])];
            s.Rights.Give("y", [Approve, .. may["y"]]);
            string[] missing = [.. runs.Where(run => run.Through.Append("y").Any(p => !may[p].Contains(run.Command, StringComparer.Ordinal))).Select(run => run.Command).Distinct()];
            if (missing.Length > 0)
            {
                (string Code, string? Rule, string? Command)[] expected = [.. missing.Select(c => Refusal(c, approverLacksIt: !may["y"].Contains(c, StringComparer.Ordinal)))];
                Refuses((await RefusedAsync(s, "y", approval, HttpStatusCode.Forbidden)).Errors, expected);
                refused++;
                var askers = expected.Count(e => e.Code == ApprovalErrorCodes.AskerNotPermitted);
                byWrapper += askers == missing.Length ? 1 : 0;
                both += askers > 0 && askers < missing.Length ? 1 : 0;
                return;
            }

            var before = s.Kernel.Log.Count;
            await ApprovedAsync(s, "y", approval);
            Assert.Equal(
                runs.Select(run => run.Command switch { Open => "toy.account-opened", Issue => "toy.invoice-issued", _ => "toy.deposited" }),
                s.Kernel.Log.Skip(before).Select(e => e.ContractName).Where(n => n.StartsWith("toy.", StringComparison.Ordinal)));
            ran++;
        }, iter: 150, threads: 1);

        Assert.True(
            refused > 10 && byWrapper > 3 && both > 0 && ran > 10 && nested > 10,
            $"The samples must reach every answer and nested approvals: {refused} refused, {byWrapper} of them for a wrapper only and {both} for the approver and a wrapper, {ran} ran, {nested} nested.");
    }
}

/// <summary>A command no surface offers, for PE78.</summary>
[ContractName("machine.only")]
[InternalCommand]
[Label("en", "Machine only")]
[Label("et", "Ainult masinale")]
public sealed record MachineOnly(Guid CommandId, [Label("en", "Key"), Label("et", "Võti")] string Key) : Command(CommandId);

[ContractName("machine.done")]
[Label("en", "Machine done")]
[Label("et", "Masin valmis")]
public sealed record MachineDone(string Key) : Event;

public sealed class MachineModule : IModule
{
    public string Name => "machine";

    public void Register(IModuleBuilder builder) => builder
        .Event<MachineDone>()
        .Projection<MachineDone>("machine.thing", (_, e) => e as MachineDone)
        .Handle<MachineOnly>((c, _) => Decision.Emit(StreamId.For("machine.thing", c.Key), new MachineDone(c.Key)));
}
