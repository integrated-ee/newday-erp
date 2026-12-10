using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;
using static NewDay.Modules.Documents.Tests.AsPostedTestData;
using static NewDay.Modules.Documents.Tests.DocumentsTestData;

namespace NewDay.Modules.Documents.Tests;

/// <summary>A PostgreSQL 17 container (Testcontainers) for the documents tests, one database per test.</summary>
public sealed class DocumentsPostgres : PostgresFixture, IAsyncLifetime;

/// <summary>
/// Spec <c>docs/specs/documents-as-posted.md</c> DP31 (#262) on PostgreSQL (needs Docker): the issue snapshot survives
/// the event store's JSON, and the worker over the PostgreSQL kernel renders SI-1 with the seller and tax texts it was
/// issued with after the company moved and STANDARD was renamed.
/// </summary>
public sealed class AsPostedPostgresTests(DocumentsPostgres postgres) : IClassFixture<DocumentsPostgres>
{
    [Fact]
    public async Task DP31_the_stored_snapshot_and_the_render_over_postgres_keep_the_seller_as_posted()
    {
        await using var pg = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), AllModules(), new PostgresKernelOptions(), Ct);
        Command[] commands = [NewCompany(), ApplyPack(), NewCustomer(), .. SellerSetup(), V1Invoice(), CompanyMoves(), RenameStandard()];
        foreach (var command in commands)
        {
            var result = await pg.ExecuteAsync(TestContexts.SignedInNow, CommandPlan.Of(command), Ct);
            Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())} must commit, but got {Json(result.Errors)}");
        }

        var company = Assert.IsType<CompanyState>((await pg.GetStateAsync(Tenant, FinanceStreams.Company(Company), Ct))?.State);
        var stored = await pg.ReadStreamAsync(Tenant, IssuedStream(DocumentTypes.SalesInvoice, "SI-1"), Ct);
        var issued = Assert.IsType<DocumentIssued>(Assert.Single(stored).Event);
        Assert.Equal(Json(Seller1(company.Version)), Json(issued.Seller));
        Assert.Equal(StandardName, Assert.Single(issued.TaxCategories).Name);

        var blobs = new MemoryBlobStore();
        var pdf = new FakePdfRenderer();
        var worker = new DocumentRenderWorker(pg, pg, pdf, new ContentStore(blobs), TemplateSelector.SystemTemplatesOf(AllModules()), Tenant);
        var posting = Assert.Single(await pg.ReadLogAsync(Ct), e => e.Event is SalesInvoicePosted);

        var outcome = await worker.HandleAsync(posting, Ct);

        Assert.Equal(RenderOutcomeKind.Rendered, outcome.Kind);
        AssertPrintsTheSellerAsPosted(Text(Assert.Single(pdf.Calls).Html));
    }
}
