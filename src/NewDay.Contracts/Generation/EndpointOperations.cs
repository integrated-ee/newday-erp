using System.Globalization;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using System.Text.RegularExpressions;
using NewDay.Kernel;

namespace NewDay.Contracts;

/// <summary>
/// The OpenAPI operations of the HTTP endpoints modules declare outside the generic surface
/// (<see cref="IModuleBuilder.Endpoint"/>; spec <c>docs/specs/platform-hooks-invites.md</c> section 3, #285): each
/// under its path and method, with its path parameters, request body and answer generated from its C# records by
/// the same schema generator as the wire records, and its refusals with <see cref="ErrorResponse"/>. Not MCP tools
/// and not UI metadata.
/// </summary>
internal static partial class EndpointOperations
{
    private const string Json = "application/json";

    private const string Multipart = "multipart/form-data";

    /// <summary>The upload tools' argument with the file's name (spec mcp-parity decision 5).</summary>
    internal const string FileNameArgument = "fileName";

    /// <summary>The upload tools' argument with the file's bytes as standard base64 (spec mcp-parity decision 5).</summary>
    internal const string ContentArgument = "content";

    /// <summary>The longest file name an upload tool takes.</summary>
    internal const int MaxFileNameLength = 255;

    /// <summary>The upload description note (spec mcp-parity, Labels).</summary>
    private static readonly string UploadNote = string.Create(
        CultureInfo.InvariantCulture,
        $" Send the file's bytes in '{ContentArgument}' as standard base64; at most {McpUploads.MaxFileBytes / (1024 * 1024)} MiB before encoding (larger files through REST).");

    /// <summary>The upload description note's last sentence, for an upload whose form has a reason.</summary>
    private const string UploadReasonNote = " Give a reason.";

    /// <summary>
    /// The declared endpoints as <c>{ "paths": {...}, "schemas": {...} }</c> (compact JSON, part of the contract
    /// fingerprint), or null when no module declares one. Problems are added to <paramref name="problems"/>: a record
    /// name that another schema already has; a path that is one of the generic surface's (parameter names normalised,
    /// so <c>/records/{a}/{b}</c> is <c>/records/{entity}/{id}</c>); an operation id of the generic surface or a
    /// command's tool name (spec Q37).
    /// </summary>
    /// <param name="endpoints">The declared endpoints.</param>
    /// <param name="generic">The OpenAPI document of the generic surface, without the declared endpoints.</param>
    /// <param name="toolNames">Every command's tool name, internal commands included.</param>
    /// <param name="problems">Where problems are added.</param>
    internal static DeclaredEndpoints? Build(IReadOnlyList<RegisteredEndpoint> endpoints, JsonObject generic, IEnumerable<string> toolNames, List<string> problems)
    {
        if (endpoints.Count == 0)
        {
            return null;
        }

        var endpointTools = new List<EndpointTool>();

        var paths = new JsonObject();
        var schemas = new JsonObject();
        var schemaTypes = new Dictionary<string, Type>(StringComparer.Ordinal);
        var wireNames = JsonNode.Parse(OpenApiDocument.WireSchemasJson)!.AsObject().Select(s => s.Key).ToHashSet(StringComparer.Ordinal);
        var genericPaths = generic["paths"]!.AsObject().Select(p => p.Key).Append(ContractEndpoints.OpenApiPath).ToArray();
        var genericOperations = generic["paths"]!.AsObject()
            .SelectMany(p => p.Value!.AsObject().Select(o => o.Value?["operationId"]?.GetValue<string>()))
            .OfType<string>()
            .ToHashSet(StringComparer.Ordinal);
        var tools = toolNames.ToHashSet(StringComparer.Ordinal);
        foreach (var (module, contract) in endpoints)
        {
            var route = Normalised(contract.Path);
            var clash = genericPaths.FirstOrDefault(g => string.Equals(Normalised(g), route, StringComparison.OrdinalIgnoreCase))
                ?? (contract.Path.StartsWith("/commands/", StringComparison.OrdinalIgnoreCase) ? "/commands/{name}" : null);
            if (clash is not null)
            {
                problems.Add($"Module '{module}' declares endpoint {contract.Method} {contract.Path}, which is the generic surface's {clash}.");
                continue;
            }

            if (genericOperations.Contains(contract.OperationId) || tools.Contains(contract.OperationId))
            {
                problems.Add($"Module '{module}' declares endpoint {contract.Method} {contract.Path} with operation id '{contract.OperationId}', "
                    + "which the generic surface or a command's tool already uses.");
                continue;
            }

            if (ReadTools.FixedToolNames.Contains(contract.OperationId))
            {
                // Its tool would shadow a fixed tool (simulate, explain, execute_plan, a generic read, describe_read).
                problems.Add($"Module '{module}' declares endpoint {contract.Method} {contract.Path} with operation id '{contract.OperationId}', "
                    + "which is a fixed MCP tool's name; rename the operation.");
                continue;
            }

            var operation = new JsonObject
            {
                ["operationId"] = contract.OperationId,
                ["summary"] = contract.Summary,
                ["description"] = contract.Description,
                ["tags"] = new JsonArray(module),
            };
            if (contract.Operation is { } permission)
            {
                operation[OperationKey] = permission;
            }
            else if (contract.Command is { } command)
            {
                // A route authorized by a command (spec mcp-parity decision 8) names it instead of a route operation.
                operation[CommandKey] = command;
            }

            var query = contract.Query is { } queryType ? QueryMembers(queryType, problems) : [];
            if (contract.Parameters.Count > 0 || query.Count > 0)
            {
                operation["parameters"] = new JsonArray([
                    .. contract.Parameters.Select(p => (JsonNode)new JsonObject
                    {
                        ["name"] = p.Name,
                        ["in"] = "path",
                        ["required"] = true,
                        ["description"] = p.Description,
                        ["schema"] = ValueSchema(p.Type, problems),
                    }),
                    .. query.Select(QueryParameter),
                ]);
            }

            if (contract.Request is { } request)
            {
                operation["requestBody"] = new JsonObject
                {
                    ["required"] = true,
                    ["content"] = Content(AddSchema(request, module, schemas, schemaTypes, wireNames, problems)),
                };
            }
            else if (contract.Upload is { } upload)
            {
                // A multipart upload (spec mcp-parity decision 5): the file field and the form's members.
                operation["requestBody"] = new JsonObject
                {
                    ["required"] = true,
                    ["content"] = new JsonObject { [Multipart] = new JsonObject { ["schema"] = MultipartSchema(upload, problems) } },
                };
            }

            var ok = new JsonObject { ["description"] = contract.ResponseDescription };
            if (contract.Binary is { } binary)
            {
                // A file answer (spec mcp-parity decision 6): bytes of one of its media types.
                ok["content"] = new JsonObject([.. binary.MediaTypes.Select(m => new KeyValuePair<string, JsonNode?>(
                    m,
                    new JsonObject { ["schema"] = new JsonObject { ["type"] = "string", ["format"] = "binary" } }))]);
            }
            else if (contract.Response is { } response)
            {
                ok["content"] = ElementOf(response) is { } element
                    ? new JsonObject
                    {
                        [Json] = new JsonObject
                        {
                            ["schema"] = new JsonObject
                            {
                                ["type"] = "array",
                                ["items"] = new JsonObject { ["$ref"] = "#/components/schemas/" + AddSchema(element, module, schemas, schemaTypes, wireNames, problems, answer: true) },
                            },
                        },
                    }
                    : Content(AddSchema(response, module, schemas, schemaTypes, wireNames, problems, answer: true));
            }

            var responses = new JsonObject { ["200"] = ok };
            foreach (var refusal in contract.Refusals.OrderBy(r => r.Status))
            {
                responses[refusal.Status.ToString(CultureInfo.InvariantCulture)] = new JsonObject
                {
                    ["description"] = refusal.Description,
                    ["content"] = Content(nameof(ErrorResponse)),
                };
            }

            operation["responses"] = responses;
            if (paths[contract.Path] is not JsonObject path)
            {
                paths[contract.Path] = path = [];
            }

            path[contract.Method.ToLowerInvariant()] = operation;
            // Uploads (decision 5) and file answers (decision 6) are tools like every other declared route.
            if ((contract.AgentReadable || contract.AgentWritable)
                && (contract.Operation is not null || contract.Command is not null))
            {
                endpointTools.Add(new EndpointTool(contract.Operation, contract.Command, contract, Tool(contract, query, problems)));
            }
        }

        // A request's required members are what a caller must send, an answer's what the server always writes: one schema
        // cannot say both (GR34). Nested records are inlined, so only the top-level records are compared.
        var requests = endpoints.Where(e => e.Contract.Request is not null).ToLookup(e => e.Contract.Request!);
        foreach (var answer in endpoints.Where(e => e.Contract.Response is not null).GroupBy(e => ElementOf(e.Contract.Response!) ?? e.Contract.Response!))
        {
            if (requests[answer.Key].ToArray() is { Length: > 0 } asRequest)
            {
                problems.Add($"Endpoint record {answer.Key.Name} is the request of {string.Join(", ", asRequest.Select(e => e.Contract.OperationId))} "
                    + $"and the answer of {string.Join(", ", answer.Select(e => e.Contract.OperationId))}; give the request and the answer their own records.");
            }
        }

        var json = new JsonObject { ["paths"] = paths, ["schemas"] = schemas }.ToJsonString();
        var operations = endpoints.Select(e => e.Contract.Operation).OfType<string>().Distinct(StringComparer.Ordinal).ToArray();
        return new DeclaredEndpoints(json, endpointTools, operations);
    }

    /// <summary>The OpenAPI extension naming the route operation that authorizes the endpoint (spec generated-module-routes).</summary>
    internal const string OperationKey = "x-operation";

    /// <summary>The OpenAPI extension naming the command whose permission authorizes the endpoint (spec mcp-parity decision 8).</summary>
    internal const string CommandKey = "x-command";

    /// <summary>The OpenAPI extension naming the scope the route operation needs.</summary>
    internal const string ScopeKey = "x-scope";

    /// <summary>One query parameter: its wire name, whether it must be given, and its schema (never nullable: leaving it out is how a caller says "none").</summary>
    /// <param name="Name">The wire name.</param>
    /// <param name="Required">True unless the member is nullable.</param>
    /// <param name="Schema">The member's schema.</param>
    internal sealed record QueryMember(string Name, bool Required, JsonObject Schema);

    /// <summary>
    /// The query parameters of a query record, in member order: the wire name, required unless the member is nullable,
    /// and the member's schema as the wire records have it, without <c>null</c> (spec generated-module-routes GR1).
    /// </summary>
    internal static IReadOnlyList<QueryMember> QueryMembers(Type query, List<string> problems)
    {
        var record = SchemaGenerator.Generate(query, problems);
        return [.. ContractJson.Options.GetTypeInfo(query).Properties.Select(member => new QueryMember(
            member.Name,
            !IsNullable(member.AttributeProvider),
            record["properties"]?[member.Name] is JsonObject exported ? NonNullable(exported.DeepClone().AsObject()) : ValueSchema(member.PropertyType, problems)))];
    }

    /// <summary>The wire names of a record's members, in member order (the arguments a tool sends as the query or the body).</summary>
    internal static IReadOnlyList<string> WireNames(Type record) => [.. ContractJson.Options.GetTypeInfo(record).Properties.Select(p => p.Name)];

    private static bool IsNullable(ICustomAttributeProvider? member) =>
        member is PropertyInfo property && new NullabilityInfoContext().Create(property).ReadState == NullabilityState.Nullable;

    /// <summary>The OpenAPI parameter of a query member; a list is repeated (<c>dimension=a&amp;dimension=b</c>).</summary>
    private static JsonNode QueryParameter(QueryMember member)
    {
        var schema = member.Schema.DeepClone().AsObject();
        var description = schema["description"]?.GetValue<string>();
        foreach (var key in schema.Select(p => p.Key).Where(k => k is "title" or "description" || k.StartsWith("x-", StringComparison.Ordinal)).ToArray())
        {
            schema.Remove(key);
        }

        var parameter = new JsonObject { ["name"] = member.Name, ["in"] = "query", ["required"] = member.Required };
        if (description is not null)
        {
            parameter["description"] = description;
        }

        parameter["schema"] = schema;
        if (IsArray(schema))
        {
            parameter["style"] = "form";
            parameter["explode"] = true;
        }

        return parameter;
    }

    /// <summary>
    /// The MCP tool of an agent-readable or agent-writable endpoint: its arguments are one flat object of the path
    /// parameters, then the query members, then the body members; required are the path parameters and the members that
    /// are not nullable. An agent-readable endpoint's tool is read-only, an agent-writable one's is not (spec mcp-parity
    /// decision 8).
    /// </summary>
    private static ToolDefinition Tool(EndpointContract contract, IReadOnlyList<QueryMember> query, List<string> problems)
    {
        var properties = new JsonObject();
        var required = new JsonArray();
        foreach (var parameter in contract.Parameters)
        {
            var schema = ValueSchema(parameter.Type, problems);
            schema["description"] = parameter.Description;
            properties[parameter.Name] = schema;
            required.Add(parameter.Name);
        }

        foreach (var member in query)
        {
            properties[member.Name] = member.Schema.DeepClone();
            if (member.Required)
            {
                required.Add(member.Name);
            }
        }

        if (contract.Request is { } body)
        {
            var schema = SchemaGenerator.Generate(body, problems);
            foreach (var member in ContractJson.Options.GetTypeInfo(body).Properties)
            {
                properties[member.Name] = schema["properties"]?[member.Name]?.DeepClone();
                if (!IsNullable(member.AttributeProvider))
                {
                    required.Add(member.Name);
                }
            }
        }

        var reasonForm = false;
        if (contract.Upload is { } upload)
        {
            // An upload (spec mcp-parity decision 5): the form's members as arguments, then the file as its name and its
            // bytes in base64, at most McpUploads.MaxFileBytes decoded.
            foreach (var (name, schema, isRequired) in FormMembers(upload, problems))
            {
                properties[name] = schema;
                reasonForm |= name == ProvenanceEnvelope.UploadReasonField;
                if (isRequired)
                {
                    required.Add(name);
                }
            }

            properties[FileNameArgument] = new JsonObject
            {
                ["type"] = "string",
                ["description"] = "The file's name, e.g. statement.xml.",
                ["minLength"] = 1,
                ["maxLength"] = MaxFileNameLength,
            };
            properties[ContentArgument] = new JsonObject
            {
                ["type"] = "string",
                ["description"] = "The file's bytes as standard base64 with padding (RFC 4648 section 4, no line breaks).",
                ["maxLength"] = McpUploads.MaxContentLength,
            };
            required.Add(FileNameArgument);
            required.Add(ContentArgument);
        }

        var input = new JsonObject { ["type"] = "object", ["properties"] = properties };
        if (required.Count > 0)
        {
            input["required"] = required;
        }

        input["additionalProperties"] = false;
        var description = contract.Description
            + (contract.Response is { } response && ElementOf(response) is not null ? " The answer is an object whose 'items' is the list." : "")
            + (contract.Binary is not null ? " The answer is the file as an embedded resource (base64), with its file name, media type, length and SHA-256." : "")
            + (!contract.AgentWritable ? " Reading only: calling it changes nothing."
                : contract.Command is not null ? " Calling it changes data through commands."
                : " Calling it changes data.")
            + (contract.Upload is null ? "" : UploadNote + (reasonForm ? UploadReasonNote : ""));
        return new ToolDefinition(contract.OperationId, contract.Summary, description, McpToolSchema.ProviderSafe(input), ReadOnly: !contract.AgentWritable);
    }

    /// <summary>
    /// The text fields of an upload's form, in member order: the wire name, the member's schema as the wire records have
    /// it, and whether it must be given (not nullable).
    /// </summary>
    private static IEnumerable<(string Name, JsonNode? Schema, bool Required)> FormMembers(EndpointUpload upload, List<string> problems)
    {
        if (upload.Form is not { } form)
        {
            yield break;
        }

        var schema = SchemaGenerator.Generate(form, problems);
        foreach (var member in ContractJson.Options.GetTypeInfo(form).Properties)
        {
            yield return (member.Name, schema["properties"]?[member.Name]?.DeepClone(), !IsNullable(member.AttributeProvider));
        }
    }

    /// <summary>
    /// The <c>multipart/form-data</c> schema of an upload (spec mcp-parity decision 5): the file field as a binary string,
    /// then the form's members; required are the file and the form members that are not nullable.
    /// </summary>
    private static JsonObject MultipartSchema(EndpointUpload upload, List<string> problems)
    {
        var properties = new JsonObject
        {
            [upload.Field] = new JsonObject
            {
                ["type"] = "string",
                ["format"] = "binary",
                ["description"] = string.Create(CultureInfo.InvariantCulture, $"The file, at most {upload.MaxBytes} bytes."),
            },
        };
        var required = new JsonArray();
        required.Add(upload.Field);
        foreach (var (name, schema, isRequired) in FormMembers(upload, problems))
        {
            properties[name] = schema;
            if (isRequired)
            {
                required.Add(name);
            }
        }

        return new JsonObject { ["type"] = "object", ["properties"] = properties, ["required"] = required };
    }

    /// <summary>The schema of a path parameter's or a query member's own type (an enum: its kebab-case names), never nullable.</summary>
    private static JsonObject ValueSchema(Type type, List<string> problems) =>
        NonNullable(SchemaGenerator.Generate(Nullable.GetUnderlyingType(type) ?? type, problems));

    /// <summary>The schema without <c>null</c> among its types or enum values, and without a default.</summary>
    private static JsonObject NonNullable(JsonObject schema)
    {
        schema.Remove("default");
        if (schema["type"] is JsonArray types)
        {
            var kept = types.Select(t => t!.GetValue<string>()).Where(t => t != "null").ToArray();
            schema["type"] = kept.Length == 1 ? kept[0] : new JsonArray([.. kept.Select(t => (JsonNode)t)]);
        }

        if (schema["enum"] is JsonArray values)
        {
            for (var i = values.Count - 1; i >= 0; i--)
            {
                if (values[i] is null)
                {
                    values.RemoveAt(i);
                }
            }

            schema["type"] ??= "string";
        }

        return schema;
    }

    private static bool IsArray(JsonObject schema) => schema["type"] switch
    {
        JsonArray types => types.Any(t => t?.GetValue<string>() == "array"),
        JsonValue type => type.GetValue<string>() == "array",
        _ => false,
    };

    /// <summary>The element type of a list answer (<c>IReadOnlyList&lt;T&gt;</c>, an array), or null for a record.</summary>
    internal static Type? ElementOf(Type type)
    {
        if (type == typeof(string))
        {
            return null;
        }

        if (type.IsArray)
        {
            return type.GetElementType();
        }

        return type.IsGenericType && type.GetGenericArguments() is [var element]
            && typeof(IEnumerable<>).MakeGenericType(element).IsAssignableFrom(type)
            ? element
            : null;
    }

    /// <summary>
    /// Generates the schema of a request or answer record once, under its type name; returns the name. In an answer the
    /// members the server always writes are required at every level (also one with a default, such as
    /// <c>translations</c>), so a client may rely on each being there (GR33).
    /// </summary>
    private static string AddSchema(Type type, string module, JsonObject schemas, Dictionary<string, Type> schemaTypes, HashSet<string> wireNames, List<string> problems, bool answer = false)
    {
        var name = type.Name;
        if (wireNames.Contains(name))
        {
            problems.Add($"Module '{module}' declares an endpoint record {type.FullName}, whose name is a wire record's ({name}); rename it.");
        }
        else if (schemaTypes.TryGetValue(name, out var existing))
        {
            if (existing != type)
            {
                problems.Add($"Endpoint records {existing.FullName} and {type.FullName} have the same name '{name}'; rename one.");
            }
        }
        else
        {
            schemaTypes[name] = type;
            var schema = SchemaGenerator.Generate(type, problems);
            if (answer)
            {
                AnswerRequired(schema, type, depth: 0);
            }

            schemas[name] = schema;
        }

        return name;
    }

    /// <summary>
    /// Sets <c>required</c> of every object schema in an answer to the members the server always writes, as the serializer
    /// the server answers with (<see cref="ContractJson.Options"/>) decides it: not an <see cref="Optional{T}"/> member, not
    /// one the serializer may skip (<c>[JsonIgnore(WhenWritingNull)]</c>, <c>WhenWritingDefault</c>, a
    /// <c>ShouldSerialize</c> rule). A plain nullable member is written as null, so it stays required.
    /// </summary>
    private static void AnswerRequired(JsonNode? node, Type type, int depth)
    {
        if (node is not JsonObject schema || depth > 32)
        {
            return;
        }

        type = Nullable.GetUnderlyingType(type) ?? type;
        var info = ContractJson.Options.GetTypeInfo(type);
        switch (info.Kind)
        {
            case JsonTypeInfoKind.Object when schema["properties"] is JsonObject properties:
                schema["required"] = new JsonArray([.. info.Properties
                    .Where(p => properties.ContainsKey(p.Name) && AlwaysWritten(p))
                    .Select(p => (JsonNode)p.Name)]);
                foreach (var member in info.Properties)
                {
                    AnswerRequired(properties[member.Name], member.PropertyType, depth + 1);
                }

                break;
            case JsonTypeInfoKind.Enumerable when info.ElementType is { } element:
                AnswerRequired(schema["items"], element, depth + 1);
                break;
            case JsonTypeInfoKind.Dictionary when info.ElementType is { } value:
                AnswerRequired(schema["additionalProperties"], value, depth + 1);
                break;
        }
    }

    /// <summary>True when the serializer writes the member in every answer.</summary>
    private static bool AlwaysWritten(JsonPropertyInfo member)
    {
        if (member.ShouldSerialize is not null || OptionalJsonConverterFactory.IsOptional(member.PropertyType)
            || ContractJson.Options.DefaultIgnoreCondition is not JsonIgnoreCondition.Never)
        {
            return false;
        }

        var ignore = member.AttributeProvider?.GetCustomAttributes(typeof(JsonIgnoreAttribute), inherit: true).OfType<JsonIgnoreAttribute>().FirstOrDefault();
        return ignore?.Condition is not (JsonIgnoreCondition.WhenWritingNull or JsonIgnoreCondition.WhenWritingDefault);
    }

    /// <summary>The path with every <c>{name}</c> as <c>{}</c>: routes that differ only in parameter names are one route.</summary>
    internal static string Normalised(string path) => PathParameter().Replace(path, "{}");

    [GeneratedRegex(@"\{[^{}]*\}", RegexOptions.CultureInvariant)]
    private static partial Regex PathParameter();

    private static JsonObject Content(string schema) => new()
    {
        [Json] = new JsonObject { ["schema"] = new JsonObject { ["$ref"] = "#/components/schemas/" + schema } },
    };
}

/// <summary>The declared endpoints' OpenAPI part (compact JSON) and their MCP read tools, in catalog order.</summary>
/// <param name="Json">The <c>{ "paths": ..., "schemas": ... }</c> of the endpoints.</param>
/// <param name="Tools">The agent-readable and agent-writable endpoints' tools.</param>
/// <param name="Operations">Every distinct route operation of the endpoints, in catalog order.</param>
internal sealed record DeclaredEndpoints(string Json, IReadOnlyList<EndpointTool> Tools, IReadOnlyList<string> Operations);

/// <summary>
/// An agent-readable or agent-writable endpoint as an MCP tool (spec docs/specs/generated-module-routes.md GR6–GR8,
/// docs/specs/mcp-parity.md decision 8). Exactly one of <paramref name="Operation"/> and <paramref name="Command"/> is set.
/// </summary>
/// <param name="Operation">The route operation that authorizes it, or null.</param>
/// <param name="Command">The command whose permission authorizes it, or null.</param>
/// <param name="Contract">The endpoint's declaration.</param>
/// <param name="Definition">The tool.</param>
internal sealed record EndpointTool(string? Operation, string? Command, EndpointContract Contract, ToolDefinition Definition);
