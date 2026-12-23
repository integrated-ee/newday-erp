using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using NewDay.Kernel;
using NewDay.Modules.EInvoicing;

namespace NewDay.Localization.EE;

/// <summary>
/// The Estonian e-invoice standard e-arve 1.2 (EVS 923, aligned with EN 16931) as a format (spec e-invoicing §9,
/// N66–N71): <c>E_Invoice</c> with one <c>Invoice</c>, a header and a footer; the PDF is not embedded (the operator
/// carries it in its own field). Credit notes are written as type CRE with negative amounts and TotalToPay 0.00.
/// A party's <c>LegalAddress</c> is written only when its street and city are known, and <c>PayToAccount</c>, which
/// the schema requires, from the first payment account, a credit note's too (spec e-invoice-channel-seams decisions 25
/// and 30, #339): a model without any account is refused (E-ARVE-02).
/// Parsing refuses DTDs and files with more than one invoice, and drops free text that is not a field.
/// </summary>
public sealed class EArveFormat : IEInvoiceFormat
{
    /// <summary>The format's code.</summary>
    public const string FormatCode = "e-arve-1.2";

    /// <summary>The <c>vatId</c> of taxable supplies, at any rate (S, the 0% supplies Z, K, G, AE, and O at 0%).</summary>
    private const string Taxable = "TAX";

    /// <summary>The <c>vatId</c> of exempt supplies (E).</summary>
    private const string Exempt = "TAXEX";

    /// <summary>
    /// The <c>vatId</c> other senders may still write for supplies outside the scope of VAT; read as O, never written
    /// (#194 item 87: we write O as TAX 0% with the KMS §15(4)1) reference).
    /// </summary>
    private const string NotTaxable = "NOTTAX";

    /// <summary>
    /// The <c>Reference/@extensionId</c> that marks a TAX 0% amount as outside the scope of Estonian VAT (EN 16931 O):
    /// a service taxed at 0% under KMS §15(4)1) (spec N68a, open question 45). The parser reads the id, not the text.
    /// </summary>
    private const string OutsideScopeReferenceId = "KMS15-4-1";

    /// <summary>The fixed, human-readable text of that reference (spec N68a).</summary>
    private const string OutsideScopeReferenceText = "Teenus maksustatakse 0% määraga, KMS § 15 lg 4 p 1";

    /// <summary>The most characters of an address's <c>PostalAddress1</c> and <c>City</c> (decision 32, ES76b).</summary>
    private const int AddressTextLength = 100;

    /// <summary>The most characters of a <c>PostalCode</c> (decision 32, ES76b).</summary>
    private const int PostalCodeLength = 10;

    private static readonly XName Root = XName.Get("E_Invoice");

    /// <summary>The rule of text e-arve cannot carry (characters outside XML 1.0).</summary>
    public const string XmlTextRule = "E-ARVE-XML-TEXT";

    /// <summary>The one instance.</summary>
    public static EArveFormat Instance { get; } = new();

    /// <inheritdoc />
    public string Code => FormatCode;

    /// <inheritdoc />
    public string MediaType => "application/xml";

    /// <inheritdoc />
    public string FileExtension => ".xml";

    /// <inheritdoc />
    public bool Recognizes(ReadOnlySpan<byte> content) => EInvoiceXml.RootOf(content) == Root;

    /// <inheritdoc />
    public IReadOnlyList<TypedError> Validate(EInvoice invoice)
    {
        ArgumentNullException.ThrowIfNull(invoice);
        var errors = new List<TypedError>();
        if (string.IsNullOrWhiteSpace(invoice.Seller.RegistrationNumber))
        {
            errors.Add(new TypedError(EInvoiceErrors.BusinessRule, "E-ARVE-01: e-arve needs the seller's registry code (sellerRegnumber).", "invoice.seller.registrationNumber", "E-ARVE-01"));
        }

        // The schema requires PayToAccount in every file, a credit note's too (e-invoice-channel-seams decision 30). The
        // accounts come from the seller details the document was posted with, which stay as they were: only documents
        // posted after the company details name an account carry it.
        if (invoice.PaymentAccounts.Count == 0)
        {
            errors.Add(new TypedError(
                EInvoiceErrors.BusinessRule,
                "E-ARVE-02: e-arve needs the seller's bank account to pay to (PayToAccount).",
                "invoice.paymentAccounts",
                "E-ARVE-02",
                new SuggestedCommand(
                    ContractNameAttribute.Of(typeof(global::NewDay.Modules.Finance.SetCompanyDetails))!,
                    "Create the bank account and name it in the company details; documents posted from then on carry it.")));
        }

        errors.AddRange(EInvoiceXml.CheckText(invoice, XmlTextRule));
        return errors;
    }

    /// <inheritdoc />
    public byte[] Serialize(EInvoice invoice, EInvoiceSerializeContext context)
    {
        ArgumentNullException.ThrowIfNull(invoice);
        ArgumentNullException.ThrowIfNull(context);
        var credit = invoice.Kind == EInvoiceKind.CreditNote;

        // EN 16931 keeps a credit note positive; e-arve prints it negative with nothing to pay (compliance tab, open question 6).
        var sign = credit ? -1m : 1m;
        var totals = invoice.Totals;
        var toPay = credit ? 0m : totals.Payable;
        // One block per (vatId, rate, reference): O shares TAX 0% with Z/K/G/AE but keeps a block of its own (N68).
        var blocks = invoice.VatBreakdown
            .GroupBy(b => TreatmentOf(b.CategoryCode, b.Rate))
            .Select(g => Vat(g.Key, sign * g.Sum(b => b.TaxableAmount), sign * g.Sum(b => b.TaxAmount)));
        var account = invoice.PaymentAccounts.Count > 0 ? invoice.PaymentAccounts[0] : null;
        var root = new XElement(
            Root,
            new XElement(
                "Header",
                new XElement("Date", Date(context.FileDate)),
                new XElement("FileId", context.FileId),
                new XElement("Version", "1.2")),
            new XElement(
                "Invoice",
                new XAttribute("invoiceId", invoice.Number),
                new XAttribute("regNumber", invoice.Buyer.RegistrationNumber ?? invoice.Buyer.VatNumber ?? ""),
                new XAttribute("sellerRegnumber", invoice.Seller.RegistrationNumber ?? ""),
                new XElement(
                    "InvoiceParties",
                    Party("SellerParty", invoice.Seller, invoice.PaymentAccounts),
                    Party("BuyerParty", invoice.Buyer, [])),
                new XElement(
                    "InvoiceInformation",
                    new XElement("Type", new XAttribute("type", credit ? "CRE" : "DEB"), credit && invoice.PrecedingInvoice is { } preceding ? new XElement("SourceInvoice", preceding.Number) : null),
                    new XElement("DocumentName", credit ? "Kreeditarve" : "Arve"),
                    new XElement("InvoiceNumber", invoice.Number),
                    new XElement("InvoiceDate", Date(invoice.IssueDate)),
                    invoice.DueDate is { } due ? new XElement("DueDate", Date(due)) : null),
                new XElement(
                    "InvoiceSumGroup",
                    new XElement("InvoiceSum", Amount(sign * totals.LineNetTotal)),
                    blocks,
                    new XElement("TotalVATSum", Amount(sign * totals.TaxTotal)),
                    new XElement("TotalSum", Amount(sign * totals.TaxInclusive)),
                    new XElement("TotalToPay", Amount(toPay)),
                    new XElement("Currency", invoice.Currency)),
                new XElement("InvoiceItem", new XElement("InvoiceItemGroup", invoice.Lines.Select(l => Item(l, sign)))),
                invoice.Notes.Select(n => new XElement("AdditionalInformation", new XElement("InformationName", "Märkus"), new XElement("InformationContent", n))),
                new XElement(
                    "PaymentInfo",
                    new XElement("Currency", invoice.Currency),
                    invoice.PaymentReference is { } reference ? new XElement("PaymentRefId", reference) : null,
                    new XElement("PaymentDescription", invoice.Number),
                    new XElement("Payable", credit || toPay <= 0m ? "NO" : "YES"),
                    invoice.DueDate is { } payDue ? new XElement("PayDueDate", Date(payDue)) : null,
                    new XElement("PaymentTotalSum", Amount(toPay)),
                    new XElement("PayerName", invoice.Buyer.Name),
                    new XElement("PaymentId", invoice.Number),

                    // Required by the schema, right before PayToName; without an account Validate refuses (E-ARVE-02).
                    account is null ? null : new XElement("PayToAccount", account.Iban),
                    new XElement("PayToName", invoice.Seller.Name))),
            new XElement(
                "Footer",
                new XElement("TotalNumberInvoices", "1"),
                new XElement("TotalAmount", Amount(sign * totals.TaxInclusive))));
        return Bytes(new XDocument(new XDeclaration("1.0", "UTF-8", null), root));
    }

    /// <inheritdoc />
    public EInvoiceParseResult Parse(ReadOnlyMemory<byte> content)
    {
        XDocument document;
        try
        {
            document = EInvoiceXml.Load(content.Span);
        }
        catch (EInvoiceParseException e)
        {
            return new EInvoiceParseResult(null, [new EInvoiceProblem(e.Code, e.Message)]);
        }

        var root = document.Root!;
        if (root.Name != Root)
        {
            return new EInvoiceParseResult(null, [new EInvoiceProblem(EInvoiceErrors.UnknownFormat, "The root element is not E_Invoice.")]);
        }

        var invoices = root.Elements("Invoice").ToArray();
        if (invoices.Length > 1)
        {
            return new EInvoiceParseResult(null, [new EInvoiceProblem(EInvoiceErrors.MultipleInvoices, $"The file holds {invoices.Length} invoices; each must come in a file of its own.")]);
        }

        if (invoices.Length == 0)
        {
            return new EInvoiceParseResult(null, [new EInvoiceProblem(EInvoiceErrors.FieldInvalid, "The file holds no invoice.", "invoice", "E_Invoice/Invoice")]);
        }

        var reader = new FieldReader();
        var invoice = Read(invoices[0], reader);
        return reader.Problems.Count > 0 ? new EInvoiceParseResult(null, reader.Problems) : new EInvoiceParseResult(invoice, []);
    }

    private static EInvoice Read(XElement invoice, FieldReader r)
    {
        var information = invoice.Element("InvoiceInformation");
        var type = information?.Element("Type");
        var credit = string.Equals((string?)type?.Attribute("type"), "CRE", StringComparison.OrdinalIgnoreCase);
        var sign = credit ? -1m : 1m;
        var sums = invoice.Element("InvoiceSumGroup");
        var payment = invoice.Element("PaymentInfo");
        var parties = invoice.Element("InvoiceParties");
        var sellerParty = parties?.Element("SellerParty");

        var lines = (invoice.Element("InvoiceItem")?.Elements("InvoiceItemGroup").SelectMany(g => g.Elements("ItemEntry")) ?? [])
            .Select((item, i) => ReadItem(item, i, sign, r))
            .ToArray();
        var breakdown = (sums?.Elements("VAT") ?? []).Select((vat, i) =>
        {
            var at = string.Create(CultureInfo.InvariantCulture, $"invoice.vatBreakdown[{i}]");
            var rate = r.OptionalAmount(vat.Element("VATRate"), at + ".rate", "BT-119") ?? 0m;
            return new EInvoiceVatBreakdown(
                CodeOf(vat, rate),
                rate,
                sign * (r.Amount(vat.Element("SumBeforeVAT"), at + ".taxableAmount", "BT-116") ?? 0m),
                sign * (r.OptionalAmount(vat.Element("VATSum"), at + ".taxAmount", "BT-117") ?? 0m),
                null,
                null);
        }).ToArray();

        var net = sign * (r.Amount(sums?.Element("InvoiceSum"), "invoice.totals.lineNetTotal", "BT-106") ?? 0m);
        var tax = r.OptionalAmount(sums?.Element("TotalVATSum"), "invoice.totals.taxTotal", "BT-110") is { } totalVat ? sign * totalVat : breakdown.Sum(b => b.TaxAmount);
        var total = sign * (r.Amount(sums?.Element("TotalSum"), "invoice.totals.taxInclusive", "BT-112") ?? 0m);

        // A credit note's amount due is its total, positive (EN 16931); an invoice's is TotalToPay, the rest paid before.
        var payable = credit ? total : r.OptionalAmount(sums?.Element("TotalToPay"), "invoice.totals.payable", "BT-115") ?? total;
        var prepaid = credit || total - payable < 0m ? 0m : total - payable;

        var payTo = Text(payment?.Element("PayToAccount"));
        var accounts = payTo is null
            ? []
            : new[]
            {
                new EInvoicePaymentAccount(
                    payTo,
                    Text(sellerParty?.Elements("AccountInfo").FirstOrDefault(a => Text(a.Element("IBAN")) == payTo || Text(a.Element("AccountNumber")) == payTo)?.Element("BIC")),
                    null),
            };
        var sourceInvoice = Text(type?.Element("SourceInvoice"));
        return new EInvoice(
            credit ? EInvoiceKind.CreditNote : EInvoiceKind.Invoice,
            Text(information?.Element("InvoiceNumber")) ?? Text((string?)invoice.Attribute("invoiceId")) ?? "",
            r.Date(information?.Element("InvoiceDate"), "invoice.issueDate", "BT-2") ?? default,
            r.OptionalDate(information?.Element("DueDate") ?? payment?.Element("PayDueDate"), "invoice.dueDate", "BT-9"),
            null,
            Text(sums?.Element("Currency")) ?? Text(payment?.Element("Currency")) ?? "",
            null,
            null,
            Text(payment?.Element("PaymentRefId")),
            credit && sourceInvoice is not null ? new EInvoicePrecedingInvoice(sourceInvoice, null) : null,
            ReadParty(sellerParty),
            ReadParty(parties?.Element("BuyerParty")),
            accounts,
            lines,
            breakdown,
            new EInvoiceTotals(net, 0m, 0m, net, tax, null, total, prepaid, 0m, payable),
            []);
    }

    private static EInvoiceLine ReadItem(XElement item, int index, decimal sign, FieldReader r)
    {
        var at = string.Create(CultureInfo.InvariantCulture, $"invoice.lines[{index}]");
        var detail = item.Element("ItemDetailInfo");
        var vat = item.Element("VAT");
        var amount = sign * (r.Amount(item.Element("ItemSum"), at + ".netAmount", "BT-131") ?? 0m);
        var rate = r.OptionalAmount(vat?.Element("VATRate"), at + ".vat.rate", "BT-152") ?? 0m;

        // e-arve units are free text, so every line is in units of one (C62); line ids are positions.
        return new EInvoiceLine(
            (index + 1).ToString(CultureInfo.InvariantCulture),
            Text(item.Element("Description")) ?? "",
            r.OptionalAmount(detail?.Element("ItemAmount"), at + ".quantity", "BT-129") ?? 1m,
            "C62",
            r.OptionalAmount(detail?.Element("ItemPrice"), at + ".netPrice", "BT-146") ?? Math.Abs(amount),
            amount,
            new EInvoiceVatCategory(CodeOf(vat, rate), rate));
    }

    private static EInvoiceParty ReadParty(XElement? party)
    {
        var address = party?.Element("ContactData")?.Element("LegalAddress");
        return new EInvoiceParty(
            Text(party?.Element("Name")) ?? "",
            Text(party?.Element("RegNumber")),
            Text(party?.Element("VATRegNumber")),
            address is null
                ? null
                : new EInvoiceAddress(
                    Text(address.Element("PostalAddress1")),
                    Text(address.Element("City")),
                    Text(address.Element("PostalCode")),
                    Text(address.Element("Country")) ?? EstonianLocalizationModule.PackCode),
            null);
    }

    private static XElement Party(string name, EInvoiceParty party, IReadOnlyList<EInvoicePaymentAccount> accounts) => new(
        name,
        new XElement("Name", party.Name),
        party.RegistrationNumber is { } registration ? new XElement("RegNumber", registration) : null,
        party.VatNumber is { } vat ? new XElement("VATRegNumber", vat) : null,
        LegalAddress(party.Address) is { } address ? new XElement("ContactData", address) : null,
        accounts.Select(a => new XElement(
            "AccountInfo",
            new XElement("AccountNumber", a.Iban),
            new XElement("IBAN", a.Iban),
            a.Bic is { } bic ? new XElement("BIC", bic) : null)));

    /// <summary>
    /// A party's <c>LegalAddress</c> (e-invoice-channel-seams decision 25, #339): written only when both the street
    /// (<c>PostalAddress1</c>) and the city are known, as the schema requires both; a blank one is not known. Otherwise
    /// null, so the party has no <c>ContactData</c> at all: no city is invented, and nothing is refused (the PDF still
    /// shows the address). The street and the city are cut to 100 characters and the post code to 10, as the schema allows no
    /// more (decision 32, ES76b, #900); the model and the printed invoice keep the full text.
    /// </summary>
    private static XElement? LegalAddress(EInvoiceAddress? address) =>
        address is { Line1: { } line, City: { } city } && !string.IsNullOrWhiteSpace(line) && !string.IsNullOrWhiteSpace(city)
            ? new XElement(
                "LegalAddress",
                new XElement("PostalAddress1", EInvoiceText.Cut(line, AddressTextLength)),
                new XElement("City", EInvoiceText.Cut(city, AddressTextLength)),
                address.PostalCode is { } postal ? new XElement("PostalCode", EInvoiceText.Cut(postal, PostalCodeLength)) : null,
                new XElement("Country", address.CountryCode))
            : null;

    private static XElement Item(EInvoiceLine line, decimal sign)
    {
        // Item VAT as postings round it: per line, half away from zero (spec N66).
        var vat = Math.Round(line.NetAmount * line.Vat.Rate / 100m, 2, MidpointRounding.AwayFromZero);
        return new XElement(
            "ItemEntry",
            new XElement("Description", line.ItemName),
            new XElement("ItemDetailInfo", new XElement("ItemAmount", Number(line.Quantity)), new XElement("ItemPrice", Amount(line.NetPrice))),
            new XElement("ItemSum", Amount(sign * line.NetAmount)),
            Vat(TreatmentOf(line.Vat.Code, line.Vat.Rate), sign * line.NetAmount, sign * vat),
            new XElement("ItemTotal", Amount(sign * (line.NetAmount + vat))));
    }

    /// <summary>
    /// How e-arve writes a VAT category (open questions 7 and 32): TAXEX for E; TAX 0% with the KMS §15(4)1) reference
    /// for O (#194 item 87, N68a); TAX at the category's rate for everything else. It is also the block key (N68).
    /// </summary>
    private static (string VatId, decimal Rate, string? ReferenceId) TreatmentOf(string code, decimal rate) => code switch
    {
        "E" => (Exempt, rate, null),
        "O" => (Taxable, 0m, OutsideScopeReferenceId),
        _ => (Taxable, rate, null),
    };

    /// <summary>A <c>VAT</c> element (e-arve 1.2 <c>VATRecord</c>); the reference, when there is one, comes after <c>VATSum</c>.</summary>
    private static XElement Vat((string VatId, decimal Rate, string? ReferenceId) treatment, decimal sumBeforeVat, decimal vatSum) => new(
        "VAT",
        new XAttribute("vatId", treatment.VatId),
        new XElement("SumBeforeVAT", Amount(sumBeforeVat)),
        new XElement("VATRate", Number(treatment.Rate)),
        new XElement("VATSum", Amount(vatSum)),
        treatment.ReferenceId is { } id
            ? new XElement("Reference", new XAttribute("extensionId", id), new XElement("InformationContent", OutsideScopeReferenceText))
            : null);

    /// <summary>
    /// The VAT category code of an e-arve <c>VAT</c> element and its rate: TAXEX is E; NOTTAX is O (other senders);
    /// TAX 0% with the KMS §15(4)1) reference id is O (N69, open question 45); any other TAX 0% is Z (AE, K and G
    /// cannot be told apart); TAX at another rate is S, whatever its reference.
    /// </summary>
    private static string CodeOf(XElement? vat, decimal rate) => Text((string?)vat?.Attribute("vatId"))?.ToUpperInvariant() switch
    {
        Exempt => "E",
        NotTaxable => "O",
        _ when rate != 0m => "S",
        _ when string.Equals(Text((string?)vat?.Element("Reference")?.Attribute("extensionId")), OutsideScopeReferenceId, StringComparison.OrdinalIgnoreCase) => "O",
        _ => "Z",
    };

    private static string Amount(decimal amount) => amount.ToString("0.00############################", CultureInfo.InvariantCulture);

    private static string Number(decimal value) => value.ToString("0.############################", CultureInfo.InvariantCulture);

    private static string Date(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    private static string? Text(XElement? element) => Text(element?.Value);

    private static string? Text(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static byte[] Bytes(XDocument document)
    {
        using var stream = new MemoryStream();
        using (var writer = XmlWriter.Create(stream, new XmlWriterSettings { Encoding = new UTF8Encoding(false), Indent = true }))
        {
            document.Save(writer);
        }

        return stream.ToArray();
    }

    /// <summary>Reads typed fields from text, collecting a problem for each malformed one.</summary>
    private sealed class FieldReader
    {
        /// <summary>The most decimals a received number may have.</summary>
        private const int MaxDecimals = 10;

        public List<EInvoiceProblem> Problems { get; } = [];

        public decimal? Amount(XElement? element, string field, string rule)
        {
            if (element is null)
            {
                Problems.Add(new EInvoiceProblem(EInvoiceErrors.FieldInvalid, $"{rule} is missing.", field, rule));
                return null;
            }

            return OptionalAmount(element, field, rule);
        }

        public decimal? OptionalAmount(XElement? element, string field, string rule)
        {
            if (element is null)
            {
                return null;
            }

            if (decimal.TryParse(element.Value.Trim(), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var value))
            {
                // Untrusted input: a value no invoice has (or more decimals than any amount) is refused here, so no
                // later sum or product can overflow.
                if (Math.Abs(value) <= EInvoiceRules.MaxAmount && value.Scale <= MaxDecimals)
                {
                    return value;
                }

                Problems.Add(new EInvoiceProblem(EInvoiceErrors.FieldInvalid, $"{rule} is out of range.", field, rule));
                return null;
            }

            Problems.Add(new EInvoiceProblem(EInvoiceErrors.FieldInvalid, $"{rule} is not a number.", field, rule));
            return null;
        }

        public DateOnly? Date(XElement? element, string field, string rule)
        {
            if (element is null)
            {
                Problems.Add(new EInvoiceProblem(EInvoiceErrors.FieldInvalid, $"{rule} is missing.", field, rule));
                return null;
            }

            return OptionalDate(element, field, rule);
        }

        public DateOnly? OptionalDate(XElement? element, string field, string rule)
        {
            if (element is null)
            {
                return null;
            }

            if (DateOnly.TryParseExact(element.Value.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var value))
            {
                return value;
            }

            Problems.Add(new EInvoiceProblem(EInvoiceErrors.FieldInvalid, $"{rule} is not a date (YYYY-MM-DD).", field, rule));
            return null;
        }
    }
}

/// <summary>The Estonian e-invoice operator channel (RIK's e-invoice service; spec N65, N73–N76).</summary>
public static class EstonianOperator
{
    /// <summary>The channel's code.</summary>
    public const string ChannelCode = "ee-operator";

    /// <summary>The most one message (XML and PDF together) may weigh: 10 MB.</summary>
    public const int MaxMessageBytes = 10 * 1024 * 1024;

    /// <summary>
    /// The channel's description: carries e-arve 1.2, sends and receives. Its environment is the local stand-in's
    /// (<see cref="LocalOperatorChannel"/>), the only connection there is.
    /// </summary>
    public static EInvoiceChannelInfo Info { get; } = new(ChannelCode, [EArveFormat.FormatCode], Sends: true, Receives: true) { Environment = EInvoiceEnvironments.Local };

    /// <summary>The operator's file id of a message: at most 20 characters, unique per message key, the same on every retry.</summary>
    /// <param name="messageKey">The message key (<see cref="EInvoiceOutboundMessage.MessageKey"/>).</param>
    public static string FileId(Guid messageKey) => EInvoiceOutboundWorker.FileIdOf(messageKey);
}

/// <summary>
/// A local stand-in for the Estonian operator (local first: no network, no credentials; spec N73–N76). It keeps a
/// receiver register and one mailbox per tenant and registry code in memory (decision: tenants of one server never see
/// each other's mail): a message to a registered receiver lands in that receiver's mailbox in the sender's tenant;
/// <see cref="FetchAsync"/> lists a mailbox's messages every time (the real service has no "mark as read"). The same
/// message key twice is answered "already sent" with the first message id.
/// </summary>
public sealed class LocalOperatorChannel : IEInvoiceChannel
{
    private readonly Lock _gate = new();
    private readonly HashSet<string> _receivers = new(StringComparer.Ordinal);
    private readonly Dictionary<(TenantId? Tenant, string RegistrationNumber), List<EInvoiceInboundMessage>> _mailboxes = [];
    private readonly Dictionary<Guid, string> _sent = [];
    private readonly HashSet<string> _delivered = new(StringComparer.Ordinal);
    private readonly List<EInvoiceOutboundMessage> _accepted = [];
    private int _next;

    /// <summary>Creates an empty operator.</summary>
    public LocalOperatorChannel()
    {
    }

    /// <inheritdoc />
    public string Code => EstonianOperator.ChannelCode;

    /// <summary>When true, every call throws <see cref="EInvoiceChannelUnavailableException"/>.</summary>
    public bool Unavailable { get; set; }

    /// <summary>Every message the operator accepted, in order.</summary>
    public IReadOnlyList<EInvoiceOutboundMessage> Accepted
    {
        get
        {
            lock (_gate)
            {
                return [.. _accepted];
            }
        }
    }

    /// <summary>Adds a company to the receiver register by its registry code.</summary>
    /// <param name="registrationNumber">The registry code.</param>
    public void RegisterReceiver(string registrationNumber)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(registrationNumber);
        lock (_gate)
        {
            _receivers.Add(registrationNumber.Trim());
        }
    }

    /// <summary>
    /// Puts a document into a receiver's mailbox as if a third party had sent it; returns its message id. Without a
    /// tenant (dev tools, tests) the document is listed for that registry code in every tenant.
    /// </summary>
    /// <param name="registrationNumber">The receiver's registry code.</param>
    /// <param name="content">The e-invoice file.</param>
    /// <param name="pdf">Its PDF, or null.</param>
    public string Drop(string registrationNumber, ReadOnlyMemory<byte> content, ReadOnlyMemory<byte>? pdf = null) => Drop(null, registrationNumber, content, pdf);

    /// <summary>Puts a document into a receiver's mailbox in one tenant as if a third party had sent it; returns its message id.</summary>
    /// <param name="tenant">The receiver's tenant, or null for every tenant.</param>
    /// <param name="registrationNumber">The receiver's registry code.</param>
    /// <param name="content">The e-invoice file.</param>
    /// <param name="pdf">Its PDF, or null.</param>
    public string Drop(TenantId? tenant, string registrationNumber, ReadOnlyMemory<byte> content, ReadOnlyMemory<byte>? pdf = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(registrationNumber);
        lock (_gate)
        {
            var id = NextId();
            Mailbox(tenant, registrationNumber.Trim()).Add(new EInvoiceInboundMessage(id, content.ToArray(), Copy(pdf)));
            return id;
        }
    }

    /// <inheritdoc />
    public Task<EInvoiceSendResult> SendAsync(EInvoiceOutboundMessage message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        ThrowIfUnavailable();
        lock (_gate)
        {
            if (_sent.TryGetValue(message.MessageKey, out var existing))
            {
                return Task.FromResult(EInvoiceSendResult.Ok(existing, alreadySent: true));
            }

            var refusal = Refusal(message);
            if (refusal is not null)
            {
                return Task.FromResult(EInvoiceSendResult.Refused(refusal));
            }

            var id = NextId();
            Mailbox(message.Account.Tenant, message.Buyer.RegistrationNumber!.Trim()).Add(new EInvoiceInboundMessage(id, message.Content.ToArray(), Copy(message.Pdf)));
            _sent[message.MessageKey] = id;
            _delivered.Add(id);
            _accepted.Add(message);
            return Task.FromResult(EInvoiceSendResult.Ok(id));
        }
    }

    /// <inheritdoc />
    public Task<EInvoiceDeliveryReport?> GetStatusAsync(EInvoiceChannelAccount account, string messageId, CancellationToken cancellationToken = default)
    {
        ThrowIfUnavailable();
        lock (_gate)
        {
            // The buyer's mailbox has every accepted message at once.
            return Task.FromResult(_delivered.Contains(messageId ?? "") ? new EInvoiceDeliveryReport(EInvoiceDeliveryState.Delivered, null) : null);
        }
    }

    /// <inheritdoc />
    public Task<bool> IsReceiverAsync(EInvoiceChannelAccount account, EInvoiceParty buyer, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(buyer);
        ThrowIfUnavailable();
        lock (_gate)
        {
            return Task.FromResult(buyer.RegistrationNumber is { } registration && _receivers.Contains(registration.Trim()));
        }
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<EInvoiceInboundMessage>> FetchAsync(EInvoiceChannelAccount account, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(account);
        ThrowIfUnavailable();
        lock (_gate)
        {
            if (account.RegistrationNumber is not { } registration)
            {
                return Task.FromResult<IReadOnlyList<EInvoiceInboundMessage>>([]);
            }

            var own = _mailboxes.GetValueOrDefault((account.Tenant, registration.Trim())) ?? [];
            var shared = _mailboxes.GetValueOrDefault((null, registration.Trim())) ?? [];
            IReadOnlyList<EInvoiceInboundMessage> listed = [.. own.Concat(shared).OrderBy(m => m.MessageId, StringComparer.Ordinal)];
            return Task.FromResult(listed);
        }
    }

    /// <summary>Why the operator refuses a message for good, or null when it accepts it.</summary>
    private EInvoiceProblem? Refusal(EInvoiceOutboundMessage message)
    {
        if (message.Format != EArveFormat.FormatCode)
        {
            return new EInvoiceProblem(EInvoiceErrors.FormatNotSupported, $"The operator carries e-arve 1.2 only, not {message.Format}.", "format");
        }

        if (message.Buyer.RegistrationNumber is not { } registration || !_receivers.Contains(registration.Trim()))
        {
            return new EInvoiceProblem(EInvoiceErrors.ReceiverNotRegistered, $"{message.Buyer.Name} is not in the operator's receiver register.");
        }

        if (message.Pdf is not { Length: > 0 })
        {
            return new EInvoiceProblem(EInvoiceErrors.PdfRequired, "The operator needs the invoice's PDF with the e-invoice.");
        }

        var size = (long)message.Content.Length + message.Pdf.Value.Length;
        return size > EstonianOperator.MaxMessageBytes
            ? new EInvoiceProblem(EInvoiceErrors.TooLarge, string.Create(CultureInfo.InvariantCulture, $"The e-invoice and its PDF weigh {size} bytes; the operator takes at most {EstonianOperator.MaxMessageBytes}."))
            : null;
    }

    private List<EInvoiceInboundMessage> Mailbox(TenantId? tenant, string registrationNumber)
    {
        if (!_mailboxes.TryGetValue((tenant, registrationNumber), out var mailbox))
        {
            mailbox = [];
            _mailboxes[(tenant, registrationNumber)] = mailbox;
        }

        return mailbox;
    }

    /// <summary>A copy of the bytes, or null (an absent PDF stays absent, never an empty one).</summary>
    private static ReadOnlyMemory<byte>? Copy(ReadOnlyMemory<byte>? bytes) => bytes is { Length: > 0 } value ? new ReadOnlyMemory<byte>(value.ToArray()) : (ReadOnlyMemory<byte>?)null;

    private string NextId() => string.Create(CultureInfo.InvariantCulture, $"local-{++_next:D8}");

    private void ThrowIfUnavailable()
    {
        if (Unavailable)
        {
            throw new EInvoiceChannelUnavailableException("The local e-invoice operator is unavailable.");
        }
    }
}
