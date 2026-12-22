using System.Collections.Concurrent;
using System.ComponentModel.DataAnnotations;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using NewDay.Kernel;

namespace NewDay.Contracts;

/// <summary>
/// The generic read tools and <c>describe_read</c> (spec docs/specs/mcp-parity.md decisions 2, 3 and 12): each tool's
/// input schema is generated from its <see cref="ReadRoute"/>'s input record (required: the members that are not
/// nullable; <c>minimum</c> and <c>maximum</c> from <see cref="RangeAttribute"/>), its target's <c>enum</c> from the
/// catalog in the caller's view, and reduced with <see cref="McpToolSchema.ProviderSafe"/>. The OpenAPI read paths take
/// their parameters from the same members (<see cref="Members"/>).
/// </summary>
internal static class ReadTools
{
    /// <summary>The fixed tool that describes a list, record or lookup (decision 3).</summary>
    internal const string DescribeReadTool = "describe_read";

    /// <summary>
    /// The tool names the surface itself owns: <c>simulate</c>, <c>explain</c>, <c>execute_plan</c>, the generic read
    /// tools and <c>describe_read</c>. No command and no declared endpoint may take one (spec mcp-parity decision 10).
    /// </summary>
    internal static IReadOnlySet<string> FixedToolNames { get; } = ReadRoutes.All.Select(r => r.ToolName)
        .Append(DescribeReadTool).Append(McpToolSchema.SimulateTool).Append(McpToolSchema.ExplainTool).Append(McpToolSchema.ExecutePlanTool)
        .ToHashSet(StringComparer.Ordinal);

    private const string ReadOnlyNote = " Reading only: calling it changes nothing.";

    private static readonly ConcurrentDictionary<Type, IReadOnlyList<ReadMember>> MembersByType = new();

    /// <summary>One member of a read route's input record: its wire name, whether it must be given, its description, JSON type and schema.</summary>
    /// <param name="Name">The camelCase wire name.</param>
    /// <param name="Required">True unless the member is nullable.</param>
    /// <param name="Description">Its description (the record's hint).</param>
    /// <param name="Type">Its JSON Schema type without <c>null</c>.</param>
    /// <param name="IsMap">True for a map of free-form parameters (<c>params</c>).</param>
    /// <param name="Schema">Its schema, with its range.</param>
    internal sealed record ReadMember(string Name, bool Required, string Description, string Type, bool IsMap, JsonObject Schema);

    /// <summary>The members of <paramref name="route"/>'s input record, in member order; none without one.</summary>
    /// <param name="route">The read route.</param>
    internal static IReadOnlyList<ReadMember> Members(ReadRoute route) =>
        route.Input is null ? [] : MembersOf(route.Input);

    /// <summary>The members of an input record (cached per type).</summary>
    /// <param name="input">The input record.</param>
    internal static IReadOnlyList<ReadMember> MembersOf(Type input) => MembersByType.GetOrAdd(input, static type =>
    {
        var problems = new List<string>();
        var schema = SchemaGenerator.Generate(type, problems);
        if (problems.Count > 0)
        {
            throw new ContractGenerationException(problems);
        }

        var members = new List<ReadMember>();
        foreach (var member in ContractJson.Options.GetTypeInfo(type).Properties)
        {
            var property = member.AttributeProvider as PropertyInfo;
            var exported = schema["properties"]?[member.Name] is JsonObject s ? s.DeepClone().AsObject() : new JsonObject();
            if (property?.GetCustomAttribute<RangeAttribute>() is { } range)
            {
                exported["minimum"] = JsonValue.Create(Convert.ToInt64(range.Minimum, System.Globalization.CultureInfo.InvariantCulture));
                exported["maximum"] = JsonValue.Create(Convert.ToInt64(range.Maximum, System.Globalization.CultureInfo.InvariantCulture));
            }

            var types = exported["type"] switch
            {
                JsonArray array => array.Select(t => t?.GetValue<string>()).OfType<string>().ToArray(),
                JsonValue value => [value.GetValue<string>()],
                _ => [],
            };
            var jsonType = types.FirstOrDefault(t => t != "null") ?? "string";
            members.Add(new ReadMember(
                member.Name,
                property is not null && new NullabilityInfoContext().Create(property).ReadState != NullabilityState.Nullable,
                exported["description"]?.GetValue<string>() ?? member.Name + ".",
                jsonType,
                jsonType == "object" && exported["additionalProperties"] is JsonObject,
                exported));
        }

        return members;
    });

    /// <summary>The generic read tools of <see cref="ReadRoutes.All"/> in decision 3's order, then <c>describe_read</c>, for <paramref name="contracts"/>.</summary>
    /// <param name="contracts">The caller's contracts (their queries, records and lookups name the targets).</param>
    internal static IEnumerable<ToolDefinition> All(ContractSet contracts)
    {
        foreach (var route in ReadRoutes.All)
        {
            yield return Tool(route, contracts);
        }

        yield return DescribeRead();
    }

    /// <summary>The tool of one read route.</summary>
    /// <param name="route">The route.</param>
    /// <param name="contracts">The caller's contracts.</param>
    internal static ToolDefinition Tool(ReadRoute route, ContractSet contracts)
    {
        var properties = new JsonObject();
        var required = new JsonArray();
        foreach (var member in Members(route))
        {
            var schema = member.Schema.DeepClone().AsObject();
            if (SearchTypesNote(route, member.Name, contracts) is { Length: > 0 } note)
            {
                schema["description"] = member.Description + note;
            }

            properties[member.Name] = schema;
            if (member.Required)
            {
                required.Add(member.Name);
            }
        }

        // The target's enum: the names of the caller's view, in the UI metadata's order. An empty enum is not valid for
        // every provider, so it is left out (as simulate's command enum); the route refuses an unknown name.
        if (route.Target != ReadTarget.None && route.PathParameters.Count > 0
            && properties[route.PathParameters[0]] is JsonObject target
            && contracts.ReadNames(route.Target) is { Count: > 0 } names)
        {
            target["enum"] = new JsonArray([.. names.Select(n => (JsonNode)n)]);
        }

        return new ToolDefinition(route.ToolName, route.Title, route.Description + ReadOnlyNote, Input(properties, required), ReadOnly: true);
    }

    /// <summary>
    /// What the description of <c>search</c>'s <c>types</c> adds: the catalog's searchable record types, since several of them
    /// in one text cannot be an <c>enum</c> (spec global-search, <i>The route</i>); empty for any other member.
    /// </summary>
    /// <param name="route">The route.</param>
    /// <param name="member">The member's wire name.</param>
    /// <param name="contracts">The caller's contracts.</param>
    internal static string SearchTypesNote(ReadRoute route, string member, ContractSet contracts) =>
        route.Input == typeof(SearchReadInput) && member == "types" && contracts.SearchableRecords is { Count: > 0 } searchable
            ? $" Searchable: {string.Join(", ", searchable)}."
            : "";

    /// <summary>
    /// <c>describe_read</c>: what <c>/contracts</c> says of one query, record or lookup for the caller (decision 3). Its
    /// <c>kind</c> names one of <see cref="ReadTarget"/>.
    /// </summary>
    internal static ToolDefinition DescribeRead()
    {
        var properties = new JsonObject();
        var required = new JsonArray();
        foreach (var member in MembersOf(typeof(DescribeReadInput)))
        {
            properties[member.Name] = member.Schema.DeepClone();
            required.Add(member.Name);
        }

        if (properties["kind"] is JsonObject kind)
        {
            kind["enum"] = new JsonArray([.. Kinds.Select(k => (JsonNode)k)]);
        }

        return new ToolDefinition(
            DescribeReadTool,
            "Describe a list, record or lookup",
            "What a list (kind query: its columns, filters, ranges, search and sortable columns), a record type (kind record: its fields, related lists and history) or a lookup (kind lookup: its filters) offers, with its labels in each language the catalog carries: the entry of the UI metadata for this caller. "
                + "Columns flagged untrusted hold text from outside the company: they are hidden from agents and cannot be searched or sorted." + ReadOnlyNote,
            Input(properties, required),
            ReadOnly: true);
    }

    /// <summary>The kinds <c>describe_read</c> takes: every <see cref="ReadTarget"/> but <see cref="ReadTarget.None"/>, in kebab case.</summary>
    internal static IReadOnlyList<string> Kinds { get; } =
        [.. Enum.GetValues<ReadTarget>().Where(t => t != ReadTarget.None).Select(t => JsonNamingPolicy.KebabCaseLower.ConvertName(t.ToString()))];

    /// <summary>The kind of <paramref name="kind"/>, or null.</summary>
    /// <param name="kind">A kind as <c>describe_read</c> takes it.</param>
    internal static ReadTarget? KindOf(string? kind) =>
        Enum.GetValues<ReadTarget>().Where(t => t != ReadTarget.None)
            .Select(t => (ReadTarget?)t)
            .FirstOrDefault(t => string.Equals(JsonNamingPolicy.KebabCaseLower.ConvertName(t!.Value.ToString()), kind, StringComparison.Ordinal));

    private static JsonObject Input(JsonObject properties, JsonArray required)
    {
        var input = new JsonObject { ["type"] = "object", ["properties"] = properties };
        if (required.Count > 0)
        {
            input["required"] = required;
        }

        input["additionalProperties"] = false;
        return McpToolSchema.ProviderSafe(input);
    }
}
