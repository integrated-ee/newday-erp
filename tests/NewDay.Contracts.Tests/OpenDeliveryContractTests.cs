using System.Text.Json.Nodes;
using NewDay.Host.Identity;
using NewDay.Kernel;
using static NewDay.Contracts.Tests.JsonRead;

namespace NewDay.Contracts.Tests;

/// <summary>
/// docs/specs/e-invoice-channel-seams.md, amendment of 23 Dec 2026 (#1028), ES173 in the generated contracts of the distribution:
/// the command that marks a delivery unconfirmed is internal and has no scope, its event is in the contracts, and
/// <c>unconfirmed</c> is an option of the e-invoice status in the record and in the list, in both languages. The web app reads
/// <c>contracts/ui-metadata.json</c>, so the checked-in file carries them too. No Docker.
/// </summary>
public sealed class OpenDeliveryContractTests
{
    private const string Marking = "e-invoice.record-delivery-unconfirmed";

    private static ContractSet Shipped() => ContractSet.Generate(ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules()));

    private static JsonObject CheckedIn() => Obj(JsonNode.Parse(File.ReadAllText(Path.Combine(ContractSnapshots.RepoRoot, "contracts", "ui-metadata.json"))));

    private static JsonObject Named(JsonObject metadata, string list, string key, string name) =>
        Arr(metadata[list]).Select(Obj).SingleOrDefault(e => Str(e[key]) == name)
        ?? throw new Xunit.Sdk.XunitException($"The UI metadata has no {list} entry '{name}'.");

    private static JsonObject Status(JsonObject owner, string fields) =>
        Arr(owner[fields]).Select(Obj).Single(f => Str(f["name"]) == "status");

    private static (string En, string Et) Option(JsonObject field, string value)
    {
        var option = Arr(field["options"]).Select(Obj).SingleOrDefault(o => Str(o["value"]) == value)
            ?? throw new Xunit.Sdk.XunitException($"The status has no option '{value}'.");
        return (Str(Obj(option["label"])["en"]), Str(Obj(option["label"])["et"]));
    }

    [Fact]
    public void ES173_the_command_that_marks_a_delivery_unconfirmed_is_internal_and_has_no_scope()
    {
        // [SCENARIO] ES173 with IC1 and N78: only the outbound worker runs it, and no token can.
        var shipped = Shipped();
        var command = shipped.FindCommand(Marking);

        Assert.NotNull(command);
        Assert.True(command.Internal);
        Assert.Equal("e-invoicing", command.Module);
        Assert.Null(ScopeCatalog.Default.ScopeFor(Marking));
        Assert.DoesNotContain(Marking, Arr(shipped.ToUiMetadata()["commands"]).Select(c => Str(Obj(c)["name"])));
        Assert.DoesNotContain(command.ToolName, Arr(shipped.ToMcpTools()["tools"]).Select(t => Str(Obj(t)["name"])));
    }

    [Fact]
    public void ES173_the_event_and_the_status_option_are_in_the_generated_and_the_checked_in_metadata()
    {
        // [SCENARIO] ES173
        foreach (var metadata in new[] { Shipped().ToUiMetadata(), CheckedIn() })
        {
            Named(metadata, "events", "name", "e-invoice.delivery-unconfirmed");
            var record = Status(Named(metadata, "records", "entity", "outbound-e-invoice"), "fields");
            var list = Status(Named(metadata, "queries", "name", "e-invoice.outbound-list"), "columns");

            Assert.Equal(("Delivery not confirmed", "Kohaletoimetamine kinnitamata"), Option(record, "unconfirmed"));
            Assert.Equal(("Delivery not confirmed", "Kohaletoimetamine kinnitamata"), Option(list, "unconfirmed"));
            Assert.Equal(("Sent", "Saadetud"), Option(record, "sent"));
        }
    }
}
