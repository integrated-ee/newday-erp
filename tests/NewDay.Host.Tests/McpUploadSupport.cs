using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using NewDay.Contracts;
using NewDay.Host.Identity;
using NewDay.Host.Tests.Identity;
using NewDay.Platform;
using static NewDay.Host.Tests.Identity.ReadSurface;

namespace NewDay.Host.Tests;

/// <summary>
/// The MCP side of docs/specs/mcp-parity.md increment 3 (#578, uploads): a real MCP client (official C# SDK, Streamable
/// HTTP) on the test server with a bearer token and the company header, and the files the upload scenarios send.
/// </summary>
internal static class McpUploadKit
{
    /// <summary>Connects an MCP client to <paramref name="app"/> with <paramref name="token"/> and, unless null, <c>X-Company-Id</c>.</summary>
    public static async Task<McpClient> ConnectAsync(WebApplication app, string token, string? company = null)
    {
        var http = app.GetTestClient();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (company is not null)
        {
            http.DefaultRequestHeaders.TryAddWithoutValidation(IdentityPaths.CompanyHeader, company);
        }

        var transport = new HttpClientTransport(
            new HttpClientTransportOptions
            {
                Endpoint = new Uri(http.BaseAddress!, ContractEndpoints.McpPath),
                TransportMode = HttpTransportMode.StreamableHttp,
            },
            http,
            NullLoggerFactory.Instance,
            ownsHttpClient: true);
        try
        {
            return await McpClient.CreateAsync(transport, McpTestOptions.Client(), null, Ct);
        }
        catch
        {
            await transport.DisposeAsync();
            throw;
        }
    }

    /// <summary>The names of the tools <c>tools/list</c> gives the client, in order.</summary>
    public static async Task<string[]> ToolNamesAsync(McpClient mcp) =>
        [.. (await mcp.ListToolsAsync(new ListToolsRequestParams(), Ct)).Tools.Select(t => t.Name)];

    /// <summary>The tool's definition as <c>tools/list</c> gives it.</summary>
    public static async Task<Tool?> ToolAsync(McpClient mcp, string name) =>
        (await mcp.ListToolsAsync(new ListToolsRequestParams(), Ct)).Tools.SingleOrDefault(t => t.Name == name);

    /// <summary>Calls a tool with the members of <paramref name="arguments"/> as its arguments.</summary>
    public static async Task<CallToolResult> CallAsync(McpClient mcp, string tool, JsonObject arguments)
    {
        var args = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (name, value) in arguments)
        {
            args[name] = JsonSerializer.SerializeToElement(value);
        }

        return await mcp.CallToolAsync(tool, args, null, null, Ct);
    }

    /// <summary>The text blocks, for failure messages.</summary>
    public static string Text(CallToolResult result) =>
        string.Join(Environment.NewLine, result.Content.OfType<TextContentBlock>().Select(b => b.Text));

    /// <summary>The structured content as a JSON object.</summary>
    public static JsonObject Structured(CallToolResult result) =>
        Assert.IsType<JsonObject>(JsonSerializer.SerializeToNode(result.StructuredContent));

    /// <summary>The structured content of a successful call; fails with the text otherwise.</summary>
    public static JsonObject Answered(CallToolResult result, string what)
    {
        Assert.False(result.IsError == true, $"{what} must answer; got {Text(result)}");
        return Structured(result);
    }

    /// <summary>The single error of an error result; fails unless the call is an error result with exactly one error.</summary>
    public static JsonObject SingleError(CallToolResult result, string what)
    {
        Assert.True(result.IsError == true, $"{what} must be an error result; got {Text(result)}");
        return Obj(Assert.Single(Arr(Structured(result)["errors"])));
    }

    /// <summary>The codes of an error result's errors.</summary>
    public static string?[] ErrorCodes(CallToolResult result) =>
        [.. Arr(Structured(result)["errors"]).Select(e => Str(Obj(e)["code"]))];

    /// <summary>Code, field and rule of an error object.</summary>
    public static (string? Code, string? Field, string? Rule) Triple(JsonObject error) =>
        (Str(error["code"]), Str(error["field"]), Str(error["rule"]));

    /// <summary>Code, field and rule of a typed error.</summary>
    public static (string? Code, string? Field, string? Rule) Triple(global::NewDay.Kernel.TypedError error) =>
        (error.Code, error.Field, error.Rule);

    /// <summary>A PDF by its signature, of exactly <paramref name="length"/> bytes, unique by <paramref name="marker"/>.</summary>
    public static byte[] Pdf(int length, string marker)
    {
        var head = Encoding.ASCII.GetBytes("%PDF-1.7\n% " + marker + "\n1 0 obj\n<< >>\nstream\n");
        var tail = Encoding.ASCII.GetBytes("\nendstream\n%%EOF\n");
        Assert.True(length >= head.Length + tail.Length, "The PDF is too short for its frame.");
        var bytes = new byte[length];
        head.CopyTo(bytes, 0);
        bytes.AsSpan(head.Length, length - head.Length - tail.Length).Fill((byte)'x');
        tail.CopyTo(bytes, length - tail.Length);
        return bytes;
    }

    /// <summary>
    /// <paramref name="file"/> (XML) made exactly <paramref name="length"/> bytes long with spaces before its last
    /// closing tag, so it reads as the same document.
    /// </summary>
    public static byte[] PaddedXml(byte[] file, long length)
    {
        var text = Encoding.UTF8.GetString(file);
        var at = text.LastIndexOf("</Document>", StringComparison.Ordinal);
        Assert.True(at > 0, "The file must end with </Document>.");
        var head = Encoding.UTF8.GetBytes(text[..at]);
        var tail = Encoding.UTF8.GetBytes(text[at..]);
        var padding = length - head.Length - tail.Length;
        Assert.True(padding >= 0, $"The file is already {head.Length + tail.Length} bytes, more than {length}.");
        var bytes = new byte[length];
        head.CopyTo(bytes, 0);
        bytes.AsSpan(head.Length, (int)padding).Fill((byte)' ');
        tail.CopyTo(bytes, head.Length + (int)padding);
        return bytes;
    }

    /// <summary>A REST multipart upload: the file as <paramref name="fileName"/>, and each non-null field as a text part.</summary>
    public static async Task<HttpResponseMessage> RestUploadAsync(HttpClient client, string path, string token, byte[] file, string fileName, string mediaType = "application/octet-stream", string? reason = null, string? company = null)
    {
        using var content = new MultipartFormDataContent();
        var part = new ByteArrayContent(file);
        part.Headers.ContentType = new MediaTypeHeaderValue(mediaType);
        content.Add(part, "file", fileName);
        if (reason is not null)
        {
            content.Add(new StringContent(reason), "reason");
        }

        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = content };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.TryAddWithoutValidation(IdentityPaths.CompanyHeader, company ?? DemoId);
        return await client.SendAsync(request, Ct);
    }

    /// <summary>The body of a response as JSON; fails unless the status is <paramref name="expected"/>.</summary>
    public static async Task<JsonObject> BodyAsync(HttpResponseMessage response, HttpStatusCode expected, string what)
    {
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == expected, $"{what}: expected {(int)expected}, got {(int)response.StatusCode}: {text}");
        return Obj(JsonNode.Parse(text));
    }
}

/// <summary>
/// Raw JSON-RPC requests to <c>/mcp</c>, for what an MCP client library hides: the HTTP status and headers of a request
/// the host's large-request gate refuses (spec mcp-parity MP35–MP39), and request bodies held in progress.
/// </summary>
internal static class McpWire
{
    /// <summary>A <c>tools/list</c> request.</summary>
    public const string ToolsList = """{"jsonrpc":"2.0","id":1,"method":"tools/list","params":{}}""";

    /// <summary>A <c>tools/call</c> request.</summary>
    public static string ToolCall(int id, string tool, JsonObject arguments) => new JsonObject
    {
        ["jsonrpc"] = "2.0",
        ["id"] = id,
        ["method"] = "tools/call",
        ["params"] = new JsonObject { ["name"] = tool, ["arguments"] = arguments },
    }.ToJsonString();

    /// <summary>A POST to <c>/mcp</c> with the headers Streamable HTTP needs; <paramref name="token"/> null sends none.</summary>
    public static HttpRequestMessage Post(string? token, HttpContent body, string? company = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, ContractEndpoints.McpPath) { Content = body };
        request.Headers.Accept.ParseAdd("application/json");
        request.Headers.Accept.ParseAdd("text/event-stream");
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        request.Headers.TryAddWithoutValidation(IdentityPaths.CompanyHeader, company ?? DemoId);
        return request;
    }

    /// <summary>A JSON body with a known Content-Length.</summary>
    public static HttpContent Json(string json) => new StringContent(json, Encoding.UTF8, "application/json");

    /// <summary>A JSON body sent with no Content-Length (chunked).</summary>
    public static HttpContent JsonWithoutLength(string json) => new HeldMcpBody(Encoding.UTF8.GetByteCount(json), json, declareLength: false, hold: false);

    /// <summary>Sends a request to <c>/mcp</c>.</summary>
    public static async Task<HttpResponseMessage> SendAsync(HttpClient client, string? token, HttpContent body, string? company = null)
    {
        using var request = Post(token, body, company);
        return await client.SendAsync(request, Ct);
    }

    /// <summary>The JSON-RPC message of a 200 answer, from a JSON body or the last <c>data:</c> line of an event stream.</summary>
    public static async Task<JsonObject> MessageAsync(HttpResponseMessage response, string what)
    {
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{what}: expected 200 from /mcp, got {(int)response.StatusCode}: {text}");
        if (response.Content.Headers.ContentType?.MediaType == "text/event-stream")
        {
            var data = text.Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.StartsWith("data:", StringComparison.Ordinal)).LastOrDefault()
                ?? throw new InvalidOperationException($"{what}: the event stream has no data line: {text}");
            text = data["data:".Length..].Trim();
        }

        return Obj(JsonNode.Parse(text));
    }

    /// <summary>The <c>result</c> of a <c>tools/call</c> answer.</summary>
    public static async Task<JsonObject> ToolResultAsync(HttpResponseMessage response, string what)
    {
        var message = await MessageAsync(response, what);
        return Obj(message["result"] ?? throw new InvalidOperationException($"{what}: no result: {message.ToJsonString()}"));
    }

    /// <summary>Asserts the gate's refusal: 503 <c>upload.busy</c> with <c>Retry-After: 10</c>, as REST's upload slots answer.</summary>
    public static async Task AssertBusyAsync(HttpResponseMessage response, string what)
    {
        var text = await response.Content.ReadAsStringAsync(Ct);
        Assert.True(response.StatusCode == HttpStatusCode.ServiceUnavailable, $"{what}: expected 503 upload.busy, got {(int)response.StatusCode}: {text}");
        Assert.Equal(TimeSpan.FromSeconds(10), response.Headers.RetryAfter?.Delta);
        var error = Obj(Assert.Single(Arr(Obj(JsonNode.Parse(text))["errors"])));
        Assert.Equal("upload.busy", Str(error["code"]));
    }

    /// <summary>
    /// Starts a large <c>/mcp</c> request (a padded <c>tools/list</c>) and returns once the server is reading its body, so
    /// it holds a gate slot until <see cref="HeldRequest.FinishAsync"/>; fails with the answer when the server answers
    /// first.
    /// </summary>
    public static async Task<HeldRequest> HoldAsync(HttpClient client, string token, long bodyBytes = 2 * 1024 * 1024, bool declareLength = true)
    {
        var body = new HeldMcpBody(bodyBytes, ToolsList, declareLength, hold: true);
        var request = Post(token, body);
        var abort = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var response = client.SendAsync(request, HttpCompletionOption.ResponseContentRead, abort.Token);
        var first = await Task.WhenAny(body.Reading.Task, response).WaitAsync(TimeSpan.FromSeconds(60), Ct);
        if (first == response)
        {
            using var answered = await response;
            var text = await answered.Content.ReadAsStringAsync(Ct);
            throw new InvalidOperationException($"The held request was answered {(int)answered.StatusCode} before its body was read: {text}");
        }

        return new HeldRequest(body, request, response, abort);
    }
}

/// <summary>A large <c>/mcp</c> request whose body is being read and is held until finished or aborted.</summary>
internal sealed class HeldRequest(HeldMcpBody body, HttpRequestMessage request, Task<HttpResponseMessage> response, CancellationTokenSource abort) : IAsyncDisposable, IDisposable
{
    /// <summary>The body.</summary>
    public HeldMcpBody Body => body;

    /// <summary>Sends the rest of the body and returns the answer (a <c>tools/list</c> result when admitted).</summary>
    public async Task<HttpResponseMessage> FinishAsync()
    {
        body.Release.TrySetResult();
        return await response.WaitAsync(TimeSpan.FromSeconds(60), ReadSurface.Ct);
    }

    /// <summary>Ends the request from the client's side, as a connection that goes away mid-body.</summary>
    public async Task AbortAsync()
    {
        await abort.CancelAsync();
        try
        {
            using var _ = await response;
        }
        catch (Exception e) when (e is OperationCanceledException or HttpRequestException or IOException)
        {
        }
    }

    public async ValueTask DisposeAsync()
    {
        body.Release.TrySetResult();
        try
        {
            using var _ = await response.WaitAsync(TimeSpan.FromSeconds(60));
        }
        catch (Exception e) when (e is OperationCanceledException or HttpRequestException or IOException or TimeoutException)
        {
        }

        Dispose();
    }

    public void Dispose()
    {
        body.Release.TrySetResult();
        request.Dispose();
        abort.Dispose();
    }
}

/// <summary>
/// A JSON body of exactly <c>totalBytes</c>: spaces (leading whitespace is valid JSON), then the JSON. With
/// <c>hold</c>, after 512 KiB of spaces have been written it signals <see cref="Reading"/> and waits for
/// <see cref="Release"/>. The test server's request pipe pauses its writer at 64 KiB not yet read, so when the signal comes
/// the server has read at least 448 KiB of the body: the request is past the gate and in the body reader.
/// </summary>
internal sealed class HeldMcpBody : HttpContent
{
    private const int Chunk = 64 * 1024;

    private const long SignalAfter = 512 * 1024;

    private readonly long _total;

    private readonly byte[] _json;

    private readonly bool _declareLength;

    private readonly bool _hold;

    private long _sent;

    public HeldMcpBody(long totalBytes, string json, bool declareLength, bool hold)
    {
        _json = Encoding.UTF8.GetBytes(json);
        _total = Math.Max(totalBytes, _json.Length);
        _declareLength = declareLength;
        _hold = hold;
        Headers.ContentType = new MediaTypeHeaderValue("application/json");
    }

    /// <summary>Signalled once the server has read past the first 448 KiB.</summary>
    public TaskCompletionSource Reading { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Completed by the test to send the rest.</summary>
    public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>The bytes handed to the transport so far.</summary>
    public long Sent => Interlocked.Read(ref _sent);

    protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context)
    {
        var spaces = new byte[Chunk];
        spaces.AsSpan().Fill((byte)' ');
        var padding = _total - _json.Length;
        long written = 0;
        while (written < padding)
        {
            var n = (int)Math.Min(Chunk, padding - written);
            await stream.WriteAsync(spaces.AsMemory(0, n));
            await stream.FlushAsync();
            written += n;
            Interlocked.Add(ref _sent, n);
            if (_hold && written >= SignalAfter && Reading.TrySetResult())
            {
                await Release.Task;
            }
        }

        await stream.WriteAsync(_json);
        await stream.FlushAsync();
        Interlocked.Add(ref _sent, _json.Length);
    }

    protected override bool TryComputeLength(out long length)
    {
        length = _total;
        return _declareLength;
    }
}

/// <summary>
/// The server's blob store on a local folder, whose writes can be held (spec mcp-parity MP39): while <see cref="Holding"/>,
/// every write waits for <see cref="Release"/>, and <see cref="Entered"/> is signalled when <c>expected</c> writes wait.
/// An upload route holds its upload slot while it stores, so held writes hold the slots.
/// </summary>
internal sealed class HoldingBlobStore(IBlobStore inner, int expected) : IBlobStore
{
    private int _waiting;

    private volatile bool _holding;

    /// <summary>While true, every write waits for <see cref="Release"/>.</summary>
    public bool Holding
    {
        get => _holding;
        set => _holding = value;
    }

    public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public async Task PutAsync(BlobKey key, Stream content, CancellationToken cancellationToken = default)
    {
        await WaitIfHeldAsync();
        await inner.PutAsync(key, content, cancellationToken);
    }

    public async Task<bool> PutIfAbsentAsync(BlobKey key, Stream content, CancellationToken cancellationToken = default)
    {
        await WaitIfHeldAsync();
        return await inner.PutIfAbsentAsync(key, content, cancellationToken);
    }

    public Task<Stream?> OpenReadAsync(BlobKey key, CancellationToken cancellationToken = default) => inner.OpenReadAsync(key, cancellationToken);

    public Task<bool> ExistsAsync(BlobKey key, CancellationToken cancellationToken = default) => inner.ExistsAsync(key, cancellationToken);

    public Task DeleteAsync(BlobKey key, CancellationToken cancellationToken = default) => inner.DeleteAsync(key, cancellationToken);

    private async Task WaitIfHeldAsync()
    {
        if (!Holding)
        {
            return;
        }

        if (Interlocked.Increment(ref _waiting) >= expected)
        {
            Entered.TrySetResult();
        }

        await Release.Task;
    }
}
