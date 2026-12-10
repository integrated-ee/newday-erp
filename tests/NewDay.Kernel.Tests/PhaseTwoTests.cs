using NewDay.Kernel.Testing;
using NewDay.Kernel.Tests.Toy;
using static NewDay.Kernel.Tests.Toy.ToyModule;

namespace NewDay.Kernel.Tests;

/// <summary>
/// What the PostgreSQL kernel's phase 2 relies on: every read of a plan is recorded against committed
/// state, including plan-internal reads, reactor reads, blind writes and number draws, so one
/// <see cref="ReadSet.FindChanged"/> call validates the whole plan.
/// </summary>
public sealed class PhaseTwoTests
{
    private static readonly CommandContext Ctx = TestContexts.Default;

    private static RecordedRead[] Reads(ExecutionResult result) => result.Steps.SelectMany(s => s.Reads).ToArray();

    [Fact]
    public void A_later_step_reading_a_stream_an_earlier_step_wrote_records_the_committed_version()
    {
        var kernel = new InMemoryKernel(new ToyModule());
        var result = kernel.Simulate(Ctx, CommandPlan.Of(new OpenAccount(Guid.NewGuid(), "A1", "Alice"), new Deposit(Guid.NewGuid(), "A1", 5m)));

        Assert.All(Reads(result).Where(r => r.Stream != CompanyArchive.RecordOf(Ctx.Company)), r => Assert.Equal("toy.account/A1@0", r.ToString()));
        Assert.Empty(ReadSet.FindChanged(Reads(result), kernel));

        kernel.Seed(Account("A1"), new AccountOpened("A1", "Someone else"));
        Assert.NotEmpty(ReadSet.FindChanged(Reads(result), kernel));
    }

    [Fact]
    public void Reads_by_sync_reactors_are_recorded_against_committed_state()
    {
        var kernel = new InMemoryKernel(new ToyModule(), new WelcomeBonusModule());
        var result = kernel.Simulate(Ctx, CommandPlan.Of(new OpenAccount(Guid.NewGuid(), "A1", "Alice")));

        Assert.Equal(2, result.Steps.Count);
        Assert.Empty(ReadSet.FindChanged(Reads(result), kernel));
    }

    [Fact]
    public void A_stream_written_without_being_read_is_in_the_read_set()
    {
        var kernel = new InMemoryKernel(new ToyModule(), new ToyPolicyModule()).Seed(Account("A1"), new AccountOpened("A1", "Alice"));
        var result = kernel.Simulate(Ctx, CommandPlan.Of(new Deposit(Guid.NewGuid(), "A1", 20_000m)));

        Assert.Contains("toy-policy.flags/all@0", Reads(result).Select(r => r.ToString()));

        kernel.Execute(Ctx, CommandPlan.Of(new Deposit(Guid.NewGuid(), "A1", 30_000m)));
        Assert.Contains(ReadSet.FindChanged(Reads(result), kernel), r => r.Stream == StreamId.For("toy-policy.flags", "all"));
    }

    [Fact]
    public void A_number_draw_is_in_the_read_set_and_a_concurrent_draw_invalidates_it()
    {
        var kernel = new InMemoryKernel(new ToyModule())
            .DefineNumberSeries(new NumberSeriesDefinition(InvoiceSeries, "SI-", 0), lastSequence: 7)
            .Seed(Account("A1"), new AccountOpened("A1", "Alice"));
        var result = kernel.Simulate(Ctx, CommandPlan.Of(new IssueInvoice(Guid.NewGuid(), "A1", 1m)));

        Assert.Contains("number-series/toy-invoice#7", Reads(result).Select(r => r.ToString()));
        Assert.Empty(ReadSet.FindChanged(Reads(result), kernel, kernel));

        kernel.Execute(Ctx, CommandPlan.Of(new IssueInvoice(Guid.NewGuid(), "A1", 2m)));
        // The other commit drew SI-8 and also created the SI-8 invoice stream this decision wrote blindly.
        Assert.Contains(ReadSet.FindChanged(Reads(result), kernel, kernel), r => r is NumberRead);
    }

    [Fact]
    public void Use_refuses_a_value_without_value_equality()
    {
        var failure = Assert.Throws<InvalidOperationException>(() =>
            new InMemoryKernel(new ToyModule(), new ToyPolicyModule(), new ListReaderModule())
                .Seed(StreamId.For("toy-policy.flags", "all"), new LargeDepositFlagged("A1", 1m))
                .Simulate(Ctx, CommandPlan.Of(new ReadFlags(Guid.NewGuid()))));

        Assert.Contains("value equality", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_handler_that_mutates_state_during_simulation_is_caught()
    {
        var failure = Assert.Throws<ScenarioFailedException>(() =>
            Scenario.For(new MutatingModule()).Given(StreamId.For("mutating", "x"), new Touched()).When(new Touch(Guid.NewGuid())));

        Assert.Contains("Simulation changed", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_command_that_committed_inside_a_plan_is_a_duplicate_when_retried_alone()
    {
        var kernel = new InMemoryKernel(new ToyModule());
        var deposit = new Deposit(Guid.NewGuid(), "A1", 5m);
        kernel.Execute(Ctx, CommandPlan.Of(new OpenAccount(Guid.NewGuid(), "A1", "Alice"), deposit));

        var retry = kernel.Execute(Ctx, CommandPlan.Of(deposit));

        Assert.True(retry.Duplicate);
        Assert.Equal([new Deposited("A1", 5m)], retry.Events.Select(e => e.Event));
        Assert.Equal(5m, kernel.State<ToyAccount>(Account("A1"))!.Balance);
    }

    [Fact]
    public void Simulating_a_committed_plan_reports_it_as_a_duplicate_but_not_committed()
    {
        var kernel = new InMemoryKernel(new ToyModule());
        var plan = CommandPlan.Of(new OpenAccount(Guid.NewGuid(), "A1", "Alice"));
        kernel.Execute(Ctx, plan);

        var simulated = kernel.Simulate(Ctx, plan);

        Assert.True(simulated.Duplicate);
        Assert.False(simulated.Committed);
        Assert.Equal(ExecutionMode.Simulate, simulated.Mode);
    }

    [Fact]
    public void Equal_decimals_with_different_scale_compare_equal() =>
        Assert.Equal(KernelJson.Canonical(new Deposit(Guid.Empty, "A", 10m)), KernelJson.Canonical(new Deposit(Guid.Empty, "A", 10.00m)));

    [Fact]
    public void Storage_serialization_keeps_decimal_scale() =>
        Assert.Contains("10.00", KernelJson.Serialize(new Deposit(Guid.Empty, "A", 10.00m)), StringComparison.Ordinal);

    [Fact]
    public void A_series_code_must_be_usable_as_a_read_set_key() =>
        Assert.Throws<ArgumentException>(() => new NumberSeriesDefinition("bad/code", "", 0));

    [Fact]
    public void The_number_series_category_is_reserved_for_the_kernel() =>
        Assert.Throws<ModuleCatalogException>(() => ModuleCatalog.Build([new ReservedCategory()]));

    private sealed class ReservedCategory : IModule
    {
        public string Name => "reserved";

        public void Register(IModuleBuilder builder) => builder.Projection<ToySettings>(NumberRead.Category, (s, _) => s);
    }

    [Fact]
    public void A_slot_declared_twice_with_different_types_is_refused_at_startup() =>
        Assert.Throws<ModuleCatalogException>(() => ModuleCatalog.Build(
        [
            new QuoteModule(),
            new QuoteProviderModule("a"),
            new SlotClash(),
        ]));

    private sealed class SlotClash : IModule
    {
        public string Name => "slot-clash";

        public void Register(IModuleBuilder builder) =>
            builder.Provide(ProviderSlot.Chained<string, string>("quote.label", s => s), new Echo());

        private sealed class Echo : IChainedProvider<string, string>
        {
            public string Provide(string request, string previous, IReadContext reads) => previous;
        }
    }

    private sealed class ListReaderModule : IModule
    {
        public string Name => "list-reader";

        public void Register(IModuleBuilder builder) => builder.Handle<ReadFlags>((_, reads) =>
        {
            var flagged = reads.Use<FlagLog, IReadOnlyList<string>>(StreamId.For("toy-policy.flags", "all"), s => s?.Accounts ?? []);
            return flagged.Count > 100 ? Decision.Refuse(new TypedError("list-reader.too-many", "Too many.")) : Decision.None;
        });
    }

    [ContractName("list-reader.read-flags")]
    private sealed record ReadFlags(Guid CommandId) : Command(CommandId);

    /// <summary>A buggy module whose handler mutates the state object it read.</summary>
    private sealed class MutatingModule : IModule
    {
        public string Name => "mutating";

        public void Register(IModuleBuilder builder) => builder
            .Event<Touched>()
            .Projection<Counter>("mutating", (s, _) => s ?? new Counter())
            .Handle<Touch>((_, reads) =>
            {
                reads.Get<Counter>(StreamId.For("mutating", "x"))!.Count++;
                return Decision.None;
            });
    }

    [ContractName("mutating.touch")]
    private sealed record Touch(Guid CommandId) : Command(CommandId);

    [ContractName("mutating.touched")]
    private sealed record Touched : Event;

    private sealed class Counter
    {
        public int Count { get; set; }
    }
}
