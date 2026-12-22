using NewDay.Kernel;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;

namespace NewDay.Modules.Documents;

/// <summary>
/// A document model: the typed data contract (version <see cref="DocumentContract.Version"/>) a template renders.
/// Templates see it as <c>document</c>, every member in snake_case (<c>document.customer.vat_number</c>).
/// </summary>
public interface IDocumentModel
{
    /// <summary>The document type (<see cref="DocumentTypes"/>).</summary>
    string Type { get; }

    /// <summary>The document number.</summary>
    string Number { get; }

    /// <summary>The contract version of this model.</summary>
    string ContractVersion { get; }
}

/// <summary>The seller as documents print it: the company's name and registry code with its document profile.</summary>
/// <param name="Name">The legal name.</param>
/// <param name="RegistrationNumber">The registry code, or null.</param>
/// <param name="VatNumber">The VAT number, or null.</param>
/// <param name="Address">The address, or null.</param>
/// <param name="Email">The e-mail, or null.</param>
/// <param name="Phone">The phone, or null.</param>
/// <param name="Website">The website, or null.</param>
/// <param name="BankAccounts">The bank accounts, in the profile's order.</param>
/// <param name="Logo">The logo's whole <c>data:</c> URI, or null.</param>
public sealed record DocumentCompany(
    string Name,
    string? RegistrationNumber,
    string? VatNumber,
    string? Address,
    string? Email,
    string? Phone,
    string? Website,
    IReadOnlyList<DocumentBankAccount> BankAccounts,
    string? Logo = null);

/// <summary>A bank account on a document.</summary>
/// <param name="Iban">The IBAN.</param>
/// <param name="BankName">The bank, or null.</param>
/// <param name="Bic">The BIC, or null.</param>
public sealed record DocumentBankAccount(string Iban, string? BankName, string? Bic);

/// <summary>The buyer's address by its parts, as the posted document's snapshot holds them (spec docs/specs/invoice-logo-and-address.md decision A9).</summary>
/// <param name="Street">The street line, or null.</param>
/// <param name="Street2">The second address line, or null.</param>
/// <param name="PostalCode">The postal code, or null.</param>
/// <param name="City">The city, or null.</param>
/// <param name="Region">The region, or null.</param>
/// <param name="CountryCode">The country (ISO 3166-1 alpha-2), or null.</param>
public sealed record DocumentAddress(string? Street, string? Street2, string? PostalCode, string? City, string? Region, string? CountryCode);

/// <summary>
/// The buyer on a document: the party snapshot the posted document carries (spec <c>docs/specs/party-snapshot.md</c>),
/// never the customer's current record. A document posted before snapshots existed has the posted name only; the
/// other fields are null and the shipped templates print "—" for them.
/// </summary>
/// <param name="Id">The customer id.</param>
/// <param name="Name">The name as posted.</param>
/// <param name="RegistrationNumber">The registry code at posting, or null.</param>
/// <param name="VatNumber">The VAT number at posting, or null.</param>
/// <param name="Address">The address at posting, as one text to print: the line composed then, else the address as entered; or null.</param>
/// <param name="Version">The customer record version the snapshot was taken from, or null without a snapshot.</param>
/// <param name="AddressParts">The address by its parts, or null when the snapshot has no address value besides the street, or is erased.</param>
public sealed record DocumentParty(Guid Id, string Name, string? RegistrationNumber, string? VatNumber, string? Address, long? Version,
    DocumentAddress? AddressParts = null);

/// <summary>One line of a sales document, in the document currency.</summary>
/// <param name="LineNo">The position, from 1.</param>
/// <param name="Description">
/// What was sold, as the document prints it: the display text of the posted line (<see cref="SalesLineText.Display"/>,
/// spec invoice-line-person-names decision 9), the person text unless null or erased, else the posted description.
/// </param>
/// <param name="Quantity">How many.</param>
/// <param name="UnitPrice">Price of one unit without tax.</param>
/// <param name="Amount">Quantity × unit price, rounded.</param>
/// <param name="TaxCategory">The tax category code.</param>
/// <param name="TaxRate">The tax rate in percent.</param>
/// <param name="TaxAmount">The line's tax.</param>
/// <param name="ItemName">
/// The posted plaintext description of a line with a person text (invoice-line-person-names ILE1); null when the line has
/// none, where <paramref name="Description"/> is that description already.
/// </param>
/// <param name="PersonText">The posted line's person text as opened, or null (ILE1): the e-invoice seals it again as <c>PersonItemName</c>.</param>
public sealed record DocumentLine(
    int LineNo,
    string Description,
    decimal Quantity,
    decimal UnitPrice,
    decimal Amount,
    string TaxCategory,
    decimal TaxRate,
    decimal TaxAmount,
    string? ItemName = null,
    LinePersonText? PersonText = null);

/// <summary>The tax of a document per category and rate.</summary>
/// <param name="Category">The tax category code.</param>
/// <param name="CategoryName">The category's name from the company's setup.</param>
/// <param name="Treatment">The category's treatment.</param>
/// <param name="Rate">The rate in percent.</param>
/// <param name="Base">The taxable amount, in the document currency.</param>
/// <param name="Amount">The tax, in the document currency.</param>
/// <param name="AmountBaseCurrency">The tax in the company's base currency.</param>
/// <param name="Note">The category's invoice note (e.g. the legal basis of a reverse charge), or null.</param>
public sealed record DocumentTaxLine(string Category, string CategoryName, TaxTreatment Treatment, decimal Rate, decimal Base, decimal Amount, decimal AmountBaseCurrency, string? Note);

/// <summary>Document totals.</summary>
/// <param name="Net">Sum of the line amounts, document currency.</param>
/// <param name="Tax">The tax, document currency.</param>
/// <param name="Total">Net plus tax, document currency.</param>
/// <param name="TaxBaseCurrency">The tax in the base currency (sum of the tax lines' base-currency amounts).</param>
/// <param name="TotalBaseCurrency">The total in the base currency (the receivables line).</param>
public sealed record DocumentTotals(decimal Net, decimal Tax, decimal Total, decimal TaxBaseCurrency, decimal TotalBaseCurrency);

/// <summary>The data contract of a posted sales invoice (document type <see cref="DocumentTypes.SalesInvoice"/>).</summary>
/// <param name="ContractVersion"><see cref="DocumentContract.Version"/>.</param>
/// <param name="Number">The invoice number as issued: its issued number when it has one, else ours (spec issued-numbers-and-annex-warnings IN14).</param>
/// <param name="DocumentDate">The invoice date.</param>
/// <param name="PostingDate">The posting date.</param>
/// <param name="VatDate">The VAT date.</param>
/// <param name="SupplyDate">The VAT date when it differs from the invoice date, else null.</param>
/// <param name="DueDate">The due date.</param>
/// <param name="Currency">The invoice currency.</param>
/// <param name="BaseCurrency">The company's base currency.</param>
/// <param name="ExchangeRate">Base currency per one unit of the invoice currency.</param>
/// <param name="Reference">The customer's reference, or null.</param>
/// <param name="PaymentReference">The payment reference the company issued for the invoice (its open item's, from the payments module), or null when none was issued.</param>
/// <param name="Company">The seller.</param>
/// <param name="Customer">The buyer.</param>
/// <param name="Lines">The lines, in order.</param>
/// <param name="TaxLines">The tax per category and rate, in the event's order.</param>
/// <param name="Totals">The totals.</param>
/// <param name="Notes">The distinct invoice notes of the tax lines, in order.</param>
/// <param name="CurrencyDecimals">The invoice currency's precision: what <c>money</c> prints by default.</param>
/// <param name="BaseCurrencyDecimals">The base currency's precision, for the base-currency amounts.</param>
public sealed record SalesInvoiceDocument(
    string ContractVersion,
    string Number,
    DateOnly DocumentDate,
    DateOnly PostingDate,
    DateOnly VatDate,
    DateOnly? SupplyDate,
    DateOnly DueDate,
    string Currency,
    string BaseCurrency,
    decimal ExchangeRate,
    string? Reference,
    string? PaymentReference,
    DocumentCompany Company,
    DocumentParty Customer,
    IReadOnlyList<DocumentLine> Lines,
    IReadOnlyList<DocumentTaxLine> TaxLines,
    DocumentTotals Totals,
    IReadOnlyList<string> Notes,
    int CurrencyDecimals = 2,
    int BaseCurrencyDecimals = 2) : IDocumentModel
{
    /// <inheritdoc />
    public string Type => DocumentTypes.SalesInvoice;
}

/// <summary>
/// The data contract of a posted sales credit memo (document type <see cref="DocumentTypes.SalesCreditMemo"/>).
/// Amounts are negative, as printed (the design doc's "negative credit memo"): line quantities, line amounts, line
/// tax, the tax lines' bases and amounts (both currencies) and the totals have the opposite sign of the posted
/// credit memo's event; unit prices and rates stay positive.
/// </summary>
/// <param name="ContractVersion"><see cref="DocumentContract.Version"/>.</param>
/// <param name="Number">The credit memo number as issued: its issued number when it has one, else ours.</param>
/// <param name="DocumentDate">The credit memo date.</param>
/// <param name="PostingDate">The posting date.</param>
/// <param name="VatDate">The VAT date.</param>
/// <param name="CreditedInvoiceNumber">The invoice it credits, as issued: the invoice's issued number when it has one, else ours.</param>
/// <param name="CreditedInvoiceDate">That invoice's date, or null when the invoice cannot be read.</param>
/// <param name="Currency">The currency.</param>
/// <param name="BaseCurrency">The company's base currency.</param>
/// <param name="ExchangeRate">The invoice's exchange rate.</param>
/// <param name="Company">The seller.</param>
/// <param name="Customer">The buyer.</param>
/// <param name="Lines">The lines, in order.</param>
/// <param name="TaxLines">The tax lines.</param>
/// <param name="Totals">The totals.</param>
/// <param name="Notes">The distinct invoice notes, in order.</param>
/// <param name="CurrencyDecimals">The currency's precision: what <c>money</c> prints by default.</param>
/// <param name="BaseCurrencyDecimals">The base currency's precision, for the base-currency amounts.</param>
public sealed record SalesCreditMemoDocument(
    string ContractVersion,
    string Number,
    DateOnly DocumentDate,
    DateOnly PostingDate,
    DateOnly VatDate,
    string CreditedInvoiceNumber,
    DateOnly? CreditedInvoiceDate,
    string Currency,
    string BaseCurrency,
    decimal ExchangeRate,
    DocumentCompany Company,
    DocumentParty Customer,
    IReadOnlyList<DocumentLine> Lines,
    IReadOnlyList<DocumentTaxLine> TaxLines,
    DocumentTotals Totals,
    IReadOnlyList<string> Notes,
    int CurrencyDecimals = 2,
    int BaseCurrencyDecimals = 2) : IDocumentModel
{
    /// <inheritdoc />
    public string Type => DocumentTypes.SalesCreditMemo;
}

/// <summary>
/// Builds document models from a posted document's event and the state around it. Pure: the same inputs give the
/// same model. The customer is the event's party snapshot (<c>Customer</c>), never the customer's current record;
/// without a snapshot (a document posted before #247) the name on the event and no other details. Tax category names
/// and notes come from the categories given (a missing category gives its code as the name and no note).
/// </summary>
public static partial class SalesDocumentModels
{
    /// <summary>The model of a posted invoice.</summary>
    /// <param name="invoice">The posted invoice.</param>
    /// <param name="company">The company.</param>
    /// <param name="profile">The company's document profile, or null.</param>
    /// <param name="paymentReference">The payment reference issued for the invoice (its open item's), or null.</param>
    /// <param name="taxCategories">The tax categories by code.</param>
    /// <param name="currencyDecimals">The invoice currency's precision; null for the base currency's when the invoice is in it, else 2.</param>
    public static SalesInvoiceDocument Invoice(
        SalesInvoicePosted invoice,
        CompanyState company,
        CompanyDocumentProfile? profile,
        string? paymentReference,
        IReadOnlyDictionary<string, TaxCategoryState> taxCategories,
        int? currencyDecimals = null)
    {
        ArgumentNullException.ThrowIfNull(invoice);
        ArgumentNullException.ThrowIfNull(company);
        ArgumentNullException.ThrowIfNull(taxCategories);
        var taxLines = TaxLines(invoice.TaxLines, Texts(taxCategories), 1m);
        return new SalesInvoiceDocument(
            DocumentContract.Version,
            invoice.IssuedNo ?? invoice.No, // the number the customer received (spec issued-numbers-and-annex-warnings IN14)
            invoice.DocumentDate,
            invoice.PostingDate,
            invoice.VatDate,
            invoice.VatDate != invoice.DocumentDate ? invoice.VatDate : null,
            invoice.DueDate,
            invoice.Currency,
            company.BaseCurrency,
            invoice.ExchangeRate,
            Text(invoice.Reference),
            Text(paymentReference),
            Company(company, profile),
            Party(invoice.CustomerId, invoice.CustomerName, invoice.Customer),
            Lines(invoice.Lines, 1m),
            taxLines,
            new DocumentTotals(invoice.Net, invoice.Tax, invoice.Total, invoice.TaxLines.Sum(t => t.AmountAccounting), invoice.TotalAccounting),
            Notes(taxLines),
            Precision(invoice.Currency, company, currencyDecimals),
            company.BaseCurrencyDecimals);
    }

    /// <summary>The model of a posted credit memo.</summary>
    /// <param name="creditMemo">The posted credit memo.</param>
    /// <param name="creditedInvoice">The invoice it credits, or null.</param>
    /// <param name="company">The company.</param>
    /// <param name="profile">The company's document profile, or null.</param>
    /// <param name="taxCategories">The tax categories by code.</param>
    /// <param name="currencyDecimals">The currency's precision; null for the base currency's when the credit memo is in it, else 2.</param>
    public static SalesCreditMemoDocument CreditMemo(
        SalesCreditMemoPosted creditMemo,
        SalesInvoicePosted? creditedInvoice,
        CompanyState company,
        CompanyDocumentProfile? profile,
        IReadOnlyDictionary<string, TaxCategoryState> taxCategories,
        int? currencyDecimals = null)
    {
        ArgumentNullException.ThrowIfNull(creditMemo);
        ArgumentNullException.ThrowIfNull(company);
        ArgumentNullException.ThrowIfNull(taxCategories);

        // Printed negative (the design doc's "negative credit memo"); the posted event keeps its amounts positive.
        const decimal sign = -1m;
        var taxLines = TaxLines(creditMemo.TaxLines, Texts(taxCategories), sign);
        return new SalesCreditMemoDocument(
            DocumentContract.Version,
            creditMemo.IssuedNo ?? creditMemo.No,
            creditMemo.DocumentDate,
            creditMemo.PostingDate,
            creditMemo.VatDate,

            // A standalone credit memo (docs/specs/standalone-credit-memos.md) names its original invoice as text; a
            // credited invoice issued elsewhere is named by its issued number (spec issued-numbers-and-annex-warnings).
            creditedInvoice?.IssuedNo ?? creditMemo.InvoiceNo ?? creditMemo.OriginalInvoiceNo ?? string.Empty,
            creditedInvoice?.DocumentDate ?? creditMemo.OriginalInvoiceDate,
            creditMemo.Currency,
            company.BaseCurrency,
            creditMemo.ExchangeRate,
            Company(company, profile),
            Party(creditMemo.CustomerId, creditMemo.CustomerName, creditMemo.Customer),
            Lines(creditMemo.Lines, sign),
            taxLines,
            new DocumentTotals(
                sign * creditMemo.Net,
                sign * creditMemo.Tax,
                sign * creditMemo.Total,
                sign * creditMemo.TaxLines.Sum(t => t.AmountAccounting),
                sign * creditMemo.TotalAccounting),
            Notes(taxLines),
            Precision(creditMemo.Currency, company, currencyDecimals),
            company.BaseCurrencyDecimals);
    }

    private static int Precision(string currency, CompanyState company, int? given) =>
        given ?? (string.Equals(currency, company.BaseCurrency, StringComparison.Ordinal) ? company.BaseCurrencyDecimals : 2);

    private static DocumentCompany Company(CompanyState company, CompanyDocumentProfile? profile) => new(
        company.Name,
        Text(company.RegistrationNo),
        Text(profile?.VatNumber),
        Text(profile?.Address),
        Text(profile?.Email),
        Text(profile?.Phone),
        Text(profile?.Website),
        [.. (profile?.BankAccounts ?? []).Select(a => new DocumentBankAccount(a.Iban, Text(a.BankName), Text(a.Bic)))]);

    /// <summary>The buyer from the posted snapshot; without one (posted before #247) the posted name and nothing else.</summary>
    private static DocumentParty Party(Guid customerId, string postedName, PartySnapshot? snapshot) => snapshot is null
        ? new DocumentParty(customerId, postedName, null, null, null, null)
        : new DocumentParty(
            customerId,
            snapshot.Name,
            Text(snapshot.RegistrationNumber),
            Text(snapshot.VatNumber),
            Text(snapshot.PrintedAddress) ?? Text(snapshot.Address),
            snapshot.Version,
            AddressParts(snapshot));

    /// <summary>
    /// The buyer's address by its parts, or null when the street line is its only value (docs/specs/invoice-logo-and-address.md
    /// decision A9). Also null when any text of the address reads as erased (decision A11): each erased part would read
    /// "[erased]", so what is built from the parts would repeat it; the one text says it once.
    /// </summary>
    private static DocumentAddress? AddressParts(PartySnapshot snapshot)
    {
        var parts = new DocumentAddress(
            Text(snapshot.Address), Text(snapshot.Street2), Text(snapshot.PostalCode), Text(snapshot.City), Text(snapshot.Region), Text(snapshot.CountryCode));
        string?[] besidesTheStreet = [parts.Street2, parts.PostalCode, parts.City, parts.Region, parts.CountryCode];
        return besidesTheStreet.All(p => p is null) || besidesTheStreet.Append(parts.Street).Append(snapshot.PrintedAddress).Contains(ErasedPersonalData.Placeholder)
            ? null
            : parts;
    }

    private static DocumentLine[] Lines(IReadOnlyList<PostedSalesLine> lines, decimal sign) =>
        [.. lines.Select(l => new DocumentLine(l.LineNo, SalesLineText.Display(l.Description, l.PersonText), sign * l.Quantity, l.UnitPrice, sign * l.Amount, l.TaxCategory, l.TaxRate, sign * l.TaxAmount, l.PersonText is null ? null : l.Description, l.PersonText))];

    /// <summary>The name and invoice note of each category given, by code.</summary>
    private static Dictionary<string, (string Name, string? Note)> Texts(IReadOnlyDictionary<string, TaxCategoryState> categories) =>
        categories.ToDictionary(c => c.Key, c => (c.Value.Name, c.Value.InvoiceNote), StringComparer.Ordinal);

    /// <summary>
    /// The posted tax lines summed per category and rate (they are posted per tax date and account too), in first-seen
    /// order. A category without texts shows its code as its name and no note.
    /// </summary>
    private static DocumentTaxLine[] TaxLines(IReadOnlyList<PostedTaxLine> posted, Dictionary<string, (string Name, string? Note)> texts, decimal sign) =>
        [.. posted
            .GroupBy(t => (t.Category, t.Rate))
            .Select(g =>
            {
                var found = texts.TryGetValue(g.Key.Category, out var text);
                return new DocumentTaxLine(
                    g.Key.Category,
                    found ? text.Name : g.Key.Category,
                    g.First().Treatment,
                    g.Key.Rate,
                    sign * g.Sum(t => t.Base),
                    sign * g.Sum(t => t.Amount),
                    sign * g.Sum(t => t.AmountAccounting),
                    found ? Text(text.Note) : null);
            })];

    private static string[] Notes(IEnumerable<DocumentTaxLine> taxLines) =>
        [.. taxLines.Select(t => t.Note).OfType<string>().Distinct(StringComparer.Ordinal)];

    /// <summary>Null for missing or blank text: templates print "—" for null, never an empty value.</summary>
    private static string? Text(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;
}
