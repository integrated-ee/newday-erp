using NewDay.Kernel;

namespace NewDay.Modules.Documents;

/// <summary>
/// The records and streams of the documents module. Every key starts with the company id in "D" format and a
/// colon; texts in keys (codes, numbers, record streams) are escaped with <see cref="Uri.EscapeDataString(string)"/>.
/// </summary>
public static class DocumentStreams
{
    /// <summary>Record category of company templates.</summary>
    public const string TemplateCategory = "documents.template";

    /// <summary>Record category of the company's activated template per document type and language.</summary>
    public const string TemplateSelectionCategory = "documents.template-selection";

    /// <summary>Record category of a customer's document settings per document type.</summary>
    public const string PartyTemplateCategory = "documents.party-template";

    /// <summary>Record category of the company's document profile.</summary>
    public const string CompanyProfileCategory = "documents.company-profile";

    /// <summary>Record category of the company's logo.</summary>
    public const string CompanyLogoCategory = "documents.company-logo";

    /// <summary>Stream category of a posted document's rendering.</summary>
    public const string DocumentCategory = "documents.document";

    /// <summary>Stream category of a posted document's issue snapshot (#262).</summary>
    public const string IssuedCategory = "documents.issued";

    /// <summary>Stream category of a record's attachments.</summary>
    public const string AttachmentsCategory = "documents.attachments";

    /// <summary><c>documents.template/{company}:{code}</c>.</summary>
    /// <param name="company">The company.</param>
    /// <param name="code">The template code.</param>
    public static StreamId Template(CompanyId company, string code) => StreamId.For(TemplateCategory, Key(company, code));

    /// <summary><c>documents.template-selection/{company}:{documentType}:{language}</c>.</summary>
    /// <param name="company">The company.</param>
    /// <param name="documentType">The document type.</param>
    /// <param name="language">The language.</param>
    public static StreamId TemplateSelection(CompanyId company, string documentType, string language) =>
        StreamId.For(TemplateSelectionCategory, Key(company, documentType, language));

    /// <summary><c>documents.party-template/{company}:{customer id "D"}:{documentType}</c>.</summary>
    /// <param name="company">The company.</param>
    /// <param name="customerId">The customer.</param>
    /// <param name="documentType">The document type.</param>
    public static StreamId PartyTemplate(CompanyId company, Guid customerId, string documentType) =>
        StreamId.For(PartyTemplateCategory, Key(company, customerId.ToString("D"), documentType));

    /// <summary><c>documents.company-profile/{company}</c> (the key is the company id alone).</summary>
    /// <param name="company">The company.</param>
    public static StreamId CompanyProfile(CompanyId company) => StreamId.For(CompanyProfileCategory, company.Value.ToString("D"));

    /// <summary><c>documents.document/{company}:{documentType}:{escaped number}</c>.</summary>
    /// <param name="company">The company.</param>
    /// <param name="documentType">The document type.</param>
    /// <param name="documentNo">The document number.</param>
    public static StreamId Document(CompanyId company, string documentType, string documentNo) =>
        StreamId.For(DocumentCategory, Key(company, documentType, documentNo));

    /// <summary><c>documents.issued/{company}:{documentType}:{escaped number}</c>: the document's issue snapshot (the key of <see cref="Document"/>).</summary>
    /// <param name="company">The company.</param>
    /// <param name="documentType">The document type.</param>
    /// <param name="documentNo">The document number.</param>
    public static StreamId Issued(CompanyId company, string documentType, string documentNo) =>
        StreamId.For(IssuedCategory, Key(company, documentType, documentNo));

    /// <summary><c>documents.company-logo/{company}</c>.</summary>
    /// <param name="company">The company.</param>
    public static StreamId CompanyLogo(CompanyId company) => StreamId.For(CompanyLogoCategory, company.ToString());

    /// <summary><c>documents.attachments/{company}:{escaped record stream}</c>.</summary>
    /// <param name="company">The company.</param>
    /// <param name="record">The record's stream in <c>category/key</c> form.</param>
    public static StreamId Attachments(CompanyId company, string record) => StreamId.For(AttachmentsCategory, Key(company, record));

    /// <summary>The company of a key of this module or of another module's company-scoped stream (<c>{company}:...</c>), or null.</summary>
    /// <param name="key">The stream key.</param>
    internal static CompanyId? CompanyOf(string key)
    {
        var colon = key.IndexOf(':', StringComparison.Ordinal);
        return colon == 36 && Guid.TryParseExact(key[..colon], "D", out var id) ? new CompanyId(id) : null;
    }

    private static string Key(CompanyId company, params string[] parts) =>
        company.Value.ToString("D") + ":" + string.Join(':', parts.Select(Uri.EscapeDataString));
}

/// <summary>Names of the documents module's reads.</summary>
public static class DocumentReadNames
{
    /// <summary>The read model of attachments, one row per current attachment keyed by its id (downloads look up an id).</summary>
    public const string AttachmentsModel = "documents.attachments";

    /// <summary>
    /// The read model of attachments keyed <c>{company}|{escaped record}|{attachment id}</c>, so a record's (or a
    /// company's) attachments are one prefix read, never a scan of every row.
    /// </summary>
    public const string AttachmentsByRecordModel = "documents.attachments-by-record";

    /// <summary>The query listing a record's attachments (filter <c>record</c>).</summary>
    public const string AttachmentsQuery = "attachment.list";

    /// <summary>The entity of attachment rows.</summary>
    public const string AttachmentEntity = "attachment";
}

/// <summary>Stable error codes of the documents module.</summary>
public static class DocumentErrors
{
    /// <summary>A Liquid syntax error; the message names the line.</summary>
    [Text("en", "The template has a syntax error.")]
    [Text("et", "Mallis on süntaksiviga.")]
    public const string TemplateSyntax = "template.syntax";

    /// <summary>A variable path the contract does not have; the rule is the path.</summary>
    [Text("en", "The template uses a field the document does not have.")]
    [Text("et", "Mall kasutab välja, mida dokumendil pole.")]
    public const string TemplateUnknownField = "template.unknown-field";

    /// <summary>The render exceeded a limit (steps, recursion, output).</summary>
    [Text("en", "The template is too complex to render; a limit was exceeded.")]
    [Text("et", "Mall on koostamiseks liiga keerukas; mõni piirang ületati.")]
    public const string TemplateLimitExceeded = "template.limit-exceeded";

    /// <summary>The template uses a filter outside the allowed set (e.g. <c>raw</c>, <c>append</c>); the rule is the filter.</summary>
    [Text("en", "The template uses a filter that is not allowed.")]
    [Text("et", "Mall kasutab filtrit, mis pole lubatud.")]
    public const string TemplateFilterNotAllowed = "template.filter-not-allowed";

    /// <summary>
    /// The template uses a timestamp (<see cref="DateTimeOffset"/>) of the document's data contract; only
    /// <c>render.time</c> may be one, because only its zone is known (spec company-time-zone Z42). The rule is the path.
    /// </summary>
    [Text("en", "The template uses a timestamp field; documents print dates, and only render.time may be a timestamp.")]
    [Text("et", "Mall kasutab ajatempli välja; dokumendid trükivad kuupäevi ja ajatempel võib olla ainult render.time.")]
    public const string TemplateTimestampNotAllowed = "template.timestamp-not-allowed";

    /// <summary>The PDF renderer refused the document, or kept failing, until the worker gave up on it.</summary>
    [Text("en", "The PDF could not be created: the PDF service refused the document.")]
    [Text("et", "PDF-i ei õnnestunud koostada: PDF-teenus keeldus dokumendist.")]
    public const string RendererRejected = "renderer.rejected";

    /// <summary>Rendering failed for another reason until the worker gave up on it.</summary>
    [Text("en", "The PDF could not be created.")]
    [Text("et", "PDF-i ei õnnestunud koostada.")]
    public const string RenderError = "document.render-error";

    /// <summary>A part of the template is larger than allowed (body and style sheet 128 KiB, header and footer 16 KiB).</summary>
    [Text("en", "A part of the template is too large.")]
    [Text("et", "Malli mõni osa on liiga suur.")]
    public const string TemplateTooLarge = "template.too-large";

    /// <summary>The template code is malformed.</summary>
    [Text("en", "The template code is empty or not valid.")]
    [Text("et", "Malli kood on tühi või ei sobi.")]
    public const string TemplateCodeInvalid = "template.code-invalid";

    /// <summary>The template has no name.</summary>
    [Text("en", "The template needs a name.")]
    [Text("et", "Mallil peab olema nimi.")]
    public const string TemplateNameRequired = "template.name-required";

    /// <summary>The template has no body.</summary>
    [Text("en", "The template needs a body.")]
    [Text("et", "Mallil peab olema sisu.")]
    public const string TemplateBodyRequired = "template.body-required";

    /// <summary>Not one of <see cref="DocumentTypes"/>.</summary>
    [Text("en", "There is no such document type.")]
    [Text("et", "Sellist dokumendiliiki pole.")]
    public const string TemplateUnknownDocumentType = "template.unknown-document-type";

    /// <summary>Not one of <see cref="DocumentLanguages.Supported"/>.</summary>
    [Text("en", "Documents cannot be made in this language.")]
    [Text("et", "Selles keeles dokumente koostada ei saa.")]
    public const string TemplateLanguageUnsupported = "template.language-unsupported";

    /// <summary>A contract version this release cannot render.</summary>
    [Text("en", "This release cannot create documents from this version of the document data.")]
    [Text("et", "See tarkvaraversioon ei oska dokumendiandmete selle versiooniga dokumente koostada.")]
    public const string TemplateContractVersionUnsupported = "template.contract-version-unsupported";

    /// <summary>No template with this code.</summary>
    [Text("en", "There is no template with this code.")]
    [Text("et", "Selle koodiga malli pole.")]
    public const string TemplateNotFound = "template.not-found";

    /// <summary>The template has no such version.</summary>
    [Text("en", "The template has no such version.")]
    [Text("et", "Mallil pole sellist versiooni.")]
    public const string TemplateVersionNotFound = "template.version-not-found";

    /// <summary>The template is for another document type.</summary>
    [Text("en", "The template is for another document type.")]
    [Text("et", "Mall on mõeldud teisele dokumendiliigile.")]
    public const string TemplateWrongDocumentType = "template.wrong-document-type";

    /// <summary>No such customer.</summary>
    [Text("en", "The customer does not exist.")]
    [Text("et", "Sellist klienti pole.")]
    public const string UnknownCustomer = "document.unknown-customer";

    /// <summary>No posted document with this type and number.</summary>
    [Text("en", "There is no posted document of this type with this number.")]
    [Text("et", "Selle liigi ja numbriga kinnitatud dokumenti pole.")]
    public const string UnknownDocument = "document.unknown-document";

    /// <summary>
    /// A standalone sales credit memo (its invoice is not in New Day) is posted but not issued from New Day, so it gets no
    /// PDF (docs/specs/standalone-credit-memos.md SCM45, open question 8).
    /// </summary>
    [Text("en", "A credit memo of an invoice that is not in New Day is not issued from New Day, so it gets no PDF.")]
    [Text("et", "Kreeditarvet arvele, mida New Days pole, New Dayst ei väljastata, seega sellele PDF-i ei koostata.")]
    [NextStep("en", "Issue the credit memo from the system that issued the original invoice.")]
    [NextStep("et", "Väljasta kreeditarve süsteemist, kus algne arve väljastati.")]
    public const string CreditMemoNotIssued = "document.credit-memo-not-issued";

    /// <summary>The document already has its PDF and no render was requested.</summary>
    [Text("en", "The document already has its PDF.")]
    [Text("et", "Dokumendil on PDF juba olemas.")]
    [NextStep("en", "Request a new version with a reason.")]
    [NextStep("et", "Telli uus versioon ja lisa põhjus.")]
    public const string AlreadyRendered = "document.already-rendered";

    /// <summary>A new version of a document that already has one needs a reason.</summary>
    [Text("en", "A new version of the document needs a reason.")]
    [Text("et", "Dokumendi uus versioon vajab põhjust.")]
    public const string ReasonRequired = "document.reason-required";

    /// <summary>A render request is still waiting for the render worker.</summary>
    [Text("en", "The PDF is still being created. Try again shortly.")]
    [Text("et", "PDF-i alles koostatakse. Proovi veidi aja pärast uuesti.")]
    public const string RenderPending = "document.render-pending";

    /// <summary>A PDF preview was asked for but no renderer is configured or reachable.</summary>
    [Text("en", "The PDF preview is not available right now.")]
    [Text("et", "PDF-i eelvaade pole praegu saadaval.")]
    public const string RendererUnavailable = "document.renderer-unavailable";

    /// <summary>An IBAN fails the ISO 13616 check.</summary>
    [Text("en", "The IBAN is not valid.")]
    [Text("et", "IBAN ei ole korrektne.")]
    public const string IbanInvalid = "document-profile.iban-invalid";

    /// <summary>The profile's default language is not supported.</summary>
    [Text("en", "Documents cannot be made in this language.")]
    [Text("et", "Selles keeles dokumente koostada ei saa.")]
    public const string ProfileLanguageUnsupported = "document-profile.language-unsupported";

    /// <summary>
    /// A legacy seller member of <c>documents.set-company-profile</c> was given (spec seller-master-data SM23a): the seller
    /// is set with <c>company.set-details</c>. Suggests that command.
    /// </summary>
    [Text("en", "The seller's details are no longer part of the document profile.")]
    [Text("et", "Müüja andmed ei ole enam dokumendiprofiili osa.")]
    [NextStep("en", "Set them in the company details.")]
    [NextStep("et", "Määra need ettevõtte andmetes.")]
    public const string ProfileSellerMoved = "document-profile.seller-moved";

    /// <summary>
    /// The company still has a legacy seller in its document profile and no company details (the upgrade has not copied
    /// them): documents are not issued until it has (spec seller-master-data decision 13, SM77). Suggests
    /// <c>company.set-details</c>.
    /// </summary>
    [Text("en", "The company's seller details have not been moved to the company details yet, so no document can be issued.")]
    [Text("et", "Ettevõtte müüjaandmeid pole veel ettevõtte andmetesse viidud, seega dokumente väljastada ei saa.")]
    [NextStep("en", "Set the company details.")]
    [NextStep("et", "Määra ettevõtte andmed.")]
    public const string SellerDetailsRequired = "documents.seller-details-required";

    /// <summary>The hash is not 64 lowercase hex.</summary>
    [Text("en", "The file's checksum is not valid.")]
    [Text("et", "Faili kontrollsumma ei sobi.")]
    public const string AttachmentSha256Invalid = "attachment.sha256-invalid";

    /// <summary>The file name is empty, too long or holds a path.</summary>
    [Text("en", "The file name is empty, too long or contains a folder path.")]
    [Text("et", "Failinimi on tühi, liiga pikk või sisaldab kaustateed.")]
    public const string AttachmentFileNameInvalid = "attachment.file-name-invalid";

    /// <summary>The media type is not type/subtype.</summary>
    [Text("en", "The file type is not valid.")]
    [Text("et", "Failitüüp ei sobi.")]
    public const string AttachmentMediaTypeInvalid = "attachment.media-type-invalid";

    /// <summary>The length is not 1 to 52,428,800 bytes.</summary>
    [Text("en", "A file must be from 1 byte to 50 MB.")]
    [Text("et", "Fail peab olema 1 baidist kuni 50 MB.")]
    public const string AttachmentLengthInvalid = "attachment.length-invalid";

    /// <summary>The record is malformed or of another company.</summary>
    [Text("en", "The record to attach the file to is not valid or belongs to another company.")]
    [Text("et", "Kirje, millele faili lisatakse, ei sobi või kuulub teisele ettevõttele.")]
    public const string AttachmentRecordInvalid = "attachment.record-invalid";

    /// <summary>
    /// The record is a stream of the company, but no installed module's record read of its category shows attachments
    /// (rule <c>attachable-record</c>, decided before anything is read), or there is no such record (rule
    /// <c>record-exists</c>) (#407). Field <c>record</c>; no suggestion: the record's name is the <c>stream</c> its record
    /// read returns.
    /// </summary>
    [Text("en", "The record to attach the file to does not exist or does not take attachments.")]
    [Text("et", "Kirjet, millele faili lisatakse, ei ole olemas või sellele ei saa faile lisada.")]
    public const string AttachmentRecordNotFound = "attachment.record-not-found";

    /// <summary>The source <see cref="AttachmentSource.Rendered"/> is reserved for the render worker.</summary>
    [Text("en", "Only the system adds the PDF of a document.")]
    [Text("et", "Dokumendi PDF-i lisab ainult süsteem.")]
    public const string AttachmentSourceReserved = "attachment.source-reserved";

    /// <summary>The record already has this content.</summary>
    [Text("en", "The record already has this file.")]
    [Text("et", "Kirjel on see fail juba olemas.")]
    public const string AttachmentDuplicate = "attachment.duplicate";

    /// <summary>The record has no such attachment.</summary>
    [Text("en", "The record has no such attachment.")]
    [Text("et", "Kirjel pole sellist manust.")]
    public const string AttachmentNotFound = "attachment.not-found";

    /// <summary>A rendered document's PDF cannot be removed.</summary>
    [Text("en", "A document's PDF cannot be removed.")]
    [Text("et", "Dokumendi PDF-i ei saa eemaldada.")]
    public const string AttachmentRenderedDocument = "attachment.rendered-document";

    /// <summary>
    /// <c>attachment.add</c> with source <c>upload</c> names a media type outside <see cref="AttachmentUploads.AllowedMediaTypes"/>
    /// (spec file-upload FU11).
    /// </summary>
    [Text("en", "Files of this media type cannot be attached.")]
    [Text("et", "Selle meediatüübiga faile ei saa lisada.")]
    public const string AttachmentMediaTypeNotAllowed = "attachment.media-type-not-allowed";

    /// <summary>The upload is larger than <see cref="AttachmentUploads.MaxBytes"/> (route <c>POST /attachments/content</c>, HTTP 413, field <c>file</c>).</summary>
    [Text("en", "The file is larger than 50 MB.")]
    [Text("et", "Fail on suurem kui 50 MB.")]
    public const string AttachmentTooLarge = "attachment.too-large";

    /// <summary>By its bytes the upload is none of <see cref="AttachmentUploads.AllowedMediaTypes"/>, or HTML or SVG (HTTP 415, field <c>file</c>).</summary>
    [Text("en", "This type of file cannot be attached. Attach a PDF, an image (PNG, JPEG or TIFF), XML or CSV.")]
    [Text("et", "Sellist faili ei saa lisada. Lisa PDF, pilt (PNG, JPEG või TIFF), XML või CSV.")]
    public const string AttachmentTypeNotAllowed = "attachment.type-not-allowed";

    /// <summary>The uploaded file is empty (HTTP 400, field <c>file</c>).</summary>
    [Text("en", "The file is empty.")]
    [Text("et", "Fail on tühi.")]
    public const string AttachmentEmpty = "attachment.empty";

    /// <summary>The upload request has no file in the multipart field <c>file</c> (HTTP 400).</summary>
    [Text("en", "Choose a file to upload.")]
    [Text("et", "Vali üleslaaditav fail.")]
    public const string AttachmentNoFile = "attachment.no-file";

    /// <summary>
    /// Every upload slot of the server stayed taken while the upload waited (both upload routes, HTTP 503 with
    /// Retry-After); the file was not stored.
    /// </summary>
    [Text("en", "The server is receiving many files right now. Try again in a moment.")]
    [Text("et", "Server võtab praegu vastu palju faile. Proovi hetke pärast uuesti.")]
    public const string UploadBusy = "upload.busy";

    /// <summary>The logo upload has no file in the multipart field <c>file</c> (HTTP 400).</summary>
    [Text("en", "Choose an image file.")]
    [Text("et", "Vali pildifail.")]
    public const string LogoNoFile = "company-logo.no-file";

    /// <summary>The logo file is empty (HTTP 400, field <c>file</c>).</summary>
    [Text("en", "The file is empty.")]
    [Text("et", "Fail on tühi.")]
    public const string LogoEmpty = "company-logo.empty";

    /// <summary>The logo file is larger than <see cref="CompanyLogoImages.MaxBytes"/> (HTTP 413, field <c>file</c>).</summary>
    [Text("en", "The logo can be at most 256 KB.")]
    [Text("et", "Logo võib olla kuni 256 KB.")]
    public const string LogoTooLarge = "company-logo.too-large";

    /// <summary>By its bytes the logo file is no PNG and no JPEG of an accepted kind (HTTP 415, field <c>file</c>).</summary>
    [Text("en", "The logo must be a PNG or an RGB or grey JPEG image.")]
    [Text("et", "Logo peab olema PNG-pilt või RGB- või hallskaalas JPEG-pilt.")]
    public const string LogoTypeNotAllowed = "company-logo.type-not-allowed";

    /// <summary>The logo file is not one whole, sound image (HTTP 422, field <c>file</c>).</summary>
    [Text("en", "The image is damaged, incomplete or has extra data after the picture. Save it as a new file and upload that.")]
    [Text("et", "Pilt on vigane, poolik või on faili lõpus liigseid andmeid. Salvesta pilt uue failina ja laadi see üles.")]
    public const string LogoUnreadable = "company-logo.unreadable";

    /// <summary>A side of the logo is not 1 to <see cref="CompanyLogoImages.MaxPixels"/> pixels (HTTP 422, field <c>file</c>).</summary>
    [Text("en", "The logo can be at most 2,000 pixels wide and high.")]
    [Text("et", "Logo võib olla kuni 2000 pikslit lai ja kõrge.")]
    public const string LogoDimensionsInvalid = "company-logo.dimensions-invalid";

    /// <summary>An agent or a plugin tried to change the logo, also when it acts for a person (rule <c>person-required</c>).</summary>
    [Text("en", "Only a person can change the logo.")]
    [Text("et", "Logo saab muuta ainult inimene.")]
    public const string LogoNeedsPerson = "company-logo.needs-person";

    /// <summary>The stored bytes of the logo are missing or do not match their hash (HTTP 500).</summary>
    [Text("en", "The stored copy of this image cannot be read. Save the picture as a new file and upload that.")]
    [Text("et", "Selle pildi salvestatud koopiat ei saa lugeda. Salvesta pilt uue failina ja laadi see üles.")]
    public const string LogoContentDamaged = "company-logo.content-damaged";

    /// <summary>The company has no logo (HTTP 404).</summary>
    [Text("en", "The company has no logo.")]
    [Text("et", "Ettevõttel pole logo.")]
    public const string LogoNotSet = "company-logo.not-set";

    /// <summary>The logo in a document's issue snapshot is missing from the content store or damaged there, so the document is not rendered.</summary>
    [Text("en", "The logo this document was issued with cannot be read.")]
    [Text("et", "Logo, millega dokument väljastati, ei ole loetav.")]
    public const string LogoUnavailable = "document.logo-unavailable";
}
