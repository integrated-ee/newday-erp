using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using NewDay.Kernel;
using NewDay.Modules.EInvoicing;

namespace NewDay.Localization.EU;

/// <summary>
/// Peppol BIS Billing 3.0 (UBL 2.1 Invoice and CreditNote, an EN 16931 syntax) as an e-invoice format (spec e-invoicing
/// §8, N59–N64): serializes the model and parses received UBL into fields only. Untrusted input: DTDs are refused, a
/// malformed amount or date is a typed problem naming its business term, notes and payment terms text are dropped.
/// </summary>
public sealed class PeppolBisBillingFormat : IEInvoiceFormat
{
    /// <summary>The format's code.</summary>
    public const string FormatCode = "peppol-bis-billing-3";

    /// <summary>The specification identifier (BT-24) written to <c>cbc:CustomizationID</c>.</summary>
    public const string CustomizationId = "urn:cen.eu:en16931:2017#compliant#urn:fdc:peppol.eu:2017:poacc:billing:3.0";

    /// <summary>The business process (BT-23) written to <c>cbc:ProfileID</c>.</summary>
    public const string ProfileId = "urn:fdc:peppol.eu:2017:poacc:billing:01:1.0";

    /// <summary>The UBL 2.1 Invoice namespace.</summary>
    public const string InvoiceNamespace = "urn:oasis:names:specification:ubl:schema:xsd:Invoice-2";

    /// <summary>The UBL 2.1 CreditNote namespace.</summary>
    public const string CreditNoteNamespace = "urn:oasis:names:specification:ubl:schema:xsd:CreditNote-2";

    /// <summary>The UBL common aggregate components namespace (<c>cac</c>).</summary>
    public const string CacNamespace = "urn:oasis:names:specification:ubl:schema:xsd:CommonAggregateComponents-2";

    /// <summary>The UBL common basic components namespace (<c>cbc</c>).</summary>
    public const string CbcNamespace = "urn:oasis:names:specification:ubl:schema:xsd:CommonBasicComponents-2";

    private static readonly XNamespace Cac = CacNamespace;
    private static readonly XNamespace Cbc = CbcNamespace;
    private static readonly XName InvoiceRoot = XName.Get("Invoice", InvoiceNamespace);
    private static readonly XName CreditNoteRoot = XName.Get("CreditNote", CreditNoteNamespace);

    /// <summary>The rule of text UBL cannot carry (characters outside XML 1.0).</summary>
    public const string XmlTextRule = "PEPPOL-XML-TEXT";

    /// <summary>The one instance.</summary>
    public static PeppolBisBillingFormat Instance { get; } = new();

    /// <inheritdoc />
    public string Code => FormatCode;

    /// <inheritdoc />
    public string MediaType => "application/xml";

    /// <inheritdoc />
    public string FileExtension => ".xml";

    /// <inheritdoc />
    public bool Recognizes(ReadOnlySpan<byte> content) => EInvoiceXml.RootOf(content) is { } root && (root == InvoiceRoot || root == CreditNoteRoot);

    /// <inheritdoc />
    public IReadOnlyList<TypedError> Validate(EInvoice invoice)
    {
        ArgumentNullException.ThrowIfNull(invoice);
        var errors = new List<TypedError>();
        if (invoice.Seller.ElectronicAddress is null)
        {
            errors.Add(new TypedError(EInvoiceErrors.BusinessRule, "PEPPOL-EN16931-R020: The seller needs an electronic address.", "invoice.seller.electronicAddress", "PEPPOL-EN16931-R020"));
        }

        if (invoice.Buyer.ElectronicAddress is null)
        {
            errors.Add(new TypedError(EInvoiceErrors.BusinessRule, "PEPPOL-EN16931-R010: The buyer needs an electronic address.", "invoice.buyer.electronicAddress", "PEPPOL-EN16931-R010"));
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
        var currency = invoice.Currency;
        var root = new XElement(
            credit ? CreditNoteRoot : InvoiceRoot,
            new XAttribute(XNamespace.Xmlns + "cac", CacNamespace),
            new XAttribute(XNamespace.Xmlns + "cbc", CbcNamespace),
            new XElement(Cbc + "CustomizationID", CustomizationId),
            new XElement(Cbc + "ProfileID", ProfileId),
            new XElement(Cbc + "ID", invoice.Number),
            new XElement(Cbc + "IssueDate", Date(invoice.IssueDate)),
            credit || invoice.DueDate is not { } due ? null : new XElement(Cbc + "DueDate", Date(due)),
            new XElement(Cbc + (credit ? "CreditNoteTypeCode" : "InvoiceTypeCode"), credit ? "381" : "380"),
            invoice.Notes.Select(n => new XElement(Cbc + "Note", n)),
            invoice.TaxPointDate is { } taxPoint ? new XElement(Cbc + "TaxPointDate", Date(taxPoint)) : null,
            new XElement(Cbc + "DocumentCurrencyCode", currency),
            invoice.TaxCurrency is { } taxCurrency ? new XElement(Cbc + "TaxCurrencyCode", taxCurrency) : null,
            invoice.BuyerReference is { } reference ? new XElement(Cbc + "BuyerReference", reference) : null,
            invoice.PrecedingInvoice is { } preceding
                ? new XElement(
                    Cac + "BillingReference",
                    new XElement(
                        Cac + "InvoiceDocumentReference",
                        new XElement(Cbc + "ID", preceding.Number),
                        preceding.IssueDate is { } issued ? new XElement(Cbc + "IssueDate", Date(issued)) : null))
                : null,
            new XElement(Cac + "AccountingSupplierParty", Party(invoice.Seller)),
            new XElement(Cac + "AccountingCustomerParty", Party(invoice.Buyer)),
            PaymentMeans(invoice),
            TaxTotals(invoice),
            new XElement(
                Cac + "LegalMonetaryTotal",
                Money("LineExtensionAmount", invoice.Totals.LineNetTotal, currency),
                Money("TaxExclusiveAmount", invoice.Totals.TaxExclusive, currency),
                Money("TaxInclusiveAmount", invoice.Totals.TaxInclusive, currency),
                invoice.Totals.AllowanceTotal != 0m ? Money("AllowanceTotalAmount", invoice.Totals.AllowanceTotal, currency) : null,
                invoice.Totals.ChargeTotal != 0m ? Money("ChargeTotalAmount", invoice.Totals.ChargeTotal, currency) : null,
                invoice.Totals.Prepaid != 0m ? Money("PrepaidAmount", invoice.Totals.Prepaid, currency) : null,
                invoice.Totals.Rounding != 0m ? Money("PayableRoundingAmount", invoice.Totals.Rounding, currency) : null,
                Money("PayableAmount", invoice.Totals.Payable, currency)),
            invoice.Lines.Select(l => Line(l, credit, currency)));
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
        if (root.Name != InvoiceRoot && root.Name != CreditNoteRoot)
        {
            return new EInvoiceParseResult(null, [new EInvoiceProblem(EInvoiceErrors.UnknownFormat, "The root element is not a UBL 2.1 Invoice or CreditNote.")]);
        }

        var reader = new FieldReader();
        var invoice = Read(root, root.Name == CreditNoteRoot, reader);
        return reader.Problems.Count > 0 ? new EInvoiceParseResult(null, reader.Problems) : new EInvoiceParseResult(invoice, []);
    }

    private static EInvoice Read(XElement root, bool credit, FieldReader r)
    {
        var currency = Text(root.Element(Cbc + "DocumentCurrencyCode")) ?? "";
        var taxCurrency = Text(root.Element(Cbc + "TaxCurrencyCode"));
        var means = root.Elements(Cac + "PaymentMeans").ToArray();
        var preceding = root.Element(Cac + "BillingReference")?.Element(Cac + "InvoiceDocumentReference");
        var lines = root.Elements(Cac + (credit ? "CreditNoteLine" : "InvoiceLine")).Select((l, i) => ReadLine(l, i, credit, r)).ToArray();
        var (taxTotal, taxInTaxCurrency, breakdown) = ReadTaxTotals(root, currency, taxCurrency, r);
        var totals = root.Element(Cac + "LegalMonetaryTotal");
        return new EInvoice(
            credit ? EInvoiceKind.CreditNote : EInvoiceKind.Invoice,
            Text(root.Element(Cbc + "ID")) ?? "",
            r.Date(root.Element(Cbc + "IssueDate"), "invoice.issueDate", "BT-2") ?? default,
            credit
                ? r.OptionalDate(means.Select(m => m.Element(Cbc + "PaymentDueDate")).FirstOrDefault(e => e is not null), "invoice.dueDate", "BT-9")
                : r.OptionalDate(root.Element(Cbc + "DueDate"), "invoice.dueDate", "BT-9"),
            r.OptionalDate(root.Element(Cbc + "TaxPointDate"), "invoice.taxPointDate", "BT-7"),
            currency,
            taxCurrency,
            Text(root.Element(Cbc + "BuyerReference")),
            means.Select(m => Text(m.Element(Cbc + "PaymentID"))).FirstOrDefault(t => t is not null),
            preceding is null
                ? null
                : new EInvoicePrecedingInvoice(Text(preceding.Element(Cbc + "ID")) ?? "", r.OptionalDate(preceding.Element(Cbc + "IssueDate"), "invoice.precedingInvoice.issueDate", "BT-26")),
            ReadParty(root.Element(Cac + "AccountingSupplierParty")?.Element(Cac + "Party")),
            ReadParty(root.Element(Cac + "AccountingCustomerParty")?.Element(Cac + "Party")),
            [.. means.Select(m => m.Element(Cac + "PayeeFinancialAccount")).OfType<XElement>().Select(a => new EInvoicePaymentAccount(
                Text(a.Element(Cbc + "ID")) ?? "",
                Text(a.Element(Cac + "FinancialInstitutionBranch")?.Element(Cbc + "ID")),
                Text(a.Element(Cbc + "Name"))))],
            lines,
            breakdown,
            new EInvoiceTotals(
                r.Amount(totals?.Element(Cbc + "LineExtensionAmount"), "invoice.totals.lineNetTotal", "BT-106") ?? 0m,
                r.OptionalAmount(totals?.Element(Cbc + "AllowanceTotalAmount"), "invoice.totals.allowanceTotal", "BT-107") ?? 0m,
                r.OptionalAmount(totals?.Element(Cbc + "ChargeTotalAmount"), "invoice.totals.chargeTotal", "BT-108") ?? 0m,
                r.Amount(totals?.Element(Cbc + "TaxExclusiveAmount"), "invoice.totals.taxExclusive", "BT-109") ?? 0m,
                taxTotal,
                taxInTaxCurrency,
                r.Amount(totals?.Element(Cbc + "TaxInclusiveAmount"), "invoice.totals.taxInclusive", "BT-112") ?? 0m,
                r.OptionalAmount(totals?.Element(Cbc + "PrepaidAmount"), "invoice.totals.prepaid", "BT-113") ?? 0m,
                r.OptionalAmount(totals?.Element(Cbc + "PayableRoundingAmount"), "invoice.totals.rounding", "BT-114") ?? 0m,
                r.Amount(totals?.Element(Cbc + "PayableAmount"), "invoice.totals.payable", "BT-115") ?? 0m),
            []);
    }

    private static (decimal TaxTotal, decimal? InTaxCurrency, EInvoiceVatBreakdown[] Breakdown) ReadTaxTotals(XElement root, string currency, string? taxCurrency, FieldReader r)
    {
        var taxTotal = 0m;
        decimal? inTaxCurrency = null;
        var breakdown = new List<EInvoiceVatBreakdown>();
        foreach (var total in root.Elements(Cac + "TaxTotal"))
        {
            var amount = total.Element(Cbc + "TaxAmount");
            var amountCurrency = (string?)amount?.Attribute("currencyID");
            if (taxCurrency is not null && amountCurrency == taxCurrency && amountCurrency != currency)
            {
                inTaxCurrency = r.Amount(amount, "invoice.totals.taxTotalInTaxCurrency", "BT-111");
                continue;
            }

            taxTotal = r.Amount(amount, "invoice.totals.taxTotal", "BT-110") ?? 0m;
            foreach (var subtotal in total.Elements(Cac + "TaxSubtotal"))
            {
                var at = string.Create(CultureInfo.InvariantCulture, $"invoice.vatBreakdown[{breakdown.Count}]");
                var category = subtotal.Element(Cac + "TaxCategory");
                breakdown.Add(new EInvoiceVatBreakdown(
                    Text(category?.Element(Cbc + "ID")) ?? "",
                    r.OptionalAmount(category?.Element(Cbc + "Percent"), at + ".rate", "BT-119") ?? 0m,
                    r.Amount(subtotal.Element(Cbc + "TaxableAmount"), at + ".taxableAmount", "BT-116") ?? 0m,
                    r.Amount(subtotal.Element(Cbc + "TaxAmount"), at + ".taxAmount", "BT-117") ?? 0m,
                    Text(category?.Element(Cbc + "TaxExemptionReasonCode")),
                    Text(category?.Element(Cbc + "TaxExemptionReason"))));
            }
        }

        return (taxTotal, taxCurrency is null ? null : inTaxCurrency, [.. breakdown]);
    }

    private static EInvoiceLine ReadLine(XElement line, int index, bool credit, FieldReader r)
    {
        var at = string.Create(CultureInfo.InvariantCulture, $"invoice.lines[{index}]");
        var quantity = line.Element(Cbc + (credit ? "CreditedQuantity" : "InvoicedQuantity"));
        var item = line.Element(Cac + "Item");
        var category = item?.Element(Cac + "ClassifiedTaxCategory");
        return new EInvoiceLine(
            Text(line.Element(Cbc + "ID")) ?? "",
            Text(item?.Element(Cbc + "Name")) ?? "",
            r.Amount(quantity, at + ".quantity", "BT-129") ?? 0m,
            Text(quantity?.Attribute("unitCode")?.Value) ?? "C62",
            r.Amount(line.Element(Cac + "Price")?.Element(Cbc + "PriceAmount"), at + ".netPrice", "BT-146") ?? 0m,
            r.Amount(line.Element(Cbc + "LineExtensionAmount"), at + ".netAmount", "BT-131") ?? 0m,
            new EInvoiceVatCategory(Text(category?.Element(Cbc + "ID")) ?? "", r.OptionalAmount(category?.Element(Cbc + "Percent"), at + ".vat.rate", "BT-152") ?? 0m));
    }

    private static EInvoiceParty ReadParty(XElement? party)
    {
        var address = party?.Element(Cac + "PostalAddress");
        var endpoint = party?.Element(Cbc + "EndpointID");
        var vat = party?.Elements(Cac + "PartyTaxScheme").FirstOrDefault(s => Text(s.Element(Cac + "TaxScheme")?.Element(Cbc + "ID")) == "VAT");
        var legal = party?.Element(Cac + "PartyLegalEntity");
        return new EInvoiceParty(
            Text(legal?.Element(Cbc + "RegistrationName")) ?? Text(party?.Element(Cac + "PartyName")?.Element(Cbc + "Name")) ?? "",
            Text(legal?.Element(Cbc + "CompanyID")),
            Text(vat?.Element(Cbc + "CompanyID")),
            address is null
                ? null
                : new EInvoiceAddress(
                    Text(address.Element(Cbc + "StreetName")),
                    Text(address.Element(Cbc + "CityName")),
                    Text(address.Element(Cbc + "PostalZone")),
                    Text(address.Element(Cac + "Country")?.Element(Cbc + "IdentificationCode")) ?? ""),
            Text(endpoint) is { } value ? new EInvoiceElectronicAddress((string?)endpoint!.Attribute("schemeID") ?? "", value) : null);
    }

    private static XElement Party(EInvoiceParty party) => new(
        Cac + "Party",
        party.ElectronicAddress is { } endpoint ? new XElement(Cbc + "EndpointID", new XAttribute("schemeID", endpoint.Scheme), endpoint.Value) : null,
        new XElement(Cac + "PartyName", new XElement(Cbc + "Name", party.Name)),
        party.Address is { } address
            ? new XElement(
                Cac + "PostalAddress",
                address.Line1 is { } line ? new XElement(Cbc + "StreetName", line) : null,
                address.City is { } city ? new XElement(Cbc + "CityName", city) : null,
                address.PostalCode is { } postal ? new XElement(Cbc + "PostalZone", postal) : null,
                new XElement(Cac + "Country", new XElement(Cbc + "IdentificationCode", address.CountryCode)))
            : null,
        party.VatNumber is { } vat
            ? new XElement(Cac + "PartyTaxScheme", new XElement(Cbc + "CompanyID", vat), new XElement(Cac + "TaxScheme", new XElement(Cbc + "ID", "VAT")))
            : null,
        new XElement(
            Cac + "PartyLegalEntity",
            new XElement(Cbc + "RegistrationName", party.Name),
            party.RegistrationNumber is { } registration ? new XElement(Cbc + "CompanyID", registration) : null));

    /// <summary>One payment means per account (SEPA credit transfer, code 58), each with the payment reference.</summary>
    private static IEnumerable<XElement> PaymentMeans(EInvoice invoice)
    {
        var dueOnCredit = invoice.Kind == EInvoiceKind.CreditNote ? invoice.DueDate : null;
        XElement Means(EInvoicePaymentAccount? account) => new(
            Cac + "PaymentMeans",
            new XElement(Cbc + "PaymentMeansCode", account is null ? "1" : "58"),
            dueOnCredit is { } due ? new XElement(Cbc + "PaymentDueDate", Date(due)) : null,
            invoice.PaymentReference is { } reference ? new XElement(Cbc + "PaymentID", reference) : null,
            account is null
                ? null
                : new XElement(
                    Cac + "PayeeFinancialAccount",
                    new XElement(Cbc + "ID", account.Iban),
                    account.AccountName is { } name ? new XElement(Cbc + "Name", name) : null,
                    account.Bic is { } bic ? new XElement(Cac + "FinancialInstitutionBranch", new XElement(Cbc + "ID", bic)) : null));

        if (invoice.PaymentAccounts.Count > 0)
        {
            return invoice.PaymentAccounts.Select(Means);
        }

        return invoice.PaymentReference is not null || dueOnCredit is not null ? [Means(null)] : [];
    }

    private static IEnumerable<XElement> TaxTotals(EInvoice invoice)
    {
        yield return new XElement(
            Cac + "TaxTotal",
            Money("TaxAmount", invoice.Totals.TaxTotal, invoice.Currency),
            invoice.VatBreakdown.Select(b => new XElement(
                Cac + "TaxSubtotal",
                Money("TaxableAmount", b.TaxableAmount, invoice.Currency),
                Money("TaxAmount", b.TaxAmount, invoice.Currency),
                new XElement(
                    Cac + "TaxCategory",
                    new XElement(Cbc + "ID", b.CategoryCode),
                    new XElement(Cbc + "Percent", Number(b.Rate)),
                    b.ExemptionReasonCode is { } code ? new XElement(Cbc + "TaxExemptionReasonCode", code) : null,
                    b.ExemptionReason is { } reason ? new XElement(Cbc + "TaxExemptionReason", reason) : null,
                    new XElement(Cac + "TaxScheme", new XElement(Cbc + "ID", "VAT"))))));
        if (invoice.TaxCurrency is { } taxCurrency && invoice.Totals.TaxTotalInTaxCurrency is { } inTaxCurrency)
        {
            yield return new XElement(Cac + "TaxTotal", Money("TaxAmount", inTaxCurrency, taxCurrency));
        }
    }

    private static XElement Line(EInvoiceLine line, bool credit, string currency) => new(
        Cac + (credit ? "CreditNoteLine" : "InvoiceLine"),
        new XElement(Cbc + "ID", line.Id),
        new XElement(Cbc + (credit ? "CreditedQuantity" : "InvoicedQuantity"), new XAttribute("unitCode", line.UnitCode), Number(line.Quantity)),
        Money("LineExtensionAmount", line.NetAmount, currency),
        new XElement(
            Cac + "Item",
            new XElement(Cbc + "Name", line.ItemName),
            new XElement(
                Cac + "ClassifiedTaxCategory",
                new XElement(Cbc + "ID", line.Vat.Code),
                new XElement(Cbc + "Percent", Number(line.Vat.Rate)),
                new XElement(Cac + "TaxScheme", new XElement(Cbc + "ID", "VAT")))),
        new XElement(Cac + "Price", Money("PriceAmount", line.NetPrice, currency)));

    private static XElement Money(string name, decimal amount, string currency) =>
        new(Cbc + name, new XAttribute("currencyID", currency), amount.ToString("0.00############################", CultureInfo.InvariantCulture));

    private static string Number(decimal value) => value.ToString(CultureInfo.InvariantCulture);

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
