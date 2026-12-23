using System.Text.Json.Nodes;
using NewDay.Kernel;

namespace NewDay.Contracts;

/// <summary>
/// The OpenAPI 3.1 document of the REST surface, built from the generated schemas. OpenAPI 3.1 schemas
/// are JSON Schema 2020-12, so command schemas go in unchanged and keep their <c>x-*</c> UI metadata.
/// The wire records (results, plans, errors) are exported from their C# records like the commands.
/// </summary>
internal static class OpenApiDocument
{
    private const string Json = "application/json";

    private static readonly (string Name, Type Type)[] WireTypes =
    [
        (nameof(CommandResult), typeof(CommandResult)),
        (nameof(PlanRequest), typeof(PlanRequest)),
        (nameof(ErrorResponse), typeof(ErrorResponse)),
        ("TypedError", typeof(Kernel.TypedError)),
        ("ExplainRequest", typeof(Kernel.ExplainRequest)),
        (nameof(ExplanationResponse), typeof(ExplanationResponse)),
        (nameof(HistoryResponse), typeof(HistoryResponse)),
        (nameof(CompanyResponse), typeof(CompanyResponse)),
        (nameof(RecordResponse), typeof(RecordResponse)),
        (nameof(LookupOptionResponse), typeof(LookupOptionResponse)),
        (nameof(SearchResponse), typeof(SearchResponse)),
        (nameof(SearchGroup), typeof(SearchGroup)),
        (nameof(SearchHit), typeof(SearchHit)),
        (nameof(QueueItemResponse), typeof(QueueItemResponse)),
        (nameof(PrincipalResponse), typeof(PrincipalResponse)),
        (nameof(ApprovalResponse), typeof(ApprovalResponse)),
        (nameof(MyCommandsResponse), typeof(MyCommandsResponse)),
    ];

    /// <summary>The wire records' schemas (compact JSON), also part of the contract fingerprint.</summary>
    internal static readonly string WireSchemasJson = BuildWireSchemas().ToJsonString();

    internal static JsonObject Build(ContractSet contracts)
    {
        var paths = new JsonObject();
        var schemas = JsonNode.Parse(WireSchemasJson)!.AsObject();

        // The provenance envelope (spec provenance-and-activity-log PV1): one component, referenced from every command
        // request and the plan request.
        schemas[ProvenanceEnvelope.SchemaName] = ProvenanceEnvelope.Schema(contracts.SourceKinds);
        if (schemas[nameof(PlanRequest)]?["properties"] is JsonObject plan)
        {
            plan[ProvenanceEnvelope.Member] = Ref(ProvenanceEnvelope.SchemaName);
        }

        foreach (var command in contracts.Commands.Where(c => !c.Internal))
        {
            var schema = command.Schema();
            if (schema["properties"] is JsonObject properties)
            {
                properties[ProvenanceEnvelope.Member] = Ref(ProvenanceEnvelope.SchemaName);
            }

            schemas[command.Name] = schema;
            var marked = command.RequiresReason;
            paths["/commands/" + command.Name] = new JsonObject
            {
                ["post"] = WithPersonOnly(WithReason(Operation(
                    command.ToolName,
                    command.Title,
                    (command.Description ?? command.Title + ".") + " Executes and commits the command."
                        + (marked ? " A reason is required: give provenance.reason." : "")
                        + (command.PersonOnly ? McpTools.PersonOnlyNote : ""),
                    command.Module,
                    Ref(command.Name),
                    "Executed (or the stored result of an earlier execution with the same commandId)."), marked), command.PersonOnly),
            };
            paths["/commands/" + command.Name + "/simulate"] = new JsonObject
            {
                ["post"] = WithPersonOnly(WithReason(Operation(
                    command.ToolName + "_simulate",
                    command.Title + " (simulate)",
                    "Simulates the command: the same result an execution would give now. Nothing is written; numbers are previewed, not consumed.",
                    command.Module,
                    Ref(command.Name),
                    "Simulated; nothing was written."), marked), command.PersonOnly),
            };
        }

        paths["/simulate"] = new JsonObject
        {
            ["post"] = Operation(
                McpToolSchema.SimulateTool,
                "Simulate a plan",
                "Simulates commands in order; later steps see earlier ones. Nothing is written.",
                "plans",
                Ref(nameof(PlanRequest)),
                "Simulated; nothing was written."),
        };
        paths["/plans"] = new JsonObject
        {
            ["post"] = Operation(
                "execute_plan",
                "Execute a plan",
                "Executes commands in order and commits them together, or not at all.",
                "plans",
                Ref(nameof(PlanRequest)),
                "Executed."),
        };
        paths[ContractEndpoints.ExplainPath] = new JsonObject
        {
            ["post"] = new JsonObject
            {
                ["operationId"] = "explain",
                ["summary"] = "Explain a number",
                ["description"] = "The journal entries behind a balance, an entry, a line or a document, each with the command, who issued it (and for whom), when, and its evidence. "
                    + "Reasons and source labels are returned only to a person who sets includeFreeText.",
                ["tags"] = new JsonArray("explain"),
                ["requestBody"] = new JsonObject
                {
                    ["required"] = true,
                    ["content"] = new JsonObject { [Json] = new JsonObject { ["schema"] = Ref("ExplainRequest") } },
                },
                ["responses"] = new JsonObject
                {
                    ["200"] = Response("The explanation.", nameof(ExplanationResponse)),
                    ["400"] = Error("The body does not match the explain request (contract.invalid-payload), or no company is named (auth.company-required)."),
                    ["401"] = Error("Not signed in (auth.unauthenticated)."),
                    ["403"] = Error("The caller may not read the books of this company."),
                    ["404"] = Error("No such entry, line or document in the caller's company (explain.not-found)."),
                    ["415"] = Error("The body is not JSON (contract.unsupported-media-type)."),
                    ["503"] = Error("No explain service is configured (explain.not-available)."),
                },
            },
        };
        AddReadPaths(paths, contracts);
        paths[ContractEndpoints.ContractsPath] = new JsonObject
        {
            ["get"] = new JsonObject
            {
                ["operationId"] = "get_contracts",
                ["summary"] = "UI metadata",
                ["description"] = "Labels, hints, fields and schemas of every command and event, for the caller's tenant.",
                ["tags"] = new JsonArray("contracts"),
                ["responses"] = new JsonObject
                {
                    ["200"] = new JsonObject
                    {
                        ["description"] = "The UI metadata.",
                        ["content"] = new JsonObject { [Json] = new JsonObject { ["schema"] = new JsonObject { ["type"] = "object" } } },
                    },
                    ["401"] = Error("Not signed in."),
                },
            },
        };

        AddDeclaredEndpoints(paths, schemas, contracts);
        foreach (var (name, schema) in JsonNode.Parse(contracts.RulesJson)!["schemas"]!.AsObject())
        {
            // A decision rule's request and result under their contract names (docs/specs/rule-bindings.md decision 17).
            schemas[name] = schema!.DeepClone();
        }

        foreach (var (name, schema) in JsonNode.Parse(contracts.FactsJson)!["schemas"]!.AsObject())
        {
            // A policy facts record under its contract name (docs/specs/policy-order-totals.md decision 1).
            schemas[name] = schema!.DeepClone();
        }

        return new JsonObject
        {
            ["openapi"] = "3.1.0",
            ["info"] = new JsonObject
            {
                ["title"] = "New Day ERP",
                ["version"] = contracts.Version,
                ["description"] = "Every state change is a typed command. Each command can be simulated before it is executed; both return the same result shape.",
            },
            ["paths"] = paths,
            ["components"] = new JsonObject { ["schemas"] = schemas },
        };
    }

    /// <summary>The endpoints modules declare (<see cref="EndpointOperations"/>), after the generic surface.</summary>
    private static void AddDeclaredEndpoints(JsonObject paths, JsonObject schemas, ContractSet contracts)
    {
        if (contracts.EndpointsJson is not { } json)
        {
            return;
        }

        var declared = JsonNode.Parse(json)!.AsObject();
        var declaredPaths = declared["paths"]!.AsObject();
        foreach (var path in declaredPaths.Select(p => p.Key).ToArray())
        {
            var operations = declaredPaths[path];
            declaredPaths.Remove(path);
            foreach (var (_, operation) in operations!.AsObject())
            {
                WithScope(operation!.AsObject(), contracts);
            }

            paths[path] = operations;
        }

        var declaredSchemas = declared["schemas"]!.AsObject();
        foreach (var name in declaredSchemas.Select(s => s.Key).ToArray())
        {
            var schema = declaredSchemas[name];
            declaredSchemas.Remove(name);
            schemas[name] = schema;
        }
    }

    /// <summary>
    /// Adds <c>x-scope</c> right after a declared endpoint's <c>x-operation</c> (or <c>x-command</c>): the scope its route
    /// operation (or command) needs, when the contracts know it (<see cref="ContractSet.WithCommandScopes"/>).
    /// </summary>
    private static void WithScope(JsonObject operation, ContractSet contracts)
    {
        var key = operation.ContainsKey(EndpointOperations.OperationKey) ? EndpointOperations.OperationKey : EndpointOperations.CommandKey;
        if (operation[key]?.GetValue<string>() is not { } name || contracts.OperationScope(name) is not { } scope)
        {
            return;
        }

        var entries = operation.ToList();
        operation.Clear();
        foreach (var (entry, value) in entries)
        {
            operation[entry] = value;
            if (entry == key)
            {
                operation[EndpointOperations.ScopeKey] = scope;
            }
        }
    }

    /// <summary>Marks the operation of a command that needs a reason (<c>x-requires-reason</c>, spec provenance-and-activity-log PV41).</summary>
    private static JsonObject WithReason(JsonObject operation, bool marked)
    {
        if (marked)
        {
            operation["x-requires-reason"] = true;
        }

        return operation;
    }

    /// <summary>
    /// Marks the operation of a command only a person signed in now may run (<c>x-person-only</c>, #813): the kernel refuses
    /// it, in simulate as in execute, to anyone else.
    /// </summary>
    private static JsonObject WithPersonOnly(JsonObject operation, bool personOnly)
    {
        if (personOnly)
        {
            operation["x-person-only"] = true;
        }

        return operation;
    }

    private static JsonObject Operation(string operationId, string summary, string description, string tag, JsonObject body, string ok) => new()
    {
        ["operationId"] = operationId,
        ["summary"] = summary,
        ["description"] = description,
        ["tags"] = new JsonArray(tag),
        ["requestBody"] = new JsonObject
        {
            ["required"] = true,
            ["content"] = new JsonObject { [Json] = new JsonObject { ["schema"] = body } },
        },
        ["responses"] = new JsonObject
        {
            ["200"] = Response(ok, nameof(CommandResult)),
            ["400"] = Error("The input is not valid JSON or does not match the schema (contract.invalid-payload), or names an unknown command in a plan."),
            ["401"] = Error("Not signed in (auth.unauthenticated)."),
            ["403"] = Error("The caller may not use the command."),
            ["404"] = Error("No such command (contract.unknown-command)."),
            ["422"] = Refused(),
            ["503"] = Error("No kernel is configured (contract.kernel-unavailable)."),
        },
    };

    private static JsonObject Response(string description, string schema) => new()
    {
        ["description"] = description,
        ["content"] = new JsonObject { [Json] = new JsonObject { ["schema"] = Ref(schema) } },
    };

    /// <summary>
    /// A refusal has one of two bodies, both with <c>errors</c>: the kernel's result, or the gateway's own answer when the
    /// plan names an approval that does not exist (#921), which comes before the kernel and so carries no result.
    /// </summary>
    private static JsonObject Refused() => new()
    {
        ["description"] = "Refused; nothing was committed. The body carries the typed errors: a " + nameof(CommandResult)
            + " from the kernel, or an " + nameof(ErrorResponse) + " when an approval to follow does not exist (approval.not-found).",
        ["content"] = new JsonObject
        {
            [Json] = new JsonObject
            {
                ["schema"] = new JsonObject { ["anyOf"] = new JsonArray(Ref(nameof(CommandResult)), Ref(nameof(ErrorResponse))) },
            },
        },
    };

    private static JsonObject Error(string description) => Response(description, nameof(ErrorResponse));

    /// <summary>
    /// The read surface (ADR 0008): the generic read routes generated from their declarations (<see cref="ReadRoutes.All"/>,
    /// spec mcp-parity decision 3), then the views and the caller's commands.
    /// </summary>
    private static void AddReadPaths(JsonObject paths, ContractSet contracts)
    {
        foreach (var route in ReadRoutes.All)
        {
            paths[route.Path] = ReadPath(route, contracts);
        }

        const string CompanyRequired = "No company is named (auth.company-required): send X-Company-Id.";
        paths[ReadPaths.Views] = Get("list_views", "Views", "The installed modules' views: designed layouts and lists as JSON objects.", new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "object" } }, [], ("401", "Not signed in."));
        paths[ReadPaths.MyCommands] = Get(
            "list_my_commands",
            "My commands",
            "The names of the commands the signed-in caller may run in the company of X-Company-Id, as the command access check decides them (simulate and execute check the same), in ordinal order. Empty in a company where the caller has no role.",
            Ref(nameof(MyCommandsResponse)),
            [],
            ("400", CompanyRequired),
            ("401", "Not signed in."));
    }

    /// <summary>
    /// The path item of a generic read route: its tool name as the operation id, its path parameters and the other members
    /// of its input record as query parameters (a map member, <c>params</c>, as free-form filters), the REST-only
    /// parameters, the answer and the refusals.
    /// </summary>
    private static JsonObject ReadPath(ReadRoute route, ContractSet contracts)
    {
        var members = ReadTools.Members(route);
        var parameters = new List<JsonNode>();
        foreach (var name in route.PathParameters)
        {
            var member = members.FirstOrDefault(m => m.Name == name);
            parameters.Add(Parameter(name, "path", true, member?.Description ?? name + "."));
        }

        foreach (var member in members.Where(m => !route.PathParameters.Contains(m.Name, StringComparer.Ordinal)))
        {
            parameters.Add(member.IsMap
                ? FilterParameters(RestFilters(route.Target) + (route.Target == ReadTarget.Lookup ? LookupFilterNote(contracts) : ""))
                : Parameter(member.Name, "query", member.Required, member.Description + ReadTools.SearchTypesNote(route, member.Name, contracts), member.Type));
        }

        parameters.AddRange(route.RestParameters.Select(p => (JsonNode)Parameter(p.Name, "query", false, p.Description, p.Type)));
        var element = EndpointOperations.ElementOf(route.Response);
        var schema = element is null
            ? Ref(route.Response.Name)
            : new JsonObject { ["type"] = "array", ["items"] = element == typeof(JsonObject) ? new JsonObject { ["type"] = "object" } : Ref(element.Name) };
        var operation = Get(
            route.ToolName,
            route.Title,
            route.RestDescription ?? route.Description,
            schema,
            [.. parameters],
            [.. route.Refusals.OrderBy(r => r.Status).Select(r => (r.Status.ToString(System.Globalization.CultureInfo.InvariantCulture), r.Description))]);
        var item = (JsonObject)operation["get"]!;
        operation.Remove("get");
        return new JsonObject { [route.Method.ToLowerInvariant()] = item };
    }

    /// <summary>
    /// The REST wording of a read's free-form filters: query parameters, not the MCP tool's <c>params</c> object (whose
    /// hint describes the JSON form).
    /// </summary>
    private static string RestFilters(ReadTarget target) => target == ReadTarget.Lookup
        ? "The lookup's filters by name as query parameters, each once, e.g. ?partyId=… on open-item; GET /contracts lists each lookup's filters."
        : "The query's filters and ranges by name as query parameters, e.g. ?status=open or ?bookingDateFrom=2026-11-01; several values of one filter repeat it (?status=open&status=paid). GET /contracts lists each query's filters and ranges.";

    /// <summary>Each lookup's own filters (docs/specs/ui-polish.md U30-U35), as the UI metadata's lookups list them.</summary>
    private static string LookupFilterNote(ContractSet contracts)
    {
        var filtered = contracts.LookupFilters.Where(l => l.Filters.Count > 0).Select(l => $"{l.Entity}: {string.Join(", ", l.Filters)}").ToArray();
        return filtered.Length > 0 ? " Filters per lookup: " + string.Join("; ", filtered) + "." : "";
    }

    private static JsonObject Get(string operationId, string summary, string description, JsonObject schema, JsonNode[] parameters, params (string Status, string Description)[] errors)
    {
        var responses = new JsonObject
        {
            ["200"] = new JsonObject
            {
                ["description"] = summary + ".",
                ["content"] = new JsonObject { [Json] = new JsonObject { ["schema"] = schema } },
            },
        };
        foreach (var (status, text) in errors)
        {
            responses[status] = Error(text);
        }

        var operation = new JsonObject
        {
            ["operationId"] = operationId,
            ["summary"] = summary,
            ["description"] = description,
            ["tags"] = new JsonArray("read"),
        };
        if (parameters.Length > 0)
        {
            operation["parameters"] = new JsonArray(parameters);
        }

        operation["responses"] = responses;
        return new JsonObject { ["get"] = operation };
    }

    private static JsonObject ListOf(string schema) => new() { ["type"] = "array", ["items"] = Ref(schema) };

    private static JsonObject Parameter(string name, string location, bool required, string description, string type = "string") => new()
    {
        ["name"] = name,
        ["in"] = location,
        ["required"] = required,
        ["description"] = description,
        ["schema"] = new JsonObject { ["type"] = type },
    };

    /// <summary>Free-form equality filters as query parameters (<c>?{filter}={value}</c>): an object exploded in form style.</summary>
    private static JsonObject FilterParameters(string description) => new()
    {
        ["name"] = "filters",
        ["in"] = "query",
        ["required"] = false,
        ["description"] = description,
        ["style"] = "form",
        ["explode"] = true,
        ["schema"] = new JsonObject { ["type"] = "object", ["additionalProperties"] = new JsonObject { ["type"] = "string" } },
    };

    private static JsonObject Ref(string schema) => new() { ["$ref"] = "#/components/schemas/" + schema };

    private static JsonObject BuildWireSchemas()
    {
        var problems = new List<string>();
        var schemas = new JsonObject();
        foreach (var (name, type) in WireTypes)
        {
            schemas[name] = SchemaGenerator.Generate(type, problems);
        }

        // A history change's and an explain trace's warnings reference the TypedError component rather than an inline copy
        // (spec docs/specs/command-warnings.md CW35); the command result keeps its generated form. A shape change that
        // moves the member is a generation problem, never a silent inline copy.
        void ReferenceTypedError(JsonNode? owner, string path)
        {
            if (owner?["properties"]?["warnings"] is JsonObject warnings)
            {
                warnings["items"] = Ref("TypedError");
            }
            else
            {
                problems.Add($"{path}.warnings was not found: the TypedError reference of spec command-warnings CW35 cannot be made.");
            }
        }

        ReferenceTypedError(schemas[nameof(HistoryResponse)]?["properties"]?["changes"]?["items"], "HistoryResponse.changes[]");
        ReferenceTypedError(schemas[nameof(ExplanationResponse)]?["properties"]?["entries"]?["items"]?["properties"]?["command"], "ExplanationResponse.entries[].command");
        return problems.Count == 0 ? schemas : throw new ContractGenerationException(problems);
    }
}
