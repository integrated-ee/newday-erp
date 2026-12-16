using NewDay.Contracts;
using NewDay.Kernel;
using NewDay.Modules.Documents;

namespace NewDay.Modules.Banking;

/// <summary>The query parameters of <c>POST /bank/statements</c> (spec docs/specs/mcp-parity.md decision 5).</summary>
/// <param name="Simulate">True to simulate the imports only (spec bank-web BW60); false or none to import.</param>
public sealed record StatementUploadQuery(bool? Simulate);

/// <summary>
/// The bank module's declared routes (spec docs/specs/mcp-parity.md decisions 5 and 6): each declared once, registered with
/// the module builder and mapped from its declaration with <c>MapContract</c> by <see cref="BankServer"/>.
/// </summary>
public static class BankRoutes
{
    /// <summary>The routes' declarations, in the order the module declares them.</summary>
    public static IReadOnlyList<EndpointContract> All => [UploadStatement, DownloadPaymentFile];

    /// <summary>
    /// <c>POST /bank/statements</c>: the MCP tool <c>upload_bank_statement</c>. Authorized by the command
    /// <c>bank-statement.import</c> (checked by <c>MapContract</c> before the handler, refused exactly as
    /// <c>POST /commands/bank-statement.import</c> refuses); the file in the multipart field <c>file</c>, at most
    /// <see cref="BankServer.MaxStatementBytes"/>; the caller's reason in the field <c>reason</c>.
    /// </summary>
    public static readonly EndpointContract UploadStatement = new(
        "POST",
        "/bank/statements",
        "upload_bank_statement",
        "Upload a bank statement",
        "Reads a bank statement file (camt.053 or another installed format) and imports each statement in it with bank-statement.import, as the caller, with the file as the evidence. "
            + "With simulate true each import is only simulated: nothing is written, and a statement that would import comes back with a preview of its entries and their proposals. "
            + "A statement of more than 500 lines is split into parts of at most 500 lines, with the ids {statement id}~1, {statement id}~2 and so on, imported one after another, each its own bank-statement.import; a part already in the books is listed as a duplicate and the next part is tried, and any other refusal stops that statement there. "
            + "A statement imported already comes back with the duplicate error, so sending the same file again changes nothing and finishes a file that was stopped part way.",
        null,
        typeof(StatementUploadResponse),
        "One result per statement in the file, in order; a statement split into parts has one result per part tried.",
        [],
        [
            new EndpointRefusal(400, $"The file cannot be read ({BankFileErrors.Unreadable}), simulate is not true or false ({BankFileErrors.InvalidParameter}), an agent gave no reason ({KernelErrorCodes.ReasonRequired}), or the multipart body is malformed ({ContractErrorCodes.InvalidPayload})."),
            new EndpointRefusal(401, $"Not signed in ({AccessErrorCodes.Unauthenticated})."),
            new EndpointRefusal(403, $"The caller may not run bank-statement.import ({AccessErrorCodes.MissingScope}, {AccessErrorCodes.NotPermitted}), or its feature is off ({FeatureErrorCodes.NotEnabled})."),
            new EndpointRefusal(404, $"bank-statement.import is not among the caller's commands ({ContractErrorCodes.UnknownCommand}), as POST /commands/bank-statement.import answers."),
            new EndpointRefusal(503, $"No kernel is configured on this server ({ContractErrorCodes.KernelUnavailable}), or every upload slot stayed taken ({DocumentErrors.UploadBusy}, with Retry-After)."),
        ])
    {
        Query = typeof(StatementUploadQuery),
        Command = ContractNameAttribute.Of(typeof(ImportBankStatement))!,
        AgentWritable = true,
        Upload = new EndpointUpload("file", BankServer.MaxStatementBytes, typeof(UploadReasonForm)),
    };

    /// <summary><c>GET /bank/payment-files/{fileId}</c>: the file's current generation, written by the installed payment file format.</summary>
    public static readonly EndpointContract DownloadPaymentFile = new(
        "GET",
        "/bank/payment-files/{fileId}",
        "download_payment_file",
        "Download a payment file",
        "The payment file's current generation as the bank receives it (pain.001 XML, written by the installed payment file format); the same bytes on every download. Who may make a payment file may download it.",
        null,
        null,
        "The payment file.",
        [new EndpointParameter("fileId", typeof(string), "The payment file's id.")],
        [
            new EndpointRefusal(400, $"No company is named ({AccessErrorCodes.CompanyRequired})."),
            new EndpointRefusal(401, $"Not signed in ({AccessErrorCodes.Unauthenticated})."),
            new EndpointRefusal(403, $"The caller may not make payment files ({AccessErrorCodes.MissingScope}, {AccessErrorCodes.NotPermitted})."),
            new EndpointRefusal(404, $"No such payment file ({BankErrors.FileNotFound})."),
            new EndpointRefusal(409, $"The payment file was cancelled ({BankErrors.FileCancelled})."),
            new EndpointRefusal(503, $"No installed module writes payment files ({BankFileErrors.Unreadable})."),
        ])
    {
        Command = ContractNameAttribute.Of(typeof(CreatePaymentFile)),
        AgentReadable = true,
        Binary = new EndpointBinary(["application/xml"]),
    };
}
