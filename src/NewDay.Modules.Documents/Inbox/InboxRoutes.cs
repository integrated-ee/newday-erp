using NewDay.Contracts;
using NewDay.Kernel;

namespace NewDay.Modules.Documents.Inbox;

/// <summary>
/// The inbox module's declared routes (spec docs/specs/mcp-parity.md decision 5): each declared once, registered with
/// the module builder and mapped from its declaration with <c>MapContract</c>.
/// </summary>
public static class InboxRoutes
{
    /// <summary>
    /// <c>POST /files</c>: the MCP tool <c>upload_inbox_file</c> (the route name was <c>upload_file</c>). Authorized by the
    /// route operation <c>files.upload</c> (<see cref="InboxServer.UploadOperation"/>); the file in the multipart field
    /// <c>file</c>, at most <see cref="InboxLimits.MaxBytes"/>; the caller's reason in the field <c>reason</c>.
    /// </summary>
    public static readonly EndpointContract UploadFile = new(
        "POST",
        "/files",
        "upload_inbox_file",
        "Upload a file to the inbox",
        "Receives one file into the company's inbox as an inbox item, recorded as the caller; the inbox then classifies it and hands it on (an e-invoice, a bank statement, a document to read). "
            + "A file an agent uploads has an unauthenticated sender, so nothing in it is trusted as the sender's. "
            + "The same bytes again answer the existing item with duplicate true.",
        null,
        typeof(FileUploadResponse),
        "The inbox item: new (HTTP 201), or the existing one of the same bytes (HTTP 200, duplicate true).",
        [],
        [
            new EndpointRefusal(400, $"No file ({FileUploadErrors.NoFile}), an empty file ({FileUploadErrors.Empty}), an agent gave no reason ({KernelErrorCodes.ReasonRequired}), or a malformed multipart body ({ContractErrorCodes.InvalidPayload})."),
            new EndpointRefusal(401, $"Not signed in ({AccessErrorCodes.Unauthenticated})."),
            new EndpointRefusal(403, $"The caller may not upload files to the inbox ({AccessErrorCodes.MissingScope}, {AccessErrorCodes.NotPermitted})."),
            new EndpointRefusal(413, $"The file is larger than 25 MiB ({FileUploadErrors.TooLarge})."),
            new EndpointRefusal(415, $"By its bytes the file is no type the inbox accepts ({FileUploadErrors.TypeNotAllowed})."),
            new EndpointRefusal(422, "The inbox refused the item (the command's typed errors)."),
            new EndpointRefusal(503, $"No kernel is configured on this server ({ContractErrorCodes.KernelUnavailable}), or every upload slot stayed taken ({DocumentErrors.UploadBusy}, with Retry-After)."),
        ])
    {
        Operation = InboxServer.UploadOperation,
        AgentWritable = true,
        Upload = new EndpointUpload("file", InboxLimits.MaxBytes, typeof(UploadReasonForm)),
    };
}
