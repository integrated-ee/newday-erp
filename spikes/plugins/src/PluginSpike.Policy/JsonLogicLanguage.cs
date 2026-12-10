using System.Text.Json;
using System.Text.Json.Nodes;
using Json.Logic;

namespace PluginSpike.Policy;

/// <summary>
/// JsonLogic through json-everything's JsonLogic. The library has no type checker, so
/// <see cref="JsonLogicSchemaChecker"/> (our code, about 100 lines) checks <c>var</c> paths and
/// operand types against the schema. Set <see cref="CheckAgainstSchema"/> to false to see what
/// the library alone accepts.
/// </summary>
public sealed class JsonLogicLanguage : IConditionLanguage
{
    public bool CheckAgainstSchema { get; init; } = true;

    public string Name => "JsonLogic";

    public string SourceOf(PolicyRule rule) => rule.JsonLogic;

    public ICondition Compile(string source, CommandSchema schema)
    {
        JsonNode node;
        try
        {
            node = JsonNode.Parse(source) ?? throw new JsonException("empty rule");

            // Deserializing to Rule validates operators and arity; evaluation uses the faster node path.
            _ = JsonSerializer.Deserialize<Rule>(source) ?? throw new JsonException("empty rule");
        }
        catch (JsonException ex)
        {
            throw new PolicyCompileException(PolicyErrorCodes.ParseError, ex.Message);
        }

        if (CheckAgainstSchema)
        {
            JsonLogicSchemaChecker.Check(node, schema);
        }

        return new JsonLogicCondition(node);
    }

    private sealed class JsonLogicCondition(JsonNode rule) : ICondition
    {
        public bool Evaluate(JsonNode envelope)
        {
            JsonNode? result;
            try
            {
                result = JsonLogic.Apply(rule, envelope);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                throw new PolicyEvaluationException(ex.Message, ex);
            }

            return result is JsonValue v && v.TryGetValue<bool>(out var b)
                ? b
                : throw new PolicyEvaluationException($"condition returned {result?.ToJsonString() ?? "null"}, not a boolean");
        }
    }
}

/// <summary>
/// The type check JsonLogic lacks, written by us: every <c>var</c> must name a schema field,
/// ordering comparisons need numbers on both sides, equality needs matching kinds.
/// Inside <c>some/all/none/map/filter/reduce</c> the element scope is not checked.
/// </summary>
public static class JsonLogicSchemaChecker
{
    private static readonly HashSet<string> Ordering = ["<", ">", "<=", ">="];
    private static readonly HashSet<string> Equality = ["==", "===", "!=", "!=="];
    private static readonly HashSet<string> Arithmetic = ["+", "-", "*", "/", "%", "min", "max"];
    private static readonly HashSet<string> Scoped = ["some", "all", "none", "map", "filter", "reduce"];
    private static readonly HashSet<string> Boolean = ["and", "or", "!", "!!"];

    public static void Check(JsonNode rule, CommandSchema schema)
    {
        var kind = Infer(rule, schema);
        if (kind is not null and not FieldKind.Boolean)
        {
            throw new PolicyCompileException(PolicyErrorCodes.TypeError, $"a condition must be boolean, this one is {kind}");
        }
    }

    private static FieldKind? Infer(JsonNode? node, CommandSchema schema)
    {
        switch (node)
        {
            case null:
                return null;
            case JsonValue v:
                return v.GetValueKind() switch
                {
                    JsonValueKind.String => FieldKind.Text,
                    JsonValueKind.Number => FieldKind.Number,
                    JsonValueKind.True or JsonValueKind.False => FieldKind.Boolean,
                    _ => null,
                };
            case JsonArray a:
                foreach (var item in a)
                {
                    Infer(item, schema);
                }

                return FieldKind.Array;
            case JsonObject o when o.Count == 1:
                var (op, arg) = o.First();
                var args = arg is JsonArray list ? list.ToList() : [arg];
                return InferOperation(op, args, schema);
            default:
                throw new PolicyCompileException(PolicyErrorCodes.ParseError, $"not a JsonLogic operation: {node.ToJsonString()}");
        }
    }

    private static FieldKind? InferOperation(string op, List<JsonNode?> args, CommandSchema schema)
    {
        if (op == "var")
        {
            var path = args.Count > 0 && args[0] is JsonValue p ? p.GetValue<string>() : "";
            if (!schema.Fields.TryGetValue(path, out var field))
            {
                throw new PolicyCompileException(PolicyErrorCodes.UnknownField, $"'{path}' is not a field of {schema.CommandType}");
            }

            return field.Kind == FieldKind.WholeNumber ? FieldKind.Number : field.Kind;
        }

        if (Scoped.Contains(op))
        {
            Infer(args.FirstOrDefault(), schema);
            return op is "some" or "all" or "none" ? FieldKind.Boolean : null;
        }

        var kinds = args.Select(a => Infer(a, schema)).ToList();

        if (Ordering.Contains(op))
        {
            foreach (var k in kinds)
            {
                if (k is not null && k != FieldKind.Number)
                {
                    throw new PolicyCompileException(PolicyErrorCodes.TypeError, $"'{op}' compares numbers, got {k}");
                }
            }

            return FieldKind.Boolean;
        }

        if (Equality.Contains(op))
        {
            if (kinds.Count == 2 && kinds[0] is { } l && kinds[1] is { } r && l != r)
            {
                throw new PolicyCompileException(PolicyErrorCodes.TypeError, $"'{op}' compares {l} with {r}");
            }

            return FieldKind.Boolean;
        }

        if (Arithmetic.Contains(op))
        {
            return FieldKind.Number;
        }

        return Boolean.Contains(op) ? FieldKind.Boolean : null;
    }
}
