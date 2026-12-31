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
/// carries it in its own field). Credit notes are written as type CRE with negative amounts and quantities, TotalToPay
/// 0.00 and their total as PaymentTotalSum (spec e-invoice-channel-seams decisions 31 and 33).
/// A party's <c>LegalAddress</c> is written only when its street and city are known, and <c>PayToAccount</c>, which
/// the schema requires, from the first payment account, a credit note's too (decisions 25 and 30, #339): a model
/// without any account is refused (E-ARVE-02).
/// What decides something is refused when it is wrong (E-ARVE-03, 04, 06 and 07); texts are cut to the schema's limits,
/// item quantities and prices rounded to 4 decimals, and a payment reference that is not 1 to 20 digits left out
/// (decision 32, #963). Only the file is changed: the model and the printed invoice keep what they have.
/// Parsing refuses DTDs and files with more than one invoice, and drops free text that is not a field. A credit note's
/// quantities are read with the sign of their line's amount, whatever the sender wrote (decision 31).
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

    /// <summary>The most characters of a party's <c>Name</c> and of <c>PayerName</c> (decision 32, ES76).</summary>
    private const int NameLength = 100;

    /// <summary>The most characters of <c>PayToName</c> (decision 32, amendment of 22 Dec 2026, ES76).</summary>
    private const int PayToNameLength = 70;

    /// <summary>The most characters of an item's <c>Description</c> and of a note's text (decision 32, ES76).</summary>
    private const int DescriptionLength = 500;

    /// <summary>The decimals of <c>ItemAmount</c> and <c>ItemPrice</c>, rounded half away from zero (decision 32, ES76c).</summary>
    private const int ItemDecimals = 4;

    /// <summary>The most digits of a payment reference the file carries (decision 32, ES76, ES76a).</summary>
    private const int ReferenceLength = 20;

    /// <summary>The most characters of a registration or VAT number, spaces not counted (E-ARVE-04).</summary>
    private const int PartyNumberLength = 15;

    /// <summary>The most characters of the invoice number (E-ARVE-07).</summary>
    private const int NumberLength = 100;

    /// <summary>The most characters of the credited invoice's number, <c>SourceInvoice</c> (E-ARVE-07).</summary>
    private const int SourceInvoiceLength = 20;

    /// <summary>The program that writes the file, in <c>Header/AppId</c> (decision 33, ES76a).</summary>
    private const string AppId = "NewDay";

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

        // The buyer's registry code is the file's regNumber: a VAT number in its place, or nothing, is not one (decision 32).
        if (string.IsNullOrWhiteSpace(invoice.Buyer.RegistrationNumber))
        {
            errors.Add(new TypedError(
                EInvoiceErrors.BusinessRule,
                "E-ARVE-03: e-arve needs the buyer's registry code (regNumber).",
                "invoice.buyer.registrationNumber",
                "E-ARVE-03",
                CustomerDetails("Give the customer its registry code; documents posted from then on carry it.")));
        }

        CheckLength(invoice.Seller.RegistrationNumber, "invoice.seller.registrationNumber", "the seller's registry code", CompanyDetails);
        CheckLength(invoice.Seller.VatNumber, "invoice.seller.vatNumber", "the seller's VAT number", CompanyDetails);
        CheckLength(invoice.Buyer.RegistrationNumber, "invoice.buyer.registrationNumber", "the buyer's registry code", CustomerNumbers);
        CheckLength(invoice.Buyer.VatNumber, "invoice.buyer.vatNumber", "the buyer's VAT number", CustomerNumbers);

        if (!IsCurrencyCode(invoice.Currency))
        {
            errors.Add(new TypedError(EInvoiceErrors.BusinessRule, "E-ARVE-06: e-arve needs the currency as three capital letters A to Z (ISO 4217).", "invoice.currency", "E-ARVE-06"));
        }

        if (invoice.Number.Length > NumberLength)
        {
            errors.Add(new TypedError(
                EInvoiceErrors.BusinessRule,
                string.Create(CultureInfo.InvariantCulture, $"E-ARVE-07: e-arve takes an invoice number of at most {NumberLength} characters; this one has {invoice.Number.Length}."),
                "invoice.number",
                "E-ARVE-07"));
        }

        // The number is written in PaymentDescription too, whose characters are fewer (the review of #1033).
        if (invoice.Number.EnumerateRunes().Where(rune => !IsPaymentDescriptionCharacter(rune)).Select(rune => (Rune?)rune).FirstOrDefault() is { } wrong)
        {
            errors.Add(new TypedError(
                EInvoiceErrors.BusinessRule,
                string.Create(CultureInfo.InvariantCulture, $"E-ARVE-07: the invoice number is written in the payment description, which takes only the characters U+0020 to U+00FF and Š, š, Ž and ž; this one has U+{wrong.Value:X4}."),
                "invoice.number",
                "E-ARVE-07"));
        }

        // Only a credit note names the invoice it credits (SourceInvoice).
        if (invoice.Kind == EInvoiceKind.CreditNote && invoice.PrecedingInvoice is { } preceding && preceding.Number.Length > SourceInvoiceLength)
        {
            errors.Add(new TypedError(
                EInvoiceErrors.BusinessRule,
                string.Create(CultureInfo.InvariantCulture, $"E-ARVE-07: e-arve takes the credited invoice's number with at most {SourceInvoiceLength} characters; this one has {preceding.Number.Length}."),
                "invoice.precedingInvoice.number",
                "E-ARVE-07"));
        }

        errors.AddRange(EInvoiceXml.CheckText(invoice, XmlTextRule));
        return errors;

        // E-ARVE-04: a registration or VAT number of at most 15 characters, spaces not counted, as the file writes it.
        void CheckLength(string? number, string field, string whose, SuggestedCommand suggestion)
        {
            if (WithoutSpaces(number) is { Length: > PartyNumberLength } written)
            {
                errors.Add(new TypedError(
                    EInvoiceErrors.BusinessRule,
                    string.Create(CultureInfo.InvariantCulture, $"E-ARVE-04: e-arve takes at most {PartyNumberLength} characters for {whose}, spaces not counted; it has {written.Length}."),
                    field,
                    "E-ARVE-04",
                    suggestion));
            }
        }
    }

    /// <summary>The way out of a seller's number e-arve cannot take: the company details, which documents posted from then on carry.</summary>
    private static readonly SuggestedCommand CompanyDetails = new(
        ContractNameAttribute.Of(typeof(global::NewDay.Modules.Finance.SetCompanyDetails))!,
        "Correct the number in the company details; documents posted from then on carry it.");

    /// <summary>The way out of a buyer's number e-arve cannot take.</summary>
    private static readonly SuggestedCommand CustomerNumbers = CustomerDetails("Correct the customer's number; documents posted from then on carry it.");

    private static SuggestedCommand CustomerDetails(string reason) =>
        new(ContractNameAttribute.Of(typeof(global::NewDay.Modules.Sales.UpdateCustomer))!, reason);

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
        // One block per (vatId, rate, reference): O shares TAX 0% with Z/K/G/AE but keeps a block of its own (N68). A
        // block names the invoice's currency, a line's VAT does not (decision 33).
        var blocks = invoice.VatBreakdown
            .GroupBy(b => TreatmentOf(b.CategoryCode, b.Rate))
            .Select(g => Vat(g.Key, sign * g.Sum(b => b.TaxableAmount), sign * g.Sum(b => b.TaxAmount), invoice.Currency));
        var account = invoice.PaymentAccounts.Count > 0 ? invoice.PaymentAccounts[0] : null;

        // Written in both of its places, or in neither (decisions 32 and 33).
        var reference = ReferenceOf(invoice.PaymentReference);
        var root = new XElement(
            Root,
            new XElement(
                "Header",

                // First, as the schema orders it; left out where the channel is a stand-in (e-invoice-channel-seams, decision 28).
                context.Test is { } test ? new XElement("Test", test ? "YES" : "NO") : null,
                new XElement("Date", Date(context.FileDate)),
                new XElement("FileId", context.FileId),
                new XElement("AppId", AppId),
                new XElement("Version", "1.2")),
            new XElement(
                "Invoice",

                // The channel's id when it gave one; the number stays everywhere else (decision 27).
                new XAttribute("invoiceId", context.DocumentId ?? invoice.Number),
                new XAttribute("regNumber", WithoutSpaces(invoice.Buyer.RegistrationNumber) ?? WithoutSpaces(invoice.Buyer.VatNumber) ?? ""),
                new XAttribute("sellerRegnumber", WithoutSpaces(invoice.Seller.RegistrationNumber) ?? ""),
                new XElement(
                    "InvoiceParties",
                    Party("SellerParty", invoice.Seller, invoice.PaymentAccounts),
                    Party("BuyerParty", invoice.Buyer, [])),
                new XElement(
                    "InvoiceInformation",
                    new XElement("Type", new XAttribute("type", credit ? "CRE" : "DEB"), credit && invoice.PrecedingInvoice is { } preceding ? new XElement("SourceInvoice", preceding.Number) : null),
                    new XElement("DocumentName", credit ? "Kreeditarve" : "Arve"),
                    new XElement("InvoiceNumber", invoice.Number),
                    reference is null ? null : new XElement("PaymentReferenceNumber", reference),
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
                new XElement("InvoiceItem", new XElement("InvoiceItemGroup", invoice.Lines.Select((l, i) => Item(l, i + 1, sign)))),
                invoice.Notes.Select(n => new XElement("AdditionalInformation", new XElement("InformationName", "Märkus"), new XElement("InformationContent", EInvoiceText.Cut(n, DescriptionLength)))),
                new XElement(
                    "PaymentInfo",
                    new XElement("Currency", invoice.Currency),
                    reference is null ? null : new XElement("PaymentRefId", reference),

                    // What is paid, in words, and never cut: the number is checked against its own limit (E-ARVE-07).
                    new XElement("PaymentDescription", (credit ? "Kreeditarve " : "Arve ") + invoice.Number),
                    new XElement("Payable", credit || toPay <= 0m ? "NO" : "YES"),
                    invoice.DueDate is { } payDue ? new XElement("PayDueDate", Date(payDue)) : null,

                    // A credit note's is its total, negative, while TotalToPay stays 0.00 and Payable NO (decision 33).
                    new XElement("PaymentTotalSum", Amount(credit ? sign * totals.TaxInclusive : toPay)),
                    new XElement("PayerName", EInvoiceText.Cut(invoice.Buyer.Name, NameLength)),
                    new XElement("PaymentId", invoice.Number),

                    // Required by the schema, right before PayToName; without an account Validate refuses (E-ARVE-02).
                    account is null ? null : new XElement("PayToAccount", account.Iban),
                    new XElement("PayToName", EInvoiceText.Cut(invoice.Seller.Name, PayToNameLength)),
                    account?.Bic is { } bic ? new XElement("PayToBIC", bic) : null)),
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
        var quantity = r.OptionalAmount(detail?.Element("ItemAmount"), at + ".quantity", "BT-129") ?? 1m;
        if (sign < 0m)
        {
            // A credit note's quantity has the sign of its line's amount in the model, whatever the sender wrote; with an
            // amount of 0 it is positive (decision 31, ES72, ES73).
            quantity = amount < 0m ? -Math.Abs(quantity) : Math.Abs(quantity);
        }

        // e-arve units are free text, so every line is in units of one (C62); line ids are positions.
        return new EInvoiceLine(
            (index + 1).ToString(CultureInfo.InvariantCulture),
            Text(item.Element("Description")) ?? "",
            quantity,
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

    /// <summary>
    /// A party: its name cut to 100 characters, its registration and VAT numbers without spaces (decision 32, ES75, ES76),
    /// and the seller's accounts.
    /// </summary>
    private static XElement Party(string name, EInvoiceParty party, IReadOnlyList<EInvoicePaymentAccount> accounts) => new(
        name,
        new XElement("Name", EInvoiceText.Cut(party.Name, NameLength)),
        WithoutSpaces(party.RegistrationNumber) is { } registration ? new XElement("RegNumber", registration) : null,
        WithoutSpaces(party.VatNumber) is { } vat ? new XElement("VATRegNumber", vat) : null,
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

    /// <summary>
    /// A line, numbered by its place from 1 (decision 33). Its quantity has the document's sign, so quantity × price is
    /// its sum on a credit note too (decision 31), and quantity and price have 4 decimals at most, rounded half away from
    /// zero. <c>ItemSum</c> is the line's own amount and is not recomputed from them (decision 32, ES76c).
    /// </summary>
    private static XElement Item(EInvoiceLine line, int rowNo, decimal sign)
    {
        // Item VAT as postings round it: per line, half away from zero (spec N66).
        var vat = Math.Round(line.NetAmount * line.Vat.Rate / 100m, 2, MidpointRounding.AwayFromZero);
        var quantity = Math.Round(line.Quantity, ItemDecimals, MidpointRounding.AwayFromZero);
        return new XElement(
            "ItemEntry",
            new XElement("RowNo", rowNo.ToString(CultureInfo.InvariantCulture)),
            new XElement("Description", EInvoiceText.Cut(line.ItemName, DescriptionLength)),
            new XElement(
                "ItemDetailInfo",
                new XElement("ItemAmount", Number(quantity == 0m ? 0m : sign * quantity)),
                new XElement("ItemPrice", Amount(Math.Round(line.NetPrice, ItemDecimals, MidpointRounding.AwayFromZero)))),
            new XElement("ItemSum", Amount(sign * line.NetAmount)),
            Vat(TreatmentOf(line.Vat.Code, line.Vat.Rate), sign * line.NetAmount, sign * vat, currency: null),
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

    /// <summary>
    /// A <c>VAT</c> element (e-arve 1.2 <c>VATRecord</c>): after <c>VATSum</c> the currency, which a block of
    /// <c>InvoiceSumGroup</c> names and a line's VAT does not (decision 33), then the reference, when there is one.
    /// </summary>
    private static XElement Vat((string VatId, decimal Rate, string? ReferenceId) treatment, decimal sumBeforeVat, decimal vatSum, string? currency) => new(
        "VAT",
        new XAttribute("vatId", treatment.VatId),
        new XElement("SumBeforeVAT", Amount(sumBeforeVat)),
        new XElement("VATRate", Number(treatment.Rate)),
        new XElement("VATSum", Amount(vatSum)),
        currency is null ? null : new XElement("Currency", currency),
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

    /// <summary>A registration or VAT number as the file writes it and E-ARVE-04 measures it: without spaces; none when blank.</summary>
    private static string? WithoutSpaces(string? number) =>
        string.IsNullOrWhiteSpace(number) ? null : string.Concat(number.Where(c => !char.IsWhiteSpace(c)));

    /// <summary>
    /// The payment reference the file carries: 1 to 20 digits, spaces at the ends not counted or written; otherwise none,
    /// and the PDF still shows it (decision 32, ES76, ES76a).
    /// </summary>
    private static string? ReferenceOf(string? reference) =>
        reference?.Trim() is { Length: >= 1 and <= ReferenceLength } digits && digits.All(char.IsAsciiDigit) ? digits : null;

    /// <summary>Three capital letters A to Z, the form of an ISO 4217 code (E-ARVE-06).</summary>
    private static bool IsCurrencyCode(string? currency) => currency is { Length: 3 } && currency.All(char.IsAsciiLetterUpper);

    /// <summary>A character <c>PaymentDescription</c> takes: U+0020 to U+00FF, and Š, š, Ž and ž (E-ARVE-07).</summary>
    private static bool IsPaymentDescriptionCharacter(Rune rune) => rune.Value is (>= 0x20 and <= 0xFF) or 0x160 or 0x161 or 0x17D or 0x17E;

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
    /// The channel's description: carries e-arve 1.2, sends and receives, and a company makes an agreement with the operator. Its environment is the local stand-in's
    /// (<see cref="LocalOperatorChannel"/>), the only connection there is.
    /// </summary>
    public static EInvoiceChannelInfo Info { get; } = new(ChannelCode, [EArveFormat.FormatCode], Sends: true, Receives: true) { Environment = EInvoiceEnvironments.Local, Onboards = true };

    /// <summary>The operator's file id of a message: at most 20 characters, unique per message key, the same on every retry.</summary>
    /// <param name="messageKey">The message key (<see cref="EInvoiceOutboundMessage.MessageKey"/>).</param>
    public static string FileId(Guid messageKey) => EInvoiceOutboundWorker.FileIdOf(messageKey);
}

/// <summary>
/// A local stand-in for the Estonian operator (local first: no network, no credentials; spec N73–N76). It keeps a
/// receiver register and one mailbox per tenant and registry code in memory (decision: tenants of one server never see
/// each other's mail): a message to a registered receiver lands in that receiver's mailbox in the sender's tenant;
/// <see cref="FetchAsync"/> lists a mailbox's messages every time (the real service has no "mark as read"). The same
/// message key twice is answered "already sent" with the first message id. It agrees to every connection and keeps none: it
/// sends and receives without one (spec e-invoice-channel-seams, decisions 1 and 24).
/// </summary>
public sealed class LocalOperatorChannel : IEInvoiceChannel, IEInvoiceOnboarding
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

    /// <inheritdoc />
    public Task<EInvoiceConnectionResult> ConnectAsync(EInvoiceChannelAccount account, bool sendOnly, CancellationToken cancellationToken = default) => Agree();

    /// <inheritdoc />
    public Task<EInvoiceConnectionResult> DisconnectAsync(EInvoiceChannelAccount account, CancellationToken cancellationToken = default) => Agree();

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

    private Task<EInvoiceConnectionResult> Agree() => Unavailable
        ? Task.FromException<EInvoiceConnectionResult>(new EInvoiceChannelUnavailableException("The local e-invoice operator is unavailable."))
        : Task.FromResult(new EInvoiceConnectionResult(true, null, null));

    private void ThrowIfUnavailable()
    {
        if (Unavailable)
        {
            throw new EInvoiceChannelUnavailableException("The local e-invoice operator is unavailable.");
        }
    }
}
