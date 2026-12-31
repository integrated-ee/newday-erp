using System.Text.Json.Nodes;
using NewDay.Host.Identity;
using NewDay.Kernel;
using static NewDay.Contracts.Tests.JsonRead;

namespace NewDay.Contracts.Tests;

/// <summary>
/// Spec <c>docs/specs/slice-4/internal-commands.md</c> IC1–IC3 and IC7 (#280): the commands only platform workers run are
/// internal, so no generated surface offers them; every other shipped command maps to a scope; and so the checked-in UI
/// metadata has no command without a scope. No Docker.
/// </summary>
public sealed class InternalCommandContractTests
{
    /// <summary>The commands the shipped distribution marks internal (IC1), in ordinal order.</summary>
    private static readonly string[] Internal =
    [
        "bank-import.propose",
        "countrypack.apply-additions", // #505
        "countrypack.record-additions-refusal", // #505
        "documents.record-render-failure",
        "documents.record-rendering",
        "documents.set-company-logo", // the company logo (#503, increment B), CL16
        "e-invoice.receive",
        "e-invoice.record-auto-send-refusal",
        "e-invoice.record-connection-result", // #84, decision 24
        "e-invoice.record-delivery-status",
        "e-invoice.record-delivery-unconfirmed", // #1028, decision 53
        "e-invoice.record-duplicate",
        "e-invoice.record-send-failure",
        "e-invoice.record-sent",
        "email.record-delivery-status",
        "email.record-failure",
        "email.record-sent",
        "identity.accept-invitation",
        "identity.issue-invitation-link",
        "inbox.assign-address",
        "inbox.receive",
        "inbox.record-hand-on-refusal",
        "number-series.index-prefixes", // #549, RDN78
        "vat.post-settlement-reversal",
        "vat.record-filing-result",
        "year-end.reverse-closing", // year-end close (#71, increment B), YE30
    ];

    /// <summary>The worker commands #280 marks internal (the others were internal before).</summary>
    public static TheoryData<string, string> WorkerCommands() => new()
    {
        { "documents.record-rendering", "documents_record_rendering" },
        { "documents.record-render-failure", "documents_record_render_failure" },
        { "vat.record-filing-result", "vat_record_filing_result" },
    };

    private static ContractSet Shipped() =>
        ContractSet.Generate(ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules()))
            .WithCommandScopes(ScopeCatalog.Default.ScopeFor, ScopeCatalog.Default.Labels);

    private static JsonObject CheckedIn(string file) =>
        Obj(JsonNode.Parse(File.ReadAllText(Path.Combine(ContractSnapshots.RepoRoot, "contracts", file))));

    private static string[] UiCommandNames(JsonObject metadata) => [.. Arr(metadata["commands"]).Select(Obj).Select(c => Str(c["name"]))];

    private static string[] ToolNames(JsonObject tools) => [.. Arr(tools["tools"]).Select(Obj).Select(t => Str(t["name"]))];

    private static string[] OpenApiPaths(JsonObject openApi) => [.. Obj(openApi["paths"]).Select(p => p.Key)];

    [Fact]
    public void IC1_exactly_the_worker_and_token_service_commands_are_internal()
    {
        var shipped = Shipped();

        var internals = shipped.Commands.Where(c => c.Internal).Select(c => c.Name).Order(StringComparer.Ordinal).ToArray();

        Assert.Equal(Internal, internals);
    }

    [Theory]
    [MemberData(nameof(WorkerCommands))]
    public void IC1_each_worker_command_of_280_carries_the_internal_attribute(string name, string tool)
    {
        _ = tool;
        var contract = Shipped().FindCommand(name);

        Assert.NotNull(contract);
        Assert.True(InternalCommandAttribute.IsOn(contract.CommandType), $"{contract.CommandType.Name} ({name}) must be [InternalCommand]");
        Assert.True(contract.Internal);

        // Still no scope: a worker command needs none (D45, K62 unchanged).
        Assert.Null(ScopeCatalog.Default.ScopeFor(name));
    }

    [Theory]
    [MemberData(nameof(WorkerCommands))]
    public void IC2_a_worker_command_is_in_no_generated_surface(string name, string tool)
    {
        var shipped = Shipped();

        Assert.DoesNotContain(name, UiCommandNames(shipped.ToUiMetadata()));
        var tools = shipped.ToMcpTools();
        Assert.DoesNotContain(tool, ToolNames(tools));
        Assert.DoesNotContain(name, tools.ToJsonString(), StringComparison.Ordinal);
        Assert.DoesNotContain(OpenApiPaths(shipped.ToOpenApi()), p => p.Contains(name, StringComparison.Ordinal));
    }

    [Fact]
    public void IC2_the_checked_in_contracts_list_no_internal_command()
    {
        var ui = UiCommandNames(CheckedIn("ui-metadata.json"));
        var tools = ToolNames(CheckedIn("mcp-tools.json"));
        var paths = OpenApiPaths(CheckedIn("openapi.json"));

        var leaks = Internal
            .Where(name => ui.Contains(name)
                || tools.Contains(name.Replace('.', '_').Replace('-', '_'))
                || paths.Any(p => p.Contains(name, StringComparison.Ordinal)))
            .ToArray();

        Assert.True(leaks.Length == 0, "Internal commands in the checked-in contracts: " + string.Join(", ", leaks));

        // The surfaces are not empty, so the check above has teeth.
        Assert.Contains("sales.post-invoice", ui);
        Assert.Contains("documents_request_render", tools);
        Assert.Contains("/commands/vat.file-return", paths);
    }

    [Fact]
    public void IC3_every_shipped_command_that_is_not_internal_has_a_scope()
    {
        var shipped = Shipped();

        var unscoped = shipped.Commands
            .Where(c => !c.Internal && ScopeCatalog.Default.ScopeFor(c.Name) is null)
            .Select(c => c.Name)
            .ToArray();

        Assert.True(unscoped.Length == 0, "Shipped commands with no scope that are not [InternalCommand]: " + string.Join(", ", unscoped));

        // The guard sees the whole distribution: module commands, surfaced kernel commands and the internal ones.
        var names = shipped.Commands.Select(c => c.Name).ToHashSet(StringComparer.Ordinal);
        Assert.Superset(
            new HashSet<string>(StringComparer.Ordinal) { "sales.post-invoice", "period.close", "bank-statement.import", "e-invoice.send", "documents.record-rendering", "vat.record-filing-result", "identity.invite-person" },
            names);
    }

    [Fact]
    public void IC7_every_command_of_the_checked_in_ui_metadata_lists_a_scope()
    {
        var commands = Arr(CheckedIn("ui-metadata.json")["commands"]).Select(Obj).ToArray();

        var unscoped = commands
            .Where(c => c["scopes"] is not JsonArray { Count: > 0 })
            .Select(c => Str(c["name"]))
            .ToArray();

        Assert.True(unscoped.Length == 0, "Commands of contracts/ui-metadata.json without scopes: " + string.Join(", ", unscoped));
        Assert.True(commands.Length > 100, $"The shipped metadata lists {commands.Length} commands; expected the whole distribution.");
    }
}
