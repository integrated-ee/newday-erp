using System.Globalization;
using NewDay.Modules.Documents;
using NewDay.Modules.Sales;

namespace NewDay.Modules.EInvoicing;

/// <summary>What the builder needs besides the document: the seller's country and the slots' answers.</summary>
/// <param name="SellerCountry">The company's country (BT-40).</param>
/// <param name="VatCodes">The VAT code of each tax category on the document, by category code.</param>
/// <param name="SellerAddress">The seller's electronic address, or null.</param>
/// <param name="BuyerAddress">The buyer's electronic address, or null.</param>
/// <param name="BuyerCountry">The country in the posted snapshot of the buyer, or null; used when it is two capital letters.</param>
public sealed record EInvoiceBuildContext(
    string SellerCountry,
    IReadOnlyDictionary<string, EInvoiceVatCode> VatCodes,
    EInvoiceElectronicAddress? SellerAddress = null,
    EInvoiceElectronicAddress? BuyerAddress = null,
    string? BuyerCountry = null);

/// <summary>
/// Builds the EN 16931 model from the documents module's model of a posted document (spec §2), so the e-invoice says
/// exactly what the PDF says: the party snapshot, never the customer's current record, and the seller and tax category
/// texts of the document model, which come from the posting's issued snapshot (#262, spec N4a), never today's profile. Pure.
/// </summary>
public static class EInvoiceBuilder
{
    /// <summary>The model of a posted invoice (spec N4–N11).</summary>
    /// <param name="document">The invoice's document model.</param>
    /// <param name="context">The seller's country and the slots' answers.</param>
    public static EInvoice FromInvoice(SalesInvoiceDocument document, EInvoiceBuildContext context)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(context);
        var lines = Lines(document.Lines, context, 1m);
        var breakdown = Breakdown(document.TaxLines, context, 1m);
        var taxCurrency = string.Equals(document.Currency, document.BaseCurrency, StringComparison.Ordinal) ? null : document.BaseCurrency;
        return new EInvoice(
            EInvoiceKind.Invoice,
            document.Number,
            document.DocumentDate,
            document.DueDate,
            document.SupplyDate,
            document.Currency,
            taxCurrency,
            Text(document.Reference),
            Text(document.PaymentReference),
            null,
            Seller(document.Company, context),
            Buyer(document.Customer, context),
            Accounts(document.Company),
            lines,
            breakdown,
            Totals(document.Totals.Net, document.Totals.Tax, document.Totals.Total, taxCurrency is null ? null : document.Totals.TaxBaseCurrency),
            [.. document.Notes]);
    }

    /// <summary>
    /// The model of a posted credit memo (spec N8): kind credit note, the credited invoice as preceding invoice, amounts
    /// positive, and the seller's accounts like an invoice's (spec e-invoice-channel-seams decision 30, #339).
    /// </summary>
    /// <param name="document">The credit memo's document model (whose amounts are negative, as printed).</param>
    /// <param name="context">The seller's country and the slots' answers.</param>
    public static EInvoice FromCreditMemo(SalesCreditMemoDocument document, EInvoiceBuildContext context)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(context);

        // The document model prints a credit memo negative; EN 16931 keeps a credit note positive (type 381).
        const decimal sign = -1m;
        var taxCurrency = string.Equals(document.Currency, document.BaseCurrency, StringComparison.Ordinal) ? null : document.BaseCurrency;
        return new EInvoice(
            EInvoiceKind.CreditNote,
            document.Number,
            document.DocumentDate,
            null,
            document.VatDate != document.DocumentDate ? document.VatDate : null,
            document.Currency,
            taxCurrency,
            null,
            null,
            new EInvoicePrecedingInvoice(document.CreditedInvoiceNumber, document.CreditedInvoiceDate),
            Seller(document.Company, context),
            Buyer(document.Customer, context),
            Accounts(document.Company),
            Lines(document.Lines, context, sign),
            Breakdown(document.TaxLines, context, sign),
            Totals(sign * document.Totals.Net, sign * document.Totals.Tax, sign * document.Totals.Total, taxCurrency is null ? null : sign * document.Totals.TaxBaseCurrency),
            [.. document.Notes]);
    }

    /// <summary>
    /// The buyer's country (spec N6, open question 4): the VAT number's prefix (EL is GR), else the seller's country. The
    /// electronic address follows it; the postal address only when the customer has no country of its own
    /// (<see cref="KnownBuyerCountry"/>; docs/specs/invoice-logo-and-address.md decision A10).
    /// </summary>
    /// <param name="vatNumber">The buyer's VAT number, or null.</param>
    /// <param name="sellerCountry">The seller's country.</param>
    public static string BuyerCountry(string? vatNumber, string sellerCountry) => VatCountry(vatNumber) ?? sellerCountry;

    /// <summary>
    /// The buyer's country when it is known (spec e-invoice-channel-seams, decisions 9 and 9a): the posted snapshot's when it is
    /// two capital letters (an old snapshot can hold any text), else the VAT number's prefix, as an ISO code (EL is GR). Null
    /// when neither says it: then a registration number may belong to a company in another country.
    /// </summary>
    /// <param name="snapshotCountry">The country in the posted snapshot of the buyer, or null.</param>
    /// <param name="vatNumber">The buyer's VAT number, or null.</param>
    public static string? KnownBuyerCountry(string? snapshotCountry, string? vatNumber) =>
        snapshotCountry is [>= 'A' and <= 'Z', >= 'A' and <= 'Z'] ? IsoCountry(snapshotCountry) : VatCountry(vatNumber);

    /// <summary>The country a VAT number's prefix names, or null without a prefix.</summary>
    private static string? VatCountry(string? vatNumber)
    {
        var vat = vatNumber?.Trim();
        return vat is { Length: >= 2 } && char.IsAsciiLetter(vat[0]) && char.IsAsciiLetter(vat[1])
            ? IsoCountry(vat[..2].ToUpperInvariant())
            : null;
    }

    /// <summary>The ISO 3166 code of a country: Greece's VAT prefix is EL, its ISO code GR (VAT directive, article 215); any other code stands.</summary>
    private static string IsoCountry(string code) => code == "EL" ? "GR" : code;

    /// <summary>The VAT category of a tax category on the document; a category the slot did not answer is standard rated.</summary>
    internal static EInvoiceVatCode VatCode(string taxCategory, decimal rate, EInvoiceBuildContext context) =>
        context.VatCodes.TryGetValue(taxCategory, out var code) ? code : new EInvoiceVatCode(rate == 0m ? "Z" : "S", null);

    private static EInvoiceParty Seller(DocumentCompany company, EInvoiceBuildContext context) => new(
        company.Name,
        Text(company.RegistrationNumber),
        Text(company.VatNumber),
        Text(company.Address) is { } address ? new EInvoiceAddress(address, null, null, context.SellerCountry) : null,
        context.SellerAddress);

    /// <summary>The seller's bank accounts printed on the document (BG-17), in order: the same for an invoice and a credit note.</summary>
    private static EInvoicePaymentAccount[] Accounts(DocumentCompany company) =>
        [.. company.BankAccounts.Select(a => new EInvoicePaymentAccount(a.Iban, Text(a.Bic), null))];

    private static EInvoiceParty Buyer(DocumentParty customer, EInvoiceBuildContext context) => new(
        customer.Name,
        Text(customer.RegistrationNumber),
        Text(customer.VatNumber),
        PostalAddress(customer, KnownBuyerCountry(context.BuyerCountry, customer.VatNumber) ?? context.SellerCountry),
        context.BuyerAddress);

    /// <summary>
    /// The buyer's postal address (BG-8; docs/specs/invoice-logo-and-address.md decision A10): the parts of the posted
    /// snapshot, both street lines in the first one, else the address in one text. A country or a region alone is no address:
    /// null, which <see cref="EInvoiceRules"/> refuses with BR-10. No text is empty. The customer's country counts when it is
    /// two capital letters, as its ISO code (<see cref="IsoCountry"/>).
    /// </summary>
    private static EInvoiceAddress? PostalAddress(DocumentParty customer, string fallbackCountry)
    {
        if (customer.AddressParts is not { } parts)
        {
            return Text(customer.Address) is { } address ? new EInvoiceAddress(address, null, null, fallbackCountry) : null;
        }

        var line = Text(string.Join(", ", new[] { Text(parts.Street), Text(parts.Street2) }.OfType<string>()));
        var (city, postalCode) = (Text(parts.City), Text(parts.PostalCode));
        var country = parts.CountryCode is { Length: 2 } code && code.All(char.IsAsciiLetterUpper) ? IsoCountry(code) : fallbackCountry;
        return line is null && city is null && postalCode is null ? null : new EInvoiceAddress(line, city, postalCode, country);
    }

    private static EInvoiceLine[] Lines(IReadOnlyList<DocumentLine> lines, EInvoiceBuildContext context, decimal sign) =>
        [.. lines.Select(l => new EInvoiceLine(
            l.LineNo.ToString(CultureInfo.InvariantCulture),

            // The plaintext description; the line as it names a person goes into the sealed PersonItemName, and the
            // worker writes BT-153 from both at send time (spec invoice-line-person-names M3). After the person's
            // erasure the person text opens as the placeholder and is left out (N1).
            l.ItemName ?? l.Description,
            sign * l.Quantity,
            "C62",
            l.UnitPrice,
            sign * l.Amount,
            new EInvoiceVatCategory(VatCode(l.TaxCategory, l.TaxRate, context).Code, l.TaxRate),
            l.PersonText is { } person && !SalesLineText.IsErased(person) ? person : null))];

    /// <summary>The document's tax lines summed per VAT category code and rate, in order of first appearance.</summary>
    private static EInvoiceVatBreakdown[] Breakdown(IReadOnlyList<DocumentTaxLine> taxLines, EInvoiceBuildContext context, decimal sign) =>
        [.. taxLines
            .Select(t => (Line: t, Code: VatCode(t.Category, t.Rate, context)))
            .GroupBy(t => (t.Code.Code, t.Line.Rate))
            .Select(g =>
            {
                var first = g.First();
                var exempt = !IsTaxed(g.Key.Code);
                return new EInvoiceVatBreakdown(
                    g.Key.Code,
                    g.Key.Rate,
                    sign * g.Sum(t => t.Line.Base),
                    sign * g.Sum(t => t.Line.Amount),
                    exempt ? first.Code.ExemptionReasonCode : null,
                    exempt ? g.Select(t => Text(t.Line.Note)).FirstOrDefault(n => n is not null) : null);
            })];

    private static EInvoiceTotals Totals(decimal net, decimal tax, decimal total, decimal? taxInTaxCurrency) =>
        new(net, 0m, 0m, net, tax, taxInTaxCurrency, total, 0m, 0m, total);

    /// <summary>True for the codes that carry no exemption reason: standard rated and zero rated.</summary>
    private static bool IsTaxed(string code) => code is "S" or "Z";

    private static string? Text(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;
}
