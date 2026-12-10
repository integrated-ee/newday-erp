using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Sales.Tests.SalesTestData;

namespace NewDay.Modules.Sales.Tests;

/// <summary>
/// Spec <c>docs/specs/party-snapshot.md</c> S3 and S9 on PostgreSQL (Testcontainers, needs Docker): the snapshot
/// survives the event store's and state store's JSON, and a customer change after posting leaves the stored invoice
/// and its credit memo naming the customer as it was.
/// </summary>
public sealed class PartySnapshotPostgresTests(SalesPostgres postgres) : IClassFixture<SalesPostgres>
{
    [Fact]
    public async Task The_stored_invoice_and_credit_memo_keep_the_snapshot_after_the_customer_changes()
    {
        await using var pg = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), AllModules(), new PostgresKernelOptions(), Ct);
        var tenant = TestContexts.Default.Tenant;

        await Exec(pg, NewCompany());
        await Exec(pg, ApplyPack());
        await Exec(pg, NewCustomer());
        await Exec(pg, V1Invoice());
        await Exec(pg, new UpdateCustomer(Id(), CustomerC, Name: "Acme Group OÜ", VatNumber: Optional.Of("EE199999999"), Address: Optional.Of("Narva mnt 5, Tartu")));
        await Exec(pg, CreditMemo("SI-1", new DateOnly(2026, 11, 20)));

        var si1 = SalesStreams.Invoice(Company, "SI-1");
        var stored = Assert.IsType<SalesInvoicePosted>(Assert.Single(await pg.ReadStreamAsync(tenant, si1, Ct), e => e.Event is SalesInvoicePosted).Event);
        Assert.Equal(PartySnapshotTests.C1, stored.Customer);
        var state = Assert.IsType<SalesInvoiceState>((await pg.GetStateAsync(tenant, si1, Ct))?.State);
        Assert.Equal(PartySnapshotTests.C1, state.Invoice.Customer);
        var creditMemo = Assert.IsType<SalesCreditMemoState>((await pg.GetStateAsync(tenant, SalesStreams.CreditMemo(Company, "SC-1"), Ct))?.State);
        Assert.Equal(PartySnapshotTests.C1, creditMemo.CreditMemo.Customer);
    }

    private static async Task Exec(PostgresKernel kernel, Command command)
    {
        var result = await kernel.ExecuteAsync(TestContexts.Default, CommandPlan.Of(command), Ct);
        Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())} must commit, but got {Json(result.Errors)}");
    }
}
