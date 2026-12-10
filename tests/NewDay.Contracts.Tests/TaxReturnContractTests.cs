using System.Text.Json.Nodes;
using NewDay.Kernel;
using static NewDay.Contracts.Tests.JsonRead;

namespace NewDay.Contracts.Tests;

/// <summary>
/// Spec slice-3/tax-returns K61: the shipped distribution's contracts, generated from the C# records (design rule 5),
/// carry <c>vat.file-return</c> and <c>vat.amend-return</c> as commands and MCP tools with English and Estonian labels
/// on the command and every field; <c>vat.record-filing-result</c> carries no scope and is internal (only the filing worker runs it);
/// the vat events are in the catalogue.
/// </summary>
public sealed class TaxReturnContractTests
{
    private static ContractSet Shipped() => ContractSet.Generate(ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules()))
        .WithCommandScopes(global::NewDay.Host.Identity.ScopeCatalog.Default.ScopeFor);

    private static JsonObject Command(string name) =>
        Arr(Shipped().ToUiMetadata()["commands"]).Select(Obj).SingleOrDefault(c => Str(c["name"]) == name) ?? throw new Xunit.Sdk.XunitException($"No generated command {name}.");

    [Theory]
    [InlineData("vat.file-return", "vat_file_return")]
    [InlineData("vat.amend-return", "vat_amend_return")]
    public void K61_filing_and_amending_are_commands_and_MCP_tools_with_the_fields_of_the_spec(string name, string tool)
    {
        var contract = Shipped().FindCommand(name);

        Assert.NotNull(contract);
        Assert.Equal(tool, contract.ToolName);
        var schema = contract.ToolInputSchema();
        // Amended by docs/specs/issued-numbers-and-annex-warnings.md IN61 (#410): the optional confirmedWarnings.
        Assert.Equal(["channel", "commandId", "confirmedWarnings", "expectedHash", "periodStart", "returnCode"], Keys(schema["properties"]));
        Assert.Equal(["commandId", "periodStart", "returnCode"], Strings(schema["required"]).Order(StringComparer.Ordinal));
        ProviderSchema.AssertSafe(schema, contract.ToolName);
    }

    [Theory]
    [InlineData("vat.file-return")]
    [InlineData("vat.amend-return")]
    public void K61_the_command_and_every_field_are_labelled_in_English_and_Estonian_and_need_vat_file(string name)
    {
        var command = Command(name);

        Assert.False(string.IsNullOrWhiteSpace(Str(Obj(command["labels"])["en"])));
        Assert.False(string.IsNullOrWhiteSpace(Str(Obj(command["labels"])["et"])));
        Assert.All(Arr(command["fields"]).Select(Obj), f =>
        {
            Assert.False(string.IsNullOrWhiteSpace(Str(Obj(f["labels"])["en"])), $"{name}.{Str(f["path"])} has no English label.");
            Assert.False(string.IsNullOrWhiteSpace(Str(Obj(f["labels"])["et"])), $"{name}.{Str(f["path"])} has no Estonian label.");
        });
        Assert.Equal(["vat.file"], Strings(command["scopes"]));
    }

    [Fact]
    public void K61_recording_a_filing_result_has_no_scope_and_is_offered_by_no_surface()
    {
        // No scope covers it (K62); since slice-4/internal-commands IC1 and IC2 it is an internal command, so neither the
        // UI metadata nor the MCP tools list it: only the filing worker, calling the kernel directly, runs it.
        Assert.Null(global::NewDay.Host.Identity.ScopeCatalog.Default.ScopeFor("vat.record-filing-result"));
        Assert.DoesNotContain(Arr(Shipped().ToUiMetadata()["commands"]).Select(Obj), c => Str(c["name"]) == "vat.record-filing-result");
        Assert.DoesNotContain("vat_record_filing_result", Shipped().ToMcpTools().ToJsonString(), StringComparison.Ordinal);
    }

    [Fact]
    public void K61_the_vat_events_are_in_the_catalogue()
    {
        var events = Arr(Shipped().ToUiMetadata()["events"]).Select(Obj).Select(e => Str(e["name"])).ToHashSet(StringComparer.Ordinal);

        Assert.Superset(new HashSet<string>(StringComparer.Ordinal) { "vat.return-filed", "vat.return-amended", "vat.filing-result-recorded", "vat.amendment-due", "vat.amendment-not-needed" }, events);
    }

    [Fact]
    public void DF30_posting_a_pending_reversal_is_internal_and_its_event_is_in_the_catalogue()
    {
        // [SCENARIO] DF30 (spec durable-filing-answer, #312): no scope, no surface; the pending event is shipped.
        var shipped = Shipped();
        var events = Arr(shipped.ToUiMetadata()["events"]).Select(Obj).Select(e => Str(e["name"])).ToHashSet(StringComparer.Ordinal);

        Assert.Contains("vat.settlement-reversal-pending", events);
        Assert.Null(global::NewDay.Host.Identity.ScopeCatalog.Default.ScopeFor("vat.post-settlement-reversal"));
        Assert.DoesNotContain(Arr(shipped.ToUiMetadata()["commands"]).Select(Obj), c => Str(c["name"]) == "vat.post-settlement-reversal");
        Assert.DoesNotContain("vat_post_settlement_reversal", shipped.ToMcpTools().ToJsonString(), StringComparison.Ordinal);
    }
}
