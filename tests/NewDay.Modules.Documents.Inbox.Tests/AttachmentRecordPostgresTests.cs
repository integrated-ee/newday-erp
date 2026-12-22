using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Modules.Purchasing;
using static NewDay.Modules.Documents.Inbox.Tests.AttachmentRecordData;
using static NewDay.Modules.Documents.Inbox.Tests.HandOnTestData;
using static NewDay.Modules.Documents.Inbox.Tests.InboxTestData;

namespace NewDay.Modules.Documents.Inbox.Tests;

/// <summary>
/// #407 on the PostgreSQL kernel (needs Docker): its read context answers the new reads as the in-memory kernel's does.
/// The category check needs no read; the existence read goes through the plan (a record an earlier step created counts,
/// and the plan still commits through phase 2) and is recorded as a predicate, not as the record's version. Each
/// command is simulated first and must be refused or accepted the same.
/// </summary>
public sealed class AttachmentRecordPostgresTests(InboxPostgres postgres) : IClassFixture<InboxPostgres>
{
    private async Task<PostgresKernel> NewPostgresAsync()
    {
        var pg = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), HandOnModules(), new PostgresKernelOptions(), Ct);
        foreach (var command in CompanySetup(Company.Value))
        {
            var result = await pg.ExecuteAsync(Person with { SignedInAt = DateTimeOffset.UtcNow }, CommandPlan.Of(command), Ct);
            Assert.True(result.Committed, $"Test setup: {ContractNameAttribute.Of(command.GetType())} must commit, but got {Json(result.Errors)}");
        }

        return pg;
    }

    /// <summary>Simulates <paramref name="commands"/> as one plan, then executes it; both must agree on every step's errors and events.</summary>
    private static async Task<ExecutionResult> RunAsync(PostgresKernel pg, params Command[] commands)
    {
        var plan = CommandPlan.Of(commands);
        var simulated = await pg.SimulateAsync(Person, plan, Ct);
        var executed = await pg.ExecuteAsync(Person, plan, Ct);
        Assert.Equal(Json(simulated.Errors), Json(executed.Errors));
        Assert.Equal(
            Json(simulated.Steps.Select(s => s.Events.Select(e => e.Stream.ToString()).ToArray()).ToArray()),
            Json(executed.Steps.Select(s => s.Events.Select(e => e.Stream.ToString()).ToArray()).ToArray()));
        return executed;
    }

    private static async Task<RecordAttachmentsState?> AttachmentsAsync(PostgresKernel pg, string record) =>
        (await pg.GetStateAsync(Tenant, DocumentStreams.Attachments(Company, record), Ct))?.State as RecordAttachmentsState;

    private static void AssertRefused(ExecutionResult result, string rule)
    {
        Assert.False(result.Committed, "The attachment must be refused.");
        var error = Assert.Single(result.Errors, e => e.Code == RecordNotFound);
        Assert.Equal(("record", rule), (error.Field, error.Rule));
    }

    [Fact]
    public async Task The_posted_invoice_takes_the_file_and_the_guessed_category_and_a_number_never_posted_are_refused()
    {
        // [SCENARIO] #407 on PostgreSQL: purchasing.invoice/{c}:PI-1 accepted (existence read as a predicate, not the
        // version); purchase.invoice/{c}:PI-1 refused attachable-record; purchasing.invoice/{c}:PI-99 refused record-exists.
        await using var pg = await NewPostgresAsync();
        var posted = await RunAsync(pg, A1001());
        Assert.True(posted.Committed, Json(posted.Errors));
        Assert.Equal("PI-1", Assert.Single(posted.Numbers).Value);
        var invoice = PurchaseStreams.Invoice(Company, "PI-1");

        var accepted = await RunAsync(pg, Add(invoice.ToString()));
        var guessed = await RunAsync(pg, Add(Guessed("PI-1")));
        var missing = await RunAsync(pg, Add(Invoice("PI-99")));

        Assert.True(accepted.Committed, Json(accepted.Errors));
        Assert.Single((await AttachmentsAsync(pg, invoice.ToString()))!.Attachments);
        Assert.Contains(accepted.Steps[0].Reads, r => r.Stream == invoice);
        Assert.DoesNotContain(accepted.Steps[0].Reads, r => r.Stream == invoice && r is VersionRead);
        AssertRefused(guessed, AttachableRecord);
        AssertRefused(missing, RecordExists);
        Assert.Null(await AttachmentsAsync(pg, Guessed("PI-1")));
        Assert.Null(await AttachmentsAsync(pg, Invoice("PI-99")));
    }

    [Fact]
    public async Task Posting_and_attaching_in_one_plan_and_creating_a_vendor_and_attaching_in_one_plan_commit()
    {
        // [SCENARIO] #407 (J25) on PostgreSQL: the existence read sees the earlier steps and phase 2 accepts the plan.
        await using var pg = await NewPostgresAsync();
        var vendorW = Guid.NewGuid();
        var vendorRecord = PurchaseStreams.Vendor(Company, vendorW).ToString();

        var invoicePlan = await RunAsync(pg, A1001(), Add(Invoice("PI-1")));
        var vendorPlan = await RunAsync(pg, Vendor(vendorW, "Cloudware OÜ", "10000005", null), Add(vendorRecord));

        Assert.True(invoicePlan.Committed, Json(invoicePlan.Errors));
        Assert.Equal("PI-1", Assert.Single(invoicePlan.Numbers).Value);
        Assert.Single((await AttachmentsAsync(pg, Invoice("PI-1")))!.Attachments);
        Assert.True(vendorPlan.Committed, Json(vendorPlan.Errors));
        Assert.Single((await AttachmentsAsync(pg, vendorRecord))!.Attachments);
    }

    [Fact]
    public async Task An_attachment_before_the_posting_in_its_plan_and_an_existing_index_row_are_refused()
    {
        // [SCENARIO] #407 on PostgreSQL: the plan as it stands at the step (record-exists, nothing commits, PI-1 not drawn);
        // vendor V's number index row exists but its category takes no attachments, and it is never read.
        await using var pg = await NewPostgresAsync();
        var row = VendorRegistrationRow();
        Assert.NotNull((await pg.GetStateAsync(Tenant, row, Ct))?.State);

        var early = await RunAsync(pg, Add(Invoice("PI-1")), A1001());
        var index = await RunAsync(pg, Add(row.ToString()));

        AssertRefused(early, RecordExists);
        Assert.Null((await pg.GetStateAsync(Tenant, PurchaseStreams.Invoice(Company, "PI-1"), Ct))?.State);
        var lastInvoiceNumber = await pg.LastNumberAsync(Tenant, Company, PurchaseNumberSeries.Invoice, Ct);
        Assert.True(lastInvoiceNumber is null or 0, $"The refused plan must draw no invoice number, but the series is at {lastInvoiceNumber}.");
        AssertRefused(index, AttachableRecord);
        Assert.DoesNotContain(index.Steps[0].Reads, r => r.Stream == row);
    }
}
