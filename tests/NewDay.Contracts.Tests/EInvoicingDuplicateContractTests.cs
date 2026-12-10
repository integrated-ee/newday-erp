using NewDay.Host.Identity;
using NewDay.Kernel;
using static NewDay.Contracts.Tests.JsonRead;

namespace NewDay.Contracts.Tests;

/// <summary>Spec e-invoicing N88 (#289): the duplicate commands and events in the shipped contracts, and their scopes.</summary>
public sealed class EInvoicingDuplicateContractTests
{
    private static ContractSet Shipped() => ContractSet.Generate(ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules()));

    [Fact]
    public void N88_accept_duplicate_is_a_tool_with_english_and_estonian_labels()
    {
        // [SCENARIO] N88
        var contracts = Shipped();
        var command = contracts.FindCommand("e-invoice.accept-duplicate");

        Assert.True(command is not null, "The distribution must ship e-invoice.accept-duplicate.");
        Assert.False(command!.Internal);
        Assert.Equal("e-invoicing", command.Module);
        ProviderSchema.AssertSafe(command.ToolInputSchema(), command.ToolName);
        Assert.Contains(command.ToolName, Arr(contracts.ToMcpTools()["tools"]).Select(t => Str(Obj(t)["name"])));
        var ui = Arr(contracts.ToUiMetadata()["commands"]).Select(Obj).Single(c => Str(c["name"]) == "e-invoice.accept-duplicate");
        Assert.Equal("Receive duplicate anyway", Str(Obj(ui["labels"])["en"]));
        Assert.False(string.IsNullOrWhiteSpace(Str(Obj(ui["labels"])["et"])));
        var inbound = Assert.Single(command.Fields, f => f.Path == "inboundId");
        Assert.Equal("inbound-e-invoice", inbound.Reference);
    }

    [Fact]
    public void N88_record_duplicate_is_internal_and_in_neither_MCP_nor_UI_metadata()
    {
        // [SCENARIO] N82/N88
        var contracts = Shipped();
        var command = contracts.FindCommand("e-invoice.record-duplicate");

        Assert.True(command is not null, "The distribution must register e-invoice.record-duplicate.");
        Assert.True(command!.Internal);
        Assert.DoesNotContain(command.ToolName, Arr(contracts.ToMcpTools()["tools"]).Select(t => Str(Obj(t)["name"])));
        Assert.DoesNotContain("e-invoice.record-duplicate", Arr(contracts.ToUiMetadata()["commands"]).Select(c => Str(Obj(c)["name"])));
    }

    [Fact]
    public void N88_the_duplicate_events_are_in_the_contracts()
    {
        // [SCENARIO] N88
        var events = Arr(Shipped().ToUiMetadata()["events"]).Select(e => Str(Obj(e)["name"])).ToArray();

        Assert.Contains("e-invoice.duplicate-received", events);
        Assert.Contains("e-invoice.duplicate-accepted", events);
    }

    [Theory]
    [InlineData("e-invoice.accept-duplicate", "e-invoice.inbound")]
    [InlineData("e-invoice.record-duplicate", null)]
    public void N88_scopes(string command, string? scope)
    {
        // [SCENARIO] N88: the internal command has no scope, so no token can run it.
        Assert.Equal(scope, ScopeCatalog.Default.ScopeFor(command));
    }
}
