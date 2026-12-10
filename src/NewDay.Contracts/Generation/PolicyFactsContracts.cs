using System.Text.Json.Nodes;
using NewDay.Kernel;

namespace NewDay.Contracts;

/// <summary>
/// The contracts of derived policy facts (docs/specs/policy-order-totals.md decision 1, "One contract"): each facts
/// record's JSON Schema under its contract name (OpenAPI <c>components.schemas</c>), and the UI metadata's
/// <c>policyFacts</c> list (the record, its module, labels, the commands that declare it and its schema), from which
/// <c>tools/system-docs.py</c> renders the reference's Policy facts page. The rule editor and MCP read the same.
/// </summary>
internal static class PolicyFactsContracts
{
    /// <summary>The value for a catalog without policy facts.</summary>
    public const string Empty = """{"policyFacts":[],"schemas":{}}""";

    /// <summary>The facts records and their schemas, as compact JSON; problems are added to <paramref name="problems"/>.</summary>
    public static string Build(ModuleCatalog catalog, List<string> problems)
    {
        var list = new JsonArray();
        var schemas = new JsonObject();
        foreach (var group in catalog.PolicyFactsDeclarations.GroupBy(d => d.ContractName, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            var first = group.First();
            var schema = ContractSet.Root(MoneyHints(SchemaGenerator.Generate(first.FactsType, problems), first.FactsType), first.FactsType, group.Key, first.Module);
            schemas[group.Key] = schema;
            list.Add(new JsonObject
            {
                ["name"] = group.Key,
                ["module"] = first.Module,
                ["labels"] = SchemaGenerator.ToJson(SchemaGenerator.TypeLabels(first.FactsType)),
                ["commands"] = new JsonArray([.. group
                    .Select(d => catalog.CommandName(d.CommandType) ?? ContractNameAttribute.Of(d.CommandType) ?? d.CommandType.Name)
                    .Distinct(StringComparer.Ordinal)
                    .Order(StringComparer.Ordinal)
                    .Select(n => (JsonNode)n)]),
                ["schema"] = schema.DeepClone(),
            });
        }

        return list.Count == 0 ? Empty : new JsonObject { ["policyFacts"] = list, ["schemas"] = schemas }.ToJsonString();
    }

    /// <summary>
    /// The money hints commands get (<see cref="CommandUiHints"/>): <c>x-money</c> and <c>x-currency-field</c> on each
    /// <c>[Money]</c> member. The catalog already checked that the currency member exists (decision 1).
    /// </summary>
    private static JsonObject MoneyHints(JsonObject schema, Type factsType)
    {
        if (schema["properties"] is not JsonObject properties)
        {
            return schema;
        }

        foreach (var property in ContractJson.Options.GetTypeInfo(factsType).Properties)
        {
            if (properties[property.Name] is JsonObject member
                && SchemaGenerator.MemberAttributes(property).OfType<MoneyAttribute>().FirstOrDefault() is { } money)
            {
                member[CommandUiHints.Money] = true;
                if (money.CurrencyField is { } currency)
                {
                    member[CommandUiHints.CurrencyField] = currency;
                }
            }
        }

        return schema;
    }
}
