using System.Text.Json.Nodes;
using NewDay.Host.Identity;

namespace NewDay.Contracts.Tests;

/// <summary>
/// Spec <c>docs/specs/explain-palette-et.md</c> decision 10 (#244) as changed by <c>docs/specs/slice-4/internal-commands.md</c>
/// IC7 (#280): the commands no scope covers are internal now (only the platform runs them, e.g. the render worker's
/// <c>documents.record-rendering</c>; REST and MCP refuse them with <c>auth.internal-command</c>), so the shipped UI
/// metadata lists a scope for every command and the web app needs no rule for unscoped ones.
/// </summary>
public sealed class UiMetadataScopeTests
{
    private static JsonArray Commands() =>
        Assert.IsType<JsonArray>(JsonNode.Parse(File.ReadAllText(Path.Combine(ContractSnapshots.RepoRoot, "contracts", "ui-metadata.json")))!["commands"]);

    [Fact]
    public void The_shipped_metadata_lists_the_catalog_scope_of_every_command_and_no_worker_command()
    {
        var commands = Commands().Select(c => (Name: (string)c!["name"]!, Scopes: (c["scopes"] as JsonArray ?? []).Select(s => (string)s!).ToArray())).ToArray();

        Assert.All(commands, c => Assert.Equal([ScopeCatalog.Default.ScopeFor(c.Name) ?? $"no scope for {c.Name}"], c.Scopes));
        Assert.DoesNotContain(commands, c => c.Name == "documents.record-rendering");
        Assert.DoesNotContain(commands, c => c.Name == "documents.record-render-failure");
        Assert.DoesNotContain(commands, c => c.Name == "vat.record-filing-result");
    }
}
