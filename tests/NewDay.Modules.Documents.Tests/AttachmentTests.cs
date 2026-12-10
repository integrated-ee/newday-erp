using System.Text;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Documents.Tests.DocumentsTestData;

namespace NewDay.Modules.Documents.Tests;

/// <summary>Spec D28–D31: attachments link content-addressed bytes to any record of the company; removing unlinks, never deletes.</summary>
public sealed class AttachmentTests
{
    private static readonly byte[] Contract = Encoding.UTF8.GetBytes("%PDF-1.7 a signed contract");

    private static readonly string Hash = Sha256(Contract);

    private static AddAttachment Add(string record, string? sha = null, string fileName = "contract.pdf", string mediaType = "application/pdf", long? length = null, AttachmentSource source = AttachmentSource.Upload, Guid? id = null) =>
        new(id ?? Id(), record, sha ?? Hash, length ?? Contract.Length, fileName, mediaType, source);

    private static StreamId AttachmentsOf(string record) => DocumentStreams.Attachments(Company, record);

    // --- D28 --------------------------------------------------------------------------------------

    [Fact]
    public void D28_adding_an_attachment_records_who_and_what_on_the_records_attachment_stream()
    {
        var command = Add(InvoiceRecord("SI-1"));

        WithCompany().GivenExecuted(V1Invoice())
            .When(command)
            .ThenEventsIn(
                AttachmentsOf(InvoiceRecord("SI-1")),
                new AttachmentAdded(command.CommandId, InvoiceRecord("SI-1"), Hash, Contract.Length, "contract.pdf", "application/pdf", AttachmentSource.Upload, RetentionClasses.SourceDocument, TestContexts.Default.Actor.Id))
            .ThenState(
                AttachmentsOf(InvoiceRecord("SI-1")),
                new RecordAttachmentsState(InvoiceRecord("SI-1"), [new AttachmentInfo(command.CommandId, Hash, Contract.Length, "contract.pdf", "application/pdf", AttachmentSource.Upload, RetentionClasses.SourceDocument, TestContexts.Default.Actor.Id)]));
    }

    [Fact]
    public async Task D28_the_attachments_read_model_lists_the_attachment_with_its_commit_time()
    {
        var clock = new TestClock(new DateTimeOffset(2026, 11, 5, 10, 0, 0, TimeSpan.Zero));
        var kernel = NewKernel(clock, V1Invoice());
        var command = Add(InvoiceRecord("SI-1"));
        clock.Now = new DateTimeOffset(2026, 11, 5, 11, 30, 0, TimeSpan.Zero);
        Given(kernel, command);

        var row = await kernel.GetAsync<AttachmentRow>(DocumentReadNames.AttachmentsModel, command.CommandId.ToString("D"), Ct);

        Assert.Equal(
            new AttachmentRow(command.CommandId.ToString("D"), InvoiceRecord("SI-1"), "contract.pdf", "application/pdf", Contract.Length, Hash, "upload", TestContexts.Default.Actor.Id, clock.Now),
            row);
    }

    [Fact]
    public void D28_the_attachments_query_is_registered_with_a_record_filter()
    {
        var catalog = ModuleCatalog.Build(AllModules());

        var query = Assert.Single(catalog.Queries, q => q.Name == DocumentReadNames.AttachmentsQuery);

        Assert.Equal(DocumentReadNames.AttachmentEntity, query.Entity);
        Assert.Equal(typeof(AttachmentRow), query.RowType);
    }

    // --- D29 --------------------------------------------------------------------------------------

    [Fact]
    public void D29_the_same_content_twice_on_one_record_is_refused_but_another_record_may_have_it()
    {
        WithCompany().GivenExecuted(V1Invoice(), Add(InvoiceRecord("SI-1")))
            .When(Add(InvoiceRecord("SI-1"), fileName: "again.pdf"))
            .ThenRefused(DocumentErrors.AttachmentDuplicate, "sha256");

        var other = WithCompany().GivenExecuted(V1Invoice(), V1Invoice(), Add(InvoiceRecord("SI-1"))).When(Add(InvoiceRecord("SI-2")));
        Assert.True(other.Executed.Committed, Json(other.Executed.Errors));
    }

    [Fact]
    public void D29_a_customer_record_can_carry_attachments_too()
    {
        var record = NewDay.Modules.Sales.SalesStreams.Customer(Company, CustomerC).ToString();
        var result = WithCompany().When(Add(record));

        Assert.True(result.Executed.Committed, Json(result.Executed.Errors));
    }

    // --- D30 --------------------------------------------------------------------------------------

    [Theory]
    [InlineData("xyz")]
    [InlineData("ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789")] // upper case
    [InlineData("abcdef0123456789abcdef0123456789abcdef0123456789abcdef012345678")] // 63
    public void D30_a_malformed_hash_is_refused(string sha) =>
        WithCompany().GivenExecuted(V1Invoice()).When(Add(InvoiceRecord("SI-1"), sha)).ThenRefused(DocumentErrors.AttachmentSha256Invalid, "sha256");

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("../a.pdf")]
    [InlineData("dir/a.pdf")]
    [InlineData("dir\\a.pdf")]
    [InlineData("..")]
    public void D30_a_file_name_that_is_empty_or_a_path_is_refused(string fileName) =>
        WithCompany().GivenExecuted(V1Invoice()).When(Add(InvoiceRecord("SI-1"), fileName: fileName)).ThenRefused(DocumentErrors.AttachmentFileNameInvalid, "fileName");

    [Fact]
    public void D30_a_file_name_longer_than_255_characters_is_refused() =>
        WithCompany().GivenExecuted(V1Invoice()).When(Add(InvoiceRecord("SI-1"), fileName: new string('a', 252) + ".pdf")).ThenRefused(DocumentErrors.AttachmentFileNameInvalid, "fileName");

    [Theory]
    [InlineData("pdf")]
    [InlineData("")]
    [InlineData("application/")]
    public void D30_a_malformed_media_type_is_refused(string mediaType) =>
        WithCompany().GivenExecuted(V1Invoice()).When(Add(InvoiceRecord("SI-1"), mediaType: mediaType)).ThenRefused(DocumentErrors.AttachmentMediaTypeInvalid, "mediaType");

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(52_428_801)]
    public void D30_a_length_outside_1_byte_to_50_MiB_is_refused(long length) =>
        WithCompany().GivenExecuted(V1Invoice()).When(Add(InvoiceRecord("SI-1"), length: length)).ThenRefused(DocumentErrors.AttachmentLengthInvalid, "length");

    [Fact]
    public void D30_exactly_50_MiB_is_accepted()
    {
        var result = WithCompany().GivenExecuted(V1Invoice()).When(Add(InvoiceRecord("SI-1"), length: 52_428_800));

        Assert.True(result.Executed.Committed, Json(result.Executed.Errors));
    }

    [Theory]
    [InlineData("no-slash")]
    [InlineData("sales.invoice/")]
    [InlineData("sales.invoice/0d000000-0000-4000-8000-0000000000e2:SI-1")] // another company's key
    public void D30_a_record_that_is_malformed_or_of_another_company_is_refused(string record) =>
        WithCompany().When(Add(record)).ThenRefused(DocumentErrors.AttachmentRecordInvalid, "record");

    [Fact]
    public void D30_the_rendered_source_is_reserved_for_the_render_worker() =>
        WithCompany().GivenExecuted(V1Invoice()).When(Add(InvoiceRecord("SI-1"), source: AttachmentSource.Rendered)).ThenRefused(DocumentErrors.AttachmentSourceReserved, "source");

    // --- D31 --------------------------------------------------------------------------------------

    [Fact]
    public void D31_removing_unlinks_the_attachment_and_adding_the_same_content_again_is_allowed()
    {
        var add = Add(InvoiceRecord("SI-1"));
        var remove = new RemoveAttachment(Id(), InvoiceRecord("SI-1"), add.CommandId, "wrong file");

        var result = WithCompany().GivenExecuted(V1Invoice(), add)
            .When(remove)
            .ThenEventsIn(AttachmentsOf(InvoiceRecord("SI-1")), new AttachmentRemoved(add.CommandId, InvoiceRecord("SI-1"), "wrong file"))
            .ThenState(AttachmentsOf(InvoiceRecord("SI-1")), new RecordAttachmentsState(InvoiceRecord("SI-1"), []));

        var again = result.Kernel.Execute(TestContexts.Default, CommandPlan.Of(Add(InvoiceRecord("SI-1"))));
        Assert.True(again.Committed, Json(again.Errors));
    }

    [Fact]
    public async Task D31_a_removed_attachment_leaves_the_read_model_and_its_content_stays()
    {
        var kernel = NewKernel(null, V1Invoice());
        var blobs = new MemoryBlobStore();
        var store = new ContentStore(blobs);
        var stored = await store.PutAsync(Tenant, Company, Contract, Ct);
        var add = Add(InvoiceRecord("SI-1"), stored.Sha256, length: stored.Length);
        Given(kernel, add, new RemoveAttachment(Id(), InvoiceRecord("SI-1"), add.CommandId));

        Assert.Null(await kernel.GetAsync<AttachmentRow>(DocumentReadNames.AttachmentsModel, add.CommandId.ToString("D"), Ct));
        Assert.Equal(Contract, await store.ReadAsync(Tenant, Company, stored.Sha256, Ct));
    }

    [Fact]
    public void D31_an_unknown_attachment_is_refused() =>
        WithCompany().GivenExecuted(V1Invoice())
            .When(new RemoveAttachment(Id(), InvoiceRecord("SI-1"), Guid.NewGuid()))
            .ThenRefused(DocumentErrors.AttachmentNotFound, "attachmentId");

    [Fact]
    public async Task D31_the_rendered_pdf_cannot_be_removed()
    {
        var kernel = NewKernel(null, V1Invoice());
        var rig = new WorkerRig(kernel);
        await rig.DeliverAllAsync();
        var rendered = kernel.State<DocumentRenderState>(DocumentStreams.Document(Company, DocumentTypes.SalesInvoice, "SI-1"))!.Rendered!;

        var result = Run(kernel, new RemoveAttachment(Id(), InvoiceRecord("SI-1"), rendered.AttachmentId));

        Assert.Contains(result.Errors, e => e.Code == DocumentErrors.AttachmentRenderedDocument);
        Assert.Single(kernel.State<RecordAttachmentsState>(AttachmentsOf(InvoiceRecord("SI-1")))!.Attachments);
    }
}
