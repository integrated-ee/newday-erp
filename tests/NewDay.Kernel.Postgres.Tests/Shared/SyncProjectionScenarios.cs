using NewDay.Kernel.Testing;
using NewDay.Kernel.Tests.Toy;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;
using static NewDay.Kernel.Postgres.Tests.ToyCreditModule;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// #28 synchronous projections on both kernels: rows keyed by event data (credit used per account,
/// folded from invoices), written in the commit transaction, read by later commands' validation, seen
/// by later steps of the same plan (in simulate too), and rebuilt identically from the log (K10).
/// </summary>
public abstract class SyncProjectionScenarios(IKernelFactory factory)
{
    private static Guid Id() => Guid.NewGuid();

    private async Task<IKernelUnderTest> StartWithAccountsAsync()
    {
        var kernel = await factory.StartAsync(PartTwoModules.All());
        await kernel.GivenAsync(ToyInvoiceSeries(), new OpenAccount(Id(), "A", "Alice"), new OpenAccount(Id(), "B", "Bob"));
        return kernel;
    }

    [Fact]
    public async Task The_row_is_folded_in_the_same_commit_and_its_version_counts_the_events_folded()
    {
        // [SCENARIO] #28: a sync projection is not eventually consistent: as soon as ExecuteAsync returns,
        // the row reflects the invoice (credit used 400 then 900), and its version is the number of
        // InvoiceIssued events folded into it (1, then 2), so read-set validation can use it like a stream.
        await using var kernel = await StartWithAccountsAsync();

        await kernel.GivenAsync(new IssueInvoice(Id(), "A", 400m));
        Assert.Equal(new StreamSnapshot(new ToyCreditUsed("A", 400m, 1), 1), await kernel.LoadAsync(Used("A")));

        await kernel.GivenAsync(new IssueInvoice(Id(), "A", 500m));
        Assert.Equal(new StreamSnapshot(new ToyCreditUsed("A", 900m, 2), 2), await kernel.LoadAsync(Used("A")));
        Assert.Null(await kernel.StateAsync<ToyCreditUsed>(Used("B")));
    }

    [Fact]
    public async Task A_key_function_returning_null_skips_the_event()
    {
        // [SCENARIO] #28: key null means "this event does not touch the projection": only invoices of
        // at least 300 are counted in toy-credit.large/all; a 100 invoice leaves the row and its version alone.
        await using var kernel = await StartWithAccountsAsync();

        await kernel.GivenAsync(new IssueInvoice(Id(), "A", 100m));
        Assert.Equal(0, (await kernel.LoadAsync(Large)).Version);

        await kernel.GivenAsync(new IssueInvoice(Id(), "A", 400m), new IssueInvoice(Id(), "B", 50m), new IssueInvoice(Id(), "B", 300m));
        Assert.Equal(new StreamSnapshot(new ToyLargeInvoices(2, 700m), 2), await kernel.LoadAsync(Large));
    }

    [Fact]
    public async Task A_later_commands_validation_reads_the_row_and_refuses_an_invoice_over_the_limit()
    {
        // [SCENARIO] #28: the point of a sync projection is validation against current data. A has used
        // 900 of 1000: a 200 invoice is refused toy-credit.limit-exceeded (field amount) and draws no
        // number; B's own row is separate, so B can still invoice 1000.
        await using var kernel = await StartWithAccountsAsync();
        await kernel.GivenAsync(new IssueInvoice(Id(), "A", 400m), new IssueInvoice(Id(), "A", 500m));
        var before = await PartTwoCanon.StateAsync(kernel);

        var refused = await kernel.ExecuteAsync(new IssueInvoice(Id(), "A", 200m));

        Assert.False(refused.Committed);
        var error = Assert.Single(refused.Errors);
        Assert.Equal((LimitExceeded, "amount"), (error.Code, error.Field));
        Assert.Equal(before, await PartTwoCanon.StateAsync(kernel));
        Assert.Equal(2, await kernel.LastSequenceAsync(Ctx.Company, ToyModule.InvoiceSeries));

        var exactlyAtLimit = await kernel.ExecuteAsync(new IssueInvoice(Id(), "A", 100m));
        var otherAccount = await kernel.ExecuteAsync(new IssueInvoice(Id(), "B", 1000m));
        Assert.True(exactlyAtLimit.Committed, "Reaching the limit exactly is allowed.");
        Assert.True(otherAccount.Committed, "Another account's row must not count.");
        Assert.Equal(new ToyCreditUsed("A", 1000m, 3), await kernel.StateAsync<ToyCreditUsed>(Used("A")));
    }

    [Fact]
    public async Task A_later_step_of_the_same_plan_sees_the_row_an_earlier_step_changed_in_simulate_and_execute()
    {
        // [SCENARIO] #28/#30: an agent's plan "invoice, check credit, invoice again" must simulate as it
        // would execute: step 2 reads the row after step 1 (1000 used, 3 invoices), and step 3 is
        // refused because step 1 already used the remaining credit. The simulation writes nothing.
        await using var kernel = await StartWithAccountsAsync();
        await kernel.GivenAsync(new IssueInvoice(Id(), "A", 400m), new IssueInvoice(Id(), "A", 500m));
        var before = await PartTwoCanon.StateAsync(kernel);
        Command[] plan = [new IssueInvoice(Id(), "A", 100m), new CheckCredit(Id(), "A"), new IssueInvoice(Id(), "A", 1m)];

        var simulated = await kernel.SimulateAsync(plan);

        Assert.Equal(3, simulated.Steps.Count);
        Assert.True(simulated.Steps[0].Succeeded);
        var check = Assert.Single(simulated.Steps[1].Events);
        Assert.Equal(new EmittedEvent(Check("A"), new CreditChecked("A", 1000m, 3)), check);
        Assert.Equal(LimitExceeded, Assert.Single(simulated.Steps[2].Errors).Code);
        Assert.Equal(before, await PartTwoCanon.StateAsync(kernel));
        Assert.Equal(new StreamSnapshot(new ToyCreditUsed("A", 900m, 2), 2), await kernel.LoadAsync(Used("A")));

        var executed = await kernel.ExecuteAsync(plan);
        Assert.Equal(PartTwoCanon.Steps(simulated), PartTwoCanon.Steps(executed));
        Assert.False(executed.Committed);

        var withoutLast = await kernel.ExecuteAsync(plan[0] with { CommandId = Id() }, new CheckCredit(Id(), "A"));
        Assert.True(withoutLast.Committed, Canon.Json(withoutLast.Errors));
        Assert.Equal(new CreditChecked("A", 1000m, 3), Assert.Single(withoutLast.Steps[1].Events).Event);
        Assert.Equal(new ToyCreditCheck("A", 1000m, 3), await kernel.StateAsync<ToyCreditCheck>(Check("A")));
    }

    [Fact]
    public async Task Two_invoices_in_one_plan_that_together_exceed_the_limit_are_refused_and_the_row_is_unchanged()
    {
        // [SCENARIO] #28: within a plan the second invoice reads the row as the first left it (600 used),
        // so 600 + 600 is refused, and the whole plan, the first invoice's fold included, rolls back.
        await using var kernel = await StartWithAccountsAsync();
        var before = await PartTwoCanon.StateAsync(kernel);

        var result = await kernel.ExecuteAsync(new IssueInvoice(Id(), "A", 600m), new IssueInvoice(Id(), "A", 600m));

        Assert.False(result.Committed);
        Assert.Equal(LimitExceeded, Assert.Single(result.Errors).Code);
        Assert.Equal(before, await PartTwoCanon.StateAsync(kernel));
        Assert.Equal(0, (await kernel.LoadAsync(Used("A"))).Version);
    }

    [Fact]
    public async Task Rows_rebuild_identically_from_the_event_log()
    {
        // [SCENARIO] K10 for sync projections: replaying the log (the kernel's own replay and the
        // reference KernelRebuild.Streams) gives the same rows and versions as the commits wrote.
        await using var kernel = await StartWithAccountsAsync();
        await kernel.GivenAsync(new IssueInvoice(Id(), "A", 400m), new IssueInvoice(Id(), "B", 50m), new IssueInvoice(Id(), "A", 500m), new CheckCredit(Id(), "B"));

        var streams = await kernel.StreamsAsync();

        Assert.Equal(new StreamSnapshot(new ToyCreditUsed("A", 900m, 2), 2), streams[Used("A")]);
        Assert.Equal(new StreamSnapshot(new ToyCreditUsed("B", 50m, 1), 1), streams[Used("B")]);
        Assert.Equal(Canon.Streams(streams), Canon.Streams(await kernel.ReplayAsync()));
        Assert.Equal(Canon.Streams(streams), Canon.Streams(KernelRebuild.Streams(kernel.Catalog, await kernel.LogAsync(), await kernel.RecordVersionsAsync(Numbering.Prefixes(Ctx.Company)))));
    }
}

public sealed class InMemorySyncProjectionScenarios() : SyncProjectionScenarios(new InMemoryKernelFactory());

[Collection(PostgresCollectionDefinition.Name)]
public sealed class PostgresSyncProjectionScenarios(PostgresServer server) : SyncProjectionScenarios(new PostgresKernelFactory(server));
