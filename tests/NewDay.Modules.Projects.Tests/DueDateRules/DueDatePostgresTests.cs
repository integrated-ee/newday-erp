using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Modules.Sales;
using static NewDay.Modules.Projects.Tests.DueDateRules.DueDateKit;
using static NewDay.Modules.Projects.Tests.ProjectsTestData;

namespace NewDay.Modules.Projects.Tests.DueDateRules;

/// <summary>
/// docs/specs/reservation-due-date-numbering-rules.md RDN65 on PostgreSQL 17 (Testcontainers; every test makes its own
/// database; needs Docker): a provider read that changes between the phases reruns V1 (and RDN210's "changing any before
/// commit reruns it", for the binding too). A second kernel on the same database commits between phase 1 and phase 2 of
/// the target's first attempt.
/// </summary>
public sealed class DueDatePostgresTests(ProjectsPostgres postgres) : IClassFixture<ProjectsPostgres>, IAsyncDisposable
{
    private readonly List<PostgresKernel> _kernels = [];
    private readonly DueDateSpy _spy = new();
    private readonly Between _between = new();

    private sealed class Between
    {
        public Guid Target { get; set; }

        public Func<CancellationToken, Task>? Action { get; set; }

        public List<int> Attempts { get; } = [];

        public KernelTestHooks Hooks => new()
        {
            BetweenPhases = async (plan, attempt, ct) =>
            {
                if (plan.PlanId != Target)
                {
                    return;
                }

                lock (Attempts)
                {
                    Attempts.Add(attempt);
                }

                if (attempt == 0 && Action is { } action)
                {
                    await action(ct);
                }
            },
        };
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var kernel in _kernels)
        {
            await kernel.DisposeAsync();
        }
    }

    private static async Task<ExecutionResult> OkAsync(IKernel kernel, Command command)
    {
        var result = await kernel.ExecuteAsync(P, CommandPlan.Of(command), Ct);
        Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())}: {Json(result.Errors)}");
        return result;
    }

    /// <summary>G-DUE with G-TOY-DUE on a new database: the kernel that runs the givens, and the kernel under test (with the hook).</summary>
    private async Task<(PostgresKernel Other, PostgresKernel Target)> GDueAsync()
    {
        var database = await postgres.CreateDatabaseAsync();
        var other = await PostgresKernel.CreateAsync(database, ModulesWith(_spy), new PostgresKernelOptions(), Ct);
        _kernels.Add(other);
        foreach (var command in GDue(Company))
        {
            await OkAsync(other, command);
        }

        var target = await PostgresKernel.CreateAsync(database, ModulesWith(_spy), new PostgresKernelOptions { Hooks = _between.Hooks }, Ct);
        _kernels.Add(target);
        return (other, target);
    }

    // ==== RDN65 ===============================================================================================================

    [Fact]
    public async Task RDN65_the_due_day_record_moving_to_28_between_the_phases_reruns_V1_which_is_then_due_28_Nov()
    {
        // [SCENARIO] RDN65: RDN51 (bound to toy.fixed-day, C's record says 25) on PostgreSQL; V1 reads
        // toy-due-day/{A}:customer:{C}@1, and before it commits the record moves to 28.
        var (other, target) = await GDueAsync();
        await OkAsync(other, new SetRuleBinding(Id(), Slot, DueDateToys.FixedDay));
        await OkAsync(other, new SetToyDueDay(Id(), C.Kind, C.Id, 25));
        var reruns = target.Reruns;
        var v1 = V1();
        _between.Target = v1.CommandId;
        _between.Action = ct => OkAsync(other, new SetToyDueDay(Id(), C.Kind, C.Id, 28));

        var result = await target.ExecuteAsync(P, CommandPlan.Of(v1), Ct);

        Assert.True(result.Committed, Json(result.Errors));
        Assert.Equal(0, _between.Attempts[0]);
        Assert.True(target.Reruns > reruns, "The toy-due-day record the decision read changed between the phases, so the kernel must decide again.");
        Assert.Contains(DueDateToys.DueDayOf(Company, C) + "@2", Reads(result));
        var posted = Assert.Single(Events<SalesInvoicePosted>(result));
        Assert.Equal(("SI-1", Nov28, (string?)DueDateToys.FixedDay), (posted.No, posted.DueDate, PendingDueDate.DueDateRuleOf(posted)));
    }

    [Fact]
    public async Task RDN65_the_binding_moving_between_the_phases_reruns_V1_under_the_new_provider()
    {
        // [INVARIANT] RDN210: "changing any before commit reruns it", for the binding stream itself.
        var (other, target) = await GDueAsync();
        await OkAsync(other, new SetRuleBinding(Id(), Slot, DueDateToys.MonthEnd));
        var v1 = V1();
        _between.Target = v1.CommandId;
        _between.Action = ct => OkAsync(other, new SetRuleBinding(Id(), Slot, RuleBindings.BuiltIn));

        var result = await target.ExecuteAsync(P, CommandPlan.Of(v1), Ct);

        Assert.True(result.Committed, Json(result.Errors));
        Assert.Contains(BindingOf(Company) + "@2", Reads(result));
        var posted = Assert.Single(Events<SalesInvoicePosted>(result));
        Assert.Equal((Nov19, (string?)null, (int?)14), (posted.DueDate, PendingDueDate.DueDateRuleOf(posted), posted.PaymentTermsDays));
    }

    [Fact]
    public async Task RDN65_with_no_binding_V1_on_PostgreSQL_is_due_19_Nov_reads_the_binding_at_version_0_and_asks_no_toy()
    {
        // [INVARIANT] RDN203 and RDN210 on PostgreSQL: unbound, the binding is still in the read set (version 0).
        var (_, target) = await GDueAsync();

        var result = await OkAsync(target, V1());

        var posted = Assert.Single(Events<SalesInvoicePosted>(result));
        Assert.Equal((Nov19, (string?)null), (posted.DueDate, PendingDueDate.DueDateRuleOf(posted)));
        Assert.Contains(BindingOf(Company) + "@0", Reads(result));
        Assert.Equal(0, _spy.AllCalls);
    }
}
