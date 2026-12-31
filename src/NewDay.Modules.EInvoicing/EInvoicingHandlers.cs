using System.Globalization;
using NewDay.Kernel;
using NewDay.Modules.Documents;
using NewDay.Modules.Documents.Inbox;
using NewDay.Modules.Finance;
using NewDay.Modules.Payments;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;

namespace NewDay.Modules.EInvoicing;

/// <summary>
/// The handlers and folds of the e-invoicing module (spec docs/specs/slice-3/e-invoicing.md). Pure: state in, events or
/// typed errors out. Sending and receiving are done by the workers, which record what happened with the internal commands.
/// </summary>
internal static class EInvoicingHandlers
{
    /// <summary>The contract name of a command type.</summary>
    internal static string Name<T>() => ContractNameAttribute.Of(typeof(T))!;

    // ---- Setup (N1–N3) -------------------------------------------------------------------------------------------

    public static Decision SetUp(SetUpEInvoicing c, IReadContext reads)
    {
        var providers = reads.Provide(EInvoiceProviders.Slot, EInvoiceProvidersRequest.All);
        var channel = providers.Channel(c.Channel ?? "");
        var format = providers.Format(c.Format ?? "");
        var errors = new List<TypedError>();
        if (channel is null)
        {
            errors.Add(new TypedError(
                EInvoiceErrors.ChannelUnknown,
                $"No installed module offers the e-invoice channel '{c.Channel}'; installed: {Names(providers.Channels.Select(ch => ch.Code))}.",
                "channel",
                "channel-installed"));
        }

        if (format is null)
        {
            errors.Add(new TypedError(
                EInvoiceErrors.FormatUnknown,
                $"No installed module offers the e-invoice format '{c.Format}'; installed: {Names(providers.Formats.Select(f => f.Code))}.",
                "format",
                "format-installed"));
        }

        if (channel is not null && format is not null && !channel.Formats.Contains(format.Code, StringComparer.Ordinal))
        {
            errors.Add(new TypedError(
                EInvoiceErrors.FormatNotSupported,
                $"The channel {channel.Code} carries {Names(channel.Formats)}, not {format.Code}.",
                "format",
                "channel-carries-format"));
        }

        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        var record = EInvoicingStreams.Setup(reads.Context.Company);
        var current = reads.Get<EInvoicingSetup>(record);
        if (current is not null && current.Channel == c.Channel && current.Format == c.Format && current.AutoSend == c.AutoSend && current.Receive == c.Receive)
        {
            return Decision.None;
        }

        return Decision.Save(record, new EInvoicingSetup(c.Channel!, c.Format!, c.AutoSend, c.Receive, (current?.Version ?? 0) + 1));
    }

    // ---- Sending (N20–N22, N29) ------------------------------------------------------------------------------------

    public static Decision Send(SendEInvoice c, IReadContext reads)
    {
        var company = reads.Context.Company;
        var errors = new List<TypedError>();
        if (c.DocumentType is not (EInvoiceDocumentTypes.SalesInvoice or EInvoiceDocumentTypes.SalesCreditMemo))
        {
            errors.Add(new TypedError(
                EInvoiceErrors.UnknownDocumentType,
                $"'{c.DocumentType}' is not a document e-invoices are made from; use {EInvoiceDocumentTypes.SalesInvoice} or {EInvoiceDocumentTypes.SalesCreditMemo}.",
                "documentType",
                "e-invoice-document-type"));
        }

        var setup = reads.Get<EInvoicingSetup>(EInvoicingStreams.Setup(company));
        if (setup is null)
        {
            errors.Add(NotSetUp());
        }

        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        // A standalone credit memo (no invoice in New Day) is posted but never issued from New Day, posted or reversed
        // (docs/specs/standalone-credit-memos.md SCM45, open question 8): a person cannot send it either. One with an
        // issued number is refused for that lasting reason instead (spec issued-numbers-and-annex-warnings S6).
        if (c.DocumentType == EInvoiceDocumentTypes.SalesCreditMemo
            && !string.IsNullOrWhiteSpace(c.DocumentNo)
            && reads.Get<SalesCreditMemoState>(SalesStreams.CreditMemo(company, c.DocumentNo)) is { CreditMemo.InvoiceNo: null } standalone)
        {
            if (standalone.CreditMemo.IssuedNo is { } standaloneIssuedNo)
            {
                return Decision.Refuse(IssuedElsewhere(c.DocumentNo, standaloneIssuedNo));
            }

            return Decision.Refuse(new TypedError(
                EInvoiceErrors.CreditMemoNotIssued,
                $"{c.DocumentNo} credits an invoice that is not in New Day, so it is not issued from New Day and is not sent as an e-invoice.",
                "documentNo",
                "standalone-credit-memo-not-issued"));
        }

        // A document of a pair marked an internal correction was never issued to the party, and an omitted annex row
        // relies on that staying so (spec annex-internal-pairs decision 5).
        if (!string.IsNullOrWhiteSpace(c.DocumentNo) && MarkedPairOf(c.DocumentType, c.DocumentNo, reads) is { } markedBy)
        {
            return Decision.Refuse(new TypedError(
                EInvoiceErrors.InternalCorrectionMarked,
                $"{c.DocumentNo} is marked an internal correction ({markedBy}), so it is not sent.",
                "documentNo",
                "not-internal-correction",
                new SuggestedCommand(ContractNameAttribute.Of(typeof(UnmarkSalesInternalCorrection))!, $"Unmark {markedBy} first if the customer should receive the document."),
                ErrorArgs.Of(("documentNo", c.DocumentNo), ("creditMemoNo", markedBy))));
        }

        if (string.IsNullOrWhiteSpace(c.DocumentNo) || BuildModel(c.DocumentType, c.DocumentNo, reads) is not { } model)
        {
            return Decision.Refuse(new TypedError(
                EInvoiceErrors.UnknownDocument, $"No {c.DocumentType} numbered '{c.DocumentNo}' is posted.", "documentNo", "document-posted"));
        }

        // A document issued elsewhere already reached the customer from the system that issued it (review of #409, M1).
        if (IssuedNoOf(c.DocumentType, c.DocumentNo, reads) is { } issuedNo)
        {
            return Decision.Refuse(IssuedElsewhere(c.DocumentNo, issuedNo));
        }

        var stream = EInvoicingStreams.Outbound(company, c.DocumentType, c.DocumentNo);
        var attempts = reads.Get<OutboundEInvoiceState>(stream)?.Attempts ?? [];
        if (attempts.Count > 0 && attempts[^1].Status == OutboundEInvoiceStatus.Requested)
        {
            return Decision.Refuse(new TypedError(
                EInvoiceErrors.SendPending,
                string.Create(CultureInfo.InvariantCulture, $"Attempt {attempts[^1].Attempt} to send {c.DocumentNo} is still being sent; wait for its result."),
                "documentNo",
                "one-attempt-at-a-time"));
        }

        var reason = string.IsNullOrWhiteSpace(c.Reason) ? null : c.Reason.Trim();
        if (attempts.Count > 0 && reason is null)
        {
            return Decision.Refuse(new TypedError(
                EInvoiceErrors.ReasonRequired, $"{c.DocumentNo} was sent as an e-invoice before; say why it is sent again.", "reason", "resend-reason"));
        }

        var providers = reads.Provide(EInvoiceProviders.Slot, EInvoiceProvidersRequest.All);
        if (providers.Format(setup!.Format) is not { } format || providers.Channel(setup.Channel) is not { } described)
        {
            return Decision.Refuse(new TypedError(
                EInvoiceErrors.FormatUnknown,
                $"The company's e-invoicing setup names {setup.Channel} and {setup.Format}, which are not installed.",
                null,
                "format-installed",
                new SuggestedCommand(Name<SetUpEInvoicing>(), "Set e-invoicing up with an installed channel and format.")));
        }

        var problems = EInvoiceRules.Check(model).Concat(format.Validate(model)).ToArray();
        if (problems.Length > 0)
        {
            return Decision.Refuse(problems);
        }

        // The company's zone as of the request, a snapshot (spec company-time-zone Z40): the file date is the request's
        // commit instant read in it, so a retry after a later zone change sends the same bytes. UTC when it has none.
        var zone = reads.Get<CompanyState>(FinanceStreams.Company(company))?.TimeZone;
        var timeZone = string.IsNullOrWhiteSpace(zone) ? CompanyTime.FallbackTimeZone : zone;
        // The environment the channel's module names (spec e-invoice-channel-seams, decision 11, #925): the request is sent only
        // there. A server whose connection names another one does not start, so this is the one the request is sent in.
        var request = Decision.Emit(stream, new EInvoiceSendRequested(c.DocumentType, c.DocumentNo, attempts.Count + 1, setup.Channel, setup.Format, reason, model, timeZone, described.Environment));
        if (EInvoiceBuilder.KnownBuyerCountry(PostedBuyer(c.DocumentType, c.DocumentNo, reads)?.CountryCode, model.Buyer.VatNumber) is not null)
        {
            return request;
        }

        // The e-invoice names the company's own country for a buyer whose country nobody knows, so it could reach the company
        // that has the number there (spec e-invoice-channel-seams, decision 9a). A person is told and decides; an agent or a
        // plugin cannot find out who the customer is; the system sends only what the outbound worker decided before.
        return reads.Context.Actor.Kind switch
        {
            ActorKind.Person => request.AndWarn(new TypedError(EInvoiceErrors.BuyerCountryMissing, EInvoiceTexts.BuyerCountryMissing, "documentNo", "buyer-country")),
            ActorKind.System => request,
            _ => Decision.Refuse(new TypedError(
                EInvoiceErrors.NeedsPerson,
                $"The customer of {c.DocumentNo} has no country, so the registration number may belong to a company in another country. Only a signed-in person may send this e-invoice, after checking who the customer is.",
                "documentNo",
                "person-decides")),
        };
    }

    /// <summary>The buyer as the posting kept it; null for a document posted before snapshots existed.</summary>
    private static PartySnapshot? PostedBuyer(string documentType, string documentNo, IReadContext reads) =>
        documentType == EInvoiceDocumentTypes.SalesInvoice
            ? reads.Get<SalesInvoiceState>(SalesStreams.Invoice(reads.Context.Company, documentNo))?.Invoice.Customer
            : reads.Get<SalesCreditMemoState>(SalesStreams.CreditMemo(reads.Context.Company, documentNo))?.CreditMemo.Customer;

    public static Decision RecordSent(RecordEInvoiceSent c, IReadContext reads)
    {
        var stream = EInvoicingStreams.Outbound(reads.Context.Company, c.DocumentType, c.DocumentNo);
        if (!IsPending(reads.Get<OutboundEInvoiceState>(stream), c.Attempt))
        {
            return Decision.Refuse(AttemptNotPending(c.DocumentNo, c.Attempt));
        }

        return Decision.Emit(stream, new EInvoiceSent(c.DocumentType, c.DocumentNo, c.Attempt, c.ContentSha256, c.Length, c.FileName, c.MessageId, c.AlreadySent, c.Environment, string.IsNullOrWhiteSpace(c.Detail) ? null : c.Detail));
    }

    public static Decision RecordFailure(RecordEInvoiceSendFailure c, IReadContext reads)
    {
        var stream = EInvoicingStreams.Outbound(reads.Context.Company, c.DocumentType, c.DocumentNo);
        if (!IsPending(reads.Get<OutboundEInvoiceState>(stream), c.Attempt))
        {
            return Decision.Refuse(AttemptNotPending(c.DocumentNo, c.Attempt));
        }

        return Decision.Emit(stream, new EInvoiceSendFailed(c.DocumentType, c.DocumentNo, c.Attempt, c.Code, c.Message, c.Field, c.Rule));
    }

    public static Decision RecordAutoSendRefusal(RecordEInvoiceAutoSendRefusal c, IReadContext reads)
    {
        var stream = EInvoicingStreams.Outbound(reads.Context.Company, c.DocumentType, c.DocumentNo);
        if (reads.Get<OutboundEInvoiceState>(stream) is { Attempts.Count: > 0 })
        {
            // A person (or an earlier delivery) has sent it already: there is nothing to record as refused.
            return Decision.Refuse(new TypedError(
                EInvoiceErrors.SendPending, $"{c.DocumentNo} has an e-invoice attempt already.", "documentNo", "refusal-before-attempts"));
        }

        return Decision.Emit(stream, new EInvoiceAutoSendRefused(c.DocumentType, c.DocumentNo, [.. c.Problems ?? []]));
    }

    public static Decision RecordDeliveryStatus(RecordEInvoiceDeliveryStatus c, IReadContext reads)
    {
        var stream = EInvoicingStreams.Outbound(reads.Context.Company, c.DocumentType, c.DocumentNo);
        var attempt = reads.Get<OutboundEInvoiceState>(stream)?.Attempts.FirstOrDefault(a => a.Attempt == c.Attempt);

        // A report of an attempt marked unconfirmed is recorded too (spec e-invoice-channel-seams, decision 53): it was sent.
        if (attempt is null || attempt.Status is not (OutboundEInvoiceStatus.Sent or OutboundEInvoiceStatus.Delivered or OutboundEInvoiceStatus.ReceiverRejected or OutboundEInvoiceStatus.Unconfirmed))
        {
            return Decision.Refuse(new TypedError(
                EInvoiceErrors.AttemptNotSent,
                string.Create(CultureInfo.InvariantCulture, $"Attempt {c.Attempt} of {c.DocumentNo} was never sent, so it has no delivery status."),
                "attempt",
                "attempt-sent"));
        }

        var status = Status(c.Status);
        var detail = string.IsNullOrWhiteSpace(c.Detail) ? null : c.Detail;
        if (attempt.Status == status && attempt.Detail == (detail ?? attempt.SendDetail))
        {
            return Decision.None;
        }

        return Decision.Emit(stream, new EInvoiceDeliveryStatusRecorded(c.DocumentType, c.DocumentNo, c.Attempt, c.Status, detail));
    }

    /// <summary>
    /// Marks the latest attempt, sent without a report, unconfirmed (spec e-invoice-channel-seams, decision 53). One marked already
    /// records nothing; any other attempt is refused.
    /// </summary>
    public static Decision RecordDeliveryUnconfirmed(RecordEInvoiceDeliveryUnconfirmed c, IReadContext reads)
    {
        var stream = EInvoicingStreams.Outbound(reads.Context.Company, c.DocumentType, c.DocumentNo);
        var latest = reads.Get<OutboundEInvoiceState>(stream) is { Attempts: [.., var last] } ? last : null;
        if (latest is { Status: OutboundEInvoiceStatus.Unconfirmed } && latest.Attempt == c.Attempt)
        {
            return Decision.None;
        }

        if (latest is null || latest.Attempt != c.Attempt || latest.Status != OutboundEInvoiceStatus.Sent)
        {
            return Decision.Refuse(new TypedError(
                EInvoiceErrors.NotAwaitingReport,
                string.Create(CultureInfo.InvariantCulture, $"Attempt {c.Attempt} of {c.DocumentNo} is not its latest attempt sent without a delivery report, so it is not marked unconfirmed."),
                "attempt",
                "attempt-awaits-report"));
        }

        return Decision.Emit(stream, new EInvoiceDeliveryUnconfirmed(c.DocumentType, c.DocumentNo, c.Attempt, c.Days));
    }

    /// <summary>
    /// The EN 16931 model of a posted document, built from the documents module's model of it (spec §2), or null when no
    /// such document is posted. Reads the posted event, the company, the payment reference and the currency's precision,
    /// and asks the slots for VAT codes and electronic addresses. The seller and the tax texts come from the document's
    /// issue snapshot (<see cref="DocumentIssued"/>, spec N4a and documents-as-posted); only a document posted before
    /// snapshots existed, or while the company had no finance company details, takes today's finance seller (spec
    /// seller-master-data decision 9, N35: a refused auto-send can be sent once the details are set), with the snapshot's
    /// tax texts or, without a snapshot, the tax categories as they are now.
    /// </summary>
    internal static EInvoice? BuildModel(string documentType, string documentNo, IReadContext reads)
    {
        var company = reads.Context.Company;
        if (reads.Get<CompanyState>(FinanceStreams.Company(company)) is not { } companyState)
        {
            return null;
        }

        if (documentType == EInvoiceDocumentTypes.SalesInvoice
            && reads.Get<SalesInvoiceState>(SalesStreams.Invoice(company, documentNo)) is { } invoice)
        {
            var issued = AsPosted(DocumentTypes.SalesInvoice, documentNo, invoice.Invoice.TaxLines, reads);
            var document = SalesDocumentModels.Invoice(
                invoice.Invoice,
                issued,
                companyState,
                PaymentReference(documentNo, reads),
                CurrencyDecimals(companyState, invoice.Invoice.Currency, reads));
            return EInvoiceBuilder.FromInvoice(document, Context(companyState, document.Company, document.Customer, invoice.Invoice.Customer?.CountryCode, document.TaxLines, reads));
        }

        if (documentType == EInvoiceDocumentTypes.SalesCreditMemo
            && reads.Get<SalesCreditMemoState>(SalesStreams.CreditMemo(company, documentNo)) is { } memo)
        {
            var credited = memo.CreditMemo.InvoiceNo is { } invoiceNo ? reads.Get<SalesInvoiceState>(SalesStreams.Invoice(company, invoiceNo)) : null;
            var issued = AsPosted(DocumentTypes.SalesCreditMemo, documentNo, memo.CreditMemo.TaxLines, reads);
            var document = SalesDocumentModels.CreditMemo(
                memo.CreditMemo,
                credited?.Invoice,
                issued,
                companyState,
                CurrencyDecimals(companyState, memo.CreditMemo.Currency, reads));
            return EInvoiceBuilder.FromCreditMemo(document, Context(companyState, document.Company, document.Customer, memo.CreditMemo.Customer?.CountryCode, document.TaxLines, reads));
        }

        return null;
    }

    /// <summary>
    /// The document's issue snapshot when it was posted while the company had details (it names a details version);
    /// otherwise the snapshot (or, without one, today's tax categories) with today's finance seller (spec
    /// seller-master-data decision 9). The legacy seller fields of the document profile are never read.
    /// </summary>
    private static DocumentIssued AsPosted(string documentType, string documentNo, IEnumerable<PostedTaxLine> taxLines, IReadContext reads)
    {
        var company = reads.Context.Company;
        var issued = reads.Get<DocumentIssued>(DocumentStreams.Issued(company, documentType, documentNo));
        if (issued is { Seller.ProfileVersion: not null })
        {
            return issued;
        }

        var seller = SellerSnapshots.From(CompanySellers.Read(reads, company)
            ?? throw new InvalidOperationException("The company exists, so its seller does."));
        return issued is not null
            ? issued with { Seller = seller }
            : new DocumentIssued(
                documentType,
                documentNo,
                seller,
                [.. TaxCategories(taxLines, reads).Select(c => new TaxCategoryText(c.Key, c.Value.Name, string.IsNullOrWhiteSpace(c.Value.InvoiceNote) ? null : c.Value.InvoiceNote, c.Value.Version))]);
    }

    private static EInvoiceBuildContext Context(CompanyState company, DocumentCompany seller, DocumentParty buyer, string? buyerCountry, IEnumerable<DocumentTaxLine> taxLines, IReadContext reads)
    {
        var vatCodes = new Dictionary<string, EInvoiceVatCode>(StringComparer.Ordinal);
        foreach (var line in taxLines)
        {
            if (!vatCodes.ContainsKey(line.Category))
            {
                vatCodes[line.Category] = reads.Provide(EInvoiceSlots.VatCode, new EInvoiceVatCodeRequest(line.Category, line.Treatment, line.Rate));
            }
        }

        var sellerAddress = reads.Provide(EInvoiceSlots.ElectronicAddress, new EInvoiceElectronicAddressRequest(company.Country, seller.RegistrationNumber, seller.VatNumber));
        var buyerAddress = reads.Provide(
            EInvoiceSlots.ElectronicAddress,
            new EInvoiceElectronicAddressRequest(EInvoiceBuilder.BuyerCountry(buyer.VatNumber, company.Country), buyer.RegistrationNumber, buyer.VatNumber));
        return new EInvoiceBuildContext(company.Country, vatCodes, sellerAddress, buyerAddress, buyerCountry);
    }

    private static Dictionary<string, TaxCategoryState> TaxCategories(IEnumerable<PostedTaxLine> taxLines, IReadContext reads)
    {
        var categories = new Dictionary<string, TaxCategoryState>(StringComparer.Ordinal);
        foreach (var code in taxLines.Select(t => t.Category).Distinct(StringComparer.Ordinal))
        {
            if (reads.Get<TaxCategoryState>(FinanceStreams.TaxCategory(reads.Context.Company, code)) is { } category)
            {
                categories[code] = category;
            }
        }

        return categories;
    }

    /// <summary>The payment reference issued on the invoice's open item; null without one or without the payments module.</summary>
    private static string? PaymentReference(string documentNo, IReadContext reads)
    {
        try
        {
            return reads.Get<OpenItemState>(PaymentStreams.OpenItem(reads.Context.Company, documentNo))?.Item.PaymentReference;
        }
        catch (InvalidOperationException)
        {
            return null; // the payments module is not installed, so the kernel does not know its category
        }
    }

    private static int CurrencyDecimals(CompanyState company, string currency, IReadContext reads) =>
        string.Equals(currency, company.BaseCurrency, StringComparison.Ordinal)
            ? company.BaseCurrencyDecimals
            : reads.Get<CurrencyState>(FinanceStreams.Currency(reads.Context.Company, currency))?.Decimals ?? 2;

    private static bool IsPending(OutboundEInvoiceState? state, int attempt) =>
        state is { Attempts.Count: > 0 } && state.Attempts[^1] is { Status: OutboundEInvoiceStatus.Requested } pending && pending.Attempt == attempt;

    private static TypedError AttemptNotPending(string documentNo, int attempt) => new(
        EInvoiceErrors.AttemptNotPending,
        string.Create(CultureInfo.InvariantCulture, $"Attempt {attempt} of {documentNo} is not the one being sent."),
        "attempt",
        "attempt-pending");

    internal static TypedError NotSetUp() => new(
        EInvoiceErrors.NotSetUp,
        "The company has not set e-invoicing up.",
        null,
        "e-invoicing-set-up",
        new SuggestedCommand(Name<SetUpEInvoicing>(), "Choose the channel and format the company sends and receives e-invoices with."));

    private static OutboundEInvoiceStatus Status(EInvoiceDeliveryState state) =>
        state == EInvoiceDeliveryState.Delivered ? OutboundEInvoiceStatus.Delivered : OutboundEInvoiceStatus.ReceiverRejected;

    private static string Names(IEnumerable<string> codes)
    {
        var list = codes.ToArray();
        return list.Length == 0 ? "none" : string.Join(", ", list);
    }

    // ---- Receiving (N37–N48) ---------------------------------------------------------------------------------------

    public static Decision Receive(ReceiveEInvoice c, IReadContext reads)
    {
        var company = reads.Context.Company;
        if (!ContentStore.IsSha256(c.ContentSha256))
        {
            return Decision.Refuse(new TypedError(EInvoiceErrors.FieldInvalid, "The file's hash must be a SHA-256 in 64 lowercase hex characters.", "contentSha256", "sha256"));
        }

        if (c.InboundId == Guid.Empty)
        {
            return Decision.Refuse(new TypedError(EInvoiceErrors.FieldInvalid, "An inbound e-invoice needs an id.", "inboundId", "id-required"));
        }

        // A hand-on from the inbox (spec inbox-hand-on IN67): channel "inbox" is reserved for it, its message id and
        // inbound id are the item's, and the item is new, of kind e-invoice and this file.
        if (HandOnErrors(c, reads) is { Count: > 0 } handOn)
        {
            return Decision.Refuse(handOn);
        }

        var stream = EInvoicingStreams.Inbound(company, c.InboundId);
        if (reads.Get<InboundEInvoiceState>(stream) is not null)
        {
            return Decision.Refuse(new TypedError(
                EInvoiceErrors.InboundExists, $"An inbound e-invoice {c.InboundId:D} exists already.", "inboundId", "inbound-id-unique"));
        }

        var errors = new List<TypedError>();
        if (reads.Get<InboundIndexRow>(EInvoicingStreams.InboundByHash(company, c.ContentSha256)) is { InboundId: { } sameFile })
        {
            errors.Add(new TypedError(
                EInvoiceErrors.DuplicateFile, $"The same file was received before as {sameFile:D}.", "contentSha256", "file-once"));
        }

        // Free text is never kept for decisions (design rule 7): invoice notes are dropped whatever the parser kept.
        var invoice = c.Invoice is null ? null : c.Invoice with { Notes = [] };
        if (invoice is not null && NumberHolder(company, invoice, c.InboundId, reads) is { } holder)
        {
            errors.Add(DuplicateNumber(holder));
        }

        // An e-invoice handed on from an item whose sender is not authenticated (mail that did not pass DMARC, or a file
        // uploaded by an agent or service rather than a person) may come from anyone: no vendor is matched from its seller
        // identifiers, and it is received with a problem a person sees (spec inbox-hand-on IN98, IN107, IN108).
        var unauthenticated = c.InboxItemId is { } fromItem
            && reads.Get<InboxItemState>(InboxStreams.Item(company, fromItem)) is { } handedOn
            && !InboxHandOn.SenderAuthenticated(handedOn);
        if (unauthenticated && c.VendorId is not null)
        {
            errors.Add(new TypedError(
                EInvoiceErrors.SenderNotAuthenticated,
                "The sender of this file is not authenticated (a mail that did not pass DMARC, or a file uploaded by an agent or service rather than a person), so no vendor is matched from its seller identifiers.",
                "vendorId",
                "vendor-from-authenticated-sender"));
        }
        else if (c.VendorId is { } vendorId)
        {
            if (reads.Get<VendorState>(PurchaseStreams.Vendor(company, vendorId)) is not { } vendor)
            {
                errors.Add(VendorNotFound(vendorId));
            }
            else if (invoice is null || !VendorMatcher.Agrees(invoice.Seller, Candidate(vendor)))
            {
                errors.Add(new TypedError(
                    EInvoiceErrors.VendorMismatch,
                    $"Vendor {vendor.Name} is not identified by the seller's registration or VAT number.",
                    "vendorId",
                    "vendor-identifies-seller"));
            }
        }

        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        var (received, suggested) = ReceivedFields(invoice, c.ParseProblems, reads);
        IEnumerable<EInvoiceProblem> problems = received;
        if (unauthenticated)
        {
            problems = problems.Append(new EInvoiceProblem(
                EInvoiceErrors.SenderNotAuthenticated, "The sender of this file is not authenticated: a mail that did not pass DMARC, or a file uploaded by an agent or service rather than a person. Check it and assign the vendor yourself.", null, "sender-authenticated"));
        }

        var decision = Decision.Emit(stream, new EInvoiceReceived(
            c.InboundId, c.Channel, c.MessageId, c.ContentSha256, c.Length, invoice is null ? null : c.Format, invoice, [.. problems], c.PdfSha256, c.VendorId, suggested, c.InboxItemId));

        // The item is done in the same commit, linking to the inbound e-invoice (spec inbox-hand-on open question 4).
        if (c.InboxItemId is { } item)
        {
            var completion = InboxHandOn.Completion(company, item, stream);
            decision = decision.AndEmit(completion.Stream, completion.Event);
        }

        return decision;
    }

    /// <summary>
    /// The refusals of a receive that names an inbox item, or claims the inbox channel without one (spec inbox-hand-on
    /// IN67): the channel is <see cref="EInvoiceInboxWorker.ChannelCode"/>, the message id the item id, the inbound id the
    /// item's (<see cref="EInvoiceInboxWorker.InboundId"/>); then the item's own check (<see cref="InboxHandOn.Check(IReadContext, Guid, string?, string)"/>).
    /// </summary>
    private static List<TypedError> HandOnErrors(ReceiveEInvoice c, IReadContext reads)
    {
        var errors = new List<TypedError>();
        if (c.InboxItemId is not { } item)
        {
            if (c.Channel == EInvoiceInboxWorker.ChannelCode)
            {
                errors.Add(InboxHandOn.Mismatch("inboxItemId", $"The channel '{EInvoiceInboxWorker.ChannelCode}' is reserved for e-invoices handed on from an inbox item; name the item."));
            }

            return errors;
        }

        if (c.Channel != EInvoiceInboxWorker.ChannelCode)
        {
            errors.Add(InboxHandOn.Mismatch("channel", $"An e-invoice handed on from an inbox item comes through the channel '{EInvoiceInboxWorker.ChannelCode}'."));
        }

        if (c.MessageId != item.ToString("D"))
        {
            errors.Add(InboxHandOn.Mismatch("messageId", "The message id of an e-invoice handed on from an inbox item is the item's id."));
        }

        if (c.InboundId != EInvoiceInboxWorker.InboundId(reads.Context.Tenant, reads.Context.Company, item))
        {
            errors.Add(InboxHandOn.Mismatch("inboundId", "An inbox item becomes the inbound e-invoice whose id is derived from it."));
        }

        if (errors.Count == 0 && InboxHandOn.Check(reads, item, c.ContentSha256, InboundKinds.EInvoice) is { } itemError)
        {
            errors.Add(itemError);
        }

        return errors;
    }

    /// <summary>
    /// Records a file whose seller number another open inbound e-invoice holds, as a <c>duplicate</c> pointing at it
    /// (spec N80–N82, open questions 32–33). The holder is found here, by the seller's identifier and the number only.
    /// </summary>
    public static Decision RecordDuplicate(RecordDuplicateEInvoice c, IReadContext reads)
    {
        var company = reads.Context.Company;
        if (!ContentStore.IsSha256(c.ContentSha256))
        {
            return Decision.Refuse(new TypedError(EInvoiceErrors.FieldInvalid, "The file's hash must be a SHA-256 in 64 lowercase hex characters.", "contentSha256", "sha256"));
        }

        if (c.InboundId == Guid.Empty)
        {
            return Decision.Refuse(new TypedError(EInvoiceErrors.FieldInvalid, "An inbound e-invoice needs an id.", "inboundId", "id-required"));
        }

        var stream = EInvoicingStreams.Inbound(company, c.InboundId);
        if (reads.Get<InboundEInvoiceState>(stream) is not null)
        {
            return Decision.Refuse(new TypedError(
                EInvoiceErrors.InboundExists, $"An inbound e-invoice {c.InboundId:D} exists already.", "inboundId", "inbound-id-unique"));
        }

        var errors = new List<TypedError>();
        if (reads.Get<InboundIndexRow>(EInvoicingStreams.InboundByHash(company, c.ContentSha256)) is { InboundId: { } sameFile })
        {
            errors.Add(new TypedError(
                EInvoiceErrors.DuplicateFile, $"The same file was received before as {sameFile:D}.", "contentSha256", "file-once"));
        }

        // Free text is never kept for decisions (design rule 7): invoice notes are dropped whatever the parser kept.
        var invoice = c.Invoice is null ? null : c.Invoice with { Notes = [] };
        var holder = invoice is null ? null : NumberHolder(company, invoice, c.InboundId, reads);
        if (holder is null)
        {
            errors.Add(new TypedError(
                EInvoiceErrors.NotADuplicate,
                "No open inbound e-invoice holds the seller's invoice number (BT-1); record the file as received.",
                "invoice.number",
                "duplicate-of-held-number",
                new SuggestedCommand(Name<ReceiveEInvoice>(), "Record the file as a received e-invoice.")));
        }

        if (c.VendorId is { } vendorId)
        {
            if (reads.Get<VendorState>(PurchaseStreams.Vendor(company, vendorId)) is not { } vendor)
            {
                errors.Add(VendorNotFound(vendorId));
            }
            else if (invoice is null || !VendorMatcher.Agrees(invoice.Seller, Candidate(vendor)))
            {
                errors.Add(new TypedError(
                    EInvoiceErrors.VendorMismatch,
                    $"Vendor {vendor.Name} is not identified by the seller's registration or VAT number.",
                    "vendorId",
                    "vendor-identifies-seller"));
            }
        }

        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        var (problems, suggested) = ReceivedFields(invoice, c.ParseProblems, reads);
        return Decision.Emit(stream, new EInvoiceDuplicateReceived(
            c.InboundId, c.Channel, c.MessageId, c.ContentSha256, c.Length, c.Format, invoice!, problems, c.PdfSha256, c.VendorId, suggested, holder!.Value));
    }

    /// <summary>
    /// A person receives a duplicate anyway (spec N85, open question 34): refused while another open inbound e-invoice
    /// holds the number, so the number is never held twice.
    /// </summary>
    public static Decision AcceptDuplicate(AcceptDuplicateEInvoice c, IReadContext reads)
    {
        if (NeedsPerson(reads, "inboundId") is { } person)
        {
            return Decision.Refuse(person);
        }

        var company = reads.Context.Company;
        var errors = new List<TypedError>();
        if (string.IsNullOrWhiteSpace(c.Reason))
        {
            errors.Add(ReasonRequired());
        }

        var state = reads.Get<InboundEInvoiceState>(EInvoicingStreams.Inbound(company, c.InboundId));
        if (state is null)
        {
            errors.Add(InboundNotFound(c.InboundId));
        }
        else if (state.Status != InboundEInvoiceStatus.Duplicate)
        {
            errors.Add(new TypedError(
                EInvoiceErrors.NotADuplicate,
                $"Inbound e-invoice {c.InboundId:D} is not a duplicate.",
                "inboundId",
                "accept-duplicate",
                state.Status == InboundEInvoiceStatus.Discarded ? new SuggestedCommand(Name<ReopenInboundEInvoice>(), "Reopen it first.") : null));
        }
        else if (state.Received.Invoice is { } invoice && NumberHolder(company, invoice, c.InboundId, reads) is { } holder)
        {
            errors.Add(new TypedError(
                EInvoiceErrors.DuplicateNumber,
                $"Inbound e-invoice {holder:D} still holds the seller's invoice number (BT-1); discard it first.",
                "invoice.number",
                "seller-number-once",
                new SuggestedCommand(Name<DiscardInboundEInvoice>(), "Discard the inbound e-invoice that holds the number.")));
        }

        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        // The accepted one takes the number, so the event names the number's row and the row lists it (open question 39).
        var accepted = state!.Received.Invoice is { } held ? EInvoicingStreams.InboundByNumberKey(company, held.Seller, held.Number) : null;
        return Decision.Emit(EInvoicingStreams.Inbound(company, c.InboundId), new InboundEInvoiceDuplicateAccepted(c.InboundId, c.Reason.Trim(), accepted));
    }

    /// <summary>What a received or duplicate file carries besides the file: the parser's and the rules' problems, and per line the suggested tax category.</summary>
    private static (EInvoiceProblem[] Problems, string?[] Suggested) ReceivedFields(EInvoice? invoice, IReadOnlyList<EInvoiceProblem>? parseProblems, IReadContext reads)
    {
        var problems = (parseProblems ?? []).Concat(invoice is null ? [] : EInvoiceRules.AsProblems(EInvoiceRules.Check(invoice))).ToArray();
        var suggested = invoice is null
            ? []
            : invoice.Lines.Select(l => reads.Provide(EInvoiceSlots.PurchaseTaxCategory, new EInvoicePurchaseTaxCategoryRequest(l.Vat.Code, l.Vat.Rate))).ToArray();
        return (problems, suggested);
    }

    /// <summary>
    /// The inbound e-invoice other than <paramref name="self"/> that holds the seller's number: of every e-invoice the
    /// number's row lists (received or recorded as a duplicate), the one that is received, needs attention, unreadable or
    /// converted. A discarded one has let the number go and a duplicate never held it; receiving, reopening and
    /// accepting are refused while another holds it, so at most one does (open questions 11, 33).
    /// </summary>
    private static Guid? NumberHolder(CompanyId company, EInvoice invoice, Guid self, IReadContext reads)
    {
        if (EInvoicingStreams.InboundByNumber(company, invoice.Seller, invoice.Number) is not { } key || reads.Get<InboundIndexRow>(key) is not { } row)
        {
            return null;
        }

        foreach (var candidate in row.Listed().Where(id => id != self))
        {
            if (reads.Get<InboundEInvoiceState>(EInvoicingStreams.Inbound(company, candidate)) is { Status: not (InboundEInvoiceStatus.Discarded or InboundEInvoiceStatus.Duplicate) })
            {
                return candidate;
            }
        }

        return null;
    }

    private static TypedError DuplicateNumber(Guid holder) => new(
        EInvoiceErrors.DuplicateNumber,
        $"The seller's invoice number (BT-1) was received before as {holder:D}.",
        "invoice.number",
        "seller-number-once");

    // ---- From an inbound e-invoice to a purchase invoice (N49–N57) --------------------------------------------------

    public static Decision AssignVendor(AssignInboundEInvoiceVendor c, IReadContext reads)
    {
        if (NeedsPerson(reads, "inboundId") is { } person)
        {
            return Decision.Refuse(person);
        }

        var company = reads.Context.Company;
        if (Open(c.InboundId, reads, out var state) is { } closed)
        {
            return Decision.Refuse(closed);
        }

        if (reads.Get<VendorState>(PurchaseStreams.Vendor(company, c.VendorId)) is not { } vendor)
        {
            return Decision.Refuse(VendorNotFound(c.VendorId));
        }

        if (state!.Received.Invoice is { } invoice && VendorMatcher.Contradicts(invoice.Seller, Candidate(vendor)))
        {
            return Decision.Refuse(new TypedError(
                EInvoiceErrors.VendorMismatch,
                $"Vendor {vendor.Name}'s registration or VAT number differs from the seller's.",
                "vendorId",
                "vendor-identifies-seller"));
        }

        return Decision.Emit(EInvoicingStreams.Inbound(company, c.InboundId), new InboundEInvoiceVendorAssigned(c.InboundId, c.VendorId));
    }

    public static Decision Propose(ProposeInboundPurchaseInvoice c, IReadContext reads)
    {
        var company = reads.Context.Company;
        if (Open(c.InboundId, reads, out var state) is { } closed)
        {
            return Decision.Refuse(closed);
        }

        if (state!.Received.Invoice is not { } invoice)
        {
            return Decision.Refuse(Unreadable("inboundId"));
        }

        var lines = c.Lines ?? [];
        var numbers = lines.Select(l => l?.LineNo ?? 0).ToArray();
        if (lines.Any(l => l is null) || numbers.Length != invoice.Lines.Count || !numbers.Order().SequenceEqual(Enumerable.Range(1, invoice.Lines.Count)))
        {
            return Decision.Refuse(new TypedError(
                EInvoiceErrors.ProposalLinesInvalid,
                string.Create(CultureInfo.InvariantCulture, $"Propose each of the {invoice.Lines.Count} received lines exactly once, by its line number from 1."),
                "lines",
                "each-line-once"));
        }

        var errors = new List<TypedError>();
        for (var i = 0; i < lines.Count; i++)
        {
            var at = string.Create(CultureInfo.InvariantCulture, $"lines[{i}]");
            if (PostingSetup.DirectPostingAccount(company, lines[i].Account ?? "", at + ".account", reads).Error is { } accountError)
            {
                errors.Add(accountError);
            }

            if (!IsCode(lines[i].TaxCategory) || reads.Get<TaxCategoryState>(FinanceStreams.TaxCategory(company, lines[i].TaxCategory)) is null)
            {
                errors.Add(new TypedError(
                    FinanceErrors.TaxCategoryNotFound, $"Tax category '{lines[i].TaxCategory}' does not exist.", at + ".taxCategory", "tax-category-exists"));
            }
        }

        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        return Decision.Emit(EInvoicingStreams.Inbound(company, c.InboundId), new InboundPurchaseInvoiceProposed(c.InboundId, [.. lines.OrderBy(l => l.LineNo)]));
    }

    public static Decision Discard(DiscardInboundEInvoice c, IReadContext reads)
    {
        if (NeedsPerson(reads, "inboundId") is { } person)
        {
            return Decision.Refuse(person);
        }

        var errors = new List<TypedError>();
        if (string.IsNullOrWhiteSpace(c.Reason))
        {
            errors.Add(ReasonRequired());
        }

        if (Open(c.InboundId, reads, out _) is { } closed)
        {
            errors.Add(closed);
        }

        return errors.Count > 0
            ? Decision.Refuse(errors)
            : Decision.Emit(EInvoicingStreams.Inbound(reads.Context.Company, c.InboundId), new InboundEInvoiceDiscarded(c.InboundId, c.Reason.Trim()));
    }

    public static Decision Reopen(ReopenInboundEInvoice c, IReadContext reads)
    {
        if (NeedsPerson(reads, "inboundId") is { } person)
        {
            return Decision.Refuse(person);
        }

        var company = reads.Context.Company;
        var errors = new List<TypedError>();
        if (string.IsNullOrWhiteSpace(c.Reason))
        {
            errors.Add(ReasonRequired());
        }

        var state = reads.Get<InboundEInvoiceState>(EInvoicingStreams.Inbound(company, c.InboundId));
        if (state is null)
        {
            errors.Add(InboundNotFound(c.InboundId));
        }
        else if (state.Status != InboundEInvoiceStatus.Discarded)
        {
            errors.Add(new TypedError(EInvoiceErrors.NotDiscarded, $"Inbound e-invoice {c.InboundId:D} is not discarded.", "inboundId", "reopen-discarded"));
        }
        else if (state.DuplicateOf is null
            && state.Received.Invoice is { } invoice
            && NumberHolder(company, invoice, c.InboundId, reads) is { } holder)
        {
            // The same number was received (or accepted) meanwhile: that e-invoice holds it now. A reopened duplicate is
            // a duplicate again and never held the number, so it is not refused (open question 34).
            errors.Add(DuplicateNumber(holder));
        }

        return errors.Count > 0
            ? Decision.Refuse(errors)
            : Decision.Emit(EInvoicingStreams.Inbound(company, c.InboundId), new InboundEInvoiceReopened(c.InboundId, c.Reason.Trim()));
    }

    /// <summary>
    /// Checks the link of <c>purchase.post-invoice</c> to an inbound e-invoice before the purchase handler runs (spec N52–N55,
    /// open question 9): a person, an open readable invoice, its vendor, number and currency. The total is checked by the
    /// contributor, which sees the posted amounts.
    /// </summary>
    internal sealed class PurchaseInvoiceValidator : ICommandValidator<PostPurchaseInvoice>
    {
        public IEnumerable<TypedError> Validate(PostPurchaseInvoice command, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(command);
            ArgumentNullException.ThrowIfNull(reads);
            if (command.InboundEInvoiceId is not { } inboundId)
            {
                return [];
            }

            if (NeedsPerson(reads, "inboundEInvoiceId") is { } person)
            {
                return [person];
            }

            var company = reads.Context.Company;
            var state = reads.Get<InboundEInvoiceState>(EInvoicingStreams.Inbound(company, inboundId));
            if (state is null)
            {
                return [InboundNotFound(inboundId, "inboundEInvoiceId")];
            }

            if (state.Status is InboundEInvoiceStatus.Converted or InboundEInvoiceStatus.Discarded)
            {
                return [Closed(state, "inboundEInvoiceId")];
            }

            if (state.Status == InboundEInvoiceStatus.Duplicate)
            {
                return
                [
                    new TypedError(
                        EInvoiceErrors.InboundDuplicate,
                        $"The inbound e-invoice repeats the invoice number {state.DuplicateOf:D} holds; receive it anyway first.",
                        "inboundEInvoiceId",
                        "inbound-not-duplicate",
                        new SuggestedCommand(Name<AcceptDuplicateEInvoice>(), "Receive the duplicate anyway once the other one is discarded.")),
                ];
            }

            if (state.Received.Invoice is not { } invoice)
            {
                return [Unreadable("inboundEInvoiceId")];
            }

            if (invoice.Kind != EInvoiceKind.Invoice)
            {
                return
                [
                    new TypedError(
                        EInvoiceErrors.InboundNotAnInvoice,
                        "The inbound e-invoice is a credit note; purchase credit memos credit a posted invoice in full.",
                        "inboundEInvoiceId",
                        "inbound-is-invoice"),
                ];
            }

            var errors = new List<TypedError>();
            if (state.VendorId is { } assigned)
            {
                if (assigned != command.VendorId)
                {
                    errors.Add(VendorMismatch());
                }
            }
            else if (reads.Get<VendorState>(PurchaseStreams.Vendor(company, command.VendorId)) is { } vendor && !VendorMatcher.Agrees(invoice.Seller, Candidate(vendor)))
            {
                errors.Add(VendorMismatch());
            }

            if (EInvoicingStreams.NumberKey(command.VendorInvoiceNo) != EInvoicingStreams.NumberKey(invoice.Number))
            {
                errors.Add(new TypedError(
                    EInvoiceErrors.InboundNumberMismatch,
                    "The vendor's invoice number is not the e-invoice's number (BT-1).",
                    "vendorInvoiceNo",
                    "inbound-number"));
            }

            var baseCurrency = reads.Use<CompanyState, string?>(FinanceStreams.Company(company), s => s?.BaseCurrency);
            var currency = string.IsNullOrWhiteSpace(command.Currency) ? baseCurrency : command.Currency;
            if (!string.Equals(currency, invoice.Currency, StringComparison.Ordinal))
            {
                errors.Add(new TypedError(
                    EInvoiceErrors.InboundCurrencyMismatch, "The currency is not the e-invoice's currency (BT-5).", "currency", "inbound-currency"));
            }

            return errors;
        }

        private static TypedError VendorMismatch() => new(
            EInvoiceErrors.InboundVendorMismatch,
            "Post the e-invoice for the vendor the seller's registration or VAT number identifies.",
            "vendorId",
            "inbound-vendor");
    }

    // ---- Auto-send is decided at posting (§5a, N104–N111) -----------------------------------------------------------

    /// <summary>The state of an auto-send marker stream: the marker (one per posted document).</summary>
    internal static EInvoiceAutoSendRequested? FoldAutoSend(EInvoiceAutoSendRequested? state, Event @event) => @event as EInvoiceAutoSendRequested ?? state;

    /// <summary>
    /// The marker a posting carries when the company's setup, as the posting reads it (a recorded read, so a setup change
    /// before commit reruns the posting), has <c>autoSend</c> on; none otherwise. Pure: it never asks the channel and
    /// never refuses the posting.
    /// </summary>
    private static Contribution MarkAutoSend(string documentType, string documentNo, IReadContext reads)
    {
        var company = reads.Context.Company;
        if (reads.Get<EInvoicingSetup>(EInvoicingStreams.Setup(company)) is not { AutoSend: true } setup)
        {
            return Contribution.None;
        }

        var marker = new EInvoiceAutoSendRequested(documentType, documentNo, setup.Version);
        return new Contribution([new EmittedEvent(EInvoicingStreams.AutoSend(company, documentType, documentNo), marker)], [], []);
    }

    /// <summary>The refusal to send a document that was issued elsewhere under <paramref name="issuedNo"/>.</summary>
    private static TypedError IssuedElsewhere(string documentNo, string issuedNo) => new(
        EInvoiceErrors.IssuedElsewhere,
        $"{documentNo} was issued elsewhere as {issuedNo}, so New Day does not send it as an e-invoice.",
        "documentNo",
        "issued-here",
        args: ErrorArgs.Of(("documentNo", documentNo), ("issuedNo", issuedNo)));

    /// <summary>The issued number of a posted sales invoice or credit memo, or null when it is issued under ours.</summary>
    private static string? IssuedNoOf(string documentType, string documentNo, IReadContext reads)
    {
        var company = reads.Context.Company;
        return documentType switch
        {
            EInvoiceDocumentTypes.SalesInvoice => reads.Get<SalesInvoiceState>(SalesStreams.Invoice(company, documentNo))?.Invoice.IssuedNo,
            EInvoiceDocumentTypes.SalesCreditMemo => reads.Get<SalesCreditMemoState>(SalesStreams.CreditMemo(company, documentNo))?.CreditMemo.IssuedNo,
            _ => null,
        };
    }

    /// <summary>
    /// The credit memo whose internal-correction mark covers the document: the credit memo itself, or the credit memo of
    /// the invoice, when it is marked; null otherwise (spec annex-internal-pairs decision 5).
    /// </summary>
    private static string? MarkedPairOf(string documentType, string documentNo, IReadContext reads)
    {
        var company = reads.Context.Company;
        var creditMemoNo = documentType switch
        {
            EInvoiceDocumentTypes.SalesCreditMemo => documentNo,
            EInvoiceDocumentTypes.SalesInvoice => reads.Get<SalesInvoiceState>(SalesStreams.Invoice(company, documentNo))?.CreditMemoNo,
            _ => null,
        };
        return creditMemoNo is not null && reads.Get<SalesCreditMemoState>(SalesStreams.CreditMemo(company, creditMemoNo)) is { InternalCorrection: true }
            ? creditMemoNo
            : null;
    }

    /// <summary>
    /// True when New Day's records show the document e-invoiced (spec annex-internal-pairs decision 3): an attempt sent
    /// (whatever its delivery status) or an attempt requested and not ended. A failed attempt does not count, nor does a
    /// pending automatic send (review M1): once the pair is marked, the worker's <c>e-invoice.send</c> is refused
    /// <see cref="EInvoiceErrors.InternalCorrectionMarked"/>, which the worker takes as done.
    /// </summary>
    private static bool EInvoiced(string documentType, string documentNo, IReadContext reads) =>
        reads.Get<OutboundEInvoiceState>(EInvoicingStreams.Outbound(reads.Context.Company, documentType, documentNo)) is { } outbound
        && outbound.Attempts.Any(a => a.Status != OutboundEInvoiceStatus.Failed);

    /// <summary>
    /// Refuses <c>sales.mark-internal-correction</c> when the invoice or the credit memo was e-invoiced (spec
    /// annex-internal-pairs decision 3, AP13): this module owns the outbound e-invoice streams. A credit memo
    /// that does not exist or credits no invoice is left to the sales handler.
    /// </summary>
    internal sealed class InternalCorrectionValidator : ICommandValidator<MarkSalesInternalCorrection>
    {
        public IEnumerable<TypedError> Validate(MarkSalesInternalCorrection command, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(command);
            ArgumentNullException.ThrowIfNull(reads);
            if (string.IsNullOrWhiteSpace(command.CreditMemoNo)
                || reads.Get<SalesCreditMemoState>(SalesStreams.CreditMemo(reads.Context.Company, command.CreditMemoNo)) is not { CreditMemo.InvoiceNo: { } invoiceNo } memo)
            {
                return [];
            }

            foreach (var (type, no) in new[] { (EInvoiceDocumentTypes.SalesInvoice, invoiceNo), (EInvoiceDocumentTypes.SalesCreditMemo, memo.CreditMemo.No) })
            {
                if (EInvoiced(type, no, reads))
                {
                    return
                    [
                        new TypedError(
                            EInvoiceErrors.InternalCorrectionEInvoiced,
                            $"{no} was sent or is being sent as an e-invoice, so the pair cannot be marked an internal correction.",
                            "creditMemoNo",
                            "internal-correction-not-e-invoiced",
                            args: ErrorArgs.Of(("document", no))),
                    ];
                }
            }

            return [];
        }
    }

    /// <summary>Marks a posted sales invoice for auto-send (N104); never one issued elsewhere (review of #409, M1).</summary>
    internal sealed class InvoiceAutoSendContributor : IContributor<PostSalesInvoice>
    {
        public Contribution Contribute(PostSalesInvoice command, Decision decision, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(decision);
            ArgumentNullException.ThrowIfNull(reads);
            return decision.Events.Select(e => e.Event).OfType<SalesInvoicePosted>().FirstOrDefault() is { IssuedNo: null } invoice
                ? MarkAutoSend(EInvoiceDocumentTypes.SalesInvoice, invoice.No, reads)
                : Contribution.None;
        }
    }

    /// <summary>Marks a posted sales credit memo for auto-send (N104); never one issued elsewhere (review of #409, M1).</summary>
    internal sealed class CreditMemoAutoSendContributor : IContributor<PostSalesCreditMemo>
    {
        public Contribution Contribute(PostSalesCreditMemo command, Decision decision, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(decision);
            ArgumentNullException.ThrowIfNull(reads);
            return decision.Events.Select(e => e.Event).OfType<SalesCreditMemoPosted>().FirstOrDefault() is { IssuedNo: null } memo
                ? MarkAutoSend(EInvoiceDocumentTypes.SalesCreditMemo, memo.No, reads)
                : Contribution.None;
        }
    }

    /// <summary>Marks the inbound e-invoice converted in the posting's commit, once the posted total is known to be its total.</summary>
    internal sealed class PurchaseInvoiceContributor : IContributor<PostPurchaseInvoice>
    {
        public Contribution Contribute(PostPurchaseInvoice command, Decision decision, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(command);
            ArgumentNullException.ThrowIfNull(decision);
            ArgumentNullException.ThrowIfNull(reads);
            if (command.InboundEInvoiceId is not { } inboundId || decision.Events.Select(e => e.Event).OfType<PurchaseInvoicePosted>().FirstOrDefault() is not { } posted)
            {
                return Contribution.None;
            }

            var stream = EInvoicingStreams.Inbound(reads.Context.Company, inboundId);
            if (reads.Get<InboundEInvoiceState>(stream)?.Received.Invoice is not { } invoice)
            {
                return new Contribution([], [], [InboundNotFound(inboundId, "inboundEInvoiceId")]);
            }

            if (posted.Total != invoice.Totals.TaxInclusive)
            {
                return new Contribution([], [], [new TypedError(
                    EInvoiceErrors.InboundTotalMismatch,
                    "The lines' total with VAT is not the e-invoice's total with VAT (BT-112).",
                    "lines",
                    "inbound-total")]);
            }

            return new Contribution([new EmittedEvent(stream, new InboundEInvoiceConverted(inboundId, posted.No, posted.VendorId))], [], []);
        }
    }

    private static TypedError? NeedsPerson(IReadContext reads, string field) =>
        reads.Context.Actor.Kind == ActorKind.Person
            ? null
            : new TypedError(
                EInvoiceErrors.NeedsPerson,
                "Only a signed-in person may do this with a received e-invoice; an agent may propose a purchase invoice.",
                field,
                "person-decides");

    /// <summary>The error when the inbound e-invoice does not exist or is converted or discarded; null when it is open.</summary>
    private static TypedError? Open(Guid inboundId, IReadContext reads, out InboundEInvoiceState? state)
    {
        state = reads.Get<InboundEInvoiceState>(EInvoicingStreams.Inbound(reads.Context.Company, inboundId));
        return state is null
            ? InboundNotFound(inboundId)
            : state.Status is InboundEInvoiceStatus.Converted or InboundEInvoiceStatus.Discarded ? Closed(state, "inboundId") : null;
    }

    private static TypedError Closed(InboundEInvoiceState state, string field) => new(
        EInvoiceErrors.InboundClosed,
        state.Status == InboundEInvoiceStatus.Converted
            ? $"Inbound e-invoice {state.InboundId:D} is posted as {state.PurchaseInvoiceNo} already."
            : $"Inbound e-invoice {state.InboundId:D} is discarded.",
        field,
        "inbound-open",
        state.Status == InboundEInvoiceStatus.Discarded ? new SuggestedCommand(Name<ReopenInboundEInvoice>(), "Reopen it first.") : null);

    private static TypedError InboundNotFound(Guid inboundId, string field = "inboundId") =>
        new(EInvoiceErrors.InboundNotFound, $"No inbound e-invoice {inboundId:D} exists.", field, "inbound-exists");

    private static TypedError Unreadable(string field) =>
        new(EInvoiceErrors.InboundUnreadable, "The received file could not be read, so it has no fields to post.", field, "inbound-readable");

    private static TypedError VendorNotFound(Guid vendorId) =>
        new(EInvoiceErrors.VendorNotFound, $"No vendor {vendorId:D} exists.", "vendorId", "vendor-exists");

    private static TypedError ReasonRequired() => new(EInvoiceErrors.ReasonRequired, "Give a reason.", "reason", "reason-required");

    private static VendorCandidate Candidate(VendorState vendor) => new(vendor.VendorId, vendor.RegistrationNumber, vendor.VatNumber);

    private static bool IsCode(string? code) => !string.IsNullOrWhiteSpace(code) && !code.Contains('/', StringComparison.Ordinal);

    private static string Text(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);

    // ---- Folds -------------------------------------------------------------------------------------------------------

    /// <summary>The fold of an outgoing e-invoice's stream.</summary>
    internal static OutboundEInvoiceState? FoldOutbound(OutboundEInvoiceState? state, Event @event)
    {
        switch (@event)
        {
            case EInvoiceSendRequested requested:
                var asked = state ?? Empty(requested.DocumentType, requested.DocumentNo);
                var attempt = new OutboundEInvoiceAttempt(requested.Attempt, requested.Channel, requested.Format, requested.Reason, OutboundEInvoiceStatus.Requested, null, null, null, null, requested.Environment);
                return asked with { Status = OutboundEInvoiceStatus.Requested, Attempts = [.. asked.Attempts, attempt], Refusal = [], Invoice = requested.Invoice };
            case EInvoiceSent sent when state is not null:
                return Update(state, sent.Attempt, a => a with { Status = OutboundEInvoiceStatus.Sent, ContentSha256 = sent.ContentSha256, MessageId = sent.MessageId, Environment = sent.Environment, AlreadySent = sent.AlreadySent, Detail = sent.Detail, SendDetail = sent.Detail });
            case EInvoiceSendFailed failed when state is not null:
                return Update(state, failed.Attempt, a => a with { Status = OutboundEInvoiceStatus.Failed, Error = new EInvoiceProblem(failed.Code, failed.Message, failed.Field, failed.Rule) });
            case EInvoiceDeliveryStatusRecorded delivery when state is not null:
                // A report clears the error an unconfirmed attempt had (decision 53); a sent attempt has none. One without a detail
                // leaves the operator's words of the send, not those of an earlier report.
                return Update(state, delivery.Attempt, a => a with { Status = Status(delivery.Status), Detail = delivery.Detail ?? a.SendDetail, Error = null });
            case EInvoiceDeliveryUnconfirmed unconfirmed when state is not null:
                return Update(
                    state,
                    unconfirmed.Attempt,
                    a => a with { Status = OutboundEInvoiceStatus.Unconfirmed, Error = new EInvoiceProblem(EInvoiceErrors.DeliveryUnconfirmed, EInvoiceTexts.DeliveryUnconfirmed(unconfirmed.Days)) });
            case EInvoiceAutoSendRefused refused:
                var refusing = state ?? Empty(refused.DocumentType, refused.DocumentNo);
                return refusing.Attempts.Count > 0 ? refusing : refusing with { Status = OutboundEInvoiceStatus.Refused, Refusal = [.. refused.Problems] };
            default:
                return state;
        }
    }

    private static OutboundEInvoiceState Empty(string documentType, string documentNo) => new(documentType, documentNo, OutboundEInvoiceStatus.Refused, [], [], null);

    private static OutboundEInvoiceState Update(OutboundEInvoiceState state, int attempt, Func<OutboundEInvoiceAttempt, OutboundEInvoiceAttempt> change)
    {
        var attempts = state.Attempts.Select(a => a.Attempt == attempt ? change(a) : a).ToArray();
        return state with { Attempts = attempts, Status = attempts.Length == 0 ? state.Status : attempts[^1].Status };
    }

    /// <summary>The fold of a received e-invoice's stream.</summary>
    internal static InboundEInvoiceState? FoldInbound(InboundEInvoiceState? state, Event @event) => @event switch
    {
        EInvoiceReceived received => new InboundEInvoiceState(received.InboundId, ReceivedStatus(received), received, received.VendorId, null, null, null),
        EInvoiceDuplicateReceived duplicate =>
            new InboundEInvoiceState(duplicate.InboundId, InboundEInvoiceStatus.Duplicate, AsReceived(duplicate), duplicate.VendorId, null, null, null, duplicate.DuplicateOf),
        InboundEInvoiceDuplicateAccepted when state is not null => state with { Status = ReceivedStatus(state.Received), DuplicateOf = null },
        InboundEInvoiceVendorAssigned assigned when state is not null => state with { VendorId = assigned.VendorId },
        InboundPurchaseInvoiceProposed proposed when state is not null => state with { Proposal = proposed.Lines },
        InboundEInvoiceDiscarded discarded when state is not null => state with { Status = InboundEInvoiceStatus.Discarded, DiscardReason = discarded.Reason },
        InboundEInvoiceReopened when state is not null =>
            state with { Status = state.DuplicateOf is null ? ReceivedStatus(state.Received) : InboundEInvoiceStatus.Duplicate, DiscardReason = null },
        InboundEInvoiceConverted converted when state is not null =>
            state with { Status = InboundEInvoiceStatus.Converted, PurchaseInvoiceNo = converted.PurchaseInvoiceNo, VendorId = converted.VendorId },
        _ => state,
    };

    /// <summary>Where a received e-invoice stands before anyone acted on it.</summary>
    internal static InboundEInvoiceStatus ReceivedStatus(EInvoiceReceived received) =>
        received.Invoice is null ? InboundEInvoiceStatus.Unreadable
        : received.Problems.Count > 0 ? InboundEInvoiceStatus.NeedsAttention
        : InboundEInvoiceStatus.Received;

    /// <summary>A duplicate as the received fields its state keeps (<see cref="InboundEInvoiceState.Received"/>).</summary>
    internal static EInvoiceReceived AsReceived(EInvoiceDuplicateReceived d) =>
        new(d.InboundId, d.Channel, d.MessageId, d.ContentSha256, d.Length, d.Format, d.Invoice, d.Problems, d.PdfSha256, d.VendorId, d.SuggestedTaxCategories);

    /// <summary>The events the hash index folds: a received file and a duplicate both hold their file hash (open question 33).</summary>
    internal static readonly Type[] HashEvents = [typeof(EInvoiceReceived), typeof(EInvoiceDuplicateReceived)];

    /// <summary>
    /// The events the number index folds: only e-invoices that take the number, a received one and an accepted duplicate
    /// (open question 39). A recorded duplicate never changes the row, so a flood of duplicate files cannot grow it (N102).
    /// </summary>
    internal static readonly Type[] NumberEvents = [typeof(EInvoiceReceived), typeof(InboundEInvoiceDuplicateAccepted)];

    /// <summary>The key of a received or duplicate file's hash row, from the inbound stream's company.</summary>
    internal static string? HashKey(StreamId stream, Event @event) =>
        EInvoicingStreams.CompanyOf(stream.Key) is { } company && Sha256Of(@event) is { } sha && ContentStore.IsSha256(sha)
            ? EInvoicingStreams.InboundByHashKey(company, sha)
            : null;

    /// <summary>The key of the seller number's row a received e-invoice or an accepted duplicate takes, within the inbound stream's company.</summary>
    internal static string? NumberRowKey(StreamId stream, Event @event) =>
        EInvoicingStreams.CompanyOf(stream.Key) is not { } company ? null
        : @event switch
        {
            EInvoiceReceived { Invoice: { } invoice } => EInvoicingStreams.InboundByNumberKey(company, invoice.Seller, invoice.Number),
            InboundEInvoiceDuplicateAccepted { NumberRow: { } key } when key.StartsWith(company.Value.ToString("D") + ":", StringComparison.Ordinal) => key,
            _ => null,
        };

    /// <summary>The hash row: the e-invoice that received the file (a received one or a duplicate).</summary>
    internal static InboundIndexRow? FoldHashRow(InboundIndexRow? row, SyncFoldInput input) => input.Event switch
    {
        EInvoiceReceived received => new InboundIndexRow(received.InboundId),
        EInvoiceDuplicateReceived duplicate => new InboundIndexRow(duplicate.InboundId),
        _ => row,
    };

    /// <summary>
    /// The number row: the latest e-invoice that took the number (received, or a duplicate accepted), and the earlier
    /// ones that held it, so a reopened earlier holder is still found (<see cref="InboundIndexRow.Listed"/>). Each entry
    /// took a receive of a new file with an open number slot or a person's accept, so the row stays small.
    /// </summary>
    internal static InboundIndexRow? FoldNumberRow(InboundIndexRow? row, SyncFoldInput input) => input.Event switch
    {
        EInvoiceReceived received => new InboundIndexRow(received.InboundId, With(row?.Others, row?.InboundId, received.InboundId)),
        InboundEInvoiceDuplicateAccepted accepted => new InboundIndexRow(accepted.InboundId, With(row?.Others, row?.InboundId, accepted.InboundId)),
        _ => row,
    };

    /// <summary>A list with <paramref name="add"/> appended once, never containing <paramref name="except"/>; null when empty.</summary>
    private static Guid[]? With(IReadOnlyList<Guid>? list, Guid? add, Guid? except)
    {
        var result = (list ?? []).Where(id => id != except).ToList();
        if (add is { } id && id != except && !result.Contains(id))
        {
            result.Add(id);
        }

        return result.Count == 0 ? null : [.. result];
    }

    private static string? Sha256Of(Event @event) => @event switch
    {
        EInvoiceReceived received => received.ContentSha256,
        EInvoiceDuplicateReceived duplicate => duplicate.ContentSha256,
        _ => null,
    };

}
