using System.Text.Json.Nodes;
using NewDay.Host.Identity;
using NewDay.Kernel;
using static NewDay.Contracts.Tests.JsonRead;

namespace NewDay.Contracts.Tests;

/// <summary>
/// docs/specs/auto-pack-updates.md AP6 and AP61 (#505), the generated contracts of the shipped distribution: the two worker
/// commands are internal and in no surface; <c>countrypack.acknowledge-update</c> is public with scope <c>setup.admin</c>;
/// the three new events are in the catalogue with English and Estonian labels. The read's records are in SM20 and HK71.
/// No Docker.
/// </summary>
public sealed class AutoPackUpdatesContractTests
{
    private static ContractSet Shipped() =>
        ContractSet.Generate(ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules()))
            .WithCommandScopes(ScopeCatalog.Default.ScopeFor, ScopeCatalog.Default.Labels);

    private static string[] UiCommandNames(JsonObject metadata) => [.. Arr(metadata["commands"]).Select(Obj).Select(c => Str(c["name"]))];

    private static string[] ToolNames(JsonObject tools) => [.. Arr(tools["tools"]).Select(Obj).Select(t => Str(t["name"]))];

    [Theory]
    [InlineData("countrypack.apply-additions", "countrypack_apply_additions")]
    [InlineData("countrypack.record-additions-refusal", "countrypack_record_additions_refusal")]
    public void AP6_the_worker_commands_are_internal_and_in_no_generated_surface(string name, string tool)
    {
        var shipped = Shipped();
        var contract = shipped.FindCommand(name);

        Assert.NotNull(contract);
        Assert.True(contract.Internal);
        Assert.Null(ScopeCatalog.Default.ScopeFor(name));
        Assert.DoesNotContain(name, UiCommandNames(shipped.ToUiMetadata()));
        Assert.DoesNotContain(tool, ToolNames(shipped.ToMcpTools()));
        Assert.DoesNotContain(Obj(shipped.ToOpenApi()["paths"]).Select(p => p.Key), p => p.Contains(name, StringComparison.Ordinal));
    }

    [Fact]
    public void AP6_only_the_additions_command_carries_the_add_only_plan_attribute()
    {
        var marked = Shipped().Commands.Where(c => Attribute.IsDefined(c.CommandType, typeof(AddOnlyPlanAttribute))).Select(c => c.Name).ToArray();

        Assert.Equal(["countrypack.apply-additions"], marked);
    }

    [Fact]
    public void AP6_acknowledging_the_update_is_public_with_scope_setup_admin_on_every_surface()
    {
        var shipped = Shipped();
        var contract = shipped.FindCommand("countrypack.acknowledge-update");

        Assert.NotNull(contract);
        Assert.False(contract.Internal);
        Assert.Equal(NewDayScopes.SetupAdmin, ScopeCatalog.Default.ScopeFor("countrypack.acknowledge-update"));
        // The generator never lists commandId among the fields (SchemaGenerationTests).
        Assert.Equal(["packCode", "version"], contract.Fields.Select(f => f.Path).ToArray());
        Assert.Contains("countrypack.acknowledge-update", UiCommandNames(shipped.ToUiMetadata()));
        Assert.Contains("countrypack_acknowledge_update", ToolNames(shipped.ToMcpTools()));
        Assert.Equal(("Mark pack update as read", "Märgi paketi uuendus loetuks"), (contract.Labels.GetValueOrDefault("en"), contract.Labels.GetValueOrDefault("et")));
    }

    [Theory]
    [InlineData("countrypack.additions-applied")]
    [InlineData("countrypack.additions-refused")]
    [InlineData("countrypack.update-acknowledged")]
    public void AP6_the_three_events_are_in_the_catalogue_with_English_and_Estonian_labels(string name)
    {
        var contract = Assert.Single(Shipped().Events, e => e.Name == name);

        Assert.False(string.IsNullOrWhiteSpace(contract.Labels.GetValueOrDefault("en")), name + " needs an English label.");
        Assert.False(string.IsNullOrWhiteSpace(contract.Labels.GetValueOrDefault("et")), name + " needs an Estonian label.");
    }
}
