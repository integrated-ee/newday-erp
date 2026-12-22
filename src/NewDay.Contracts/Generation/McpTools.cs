using System.Text.Json;
using System.Text.Json.Nodes;
using ModelContextProtocol.Protocol;
using NewDay.Kernel;

namespace NewDay.Contracts;

/// <summary>One MCP tool definition, as listed by <c>tools/list</c> and written to <c>contracts/mcp-tools.json</c>.</summary>
internal sealed record ToolDefinition(string Name, string Title, string Description, JsonObject InputSchema, bool ReadOnly)
{
    internal JsonObject ToJson() => new()
    {
        ["name"] = Name,
        ["title"] = Title,
        ["description"] = Description,
        ["inputSchema"] = InputSchema.DeepClone(),
        ["annotations"] = new JsonObject
        {
            ["readOnlyHint"] = ReadOnly,
            ["destructiveHint"] = false,
            ["idempotentHint"] = true,
            ["openWorldHint"] = false,
        },
    };

    internal Tool ToProtocol() => new()
    {
        Name = Name,
        Title = Title,
        Description = Description,
        InputSchema = JsonSerializer.SerializeToElement(InputSchema),
        Annotations = new ToolAnnotations
        {
            Title = Title,
            ReadOnlyHint = ReadOnly,
            DestructiveHint = false,
            IdempotentHint = true,
            OpenWorldHint = false,
        },
    };
}

/// <summary>
/// The MCP tools: one per command (calling it executes and commits the command), plus
/// <see cref="McpToolSchema.SimulateTool"/>, <see cref="McpToolSchema.ExplainTool"/> and
/// <see cref="McpToolSchema.ExecutePlanTool"/>. Every input
/// schema is generated from a record and reduced with <see cref="McpToolSchema.ProviderSafe"/>.
/// </summary>
internal static class McpTools
{
    private const string ExecuteNote =
        " Calling this tool executes and commits the command. Call the 'simulate' tool with this command first to preview its events, journal lines and numbers.";

    /// <summary>
    /// What the description of a command only a person signed in now may run adds (<see cref="CommandContract.PersonOnly"/>,
    /// #813): one generated sentence, the same for every such command, in its MCP tool and its OpenAPI operation.
    /// </summary>
    internal const string PersonOnlyNote =
        " Only a person who is signed in can run this command: it is refused to an agent, a plugin, a schedule and a follow-up of another command, in a simulation too.";

    private static readonly string PlanSchema = Generated(typeof(PlanRequest)).ToJsonString();
    private static readonly string ExplainSchema = Generated(typeof(McpExplainInput)).ToJsonString();

    /// <summary>The tools for <paramref name="allowed"/> commands, then simulate (over the same commands), explain and execute_plan (as simulate).</summary>
    /// <param name="allowed">The commands the caller may use.</param>
    /// <param name="sourceKinds">The source kinds of the provenance envelope (<see cref="ContractSet.SourceKinds"/>).</param>
    internal static IEnumerable<ToolDefinition> All(IReadOnlyList<CommandContract> allowed, IReadOnlyList<string> sourceKinds)
    {
        var provenance = ProvenanceEnvelope.Schema(sourceKinds);
        foreach (var command in allowed)
        {
            yield return ForCommand(command, provenance);
        }

        var simulate = Simulate(allowed, provenance);
        yield return simulate;
        yield return Explain();
        yield return ExecutePlan(simulate);
    }

    /// <summary>
    /// The execute_plan tool (spec mcp-parity decision 7): exactly simulate's input (the plan, the same command enum and
    /// provenance envelope), but it commits, so it is not read-only.
    /// </summary>
    internal static ToolDefinition ExecutePlan(ToolDefinition simulate) => new(
        McpToolSchema.ExecutePlanTool,
        "Execute a plan",
        "Executes and commits every step or none. Simulate the same plan first. Steps run in order and later steps see earlier ones; "
            + "to retry, send the same plan with the same planId (without one, the first step's commandId is the plan's id): a retry never commits twice. "
            + "Give provenance.reason at the top level, next to steps (never inside a step's input).",
        simulate.InputSchema.DeepClone().AsObject(),
        ReadOnly: false);

    /// <summary>
    /// A command's tool: its provider-safe input schema plus the optional <c>provenance</c> envelope (spec
    /// provenance-and-activity-log PV1), the same in every tool; the description says that an agent gives a reason, and
    /// that the command requires one when it is marked (PV41).
    /// </summary>
    internal static ToolDefinition ForCommand(CommandContract command, JsonObject provenance)
    {
        var input = command.ToolInputSchema();
        if (input["properties"] is JsonObject properties)
        {
            properties[ProvenanceEnvelope.Member] = provenance.DeepClone();
        }

        return new(
            command.ToolName,
            command.Title,
            (command.Description ?? command.Title + ".") + ExecuteNote + ProvenanceEnvelope.AgentNote
                + (command.RequiresReason ? ProvenanceEnvelope.RequiredNote : "")
                + (command.PersonOnly ? PersonOnlyNote : ""),
            input,
            ReadOnly: false);
    }

    /// <summary>The simulate tool; its <c>command</c> enum lists the contract names the caller may use; one provenance covers every step.</summary>
    internal static ToolDefinition Simulate(IReadOnlyList<CommandContract> allowed, JsonObject provenance)
    {
        var schema = JsonNode.Parse(PlanSchema)!.AsObject();
        if (schema["properties"]?["steps"]?["items"] is JsonObject step && step["properties"] is JsonObject properties)
        {
            // An empty enum is not valid for every provider; with no usable command the step is refused anyway.
            if (properties["command"] is JsonObject command && allowed.Count > 0)
            {
                command["enum"] = new JsonArray(allowed.Select(c => (JsonNode)c.Name).ToArray());
            }

            if (properties["input"] is JsonObject input)
            {
                input["type"] = "object";
            }
        }

        // The envelope keeps its maxItems, which the provider-safe reduction would drop (the same schema as every tool's).
        var toolInput = McpToolSchema.ProviderSafe(schema);
        if (toolInput["properties"] is JsonObject top)
        {
            top[ProvenanceEnvelope.Member] = provenance.DeepClone();
        }

        return new ToolDefinition(
            McpToolSchema.SimulateTool,
            "Simulate",
            "Runs commands as a dry run and returns exactly the events, journal lines, numbers (previewed, not consumed) and errors that executing them now would produce. Nothing is written. Steps run in order and later steps see earlier ones, as in an execution. "
                + "Give provenance.reason at the top level, next to steps (never inside a step's input): without one the preview warns that executing needs a reason.",
            toolInput,
            ReadOnly: true);
    }

    internal static ToolDefinition Explain() => new(
        McpToolSchema.ExplainTool,
        "Explain",
        "Explains a number or a document: the journal entries behind it, each with the command, the principal (person or agent), the time and the source document.",
        McpToolSchema.ProviderSafe(JsonNode.Parse(ExplainSchema)!.AsObject()),
        ReadOnly: true);

    private static JsonObject Generated(Type type)
    {
        var problems = new List<string>();
        var schema = SchemaGenerator.Generate(type, problems);
        return problems.Count == 0 ? schema : throw new ContractGenerationException(problems);
    }
}
