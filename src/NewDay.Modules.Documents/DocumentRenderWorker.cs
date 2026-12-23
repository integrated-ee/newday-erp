using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using NewDay.Kernel;
using NewDay.Modules.Finance;
using NewDay.Modules.Payments;
using NewDay.Modules.Sales;

namespace NewDay.Modules.Documents;

/// <summary>
/// Renders posted documents after their posting commits (design doc, rendering pipeline). The host runs it as a
/// subscriber of the event log (at-least-once, in commit order); it handles <c>sales.invoice-posted</c>,
/// <c>sales.credit-memo-posted</c> and <c>documents.render-requested</c> and ignores every other event.
/// <para>
/// For a document without a PDF: reads committed state (<see cref="IStateStore"/>) — the posted document, its issue
/// snapshot (<see cref="DocumentIssued"/>: the seller and tax texts as of posting), the company, its document profile
/// (for template selection), its finance company details (only without a snapshot, for the seller), the customer's party
/// settings, the company's template selections, the tax categories (only without a snapshot) and the payment
/// reference of the invoice's open item — builds the model (<see cref="SalesDocumentModels"/>),
/// selects the template (<see cref="TemplateSelector"/>), renders HTML (<see cref="DocumentTemplateEngine"/>) with the
/// triggering event's commit time as render time, converts it (<see cref="IPdfRenderer"/>), stores the bytes
/// (<see cref="ContentStore"/>) and executes <see cref="RecordDocumentRendering"/> with <see cref="RenderingCommandId"/>.
/// The logo in the snapshot is loaded from the content store by its hash; without its bytes the document is not rendered.
/// A template error or an unreadable logo is recorded with <see cref="RecordDocumentRenderFailure"/> (<see cref="FailureCommandId"/>). A
/// renderer failure throws, so the event is delivered again. Commands run as <see cref="Actor"/> in the document's
/// company (from the stream key), with the triggering event as provenance.
/// </para>
/// </summary>
public sealed class DocumentRenderWorker
{
    private readonly IKernel _kernel;
    private readonly IStateStore _state;
    private readonly IPdfRenderer? _pdf;
    private readonly ContentStore _content;
    private readonly IReadOnlyList<SystemTemplate> _systemTemplates;
    private readonly TenantId _tenant;

    /// <summary>Creates the worker.</summary>
    /// <param name="kernel">The kernel the record commands go to.</param>
    /// <param name="state">Committed state.</param>
    /// <param name="pdf">The PDF renderer; may be null where only HTML previews are made (a PDF render then throws <see cref="PdfRendererUnavailableException"/>).</param>
    /// <param name="content">The content store.</param>
    /// <param name="systemTemplates">The system templates (<see cref="TemplateSelector.SystemTemplatesOf"/>).</param>
    /// <param name="tenant">The tenant whose event log this worker follows.</param>
    public DocumentRenderWorker(IKernel kernel, IStateStore state, IPdfRenderer? pdf, ContentStore content, IReadOnlyList<SystemTemplate> systemTemplates, TenantId tenant)
    {
        _kernel = kernel ?? throw new ArgumentNullException(nameof(kernel));
        _state = state ?? throw new ArgumentNullException(nameof(state));
        _pdf = pdf;
        _content = content ?? throw new ArgumentNullException(nameof(content));
        _systemTemplates = systemTemplates ?? throw new ArgumentNullException(nameof(systemTemplates));
        _tenant = tenant;
    }

    /// <summary>The system actor the worker's commands run as: id <c>documents.render</c>.</summary>
    public static Actor Actor { get; } = new("documents.render", ActorKind.System);

    /// <summary>
    /// Asked before a PDF is made and before a failure is recorded for which none was asked, once what the step needs was
    /// read; what it throws ends the work as it is. Never asked between a PDF, or the renderer's refusal, and its record. A
    /// host that runs the worker under a lease asks here whether it still has the lease (#906). Null asks nothing.
    /// </summary>
    public Func<CancellationToken, Task>? BeforeStep { get; init; }

    /// <summary>The id of the <see cref="RecordDocumentRendering"/> for a triggering event: a name-based GUID of its stream and version.</summary>
    /// <param name="trigger">The triggering event.</param>
    public static Guid RenderingCommandId(RecordedEvent trigger) => Derive(trigger, "rendering");

    /// <summary>The id of the <see cref="RecordDocumentRenderFailure"/> for a triggering event; differs from <see cref="RenderingCommandId"/>.</summary>
    /// <param name="trigger">The triggering event.</param>
    public static Guid FailureCommandId(RecordedEvent trigger) => Derive(trigger, "failure");

    /// <summary>Handles one committed event.</summary>
    /// <param name="recorded">The event.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <exception cref="PdfRendererUnavailableException">The renderer failed; nothing was recorded.</exception>
    public async Task<RenderOutcome> HandleAsync(RecordedEvent recorded, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(recorded);
        if (Trigger(recorded) is not var (company, documentType, documentNo, isRequest))
        {
            return new RenderOutcome(RenderOutcomeKind.Ignored);
        }

        var state = await GetAsync<DocumentRenderState>(DocumentStreams.Document(company, documentType, documentNo), cancellationToken).ConfigureAwait(false);
        var handled = isRequest
            ? state?.PendingRequest is null // this request was rendered (or failed) already
            : state is { Versions.Count: > 0 }; // a posting makes version 1 only
        if (handled)
        {
            return new RenderOutcome(RenderOutcomeKind.AlreadyRendered, documentType, documentNo);
        }

        var prepared = await PrepareAsync(company, documentType, documentNo, null, null, includeLogo: true, cancellationToken).ConfigureAwait(false);
        if (prepared.Model is null)
        {
            // The trigger names a document that is not posted; the kernel's own events never do.
            return new RenderOutcome(RenderOutcomeKind.Ignored, documentType, documentNo);
        }

        // Everything is read. What follows is one PDF and its record, or one failure recorded without a PDF.
        await AskAsync(cancellationToken).ConfigureAwait(false);
        var context = Context(company, recorded);
        if (prepared.Template is null || prepared.Errors.Count > 0)
        {
            var error = (prepared.Errors.Count > 0 ? prepared.Errors[0] : null)
                ?? new TypedError(DocumentErrors.TemplateNotFound, $"No template exists for {documentType}.", null, "template-exists");
            return await RecordFailureAsync(context, recorded, documentType, documentNo, prepared.Template?.Template, error, !isRequest, cancellationToken).ConfigureAwait(false);
        }

        var selected = prepared.Template;
        // The zone the version is rendered in, recorded on the version (spec company-time-zone Z41): UTC without one.
        var timeZone = string.IsNullOrWhiteSpace(prepared.TimeZone) ? CompanyTime.FallbackTimeZone : prepared.TimeZone;
        var html = DocumentTemplateEngine.Render(
            selected.Content, prepared.Model, new RenderSettings(selected.Template.Language, recorded.CommittedAt, false, selected.Template, timeZone));
        if (!html.Succeeded)
        {
            return await RecordFailureAsync(context, recorded, documentType, documentNo, selected.Template, html.Errors[0], !isRequest, cancellationToken).ConfigureAwait(false);
        }

        var renderer = _pdf ?? throw new PdfRendererUnavailableException("No PDF renderer is configured.");
        var pdf = await renderer.RenderAsync(html.Html!, cancellationToken).ConfigureAwait(false);
        var stored = await _content.PutAsync(_tenant, company, pdf.Content, cancellationToken).ConfigureAwait(false);
        var command = new RecordDocumentRendering(
            RenderingCommandId(recorded),
            documentType,
            documentNo,
            selected.Template,
            prepared.Model.ContractVersion,
            pdf.RendererVersion,
            stored.Sha256,
            stored.Length,
            recorded.CommittedAt,
            html.Html!.ContentSha256,
            FromPosting: !isRequest,
            TimeZone: timeZone);
        var result = await _kernel.ExecuteAsync(context, command, cancellationToken).ConfigureAwait(false);
        TransientResultException.ThrowIfTransient(result);
        if (result.Duplicate || IsAlreadyDone(result))
        {
            return new RenderOutcome(RenderOutcomeKind.AlreadyRendered, documentType, documentNo);
        }

        if (!result.Committed || !result.Succeeded)
        {
            throw new InvalidOperationException(
                $"Recording the PDF of {documentType} {documentNo} was refused: {string.Join("; ", result.Errors.Select(e => $"{e.Code} {e.Message}"))}");
        }

        return new RenderOutcome(
            RenderOutcomeKind.Rendered, documentType, documentNo, Rendered: result.Events.Select(e => e.Event).OfType<DocumentRendered>().Single());
    }

    /// <summary>Renders a posted document now with <c>render.is_draft</c> set, without storing anything or running a command.</summary>
    /// <param name="company">The company.</param>
    /// <param name="documentType">The document type.</param>
    /// <param name="documentNo">The document number; unknown gives <c>document.unknown-document</c>.</param>
    /// <param name="request">Format, template, language and render time.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    public async Task<PreviewResult> PreviewAsync(CompanyId company, string documentType, string documentNo, PreviewRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!DocumentTypes.All.Contains(documentType, StringComparer.Ordinal))
        {
            return Failed(new TypedError(DocumentErrors.TemplateUnknownDocumentType, $"'{documentType}' is not a document type.", "documentType", "document-type"));
        }

        if (request.Language is not null && !DocumentLanguages.Supported.Contains(request.Language, StringComparer.Ordinal))
        {
            return Failed(new TypedError(DocumentErrors.TemplateLanguageUnsupported, $"Language '{request.Language}' is not supported.", "language", "supported-language"));
        }

        var prepared = await PrepareAsync(company, documentType, documentNo, request.Language, request.TemplateCode, request.IncludeLogo, cancellationToken).ConfigureAwait(false);
        if (prepared.Errors.Count > 0 || prepared.Model is null)
        {
            return new PreviewResult(null, null, prepared.Template?.Template, prepared.Errors);
        }

        if (prepared.Template is null)
        {
            return Failed(new TypedError(DocumentErrors.TemplateNotFound, $"No template exists for {documentType}.", null, "template-exists"));
        }

        var selected = prepared.Template;
        // Without a render time the preview shows the stored version as it was rendered (its time and zone, Z41); a render
        // time asks what a render at that time would print now, in the company's current zone (Z38).
        var settings = request.RenderTime is { } at
            ? new RenderSettings(selected.Template.Language, at, IsDraft: true, selected.Template, prepared.TimeZone)
            : new RenderSettings(selected.Template.Language, prepared.RenderTime, IsDraft: true, selected.Template, prepared.RenderTimeZone);
        var html = DocumentTemplateEngine.Render(selected.Content, prepared.Model, settings);
        if (!html.Succeeded)
        {
            return new PreviewResult(null, null, selected.Template, html.Errors);
        }

        if (request.Format == PreviewFormat.Html)
        {
            return new PreviewResult(Encoding.UTF8.GetBytes(html.Html!.Html), "text/html; charset=utf-8", selected.Template, []);
        }

        if (_pdf is null)
        {
            return new PreviewResult(null, null, selected.Template, [RendererUnavailable("no PDF renderer is configured.")]);
        }

        try
        {
            var pdf = await _pdf.RenderAsync(html.Html!, cancellationToken).ConfigureAwait(false);
            return new PreviewResult(pdf.Content, DocumentHandlers.PdfMediaType, selected.Template, []);
        }
        catch (PdfRendererUnavailableException e)
        {
            return new PreviewResult(null, null, selected.Template, [RendererUnavailable(e.Message)]);
        }
    }

    private static TypedError RendererUnavailable(string message) =>
        new(DocumentErrors.RendererUnavailable, "The PDF renderer is not available: " + message, "format", "renderer-available");

    private static PreviewResult Failed(TypedError error) => new(null, null, null, [error]);

    /// <summary>The document a triggering event concerns, or null when the event does not concern rendering.</summary>
    private static (CompanyId Company, string Type, string No, bool IsRequest)? Trigger(RecordedEvent recorded)
    {
        if (DocumentStreams.CompanyOf(recorded.Stream.Key) is not { } company)
        {
            return null;
        }

        return recorded.Event switch
        {
            SalesInvoicePosted invoice when recorded.Stream.Category == SalesStreams.InvoiceCategory => (company, DocumentTypes.SalesInvoice, invoice.No, false),
            // A standalone credit memo is not issued yet (docs/specs/standalone-credit-memos.md SCM45, open question 8).
            SalesCreditMemoPosted memo when recorded.Stream.Category == SalesStreams.CreditMemoCategory && memo.InvoiceNo is not null => (company, DocumentTypes.SalesCreditMemo, memo.No, false),
            DocumentRenderRequested request when recorded.Stream.Category == DocumentStreams.DocumentCategory => (company, request.DocumentType, request.DocumentNo, true),
            _ => null,
        };
    }

    /// <summary>
    /// Gives up on an event whose render kept failing (see <see cref="RenderRetries"/>): records the failure with
    /// <c>renderer.rejected</c> (the renderer refused or timed out) or <c>document.render-error</c> (anything else),
    /// so the document shows the error and the subscriber moves on. "Render again" makes a new attempt.
    /// </summary>
    /// <param name="recorded">The triggering event.</param>
    /// <param name="reason">The last failure.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    public async Task<RenderOutcome> GiveUpAsync(RecordedEvent recorded, Exception reason, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(recorded);
        ArgumentNullException.ThrowIfNull(reason);
        if (Trigger(recorded) is not var (company, documentType, documentNo, isRequest))
        {
            return new RenderOutcome(RenderOutcomeKind.Ignored);
        }

        var error = reason is PdfRendererUnavailableException
            ? new TypedError(DocumentErrors.RendererRejected, "The PDF renderer did not make the PDF: " + reason.Message, null, "renderer-accepts")
            : new TypedError(DocumentErrors.RenderError, "The document could not be rendered: " + reason.Message, null, "render-completes");
        if (reason is not PdfRendererUnavailableException)
        {
            await AskAsync(cancellationToken).ConfigureAwait(false);
        }

        return await RecordFailureAsync(Context(company, recorded), recorded, documentType, documentNo, null, error, !isRequest, cancellationToken).ConfigureAwait(false);
    }

    private Task AskAsync(CancellationToken cancellationToken) => BeforeStep?.Invoke(cancellationToken) ?? Task.CompletedTask;

    private async Task<RenderOutcome> RecordFailureAsync(
        CommandContext context, RecordedEvent recorded, string documentType, string documentNo, TemplateRef? template, TypedError error, bool fromPosting, CancellationToken cancellationToken)
    {
        // The message can hold what the renderer answered. A NUL in it would be refused by the database each time.
        var command = new RecordDocumentRenderFailure(
            FailureCommandId(recorded), documentType, documentNo, template, error.Code, ProvenanceText.WithoutNul(error.Message), error.Field, error.Rule, fromPosting);
        var result = await _kernel.ExecuteAsync(context, command, cancellationToken).ConfigureAwait(false);
        TransientResultException.ThrowIfTransient(result);
        if (!result.Duplicate && IsAlreadyDone(result))
        {
            return new RenderOutcome(RenderOutcomeKind.AlreadyRendered, documentType, documentNo);
        }

        if (!result.Succeeded)
        {
            throw new InvalidOperationException(
                $"Recording the render failure of {documentType} {documentNo} was refused: {string.Join("; ", result.Errors.Select(e => $"{e.Code} {e.Message}"))}");
        }

        var failed = result.Events.Select(e => e.Event).OfType<DocumentRenderFailed>().FirstOrDefault()
            ?? new DocumentRenderFailed(documentType, documentNo, template, error.Code, error.Message, error.Field, error.Rule);
        return new RenderOutcome(RenderOutcomeKind.Failed, documentType, documentNo, Failure: failed);
    }

    /// <summary>True when a record command was refused because the work is already done (by this or another worker).</summary>
    private static bool IsAlreadyDone(ExecutionResult result) =>
        !result.Succeeded && result.Errors.Any(e => e.Code is DocumentErrors.AlreadyRendered or KernelErrorCodes.CommandIdReused);

    private CommandContext Context(CompanyId company, RecordedEvent recorded) => new(
        _tenant,
        company,
        Actor,
        Provenance: new Provenance(
            $"Render the PDF after {recorded.ContractName}",
            [new SourceReference("event", string.Create(CultureInfo.InvariantCulture, $"{recorded.Stream}@{recorded.Version}"))]) { Vouched = true });

    /// <summary>What a render needs, read from committed state. The model is null (with an error) when the document is not posted.</summary>
    /// <param name="Model">The model, or null.</param>
    /// <param name="Template">The selected template, or null when none exists.</param>
    /// <param name="RenderTime">
    /// The default render time of a preview: version 1's, else the start of the document date in the company's zone
    /// (<see cref="StartOf"/>), so its date filter prints the document's date (spec company-time-zone Z37).
    /// </param>
    /// <param name="Errors">Errors (unknown document, unknown template, a logo that cannot be read).</param>
    /// <param name="TimeZone">The company's IANA time zone now (<see cref="CompanyState.TimeZone"/>), or null: a new render's zone.</param>
    /// <param name="RenderTimeZone">
    /// The zone of <paramref name="RenderTime"/>: the zone version 1 recorded, so a later zone change does not change what
    /// a stored version prints (Z41; <c>UTC</c> for a version recorded before #316), else the company's zone now.
    /// </param>
    private sealed record Prepared(
        IDocumentModel? Model, SelectedTemplate? Template, DateTimeOffset RenderTime, IReadOnlyList<TypedError> Errors, string? TimeZone = null, string? RenderTimeZone = null);

    private async Task<Prepared> PrepareAsync(CompanyId company, string documentType, string documentNo, string? language, string? templateCode, bool includeLogo, CancellationToken cancellationToken)
    {
        var companyState = await GetAsync<CompanyState>(FinanceStreams.Company(company), cancellationToken).ConfigureAwait(false);
        var profile = await GetAsync<CompanyDocumentProfile>(DocumentStreams.CompanyProfile(company), cancellationToken).ConfigureAwait(false);
        var (model, customerId, logoError) = companyState is null || string.IsNullOrWhiteSpace(documentNo)
            ? (null, Guid.Empty, null)
            : await ModelAsync(company, companyState, documentType, documentNo, includeLogo, cancellationToken).ConfigureAwait(false);
        if (model is null)
        {
            return new Prepared(null, null, default, [new TypedError(DocumentErrors.UnknownDocument, $"No {documentType} numbered '{documentNo}' is posted.", "documentNo", "document-posted")]);
        }

        var rendered = await GetAsync<DocumentRenderState>(DocumentStreams.Document(company, documentType, documentNo), cancellationToken).ConfigureAwait(false);
        var stored = rendered is { Versions.Count: > 0 } ? rendered.Versions[0] : null;
        var zone = companyState?.TimeZone;
        var renderTimeZone = stored is null ? zone : stored.TimeZone ?? CompanyTime.FallbackTimeZone;
        var renderTime = stored?.RenderedAt ?? StartOf(DocumentDateOf(model), zone);
        IReadOnlyList<TypedError> errors = logoError is null ? [] : [logoError];
        if (templateCode is not null)
        {
            var template = await GetAsync<DocumentTemplateState>(DocumentStreams.Template(company, templateCode), cancellationToken).ConfigureAwait(false);
            if (template is null)
            {
                return new Prepared(model, null, renderTime, [new TypedError(DocumentErrors.TemplateNotFound, $"No template has the code '{templateCode}'.", "templateCode", "template-exists")], zone, renderTimeZone);
            }

            if (template.DocumentType != documentType)
            {
                return new Prepared(model, null, renderTime, [new TypedError(DocumentErrors.TemplateWrongDocumentType, $"Template {templateCode} is for {template.DocumentType}.", "templateCode", "same-document-type")], zone, renderTimeZone);
            }

            var current = new TemplateRef(TemplateSource.Company, template.Code, template.Version, template.Language);
            return new Prepared(model, new SelectedTemplate(current, template.Content, template.ContractVersion), renderTime, errors, zone, renderTimeZone);
        }

        var party = await GetAsync<PartyTemplateState>(DocumentStreams.PartyTemplate(company, customerId, documentType), cancellationToken).ConfigureAwait(false);
        if (language is not null)
        {
            // A preview in another language selects for that language, as if the customer had it.
            party = new PartyTemplateState(customerId, documentType, language, null, null, null, null, 0);
        }

        var selections = new Dictionary<string, TemplateSelectionState>(StringComparer.Ordinal);
        foreach (var candidate in DocumentLanguages.Supported)
        {
            if (await GetAsync<TemplateSelectionState>(DocumentStreams.TemplateSelection(company, documentType, candidate), cancellationToken).ConfigureAwait(false) is { } selection)
            {
                selections[candidate] = selection;
            }
        }

        var selected = TemplateSelector.Select(documentType, companyState!.Country, profile, party, selections, _systemTemplates);
        return new Prepared(model, selected, renderTime, errors, zone, renderTimeZone);
    }

    private async Task<(IDocumentModel? Model, Guid CustomerId, TypedError? LogoError)> ModelAsync(
        CompanyId company, CompanyState companyState, string documentType, string documentNo, bool includeLogo, CancellationToken cancellationToken)
    {
        if (documentType == DocumentTypes.SalesInvoice
            && await GetAsync<SalesInvoiceState>(SalesStreams.Invoice(company, documentNo), cancellationToken).ConfigureAwait(false) is { } invoice)
        {
            var reference = await PaymentReferenceAsync(company, documentNo, cancellationToken).ConfigureAwait(false);
            var decimals = await CurrencyDecimalsAsync(company, companyState, invoice.Invoice.Currency, cancellationToken).ConfigureAwait(false);
            if (await IssuedAsync(company, documentType, documentNo, cancellationToken).ConfigureAwait(false) is { } issued)
            {
                var (logo, logoError) = await LogoAsync(company, issued, includeLogo, cancellationToken).ConfigureAwait(false);
                return (SalesDocumentModels.Invoice(invoice.Invoice, issued, companyState, reference, decimals, logo), invoice.Invoice.CustomerId, logoError);
            }

            var taxes = await TaxCategoriesAsync(company, invoice.Invoice.TaxLines, cancellationToken).ConfigureAwait(false);
            var (seller, sellerData) = await CurrentSellerAsync(company, companyState, cancellationToken).ConfigureAwait(false);
            return (SalesDocumentModels.Invoice(invoice.Invoice, seller, sellerData, reference, taxes, decimals), invoice.Invoice.CustomerId, null);
        }

        if (documentType == DocumentTypes.SalesCreditMemo
            && await GetAsync<SalesCreditMemoState>(SalesStreams.CreditMemo(company, documentNo), cancellationToken).ConfigureAwait(false) is { } memo)
        {
            var credited = memo.CreditMemo.InvoiceNo is { } invoiceNo
                ? await GetAsync<SalesInvoiceState>(SalesStreams.Invoice(company, invoiceNo), cancellationToken).ConfigureAwait(false)
                : null;
            var decimals = await CurrencyDecimalsAsync(company, companyState, memo.CreditMemo.Currency, cancellationToken).ConfigureAwait(false);
            if (await IssuedAsync(company, documentType, documentNo, cancellationToken).ConfigureAwait(false) is { } issued)
            {
                var (logo, logoError) = await LogoAsync(company, issued, includeLogo, cancellationToken).ConfigureAwait(false);
                return (SalesDocumentModels.CreditMemo(memo.CreditMemo, credited?.Invoice, issued, companyState, decimals, logo), memo.CreditMemo.CustomerId, logoError);
            }

            var taxes = await TaxCategoriesAsync(company, memo.CreditMemo.TaxLines, cancellationToken).ConfigureAwait(false);
            var (seller, sellerData) = await CurrentSellerAsync(company, companyState, cancellationToken).ConfigureAwait(false);
            return (SalesDocumentModels.CreditMemo(memo.CreditMemo, credited?.Invoice, seller, sellerData, taxes, decimals), memo.CreditMemo.CustomerId, null);
        }

        return (null, Guid.Empty, null);
    }

    /// <summary>
    /// The logo the document was issued with, as the <c>data:</c> URI the template prints; null when it was issued without
    /// one or the caller leaves it out. Bytes that are missing or damaged are an error, so a document never quietly loses its
    /// logo (spec invoice-logo-and-address B9); any other failure of the store goes up and the event is tried again.
    /// </summary>
    private async Task<(string? DataUri, TypedError? Error)> LogoAsync(CompanyId company, DocumentIssued issued, bool include, CancellationToken cancellationToken)
    {
        if (issued.Logo is not { } logo || !include)
        {
            return (null, null);
        }

        byte[]? bytes;
        try
        {
            bytes = await _content.ReadAsync(_tenant, company, logo.Sha256, cancellationToken).ConfigureAwait(false);
        }
        catch (ContentIntegrityException)
        {
            bytes = null;
        }

        return bytes is null
            ? (null, new TypedError(DocumentErrors.LogoUnavailable, "The logo this document was issued with is missing from the content store or damaged there.", null, "logo-readable"))
            : (CompanyLogoImages.DataUri(logo.MediaType, bytes), null);
    }

    /// <summary>
    /// The seller as it is now, for a document posted before issue snapshots existed (documents-as-posted decision 7 as
    /// amended by seller-master-data open question 7 and review decision 14): the finance seller read
    /// (<see cref="CompanySellers.Read"/>) over committed state, so bank accounts missing or blocked by now are left out
    /// and the printed bank name and BIC are the bank account's; without details the company's name and registration
    /// number only. The legacy seller fields of the document profile are not read. A kernel without committed reads
    /// (<see cref="ICommittedReads"/>) gets the details' IBANs unresolved.
    /// </summary>
    private async Task<(CompanyState Company, CompanyDocumentProfile? Seller)> CurrentSellerAsync(CompanyId company, CompanyState companyState, CancellationToken cancellationToken)
    {
        if ((_kernel as ICommittedReads ?? _state as ICommittedReads) is { } committed)
        {
            var context = new CommandContext(_tenant, company, Actor);
            var read = await committed.ReadCommittedAsync(context, reads => CompanySellers.Read(reads, company), cancellationToken).ConfigureAwait(false);
            if (read is not { DetailsVersion: not null })
            {
                return (companyState, null);
            }

            // The model's seller overload takes the company (name, registration number) and a profile-shaped record of the
            // printed fields; the language member is not printed.
            return (
                companyState with { Name = read.Name, RegistrationNo = read.RegistrationNumber },
                new CompanyDocumentProfile(
                    string.Empty,
                    read.AddressLine,
                    read.VatNumber,
                    read.Email,
                    read.Phone,
                    read.Website,
                    [.. read.BankAccounts.Select(a => new CompanyBankAccount(a.Iban, a.Name, a.Bic))],
                    read.DetailsVersion.Value));
        }

        if (await GetAsync<CompanyDetails>(FinanceStreams.CompanyDetails(company), cancellationToken).ConfigureAwait(false) is not { } details)
        {
            return (companyState, null);
        }

        var seller = new CompanyDocumentProfile(
            string.Empty,
            details.Address is null ? null : CompanySellers.AddressLine(details.Address),
            details.VatNumber,
            details.Email,
            details.Phone,
            details.Website,
            [.. details.BankAccounts.Select(iban => new CompanyBankAccount(iban))],
            details.Version);
        return (companyState with { Name = details.LegalName, RegistrationNo = details.RegistrationNumber }, seller);
    }

    /// <summary>
    /// The document's issue snapshot (the seller and tax texts as of posting, #262); null for a document posted before
    /// snapshots existed, which renders with the seller and categories as they are now (spec Decision 7).
    /// </summary>
    private Task<DocumentIssued?> IssuedAsync(CompanyId company, string documentType, string documentNo, CancellationToken cancellationToken) =>
        GetAsync<DocumentIssued>(DocumentStreams.Issued(company, documentType, documentNo), cancellationToken);

    /// <summary>The precision of a document's currency: the base currency's, or the currency record's (2 when it has none).</summary>
    private async Task<int> CurrencyDecimalsAsync(CompanyId company, CompanyState companyState, string currency, CancellationToken cancellationToken) =>
        string.Equals(currency, companyState.BaseCurrency, StringComparison.Ordinal)
            ? companyState.BaseCurrencyDecimals
            : (await GetAsync<CurrencyState>(FinanceStreams.Currency(company, currency), cancellationToken).ConfigureAwait(false))?.Decimals ?? 2;

    /// <summary>
    /// The first instant of <paramref name="date"/> in <paramref name="timeZone"/> (midnight, or the first valid hour
    /// after a gap at midnight); midnight UTC when the zone is null, blank or unknown (<see cref="CompanyTime.Find"/>).
    /// Its date in that zone is always <paramref name="date"/>.
    /// </summary>
    internal static DateTimeOffset StartOf(DateOnly date, string? timeZone)
    {
        var local = date.ToDateTime(TimeOnly.MinValue);
        if (CompanyTime.Find(timeZone) is not { } zone)
        {
            return new DateTimeOffset(local, TimeSpan.Zero);
        }

        while (zone.IsInvalidTime(local))
        {
            local = local.AddMinutes(15);
        }

        return new DateTimeOffset(local, zone.GetUtcOffset(local));
    }

    private static DateOnly DocumentDateOf(IDocumentModel model) => model switch
    {
        SalesInvoiceDocument invoice => invoice.DocumentDate,
        SalesCreditMemoDocument memo => memo.DocumentDate,
        _ => DateOnly.MinValue,
    };

    private async Task<Dictionary<string, TaxCategoryState>> TaxCategoriesAsync(CompanyId company, IEnumerable<PostedTaxLine> taxLines, CancellationToken cancellationToken)
    {
        var categories = new Dictionary<string, TaxCategoryState>(StringComparer.Ordinal);
        foreach (var code in taxLines.Select(t => t.Category).Distinct(StringComparer.Ordinal))
        {
            if (await GetAsync<TaxCategoryState>(FinanceStreams.TaxCategory(company, code), cancellationToken).ConfigureAwait(false) is { } category)
            {
                categories[code] = category;
            }
        }

        return categories;
    }

    /// <summary>The payment reference issued on the invoice's open item; null without one or without the payments module.</summary>
    private async Task<string?> PaymentReferenceAsync(CompanyId company, string documentNo, CancellationToken cancellationToken)
    {
        try
        {
            return (await GetAsync<OpenItemState>(PaymentStreams.OpenItem(company, documentNo), cancellationToken).ConfigureAwait(false))?.Item.PaymentReference;
        }
        catch (InvalidOperationException)
        {
            return null; // the payments module is not installed, so the kernel does not know its category
        }
    }

    private async Task<TState?> GetAsync<TState>(StreamId stream, CancellationToken cancellationToken)
        where TState : class =>
        (await _state.GetStateAsync(_tenant, stream, cancellationToken).ConfigureAwait(false))?.State as TState;

    /// <summary>
    /// A GUID (version 8, RFC 9562 variant) from the first 16 bytes of the SHA-256 of the trigger's stream, version and
    /// purpose. Unique across tenants and companies: the trigger's stream key starts with its company id, a GUID no
    /// other company has, and a stream's versions are unique (so one id per event and purpose, never two).
    /// </summary>
    private static Guid Derive(RecordedEvent trigger, string purpose)
    {
        ArgumentNullException.ThrowIfNull(trigger);
        var name = string.Create(CultureInfo.InvariantCulture, $"documents.render\n{trigger.Stream}\n{trigger.Version}\n{purpose}");
        Span<byte> bytes = stackalloc byte[16];
        SHA256.HashData(Encoding.UTF8.GetBytes(name)).AsSpan(0, 16).CopyTo(bytes);
        bytes[7] = (byte)((bytes[7] & 0x0F) | 0x80);
        bytes[8] = (byte)((bytes[8] & 0x3F) | 0x80);
        return new Guid(bytes);
    }
}
