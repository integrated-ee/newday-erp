using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using NewDay.Kernel;
using static NewDay.Contracts.Tests.JsonRead;

namespace NewDay.Contracts.Tests;

/// <summary>
/// docs/specs/explain-palette-et.md decision 7b, E39 and E40 (#947): what an approval shows of an event and what a history
/// shows of a record is named in English and Estonian, in labels written on the C# record. The members that have none yet
/// stand by name in <c>field-label-gaps.txt</c>, which may only get shorter. No Docker.
/// </summary>
public sealed class FieldLabelTests
{
    private const string GapsFile = "tests/NewDay.Contracts.Tests/field-label-gaps.txt";

    /// <summary>How many gaps the file may hold: lower it when labels close some. It never goes up; a new member gets its labels.</summary>
    private const int MostGaps = 1903;

    private static readonly Lazy<ModuleCatalog> Catalog = new(() => ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules()));

    private static readonly Lazy<JsonObject> Metadata = new(() => ContractSet.Generate(Catalog.Value).ToUiMetadata());

    [Fact]
    public void E39_every_member_of_an_event_has_both_labels_on_its_record_but_the_known_gaps()
    {
        // Read from the records, not from the metadata: there a member without an English label gets its own name as one,
        // and the kernel's events have no members.
        var missing = Catalog.Value.Events.Concat(Catalog.Value.KernelEvents)
            .SelectMany(e => Unlabelled(e.Key, "", []).Select(path => $"{e.Value}: {path}"))
            .ToHashSet(StringComparer.Ordinal);
        var gaps = File.ReadAllLines(Path.Combine(ContractSnapshots.RepoRoot, GapsFile)).Where(l => l.Length > 0).ToArray();

        var unknown = missing.Except(gaps, StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();
        var closed = gaps.Except(missing, StringComparer.Ordinal).ToArray();

        Assert.True(unknown.Length == 0, "Event members without [Label(\"en\", ...), Label(\"et\", ...)]:" + Environment.NewLine + string.Join(Environment.NewLine, unknown));
        Assert.True(closed.Length == 0, $"No longer a gap, take these lines out of {GapsFile}:" + Environment.NewLine + string.Join(Environment.NewLine, closed));
        Assert.True(gaps.Length <= MostGaps, $"{GapsFile} may only get shorter: it holds {gaps.Length} members, at most {MostGaps} are allowed.");
        Assert.Equal(gaps.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal), gaps);
    }

    [Fact]
    public void E40_every_field_that_a_record_shows_has_an_estonian_label()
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
    public void E39_a_member_is_named_in_both_languages(string name, string path, string english, string estonian)
    {
        var schema = Obj(Arr(Metadata.Value["events"]).Select(Obj).Single(e => Str(e["name"]) == name)["schema"]);
        foreach (var step in path.Split('.'))
        {
            var member = Obj(Obj(schema["properties"])[step.Replace("[]", "", StringComparison.Ordinal)]);
            schema = member["items"] is JsonObject items && step.EndsWith("[]", StringComparison.Ordinal) ? items : member;
        }

        Assert.Equal((english, estonian), (Str(schema["x-labels"]?["en"]), Str(schema["x-labels"]?["et"])));
    }

    /// <summary>The paths of the members without a written English or Estonian label, e.g. <c>lines[].amount</c>.</summary>
    private static IEnumerable<string> Unlabelled(Type type, string at, Type[] above)
    {
        foreach (var member in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            if (member.GetIndexParameters().Length > 0 || member.GetCustomAttribute<JsonIgnoreAttribute>() is { Condition: JsonIgnoreCondition.Always })
            {
                continue;
            }

            var parameter = type.GetConstructors().SelectMany(c => c.GetParameters()).FirstOrDefault(p => p.Name == member.Name);
            var written = member.GetCustomAttributes<LabelAttribute>().Concat(parameter?.GetCustomAttributes<LabelAttribute>() ?? [])
                .Where(l => !string.IsNullOrWhiteSpace(l.Text)).Select(l => l.Language).ToHashSet(StringComparer.Ordinal);
            var path = at + JsonNamingPolicy.CamelCase.ConvertName(member.Name);
            if (!written.Contains("en") || !written.Contains("et"))
            {
                yield return path;
            }

            // A map of the company's own values (custom fields) has no members of its own.
            var (inner, steps) = Inner(member.PropertyType);
            if (inner.IsEnum || typeof(System.Collections.IEnumerable).IsAssignableFrom(inner) || inner == type || above.Contains(inner) || inner.Assembly.GetName().Name?.StartsWith("NewDay", StringComparison.Ordinal) != true)
            {
                continue;
            }

            foreach (var nested in Unlabelled(inner, path + steps + ".", [.. above, type]))
            {
                yield return nested;
            }
        }
    }

    /// <summary>What a member holds: the item of a list or the value of a map (a <c>[]</c> step each), or the type itself.</summary>
    private static (Type Type, string Steps) Inner(Type type)
    {
        if (Nullable.GetUnderlyingType(type) is { } value)
        {
            return Inner(value);
        }

        var item = type.IsArray ? type.GetElementType()
            : type.IsGenericType && type.Namespace?.StartsWith("System.Collections", StringComparison.Ordinal) == true ? type.GetGenericArguments()[^1]
            : null;
        return item is null ? (type, "") : (Inner(item).Type, "[]" + Inner(item).Steps);
    }
}
