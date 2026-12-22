using NewDay.Kernel;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;

namespace NewDay.Modules.Documents;

/// <summary>
/// The seller as a posted sales document prints it (spec <c>docs/specs/documents-as-posted.md</c>, #262): the
/// company's seller data (since #282 the finance company details and the bank accounts they name, spec
/// seller-master-data), of the versions the posting read in its own plan. A later change of the company, its details or
/// a bank account never changes what a document prints, however often it is rendered.
/// </summary>
/// <param name="Name">The company's legal name.</param>
/// <param name="RegistrationNumber">The registry code, or null.</param>
/// <param name="VatNumber">The VAT number, or null.</param>
/// <param name="Address">The address as one line, or null.</param>
/// <param name="Email">The e-mail, or null.</param>
/// <param name="Phone">The phone, or null.</param>
/// <param name="Website">The website, or null.</param>
/// <param name="BankAccounts">The bank accounts printed, in order (empty for none).</param>
/// <param name="CompanyVersion">The company's version the name and registry code come from.</param>
/// <param name="ProfileVersion">
/// The version of the record the other fields come from: for postings after #282 the finance company details record
/// (<c>finance.company-details</c>), before it the document profile; null when the company had neither. The member keeps
/// its name so the event keeps its shape (spec seller-master-data decision 6).
/// </param>
[Label("en", "Seller")]
[Label("et", "Müüja")]
public sealed record SellerSnapshot(
    [AgentVisible(TrustReasons.CompanyText)] [Label("en", "Name"), Label("et", "Nimi")] string Name,
    [Label("en", "Registry code"), Label("et", "Registrikood")] string? RegistrationNumber,
    [Label("en", "VAT number"), Label("et", "KMKR number")] string? VatNumber,
    [AgentVisible(TrustReasons.CompanyText)] [NotPersonalData("the company's own contact details, printed on its documents")] [Label("en", "Address"), Label("et", "Aadress")] string? Address,
    [NotPersonalData("the company's own contact details, printed on its documents")] [Label("en", "E-mail"), Label("et", "E-post")] string? Email,
    [NotPersonalData("the company's own contact details, printed on its documents")] [Label("en", "Phone"), Label("et", "Telefon")] string? Phone,
    [Label("en", "Website"), Label("et", "Veebileht")] string? Website,
    [Label("en", "Bank accounts"), Label("et", "Pangakontod")] IReadOnlyList<SellerBankAccount> BankAccounts,
    [Label("en", "Company version"), Label("et", "Ettevõtte versioon")] long CompanyVersion,
    [Label("en", "Profile version"), Label("et", "Profiili versioon")] long? ProfileVersion);

/// <summary>
/// A bank account as a posted document prints it. The snapshot's own record, so the stored event's shape does not
/// follow later changes of the profile's <see cref="CompanyBankAccount"/>.
/// </summary>
/// <param name="Iban">The IBAN, without spaces.</param>
/// <param name="BankName">The bank's name, or null.</param>
/// <param name="Bic">The BIC, or null.</param>
[Label("en", "Seller bank account")]
[Label("et", "Müüja pangakonto")]
public sealed record SellerBankAccount(
    [Label("en", "IBAN"), Label("et", "IBAN")] string Iban,
    [AgentVisible(TrustReasons.CompanyText)] [Label("en", "Bank"), Label("et", "Pank")] string? BankName = null,
    [Label("en", "BIC"), Label("et", "BIC")] string? Bic = null);

/// <summary>A tax category's texts as a posted document prints them.</summary>
/// <param name="Code">The category code.</param>
/// <param name="Name">The category's name at posting.</param>
/// <param name="InvoiceNote">The category's invoice note at posting, or null.</param>
/// <param name="Version">The category's version the texts come from.</param>
[Label("en", "Tax category text")]
[Label("et", "Maksukategooria tekst")]
public sealed record TaxCategoryText(
    [Label("en", "Code"), Label("et", "Kood")] string Code,
    [AgentVisible(TrustReasons.CompanyText)] [Label("en", "Name"), Label("et", "Nimi")] string Name,
    [AgentVisible(TrustReasons.CompanyText)] [Label("en", "Invoice note"), Label("et", "Märkus arvel")] string? InvoiceNote,
    [Label("en", "Version"), Label("et", "Versioon")] long Version);

/// <summary>
/// A sales document was posted; what it prints about the seller and its tax categories, as of posting. Added by
/// the documents module to the posting's own decision (stream <c>documents.issued/{company}:{type}:{no}</c>).
/// </summary>
/// <param name="DocumentType">The document type (<see cref="DocumentTypes"/>).</param>
/// <param name="DocumentNo">The document number.</param>
/// <param name="Seller">The seller at posting.</param>
/// <param name="TaxCategories">The texts of each distinct tax category of the document's tax lines, in order of first appearance.</param>
/// <param name="Logo">The company's logo at posting, or null without one and in events stored before #503.</param>
[ContractName("documents.document-issued")]
[Label("en", "Document issued")]
[Label("et", "Dokument väljastatud")]
public sealed record DocumentIssued(
    [Label("en", "Document type"), Label("et", "Dokumendi liik")] string DocumentType,
    [Label("en", "Document no."), Label("et", "Dokumendi nr")] string DocumentNo,
    [Label("en", "Seller"), Label("et", "Müüja")] SellerSnapshot Seller,
    [Label("en", "Tax categories"), Label("et", "Maksukategooriad")] IReadOnlyList<TaxCategoryText> TaxCategories,
    [Label("en", "Logo"), Label("et", "Logo")] IssuedLogo? Logo = null) : Event;

/// <summary>The issue snapshot's seller from the finance seller read (spec seller-master-data decision 6).</summary>
public static class SellerSnapshots
{
    /// <summary>
    /// The snapshot of <paramref name="seller"/>: the address as one line, each bank account's name as its bank name, and
    /// the details record's version as <see cref="SellerSnapshot.ProfileVersion"/> (null without details).
    /// </summary>
    /// <param name="seller">The seller, from <see cref="CompanySellers.Read"/>.</param>
    public static SellerSnapshot From(CompanySeller seller)
    {
        ArgumentNullException.ThrowIfNull(seller);
        return new SellerSnapshot(
            seller.Name,
            seller.RegistrationNumber,
            seller.VatNumber,
            seller.AddressLine,
            seller.Email,
            seller.Phone,
            seller.Website,
            [.. seller.BankAccounts.Select(a => new SellerBankAccount(a.Iban, a.Name, a.Bic))],
            seller.CompanyVersion,
            seller.DetailsVersion);
    }
}

/// <summary>
/// Takes the issue snapshot of a posted sales invoice or credit memo in the posting's own decision (spec
/// <c>docs/specs/documents-as-posted.md</c> Decisions 1 and 2): the company, its seller details (spec seller-master-data), its logo (#503) and the document's
/// tax categories are read through the posting's read context, so the reads are recorded (a change between phase 1
/// and phase 2 reruns the posting), a change earlier in the same plan is what the document names, and simulate shows
/// the same snapshot. Pure.
/// </summary>
internal static class DocumentIssues
{
    /// <summary>The fold of <c>documents.issued/…</c>: the document's issue snapshot.</summary>
    internal static DocumentIssued? Fold(DocumentIssued? state, Event @event) => @event as DocumentIssued ?? state;

    private static Contribution Issue(string documentType, string documentNo, IReadOnlyList<PostedTaxLine> taxLines, IReadContext reads)
    {
        var company = reads.Context.Company;
        if (CompanySellers.Read(reads, company) is not { } read)
        {
            return Contribution.None; // a posting needs the company; the handler refuses without one
        }

        // The seller is the finance seller (spec seller-master-data decisions 5 and 6): profileVersion names the details
        // record's version; the legacy seller fields of the document profile are never read for a snapshot (SM22).
        var seller = SellerSnapshots.From(read);
        var texts = new List<TaxCategoryText>();
        foreach (var code in taxLines.Select(t => t.Category).Distinct(StringComparer.Ordinal))
        {
            if (reads.Get<TaxCategoryState>(FinanceStreams.TaxCategory(company, code)) is { } category)
            {
                texts.Add(new TaxCategoryText(code, category.Name, Text(category.InvoiceNote), category.Version));
            }
        }

        // The logo as a reference, never its bytes: the render worker loads them (spec invoice-logo-and-address B8, B9).
        var logo = reads.Get<CompanyLogoState>(DocumentStreams.CompanyLogo(company))?.Logo;
        var issued = new DocumentIssued(
            documentType, documentNo, seller, texts, logo is null ? null : new IssuedLogo(logo.Sha256, logo.Length, logo.MediaType));
        return new Contribution([new EmittedEvent(DocumentStreams.Issued(company, documentType, documentNo), issued)], [], []);
    }

    private static string? Text(string? value) => string.IsNullOrWhiteSpace(value) ? null : value;

    /// <summary>The issue snapshot of a posted invoice.</summary>
    internal sealed class InvoiceIssue : IContributor<PostSalesInvoice>
    {
        public Contribution Contribute(PostSalesInvoice command, Decision decision, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(decision);
            ArgumentNullException.ThrowIfNull(reads);
            return decision.Events.Select(e => e.Event).OfType<SalesInvoicePosted>().FirstOrDefault() is { } invoice
                ? Issue(DocumentTypes.SalesInvoice, invoice.No, invoice.TaxLines, reads)
                : Contribution.None;
        }
    }

    /// <summary>The issue snapshot of a posted credit memo: the seller and tax texts when the credit memo is posted (Decision 5).</summary>
    internal sealed class CreditMemoIssue : IContributor<PostSalesCreditMemo>
    {
        public Contribution Contribute(PostSalesCreditMemo command, Decision decision, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(decision);
            ArgumentNullException.ThrowIfNull(reads);
            return decision.Events.Select(e => e.Event).OfType<SalesCreditMemoPosted>().FirstOrDefault() is { } memo
                ? Issue(DocumentTypes.SalesCreditMemo, memo.No, memo.TaxLines, reads)
                : Contribution.None;
        }
    }
}

/// <summary>Builds document models from the posting's issue snapshot (#262).</summary>
public static partial class SalesDocumentModels
{
    /// <summary>The model of a posted invoice as issued: the seller and tax texts come from <paramref name="issued"/>.</summary>
    /// <param name="invoice">The posted invoice.</param>
    /// <param name="issued">The invoice's issue snapshot.</param>
    /// <param name="company">The company, for its base currency and precision only.</param>
    /// <param name="paymentReference">The payment reference issued for the invoice, or null.</param>
    /// <param name="currencyDecimals">The invoice currency's precision; null for the base currency's when the invoice is in it, else 2.</param>
    /// <param name="logo">The logo's whole <c>data:</c> URI, or null.</param>
    public static SalesInvoiceDocument Invoice(
        SalesInvoicePosted invoice,
        DocumentIssued issued,
        CompanyState company,
        string? paymentReference,
        int? currencyDecimals = null,
        string? logo = null)
    {
        ArgumentNullException.ThrowIfNull(invoice);
        ArgumentNullException.ThrowIfNull(issued);
        ArgumentNullException.ThrowIfNull(company);
        var taxLines = TaxLines(invoice.TaxLines, Texts(issued), 1m);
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
            Company(issued.Seller, logo),
            Party(invoice.CustomerId, invoice.CustomerName, invoice.Customer),
            Lines(invoice.Lines, 1m),
            taxLines,
            new DocumentTotals(invoice.Net, invoice.Tax, invoice.Total, invoice.TaxLines.Sum(t => t.AmountAccounting), invoice.TotalAccounting),
            Notes(taxLines),
            Precision(invoice.Currency, company, currencyDecimals),
            company.BaseCurrencyDecimals);
    }

    /// <summary>The model of a posted credit memo as issued: the seller and tax texts come from <paramref name="issued"/>.</summary>
    /// <param name="creditMemo">The posted credit memo.</param>
    /// <param name="creditedInvoice">The invoice it credits, or null.</param>
    /// <param name="issued">The credit memo's issue snapshot.</param>
    /// <param name="company">The company, for its base currency and precision only.</param>
    /// <param name="currencyDecimals">The currency's precision; null for the base currency's when the credit memo is in it, else 2.</param>
    /// <param name="logo">The logo's whole <c>data:</c> URI, or null.</param>
    public static SalesCreditMemoDocument CreditMemo(
        SalesCreditMemoPosted creditMemo,
        SalesInvoicePosted? creditedInvoice,
        DocumentIssued issued,
        CompanyState company,
        int? currencyDecimals = null,
        string? logo = null)
    {
        ArgumentNullException.ThrowIfNull(creditMemo);
        ArgumentNullException.ThrowIfNull(issued);
        ArgumentNullException.ThrowIfNull(company);

        // Printed negative, as the overload without a snapshot.
        const decimal sign = -1m;
        var taxLines = TaxLines(creditMemo.TaxLines, Texts(issued), sign);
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
            Company(issued.Seller, logo),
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

    private static DocumentCompany Company(SellerSnapshot seller, string? logo) => new(
        seller.Name,
        Text(seller.RegistrationNumber),
        Text(seller.VatNumber),
        Text(seller.Address),
        Text(seller.Email),
        Text(seller.Phone),
        Text(seller.Website),
        [.. seller.BankAccounts.Select(a => new DocumentBankAccount(a.Iban, Text(a.BankName), Text(a.Bic)))],
        logo);

    /// <summary>The snapshot's tax texts by code (the first one of a code).</summary>
    private static Dictionary<string, (string Name, string? Note)> Texts(DocumentIssued issued)
    {
        var texts = new Dictionary<string, (string Name, string? Note)>(StringComparer.Ordinal);
        foreach (var text in issued.TaxCategories)
        {
            texts.TryAdd(text.Code, (text.Name, text.InvoiceNote));
        }

        return texts;
    }
}
