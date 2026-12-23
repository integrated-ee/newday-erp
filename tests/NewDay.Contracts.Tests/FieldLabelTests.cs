using System.Text.Json.Nodes;
using NewDay.Kernel;
using static NewDay.Contracts.Tests.JsonRead;

namespace NewDay.Contracts.Tests;

/// <summary>
/// docs/specs/explain-palette-et.md decision 7b, E36 and E37 (#947): what an approval shows of an event and what a history
/// shows of a record is named in English and Estonian. The members of the events of the modules in <see cref="Gaps"/> are
/// not labelled yet; their number may only fall. No Docker.
/// </summary>
public sealed class FieldLabelTests
{
    /// <summary>
    /// Per module, how many members of its events (nested ones included, counted per event) have no Estonian label. A new
    /// member needs a label, so no number rises; when labels are added the number goes down here, and at 0 the module goes.
    /// </summary>
    private static readonly Dictionary<string, int> Gaps = new(StringComparer.Ordinal)
    {
        ["bank"] = 178,
        ["contracts"] = 33,
        ["crm"] = 100,
        ["documents"] = 67,
        ["e-invoicing"] = 295,
        ["inbox"] = 30,
        ["inventory"] = 248,
        ["ledger"] = 42,
        ["manufacturing"] = 551,
        ["orders"] = 420,
        ["payments"] = 72,
        ["planning"] = 61,
        ["projects"] = 76,
        ["reporting"] = 10,
        ["sales-assistant"] = 67,
        ["tax-returns"] = 202,
    };

    private static readonly Lazy<JsonObject> Metadata = new(() =>
        ContractSet.Generate(ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules())).ToUiMetadata());

    [Fact]
    public void E36_every_member_of_an_event_has_an_estonian_label_but_the_known_gaps()
    {
        var missing = Arr(Metadata.Value["events"]).Select(Obj)
            .SelectMany(e => Unlabelled(Obj(e["schema"]), "").Select(path => (Module: Str(e["module"]), Member: $"{Str(e["name"])}: {path}")))
            .ToLookup(m => m.Module, m => m.Member, StringComparer.Ordinal);

        var wrong = missing.Select(m => m.Key).Union(Gaps.Keys, StringComparer.Ordinal).Order(StringComparer.Ordinal)
            .Select(module => (Module: module, Known: Gaps.GetValueOrDefault(module), Members: missing[module].ToArray()))
            .Where(m => m.Members.Length != m.Known || m.Known == 0 && Gaps.ContainsKey(m.Module))
            .Select(m => m.Members.Length > m.Known
                ? $"{m.Module}: {m.Members.Length} members without [Label(\"et\", ...)], {m.Known} known. Label the new one. All: {string.Join("; ", m.Members)}"
                : $"{m.Module}: {m.Members.Length} members without a label, {m.Known} known. Lower the number (or take the module out at 0).")
            .ToArray();

        Assert.True(wrong.Length == 0, string.Join(Environment.NewLine, wrong));
    }

    [Fact]
    public void E37_every_field_that_a_record_shows_has_an_estonian_label()
    {
        var missing = Arr(Metadata.Value["records"]).Select(Obj)
            .SelectMany(r => Arr(r["fields"]).Select(Obj)
                .Where(f => (bool?)f["hints"]?["hidden"] != true && string.IsNullOrWhiteSpace((string?)f["label"]?["et"]))
                .Select(f => $"{Str(r["entity"])}.{Str(f["name"])}"))
            .ToArray();

        Assert.True(missing.Length == 0, "Record fields without [Label(\"et\", ...)]: " + string.Join(", ", missing));
    }

    [Theory]
    [InlineData("sales.invoice-posted", "dueDate", "Due date", "Maksetähtaeg")]
    [InlineData("sales.invoice-posted", "lines[].taxRate", "Tax rate (%)", "Maksumäär (%)")]
    [InlineData("purchase.invoice-posted", "taxLines[].base", "Tax base", "Maksustatav summa")]
    [InlineData("account.created", "cash", "Cash account", "Rahakonto")]
    [InlineData("currency.exchange-rate-set", "rate", "Rate", "Kurss")]
    public void E36_a_member_is_named_in_both_languages(string name, string path, string english, string estonian)
    {
        var schema = Obj(Arr(Metadata.Value["events"]).Select(Obj).Single(e => Str(e["name"]) == name)["schema"]);
        foreach (var step in path.Split('.'))
        {
            var member = Obj(Obj(schema["properties"])[step.Replace("[]", "", StringComparison.Ordinal)]);
            schema = member["items"] is JsonObject items && step.EndsWith("[]", StringComparison.Ordinal) ? items : member;
        }

        Assert.Equal((english, estonian), (Str(schema["x-labels"]?["en"]), Str(schema["x-labels"]?["et"])));
    }

    /// <summary>The paths of the members without an Estonian label, e.g. <c>lines[].amount</c>.</summary>
    private static IEnumerable<string> Unlabelled(JsonObject schema, string at)
    {
        if (schema["properties"] is JsonObject members)
        {
            foreach (var (name, node) in members)
            {
                var member = node as JsonObject;
                if (string.IsNullOrWhiteSpace((string?)member?["x-labels"]?["et"]))
                {
                    yield return at + name;
                }

                foreach (var path in member is null ? [] : Unlabelled(member, at + name + "."))
                {
                    yield return path;
                }
            }
        }

        if (schema["items"] is JsonObject item)
        {
            foreach (var path in Unlabelled(item, at.TrimEnd('.') + "[]."))
            {
                yield return path;
            }
        }
    }
}
