using System.Globalization;
using NewDay.Kernel;
using NewDay.Modules.Finance;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;

namespace NewDay.Modules.EInvoicing;

/// <summary>A problem of a received or refused e-invoice as records show it.</summary>
/// <param name="Code">The error code.</param>
/// <param name="Message">The explanation.</param>
/// <param name="Field">The path in the model, or null.</param>
/// <param name="Rule">The rule, or null.</param>
[Label("en", "Problem")]
[Label("et", "Probleem")]
public sealed record EInvoiceProblemView(
    [Label("en", "Code"), Label("et", "Kood")] string Code,
    [UntrustedText("a parser's message about an outside file, which quotes the file")] [Label("en", "Message"), Label("et", "Teade")] string? Message,
    [Label("en", "Field"), Label("et", "Väli")] string? Field,
    [Label("en", "Rule"), Label("et", "Reegel")] string? Rule);

/// <summary>A received line as the inbound record shows it, shaped like a purchase invoice line so it prefills one.</summary>
/// <param name="LineNo">The position, from 1.</param>
/// <param name="Description">The item name.</param>
/// <param name="Quantity">The quantity.</param>
/// <param name="UnitPrice">The net price.</param>
/// <param name="Amount">The line's net amount.</param>
/// <param name="VatCode">The seller's VAT category code and rate, e.g. <c>S 24%</c>.</param>
/// <param name="Account">The account from the proposal, or null.</param>
/// <param name="TaxCategory">The tax category from the proposal, else the suggested one, or null.</param>
[Label("en", "Line")]
[Label("et", "Rida")]
public sealed record InboundEInvoiceLineView(
    [Label("en", "Line"), Label("et", "Rida"), Hidden] int LineNo,
    [UntrustedText("an e-invoice: as the document states it")] [Label("en", "Description"), Label("et", "Kirjeldus")] string? Description,
    [Label("en", "Quantity"), Label("et", "Kogus"), Scale(6)] decimal Quantity,
    [Label("en", "Unit price"), Label("et", "Ühikuhind"), Money("currency")] decimal UnitPrice,
    [Label("en", "Amount"), Label("et", "Summa"), Money("currency")] decimal Amount,
    [Label("en", "VAT on the invoice"), Label("et", "Käibemaks arvel")] string VatCode,
    [Label("en", "Account"), Label("et", "Konto"), Reference(FinanceReadNames.PostingAccount)] string? Account,
    [Label("en", "Tax category"), Label("et", "Maksukategooria"), Reference(FinanceReadNames.TaxCategory)] string? TaxCategory);

/// <summary>A received e-invoice as its record shows it (<c>GET /records/inbound-e-invoice/{id}</c>, spec N58).</summary>
/// <param name="Id">The inbound e-invoice's id.</param>
/// <param name="Title">The seller's name and number.</param>
/// <param name="Status">Where it stands.</param>
/// <param name="Seller">The seller's name.</param>
/// <param name="SellerRegistrationNumber">The seller's registration number.</param>
/// <param name="SellerVatNumber">The seller's VAT number.</param>
/// <param name="Number">The seller's invoice number.</param>
/// <param name="Kind"><c>invoice</c> or <c>credit-note</c>.</param>
/// <param name="IssueDate">The invoice date.</param>
/// <param name="DueDate">The due date.</param>
/// <param name="Currency">The currency.</param>
/// <param name="Net">The total without VAT.</param>
/// <param name="Tax">The VAT.</param>
/// <param name="Total">The total with VAT.</param>
/// <param name="VendorId">The vendor (matched or assigned), or null.</param>
/// <param name="Vendor">The vendor, for display.</param>
/// <param name="Lines">The lines with the proposal or the suggestions.</param>
/// <param name="Problems">What is wrong with it.</param>
/// <param name="PurchaseInvoiceNo">The purchase invoice it became.</param>
/// <param name="DiscardReason">Why it was set aside.</param>
/// <param name="Format">The format it came in.</param>
/// <param name="Channel">The channel it came through.</param>
/// <param name="DuplicateOf">While it is a duplicate, the inbound e-invoice that holds the seller's number (spec N83).</param>
[Label("en", "Inbound e-invoice")]
[Label("et", "Saabunud elektrooniline arve")]
public sealed record InboundEInvoiceView(
    [Hidden] string Id,
    [AgentVisible("the invoice number alone, for every reader (agent-redaction decision 8)")] [Hidden] string Title,
    [Label("en", "Status"), Label("et", "Olek"), Importance(FieldImportance.Primary),
     Option("received", "en", "Received"), Option("received", "et", "Saabunud"),
     Option("needs-attention", "en", "Needs attention"), Option("needs-attention", "et", "Vajab tähelepanu"),
     Option("unreadable", "en", "Unreadable"), Option("unreadable", "et", "Loetamatu"),
     Option("converted", "en", "Posted"), Option("converted", "et", "Kinnitatud"),
     Option("discarded", "en", "Discarded"), Option("discarded", "et", "Kõrvale jäetud"),
     Option("duplicate", "en", "Duplicate"), Option("duplicate", "et", "Topelt")] string Status,
    [UntrustedText("an e-invoice: as the document states it")] [Label("en", "Seller"), Label("et", "Müüja"), Importance(FieldImportance.Primary)] string? Seller,
    [Label("en", "Seller's registration number"), Label("et", "Müüja registrikood")] string? SellerRegistrationNumber,
    [Label("en", "Seller's VAT number"), Label("et", "Müüja KMKR number")] string? SellerVatNumber,
    [Label("en", "Invoice number"), Label("et", "Arve number"), Importance(FieldImportance.Primary)] string? Number,
    [Label("en", "Kind"), Label("et", "Liik"), Option("invoice", "en", "Invoice"), Option("invoice", "et", "Arve"), Option("credit-note", "en", "Credit note"), Option("credit-note", "et", "Kreeditarve")] string? Kind,
    [Label("en", "Invoice date"), Label("et", "Arve kuupäev"), Importance(FieldImportance.Primary)] DateOnly? IssueDate,
    [Label("en", "Due date"), Label("et", "Maksetähtaeg")] DateOnly? DueDate,
    [Label("en", "Currency"), Label("et", "Valuuta")] string? Currency,
    [Label("en", "Net"), Label("et", "Netosumma"), Money("currency")] decimal? Net,
    [Label("en", "VAT"), Label("et", "Käibemaks"), Money("currency")] decimal? Tax,
    [Label("en", "Total"), Label("et", "Kokku"), Money("currency"), Importance(FieldImportance.Primary)] decimal? Total,
    [Label("en", "Vendor"), Label("et", "Hankija"), Reference(PurchaseReadNames.Vendor), Hidden] Guid? VendorId,
    [Label("en", "Vendor"), Label("et", "Hankija"), Reference(PurchaseReadNames.Vendor)] RecordRef? Vendor,
    [Label("en", "Lines"), Label("et", "Read")] IReadOnlyList<InboundEInvoiceLineView> Lines,
    [Label("en", "Problems"), Label("et", "Probleemid")] IReadOnlyList<EInvoiceProblemView> Problems,
    [Label("en", "Purchase invoice"), Label("et", "Ostuarve"), Reference(PurchaseReadNames.Invoice)] RecordRef? PurchaseInvoiceNo,
    [AgentVisible("a reason a principal of the company typed when discarding")] [Label("en", "Discard reason"), Label("et", "Kõrvale jätmise põhjus")] string? DiscardReason,
    [Label("en", "Format"), Label("et", "Vorming")] string? Format,
    [Label("en", "Channel"), Label("et", "Kanal")] string Channel,
    [Label("en", "Duplicate of"), Label("et", "Topelt arvest"), Reference(EInvoicingReadNames.Inbound)] RecordRef? DuplicateOf = null);

/// <summary>A row of <see cref="EInvoicingReadNames.InboundList"/>: inbound e-invoices, newest first.</summary>
/// <param name="Id">The inbound e-invoice's id.</param>
/// <param name="Status">Where it stands.</param>
/// <param name="Seller">The seller's name.</param>
/// <param name="Number">The seller's invoice number.</param>
/// <param name="IssueDate">The invoice date.</param>
/// <param name="DueDate">The due date.</param>
/// <param name="Currency">The currency.</param>
/// <param name="Total">The total with VAT.</param>
/// <param name="Vendor">The vendor, or null.</param>
/// <param name="PurchaseInvoiceNo">The purchase invoice it became, or null.</param>
/// <param name="ReceivedAt">When it was recorded.</param>
[Label("en", "Inbound e-invoices")]
[Label("et", "Saabunud elektroonilised arved")]
public sealed record InboundEInvoiceListRow(
    [Hidden] string Id,
    [Label("en", "Status"), Label("et", "Olek"),
     Option("received", "en", "Received"), Option("received", "et", "Saabunud"),
     Option("needs-attention", "en", "Needs attention"), Option("needs-attention", "et", "Vajab tähelepanu"),
     Option("unreadable", "en", "Unreadable"), Option("unreadable", "et", "Loetamatu"),
     Option("converted", "en", "Posted"), Option("converted", "et", "Kinnitatud"),
     Option("discarded", "en", "Discarded"), Option("discarded", "et", "Kõrvale jäetud"),
     Option("duplicate", "en", "Duplicate"), Option("duplicate", "et", "Topelt"), Filter] string Status,
    [UntrustedText("an e-invoice: as the document states it")] [Label("en", "Seller"), Label("et", "Müüja"), Searchable] string? Seller,
    [Label("en", "Invoice number"), Label("et", "Arve number"), Searchable] string? Number,
    [Label("en", "Invoice date"), Label("et", "Arve kuupäev")] DateOnly? IssueDate,
    [Label("en", "Due date"), Label("et", "Maksetähtaeg")] DateOnly? DueDate,
    [Label("en", "Currency"), Label("et", "Valuuta")] string? Currency,
    [Label("en", "Total"), Label("et", "Kokku"), Money("currency")] decimal? Total,
    [Label("en", "Vendor"), Label("et", "Hankija"), Reference(PurchaseReadNames.Vendor)] RecordRef? Vendor,
    [Label("en", "Purchase invoice"), Label("et", "Ostuarve"), Searchable] string? PurchaseInvoiceNo,
    [Label("en", "Received"), Label("et", "Saabunud"), Sortable(SortOrder.Descending)] DateTimeOffset ReceivedAt);

/// <summary>
/// A row of the read model that lists inbound e-invoices (<see cref="EInvoicingReadNames.InboundOrderModel"/>): the
/// inbound e-invoice's place in the list and its status, nothing it received (no seller, number or amount).
/// </summary>
/// <param name="InboundId">The inbound e-invoice.</param>
/// <param name="ReceivedAt">When its <c>e-invoice.received</c> or <c>e-invoice.duplicate-received</c> committed.</param>
/// <param name="Status">Its status as the list shows it (e.g. <c>received</c>), or null in rows of version 2.</param>
/// <param name="ReceivedStatus">The status it had when received, before anyone acted on it (what accepting a duplicate or reopening returns to).</param>
/// <param name="Duplicate">True while it is a duplicate not yet accepted.</param>
/// <param name="Position">The log position of its arrival: the tie-break of one moment.</param>
public sealed record InboundOrderRow(
    Guid InboundId, DateTimeOffset ReceivedAt, string? Status = null, string? ReceivedStatus = null, bool Duplicate = false, long Position = 0);

/// <summary>One attempt to send an e-invoice, as the outgoing e-invoice's record shows it.</summary>
/// <param name="Attempt">The attempt, from 1.</param>
/// <param name="Status">Where it stands.</param>
/// <param name="Channel">The channel.</param>
/// <param name="Format">The format.</param>
/// <param name="Reason">Why it was sent again, or null.</param>
/// <param name="MessageId">The channel's message id, once sent.</param>
/// <param name="Error">The failure, when failed.</param>
/// <param name="Detail">The latest delivery report's detail; without one, what the operator said when it accepted the message; or null.</param>
/// <param name="Environment">
/// The environment of the channel it is for: the one it was asked in, also while pending and after a failure, then the one it
/// was sent to; null when recorded before it was kept.
/// </param>
/// <param name="AlreadySent">True when the operator already had the message: normally after a crash, but it can also be another system's invoice with the same number.</param>
[Label("en", "Attempt")]
[Label("et", "Katse")]
public sealed record OutboundEInvoiceAttemptView(
    [Label("en", "Attempt"), Label("et", "Katse")] int Attempt,
    [Label("en", "Status"), Label("et", "Olek")] string Status,
    [Label("en", "Channel"), Label("et", "Kanal")] string Channel,
    [Label("en", "Format"), Label("et", "Vorming")] string Format,
    [AgentVisible(TrustReasons.CompanyText)] [Label("en", "Reason"), Label("et", "Põhjus")] string? Reason,
    [AgentVisible("the operator's message id of the company's own sent invoice, a code")] [Label("en", "Message id"), Label("et", "Sõnumi tunnus")] string? MessageId,
    [UntrustedText("an e-invoice operator's or mail server's response to a send")] [Label("en", "Error"), Label("et", "Viga")] string? Error,
    [UntrustedText("a remote mail server's or e-invoice operator's response")] [Label("en", "Detail"), Label("et", "Täpsustus")] string? Detail,
    [Label("en", "Environment"), Label("et", "Keskkond")] string? Environment = null,
    [Label("en", "Already sent"), Label("et", "Juba saadetud")] bool AlreadySent = false);

/// <summary>The e-invoice of a posted document as its record shows it (<c>GET /records/outbound-e-invoice/{type}:{number}</c>).</summary>
/// <param name="Id">The document type and escaped number.</param>
/// <param name="DocumentType">The document type.</param>
/// <param name="DocumentNo">The document number.</param>
/// <param name="Status">The latest attempt's status, or <c>refused</c>.</param>
/// <param name="Error">The latest failure or refusal, or null.</param>
/// <param name="Attempts">Every attempt, newest first.</param>
/// <param name="Problems">Why an automatic send was refused.</param>
[Label("en", "E-invoice")]
[Label("et", "Elektrooniline arve")]
public sealed record OutboundEInvoiceView(
    [Hidden] string Id,
    [Label("en", "Document type"), Label("et", "Dokumendi liik")] string DocumentType,
    [Label("en", "Document no."), Label("et", "Dokumendi nr"), Importance(FieldImportance.Primary)] string DocumentNo,
    [Label("en", "E-invoice status"), Label("et", "Elektroonilise arve olek"), Importance(FieldImportance.Primary),
     Option("requested", "en", "Requested"), Option("requested", "et", "Saatmisel"),
     Option("sent", "en", "Sent"), Option("sent", "et", "Saadetud"),
     Option("failed", "en", "Failed"), Option("failed", "et", "Ebaõnnestus"),
     Option("delivered", "en", "Delivered"), Option("delivered", "et", "Kohale toimetatud"),
     Option("receiver-rejected", "en", "Rejected by the receiver"), Option("receiver-rejected", "et", "Saaja lükkas tagasi"),
     Option("refused", "en", "Refused"), Option("refused", "et", "Tagasi lükatud"),
     Option("unconfirmed", "en", "Delivery not confirmed"), Option("unconfirmed", "et", "Kohaletoimetamine kinnitamata")] string Status,
    [UntrustedText("an e-invoice operator's or mail server's response to a send")] [Label("en", "Error"), Label("et", "Viga")] string? Error,
    [Label("en", "Attempts"), Label("et", "Katsed")] IReadOnlyList<OutboundEInvoiceAttemptView> Attempts,
    [Label("en", "Problems"), Label("et", "Probleemid")] IReadOnlyList<EInvoiceProblemView> Problems);

/// <summary>A row of <see cref="EInvoicingReadNames.OutboundList"/>: a posted document's e-invoice and its status.</summary>
/// <param name="Id">The document type and escaped number.</param>
/// <param name="DocumentType">The document type.</param>
/// <param name="DocumentNo">The document number (filter).</param>
/// <param name="Status">The status.</param>
/// <param name="Attempt">The latest attempt, or null after a refused automatic send.</param>
/// <param name="Channel">The latest attempt's channel, or null.</param>
/// <param name="Error">The latest failure or refusal, or null.</param>
[Label("en", "E-invoices")]
[Label("et", "Elektroonilised arved")]
public sealed record OutboundEInvoiceListRow(
    [Hidden] string Id,
    [Label("en", "Document type"), Label("et", "Dokumendi liik"), Filter] string DocumentType,
    [Label("en", "Document no."), Label("et", "Dokumendi nr"), Filter] string DocumentNo,
    [Label("en", "E-invoice status"), Label("et", "Elektroonilise arve olek"), Filter,
     Option("requested", "en", "Requested"), Option("requested", "et", "Saatmisel"),
     Option("sent", "en", "Sent"), Option("sent", "et", "Saadetud"),
     Option("failed", "en", "Failed"), Option("failed", "et", "Ebaõnnestus"),
     Option("delivered", "en", "Delivered"), Option("delivered", "et", "Kohale toimetatud"),
     Option("receiver-rejected", "en", "Rejected by the receiver"), Option("receiver-rejected", "et", "Saaja lükkas tagasi"),
     Option("refused", "en", "Refused"), Option("refused", "et", "Tagasi lükatud"),
     Option("unconfirmed", "en", "Delivery not confirmed"), Option("unconfirmed", "et", "Kohaletoimetamine kinnitamata")] string Status,
    [Label("en", "Attempt"), Label("et", "Katse")] int? Attempt,
    [Label("en", "Channel"), Label("et", "Kanal")] string? Channel,
    [UntrustedText("an e-invoice operator's or mail server's response to a send")] [Label("en", "Error"), Label("et", "Viga")] string? Error);

/// <summary>
/// The e-invoicing module's read surface (spec N58, N79): the inbound e-invoice record and list, the outgoing e-invoice
/// record and list, and on the sales invoice and credit memo records the e-invoice status and "Send e-invoice". Reads only.
/// </summary>
internal static class EInvoicingReads
{
    /// <summary>The most outgoing e-invoices a list reads per company (in-memory filter, ADR 0008 item 3).</summary>
    private const int MaxRows = 5000;

    internal static IModuleBuilder Register(IModuleBuilder builder)
    {
        var self = new Dictionary<string, string> { ["inboundId"] = "$self" };
        builder
            .ReadModel<InboundOrderRow>(EInvoicingReadNames.InboundOrderModel, InboundOrderVersion, ApplyOrder)
            .RecordRead(RecordReadDefinition.For<InboundEInvoiceView>(EInvoicingReadNames.Inbound, EInvoicingStreams.InboundCategory, ReadInboundAsync) with
            {
                GuidIds = true, // The read parses the id as a GUID and keys it in "D" format (#745).
                TitleField = "title",
                NumberField = "number",
                StatusField = "status",
                History = true,
                Attachments = true,
                Actions =
                [
                    new RecordAction(
                        EInvoicingHandlers.Name<PostPurchaseInvoice>(),
                        new Dictionary<string, string>
                        {
                            ["inboundEInvoiceId"] = "$self",
                            ["vendorId"] = "vendorId",
                            ["vendorInvoiceNo"] = "number",
                            ["documentDate"] = "issueDate",
                            ["dueDate"] = "dueDate",
                            ["currency"] = "currency",
                            ["lines"] = "lines",
                            ["postingDate"] = "$today",
                        },
                        Labels("Create purchase invoice", "Loo ostuarve"),
                        UnlessField: "purchaseInvoiceNo")
                    {
                        // Its prefill copies the document's lines (untrusted); purchase.post-invoice with an inbound
                        // e-invoice refuses every non-person (e-invoice.needs-person), so it is offered to persons only
                        // (spec agent-redaction decision 7, AR5).
                        PersonOnly = true,
                    },
                    new RecordAction(EInvoicingHandlers.Name<AssignInboundEInvoiceVendor>(), self, UnlessField: "purchaseInvoiceNo"),
                    new RecordAction(EInvoicingHandlers.Name<ProposeInboundPurchaseInvoice>(), self, UnlessField: "purchaseInvoiceNo"),
                    new RecordAction(EInvoicingHandlers.Name<DiscardInboundEInvoice>(), self, UnlessField: "purchaseInvoiceNo"),
                    new RecordAction(EInvoicingHandlers.Name<ReopenInboundEInvoice>(), self, WhenField: "status", WhenEquals: "discarded"),
                    new RecordAction(EInvoicingHandlers.Name<AcceptDuplicateEInvoice>(), self, WhenField: "status", WhenEquals: "duplicate"),
                ],
            })
            .Query(QueryDefinition.For<InboundEInvoiceListRow>(EInvoicingReadNames.InboundList, EInvoicingReadNames.Inbound, InboundListAsync))
            .RecordRead(RecordReadDefinition.For<OutboundEInvoiceView>(EInvoicingReadNames.Outbound, EInvoicingStreams.OutboundCategory, ReadOutboundAsync) with
            {
                TitleField = "documentNo",
                NumberField = "documentNo",
                StatusField = "status",
                History = true,
            })
            .Query(QueryDefinition.For<OutboundEInvoiceListRow>(EInvoicingReadNames.OutboundList, EInvoicingReadNames.Outbound, OutboundListAsync));
        foreach (var (entity, documentType) in new[] { (SalesReadNames.Invoice, EInvoiceDocumentTypes.SalesInvoice), (SalesReadNames.CreditMemo, EInvoiceDocumentTypes.SalesCreditMemo) })
        {
            builder.ExtendRecord(
                entity,
                [new RelatedList("e-invoice", EInvoicingReadNames.OutboundList, "documentNo", Labels("E-invoice", "Elektrooniline arve"), ["status", "attempt", "channel", "error"])],
                [new RecordAction(
                    EInvoicingHandlers.Name<SendEInvoice>(),
                    new Dictionary<string, string> { ["documentType"] = "=" + documentType, ["documentNo"] = "number" },
                    Labels("Send e-invoice", "Saada elektrooniline arve"),
                    // A standalone credit memo (no invoice in New Day) is never issued from New Day (standalone-credit-memos SCM45).
                    WhenPresentField: documentType == EInvoiceDocumentTypes.SalesCreditMemo ? "invoice" : null)]);
        }

        foreach (var view in EInvoicingViews.All)
        {
            builder.View(view);
        }

        return builder;
    }

    /// <summary>A label per language.</summary>
    internal static Dictionary<string, string> Labels(string en, string et) => new(StringComparer.Ordinal) { ["en"] = en, ["et"] = et };

    /// <summary>
    /// Version 3 (docs/specs/list-usability-2.md, review M1 of #364): the list as an index of the read model, newest and
    /// oldest received first and per status, so a page reads only its rows.
    /// </summary>
    private const int InboundOrderVersion = 3;

    /// <summary>
    /// Lists inbound e-invoices like a list index (docs/specs/list-usability-2.md LV41, LV42): per company
    /// <c>{company}|id|{inbound id}</c> holds the e-invoice's place and status, and it is listed under
    /// <c>{company}|a|…</c> (oldest received first) and <c>{company}|d|…</c> (newest first), and the same under its status
    /// (<c>{company}|s:{status}|a|…</c>, <c>…|d|…</c>), each by the moment it was received, then its arrival in the log.
    /// A status change moves the status entries. The status follows <see cref="EInvoicingHandlers.FoldInbound"/>; the list
    /// still checks each row's status on its state, so a row is never listed under a status it does not have.
    /// </summary>
    internal static void ApplyOrder(RecordedEvent recorded, IReadModelRows<InboundOrderRow> rows)
    {
        var key = recorded.Stream.Key;
        if (recorded.Stream.Category != EInvoicingStreams.InboundCategory
            || EInvoicingStreams.CompanyOf(key) is not { } company
            || !Guid.TryParse(key[(key.IndexOf(':', StringComparison.Ordinal) + 1)..], out var id))
        {
            return;
        }

        var idKey = OrderPrefix(company) + "id|" + id.ToString("D");
        var before = rows.Get(idKey);
        var after = recorded.Event switch
        {
            EInvoiceReceived received => new InboundOrderRow(
                id, recorded.CommittedAt, Status(EInvoicingHandlers.ReceivedStatus(received)), Status(EInvoicingHandlers.ReceivedStatus(received)), false, recorded.Position),
            EInvoiceDuplicateReceived duplicate => new InboundOrderRow(
                id, recorded.CommittedAt, Status(InboundEInvoiceStatus.Duplicate), Status(EInvoicingHandlers.ReceivedStatus(EInvoicingHandlers.AsReceived(duplicate))), true, recorded.Position),
            InboundEInvoiceDuplicateAccepted when before is not null => before with { Status = before.ReceivedStatus, Duplicate = false },
            InboundEInvoiceDiscarded when before is not null => before with { Status = Status(InboundEInvoiceStatus.Discarded) },
            InboundEInvoiceReopened when before is not null => before with { Status = before.Duplicate ? Status(InboundEInvoiceStatus.Duplicate) : before.ReceivedStatus },
            InboundEInvoiceConverted when before is not null => before with { Status = Status(InboundEInvoiceStatus.Converted) },
            _ => null,
        };
        if (after is null)
        {
            return;
        }

        if (before is not null)
        {
            foreach (var entry in EntryKeys(company, before))
            {
                rows.Delete(entry);
            }
        }

        rows.Put(idKey, after);
        foreach (var entry in EntryKeys(company, after))
        {
            rows.Put(entry, after);
        }
    }

    /// <summary>The keys an inbound e-invoice is listed under: oldest and newest first, for the company and for its status.</summary>
    private static IEnumerable<string> EntryKeys(CompanyId company, InboundOrderRow row)
    {
        // Plain ticks, not ListKeys.Moment: the key helpers are for list index keys, which the key format version rebuilds; a
        // read model's rows are rebuilt only when its own version rises (personal-data decision 13, #752).
        var ascending = ListKeys.Join(row.ReceivedAt.UtcTicks.ToString("D19", CultureInfo.InvariantCulture), row.Position.ToString("D19", CultureInfo.InvariantCulture));
        var descending = ListKeys.Join(
            (DateTimeOffset.MaxValue.UtcTicks - row.ReceivedAt.UtcTicks).ToString("D19", CultureInfo.InvariantCulture),
            (long.MaxValue - row.Position).ToString("D19", CultureInfo.InvariantCulture));
        foreach (var part in row.Status is null ? [""] : new[] { "", "s:" + row.Status + "|" })
        {
            yield return OrderPrefix(company) + part + "a|" + ascending;
            yield return OrderPrefix(company) + part + "d|" + descending;
        }
    }

    private static string OrderPrefix(CompanyId company) => company.Value.ToString("N") + "|";

    private static async Task<RecordSnapshot?> ReadInboundAsync(ReadScope scope, string id, CancellationToken cancellationToken)
    {
        if (!Guid.TryParse(id, out var inboundId))
        {
            return null;
        }

        var stream = EInvoicingStreams.Inbound(scope.Company, inboundId);
        if ((await scope.State.GetStateAsync(scope.Tenant, stream, cancellationToken).ConfigureAwait(false)) is not { State: InboundEInvoiceState state } row)
        {
            return null;
        }

        var invoice = state.Received.Invoice;
        var vendor = await VendorAsync(scope, state.VendorId, cancellationToken).ConfigureAwait(false);
        var proposal = (state.Proposal ?? []).ToDictionary(p => p.LineNo);
        var lines = invoice is null
            ? []
            : invoice.Lines.Select((l, i) =>
            {
                var proposed = proposal.GetValueOrDefault(i + 1);
                return new InboundEInvoiceLineView(
                    i + 1,
                    l.ItemName,
                    l.Quantity,
                    l.NetPrice,
                    l.NetAmount,
                    string.Create(CultureInfo.InvariantCulture, $"{l.Vat.Code} {l.Vat.Rate:0.##}%"),
                    proposed?.Account,
                    proposed?.TaxCategory ?? state.Received.SuggestedTaxCategories.ElementAtOrDefault(i));
            }).ToArray();
        return new RecordSnapshot(stream, row.Version, new InboundEInvoiceView(
            inboundId.ToString("D"),
            // The number alone, for every reader: a title is never built from untrusted text (spec agent-redaction decision 8).
            invoice is null ? "—" : invoice.Number,
            Status(state.Status),
            invoice?.Seller.Name,
            invoice?.Seller.RegistrationNumber,
            invoice?.Seller.VatNumber,
            invoice?.Number,
            invoice is null ? null : invoice.Kind == EInvoiceKind.Invoice ? "invoice" : "credit-note",
            invoice?.IssueDate,
            invoice?.DueDate,
            invoice?.Currency,
            invoice?.Totals.TaxExclusive,
            invoice?.Totals.TaxTotal,
            invoice?.Totals.TaxInclusive,
            state.VendorId,
            vendor,
            lines,
            [.. state.Received.Problems.Select(p => new EInvoiceProblemView(p.Code, p.Message, p.Field, p.Rule))],
            state.PurchaseInvoiceNo is { } no ? new RecordRef(no, no) : null,
            state.DiscardReason,
            state.Received.Format,
            state.Received.Channel,
            await InboundRefAsync(scope, state.DuplicateOf, cancellationToken).ConfigureAwait(false)));
    }

    /// <summary>A reference to an inbound e-invoice, shown by its seller and number.</summary>
    private static async Task<RecordRef?> InboundRefAsync(ReadScope scope, Guid? inboundId, CancellationToken cancellationToken)
    {
        if (inboundId is not { } id)
        {
            return null;
        }

        var other = (await scope.State.GetStateAsync(scope.Tenant, EInvoicingStreams.Inbound(scope.Company, id), cancellationToken).ConfigureAwait(false))?.State as InboundEInvoiceState;
        return new RecordRef(id.ToString("D"), other?.Received.Invoice is { } invoice ? invoice.Number : id.ToString("D"));
    }

    /// <summary>
    /// The company's inbound e-invoices newest received first (or oldest first), ties by arrival (docs/specs/list-usability-2.md
    /// LV41, LV42): a page of the order read model's list (<see cref="ApplyOrder"/>), the status's own entries for a status,
    /// and the state of each listed row. A search is checked on each row, in batches of at least
    /// <see cref="ListIndexReads.ScanBatch"/> and at most <see cref="ListIndexReads.ScanBudget"/> rows per page (a filtering
    /// scan, LU14); each vendor's name is read once per page. The cursor holds the last row's place, bound to the query.
    /// </summary>
    private static async Task<QueryPage> InboundListAsync(ReadScope scope, QueryRequest request, CancellationToken cancellationToken)
    {
        var sort = request.Sort ?? new QuerySort("receivedAt", true);
        var status = request.Filters.GetValueOrDefault("status");
        var prefix = OrderPrefix(scope.Company) + (status is null ? "" : "s:" + status + "|") + (sort.Descending ? "d|" : "a|");
        var after = request.After is null ? prefix : ListPaging.CursorKey(scope, EInvoicingReadNames.InboundList, sort, request, request.After);
        if (!after.StartsWith(prefix, StringComparison.Ordinal))
        {
            throw new FormatException("Not a cursor of this list with this search, sort and filters.");
        }

        var matches = ListPaging.Keep<InboundEInvoiceListRow>(request);
        var filtering = ListKeys.SearchText(request.Search).Length > 0;
        var batch = filtering ? Math.Max(ListIndexReads.ScanBatch, request.Limit + 1) : request.Limit + 1;
        var kept = new List<(InboundEInvoiceListRow Row, Guid? Vendor, string Key)>();
        var read = 0;
        var ended = false;
        while (!ended && kept.Count <= request.Limit && !(filtering && read >= ListIndexReads.ScanBudget))
        {
            var page = await scope.ReadModels.ListAsync<InboundOrderRow>(EInvoicingReadNames.InboundOrderModel, after, batch, cancellationToken).ConfigureAwait(false);
            var mine = page.TakeWhile(r => r.Key.StartsWith(prefix, StringComparison.Ordinal)).ToArray();
            ended = page.Count < batch || mine.Length < page.Count;
            read += mine.Length;
            foreach (var entry in mine)
            {
                after = entry.Key;
                if ((await scope.State.GetStateAsync(scope.Tenant, EInvoicingStreams.Inbound(scope.Company, entry.Row.InboundId), cancellationToken).ConfigureAwait(false))?.State is not InboundEInvoiceState state)
                {
                    continue;
                }

                var row = InboundRow(state, entry.Row.ReceivedAt);
                if (matches(row))
                {
                    kept.Add((row, state.VendorId, entry.Key));
                    if (kept.Count > request.Limit)
                    {
                        break;
                    }
                }
            }
        }

        var shown = kept.Take(request.Limit).ToArray();
        var next = kept.Count > request.Limit ? shown[^1].Key
            : !ended && after != prefix ? after // The budget ran out: continue from where the scan stopped (LU14).
            : null;
        var vendors = new Dictionary<Guid, RecordRef?>();
        var rows = new List<object>();
        foreach (var (row, vendor, _) in shown)
        {
            if (vendor is { } id && !vendors.ContainsKey(id))
            {
                vendors[id] = await VendorAsync(scope, id, cancellationToken).ConfigureAwait(false);
            }

            rows.Add(row with { Vendor = vendor is { } v ? vendors[v] : null });
        }

        return new QueryPage(rows, next is null ? null : ListPaging.Cursor(scope, EInvoicingReadNames.InboundList, sort, request, next));
    }

    private static InboundEInvoiceListRow InboundRow(InboundEInvoiceState state, DateTimeOffset receivedAt)
    {
        var invoice = state.Received.Invoice;
        return new InboundEInvoiceListRow(
            state.InboundId.ToString("D"),
            Status(state.Status),
            invoice?.Seller.Name,
            invoice?.Number,
            invoice?.IssueDate,
            invoice?.DueDate,
            invoice?.Currency,
            invoice?.Totals.TaxInclusive,
            null,
            state.PurchaseInvoiceNo,
            receivedAt);
    }

    private static async Task<RecordSnapshot?> ReadOutboundAsync(ReadScope scope, string id, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(id) || id.Contains('/', StringComparison.Ordinal))
        {
            return null;
        }

        var stream = StreamId.For(EInvoicingStreams.OutboundCategory, scope.CompanyPrefix + id);
        if ((await scope.State.GetStateAsync(scope.Tenant, stream, cancellationToken).ConfigureAwait(false)) is not { State: OutboundEInvoiceState state } row)
        {
            return null;
        }

        return new RecordSnapshot(stream, row.Version, new OutboundEInvoiceView(
            id,
            state.DocumentType,
            state.DocumentNo,
            Status(state.Status),
            Error(state),
            [.. state.Attempts.Reverse().Select(a => new OutboundEInvoiceAttemptView(a.Attempt, Status(a.Status), a.Channel, a.Format, a.Reason, a.MessageId, a.Error?.Message, a.Detail, a.Environment, a.AlreadySent))],
            [.. state.Refusal.Select(p => new EInvoiceProblemView(p.Code, p.Message, p.Field, p.Rule))]));
    }

    private static async Task<QueryPage> OutboundListAsync(ReadScope scope, QueryRequest request, CancellationToken cancellationToken)
    {
        var documentNo = request.Filters.GetValueOrDefault("documentNo");
        var documentType = request.Filters.GetValueOrDefault("documentType");
        var status = request.Filters.GetValueOrDefault("status");
        var rows = (await scope.AllStatesAsync(EInvoicingStreams.OutboundCategory, scope.CompanyPrefix, MaxRows, cancellationToken).ConfigureAwait(false))
            .Where(r => r.State is OutboundEInvoiceState)
            .Select(r => (Key: r.Stream.Key[scope.CompanyPrefix.Length..], State: (OutboundEInvoiceState)r.State))
            .Where(r => (documentNo is null || r.State.DocumentNo == documentNo)
                && (documentType is null || r.State.DocumentType == documentType)
                && (status is null || Status(r.State.Status) == status))
            .Select(r => new OutboundEInvoiceListRow(
                r.Key,
                r.State.DocumentType,
                r.State.DocumentNo,
                Status(r.State.Status),
                r.State.Attempts.Count == 0 ? null : r.State.Attempts[^1].Attempt,
                r.State.Attempts.Count == 0 ? null : r.State.Attempts[^1].Channel,
                Error(r.State)));
        return QueryPaging.Page(rows, r => r.Id, request);
    }

    /// <summary>What went wrong, or what the latest delivery report said. The operator's words on accepting the message are no error, unless the receiver rejected it.</summary>
    private static string? Error(OutboundEInvoiceState state) =>
        state.Attempts is [.., var latest]
            ? latest.Error?.Message ?? (latest.Status != OutboundEInvoiceStatus.ReceiverRejected && latest.Detail == latest.SendDetail ? null : latest.Detail)
            : state.Refusal.Count > 0 ? string.Join("; ", state.Refusal.Select(p => p.Message)) : null;

    private static async Task<RecordRef?> VendorAsync(ReadScope scope, Guid? vendorId, CancellationToken cancellationToken) =>
        vendorId is { } id && (await scope.State.GetStateAsync(scope.Tenant, PurchaseStreams.Vendor(scope.Company, id), cancellationToken).ConfigureAwait(false))?.State is VendorState vendor
            ? new RecordRef(id.ToString("D"), vendor.Name)
            : null;

    private static string Status(InboundEInvoiceStatus status) => System.Text.Json.JsonNamingPolicy.KebabCaseLower.ConvertName(status.ToString());

    private static string Status(OutboundEInvoiceStatus status) => System.Text.Json.JsonNamingPolicy.KebabCaseLower.ConvertName(status.ToString());
}
