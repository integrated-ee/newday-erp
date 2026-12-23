using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Host;
using NewDay.Kernel;

namespace NewDay.Modules.Documents;

/// <summary>
/// The documents module (spec <c>docs/specs/slice-2/documents.md</c>): templates as versioned records,
/// the company's document profile, document rendering after posting (recorded by the render worker) and
/// attachments of any record. Country-neutral: it ships the neutral English system templates; country
/// modules add theirs through <see cref="ISystemTemplateSource"/>.
/// <para>
/// Registers: the commands of <see cref="DefineDocumentTemplate"/>, <see cref="ActivateTemplateVersion"/>,
/// <see cref="SetTemplateForParty"/>, <see cref="SetCompanyDocumentProfile"/>, <see cref="RequestDocumentRender"/>,
/// <see cref="RecordDocumentRendering"/>, <see cref="RecordDocumentRenderFailure"/>, <see cref="SetCompanyLogo"/>
/// (run by the route <c>POST /documents/logo</c>), <see cref="ClearCompanyLogo"/>, <see cref="AddAttachment"/>
/// and <see cref="RemoveAttachment"/>; the records and projections of <see cref="DocumentStreams"/>; the read
/// model <see cref="DocumentReadNames.AttachmentsModel"/> and the query <see cref="DocumentReadNames.AttachmentsQuery"/>;
/// contributors to <c>sales.post-invoice</c> and <c>sales.post-credit-memo</c> that add the document's issue
/// snapshot (<see cref="DocumentIssued"/>, spec <c>docs/specs/documents-as-posted.md</c>).
/// Through <see cref="IHostedModule"/> it brings its server edge (<see cref="DocumentsServer"/>): the content store,
/// the PDF renderer, the render worker and the document and attachment routes.
/// </para>
/// </summary>
public sealed class DocumentsModule : IHostedModule, ISystemTemplateSource
{
    /// <summary>The module name.</summary>
    public const string ModuleName = "documents";

    /// <inheritdoc />
    public string Name => ModuleName;

    /// <inheritdoc />
    public void Register(IModuleBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.About(ModuleTexts.About(null, "Documents", "Dokumendid", "Document templates, PDFs, attachments and email.", "Dokumendimallid, PDF-id, manused ja e-kirjad."));
        foreach (var endpoint in DocumentRoutes.All)
        {
            builder.Endpoint(endpoint);
        }

        builder
            .Event<DocumentRenderRequested>()
            .Event<DocumentRendered>()
            .Event<DocumentRenderFailed>()
            .Event<AttachmentAdded>()
            .Event<AttachmentRemoved>()
            .Event<DocumentIssued>()
            .Record<DocumentTemplateState>(DocumentStreams.TemplateCategory)
            .Record<TemplateSelectionState>(DocumentStreams.TemplateSelectionCategory)
            .Record<PartyTemplateState>(DocumentStreams.PartyTemplateCategory)
            .Record<CompanyDocumentProfile>(DocumentStreams.CompanyProfileCategory)
            .Record<CompanyLogoState>(DocumentStreams.CompanyLogoCategory)
            .Projection<DocumentRenderState>(DocumentStreams.DocumentCategory, FoldRender)
            .Projection<RecordAttachmentsState>(DocumentStreams.AttachmentsCategory, AttachmentHandlers.Fold)
            .Projection<DocumentIssued>(DocumentStreams.IssuedCategory, DocumentIssues.Fold)
            .Handle<DefineDocumentTemplate>(DocumentHandlers.DefineTemplate)
            .Handle<ActivateTemplateVersion>(DocumentHandlers.ActivateVersion)
            .Handle<SetTemplateForParty>(DocumentHandlers.SetForParty)
            .Handle<SetCompanyDocumentProfile>(DocumentHandlers.SetProfile)
            .Handle<SetCompanyLogo>(CompanyLogoHandlers.Set)
            .Handle<ClearCompanyLogo>(CompanyLogoHandlers.Clear)
            .Handle<RequestDocumentRender>(DocumentHandlers.RequestRender)
            .Handle<RecordDocumentRendering>(DocumentHandlers.RecordRendering)
            .Handle<RecordDocumentRenderFailure>(DocumentHandlers.RecordFailure)
            .Handle<AddAttachment>(AttachmentHandlers.Add)
            .Handle<RemoveAttachment>(AttachmentHandlers.Remove)
            .Validate<Sales.PostSalesInvoice>(IssueGuard)
            .Validate<Sales.PostSalesCreditMemo>(IssueGuard)
            .Contribute(new DocumentIssues.InvoiceIssue())
            .Contribute(new DocumentIssues.CreditMemoIssue())
            .ReadModel<AttachmentRow>(DocumentReadNames.AttachmentsModel, 1, AttachmentHandlers.Apply)
            .ReadModel<AttachmentRow>(DocumentReadNames.AttachmentsByRecordModel, 2, AttachmentHandlers.ApplyByRecord)
            .Query(QueryDefinition.For<AttachmentRow>(DocumentReadNames.AttachmentsQuery, DocumentReadNames.AttachmentEntity, AttachmentsAsync))
            // A stored file of the company may be named as a provenance source by its hash (spec provenance-and-activity-log
            // section 1): sha256:{hex}.
            .SourceKind(new SourceKindDefinition("file", FileExistsAsync));

        // The attachment upload, declared once (spec mcp-parity decision 5): the MCP tool upload_attachment_content.
        builder.Endpoint(DocumentRoutes.AttachmentContentUpload);

        // Setup → Company logo (spec docs/specs/invoice-logo-and-address.md increment B, #503).
        builder.Endpoint(DocumentRoutes.LogoUpload);
        builder.Endpoint(DocumentRoutes.Logo);

        // The picture of a logo change that waits for approval, for the person who approves it (#920).
        builder.Endpoint(DocumentRoutes.WaitingLogo);
        builder.View(CompanyLogoView);

        // Email (spec docs/specs/slice-4/email.md).
        builder
            .Event<DocumentEmailRequested>()
            .Event<EmailSent>()
            .Event<EmailFailed>()
            .Event<EmailDeliveryStatusRecorded>()
            .Event<EmailAddressFlagged>()
            .Event<EmailAddressFlagCleared>()
            .Event<EmailSendCounted>()
            .Projection<EmailMessageState>(EmailStreams.MessageCategory, EmailHandlers.FoldMessage)
            .Projection<EmailDailyCount>(EmailStreams.DailyCategory, EmailHandlers.FoldDaily)
            .Projection<EmailAddressState>(EmailStreams.AddressCategory, EmailHandlers.FoldAddress)
            .Handle<SendDocumentEmail>(EmailHandlers.Send)
            .Handle<RecordEmailSent>(EmailHandlers.RecordSent)
            .Handle<RecordEmailFailure>(EmailHandlers.RecordFailure)
            .Handle<RecordEmailDeliveryStatus>(EmailHandlers.RecordDeliveryStatus)
            .Handle<ClearEmailAddressFlag>(EmailHandlers.ClearAddressFlag)
            .ReadModel<EmailMessageRow>(EmailReadNames.MessagesModel, 1, EmailMessages.Apply)
            .ReadModel<EmailOpenDocument>(EmailReadNames.OpenModel, 2, EmailOpenProblems.Apply)
            .Query(QueryDefinition.For<EmailMessageRow>(EmailReadNames.MessagesQuery, EmailReadNames.MessageEntity, EmailHandlers.MessagesAsync));
    }

    /// <summary>The Setup page that shows, replaces and removes the company's logo.</summary>
    internal const string CompanyLogoView = """
        {
          "id": "documents.company-logo",
          "version": 1,
          "kind": "page",
          "title": { "en": "Company logo", "et": "Ettevõtte logo" },
          "page": "company-logo",
          "section": { "id": "setup", "title": { "en": "Setup", "et": "Seadistus" }, "order": 90 },
          "navOrder": 85,
          "scope": "documents.admin",
          "keywords": {
            "en": ["logo", "image", "picture", "invoice", "brand"],
            "et": ["logo", "pilt", "kujutis", "arve", "bränd"]
          }
        }
        """;

    private static readonly SellerDetailsUpgradeHost.IssueGuard IssueGuard = new();

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, HostedModuleContext context)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(context);
        DocumentsServer.AddServices(services, context);
    }

    /// <inheritdoc />
    public void MapRoutes(IEndpointRouteBuilder routes)
    {
        ArgumentNullException.ThrowIfNull(routes);
        DocumentsServer.MapRoutes(routes);
    }

    /// <summary>The neutral English system templates: <c>system.sales-invoice.en</c> and <c>system.sales-credit-memo.en</c>, country null.</summary>
    public IReadOnlyList<SystemTemplate> SystemTemplates() => NeutralTemplates.All;

    /// <summary>The fold of a posted document's rendering stream.</summary>
    internal static DocumentRenderState? FoldRender(DocumentRenderState? state, Event @event)
    {
        switch (@event)
        {
            case DocumentRenderRequested requested:
                var asked = state ?? Empty(requested.DocumentType, requested.DocumentNo);
                return asked with { Requests = asked.Requests + 1, PendingRequest = requested, LastFailure = null };
            case DocumentRendered rendered:
                var made = state ?? Empty(rendered.DocumentType, rendered.DocumentNo);
                return made with { Versions = [.. made.Versions, rendered], PendingRequest = rendered.LeftRequestPending ? made.PendingRequest : null, LastFailure = null };
            case DocumentRenderFailed failed:
                var broken = state ?? Empty(failed.DocumentType, failed.DocumentNo);
                return broken with { LastFailure = failed, PendingRequest = failed.LeftRequestPending ? broken.PendingRequest : null };
            default:
                return state;
        }
    }

    private static DocumentRenderState Empty(string documentType, string documentNo) => new(documentType, documentNo, [], null, 0, null);

    /// <summary>
    /// A record's attachments (filter <c>record</c>: the record's stream), or without the filter all of the company's,
    /// in the order added: keyset pages of <see cref="DocumentReadNames.AttachmentsByRecordModel"/> under the caller's
    /// company, so another company's (or tenant's) rows are never read and no list is cut short.
    /// </summary>
    private static async Task<QueryPage> AttachmentsAsync(ReadScope scope, QueryRequest request, CancellationToken cancellationToken)
    {
        var record = request.Filters.GetValueOrDefault("record");
        var prefix = record is null ? AttachmentHandlers.CompanyPrefix(scope.Company) : AttachmentHandlers.RecordPrefix(record);
        if (prefix is null || !prefix.StartsWith(AttachmentHandlers.CompanyPrefix(scope.Company), StringComparison.Ordinal))
        {
            return new QueryPage([], null);
        }

        if (request.After is { } cursor && !cursor.StartsWith(prefix, StringComparison.Ordinal))
        {
            throw new FormatException("The cursor is not one of this list.");
        }

        var page = await scope.ReadModels.ListAsync<AttachmentRow>(DocumentReadNames.AttachmentsByRecordModel, request.After ?? prefix, request.Limit + 1, cancellationToken).ConfigureAwait(false);
        var mine = page.TakeWhile(r => r.Key.StartsWith(prefix, StringComparison.Ordinal)).ToArray();
        var shown = mine.Take(request.Limit).ToArray();
        return new QueryPage([.. shown.Select(r => (object)r.Row)], mine.Length > request.Limit ? shown[^1].Key : null);
    }

    /// <summary>True when the scope's company holds the stored file <c>sha256:{hex}</c> (the host's blob store).</summary>
    private static async Task<bool> FileExistsAsync(ReadScope scope, string id, CancellationToken cancellationToken)
    {
        const string Prefix = "sha256:";
        var hash = id.StartsWith(Prefix, StringComparison.Ordinal) ? id[Prefix.Length..] : null;
        return ContentStore.IsSha256(hash)
            && scope.Services?.GetService(typeof(NewDay.Platform.IBlobStore)) is NewDay.Platform.IBlobStore blobs
            && await new ContentStore(blobs).ExistsAsync(scope.Tenant, scope.Company, hash!, cancellationToken).ConfigureAwait(false);
    }
}
