using NewDay.Kernel;
using static NewDay.Contracts.Tests.JsonRead;

namespace NewDay.Contracts.Tests;

/// <summary>
/// Spec services J61 and J63: the shipped distribution's contracts carry the calendar, resource, project and entry
/// commands, generated from the C# records (design rule 5), as MCP tools with provider-safe schemas and UI metadata with
/// English and Estonian labels; the checked-in <c>contracts/</c> files are what CI compares (<see cref="ContractDriftTests"/>).
/// </summary>
public sealed class ProjectContractTests
{
    private static readonly string[] Commands =
    [
        "calendar.create",
        "calendar.update",
        "resource.create",
        "resource.update",
        "resource.set-price",
        "project.create",
        "project.update",
        "project.complete-milestone",
        "project.set-posting-setup",
        "project.invoice-time-and-expenses",
        "project.invoice-billing-plan",
        "project.post-wip",
        "project-entry.record-time",
        "project-entry.record-expense",
        "project-entry.approve",
        "project-entry.reject",
        "project-entry.reverse",
        "project.set-billing-settings", // #508
        "project.set-invoice-line-person", // #508
        "resource-role.create", // #508
        "resource-role.update", // #508
    ];

    private static ContractSet Shipped() => ContractSet.Generate(ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules()));

    [Theory]
    [InlineData("calendar.create", "calendar_create")]
    [InlineData("resource.create", "resource_create")]
    [InlineData("project.create", "project_create")]
    [InlineData("project-entry.record-time", "project_entry_record_time")]
    [InlineData("project-entry.approve", "project_entry_approve")]
    [InlineData("project.invoice-time-and-expenses", "project_invoice_time_and_expenses")]
    [InlineData("project.post-wip", "project_post_wip")]
    public void J61_the_distribution_ships_each_command_as_an_MCP_tool(string contract, string tool)
    {
        var command = Shipped().FindCommand(contract);

        Assert.NotNull(command);
        Assert.Equal(tool, command.ToolName);
        Assert.Equal(contract, Shipped().FindCommand(tool)?.Name);
    }

    [Fact]
    public void J61_every_project_tool_schema_is_provider_safe()
    {
        var contracts = Shipped();

        foreach (var name in Commands)
        {
            var command = contracts.FindCommand(name);
            Assert.True(command is not null, $"The distribution must ship {name}.");
            ProviderSchema.AssertSafe(command!.ToolInputSchema(), command.ToolName);
        }
    }

    [Fact]
    public void J63_the_record_time_tool_has_what_an_agent_fills_and_billable_is_optional()
    {
        // [SCENARIO] J63: Claude records "6.5 h for Mari on WEB-1 analysis on 2 Nov" from the schema alone.
        var schema = Shipped().FindCommand("project-entry.record-time")!.ToolInputSchema();

        Assert.Equal(
            new[] { "billable", "commandId", "date", "description", "entryId", "hours", "projectCode", "resourceId", "taskCode" },
            Keys(schema["properties"]));
        Assert.Equal(
            new[] { "commandId", "date", "description", "entryId", "hours", "projectCode", "resourceId", "taskCode" },
            Strings(schema["required"]).Order(StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public void J61_the_billing_tool_requires_the_project_the_dates_and_leaves_the_entries_optional()
    {
        var schema = Shipped().FindCommand("project.invoice-time-and-expenses")!.ToolInputSchema();

        Assert.Equal(
            new[] { "commandId", "postingDate", "projectCode", "upTo" },
            Strings(schema["required"]).Order(StringComparer.Ordinal).ToArray());
        Assert.Contains("entryIds", Keys(schema["properties"]));
    }

    [Fact]
    public void J61_the_ui_metadata_labels_every_command_in_english_and_estonian()
    {
        var metadata = Shipped().ToUiMetadata();
        var commands = Arr(metadata["commands"]).Select(Obj).ToDictionary(c => Str(c["name"]), StringComparer.Ordinal);

        foreach (var name in Commands)
        {
            Assert.True(commands.ContainsKey(name), $"UI metadata must list {name}.");
            var labels = Obj(commands[name]["labels"]);
            Assert.False(string.IsNullOrWhiteSpace(Str(labels["en"])), $"{name} needs an English label.");
            Assert.False(string.IsNullOrWhiteSpace(Str(labels["et"])), $"{name} needs an Estonian label.");
        }

        Assert.Equal("Record time", Str(Obj(commands["project-entry.record-time"]["labels"])["en"]));
        Assert.Equal("Registreeri aeg", Str(Obj(commands["project-entry.record-time"]["labels"])["et"]));
    }

    [Fact]
    public void J61_the_project_events_are_in_the_contracts()
    {
        var metadata = Shipped().ToUiMetadata();
        var events = Arr(metadata["events"]).Select(e => Str(Obj(e)["name"])).ToArray();

        Assert.Contains("project-entry.time-recorded", events);
        Assert.Contains("project.invoiced", events);
        Assert.Contains("project.wip-posted", events);
    }
}
