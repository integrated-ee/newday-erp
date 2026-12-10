using NewDay.Kernel.Testing;
using NewDay.Kernel.Tests.Toy;
using static NewDay.Kernel.Tests.Toy.ToyModule;

namespace NewDay.Kernel.Tests.Audit;

/// <summary>
/// Spec docs/specs/kernel-ids-audit.md §2 (#252) on the in-memory kernel: the read set keeps the committed version
/// (phase 2 is unchanged), while the audit records the version the handler observed, with the earlier step of the
/// plan that wrote it. The same scenarios run on both kernels in the PostgreSQL test project.
/// </summary>
public sealed class InPlanReadTests
{
    private static Guid Id() => Guid.NewGuid();

    private static InMemoryKernel WithAccountA() =>
        new InMemoryKernel(new ToyModule()).Seed(Account("A"), new AccountOpened("A", "Alice"));

    private static AuditRead VersionReadOf(AuditRecord record, StreamId stream) =>
        Assert.Single(record.Reads, r => r.Kind == AuditReadKind.Version && r.Stream == stream);

    private static VersionRead VersionReadOf(StepResult step, StreamId stream) =>
        Assert.Single(step.Reads.OfType<VersionRead>(), r => r.Stream == stream);

    [Fact]
    public void K14_three_deposits_in_one_plan_audit_versions_1_2_3_while_the_read_set_stays_at_1()
    {
        // [SCENARIO] K14: account A at version 1. Plan [deposit A, deposit A, deposit A]. The second deposit saw A
        // at version 2 (written by step 0), the third at version 3 (step 1). Phase 2 checks the committed version 1.
        var kernel = WithAccountA();
        Command[] deposits = [new Deposit(Id(), "A", 10m), new Deposit(Id(), "A", 20m), new Deposit(Id(), "A", 30m)];

        var result = kernel.Execute(TestContexts.Default, CommandPlan.Of(deposits));

        Assert.True(result.Committed, KernelJson.Canonical(result.Errors));
        var audit = deposits.Select(d => Assert.Single(kernel.Audit, a => a.CommandId == d.CommandId)).ToArray();
        Assert.Equal(
            new (long?, int?)[] { (1, null), (2, 0), (3, 1) },
            audit.Select(a => VersionReadOf(a, Account("A"))).Select(r => (r.Version, r.PlanStep)).ToArray());
        Assert.Equal(
            new (long, long, int?)[] { (1, 1, null), (1, 2, 0), (1, 3, 1) },
            result.Steps.Select(s => VersionReadOf(s, Account("A"))).Select(r => (r.Version, r.ObservedVersion, r.PlanStep)).ToArray());
    }

    [Fact]
    public void K15_a_stream_created_by_an_earlier_step_is_audited_at_version_1_from_that_step()
    {
        // [SCENARIO] K15: no account B. Plan [open B, deposit B]: the deposit observed B@1 from step 0; the read set
        // records B@0 (the stream was empty when the plan was decided), so a concurrent creation still conflicts.
        var kernel = new InMemoryKernel(new ToyModule());
        var open = new OpenAccount(Id(), "B", "Bob");
        var deposit = new Deposit(Id(), "B", 5m);

        var result = kernel.Execute(TestContexts.Default, CommandPlan.Of(open, deposit));

        Assert.True(result.Committed, KernelJson.Canonical(result.Errors));
        var read = VersionReadOf(Assert.Single(kernel.Audit, a => a.CommandId == deposit.CommandId), Account("B"));
        Assert.Equal((1L, 0), (read.Version, read.PlanStep));
        var step = VersionReadOf(result.Steps[1], Account("B"));
        Assert.Equal((0L, 1L, (int?)0), (step.Version, step.ObservedVersion, step.PlanStep));
    }

    [Fact]
    public void K16_a_read_no_earlier_step_touched_is_audited_at_the_committed_version_without_a_marker()
    {
        // [SCENARIO] K16: plan [deposit B, deposit A]; A was not touched by step 0.
        var kernel = WithAccountA().Seed(Account("B"), new AccountOpened("B", "Bob"));
        var a = new Deposit(Id(), "A", 1m);

        Assert.True(kernel.Execute(TestContexts.Default, CommandPlan.Of(new Deposit(Id(), "B", 1m), a)).Committed);

        Assert.Equal(new AuditRead(AuditReadKind.Version, Account("A"), 1), VersionReadOf(Assert.Single(kernel.Audit, x => x.CommandId == a.CommandId), Account("A")));
    }

    [Fact]
    public void K17_conflict_detection_uses_the_committed_version_not_the_observed_one()
    {
        // [SCENARIO] K17: plan [deposit A, deposit A] decided on A@1. Another command commits to A "between the
        // phases": both reads are stale. Without that commit, neither is, although the second observed version 2.
        var kernel = WithAccountA();
        var plan = CommandPlan.Of(new Deposit(Id(), "A", 10m), new Deposit(Id(), "A", 20m));
        var decided = kernel.Simulate(TestContexts.Default, plan);
        var reads = decided.Steps.SelectMany(s => s.Reads).ToArray();

        Assert.Empty(ReadSet.FindChanged(reads, kernel));

        kernel.Seed(Account("A"), new Deposited("A", 1m));
        Assert.Equal(2, ReadSet.FindChanged(reads, kernel).Count(r => r.Stream == Account("A")));
    }

    [Fact]
    public void K17_a_version_read_whose_committed_version_holds_is_valid_whatever_it_observed()
    {
        var kernel = WithAccountA();

        Assert.Empty(ReadSet.FindChanged([new VersionRead(Account("A"), 1, observedVersion: 3, planStep: 1)], kernel));
        Assert.Single(ReadSet.FindChanged([new VersionRead(Account("A"), 0, observedVersion: 1, planStep: 0)], kernel));
    }

    [Fact]
    public void K19_the_audit_stores_the_observed_version_and_the_plan_step()
    {
        // [SCENARIO] K19.
        var stream = Account("A");

        Assert.Equal(new AuditRead(AuditReadKind.Version, stream, 2, PlanStep: 0), AuditTrail.ToAuditRead(new VersionRead(stream, 1, observedVersion: 2, planStep: 0)));
        Assert.Equal(new AuditRead(AuditReadKind.Version, stream, 4), AuditTrail.ToAuditRead(new VersionRead(stream, 4)));
    }

    [Fact]
    public void Simulate_and_execute_record_the_same_observed_versions()
    {
        // Design rule 3: simulate and commit run one path, so the simulated read set carries the same markers.
        var kernel = WithAccountA();
        var plan = CommandPlan.Of(new Deposit(Id(), "A", 10m), new Deposit(Id(), "A", 20m));

        var simulated = kernel.Simulate(TestContexts.Default, plan);
        var executed = kernel.Execute(TestContexts.Default, plan);

        static string Marks(ExecutionResult r) => string.Join(";", r.Steps.SelectMany(s => s.Reads.OfType<VersionRead>()).Select(v => $"{v}/{v.ObservedVersion}/{v.PlanStep}"));
        Assert.Equal("toy.account/A@1/1/;toy.account/A@1/2/0", Marks(simulated));
        Assert.Equal(Marks(simulated), Marks(executed));
    }
}
