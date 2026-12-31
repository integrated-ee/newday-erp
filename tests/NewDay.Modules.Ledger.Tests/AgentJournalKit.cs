using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Ledger.Tests.LedgerTestData;

namespace NewDay.Modules.Ledger.Tests;

/// <summary>
/// Actors, givens and helpers of docs/specs/agent-journals.md (#1105): Ann and Ben are people signed in now, Bot is an agent acting
/// for Ann, J is a balanced journal of 500.00 on 30 Nov. In-memory kernel on a clock the test moves.
/// </summary>
internal static class AgentJournalKit
{
    public static readonly DateTimeOffset At = new(2026, 12, 2, 9, 0, 0, TimeSpan.Zero);

    public static readonly Actor AnnActor = new("ann", ActorKind.Person);

    public static readonly Actor BenActor = new("ben", ActorKind.Person);

    public static readonly Actor BotActor = new("bot", ActorKind.Agent);

    private static readonly Provenance Why = new("November accruals");

    public static CommandContext Ann => TestContexts.Default with { Actor = AnnActor, SignedInAt = At, Provenance = Why };

    public static CommandContext Ben => Ann with { Actor = BenActor };

    public static CommandContext Bot => TestContexts.Default with { Actor = BotActor, OnBehalfOf = AnnActor, Provenance = Why };

    /// <summary>An agent acting for nobody.</summary>
    public static CommandContext LoneBot => Bot with { OnBehalfOf = null };

    public static CommandContext Plugin => TestContexts.Default with { Actor = new Actor("plugin-1", ActorKind.Plugin), Provenance = Why };

    public static CommandContext TheSystem => TestContexts.Default with { Actor = new Actor("system", ActorKind.System), Provenance = Why };

    /// <summary>J.</summary>
    public static PostJournal J(string description = "November rent accrual", decimal amount = 500.00m) =>
        new(Id(), Nov30, description, [L(Expenses, amount, "Office rent"), L(Loans, -amount)]);

    public static PolicyRule Rule(ActorKind kind, string command, AutonomyLevel level, string? condition = null, string? actorId = null, string code = "the-rule") =>
        new(code, kind, command, level, condition, actorId);

    /// <summary>The company with the pack, and the rules when there are any: without them it has no policy record.</summary>
    public static InMemoryKernel Start(params PolicyRule[] rules) => Start([], new FixedClock(), rules);

    public static InMemoryKernel Start(IModule[] more, FixedClock clock, params PolicyRule[] rules)
    {
        var kernel = new InMemoryKernel(ModuleCatalog.Build([.. AllModules(), .. more]), clock);
        Run(kernel, NewCompany());
        Run(kernel, ApplyPack());
        if (rules.Length > 0)
        {
            SetPolicy(kernel, rules);
        }

        return kernel;
    }

    public static void SetPolicy(InMemoryKernel kernel, params PolicyRule[] rules) => Commits(kernel, Ann, new UpdatePolicy(Id(), rules));

    public static ExecutionResult Commits(InMemoryKernel kernel, CommandContext who, params Command[] commands)
    {
        var result = kernel.Execute(who, new CommandPlan(Id(), commands));
        Assert.True(result.Committed && result.Succeeded, $"{who.Actor.Id}'s plan must commit, but got {Json(result.Errors)}");
        return result;
    }

    /// <summary>The plan is sent and waits: simulated and executed alike, nothing committed but the one request.</summary>
    public static (Guid Approval, ExecutionResult Result) Waits(InMemoryKernel kernel, CommandContext who, params Command[] commands)
    {
        var plan = new CommandPlan(Id(), commands);
        var (requests, journals, last) = (Requests(kernel).Length, Posted(kernel).Length, kernel.LastSequence(Company, LedgerNumberSeries.Journal));
        var log = kernel.Log.Count;

        var simulated = kernel.Simulate(who, plan);
        Assert.Equal(log, kernel.Log.Count);
        var result = kernel.Execute(who, plan);

        Assert.False(result.Committed, "The plan must wait for a person, not commit.");
        Assert.True(result.Succeeded, $"The plan must wait for a person, but was refused: {Json(result.Errors)}");
        Assert.Equal(AutonomyLevel.ApprovalRequired, result.Policy?.Level);
        Assert.Equal(Json(simulated.Policy), Json(result.Policy));
        var approval = Assert.NotNull(result.Policy!.ApprovalId);
        Assert.Equal(requests + 1, Requests(kernel).Length);
        Assert.Equal((journals, last), (Posted(kernel).Length, kernel.LastSequence(Company, LedgerNumberSeries.Journal)));
        Assert.Equal(ApprovalStatus.Pending, Status(kernel, approval));
        return (approval, result);
    }

    public static ExecutionResult Approve(InMemoryKernel kernel, CommandContext who, Guid approval) =>
        kernel.Execute(who, CommandPlan.Of(new ApproveApproval(Id(), approval)));

    public static ExecutionResult Approves(InMemoryKernel kernel, CommandContext who, Guid approval)
    {
        var plan = CommandPlan.Of(new ApproveApproval(Id(), approval));
        var simulated = kernel.Simulate(who, plan);
        var result = kernel.Execute(who, plan);
        Assert.True(result.Committed && result.Succeeded, $"{who.Actor.Id} must be able to approve, but got {Json(result.Errors)}");
        Assert.Equal(Json(result.Events.Select(e => e.Event).ToArray()), Json(simulated.Events.Select(e => e.Event).ToArray()));
        Assert.Equal(ApprovalStatus.Approved, Status(kernel, approval));
        return result;
    }

    /// <summary>The plan is refused with one error, simulated and executed alike, and nothing at all is written.</summary>
    public static TypedError Refused(InMemoryKernel kernel, CommandContext who, params Command[] commands)
    {
        var plan = new CommandPlan(Id(), commands);
        var before = Written(kernel);

        var simulated = kernel.Simulate(who, plan);
        var executed = kernel.Execute(who, plan);

        Assert.False(executed.Committed);
        var error = Assert.Single(executed.Errors);
        Assert.Equal(Json(executed.Errors), Json(simulated.Errors));
        Assert.Null(executed.Policy?.ApprovalId);
        Assert.Equal(before, Written(kernel));
        return error;
    }

    /// <summary>Approving is refused with one error, and the request still waits.</summary>
    public static TypedError CannotApprove(InMemoryKernel kernel, CommandContext who, Guid approval)
    {
        var error = Refused(kernel, who, new ApproveApproval(Id(), approval));
        Assert.Equal(ApprovalStatus.Pending, Status(kernel, approval));
        return error;
    }

    /// <summary>Four eyes: Ann is refused, and Ben, another person, may approve.</summary>
    public static ExecutionResult NeedsAnother(InMemoryKernel kernel, Guid approval)
    {
        IsSelfApproval(CannotApprove(kernel, Ann, approval));
        return Approves(kernel, Ben, approval);
    }

    public static void IsSelfApproval(TypedError error) => Assert.Equal((ApprovalErrorCodes.SelfApproval, "four-eyes"), (error.Code, error.Rule));

    private static string Written(InMemoryKernel kernel) => Json(new
    {
        Log = kernel.Log.Count,
        Journal = kernel.Journal.Count,
        Audit = kernel.Audit.Count,
        Records = kernel.RecordVersions.Count,
        Series = kernel.NumberSeries().OrderBy(s => s.Key, StringComparer.Ordinal).Select(s => $"{s.Key}={s.Value}").ToArray(),
    });

    public static ApprovalState Request(InMemoryKernel kernel, Guid approval) =>
        kernel.State<ApprovalState>(Approvals.Stream(Company, approval)) ?? throw new InvalidOperationException("No such approval.");

    public static ApprovalStatus Status(InMemoryKernel kernel, Guid approval) => Request(kernel, approval).Status;

    /// <summary>What was stored with the request; absent means no (decision 6). The event and the state agree.</summary>
    public static bool OwnPersonMayApprove(InMemoryKernel kernel, Guid approval)
    {
        var stored = Assert.Single(Requests(kernel), r => r.ApprovalId == approval).OwnPersonMayApprove;
        Assert.Equal(stored, Request(kernel, approval).OwnPersonMayApprove);
        return stored ?? false;
    }

    public static ApprovalRequested[] Requests(InMemoryKernel kernel) => [.. kernel.Log.Select(e => e.Event).OfType<ApprovalRequested>()];

    public static JournalPosted[] Posted(InMemoryKernel kernel) => [.. kernel.Log.Select(e => e.Event).OfType<JournalPosted>()];

    public static AuditRecord AuditOf(InMemoryKernel kernel, Command command) => Assert.Single(kernel.Audit, a => a.CommandId == command.CommandId);

    /// <summary>The journal was posted by Bot, on behalf of Ann, and <paramref name="approver"/> approved it (decision 7).</summary>
    public static void AssertAudit(InMemoryKernel kernel, Command command, Actor approver)
    {
        var audit = AuditOf(kernel, command);
        Assert.Equal((BotActor, (Actor?)AnnActor), (audit.Actor, audit.OnBehalfOf));
        Assert.Equal((PolicyOutcome.RequireApproval, (Actor?)approver), Assert.Single(audit.PolicyDecisions.Select(d => (d.Outcome, d.Approver))));
    }

    public sealed class FixedClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = At;

        public override DateTimeOffset GetUtcNow() => Now;
    }
}

/// <summary>A command whose sync reactor adds a general journal (AJ27).</summary>
[ContractName("aj-test.trigger")]
public sealed record TriggerJournal(Guid CommandId) : Command(CommandId);

[ContractName("aj-test.triggered")]
public sealed record JournalTriggered(Guid Id) : Event;

/// <summary>The module of <see cref="TriggerJournal"/>.</summary>
public sealed class JournalTriggerModule : IModule, ISyncReactor<JournalTriggered>
{
    private const string Category = "aj-test.trigger";

    public string Name => "aj-test";

    public void Register(IModuleBuilder builder) => builder
        .Event<JournalTriggered>()
        .Projection<JournalTriggered>(Category, (_, e) => e as JournalTriggered)
        .Handle<TriggerJournal>((c, _) => Decision.Emit(StreamId.For(Category, c.CommandId.ToString("D")), new JournalTriggered(c.CommandId)))
        .React(this);

    public IEnumerable<Command> React(JournalTriggered @event, IReadContext reads) =>
        [new PostJournal(DerivedIds.For(reads.Context.Tenant, "aj-test", @event.Id.ToString("D")), Nov30, "Follow-up accrual", [L(Expenses, 12.00m), L(Loans, -12.00m)])];
}
