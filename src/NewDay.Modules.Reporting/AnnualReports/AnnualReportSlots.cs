using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Modules.Reporting;

// The three slots of the annual report (docs/specs/annual-report.md decision 3, Model "Slots and the format").

/// <summary>What <c>reporting.annual-report-definitions</c> is asked.</summary>
/// <param name="Company">The company.</param>
/// <param name="Country">The company's country code.</param>
public sealed record AnnualReportDefinitionRequest(CompanyId Company, string Country);

/// <summary>What <c>reporting.annual-report-format</c> is asked.</summary>
/// <param name="Code">The format's code.</param>
public sealed record AnnualReportFormatRequest(string Code);

/// <summary>A line an account may feed: a <c>Mapped</c> or <c>YearResult</c> line of the version, with its statement's kind.</summary>
/// <param name="Code">The line's code.</param>
/// <param name="Statement">The kind of the statement the line is on.</param>
public sealed record MappableLine(string Code, StatementKind Statement);

/// <summary>Where the line an account feeds came from.</summary>
public enum AnnualReportLineSource
{
    /// <summary>The company's mapping row.</summary>
    Company,

    /// <summary>The definition's default mapping.</summary>
    Default,

    /// <summary>A bound rule provider.</summary>
    Rule,

    /// <summary>No line.</summary>
    None,
}

/// <summary>
/// The request of the decision rule <c>reporting.annual-report-line</c> (decision 3): everything the built-in rule needs.
/// </summary>
/// <param name="Company">The company.</param>
/// <param name="Definition">The definition's code.</param>
/// <param name="Version">The version's <see cref="AnnualReportDefinition.ValidFrom"/>.</param>
/// <param name="Account">The account number.</param>
/// <param name="AccountName">The account's name.</param>
/// <param name="Category">The account's category.</param>
/// <param name="CompanyLine">The company's mapping row for the account, or null.</param>
/// <param name="DefaultLine">The definition's default line for the account, or null.</param>
/// <param name="Lines">The version's mappable lines with their statement kinds.</param>
[ContractName("reporting.annual-report-line-request")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record AnnualReportLineRequest(
    CompanyId Company,
    string Definition,
    DateOnly Version,
    string Account,
    string AccountName,
    AccountCategory Category,
    string? CompanyLine,
    string? DefaultLine,
    IReadOnlyList<MappableLine> Lines) : IRuleRequest;

/// <summary>The answer of <c>reporting.annual-report-line</c>: the line an account feeds, or none, and its source.</summary>
/// <param name="Line">The line's code, or null for none.</param>
/// <param name="Source">Where it came from.</param>
[ContractName("reporting.annual-report-line-result")]
public sealed record AnnualReportLineResult(string? Line, AnnualReportLineSource Source);

/// <summary>The built-in rule of <c>reporting.annual-report-line</c> and the slot's check (decision 3). Pure.</summary>
public static class AnnualReportLineRule
{
    /// <summary>The company row (source company), else the default line (source default), else none.</summary>
    /// <param name="request">The request.</param>
    public static AnnualReportLineResult BuiltIn(AnnualReportLineRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        return request.CompanyLine is { } company ? new AnnualReportLineResult(company, AnnualReportLineSource.Company)
            : request.DefaultLine is { } fallback ? new AnnualReportLineResult(fallback, AnnualReportLineSource.Default)
            : new AnnualReportLineResult(null, AnnualReportLineSource.None);
    }

    /// <summary>
    /// The check of a provider step's answer: null when the line is null, equals the request's company row or default
    /// line, or is one of the request's lines with a statement that fits the account's category; otherwise the problem in
    /// English. Never applied to the built-in answer.
    /// </summary>
    /// <param name="request">The request.</param>
    /// <param name="result">A provider step's answer.</param>
    public static string? Check(AnnualReportLineRequest request, AnnualReportLineResult result)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(result);
        if (result.Line is not { } line
            || string.Equals(line, request.CompanyLine, StringComparison.Ordinal)
            || string.Equals(line, request.DefaultLine, StringComparison.Ordinal))
        {
            return null;
        }

        var mappable = (request.Lines ?? []).FirstOrDefault(l => string.Equals(l.Code, line, StringComparison.Ordinal));
        if (mappable is null)
        {
            return $"{line} is not a line of {request.Definition} that accounts can feed.";
        }

        return mappable.Statement == StatementOf(request.Category)
            ? null
            : $"Account {request.Account} ({request.Category}) cannot feed {line}, a line of a {mappable.Statement} statement.";
    }

    /// <summary>The statement kind an account of <paramref name="category"/> feeds (decision 6).</summary>
    /// <param name="category">The account's category.</param>
    public static StatementKind StatementOf(AccountCategory category) =>
        category is AccountCategory.Income or AccountCategory.Expense ? StatementKind.ChangeOverYear : StatementKind.BalanceAtEnd;
}

/// <summary>The company as the file names it.</summary>
/// <param name="Name">The company's name.</param>
/// <param name="RegistrationNumber">The registration number, or null.</param>
/// <param name="Country">The country code.</param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record AnnualReportFiler(string Name, string? RegistrationNumber, string Country);

/// <summary>A fiscal year or a prior year's dates.</summary>
/// <param name="Start">The first day.</param>
/// <param name="End">The last day.</param>
public sealed record AnnualReportYear(DateOnly Start, DateOnly End);

/// <summary>What a format is given: the computed report, already signed and totalled; it never reads the journal.</summary>
/// <param name="Definition">The definition version.</param>
/// <param name="FiscalYear">The fiscal year.</param>
/// <param name="PriorYear">The prior column's dates; null when there is no prior column.</param>
/// <param name="Statements">The computed statements, current and prior amounts.</param>
/// <param name="Filer">The company.</param>
/// <param name="On">The filing date.</param>
/// <param name="Currency">The company's base currency (ISO 4217), which every amount is in. The core does not judge it.</param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record AnnualReportFormatInput(
    AnnualReportDefinition Definition,
    AnnualReportYear FiscalYear,
    AnnualReportYear? PriorYear,
    IReadOnlyList<AnnualReportStatementView> Statements,
    AnnualReportFiler Filer,
    DateOnly On,
    string Currency = ""); // stub for tests (#822): nothing passes it yet; without the default once the core does

/// <summary>A file a format wrote: the exact text and its hash.</summary>
/// <param name="FileName">The file name.</param>
/// <param name="MediaType">The media type, e.g. <c>application/xml</c>.</param>
/// <param name="Content">The text content (UTF-8 when written to bytes, no BOM).</param>
/// <param name="Sha256"><c>sha256:</c> and the lowercase hex SHA-256 of the UTF-8 bytes of <paramref name="Content"/>.</param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record AnnualReportFile(
    [Label("en", "File name"), Label("et", "Faili nimi")] string FileName,
    [Label("en", "Media type"), Label("et", "Meediatüüp")] string MediaType,
    [Label("en", "Content"), Label("et", "Sisu")] string Content,
    [Label("en", "Hash"), Label("et", "Räsi")] string Sha256)
{
    /// <summary>A file with its hash computed from <paramref name="content"/>.</summary>
    /// <param name="fileName">The file name.</param>
    /// <param name="mediaType">The media type.</param>
    /// <param name="content">The text content.</param>
    public static AnnualReportFile Of(string fileName, string mediaType, string content)
    {
        ArgumentNullException.ThrowIfNull(content);
        var hash = System.Security.Cryptography.SHA256.HashData(new System.Text.UTF8Encoding(false).GetBytes(content));
        return new AnnualReportFile(fileName, mediaType, content, "sha256:" + Convert.ToHexStringLower(hash));
    }
}

/// <summary>What a format answers: the file, or its own errors.</summary>
/// <param name="File">The file, or null when the format refused.</param>
/// <param name="Errors">The format's errors; empty when it wrote the file.</param>
public sealed record AnnualReportFormatResult(AnnualReportFile? File, IReadOnlyList<TypedError> Errors)
{
    /// <summary>What the format warns about, with or without a file; the read adds them after its own, and they stop nothing.</summary>
    public IReadOnlyList<TypedError> Warnings { get; init; } = []; // stub for tests (#822): the read does not take them yet
}

/// <summary>Writes an annual report file. Pure and deterministic: the same input gives the same bytes.</summary>
public interface IAnnualReportFormat
{
    /// <summary>The format's code.</summary>
    string Code { get; }

    /// <summary>Writes the file.</summary>
    /// <param name="input">The computed report and the filer.</param>
    AnnualReportFormatResult Write(AnnualReportFormatInput input);
}

/// <summary>The annual report's provider slots (decision 3).</summary>
public static class AnnualReportSlots
{
    /// <summary>The definitions a company may use (chained, initial empty). Encodes law; not a decision rule.</summary>
    public static readonly ProviderSlot<AnnualReportDefinitionRequest, IReadOnlyList<AnnualReportDefinition>> Definitions =
        ProviderSlot.Chained<AnnualReportDefinitionRequest, IReadOnlyList<AnnualReportDefinition>>("reporting.annual-report-definitions", _ => []);

    /// <summary>The format that writes the file (chained, initial null). Encodes law; not a decision rule.</summary>
    public static readonly ProviderSlot<AnnualReportFormatRequest, IAnnualReportFormat?> Format =
        ProviderSlot.Chained<AnnualReportFormatRequest, IAnnualReportFormat?>("reporting.annual-report-format", _ => null);

    /// <summary>Which line of a definition an account feeds: a decision rule (#549, ADR 0041).</summary>
    public static readonly ProviderSlot<AnnualReportLineRequest, AnnualReportLineResult> Line =
        ProviderSlot.Chained<AnnualReportLineRequest, AnnualReportLineResult>("reporting.annual-report-line", AnnualReportLineRule.BuiltIn, AnnualReportLineRule.Check);
}
