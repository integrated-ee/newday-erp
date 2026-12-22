using NewDay.Kernel.Tests.Toy;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// #826, the issue's proof: a synchronous projection is built once, at the first start of the kernel that registers it.
/// A kernel of the version before it (a module set without the category) that still commits afterwards does not fold
/// into the new rows, a decision of the new kernel reads them as they are, and nothing repairs them until
/// <see cref="PostgresKernel.RebuildProjectionsAsync"/> runs after the last old kernel has stopped (ADR 0022 "Rolling
/// deploys", ADR 0023 item 7). These tests pass on today's kernel by design: they show the gap the release must avoid
/// (infra/live/release.sh stops the old server first when the new image reports a build, PendingProjectionBuildTests)
/// and the repair an operator runs by hand (<c>NewDay.Server rebuild-projections</c>, ProjectionReleaseModesTests in
/// NewDay.Host.Tests). Each test has its own database.
/// </summary>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class OldServerGapTests(PostgresServer server)
{
    private static Guid Id() => Guid.NewGuid();

    private static async Task GivenAsync(PostgresKernel kernel, params Command[] commands)
    {
        foreach (var command in commands)
        {
            var result = await kernel.ExecuteAsync(Ctx, CommandPlan.Of(command), Ct);
            Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())} must commit; got {Canon.Json(result.Errors)}");
        }
    }

    [Fact]
    public async Task An_invoice_an_old_kernel_issues_after_the_new_kernel_built_the_credit_rows_is_missing_from_them_until_the_rebuild()
    {
        // [SCENARIO] #826 proof, steps 1-3 of the issue with a row folded from events: the new kernel starts and folds
        // toy-credit.used from the log; the old kernel (ToyModule only) issues an invoice before it stops; the row does
        // not have it, and a decision on the new kernel reads the row without it (as period.close read the rows without
        // the released production order, #809). After the old kernel has stopped, the rebuild puts the invoice in.
        var connectionString = await server.CreateDatabaseAsync();
        var old = await PostgresKernel.CreateAsync(connectionString, [new ToyModule()], cancellationToken: Ct);
        try
        {
            await GivenAsync(old, ToyInvoiceSeries(), new OpenAccount(Id(), "A", "Ann"), new IssueInvoice(Id(), "A", 50m));

            await using var current = await PostgresKernel.CreateAsync(connectionString, [new ToyModule(), new ToyCreditModule()], cancellationToken: Ct);
            Assert.Equal(new ToyCreditUsed("A", 50m, 1), (await current.LoadAsync(ToyCreditModule.Used("A"), Ct)).State);

            await GivenAsync(old, new IssueInvoice(Id(), "A", 25m));

            var row = await current.LoadAsync(ToyCreditModule.Used("A"), Ct);
            Assert.Equal(new ToyCreditUsed("A", 50m, 1), row.State);
            Assert.Equal(1L, row.Version);
            var replayed = await current.ReplayAsync(Ct);
            Assert.Equal(new ToyCreditUsed("A", 75m, 2), replayed[ToyCreditModule.Used("A")].State);
            Assert.NotEqual(Canon.Streams(replayed), Canon.Streams(await current.StreamsAsync(Ct)));
            var check = await current.ExecuteAsync(Ctx, CommandPlan.Of(new CheckCredit(Id(), "A")), Ct);
            Assert.True(check.Committed, Canon.Json(check.Errors));
            Assert.Equal(new CreditChecked("A", 50m, 1), Assert.Single(check.Steps[0].Events).Event);

            await old.DisposeAsync();
            old = null;
            _ = await current.RebuildProjectionsAsync(Ct);

            Assert.Equal(new ToyCreditUsed("A", 75m, 2), (await current.LoadAsync(ToyCreditModule.Used("A"), Ct)).State);
            Assert.Equal(2L, (await current.LoadAsync(ToyCreditModule.Used("A"), Ct)).Version);
            Assert.Equal(Canon.Streams(await current.ReplayAsync(Ct)), Canon.Streams(await current.StreamsAsync(Ct)));
        }
        finally
        {
            if (old is not null)
            {
                await old.DisposeAsync();
            }
        }
    }

    [Fact]
    public async Task A_customer_an_old_kernel_creates_after_the_new_kernel_built_the_directory_is_not_found_until_the_rebuild()
    {
        // [SCENARIO] #826 proof with a record directory (ADR 0022 "Rolling deploys"): the exposure of #809 and of search
        // (#122), a record saved in the window is not found. The new kernel lists D1 and D2 at its first start; the old
        // kernel (ToyCustomerModule only) creates D0; a decision on the new kernel that goes through the directory does not
        // see D0 until the rebuild after the old kernel has stopped.
        var connectionString = await server.CreateDatabaseAsync();
        var old = await PostgresKernel.CreateAsync(connectionString, [new ToyCustomerModule()], cancellationToken: Ct);
        try
        {
            await GivenAsync(old, new CreateToyCustomer(Id(), "D2", "Customer D2", null, 14), new CreateToyCustomer(Id(), "D1", "Customer D1", null, 14));

            await using var current = await PostgresKernel.CreateAsync(connectionString, [new ToyCustomerModule(), new ToyCustomerDirectoryModule()], cancellationToken: Ct);
            Assert.Equal(Canon.Json(new StreamSnapshot(new RecordKeys(["D1", "D2"]), 2)), Canon.Json(await current.LoadAsync(ToyCustomerDirectoryModule.Row("D"), Ct)));

            await GivenAsync(old, new CreateToyCustomer(Id(), "D0", "Customer D0", null, 14));

            Assert.Equal(Canon.Json(new StreamSnapshot(new RecordKeys(["D1", "D2"]), 2)), Canon.Json(await current.LoadAsync(ToyCustomerDirectoryModule.Row("D"), Ct)));
            var replayed = await current.ReplayAsync(Ct);
            Assert.Equal(Canon.Json(new StreamSnapshot(new RecordKeys(["D0", "D1", "D2"]), 3)), Canon.Json(replayed[ToyCustomerDirectoryModule.Row("D")]));
            var counted = await current.ExecuteAsync(Ctx, CommandPlan.Of(new CountToyCustomers(Id(), "D")), Ct);
            Assert.True(counted.Committed, Canon.Json(counted.Errors));
            Assert.Equal(Canon.Json(new ToyCustomersCounted("D", ["D1", "D2"])), Canon.Json(Assert.Single(counted.Steps[0].Events).Event));

            await old.DisposeAsync();
            old = null;
            _ = await current.RebuildProjectionsAsync(Ct);

            Assert.Equal(Canon.Json(new StreamSnapshot(new RecordKeys(["D0", "D1", "D2"]), 3)), Canon.Json(await current.LoadAsync(ToyCustomerDirectoryModule.Row("D"), Ct)));
            var recounted = await current.ExecuteAsync(Ctx, CommandPlan.Of(new CountToyCustomers(Id(), "D")), Ct);
            Assert.Equal(Canon.Json(new ToyCustomersCounted("D", ["D0", "D1", "D2"])), Canon.Json(Assert.Single(recounted.Steps[0].Events).Event));
            Assert.Equal(Canon.Streams(await current.ReplayAsync(Ct)), Canon.Streams(await current.StreamsAsync(Ct)));
        }
        finally
        {
            if (old is not null)
            {
                await old.DisposeAsync();
            }
        }
    }
}
