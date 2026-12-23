using System.Text.Json.Nodes;
using NewDay.Kernel;
using static NewDay.Contracts.Tests.JsonRead;

namespace NewDay.Contracts.Tests;

/// <summary>
/// docs/specs/explain-palette-et.md decision 7a, E34 and E35 (#1022): every command and event of the shipped distribution
/// has an English and an Estonian label on its record, and the UI metadata carries the label of each, those that no
/// surface describes too, so a history, an approval or a notice never shows a contract name. No Docker.
/// </summary>
public sealed class ContractLabelTests
{
    /// <summary>
    /// The commands and events nobody meets in a history, an approval or a notice, each with the reason. Empty: every
    /// registered command and event is written to a stream or to the audit log, and both can be read.
    /// </summary>
    private static readonly Dictionary<string, string> NeverMet = new(StringComparer.Ordinal);

    private static readonly Lazy<ModuleCatalog> Catalog = new(() => ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules()));

    private static readonly Lazy<JsonObject> Metadata = new(() => ContractSet.Generate(Catalog.Value).ToUiMetadata());

    /// <summary>Every registered command and event; a command and an event may share a name (e.g. <c>standard-cost.set</c>).</summary>
    private static (string Section, string Name, Type Type)[] Registered() =>
    [
        .. Catalog.Value.Commands.Concat(Catalog.Value.KernelCommands).Select(c => ("commands", c.Value, c.Key)),
        .. Catalog.Value.Events.Concat(Catalog.Value.KernelEvents).Select(e => ("events", e.Value, e.Key)),
    ];

    [Fact]
    public void E34_every_registered_command_and_event_has_an_estonian_label_on_its_record()
    {
        var missing = Registered()
            .Where(c => !NeverMet.ContainsKey(c.Name))
            .Where(c => !Attribute.GetCustomAttributes(c.Type, typeof(LabelAttribute), inherit: false).Cast<LabelAttribute>().Any(l => l.Language == "et"))
            .Select(c => $"{c.Name} ({c.Type.Name})")
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.True(missing.Length == 0, "Commands and events without [Label(\"et\", ...)]: " + string.Join(", ", missing));
    }

    [Fact]
    public void E34_the_exceptions_are_registered_and_have_a_reason()
    {
        var registered = Registered().Select(c => c.Name).ToHashSet(StringComparer.Ordinal);

        Assert.All(NeverMet, e => Assert.True(registered.Contains(e.Key) && !string.IsNullOrWhiteSpace(e.Value), e.Key));
    }

    [Fact]
    public void E35_the_ui_metadata_has_both_labels_of_every_registered_command_and_event()
    {
        // In one place only: the entry of the command or event, or the section of those that no surface describes.
        var labels = new[] { "commands", "events" }
            .SelectMany(section => Arr(Metadata.Value[section]).Select(Obj).Select(c => (Key: (section, Str(c["name"])), Labels: Obj(c["labels"])))
                .Concat(NamedOnly(section).Select(c => (Key: (section, c.Key), Labels: Obj(c.Value)))))
            .ToDictionary(c => c.Key, c => c.Labels);

        var missing = Registered()
            .Where(c => !NeverMet.ContainsKey(c.Name))
            .Where(c => !labels.TryGetValue((c.Section, c.Name), out var texts) || string.IsNullOrWhiteSpace((string?)texts["en"]) || string.IsNullOrWhiteSpace((string?)texts["et"]))
            .Select(c => $"{c.Name} ({c.Section})")
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.True(missing.Length == 0, "Commands and events whose label the web app cannot find: " + string.Join(", ", missing));
    }

    [Theory]
    [InlineData("commands", "period.open", "Open period", "Ava periood")]
    [InlineData("events", "period.opened", "Period opened", "Periood avatud")]
    [InlineData("events", "person-data.erased", "Personal data erased", "Isikuandmed kustutatud")]
    [InlineData("commands", "schedule.record-run", "Record schedule run", "Registreeri ajakava käivitus")]
    public void E35_what_no_surface_describes_has_its_labels_and_nothing_else(string section, string name, string english, string estonian)
    {
        var texts = Obj(NamedOnly(section)[name]);

        Assert.Equal([("en", english), ("et", estonian)], texts.Select(t => (t.Key, Str(t.Value))));
    }

    [Fact]
    public void E35_an_internal_command_is_named_and_still_not_offered()
    {
        Assert.Contains("vat.record-filing-result", NamedOnly("commands").Select(c => c.Key));
        Assert.DoesNotContain("vat.record-filing-result", Arr(Metadata.Value["commands"]).Select(c => Str(Obj(c)["name"])));
    }

    private static JsonObject NamedOnly(string section) => Obj(Obj(Metadata.Value["messages"])[section]);
}
