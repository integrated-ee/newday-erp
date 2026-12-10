using System.Text.Json.Nodes;
using NewDay.Kernel;
using static NewDay.Contracts.Tests.JsonRead;

namespace NewDay.Contracts.Tests;

/// <summary>
/// docs/specs/manufacturing.md §18, the M4 rows of MF192 and MF193 (#523), with errata E43, E48 and E49: the
/// <c>purchase.create-order</c> and <c>purchase.change-order</c> lines gain <c>kind</c>, <c>productionOrderNo</c> and
/// <c>operationNo</c>, and <c>itemNo</c> is no longer required on a line; <c>purchase.post-receipt</c> lines gain
/// <c>forUnit</c>; the M4 events; the <c>production.subcontract-proposals</c> read; en and et texts for the M4 error codes.
/// Fails until the shipped distribution has the M4 contracts.
/// </summary>
public sealed class ManufacturingM4ContractTests
{
    private static readonly Lazy<ContractSet> Contracts = new(() =>
        ContractSet.Generate(ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules())));

    private static readonly Lazy<JsonObject> Metadata = new(() => Contracts.Value.ToUiMetadata());

    private static readonly Lazy<JsonObject> Shipped = new(() =>
        JsonNode.Parse(File.ReadAllText(Path.Combine(ContractSnapshots.RepoRoot, "contracts", "ui-metadata.json")))!.AsObject());

    private static CommandContract Command(string name) =>
        Contracts.Value.FindCommand(name) ?? throw new InvalidOperationException($"The distribution must ship {name}.");

    private static JsonObject Line(string command) =>
        Obj(Obj(Obj(Command(command).ToolInputSchema()["properties"])["lines"])["items"]);

    private static JsonObject UiField(string command, string path) =>
        Arr(Arr(Metadata.Value["commands"]).Select(Obj).Single(c => Str(c["name"]) == command)["fields"]).Select(Obj).SingleOrDefault(f => Str(f["path"]) == path)
            ?? throw new InvalidOperationException($"{command} has no field {path}.");

    // --- MF192 ------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("purchase.create-order")]
    [InlineData("purchase.change-order")]
    public void MF192_purchase_order_lines_gain_kind_productionOrderNo_and_operationNo_and_itemNo_is_not_required(string command)
    {
        var line = Line(command);
        var properties = Keys(line["properties"]);
        foreach (var name in new[] { "kind", "productionOrderNo", "operationNo", "itemNo", "quantity" })
        {
            Assert.Contains(name, properties);
        }

        var required = Strings(line["required"]).ToArray();
        Assert.DoesNotContain("itemNo", required);
        Assert.DoesNotContain("kind", required);
        Assert.Contains("quantity", required);
        var kind = Obj(line["properties"])["kind"]!.ToJsonString();
        Assert.Contains("\"item\"", kind, StringComparison.Ordinal);
        Assert.Contains("\"subcontract\"", kind, StringComparison.Ordinal);
        Assert.DoesNotContain("\"oneOf\"", Command(command).ToolInputSchema().ToJsonString(), StringComparison.Ordinal);
        Assert.DoesNotContain("\"anyOf\"", Command(command).ToolInputSchema().ToJsonString(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("lines[].kind")]
    [InlineData("lines[].productionOrderNo")]
    [InlineData("lines[].operationNo")]
    public void MF190_the_new_line_fields_are_labelled_en_and_et(string path)
    {
        var field = UiField("purchase.create-order", path);
        Assert.False(string.IsNullOrWhiteSpace((string?)field["labels"]?["en"]), $"{path} needs an English label.");
        Assert.False(string.IsNullOrWhiteSpace((string?)field["labels"]?["et"]), $"{path} needs an Estonian label.");
    }

    [Fact]
    public void MF192_the_production_order_of_a_subcontract_line_is_picked_from_production_orders() =>
        Assert.Equal("production-order", Str(UiField("purchase.create-order", "lines[].productionOrderNo")["reference"]));

    [Fact]
    public void E43_purchase_receipt_lines_gain_forUnit_with_itemNo_lot_and_serial()
    {
        var line = Line("purchase.post-receipt");
        Assert.Contains("forUnit", Keys(line["properties"]));
        Assert.DoesNotContain("forUnit", Strings(line["required"]));
        var unit = Obj(Obj(line["properties"])["forUnit"]);
        Assert.Equal(new[] { "itemNo", "lot", "serial" }, Keys(unit["properties"]).Order(StringComparer.Ordinal).ToArray());
    }

    // --- MF193 ------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("production.subcontract-received")]
    [InlineData("production.subcontract-receipt-reversed")]
    public void MF193_the_M4_events_are_listed_with_their_schemas(string name)
    {
        var @event = Arr(Metadata.Value["events"]).Select(Obj).SingleOrDefault(e => Str(e["name"]) == name);
        Assert.NotNull(@event);
        var properties = Keys(Obj(@event["schema"])["properties"]);
        foreach (var member in new[] { "orderNo", "operationNo", "receiptNo", "receiptLineNo", "postingDate", "quantity", "value" })
        {
            Assert.Contains(member, properties);
        }
    }

    // --- the proposals read --------------------------------------------------------------------------------------------------

    [Fact]
    public void The_subcontract_proposals_read_ships_with_its_columns()
    {
        var query = Arr(Metadata.Value["queries"]).Select(Obj).SingleOrDefault(q => Str(q["name"]) == "production.subcontract-proposals");
        Assert.NotNull(query);
        var columns = Arr(query["columns"]).Select(Obj).Select(c => Str(c["name"])).ToArray();
        foreach (var column in new[] { "orderNo", "itemNo", "operationNo", "workCenterCode", "vendorId", "quantity", "unitPrice" })
        {
            Assert.Contains(column, columns);
        }
    }

    // --- MF195 for M4 ------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("production.operation-not-subcontracted")]
    [InlineData("production.subcontract-vendor-mismatch")]
    [InlineData("purchase.subcontract-unavailable")]
    public void Every_M4_error_code_has_en_and_et_texts(string code)
    {
        var errors = Obj(Obj(Shipped.Value["messages"])["errors"]);
        Assert.False(string.IsNullOrWhiteSpace((string?)errors[code]?["message"]?["en"]), $"{code} needs an English text.");
        Assert.False(string.IsNullOrWhiteSpace((string?)errors[code]?["message"]?["et"]), $"{code} needs an Estonian text.");
    }
}
