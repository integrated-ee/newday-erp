using System.Text.Json.Nodes;
using NewDay.Kernel;

namespace NewDay.Contracts;

/// <summary>
/// The contracts of the decision rules (docs/specs/rule-bindings.md decision 17, erratum RBE7): each rule's request and
/// result JSON Schemas under their contract names (OpenAPI <c>components.schemas</c>), and the UI metadata's <c>rules</c>
/// list (slot, module, labels, descriptions, request, result and the providers in catalog order), from which
/// <c>tools/system-docs.py</c> renders the reference's Decision rules page.
/// </summary>
internal static class RuleContracts
{
    /// <summary>The value for a catalog without decision rules.</summary>
    public const string Empty = """{"rules":[],"schemas":{}}""";

    /// <summary>The rules and their schemas, as compact JSON; problems (e.g. a schema the exporter refuses) are added to <paramref name="problems"/>.</summary>
    public static string Build(ModuleCatalog catalog, List<string> problems)
    {
        var list = new JsonArray();
        var schemas = new JsonObject();
        foreach (var rule in catalog.DecisionRules)
        {
            var request = ContractNameAttribute.Of(rule.RequestType) ?? rule.RequestType.Name;
            var result = ContractNameAttribute.Of(rule.ResultType) ?? rule.ResultType.Name;
            schemas[request] = ContractSet.Root(SchemaGenerator.Generate(rule.RequestType, problems), rule.RequestType, request, rule.Module);
            schemas[result] = ContractSet.Root(SchemaGenerator.Generate(rule.ResultType, problems), rule.ResultType, result, rule.Module);
            list.Add(new JsonObject
            {
                ["slot"] = rule.Point.Code,
                ["module"] = rule.Module,
                ["labels"] = Texts(rule.Point.Title),
                ["descriptions"] = Texts(rule.Point.Description),
                ["request"] = request,
                ["result"] = result,
                ["providers"] = new JsonArray([.. rule.Providers.Select(p => (JsonNode)new JsonObject
                {
                    ["name"] = p.Definition.Name,
                    ["module"] = p.Module,
                    ["labels"] = Texts(p.Definition.Title),
                    ["descriptions"] = Texts(p.Definition.Description),
                })]),
            });
        }

        return list.Count == 0 ? Empty : new JsonObject { ["rules"] = list, ["schemas"] = schemas }.ToJsonString();
    }

    private static JsonObject Texts(IReadOnlyDictionary<string, string> texts) =>
        new([.. texts.OrderBy(t => t.Key == "en" ? 0 : 1).ThenBy(t => t.Key, StringComparer.Ordinal).Select(t => KeyValuePair.Create(t.Key, (JsonNode?)t.Value))]);
}
