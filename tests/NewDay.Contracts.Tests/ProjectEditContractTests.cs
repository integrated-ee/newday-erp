using System.Text.Json.Nodes;
using NewDay.Kernel;
using static NewDay.Contracts.Tests.JsonRead;

namespace NewDay.Contracts.Tests;

/// <summary>
/// Spec services J75–J76 (#352) on the generated UI metadata, which is exactly what the web app gets from
/// <c>GET /contracts</c>: the project record carries every list <c>project.update</c> takes, in the command's line shapes,
/// and its <i>Edit</i> action prefills all of them, so "Change project" opens showing the project as it is instead of
/// empty grids that the server reads as "remove every task" (<c>project.tasks-required</c>).
/// </summary>
public sealed class ProjectEditContractTests
{
    private static JsonObject Ui() => ContractSet.Generate(ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules())).ToUiMetadata();

    private static JsonObject ProjectRecord(JsonObject ui) => Arr(ui["records"]).Select(Obj).Single(r => Str(r["entity"]) == "project");

    private static JsonObject Field(JsonObject owner, string name)
    {
        var field = Arr(owner["fields"]).Select(Obj).SingleOrDefault(f => Str(f["name"]) == name);
        Assert.True(field is not null, $"The project record must have the field '{name}'; it has {string.Join(", ", Arr(owner["fields"]).Select(f => Str(Obj(f)["name"])))}.");
        return field!;
    }

    private static JsonObject UpdateCommand(JsonObject ui) => Arr(ui["commands"]).Select(Obj).Single(c => Str(c["name"]) == "project.update");

    /// <summary>The command's field paths (<c>name</c>, <c>budget[].resourceId</c>, …) as the generated metadata lists them.</summary>
    private static string[] CommandPaths(JsonObject command) => [.. Arr(command["fields"]).Select(f => Str(Obj(f)["path"]))];

    private static JsonObject Edit(JsonObject ui)
    {
        var edit = Arr(ProjectRecord(ui)["actions"]).Select(Obj).SingleOrDefault(a => Str(a["command"]) == "project.update");
        Assert.True(edit is not null, "The project record must offer Edit (project.update).");
        return edit!;
    }

    [Fact]
    public void J76_edit_prefills_every_list_both_dates_the_name_and_the_version()
    {
        // [SCENARIO] J76: Villem's WEB-1 opened with empty grids and dates because the prefill named only projectCode,
        // name and expectedVersion. Each list and date comes from the record's field of the same name.
        var prefill = Obj(Edit(Ui())["prefill"]);

        Assert.Equal(
            new SortedDictionary<string, string>(StringComparer.Ordinal)
            {
                ["projectCode"] = "$self",
                ["name"] = "name",
                ["tasks"] = "tasks",
                ["budget"] = "budget",
                ["billingPlan"] = "billingPlan",
                ["resourcePrices"] = "resourcePrices",
                ["dimensions"] = "dimensions",
                ["startDate"] = "startDate",
                ["endDate"] = "endDate",
                ["expectedVersion"] = "$version",
            },
            new SortedDictionary<string, string>(prefill.ToDictionary(p => p.Key, p => Str(p.Value)), StringComparer.Ordinal));
    }

    [Fact]
    public void J76_every_prefill_source_is_a_record_field_and_every_target_a_command_field()
    {
        // A source the record does not have prefills nothing (silently); a target the command does not have is dropped.
        var ui = Ui();
        var record = ProjectRecord(ui);
        var recordFields = Arr(record["fields"]).Select(f => Str(Obj(f)["name"])).ToHashSet(StringComparer.Ordinal);
        var commandFields = CommandPaths(UpdateCommand(ui)).Where(p => !p.Contains('[', StringComparison.Ordinal)).ToHashSet(StringComparer.Ordinal);

        foreach (var (target, source) in Obj(Edit(ui)["prefill"]))
        {
            Assert.True(commandFields.Contains(target), $"Prefill target '{target}' is not a field of project.update.");
            var from = Str(source);
            Assert.True(from.StartsWith('$') || recordFields.Contains(from), $"Prefill source '{from}' (for '{target}') is not a field of the project record.");
        }
    }

    [Theory]
    [InlineData("tasks")]
    [InlineData("budget")]
    [InlineData("billingPlan")]
    [InlineData("resourcePrices")]
    [InlineData("dimensions")]
    public void J75_each_list_on_the_record_has_every_line_field_the_command_takes(string list)
    {
        // [SCENARIO] J75/J76: the prefill copies a line field by name, so a line field of project.update that the record
        // line lacks (e.g. the budget line's resourceId today) would reach the server missing: a budget line without its
        // resource, or a refusal, instead of the line as it is.
        var ui = Ui();
        var lines = Field(ProjectRecord(ui), list);
        Assert.Equal("lines", Str(lines["type"]));
        var recordLineFields = Arr(lines["fields"]).Select(f => Str(Obj(f)["name"])).ToHashSet(StringComparer.Ordinal);
        var prefix = list + "[].";
        var commandLineFields = CommandPaths(UpdateCommand(ui))
            .Where(p => p.StartsWith(prefix, StringComparison.Ordinal))
            .Select(p => p[prefix.Length..])
            .Where(p => !p.Contains('.', StringComparison.Ordinal) && !p.Contains('[', StringComparison.Ordinal))
            .ToArray();

        Assert.NotEmpty(commandLineFields);
        Assert.All(commandLineFields, f => Assert.True(recordLineFields.Contains(f), $"The record's {list} lines lack '{f}', which project.update takes."));
    }

    [Theory]
    [InlineData("budget")]
    [InlineData("resourcePrices")]
    public void J75_the_resource_on_a_record_line_is_a_reference_to_resource(string list)
    {
        // [SCENARIO] J75/J77: the record line's resource is a reference ({ id, label }), so the form shows "Mari Maasikas"
        // and sends R1's id.
        var resource = Arr(Field(ProjectRecord(Ui()), list)["fields"]).Select(Obj).SingleOrDefault(f => Str(f["name"]) == "resourceId");

        Assert.True(resource is not null, $"The record's {list} lines must carry resourceId.");
        Assert.Equal("reference", Str(resource!["type"]));
        Assert.Equal("resource", Str(Obj(resource["reference"])["entity"]));
        Assert.Equal(("Resource", "Ressurss"), (Str(Obj(resource["label"])["en"]), Str(Obj(resource["label"])["et"])));
    }

    [Fact]
    public void J75_the_record_lists_resource_prices_and_dimensions_with_en_and_et_labels()
    {
        var record = ProjectRecord(Ui());

        var prices = Field(record, "resourcePrices");
        var dimensions = Field(record, "dimensions");

        Assert.Equal(("Resource prices", "Ressursside hinnad"), (Str(Obj(prices["label"])["en"]), Str(Obj(prices["label"])["et"])));
        Assert.Equal(("Dimensions", "Dimensioonid"), (Str(Obj(dimensions["label"])["en"]), Str(Obj(dimensions["label"])["et"])));
        Assert.Equal(["dimension", "value"], Arr(dimensions["fields"]).Select(f => Str(Obj(f)["name"])).Order(StringComparer.Ordinal).ToArray());
        foreach (var field in Arr(prices["fields"]).Concat(Arr(dimensions["fields"])).Select(Obj))
        {
            Assert.False(string.IsNullOrWhiteSpace(Str(Obj(field["label"])["et"])), $"{Str(field["name"])} needs an Estonian label.");
        }
    }

    [Fact]
    public void J75_the_record_keeps_its_dates_tasks_budget_and_billing_plan_fields()
    {
        // The dates were already on the record; Edit simply never copied them. Pinned so a reshaped record cannot drop them.
        var record = ProjectRecord(Ui());

        Assert.Equal("date", Str(Field(record, "startDate")["type"]));
        Assert.Equal("date", Str(Field(record, "endDate")["type"]));
        foreach (var list in new[] { "tasks", "budget", "billingPlan" })
        {
            Assert.Equal("lines", Str(Field(record, list)["type"]));
        }
    }
}
