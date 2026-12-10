using NewDay.Kernel.Testing;
using NewDay.Kernel.Tests.Toy;
using static NewDay.Kernel.Tests.Toy.ToyModule;

namespace NewDay.Kernel.Tests;

/// <summary>
/// docs/specs/ui-polish.md U46 (#249): the number series setup list shows the last and the next number, so the state
/// store answers the last committed sequence of a company's series. Committed draws count; simulated ones never do
/// (simulate writes nothing); each company has its own counter.
/// </summary>
public sealed class LastNumberTests
{
    private static readonly CommandContext Ctx = TestContexts.Default;

    private static readonly CommandContext OtherCompany = TestContexts.Default with { Company = new CompanyId(new Guid("00000000-0000-4000-8000-0000000000c2")) };

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static InMemoryKernel Kernel()
    {
        var kernel = new InMemoryKernel(new ToyModule()).Seed(Account("A1"), new AccountOpened("A1", "Alice"));
        Commit(kernel, Ctx, new DefineNumberSeries(Guid.NewGuid(), InvoiceSeries, "SI-", 0, LastSequence: 7));
        return kernel;
    }

    private static void Commit(InMemoryKernel kernel, CommandContext context, Command command)
    {
        var result = kernel.Execute(context, CommandPlan.Of(command));
        Assert.True(result.Committed && result.Succeeded, KernelJson.Canonical(result.Errors));
    }

    private static Task<long?> LastAsync(IStateStore store, CommandContext context, string series) =>
        store.LastNumberAsync(context.Tenant, context.Company, series, Ct);

    [Fact]
    public async Task U46_a_defined_series_starts_at_its_last_sequence_and_counts_each_committed_draw()
    {
        var kernel = Kernel();
        Assert.Equal(7L, await LastAsync(kernel, Ctx, InvoiceSeries));

        Commit(kernel, Ctx, new IssueInvoice(Guid.NewGuid(), "A1", 1m));
        Commit(kernel, Ctx, new IssueInvoice(Guid.NewGuid(), "A1", 2m));

        Assert.Equal(9L, await LastAsync(kernel, Ctx, InvoiceSeries));
        Assert.NotNull(kernel.State<ToyInvoice>(Invoice("SI-9")));
    }

    [Fact]
    public async Task U46_a_simulated_or_refused_draw_does_not_move_the_last_number()
    {
        var kernel = Kernel();

        var simulated = kernel.Simulate(Ctx, CommandPlan.Of(new IssueInvoice(Guid.NewGuid(), "A1", 1m)));
        var refused = kernel.Execute(Ctx, CommandPlan.Of(new IssueInvoice(Guid.NewGuid(), "NO-SUCH", 1m)));

        Assert.True(simulated.Succeeded);
        Assert.False(refused.Committed);
        Assert.Equal(7L, await LastAsync(kernel, Ctx, InvoiceSeries));
    }

    [Fact]
    public async Task U46_an_unknown_series_or_another_companys_series_is_null()
    {
        var kernel = Kernel();
        Commit(kernel, OtherCompany, new DefineNumberSeries(Guid.NewGuid(), "OTHER", "O-", 0, LastSequence: 3));

        Assert.Null(await LastAsync(kernel, Ctx, "NO-SUCH"));
        Assert.Null(await LastAsync(kernel, Ctx, "OTHER"));
        Assert.Null(await LastAsync(kernel, OtherCompany, InvoiceSeries));
        Assert.Equal(3L, await LastAsync(kernel, OtherCompany, "OTHER"));
    }

    [Fact]
    public async Task U46_after_replay_the_last_number_agrees_with_the_replayed_invoices_and_the_next_draw_continues()
    {
        // Replay rebuilds stream state from the events; the series counters are kernel rows that replay carries over
        // (as PostgreSQL keeps its counter table), so they are not re-derived here. What must hold: the carried
        // counter agrees with the invoices the events rebuild (SI-8 is the last one, SI-9 is not there yet), and the
        // next committed draw on the replayed kernel continues the series (SI-9) instead of reusing a number.
        var kernel = Kernel();
        Commit(kernel, Ctx, new IssueInvoice(Guid.NewGuid(), "A1", 1m));

        var replayed = kernel.Replay();

        Assert.Equal(8L, await LastAsync(replayed, Ctx, InvoiceSeries));
        Assert.NotNull(replayed.State<ToyInvoice>(Invoice("SI-8")));
        Assert.Null(replayed.State<ToyInvoice>(Invoice("SI-9")));

        Commit(replayed, Ctx, new IssueInvoice(Guid.NewGuid(), "A1", 2m));

        Assert.Equal(9L, await LastAsync(replayed, Ctx, InvoiceSeries));
        Assert.NotNull(replayed.State<ToyInvoice>(Invoice("SI-9")));
        Assert.Equal(8L, await LastAsync(kernel, Ctx, InvoiceSeries));
    }
}
