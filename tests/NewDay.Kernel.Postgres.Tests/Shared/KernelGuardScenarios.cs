using NewDay.Kernel.Tests.Toy;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;
using static NewDay.Kernel.Tests.Toy.ToyModule;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// Reviewer regressions on both kernels: kernel-owned streams can only be changed by the kernel's own
/// commands, and a sync reactor cannot smuggle in a command id that already committed.
/// </summary>
public abstract class KernelGuardScenarios(IKernelFactory factory)
{
    private static readonly DateOnly Oct1 = new(2026, 10, 1);
    private static readonly DateOnly Oct31 = new(2026, 10, 31);

    private static Guid Id() => Guid.NewGuid();

    [Fact]
    public async Task A_module_handler_emitting_into_the_period_calendar_is_refused_reserved_stream()
    {
        // [SCENARIO] The period rule only protects the books if the calendar changes through period.*
        // commands alone; a module that reopened October by emitting PeriodReopened itself would bypass
        // the kernel's checks (and any approval on period.reopen). Refused, nothing written.
        await using var kernel = await factory.StartAsync(new TrespassModule());
        await kernel.GivenAsync(new OpenPeriod(Id(), Oct1, Oct31), new ClosePeriod(Id(), Oct1));
        var before = await Canon.StateAsync(kernel);

        var result = await kernel.ExecuteAsync(new ReopenCalendarDirectly(Id(), Oct1));

        Assert.False(result.Committed);
        Assert.Equal(KernelErrorCodes.ReservedStream, Assert.Single(result.Errors).Code);
        Assert.Equal(before, await Canon.StateAsync(kernel));
    }

    [Fact]
    public async Task A_module_handler_emitting_into_a_number_series_definition_is_refused_reserved_stream()
    {
        // [SCENARIO] #27: a series definition written past number-series.define would skip its
        // validation (code, width, uniqueness) and leave the kernel's counter row out of step.
        await using var kernel = await factory.StartAsync(new TrespassModule());
        var before = await Canon.StateAsync(kernel);

        var result = await kernel.ExecuteAsync(new DefineSeriesDirectly(Id(), "SI"));

        Assert.False(result.Committed);
        Assert.Equal(KernelErrorCodes.ReservedStream, Assert.Single(result.Errors).Code);
        Assert.Equal(before, await Canon.StateAsync(kernel));
    }

    [Fact]
    public async Task A_contributor_adding_an_event_to_the_calendar_on_period_open_is_refused_reserved_stream()
    {
        // [SCENARIO] Contributors can add to a decision, but not into kernel-owned streams, even on the
        // kernel's own command.
        await using var kernel = await factory.StartAsync(new CalendarContributorModule());
        var before = await Canon.StateAsync(kernel);

        var result = await kernel.ExecuteAsync(new OpenPeriod(Id(), Oct1, Oct31));

        Assert.False(result.Committed);
        Assert.Equal(KernelErrorCodes.ReservedStream, Assert.Single(result.Errors).Code);
        Assert.Equal(before, await Canon.StateAsync(kernel));
    }

    [Fact]
    public async Task The_kernels_own_period_and_number_series_commands_still_write_those_streams()
    {
        // [SCENARIO] Control: the reserved-stream rule must not block the kernel's own commands, with
        // a trespassing module installed alongside.
        await using var kernel = await factory.StartAsync(new TrespassModule());

        var opened = await kernel.ExecuteAsync(new OpenPeriod(Id(), Oct1, Oct31));
        var closed = await kernel.ExecuteAsync(new ClosePeriod(Id(), Oct1));
        var reopened = await kernel.ExecuteAsync(new ReopenPeriod(Id(), Oct1));
        var defined = await kernel.ExecuteAsync(new DefineNumberSeries(Id(), "SI", "SI-", 0));

        Assert.True(opened.Committed && closed.Committed && reopened.Committed && defined.Committed, "The kernel's own commands must commit.");
        Assert.Equal(3, (await kernel.LoadAsync(Periods.Calendar(Ctx.Company))).Version);
        Assert.Equal(1, (await kernel.LoadAsync(NumberSeries.Definition(Ctx.Company, "SI"))).Version);
    }

    [Fact]
    public async Task A_sync_reactor_follow_up_reusing_a_committed_command_id_throws_and_commits_nothing()
    {
        // [SCENARIO] Reactor follow-up ids must be derived from the event. A reactor that reuses an id
        // is a module bug: returning the stored result would silently drop the follow-up, so the kernel
        // throws InvalidOperationException and the plan (opening B) does not commit.
        var reused = Id();
        await using var kernel = await factory.StartAsync(new ToyModule(), new FixedFollowUpIdModule(reused));
        var first = await kernel.ExecuteAsync(new OpenAccount(Id(), "A", "Alice"));
        Assert.True(first.Committed, "The first follow-up with the id is new and commits.");
        var before = await Canon.StateAsync(kernel);

        await Assert.ThrowsAsync<InvalidOperationException>(() => kernel.ExecuteAsync(new OpenAccount(Id(), "B", "Bob")));

        Assert.Equal(before, await Canon.StateAsync(kernel));
        Assert.Null(await kernel.StateAsync<ToyAccount>(Account("B")));
    }
}

public sealed class InMemoryKernelGuardScenarios() : KernelGuardScenarios(new InMemoryKernelFactory());

[Collection(PostgresCollectionDefinition.Name)]
public sealed class PostgresKernelGuardScenarios(PostgresServer server) : KernelGuardScenarios(new PostgresKernelFactory(server));
