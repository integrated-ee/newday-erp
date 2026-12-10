using System.Collections.Concurrent;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Host;
using NewDay.Kernel;

namespace NewDay.Contracts.Tests.Toy;

/// <summary>The multipart text fields of the toy upload: a reason (as the shipped uploads) and a free label.</summary>
/// <param name="Reason">Why the file is uploaded.</param>
/// <param name="Label">Any other text field.</param>
public sealed record ToyUploadLabelForm(string? Reason, string? Label);

/// <summary>
/// What the toy upload routes answer: exactly what their handler saw of the multipart request, so a test can compare a
/// REST request with the request a tool call builds (spec mcp-parity MP104).
/// </summary>
/// <param name="FileName">The file part's name as ASP.NET read it.</param>
/// <param name="Length">The file's length.</param>
/// <param name="Sha256">The lowercase hex SHA-256 of the file's bytes.</param>
/// <param name="PartContentType">The file part's media type.</param>
/// <param name="Reason">The text field <c>reason</c>, or null.</param>
/// <param name="Label">The text field <c>label</c>, or null.</param>
/// <param name="FormFields">The names of every text field, in ordinal order.</param>
/// <param name="FileFields">The names of every file field, in order.</param>
/// <param name="Simulate">The raw query value of <c>simulate</c>, or null.</param>
public sealed record ToyUploadEcho(
    string FileName,
    long Length,
    string Sha256,
    string? PartContentType,
    string? Reason,
    string? Label,
    IReadOnlyList<string> FormFields,
    IReadOnlyList<string> FileFields,
    string? Simulate);

/// <summary>
/// Two toy upload routes (spec docs/specs/mcp-parity.md decision 5, #578 increment 3): <c>POST /toy/upload</c>, authorized
/// by the operation <c>toy.upload</c>, with a form and a query (like the bank statement upload's reason and simulate),
/// and <c>POST /toy/statements</c>, authorized by the command <c>toy.deposit</c>, with the file only (like the attachment
/// upload). Both are agent-writable.
/// </summary>
public static class ToyUploadEndpoints
{
    /// <summary>The operation that authorizes <c>POST /toy/upload</c>.</summary>
    public const string Operation = "toy.upload";

    /// <summary>The command that authorizes <c>POST /toy/statements</c>.</summary>
    public const string Command = "toy.deposit";

    public const string UploadPath = "/toy/upload";

    public const string StatementsPath = "/toy/statements";

    public const string UploadTool = "upload_toy_file";

    public const string StatementsTool = "upload_toy_statement";

    /// <summary>The REST limit of the toy uploads: 1 MiB (well under the MCP cap).</summary>
    public const long MaxBytes = 1_048_576;

    private static readonly EndpointRefusal[] Refusals =
        [new EndpointRefusal(400, "Bad input (contract.invalid-payload)."), new EndpointRefusal(403, "Not permitted.")];

    /// <summary><c>POST /toy/upload</c>: file, form (reason, label) and query (simulate); operation <c>toy.upload</c>.</summary>
    public static EndpointContract Upload() =>
        new("POST", UploadPath, UploadTool, "Upload a toy file", "Takes a toy file with a reason and a label.", null, typeof(ToyUploadEcho), "What the route saw.", [], Refusals)
        {
            Upload = new EndpointUpload("file", MaxBytes, typeof(ToyUploadLabelForm)),
            Query = typeof(ToyUploadQuery),
            Operation = Operation,
            AgentWritable = true,
        };

    /// <summary><c>POST /toy/statements</c>: the file only; authorized by the command <c>toy.deposit</c>.</summary>
    public static EndpointContract Statements() =>
        new("POST", StatementsPath, StatementsTool, "Upload a toy statement", "Takes a toy statement file.", null, typeof(ToyUploadEcho), "What the route saw.", [], Refusals)
        {
            Upload = new EndpointUpload("file", MaxBytes, null),
            Command = Command,
            AgentWritable = true,
        };

    /// <summary>Both, in the order the module declares them.</summary>
    public static EndpointContract[] All() => [Upload(), Statements()];
}

/// <summary>
/// A hosted toy module that declares <see cref="ToyUploadEndpoints"/> and maps each with <c>MapContract</c>. The handlers
/// authorize nothing themselves; they record that they ran and echo what they read.
/// </summary>
public sealed class ToyUploadRoutesModule : IHostedModule
{
    public const string ModuleName = "toy.uploads";

    private readonly ConcurrentQueue<string> _runs = new();

    /// <summary>The operation ids of the handler runs, in order.</summary>
    public IReadOnlyList<string> Runs => [.. _runs];

    public string Name => ModuleName;

    public void Register(IModuleBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        foreach (var endpoint in ToyUploadEndpoints.All())
        {
            builder.Endpoint(endpoint);
        }
    }

    public void AddServices(IServiceCollection services, HostedModuleContext context)
    {
    }

    public void MapRoutes(IEndpointRouteBuilder routes)
    {
        routes.MapContract(ToyUploadEndpoints.Upload(), (Delegate)((HttpContext http) => EchoAsync(http, ToyUploadEndpoints.UploadTool)));
        routes.MapContract(ToyUploadEndpoints.Statements(), (Delegate)((HttpContext http) => EchoAsync(http, ToyUploadEndpoints.StatementsTool)));
    }

    private async Task<IResult> EchoAsync(HttpContext http, string operationId)
    {
        _runs.Enqueue(operationId);
        if (!http.Request.HasFormContentType)
        {
            return Refusal("Send the file as multipart/form-data.", "multipart");
        }

        var form = await http.Request.ReadFormAsync(http.RequestAborted);
        if (form.Files.GetFile("file") is not { } file)
        {
            return Refusal("The request has no file in the field 'file'.", "file-present");
        }

        byte[] bytes;
        await using (var stream = file.OpenReadStream())
        {
            using var buffer = new MemoryStream();
            await stream.CopyToAsync(buffer, http.RequestAborted);
            bytes = buffer.ToArray();
        }

        var echo = new ToyUploadEcho(
            file.FileName,
            bytes.LongLength,
            Convert.ToHexStringLower(SHA256.HashData(bytes)),
            file.ContentType,
            form.TryGetValue("reason", out var reason) ? reason.ToString() : null,
            form.TryGetValue("label", out var label) ? label.ToString() : null,
            [.. form.Keys.Order(StringComparer.Ordinal)],
            [.. form.Files.Select(f => f.Name)],
            http.Request.Query.TryGetValue("simulate", out var simulate) ? simulate.ToString() : null);
        return Results.Json(echo, ContractJson.Options);
    }

    private static IResult Refusal(string message, string rule) =>
        Results.Json(
            new ErrorResponse([new TypedError(ContractErrorCodes.InvalidPayload, message, "file", rule)]),
            ContractJson.Options,
            contentType: null,
            statusCode: StatusCodes.Status400BadRequest);
}
