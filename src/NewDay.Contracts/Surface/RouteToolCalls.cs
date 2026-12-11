using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Net.Http.Headers;
using ModelContextProtocol.Protocol;
using NewDay.Kernel;

namespace NewDay.Contracts;

/// <summary>
/// Runs a route as an MCP tool (spec <c>docs/specs/mcp-parity.md</c> decision 4, generalising
/// <c>docs/specs/generated-module-routes.md</c> GR12–GR14): a generic read route of <see cref="ReadRoutes"/>, or an
/// agent-readable or agent-writable declared endpoint. The tool call becomes a request to the route (path parameters into
/// the path, the other members of the input as query parameters, <c>params</c> entries as query parameters as they are,
/// a declared body as JSON, an upload's file and form as the multipart body, decision 5), answered by the route's own handler and filters with the caller the MCP surface resolved.
/// One code path: REST and MCP cannot answer differently. A 2xx JSON object is the structured content as it is; a JSON
/// list is <c>{ "items": [...] }</c> with <c>next</c> from <c>X-Next-After</c> and <c>redacted</c> from
/// <c>X-Redacted-Fields</c> when the route sent them; a file (<see cref="EndpointContract.Binary"/>) is one embedded
/// <c>resource</c> block with <c>{ fileName, mediaType, length, sha256 }</c> as structured content (decision 6); any other
/// status is an error result carrying the route's <see cref="ErrorResponse"/>.
/// </summary>
internal static class RouteToolCalls
{
    /// <summary>The <c>params</c> member of a read route's input: free-form query parameters (decision 3).</summary>
    internal const string ParamsMember = "params";

    /// <summary>Request headers not copied from the MCP request to the route's request: they describe the MCP call's own body.</summary>
    private static readonly HashSet<string> BodyHeaders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Content-Type", "Content-Length", "Transfer-Encoding", "Accept", "Accept-Encoding", "Mcp-Session-Id", "Mcp-Protocol-Version",
    };

    /// <summary>Calls <paramref name="tool"/>'s route for <paramref name="caller"/> with the tool's arguments.</summary>
    /// <param name="services">The MCP request's services.</param>
    /// <param name="caller">The caller, resolved for the MCP surface.</param>
    /// <param name="tool">The endpoint tool.</param>
    /// <param name="arguments">The tool call's arguments.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    internal static async Task<CallToolResult> CallAsync(
        IServiceProvider services,
        Caller caller,
        EndpointTool tool,
        IDictionary<string, JsonElement> arguments,
        CancellationToken cancellationToken)
    {
        var contract = tool.Contract;
        if (Route(services, contract) is not { } route)
        {
            return Error(StatusCodes.Status503ServiceUnavailable, new TypedError(
                ContractErrorCodes.ReadUnavailable, $"The tool {contract.OperationId} is not served on this server.", rule: "route-mapped"));
        }

        if (route.Metadata.GetMetadata<ContractRouteMarker>() is null)
        {
            // Mapped by hand, not with MapContract: nothing on the route checks its operation, so it is not a tool (GR30).
            return Error(StatusCodes.Status500InternalServerError, new TypedError(
                ContractErrorCodes.UncheckedRoute,
                $"The route of {contract.OperationId} was not mapped with MapContract, so its {(tool.Operation is null ? "command " + tool.Command : "operation " + tool.Operation)} is not checked; it is not served as a tool.",
                rule: "map-contract"));
        }

        // The operation or command first, then the arguments (GR32): a refused agent learns nothing about the arguments it sent.
        if (tool.Operation is { } operation)
        {
            if (services.GetRequiredService<ICommandAccessPolicy>().CheckOperation(caller, operation) is { } refused)
            {
                return Error(ContractEndpoints.OperationRefusalStatus(refused), refused);
            }
        }
        else if (await CommandGateway.CommandRefusalAsync(services, caller, tool.Command!, cancellationToken).ConfigureAwait(false) is { } refusedCommand)
        {
            return Error(refusedCommand.Status, refusedCommand.Error);
        }

        var queryMembers = contract.Query is { } query ? EndpointOperations.WireNames(query) : [];
        var (request, invalid) = contract.Upload is not null
            ? UploadRequest(contract, queryMembers, arguments)
            : Request(contract.Path, [.. contract.Parameters.Select(p => p.Name)], queryMembers, mapMember: false, takesBody: contract.Request is not null, contract.OperationId, arguments);
        if (invalid is not null)
        {
            return Error(StatusCodes.Status400BadRequest, invalid);
        }

        var checkedKey = tool.Operation is not null ? ContractRouteMarker.CheckedOperationKey : ContractRouteMarker.CheckedCommandKey;
        var answer = await RunAsync(services, caller, route, contract.Method, request!, (checkedKey, tool.Operation ?? tool.Command!), cancellationToken).ConfigureAwait(false);
        return contract.Binary is not null && answer.Status is >= 200 and < 300
            ? File(answer, contract.OperationId, request!)
            : Result(answer);
    }

    /// <summary>
    /// Calls a generic read route (spec mcp-parity decisions 3 and 4) for <paramref name="caller"/>: the route checks the
    /// read access itself, as for REST. A <c>params</c> key equal to a member of the input record or a path parameter is
    /// refused <c>contract.invalid-payload</c> (field <c>params.{key}</c>, rule <c>reserved-parameter</c>) before the
    /// route runs, so a filter can never shadow paging or the target.
    /// </summary>
    /// <param name="services">The MCP request's services.</param>
    /// <param name="caller">The caller, resolved for the MCP surface.</param>
    /// <param name="read">The read route.</param>
    /// <param name="arguments">The tool call's arguments.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    internal static async Task<CallToolResult> CallReadAsync(
        IServiceProvider services,
        Caller caller,
        ReadRoute read,
        IDictionary<string, JsonElement> arguments,
        CancellationToken cancellationToken)
    {
        if (ReadRouteOf(services, read) is not { } route)
        {
            return Error(StatusCodes.Status503ServiceUnavailable, new TypedError(
                ContractErrorCodes.ReadUnavailable, $"The tool {read.ToolName} is not served on this server.", rule: "route-mapped"));
        }

        var members = ReadTools.Members(read);
        var (request, invalid) = Request(
            read.Path,
            read.PathParameters,
            [.. members.Where(m => !m.IsMap && !read.PathParameters.Contains(m.Name, StringComparer.Ordinal)).Select(m => m.Name)],
            mapMember: members.Any(m => m.IsMap && m.Name == ParamsMember),
            takesBody: false,
            read.ToolName,
            arguments,
            reserved: [.. members.Select(m => m.Name), .. read.PathParameters]);
        if (invalid is not null)
        {
            return Error(StatusCodes.Status400BadRequest, invalid);
        }

        return Result(await RunAsync(services, caller, route, read.Method, request!, null, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>
    /// Whether <paramref name="caller"/> may use the tool, for <c>tools/list</c>: its route operation permitted, or its
    /// command (in the caller's contracts) permitted, decided as <c>GET /me/commands</c> decides it, recording nothing.
    /// </summary>
    /// <param name="policy">The command access policy.</param>
    /// <param name="caller">The caller.</param>
    /// <param name="contracts">The caller's contracts.</param>
    /// <param name="tool">The endpoint tool.</param>
    internal static bool Permits(ICommandAccessPolicy policy, Caller caller, ContractSet contracts, EndpointTool tool) =>
        tool.Operation is { } operation
            ? policy.PermitsOperation(caller, operation)
            : tool.Command is { } command && contracts.FindCommand(command) is { } contract && policy.Permits(caller, contract);

    /// <summary>True when this host serves the tool: its route is mapped with <c>MapContract</c>, which checks its operation or command.</summary>
    /// <param name="services">The request's services.</param>
    /// <param name="tool">The endpoint tool.</param>
    internal static bool IsServed(IServiceProvider services, EndpointTool tool) =>
        Route(services, tool.Contract)?.Metadata.GetMetadata<ContractRouteMarker>() is not null;

    /// <summary>The route that carries the contract (mapped from the declaration), or null when this host does not serve it.</summary>
    private static RouteEndpoint? Route(IServiceProvider services, EndpointContract contract) =>
        services.GetService<EndpointDataSource>()?.Endpoints
            .OfType<RouteEndpoint>()
            .FirstOrDefault(e => e.RequestDelegate is not null
                && e.Metadata.GetMetadata<EndpointContract>() is { } carried
                && McpParity.SameEndpoint(carried, contract));

    /// <summary>The route mapped from the read declaration with <c>MapRead</c>, or null when this host does not serve it.</summary>
    private static RouteEndpoint? ReadRouteOf(IServiceProvider services, ReadRoute read) =>
        services.GetService<EndpointDataSource>()?.Endpoints
            .OfType<RouteEndpoint>()
            .FirstOrDefault(e => e.RequestDelegate is not null && Equals(e.Metadata.GetMetadata<ReadRoute>(), read));

    /// <summary>The route request the arguments make: a JSON body, a multipart body (an upload) or none.</summary>
    private sealed record RouteRequest(string Path, QueryString Query, IReadOnlyDictionary<string, string> RouteValues, IReadOnlyList<string> PathValues, byte[]? Body, string ContentType = Json);

    private const string Json = "application/json";

    /// <summary>The route's answer.</summary>
    private sealed record RouteAnswer(int Status, byte[] Body, string? ContentType, string? ContentDisposition, string? Next, string? Redacted, string? Summary = null);

    /// <summary>
    /// The arguments in the route's wire format: path parameters into the path, the query members as query parameters (a
    /// list repeated), a map member's entries as query parameters as they are, everything else as the JSON body of a route
    /// that takes one. A missing path parameter, an unknown argument, an argument that is no query value or a map key in
    /// <paramref name="reserved"/> is refused as <see cref="ContractErrorCodes.InvalidPayload"/>.
    /// </summary>
    private static (RouteRequest? Request, TypedError? Invalid) Request(
        string template,
        IReadOnlyList<string> pathParameters,
        IReadOnlyList<string> queryMembers,
        bool mapMember,
        bool takesBody,
        string toolName,
        IDictionary<string, JsonElement> arguments,
        IReadOnlyCollection<string>? reserved = null)
    {
        var path = new StringBuilder(template);
        var routeValues = new Dictionary<string, string>(StringComparer.Ordinal);
        var pathValues = new List<string>();
        foreach (var parameter in pathParameters)
        {
            if (!arguments.TryGetValue(parameter, out var value) || Scalar(value) is not { Length: > 0 } text)
            {
                return (null, Invalid($"{parameter} is required.", parameter, "required"));
            }

            routeValues[parameter] = text;
            pathValues.Add(text);
            path.Replace("{" + parameter + "}", Uri.EscapeDataString(text));
        }

        var queries = queryMembers.ToHashSet(StringComparer.Ordinal);
        var search = new QueryBuilder();
        var body = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        foreach (var (name, value) in arguments)
        {
            if (routeValues.ContainsKey(name))
            {
                continue;
            }

            if (mapMember && name == ParamsMember)
            {
                if (value.ValueKind == JsonValueKind.Null)
                {
                    continue;
                }

                if (value.ValueKind != JsonValueKind.Object)
                {
                    return (null, Invalid($"{ParamsMember} is an object of parameter names, each with a list of values.", ParamsMember, "query-value"));
                }

                foreach (var entry in value.EnumerateObject())
                {
                    // A filter can never shadow the tool's own parameters: paging, search, sort or the target (decision 3). The
                    // route reads query keys regardless of case, so neither may a key that differs only in case.
                    if (reserved?.Contains(entry.Name, StringComparer.OrdinalIgnoreCase) == true)
                    {
                        return (null, Invalid(
                            $"{entry.Name} is a parameter of the tool itself; give it outside {ParamsMember}.",
                            ParamsMember + "." + entry.Name,
                            "reserved-parameter",
                            ErrorArgs.Of(("key", entry.Name))));
                    }

                    if (AddQuery(search, entry.Name, entry.Value) is { } bad)
                    {
                        return (null, Invalid($"{ParamsMember}.{entry.Name} is a text, a number or a list of them.", ParamsMember + "." + entry.Name, bad));
                    }
                }
            }
            else if (queries.Contains(name))
            {
                if (AddQuery(search, name, value) is { } bad)
                {
                    return (null, Invalid($"{name} is a text, a number or a list of them.", name, bad));
                }
            }
            else if (takesBody)
            {
                body[name] = value;
            }
            else
            {
                return (null, Invalid($"{toolName} takes no argument '{name}'.", name, "unknown-argument"));
            }
        }

        var bytes = takesBody ? JsonSerializer.SerializeToUtf8Bytes(body, ContractJson.Options) : null;
        return (new RouteRequest(path.ToString(), search.ToQueryString(), routeValues, pathValues, bytes), null);
    }

    /// <summary>
    /// The arguments of an upload tool (spec mcp-parity decision 5) as the multipart request a REST client sends: path
    /// parameters into the path, the query record's members as query parameters, the file (<c>fileName</c>,
    /// <c>content</c>) and the form's members as the multipart body. The order of the checks is fixed: an unknown argument
    /// first, then the file (rules <c>file-name</c>, <c>base64</c>, <c>mcp-file-size</c>), before anything is decoded or built.
    /// </summary>
    private static (RouteRequest? Request, TypedError? Invalid) UploadRequest(EndpointContract contract, IReadOnlyList<string> queryMembers, IDictionary<string, JsonElement> arguments)
    {
        var upload = contract.Upload!;
        var queries = queryMembers.ToHashSet(StringComparer.Ordinal);
        var formMembers = upload.Form is { } formType ? EndpointOperations.WireNames(formType).ToHashSet(StringComparer.Ordinal) : [];
        var unknown = arguments.Keys.FirstOrDefault(name =>
            name is not (EndpointOperations.FileNameArgument or EndpointOperations.ContentArgument)
            && !formMembers.Contains(name)
            && !queries.Contains(name)
            && !contract.Parameters.Any(p => string.Equals(p.Name, name, StringComparison.Ordinal)));
        if (unknown is not null)
        {
            return (null, Invalid($"{contract.OperationId} takes no argument '{unknown}'.", unknown, "unknown-argument"));
        }

        var (fileName, file, badFile) = UploadFile(arguments);
        if (badFile is not null)
        {
            return (null, badFile);
        }

        var path = new StringBuilder(contract.Path);
        var routeValues = new Dictionary<string, string>(StringComparer.Ordinal);
        var pathValues = new List<string>();
        foreach (var parameter in contract.Parameters)
        {
            if (!arguments.TryGetValue(parameter.Name, out var value) || Scalar(value) is not { Length: > 0 } text)
            {
                return (null, Invalid($"{parameter.Name} is required.", parameter.Name, "required"));
            }

            routeValues[parameter.Name] = text;
            pathValues.Add(text);
            path.Replace("{" + parameter.Name + "}", Uri.EscapeDataString(text));
        }

        var search = new QueryBuilder();
        var fields = new List<(string Name, string Value)>();
        foreach (var (name, value) in arguments)
        {
            if (routeValues.ContainsKey(name) || name is EndpointOperations.FileNameArgument or EndpointOperations.ContentArgument)
            {
                continue;
            }

            if (formMembers.Contains(name))
            {
                if (value.ValueKind == JsonValueKind.Null)
                {
                    continue;
                }

                if (Scalar(value) is not { } text)
                {
                    return (null, Invalid($"{name} is a text, a number or a boolean.", name, "form-value"));
                }

                fields.Add((name, text));
            }
            else if (AddQuery(search, name, value) is { } bad)
            {
                return (null, Invalid($"{name} is a text, a number or a list of them.", name, bad));
            }
        }

        var (multipart, contentType, unsendable) = Multipart(upload.Field, fileName!, file!, fields);
        return unsendable is not null
            ? (null, unsendable)
            : (new RouteRequest(path.ToString(), search.ToQueryString(), routeValues, pathValues, multipart, contentType!), null);
    }

    /// <summary>
    /// The file of an upload tool's arguments (spec mcp-parity decision 5): <c>fileName</c> of 1 to 255 characters (rule
    /// <c>file-name</c>) and <c>content</c> in standard base64 with padding, RFC 4648 section 4, no whitespace (rule
    /// <c>base64</c>), at most <see cref="McpUploads.MaxFileBytes"/> decoded (rule <c>mcp-file-size</c>, arg <c>max</c>).
    /// The size is decided from the text's length, so an oversized file is never decoded.
    /// </summary>
    private static (string? FileName, byte[]? File, TypedError? Invalid) UploadFile(IDictionary<string, JsonElement> arguments)
    {
        if (!arguments.TryGetValue(EndpointOperations.FileNameArgument, out var name)
            || name.ValueKind != JsonValueKind.String
            || name.GetString() is not { Length: >= 1 and <= EndpointOperations.MaxFileNameLength } fileName
            || fileName.Any(char.IsControl))
        {
            return (null, null, Invalid(
                string.Create(CultureInfo.InvariantCulture, $"Give a file name of 1 to {EndpointOperations.MaxFileNameLength} characters."),
                EndpointOperations.FileNameArgument,
                "file-name"));
        }

        if (!arguments.TryGetValue(EndpointOperations.ContentArgument, out var content) || content.ValueKind != JsonValueKind.String)
        {
            return (null, null, Invalid("Give the file's bytes in content as standard base64.", EndpointOperations.ContentArgument, "required"));
        }

        var text = content.GetString()!;
        if (text.Length > McpUploads.MaxContentLength)
        {
            return (null, null, TooLargeForMcp());
        }

        if (!IsStandardBase64(text, out var padding))
        {
            return (null, null, Invalid("The file content is not valid base64.", EndpointOperations.ContentArgument, "base64"));
        }

        if ((text.Length / 4 * 3L) - padding > McpUploads.MaxFileBytes)
        {
            return (null, null, TooLargeForMcp());
        }

        return (fileName, Convert.FromBase64String(text), null);
    }

    /// <summary>The refusal of a file over the MCP limit; it may go through REST (spec mcp-parity decision 5, Labels).</summary>
    private static TypedError TooLargeForMcp() => new(
        ContractErrorCodes.InvalidPayload,
        string.Create(CultureInfo.InvariantCulture, $"The file is larger than {McpUploads.MaxFileBytes} bytes, the limit over MCP. Upload larger files through the REST API."),
        EndpointOperations.ContentArgument,
        "mcp-file-size",
        args: new Dictionary<string, string>(StringComparer.Ordinal) { ["max"] = McpUploads.MaxFileBytes.ToString(CultureInfo.InvariantCulture) });

    /// <summary>
    /// True when <paramref name="text"/> is standard base64 with padding (RFC 4648 section 4): a multiple of 4 characters
    /// of <c>A-Z a-z 0-9 + /</c>, the last one or two of which may be <c>=</c>; no whitespace, no line breaks, no URL-safe
    /// alphabet. <see cref="Convert.FromBase64String"/> alone would skip whitespace.
    /// </summary>
    private static bool IsStandardBase64(string text, out int padding)
    {
        padding = text.EndsWith("==", StringComparison.Ordinal) ? 2 : text.EndsWith('=') ? 1 : 0;
        if (text.Length % 4 != 0)
        {
            return false;
        }

        for (var i = 0; i < text.Length - padding; i++)
        {
            if (text[i] is not ((>= 'A' and <= 'Z') or (>= 'a' and <= 'z') or (>= '0' and <= '9') or '+' or '/'))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// The multipart body a REST client sends (spec mcp-parity MP104): the file part with <paramref name="fileName"/> and
    /// media type <c>application/octet-stream</c> (the route decides the type from the bytes), then each given form field
    /// as a text part; with its content type (and boundary).
    /// </summary>
    private static (byte[]? Body, string? ContentType, TypedError? Invalid) Multipart(string field, string fileName, byte[] file, IReadOnlyList<(string Name, string Value)> fields)
    {
        try
        {
            using var form = new MultipartFormDataContent();
            var part = new ByteArrayContent(file);
            part.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
            form.Add(part, field, fileName);
            foreach (var (name, value) in fields)
            {
                form.Add(new StringContent(value), name);
            }

            using var buffer = new MemoryStream();
            form.CopyTo(buffer, null, CancellationToken.None);
            return (buffer.ToArray(), form.Headers.ContentType!.ToString(), null);
        }
        catch (Exception e) when (e is FormatException or ArgumentException)
        {
            // A name the multipart framing cannot carry (a REST client could not send it either).
            return (null, null, Invalid(
                string.Create(CultureInfo.InvariantCulture, $"Give a file name of 1 to {EndpointOperations.MaxFileNameLength} characters."),
                EndpointOperations.FileNameArgument,
                "file-name"));
        }
    }

    /// <summary>Adds a query value (a list repeated, nulls left out); the rule of a value that is no query value, or null.</summary>
    private static string? AddQuery(QueryBuilder search, string name, JsonElement value)
    {
        var values = value.ValueKind == JsonValueKind.Array ? value.EnumerateArray().ToArray() : [value];
        foreach (var item in values.Where(v => v.ValueKind != JsonValueKind.Null))
        {
            if (Scalar(item) is not { } text)
            {
                return "query-value";
            }

            search.Add(name, text);
        }

        return null;
    }

    /// <summary>
    /// Runs the route's request delegate (its filters, then its handler) with the MCP caller: the same items as the MCP
    /// request, so the caller context's resolution and the access policies see the MCP caller, and the caller resolved for
    /// the MCP surface (and the operation or command already checked, once per call) under their keys.
    /// </summary>
    private static async Task<RouteAnswer> RunAsync(
        IServiceProvider services,
        Caller caller,
        RouteEndpoint route,
        string method,
        RouteRequest request,
        (object Key, string Name)? checkedAccess,
        CancellationToken cancellationToken)
    {
        var mcp = services.GetRequiredService<IHttpContextAccessor>().HttpContext;
        var http = new DefaultHttpContext { RequestServices = services, RequestAborted = cancellationToken };
        if (mcp is not null)
        {
            http.Items = mcp.Items;
            http.User = mcp.User;
            http.TraceIdentifier = mcp.TraceIdentifier;
            http.Request.Scheme = mcp.Request.Scheme;
            http.Request.Host = mcp.Request.Host;
            foreach (var (name, values) in mcp.Request.Headers.Where(h => !BodyHeaders.Contains(h.Key)))
            {
                http.Request.Headers[name] = values;
            }
        }

        http.Request.Method = method;
        http.Request.Path = request.Path;
        http.Request.QueryString = request.Query;
        foreach (var (name, value) in request.RouteValues)
        {
            http.Request.RouteValues[name] = value;
        }

        if (request.Body is { } body)
        {
            http.Request.ContentType = request.ContentType;
            http.Request.ContentLength = body.Length;
            http.Request.Body = new MemoryStream(body, writable: false);
        }

        using var answer = new MemoryStream();
        http.Response.Body = answer;
        http.SetEndpoint(route);
        http.Items[ContractEndpoints.ResolvedCallerKey] = caller;
        if (checkedAccess is { } access)
        {
            http.Items[access.Key] = access.Name;
        }

        try
        {
            await route.RequestDelegate!(http).ConfigureAwait(false);
        }
        finally
        {
            http.Items.Remove(ContractEndpoints.ResolvedCallerKey);
            if (checkedAccess is { } done)
            {
                http.Items.Remove(done.Key);
            }
        }

        string? Header(string name) => http.Response.Headers.TryGetValue(name, out var values) && values.Count > 0 ? values.ToString() : null;
        return new RouteAnswer(
            http.Response.StatusCode,
            answer.ToArray(),
            http.Response.ContentType,
            Header(HeaderNames.ContentDisposition),
            Header(ReadPaths.NextPageHeader),
            Header(ContractEndpoints.RedactedFieldsHeader),
            Header(ReadPaths.QuerySummaryHeader));
    }

    /// <summary>A query or path value as the route reads it: text as is, a number as written, a boolean in lower case; null for anything else.</summary>
    private static string? Scalar(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString(),
        JsonValueKind.Number => value.GetRawText(),
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        _ => null,
    };

    private static TypedError Invalid(string message, string field, string rule, IReadOnlyDictionary<string, string>? args = null) =>
        new(ContractErrorCodes.InvalidPayload, message, field, rule, args: args);

    /// <summary>The tool result of the route's JSON answer.</summary>
    private static CallToolResult Result(RouteAnswer answer)
    {
        JsonElement? json = null;
        if (answer.Body.Length > 0)
        {
            try
            {
                using var document = JsonDocument.Parse(answer.Body);
                json = document.RootElement.Clone();
            }
            catch (JsonException)
            {
                json = null;
            }
        }

        var ok = answer.Status is >= 200 and < 300;
        if (!ok)
        {
            return json is { ValueKind: JsonValueKind.Object } error
                ? Build(error, isError: true)
                : Error(answer.Status, new TypedError(ContractErrorCodes.InvalidPayload, $"The route answered {answer.Status.ToString(CultureInfo.InvariantCulture)} without typed errors.", rule: "route-answer"));
        }

        switch (json)
        {
            case { ValueKind: JsonValueKind.Object } value:
                return Build(value, isError: false);
            case { ValueKind: JsonValueKind.Array } items:
                // MCP structured content is an object: the list as items, with the next page's cursor and what was hidden.
                var page = new Dictionary<string, JsonElement>(StringComparer.Ordinal) { ["items"] = items };
                if (answer.Next is { Length: > 0 } next)
                {
                    page["next"] = JsonSerializer.SerializeToElement(next);
                }

                if (answer.Summary is { Length: > 0 } summary)
                {
                    using var doc = JsonDocument.Parse(summary);
                    page["summary"] = doc.RootElement.Clone();
                }

                if (answer.Redacted is { Length: > 0 } redacted)
                {
                    page["redacted"] = JsonSerializer.SerializeToElement(redacted.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));
                }

                return Build(JsonSerializer.SerializeToElement(page), isError: false);
            default:
                return Error(StatusCodes.Status500InternalServerError, new TypedError(
                    ContractErrorCodes.InvalidPayload, "The route answered without a JSON object or list.", rule: "route-answer"));
        }
    }

    /// <summary>
    /// The tool result of a file answer (decision 6): one <c>resource</c> block named <c>newday:/{operationId}/{path
    /// parameters}</c> with the bytes in base64, and <c>{ fileName, mediaType, length, sha256 }</c> as structured content.
    /// </summary>
    private static CallToolResult File(RouteAnswer answer, string operationId, RouteRequest request)
    {
        var mediaType = MediaTypeHeaderValue.TryParse(answer.ContentType, out var type) && type.MediaType.HasValue
            ? type.MediaType.Value!
            : "application/octet-stream";
        var fileName = ContentDispositionHeaderValue.TryParse(answer.ContentDisposition, out var disposition)
            ? (disposition.FileNameStar.HasValue ? disposition.FileNameStar.Value : HeaderUtilities.RemoveQuotes(disposition.FileName).Value)
            : null;
        var uri = "newday:/" + string.Join('/', [operationId, .. request.PathValues.Select(Uri.EscapeDataString)]);
        var summary = new FileAnswer(fileName ?? "", mediaType, answer.Body.LongLength, Convert.ToHexStringLower(SHA256.HashData(answer.Body)));
        return new CallToolResult
        {
            StructuredContent = JsonSerializer.SerializeToElement(summary, ContractJson.Options),
            Content = [new EmbeddedResourceBlock { Resource = BlobResourceContents.FromBytes(answer.Body, uri, mediaType) }],
            IsError = false,
        };
    }

    /// <summary>What a file answer is, as the structured content of its tool result (decision 6).</summary>
    /// <param name="FileName">The file name the route gives in <c>Content-Disposition</c>.</param>
    /// <param name="MediaType">The answer's media type.</param>
    /// <param name="Length">The length in bytes.</param>
    /// <param name="Sha256">The SHA-256 of the bytes, lower-case hex.</param>
    private sealed record FileAnswer(string FileName, string MediaType, long Length, string Sha256);

    private static CallToolResult Error(int status, TypedError error) =>
        Build(JsonSerializer.SerializeToElement(new ErrorResponse([error]), ContractJson.Options), isError: status >= 400);

    private static CallToolResult Build(JsonElement json, bool isError) => new()
    {
        StructuredContent = json,
        Content = [new TextContentBlock { Text = json.GetRawText() }],
        IsError = isError,
    };

    /// <summary>A query string of repeated name=value pairs, escaped.</summary>
    private sealed class QueryBuilder
    {
        private readonly StringBuilder _text = new();

        public void Add(string name, string value) =>
            _text.Append(_text.Length == 0 ? '?' : '&').Append(Uri.EscapeDataString(name)).Append('=').Append(Uri.EscapeDataString(value));

        public QueryString ToQueryString() => _text.Length == 0 ? QueryString.Empty : new QueryString(_text.ToString());
    }
}
