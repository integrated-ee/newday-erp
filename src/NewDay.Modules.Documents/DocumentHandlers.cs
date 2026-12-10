using System.Globalization;
using System.Text.RegularExpressions;
using NewDay.Kernel;
using NewDay.Modules.Sales;

namespace NewDay.Modules.Documents;

/// <summary>The documents module's command handlers (spec D1–D8, D22–D31). Pure: state in, a decision out.</summary>
internal static partial class DocumentHandlers
{
    /// <summary>The largest attachment: 50 MiB.</summary>
    internal const long MaxAttachmentLength = 52_428_800;

    // --- templates (D1–D7) ---------------------------------------------------------------------

    public static Decision DefineTemplate(DefineDocumentTemplate command, IReadContext reads)
    {
        var errors = new List<TypedError>();
        if (command.Code is null || !CodePattern().IsMatch(command.Code))
        {
            errors.Add(new TypedError(DocumentErrors.TemplateCodeInvalid, "A template code is 1 to 64 lowercase letters, digits, '-' and '.', starting with a letter or digit.", "code", "template-code"));
        }

        var knownType = DocumentTypes.All.Contains(command.DocumentType, StringComparer.Ordinal);
        if (!knownType)
        {
            errors.Add(UnknownType(command.DocumentType, "documentType"));
        }

        if (!DocumentLanguages.Supported.Contains(command.Language, StringComparer.Ordinal))
        {
            errors.Add(new TypedError(DocumentErrors.TemplateLanguageUnsupported, $"Language '{command.Language}' is not supported; use one of {string.Join(", ", DocumentLanguages.Supported)}.", "language", "supported-language"));
        }

        if (string.IsNullOrWhiteSpace(command.Name))
        {
            errors.Add(new TypedError(DocumentErrors.TemplateNameRequired, "A template needs a name.", "name", "required"));
        }

        if (string.IsNullOrWhiteSpace(command.Body))
        {
            errors.Add(new TypedError(DocumentErrors.TemplateBodyRequired, "A template needs a body.", "body", "required"));
        }

        if (command.ContractVersion != DocumentContract.Version)
        {
            errors.Add(new TypedError(DocumentErrors.TemplateContractVersionUnsupported, $"This release renders data contract {DocumentContract.Version}, not '{command.ContractVersion}'.", "contractVersion", "supported-contract-version"));
        }

        var content = new TemplateContent(command.Body ?? "", command.Header, command.Footer, command.Css);
        if (knownType && !string.IsNullOrWhiteSpace(command.Body))
        {
            errors.AddRange(DocumentTemplateEngine.Check(command.DocumentType, content));
        }

        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        var stream = DocumentStreams.Template(reads.Context.Company, command.Code!);
        var current = reads.Get<DocumentTemplateState>(stream);
        if (current is not null
            && current.DocumentType == command.DocumentType
            && current.Language == command.Language
            && current.Name == command.Name
            && current.Content == content
            && current.ContractVersion == command.ContractVersion)
        {
            return Decision.None;
        }

        return Decision.Save(stream, new DocumentTemplateState(
            command.Code!, command.DocumentType, command.Language, command.Name, content, command.ContractVersion, (current?.Version ?? 0) + 1));
    }

    public static Decision ActivateVersion(ActivateTemplateVersion command, IReadContext reads)
    {
        var company = reads.Context.Company;
        var stream = DocumentStreams.Template(company, command.Code ?? "-");
        var current = string.IsNullOrEmpty(command.Code) ? null : reads.Get<DocumentTemplateState>(stream);
        if (current is null)
        {
            return Decision.Refuse(TemplateNotFound(command.Code, "code"));
        }

        var version = command.Version >= 1 && command.Version <= current.Version ? reads.GetVersion<DocumentTemplateState>(stream, command.Version) : null;
        if (version is null)
        {
            return Decision.Refuse(VersionNotFound(command.Code!, command.Version, "version"));
        }

        var selectionStream = DocumentStreams.TemplateSelection(company, version.DocumentType, version.Language);
        var selection = reads.Get<TemplateSelectionState>(selectionStream);
        return Decision.Save(selectionStream, new TemplateSelectionState(
            version.DocumentType, version.Language, version.Code, version.Version, version.Content, version.ContractVersion, (selection?.Version ?? 0) + 1));
    }

    public static Decision SetForParty(SetTemplateForParty command, IReadContext reads)
    {
        var company = reads.Context.Company;
        var errors = new List<TypedError>();
        if (reads.Get<CustomerState>(SalesStreams.Customer(company, command.CustomerId)) is null)
        {
            errors.Add(new TypedError(DocumentErrors.UnknownCustomer, $"Customer {command.CustomerId:D} does not exist.", "customerId", "customer-exists"));
        }

        if (!DocumentTypes.All.Contains(command.DocumentType, StringComparer.Ordinal))
        {
            errors.Add(UnknownType(command.DocumentType, "documentType"));
        }

        if (command.Language is not null && !DocumentLanguages.Supported.Contains(command.Language, StringComparer.Ordinal))
        {
            errors.Add(new TypedError(DocumentErrors.TemplateLanguageUnsupported, $"Language '{command.Language}' is not supported; use one of {string.Join(", ", DocumentLanguages.Supported)}.", "language", "supported-language"));
        }

        DocumentTemplateState? pinned = null;
        if (command.TemplateCode is not null)
        {
            var stream = DocumentStreams.Template(company, command.TemplateCode);
            var current = command.TemplateCode.Length == 0 ? null : reads.Get<DocumentTemplateState>(stream);
            if (current is null)
            {
                errors.Add(TemplateNotFound(command.TemplateCode, "templateCode"));
            }
            else if (current.DocumentType != command.DocumentType)
            {
                errors.Add(new TypedError(
                    DocumentErrors.TemplateWrongDocumentType,
                    $"Template {command.TemplateCode} is for {current.DocumentType}, not {command.DocumentType}.",
                    "templateCode",
                    "same-document-type"));
            }
            else
            {
                var version = command.TemplateVersion ?? current.Version;
                pinned = version >= 1 && version <= current.Version ? reads.GetVersion<DocumentTemplateState>(stream, version) : null;
                if (pinned is null)
                {
                    errors.Add(VersionNotFound(command.TemplateCode, version, "templateVersion"));
                }
            }
        }

        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        var record = DocumentStreams.PartyTemplate(company, command.CustomerId, command.DocumentType);
        var previous = reads.Get<PartyTemplateState>(record);
        return Decision.Save(record, new PartyTemplateState(
            command.CustomerId,
            command.DocumentType,
            command.Language,
            pinned?.Code,
            pinned?.Version,
            pinned?.Content,
            pinned?.ContractVersion,
            (previous?.Version ?? 0) + 1));
    }

    // --- company profile (D8) ------------------------------------------------------------------

    /// <summary>
    /// Saves the default language and keeps the legacy seller members of the previous version unchanged (spec
    /// seller-master-data SM23, decision 7).
    /// </summary>
    public static Decision SetProfile(SetCompanyDocumentProfile command, IReadContext reads)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(reads);
        if (!DocumentLanguages.Supported.Contains(command.DefaultLanguage, StringComparer.Ordinal))
        {
            return Decision.Refuse(new TypedError(
                DocumentErrors.ProfileLanguageUnsupported,
                $"Language '{command.DefaultLanguage}' is not supported; use one of {string.Join(", ", DocumentLanguages.Supported)}.",
                "defaultLanguage",
                "supported-language"));
        }

        // The legacy members stay so commands stored before #282 read; a value is refused (spec SM23a).
        var moved = new (string Field, bool Given)[]
        {
            ("address", command.Address is not null),
            ("vatNumber", command.VatNumber is not null),
            ("email", command.Email is not null),
            ("phone", command.Phone is not null),
            ("website", command.Website is not null),
            ("bankAccounts", command.BankAccounts is not null),
        };
        if (moved.Where(m => m.Given).Select(m => new TypedError(
            DocumentErrors.ProfileSellerMoved,
            $"{m.Field} is part of the company details now, not of the document profile.",
            m.Field,
            "seller-in-company-details",
            new SuggestedCommand("company.set-details", "Set it in the company details."))).ToArray() is { Length: > 0 } errors)
        {
            return Decision.Refuse(errors);
        }

        var record = DocumentStreams.CompanyProfile(reads.Context.Company);
        var previous = reads.Get<CompanyDocumentProfile>(record);
        var next = previous is null
            ? new CompanyDocumentProfile(command.DefaultLanguage, null, null, null, null, null, [], 1)
            : previous with { DefaultLanguage = command.DefaultLanguage, Version = previous.Version + 1 };
        return Decision.Save(record, next);
    }

    // --- rendering (D22–D27) -------------------------------------------------------------------

    public static Decision RequestRender(RequestDocumentRender command, IReadContext reads)
    {
        if (Posted(reads, command.DocumentType, command.DocumentNo) is { } missing)
        {
            return Decision.Refuse(missing);
        }

        // A standalone credit memo is posted but never issued from New Day (docs/specs/standalone-credit-memos.md SCM45,
        // open question 8): no render on request either.
        if (command.DocumentType == DocumentTypes.SalesCreditMemo
            && reads.Get<SalesCreditMemoState>(SalesStreams.CreditMemo(reads.Context.Company, command.DocumentNo)) is { CreditMemo.InvoiceNo: null })
        {
            return Decision.Refuse(new TypedError(
                DocumentErrors.CreditMemoNotIssued,
                $"{command.DocumentNo} credits an invoice that is not in New Day, so it is not issued from New Day and gets no PDF.",
                "documentNo",
                "standalone-credit-memo-not-issued"));
        }

        var stream = DocumentStreams.Document(reads.Context.Company, command.DocumentType, command.DocumentNo);
        var state = reads.Get<DocumentRenderState>(stream);
        if (state?.PendingRequest is not null)
        {
            return Decision.Refuse(new TypedError(
                DocumentErrors.RenderPending,
                $"A render of {command.DocumentNo} was already requested and the render worker has not made it yet.",
                "documentNo",
                "one-pending-request"));
        }

        var reason = string.IsNullOrWhiteSpace(command.Reason) ? null : command.Reason.Trim();
        if (state is { Versions.Count: > 0 } && reason is null)
        {
            return Decision.Refuse(new TypedError(
                DocumentErrors.ReasonRequired,
                $"{command.DocumentNo} already has a PDF; say why a new version is made.",
                "reason",
                "reason-for-new-version"));
        }

        return Decision.Emit(stream, new DocumentRenderRequested(command.DocumentType, command.DocumentNo, reason));
    }

    public static Decision RecordRendering(RecordDocumentRendering command, IReadContext reads)
    {
        if (Posted(reads, command.DocumentType, command.DocumentNo) is { } missing)
        {
            return Decision.Refuse(missing);
        }

        var errors = new List<TypedError>();
        if (!ContentStore.IsSha256(command.Sha256))
        {
            errors.Add(new TypedError(DocumentErrors.AttachmentSha256Invalid, "The PDF's hash must be 64 lowercase hex characters.", "sha256", "sha256-hex"));
        }

        if (command.Length is < 1 or > MaxAttachmentLength)
        {
            errors.Add(new TypedError(DocumentErrors.AttachmentLengthInvalid, "The PDF's length must be 1 byte to 50 MiB.", "length", "attachment-length"));
        }

        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        var company = reads.Context.Company;
        var stream = DocumentStreams.Document(company, command.DocumentType, command.DocumentNo);
        var state = reads.Get<DocumentRenderState>(stream);
        if (AlreadyRendered(state, command.DocumentNo, command.FromPosting) is { } already)
        {
            return Decision.Refuse(already);
        }

        // A posting's render is version 1 and leaves a pending request for its own render; a request's render serves it.
        var servesRequest = !command.FromPosting;
        var version = (state?.Versions.Count ?? 0) + 1;
        var fileName = FileNameOf(command.DocumentNo, version);
        var record = RecordOf(company, command.DocumentType, command.DocumentNo);
        var attachmentsStream = DocumentStreams.Attachments(company, record);
        var existing = reads.Get<RecordAttachmentsState>(attachmentsStream)?.Attachments
            .FirstOrDefault(a => a.Source == AttachmentSource.Rendered && a.Sha256 == command.Sha256);
        var rendered = new DocumentRendered(
            command.DocumentType,
            command.DocumentNo,
            existing?.AttachmentId ?? command.CommandId,
            command.Template,
            command.ContractVersion,
            command.RendererVersion,
            command.Sha256,
            command.Length,
            PdfMediaType,
            fileName,
            command.RenderedAt,
            version,
            command.HtmlSha256,
            servesRequest ? state?.PendingRequest?.Reason : null,
            LeftRequestPending: !servesRequest && state?.PendingRequest is not null,
            TimeZone: string.IsNullOrWhiteSpace(command.TimeZone) ? null : command.TimeZone);
        var decision = Decision.Emit(stream, rendered);
        return existing is not null
            ? decision
            : decision.AndEmit(attachmentsStream, new AttachmentAdded(
                command.CommandId, record, command.Sha256, command.Length, fileName, PdfMediaType, AttachmentSource.Rendered, RetentionClasses.SourceDocument, reads.Context.Actor.Id));
    }

    public static Decision RecordFailure(RecordDocumentRenderFailure command, IReadContext reads)
    {
        if (Posted(reads, command.DocumentType, command.DocumentNo) is { } missing)
        {
            return Decision.Refuse(missing);
        }

        var stream = DocumentStreams.Document(reads.Context.Company, command.DocumentType, command.DocumentNo);
        var state = reads.Get<DocumentRenderState>(stream);
        if (AlreadyRendered(state, command.DocumentNo, command.FromPosting) is { } already)
        {
            return Decision.Refuse(already);
        }

        return Decision.Emit(stream, new DocumentRenderFailed(
            command.DocumentType,
            command.DocumentNo,
            command.Template,
            command.Code,
            command.Message,
            command.Field,
            command.Rule,
            LeftRequestPending: command.FromPosting && state?.PendingRequest is not null));
    }

    /// <summary>The media type of rendered documents.</summary>
    internal const string PdfMediaType = "application/pdf";

    /// <summary>The file name of a version: the number with characters unsafe in file names replaced by '-', then " (n)" from version 2, then ".pdf".</summary>
    /// <param name="documentNo">The document number.</param>
    /// <param name="version">The version.</param>
    internal static string FileNameOf(string documentNo, int version)
    {
        var safe = new string([.. documentNo.Select(c => c is '/' or '\\' or ':' or '*' or '?' or '"' or '<' or '>' or '|' || char.IsControl(c) ? '-' : c)]).Trim();
        if (safe.Length == 0 || safe.All(c => c == '.'))
        {
            safe = "document";
        }

        return version <= 1 ? safe + ".pdf" : string.Create(CultureInfo.InvariantCulture, $"{safe} ({version}).pdf");
    }

    /// <summary>The record stream (as text) of a posted document, which its attachments name.</summary>
    /// <param name="company">The company.</param>
    /// <param name="documentType">The document type.</param>
    /// <param name="documentNo">The number.</param>
    internal static string RecordOf(CompanyId company, string documentType, string documentNo) => documentType switch
    {
        DocumentTypes.SalesCreditMemo => SalesStreams.CreditMemo(company, documentNo).ToString(),
        _ => SalesStreams.Invoice(company, documentNo).ToString(),
    };

    /// <summary>Null when the document is posted; otherwise the error (an unknown type, or no such posted number).</summary>
    private static TypedError? Posted(IReadContext reads, string documentType, string documentNo)
    {
        if (!DocumentTypes.All.Contains(documentType, StringComparer.Ordinal))
        {
            return UnknownType(documentType, "documentType");
        }

        var company = reads.Context.Company;
        var exists = !string.IsNullOrWhiteSpace(documentNo) && documentType switch
        {
            DocumentTypes.SalesInvoice => reads.Get<SalesInvoiceState>(SalesStreams.Invoice(company, documentNo)) is not null,
            DocumentTypes.SalesCreditMemo => reads.Get<SalesCreditMemoState>(SalesStreams.CreditMemo(company, documentNo)) is not null,
            _ => false,
        };
        return exists ? null : new TypedError(DocumentErrors.UnknownDocument, $"No {documentType} numbered '{documentNo}' is posted.", "documentNo", "document-posted");
    }

    /// <summary>The refusal when the document has its PDF: a posting's render once any version exists, a request's when no request is pending.</summary>
    private static TypedError? AlreadyRendered(DocumentRenderState? state, string documentNo, bool fromPosting) =>
        state is { Versions.Count: > 0 } && (fromPosting || state.PendingRequest is null)
            ? new TypedError(
                DocumentErrors.AlreadyRendered,
                $"{documentNo} already has its PDF and no new version was requested.",
                "documentNo",
                "issued-pdf-immutable",
                new SuggestedCommand("documents.request-render", "Request a new version with a reason."))
            : null;

    private static TypedError UnknownType(string? documentType, string field) =>
        new(DocumentErrors.TemplateUnknownDocumentType, $"'{documentType}' is not a document type; use one of {string.Join(", ", DocumentTypes.All)}.", field, "document-type");

    private static TypedError TemplateNotFound(string? code, string field) =>
        new(DocumentErrors.TemplateNotFound, $"No template has the code '{code}'.", field, "template-exists");

    private static TypedError VersionNotFound(string code, long version, string field) =>
        new(DocumentErrors.TemplateVersionNotFound, string.Create(CultureInfo.InvariantCulture, $"Template {code} has no version {version}."), field, "template-version-exists");

    [GeneratedRegex("^[a-z0-9][a-z0-9.-]{0,63}$", RegexOptions.CultureInvariant)]
    private static partial Regex CodePattern();
}
