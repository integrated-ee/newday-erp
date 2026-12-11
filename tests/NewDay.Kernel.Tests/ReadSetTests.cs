using NewDay.Kernel.Testing;
using NewDay.Kernel.Tests.Toy;
using static NewDay.Kernel.Tests.Toy.ToyModule;

namespace NewDay.Kernel.Tests;

/// <summary>
/// The read set is what phase 2 of the two-phase commit validates. These tests decide a command, then
/// change state "between the phases", and check which reads the kernel would see as changed.
/// </summary>
public sealed class ReadSetTests
{
    private static (InMemoryKernel Kernel, StepResult Step) DecideTransfer()
    {
        var kernel = new InMemoryKernel(new ToyModule())
            .Seed(Account("A1"), new AccountOpened("A1", "Alice"), new Deposited("A1", 100m))
            .Seed(Account("B1"), new AccountOpened("B1", "Bob"))
            .Seed(Settings, new FeeSet(1m));
        var step = kernel.Simulate(TestContexts.Default, CommandPlan.Of(new Transfer(Guid.NewGuid(), "A1", "B1", 10m))).Steps.Single();
        return (kernel, step);
    }

    [Fact]
    public void A_handler_records_versions_of_rows_and_values_of_read_mostly_data()
    {
        var (_, step) = DecideTransfer();

        // The archive gate's value read of the context's company comes first (spec company-archive, Model).
        Assert.Equal([CompanyArchive.RecordOf(TestContexts.Default.Company) + "=False", "toy.account/A1@2", "toy.account/B1@1", "toy.settings/default=1"], step.Reads.Select(r => r.ToString()));
    }

    [Fact]
    public void Nothing_changed_means_the_decision_still_holds()
    {
        var (kernel, step) = DecideTransfer();

        Assert.Empty(ReadSet.FindChanged(step.Reads, kernel));
    }

    [Fact]
    public void A_new_event_in_a_read_stream_invalidates_the_version_read()
    {
        var (kernel, step) = DecideTransfer();
        kernel.Seed(Account("B1"), new Deposited("B1", 1m));

        Assert.Equal("toy.account/B1@1", Assert.Single(ReadSet.FindChanged(step.Reads, kernel)).ToString());
    }

    [Fact]
    public void A_changed_value_invalidates_the_value_read()
    {
        var (kernel, step) = DecideTransfer();
        kernel.Seed(Settings, new FeeSet(2m));

        Assert.IsType<ValueRead>(Assert.Single(ReadSet.FindChanged(step.Reads, kernel)));
    }

    [Fact]
    public void A_new_event_that_keeps_the_value_does_not_invalidate_the_value_read()
    {
        var (kernel, step) = DecideTransfer();
        kernel.Seed(Settings, new FeeSet(1m));

        Assert.Empty(ReadSet.FindChanged(step.Reads, kernel));
    }

    [Fact]
    public void Reading_a_missing_stream_records_version_zero_so_a_concurrent_creation_invalidates_it()
    {
        var kernel = new InMemoryKernel(new ToyModule());
        var step = kernel.Simulate(TestContexts.Default, CommandPlan.Of(new OpenAccount(Guid.NewGuid(), "A1", "Alice"))).Steps.Single();
        Assert.Equal([CompanyArchive.RecordOf(TestContexts.Default.Company) + "=False", "toy.account/A1@0"], step.Reads.Select(r => r.ToString()));

        kernel.Seed(Account("A1"), new AccountOpened("A1", "Someone else"));

        Assert.Single(ReadSet.FindChanged(step.Reads, kernel));
    }
}
