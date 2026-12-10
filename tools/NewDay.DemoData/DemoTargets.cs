using NewDay.Host.Identity;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Server;

namespace NewDay.DemoData;

/// <summary>A target that executes plans (docs/specs/demo-data.md 1.2). Only this assembly implements targets.</summary>
public abstract class DemoTarget
{
    /// <summary>Which target this is.</summary>
    public abstract DemoTargetKind Kind { get; }

    /// <summary>Prepares the target before the first plan (guard, store, preflight); null when ready, else the refusal.</summary>
    internal virtual Task<TypedError?> PrepareAsync(DemoRun run, DemoRunSettings settings, CancellationToken cancellationToken) => Task.FromResult<TypedError?>(null);

    /// <summary>
    /// The ids of the <c>demo</c> sources on the run company's <c>company.create</c> (the manifest check, 2.6); null when
    /// the company does not exist.
    /// </summary>
    internal abstract Task<IReadOnlyList<string>?> FindManifestSourcesAsync(DemoRun run, CancellationToken cancellationToken);

    /// <summary>A refusal that stops the run before the plan is sent (<c>api</c>: a sign-in that is no longer fresh); null to send it.</summary>
    internal virtual TypedError? BeforeSend(DemoPlan plan, DemoRunSettings settings) => null;

    /// <summary>The plan as this target sends it (<c>api</c>: without the steps its tokens may not send, 1.4); null when no step is left.</summary>
    internal virtual DemoPlan? Adjust(DemoPlan plan) => plan;

    /// <summary>Whether the plan is left out on this target (<c>api</c> with the owner's token alone: the four-eyes confirmation).</summary>
    internal virtual bool Skips(DemoPlan plan) => false;

    /// <summary>After the access step (2.6): a refusal when an actor may not run its per-company commands in the new company.</summary>
    internal virtual Task<TypedError?> AfterAccessStepAsync(DemoRun run, CancellationToken cancellationToken) => Task.FromResult<TypedError?>(null);

    /// <summary>The demo source ids of a <c>company.create</c> audit record of the run company, or null when there is none.</summary>
    internal static IReadOnlyList<string>? ManifestSources(AuditRecord? created) =>
        created is null ? null : [.. created.Provenance.Sources.Where(s => s.Kind == "demo").Select(s => s.Id)];

    /// <summary>
    /// The costing pass after a stage that moved stock (2.5, stage 2c): in process the product's costing workers, run to
    /// quiescence at <paramref name="instant"/>, with the period-end pass on the stage day <paramref name="day"/>; over
    /// <c>api</c> the wait for the server's own, which ignores the variance blocker of a released order only in the month of
    /// <paramref name="workingDay"/>, the last working day on or before <paramref name="day"/> (DME35). Null when done,
    /// else the error that stops the run.
    /// </summary>
    internal abstract Task<TypedError?> SettleCostingAsync(DemoRun run, IReadOnlyList<ExecutionResult> results, DateOnly day, DateOnly workingDay, DateTimeOffset instant, CancellationToken cancellationToken);

    /// <summary>Sends a plan at its demo-clock instant.</summary>
    internal abstract Task<ExecutionResult> SendAsync(DemoPlan plan, ExecutionMode mode, DateTimeOffset instant, CancellationToken cancellationToken);

    /// <summary>
    /// The weekly planning read of <c>manufacturing@1</c> (4b.6, decision 31): <c>planning.proposals</c> with
    /// <paramref name="filters"/>, every page, on committed state as of <paramref name="day"/>.
    /// </summary>
    internal abstract Task<PlanningReadResult> ReadProposalsAsync(DemoRun run, DateOnly day, IReadOnlyDictionary<string, string> filters, CancellationToken cancellationToken);

    /// <summary>The proposal set saved under <paramref name="setId"/> in the run's company, or null (4b.6, DD120).</summary>
    internal abstract Task<StoredProposalSet?> FindProposalSetAsync(DemoRun run, string setId, CancellationToken cancellationToken);

    /// <summary>
    /// The resume point (erratum DME29): the id of the run company's newest command that a person or an agent issued, read
    /// once before a run that continues an existing company; null when there is none.
    /// </summary>
    internal abstract Task<Guid?> LastIssuedCommandAsync(DemoRun run, CancellationToken cancellationToken);

    /// <summary>The newest command of the company not issued by a system actor, through an in-process activity log.</summary>
    internal static async Task<Guid?> LastIssuedCommandAsync(IKernelHistory history, DemoRun run, CancellationToken cancellationToken)
    {
        string? after = null;
        do
        {
            var page = await history.FindActivityAsync(run.Tenant, run.Company, ActivityQuery.All, ActivityQuery.MaxLimit, after, cancellationToken).ConfigureAwait(false);
            if (page.Entries.FirstOrDefault(e => e.Audit.Actor.Kind != ActorKind.System) is { } entry)
            {
                return entry.Audit.CommandId;
            }

            after = page.Next;
        }
        while (after is not null);

        return null;
    }
}

/// <summary>
/// The <c>memory</c> target: an <see cref="InMemoryKernel"/> with <c>Distribution.Modules()</c> and
/// <see cref="Clock"/> (outside any plan, the last instant the clock was set to), given the dev tenant's identity (persons, roles, permission sets, the agent principals) before the
/// first plan. Writes nothing anywhere. One target is one database: runs on the same target see each other's commits.
/// </summary>
public sealed class MemoryTarget : DemoTarget
{
    /// <summary>A fresh in-memory database.</summary>
    public MemoryTarget()
    {
        Clock = new DemoClock();
        Kernel = new InMemoryKernel(ModuleCatalog.Build(Distribution.Modules()), new KernelClock(Clock));
        _costing = new Lazy<DemoCostingPass>(() => new DemoCostingPass(Kernel, Kernel, Kernel, Tenant, Clock, new ExplainService(Kernel.Catalog, Kernel)));
        SeedIdentity();
    }

    private readonly Lazy<DemoCostingPass> _costing;

    /// <inheritdoc />
    public override DemoTargetKind Kind => DemoTargetKind.Memory;

    /// <summary>The kernel, for tests to read.</summary>
    public InMemoryKernel Kernel { get; }

    /// <summary>The kernel's clock.</summary>
    public DemoClock Clock { get; }

    /// <summary>The tenant: the dev tenant (<c>DevTenant.TenantId</c>).</summary>
    public TenantId Tenant { get; } = new(DevTenant.TenantId);

    /// <inheritdoc />
    internal override Task<IReadOnlyList<string>?> FindManifestSourcesAsync(DemoRun run, CancellationToken cancellationToken) =>
        Task.FromResult(ManifestSources(Kernel.Audit.FirstOrDefault(a => a.Company == run.Company && a.CommandName == "company.create")));

    /// <inheritdoc />
    internal override Task<TypedError?> SettleCostingAsync(DemoRun run, IReadOnlyList<ExecutionResult> results, DateOnly day, DateOnly workingDay, DateTimeOffset instant, CancellationToken cancellationToken) =>
        _costing.Value.RunAsync(results, day, instant, cancellationToken);

    /// <inheritdoc />
    internal override async Task<ExecutionResult> SendAsync(DemoPlan plan, ExecutionMode mode, DateTimeOffset instant, CancellationToken cancellationToken)
    {
        var context = plan.Context ?? throw new InvalidOperationException($"Plan {plan.Key} has no in-process context.");
        using (Clock.Set(instant))
        {
            return mode == ExecutionMode.Simulate
                ? await Kernel.SimulateAsync(context, plan.Plan, cancellationToken).ConfigureAwait(false)
                : await Kernel.ExecuteAsync(context, plan.Plan, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    internal override Task<PlanningReadResult> ReadProposalsAsync(DemoRun run, DateOnly day, IReadOnlyDictionary<string, string> filters, CancellationToken cancellationToken) =>
        InProcessPlanningReads.ReadAsync(
            new ReadScope(run.Tenant, run.Company, Kernel, Kernel, Kernel.Explainer()) { Today = day, Committed = Kernel },
            Kernel.Catalog,
            filters,
            cancellationToken);

    /// <inheritdoc />
    internal override Task<Guid?> LastIssuedCommandAsync(DemoRun run, CancellationToken cancellationToken) =>
        LastIssuedCommandAsync(Kernel, run, cancellationToken);

    /// <inheritdoc />
    internal override Task<StoredProposalSet?> FindProposalSetAsync(DemoRun run, string setId, CancellationToken cancellationToken) =>
        InProcessPlanningReads.FindAsync(Kernel, run, setId, cancellationToken);

    /// <summary>The dev tenant's identity (<see cref="DevIdentitySeed"/>), committed before any demo history.</summary>
    private void SeedIdentity()
    {
        var (context, plan) = DevIdentitySeed.Plan();
        using (Clock.Set(DevIdentitySeed.SeededAt))
        {
            DevIdentitySeed.Check(Kernel.Execute(context, plan));
        }
    }
}

/// <summary>
/// The dev tenant's identity as the dev seed writes it (IdentityStartup): the permission sets, the roles Admin and
/// Accountant, admin@dev and accountant@dev with their grants, as the system actor <c>seed</c>. Deterministic ids, so
/// sending it again to a database that holds it is a duplicate.
/// </summary>
internal static class DevIdentitySeed
{
    /// <summary>When the dev identity is given to the kernel: before any demo history.</summary>
    public static readonly DateTimeOffset SeededAt = new(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);

    public static (CommandContext Context, CommandPlan Plan) Plan()
    {
        var scope = new DemoIdScope(0, DevTenant.Slug, "dev-identity@1", DateOnly.FromDateTime(SeededAt.UtcDateTime), "identity@1");
        Guid Id(string key) => DemoIds.For(scope, key);
        var today = DateOnly.FromDateTime(SeededAt.UtcDateTime);
        var commands = new List<Command>();
        foreach (var (name, patterns) in DemoAccess.PermissionSets)
        {
            commands.Add(new DefinePermissionSet(Id($"permission-set/{name}"), name, patterns));
        }

        commands.Add(new DefineRole(Id("role/Admin"), "Admin", ["Everything"]));
        commands.Add(new DefineRole(Id("role/Accountant"), "Accountant", ["Bookkeeping"]));
        (Guid Person, string User, string Name, RoleGrant Role)[] users =
        [
            (DevTenant.AdminPersonId, DevTenant.Admin, "Dev Admin", new RoleGrant("Admin")),
            (DevTenant.AccountantPersonId, DevTenant.Accountant, "Dev Accountant", new RoleGrant("Accountant", [DevTenant.DemoCompanyId])),
        ];
        foreach (var (person, user, name, role) in users)
        {
            var invitation = Id($"invitation/{user}");
            commands.Add(new InvitePerson(Id($"invite/{user}"), invitation, user, today.AddDays(7), [role], name));
            commands.Add(new AcceptInvitation(Id($"accept/{user}"), invitation, person, DevTenant.DevIssuer, user, user, EmailVerified: true, today, name));
        }

        var context = new CommandContext(new TenantId(DevTenant.TenantId), new CompanyId(Guid.Empty), new Actor("seed", ActorKind.System));
        return (context, new CommandPlan(Id("plan"), commands));
    }

    public static void Check(ExecutionResult result)
    {
        if (!result.Committed)
        {
            throw new InvalidOperationException(
                "The dev identity seed was refused: " + string.Join("; ", result.Errors.Select(e => $"{e.Code} {e.Field}: {e.Message}")));
        }
    }
}
