using NewDay.Kernel;

namespace NewDay.Modules.Banking;

/// <summary>One statement a format read from a file: typed fields only, ready for <see cref="ImportBankStatement"/>.</summary>
/// <param name="Iban">The account's IBAN, without spaces, upper case.</param>
/// <param name="StatementId">The bank's statement id.</param>
/// <param name="FromDate">First day covered.</param>
/// <param name="ToDate">Last day covered.</param>
/// <param name="Currency">The currency.</param>
/// <param name="OpeningBalance">The opening booked balance, signed.</param>
/// <param name="ClosingBalance">The closing booked balance, signed.</param>
/// <param name="Lines">The booked lines, in the file's order.</param>
public sealed record BankStatementData(
    string Iban,
    string StatementId,
    DateOnly FromDate,
    DateOnly ToDate,
    string Currency,
    decimal OpeningBalance,
    decimal ClosingBalance,
    IReadOnlyList<BankStatementLine> Lines);

/// <summary>What a format read from a file: its statements, or why it could not (never a partial result).</summary>
/// <param name="ContentHash">The SHA-256 of the file's bytes, <c>sha256:</c> and 64 lowercase hex digits.</param>
/// <param name="Statements">The statements, in the file's order; empty with an error.</param>
/// <param name="Error">Why the file could not be read (<see cref="BankFileErrors"/>), or null.</param>
public sealed record BankStatementReadResult(string ContentHash, IReadOnlyList<BankStatementData> Statements, TypedError? Error)
{
    /// <summary>True when the file was read.</summary>
    public bool Succeeded => Error is null;
}

/// <summary>
/// Reads bank statement files of one format into typed statements (spec docs/specs/slice-3/bank.md "Model"). Pure:
/// bytes in, typed fields out; no I/O. A localization ships the formats (e.g. ISO 20022 camt.053 in Localization.EU);
/// the host offers every installed format to the upload.
/// </summary>
public interface IBankStatementFormat
{
    /// <summary>The format's code, e.g. <c>camt.053</c>.</summary>
    string Code { get; }

    /// <summary>Reads a file.</summary>
    /// <param name="file">The file's bytes.</param>
    BankStatementReadResult Read(byte[] file);

    /// <summary>
    /// True when the file is of this format by its structure alone (e.g. the root element, read with a streaming reader,
    /// never the whole document), so the inbox asks <see cref="Read"/> only about files the format claims (spec inbound
    /// channels IN45). Never throws. A format that does not say claims nothing.
    /// </summary>
    /// <param name="content">The file's bytes.</param>
    bool Recognizes(ReadOnlySpan<byte> content) => false;
}

/// <summary>
/// Writes payment files of one format (e.g. ISO 20022 pain.001.001.09 in Localization.EU). Pure: the same document gives
/// the same bytes.
/// </summary>
public interface IPaymentFileFormat
{
    /// <summary>The format's code, e.g. <c>pain.001.001.09</c>.</summary>
    string Code { get; }

    /// <summary>Writes the file.</summary>
    /// <param name="document">The payment file.</param>
    byte[] Write(PaymentFileDocument document);
}

/// <summary>Error codes of reading bank files.</summary>
public static class BankFileErrors
{
    /// <summary>The file is not a statement this format reads (not XML, another message, a required element missing).</summary>
    [Text("en", "The file is not a bank statement this server can read.")]
    [Text("et", "See fail ei ole pangaväljavõte, mida server oskab lugeda.")]
    public const string Unreadable = "bank-file.unreadable";

    /// <summary>A parameter of the upload is not one it takes (spec bank-web BW63: <c>simulate</c> is <c>true</c> or <c>false</c>).</summary>
    [Text("en", "The upload's parameter has a value it does not take.")]
    [Text("et", "Üleslaadimise parameetril on väärtus, mida see ei võta.")]
    public const string InvalidParameter = "bank-file.invalid-parameter";

    /// <summary>
    /// Running one statement's (or part's) import failed for a reason of the moment rather than a refusal (spec bank.md
    /// decision 28, B127): a conflict with concurrent commits that outlasted the kernel's retries, a transient result (a
    /// full lock table) or a database error. Such a failure can come after the commit, so the part may not have been
    /// written; uploading the file again skips what is in the books and imports the rest.
    /// </summary>
    [Text("en", "The import of this part failed for a reason of the moment; it may not have been written.")]
    [Text("et", "Selle osa import ebaõnnestus ajutisel põhjusel; see ei pruugi olla salvestatud.")]
    [NextStep("en", "Upload the file again.")]
    [NextStep("et", "Laadi fail uuesti üles.")]
    public const string ImportFailed = "bank-file.import-failed";
}

/// <summary>
/// A module that ships bank file formats (e.g. a localization with ISO 20022 camt.053 and pain.001). The host offers the
/// statement formats of every installed module to the statement upload and writes payment files with the payment file
/// formats; the core never names a format.
/// </summary>
public interface IBankFileFormats
{
    /// <summary>The statement formats the module ships.</summary>
    IReadOnlyList<IBankStatementFormat> StatementFormats { get; }

    /// <summary>The payment file formats the module ships.</summary>
    IReadOnlyList<IPaymentFileFormat> PaymentFileFormats { get; }
}
