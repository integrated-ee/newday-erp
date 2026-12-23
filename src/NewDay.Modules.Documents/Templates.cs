using NewDay.Kernel;
using NewDay.Modules.Sales;

namespace NewDay.Modules.Documents;

/// <summary>The document types that have a data contract and templates.</summary>
public static class DocumentTypes
{
    /// <summary>A posted sales invoice (<see cref="SalesInvoiceDocument"/>).</summary>
    public const string SalesInvoice = "sales-invoice";

    /// <summary>A posted sales credit memo (<see cref="SalesCreditMemoDocument"/>).</summary>
    public const string SalesCreditMemo = "sales-credit-memo";

    /// <summary>Every document type, in this order.</summary>
    public static IReadOnlyList<string> All { get; } = [SalesInvoice, SalesCreditMemo];
}

/// <summary>Languages templates and their formatting filters support (ISO 639-1).</summary>
public static class DocumentLanguages
{
    /// <summary><c>en</c>, the base language.</summary>
    public const string En = "en";

    /// <summary><c>et</c>.</summary>
    public const string Et = "et";

    /// <summary>Every supported language.</summary>
    public static IReadOnlyList<string> Supported { get; } = [En, Et];
}

/// <summary>The data contract version of the document models in this release.</summary>
public static class DocumentContract
{
    /// <summary>The version every template of this release targets: <c>1.0.0</c>.</summary>
    public const string Version = "1.0.0";
}

/// <summary>The parts of a template. Body, header and footer are Liquid; CSS is plain text placed in the page's style element.</summary>
/// <param name="Body">The page body (Liquid); required.</param>
/// <param name="Header">The running header (Liquid), or null.</param>
/// <param name="Footer">The running footer (Liquid), or null.</param>
/// <param name="Css">The style sheet, or null.</param>
public sealed record TemplateContent([AgentVisible(TrustReasons.CompanyText)] string Body, string? Header = null, string? Footer = null, string? Css = null);

/// <summary>
/// Saves a new version of a company template (record <see cref="DocumentStreams.Template"/>). The version is not
/// used for documents until it is activated. Every variable path in body, header and footer is checked against the
/// document type's data contract: an unknown field is refused (<c>template.unknown-field</c>), and so is a Liquid
/// syntax error (<c>template.syntax</c>). A define whose content equals the current version saves nothing.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="Code">The template code: lowercase letters, digits, '-' and '.', 1–64 characters, e.g. <c>inv-plain</c>.</param>
/// <param name="DocumentType">One of <see cref="DocumentTypes"/>.</param>
/// <param name="Language">One of <see cref="DocumentLanguages.Supported"/>; decides the formatting filters.</param>
/// <param name="Name">A display name; required.</param>
/// <param name="Body">The page body (Liquid); required.</param>
/// <param name="Header">The running header (Liquid), or null.</param>
/// <param name="Footer">The running footer (Liquid), or null.</param>
/// <param name="Css">The style sheet, or null.</param>
/// <param name="ContractVersion">The data contract version the template targets; <see cref="DocumentContract.Version"/>.</param>
[ContractName("documents.define-template")]
[Label("en", "Define document template")]
[Label("et", "Määra dokumendimall")]
public sealed record DefineDocumentTemplate(
    Guid CommandId,
    [Label("en", "Code"), Label("et", "Kood")] string Code,
    [Label("en", "Document type"), Label("et", "Dokumendi liik")] string DocumentType,
    [Label("en", "Language"), Label("et", "Keel")] string Language,
    [AgentVisible(TrustReasons.CompanyText)] [Label("en", "Name"), Label("et", "Nimi")] string Name,
    [AgentVisible(TrustReasons.CompanyText)] [Label("en", "Body"), Label("et", "Sisu")] string Body,
    [Label("en", "Header"), Label("et", "Päis")] string? Header = null,
    [Label("en", "Footer"), Label("et", "Jalus")] string? Footer = null,
    [Label("en", "Style sheet"), Label("et", "Stiilileht")] string? Css = null,
    [Label("en", "Contract version"), Label("et", "Andmelepingu versioon")] string ContractVersion = DocumentContract.Version) : Command(CommandId);

/// <summary>A company template (versioned record <see cref="DocumentStreams.Template"/>); its record version is the template version.</summary>
/// <param name="Code">The code.</param>
/// <param name="DocumentType">The document type.</param>
/// <param name="Language">The language.</param>
/// <param name="Name">The display name.</param>
/// <param name="Content">The content of this version.</param>
/// <param name="ContractVersion">The data contract version it targets.</param>
/// <param name="Version">The template version: 1 after the first define, plus one per changed define.</param>
[Label("en", "Document template"), Label("et", "Dokumendimall")]
public sealed record DocumentTemplateState(
    string Code,
    string DocumentType,
    string Language,
    [AgentVisible(TrustReasons.CompanyText)] string Name,
    TemplateContent Content,
    string ContractVersion,
    long Version);

/// <summary>
/// Makes a version of a company template the company's template for its document type and language: saves the
/// record <see cref="DocumentStreams.TemplateSelection"/> with a copy of that version's content, so defining
/// later versions never changes what is in use. Activating an earlier version is the way back.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="Code">The template code; must exist (<c>template.not-found</c>).</param>
/// <param name="Version">The version, from 1 to the current one (<c>template.version-not-found</c>).</param>
[ContractName("documents.activate-template-version")]
[Label("en", "Activate template version")]
[Label("et", "Aktiveeri malli versioon")]
public sealed record ActivateTemplateVersion(
    Guid CommandId,
    [Label("en", "Code"), Label("et", "Kood")] string Code,
    [Label("en", "Version"), Label("et", "Versioon")] long Version) : Command(CommandId);

/// <summary>The company's template for one document type and language (record <see cref="DocumentStreams.TemplateSelection"/>).</summary>
/// <param name="DocumentType">The document type.</param>
/// <param name="Language">The language.</param>
/// <param name="TemplateCode">The activated template.</param>
/// <param name="TemplateVersion">The activated version.</param>
/// <param name="Content">A copy of that version's content.</param>
/// <param name="ContractVersion">The contract version it targets.</param>
/// <param name="Version">The record version.</param>
[Label("en", "Template in use"), Label("et", "Kasutatav mall")]
public sealed record TemplateSelectionState(
    string DocumentType,
    string Language,
    string TemplateCode,
    long TemplateVersion,
    TemplateContent Content,
    string ContractVersion,
    long Version);

/// <summary>
/// Sets one customer's document language and, optionally, pins a template version for one document type (record
/// <see cref="DocumentStreams.PartyTemplate"/>, with a copy of the pinned content). Both null clears the settings.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="CustomerId">The customer; must exist (<c>document.unknown-customer</c>).</param>
/// <param name="DocumentType">One of <see cref="DocumentTypes"/>.</param>
/// <param name="Language">The customer's document language, or null for the company default.</param>
/// <param name="TemplateCode">A company template of the same document type to pin, or null.</param>
/// <param name="TemplateVersion">The version to pin; null pins the template's current version.</param>
[ContractName("documents.set-template-for-party")]
[Label("en", "Set template for customer")]
[Label("et", "Määra kliendi mall")]
public sealed record SetTemplateForParty(
    Guid CommandId,
    [Label("en", "Customer"), Label("et", "Klient"), Reference(SalesReadNames.Customer)] Guid CustomerId,
    [Label("en", "Document type"), Label("et", "Dokumendi liik")] string DocumentType,
    [Label("en", "Language"), Label("et", "Keel")] string? Language = null,
    [Label("en", "Template"), Label("et", "Mall")] string? TemplateCode = null,
    [Label("en", "Template version"), Label("et", "Malli versioon")] long? TemplateVersion = null) : Command(CommandId);

/// <summary>One customer's document settings for one document type (record <see cref="DocumentStreams.PartyTemplate"/>).</summary>
/// <param name="CustomerId">The customer.</param>
/// <param name="DocumentType">The document type.</param>
/// <param name="Language">The document language, or null.</param>
/// <param name="TemplateCode">The pinned template, or null.</param>
/// <param name="TemplateVersion">The pinned version, or null.</param>
/// <param name="Content">A copy of the pinned content, or null.</param>
/// <param name="ContractVersion">The pinned template's contract version, or null.</param>
/// <param name="Version">The record version.</param>
[Label("en", "Customer template"), Label("et", "Kliendi mall")]
public sealed record PartyTemplateState(
    Guid CustomerId,
    string DocumentType,
    string? Language,
    string? TemplateCode,
    long? TemplateVersion,
    TemplateContent? Content,
    string? ContractVersion,
    long Version);

/// <summary>A bank account printed on documents.</summary>
/// <param name="Iban">The IBAN, without spaces; must pass the ISO 13616 mod-97 check.</param>
/// <param name="BankName">The bank's name, or null.</param>
/// <param name="Bic">The BIC, or null.</param>
public sealed record CompanyBankAccount(
    [Label("en", "IBAN"), Label("et", "IBAN")] string Iban,
    [AgentVisible(TrustReasons.CompanyText)] [Label("en", "Bank"), Label("et", "Pank")] string? BankName = null,
    [Label("en", "BIC"), Label("et", "BIC")] string? Bic = null);

/// <summary>
/// Sets the company's document profile (record <see cref="DocumentStreams.CompanyProfile"/>): document settings only,
/// today the default document language. What documents print about the seller is the finance company details
/// (<c>company.set-details</c>, spec docs/specs/slice-4/seller-master-data.md decision 7).
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="DefaultLanguage">One of <see cref="DocumentLanguages.Supported"/>.</param>
/// <param name="Address">Legacy (before #282), so stored commands still read: refused when not null; hidden from the contract with [ServerFilled], so the API reader refuses a payload naming it (contract.invalid-payload) and the handler refuses a typed value (document-profile.seller-moved).</param>
/// <param name="VatNumber">Legacy, as <paramref name="Address"/>.</param>
/// <param name="Email">Legacy, as <paramref name="Address"/>.</param>
/// <param name="Phone">Legacy, as <paramref name="Address"/>.</param>
/// <param name="Website">Legacy, as <paramref name="Address"/>.</param>
/// <param name="BankAccounts">Legacy, as <paramref name="Address"/>.</param>
[ContractName("documents.set-company-profile")]
[RequiresReason]
[ConsequenceClass(ConsequenceClass.BankAccount)]
[ConsequenceClass(ConsequenceClass.VatNumber)]
[ConsequenceClass(ConsequenceClass.Address)]
[Label("en", "Set document profile")]
[Label("et", "Määra dokumendiprofiil")]
public sealed record SetCompanyDocumentProfile(
    Guid CommandId,
    [Label("en", "Default language"), Label("et", "Vaikekeel")] string DefaultLanguage,
    [AgentVisible(TrustReasons.CompanyText)] [ServerFilled] [NotPersonalData("the company's own contact details, printed on its documents")] string? Address = null,
    [ServerFilled] string? VatNumber = null,
    [ServerFilled] [NotPersonalData("the company's own contact details, printed on its documents")] string? Email = null,
    [ServerFilled] [NotPersonalData("the company's own contact details, printed on its documents")] string? Phone = null,
    [ServerFilled] string? Website = null,
    [ServerFilled] IReadOnlyList<CompanyBankAccount>? BankAccounts = null) : Command(CommandId);

/// <summary>
/// The company's document profile (record <see cref="DocumentStreams.CompanyProfile"/>). Only
/// <paramref name="DefaultLanguage"/> is set by <see cref="SetCompanyDocumentProfile"/>; the other members are the
/// <b>legacy</b> seller fields of versions saved before #282, kept so those versions still read, carried forward
/// unchanged by every new save, and read only by <see cref="SellerDetailsUpgrade"/> (spec seller-master-data decision 7
/// and open question 7).
/// </summary>
/// <param name="DefaultLanguage">The default document language.</param>
/// <param name="Address">The address, or null.</param>
/// <param name="VatNumber">The VAT number, or null.</param>
/// <param name="Email">The e-mail, or null.</param>
/// <param name="Phone">The phone, or null.</param>
/// <param name="Website">The website, or null.</param>
/// <param name="BankAccounts">The bank accounts, in order (empty for none).</param>
/// <param name="Version">The record version.</param>
[Label("en", "Document profile"), Label("et", "Dokumendiprofiil")]
public sealed record CompanyDocumentProfile(
    string DefaultLanguage,
    [AgentVisible(TrustReasons.CompanyText)] [NotPersonalData("the company's own contact details, printed on its documents")] string? Address,
    string? VatNumber,
    [NotPersonalData("the company's own contact details, printed on its documents")] string? Email,
    [NotPersonalData("the company's own contact details, printed on its documents")] string? Phone,
    string? Website,
    IReadOnlyList<CompanyBankAccount> BankAccounts,
    long Version);
