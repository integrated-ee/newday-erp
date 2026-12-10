using NewDay.Host.Identity;
using NewDay.Kernel;
using static NewDay.Contracts.Tests.JsonRead;

namespace NewDay.Contracts.Tests;

/// <summary>
/// Spec e-invoicing N77 and N78: the server ships the e-invoicing module; its person-facing commands are REST, MCP tools
/// and UI metadata with English and Estonian labels; the commands only its workers issue are internal; scopes.
/// </summary>
public sealed class EInvoicingContractTests
{
    private static readonly string[] Public =
    [
        "e-invoice.set-up",
        "e-invoice.send",
        "e-invoice.assign-vendor",
        "e-invoice.propose-purchase-invoice",
        "e-invoice.discard-inbound",
        "e-invoice.reopen-inbound",
    ];

    private static readonly string[] Internal =
    [
        "e-invoice.record-sent",
        "e-invoice.record-send-failure",
        "e-invoice.record-auto-send-refusal",
        "e-invoice.record-delivery-status",
        "e-invoice.receive",
    ];

    private static ContractSet Shipped() => ContractSet.Generate(ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules()));

    [Fact]
    public void N77_the_server_ships_e_invoicing_after_the_modules_it_reads()
    {
        // [SCENARIO] N77
        var names = global::NewDay.Server.Distribution.Modules().Select(m => m.Name).ToList();

        Assert.Contains("e-invoicing", names);
        foreach (var before in new[] { "finance", "sales", "purchasing", "documents" })
        {
            Assert.True(names.IndexOf("e-invoicing") > names.IndexOf(before), $"e-invoicing must follow {before}: {string.Join(", ", names)}");
        }
    }

    [Fact]
    public void N77_the_public_commands_are_tools_with_english_and_estonian_labels()
    {
        // [SCENARIO] N77
        var contracts = Shipped();
        var metadata = contracts.ToUiMetadata();
        var commands = Arr(metadata["commands"]).Select(Obj).ToDictionary(c => Str(c["name"]), StringComparer.Ordinal);

        foreach (var name in Public)
        {
            var command = contracts.FindCommand(name);
            Assert.True(command is not null, $"The distribution must ship {name}.");
            Assert.False(command!.Internal);
            Assert.Equal("e-invoicing", command.Module);
            ProviderSchema.AssertSafe(command.ToolInputSchema(), command.ToolName);
            var labels = Obj(commands[name]["labels"]);
            Assert.False(string.IsNullOrWhiteSpace(Str(labels["en"])), $"{name} needs an English label.");
            Assert.False(string.IsNullOrWhiteSpace(Str(labels["et"])), $"{name} needs an Estonian label.");
        }

        Assert.Equal("Send e-invoice", Str(Obj(commands["e-invoice.send"]["labels"])["en"]));
        Assert.Equal("Saada elektrooniline arve", Str(Obj(commands["e-invoice.send"]["labels"])["et"]));
        Assert.Equal("e_invoice_send", contracts.FindCommand("e-invoice.send")!.ToolName);
    }

    [Fact]
    public void N77_the_workers_commands_are_internal_and_in_neither_MCP_nor_UI_metadata()
    {
        // [SCENARIO] N30/N77
        var contracts = Shipped();
        var tools = Arr(contracts.ToMcpTools()["tools"]).Select(t => Str(Obj(t)["name"])).ToHashSet(StringComparer.Ordinal);
        var ui = Arr(contracts.ToUiMetadata()["commands"]).Select(c => Str(Obj(c)["name"])).ToHashSet(StringComparer.Ordinal);

        foreach (var name in Internal)
        {
            var command = contracts.FindCommand(name);
            Assert.True(command is not null, $"The distribution must register {name}.");
            Assert.True(command!.Internal, $"{name} must be internal.");
            Assert.DoesNotContain(command.ToolName, tools);
            Assert.DoesNotContain(name, ui);
        }
    }

    [Fact]
    public void N77_the_purchase_invoice_takes_an_optional_inbound_e_invoice()
    {
        // [SCENARIO] N51/N77
        var invoice = Shipped().FindCommand("purchase.post-invoice")!;

        var field = Assert.Single(invoice.Fields, f => f.Path == "inboundEInvoiceId");
        Assert.False(field.Required);
        Assert.Equal("inbound-e-invoice", field.Reference);
        Assert.Equal("purchasing", invoice.Module);
    }

    [Fact]
    public void N77_the_e_invoicing_events_are_in_the_contracts()
    {
        // [SCENARIO] N77
        var events = Arr(Shipped().ToUiMetadata()["events"]).Select(e => Str(Obj(e)["name"])).ToArray();

        foreach (var name in new[] { "e-invoice.send-requested", "e-invoice.sent", "e-invoice.send-failed", "e-invoice.auto-send-refused", "e-invoice.delivery-status-recorded", "e-invoice.received", "e-invoice.vendor-assigned", "e-invoice.purchase-invoice-proposed", "e-invoice.inbound-discarded", "e-invoice.inbound-reopened", "e-invoice.inbound-converted" })
        {
            Assert.Contains(name, events);
        }
    }

    [Theory]
    [InlineData("e-invoice.set-up", "setup.admin")]
    [InlineData("e-invoice.send", "e-invoice.send")]
    [InlineData("e-invoice.assign-vendor", "e-invoice.inbound")]
    [InlineData("e-invoice.propose-purchase-invoice", "e-invoice.inbound")]
    [InlineData("e-invoice.discard-inbound", "e-invoice.inbound")]
    [InlineData("e-invoice.reopen-inbound", "e-invoice.inbound")]
    [InlineData("e-invoice.record-sent", null)]
    [InlineData("e-invoice.receive", null)]
    public void N78_scopes(string command, string? scope)
    {
        // [SCENARIO] N78: the internal commands have no scope, so no token can run them.
        Assert.Equal(scope, ScopeCatalog.Default.ScopeFor(command));
    }
}
