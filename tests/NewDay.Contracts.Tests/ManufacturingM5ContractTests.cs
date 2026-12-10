using System.Text.Json.Nodes;
using NewDay.Kernel;
using static NewDay.Contracts.Tests.JsonRead;

namespace NewDay.Contracts.Tests;

/// <summary>
/// docs/specs/manufacturing.md §17 and §18 for M5 (#524): the <c>lot.trace</c> read ships in the generated UI metadata
/// and in the checked-in <c>contracts/ui-metadata.json</c>, labelled "Trace lot" / "Jälgi partiid", with the filters of
/// <c>?itemNo&amp;lot|serial&amp;direction&amp;maxDepth&amp;includeReversed</c> and the row's columns (depth, the parent row, edge
/// kind, document no., dates, item, lot or serial, net quantity, party, production order, <c>untracked</c>,
/// <c>cycle</c>, <c>repeat</c>, <c>reversed</c>); MF195 for the three <c>trace.*</c> error codes. Fails until the shipped
/// distribution has the M5 contracts.
/// </summary>
public sealed class ManufacturingM5ContractTests
{
    private static readonly Lazy<JsonObject> Metadata = new(() =>
        ContractSet.Generate(ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules())).ToUiMetadata());

    private static readonly Lazy<JsonObject> Shipped = new(() =>
        JsonNode.Parse(File.ReadAllText(Path.Combine(ContractSnapshots.RepoRoot, "contracts", "ui-metadata.json")))!.AsObject());

    private static JsonObject Query(JsonObject metadata) =>
        Arr(metadata["queries"]).Select(Obj).SingleOrDefault(q => Str(q["name"]) == "lot.trace")
            ?? throw new InvalidOperationException("The distribution must ship the lot.trace read (I-M6).");

    public static TheoryData<string> Sources => new() { "generated", "shipped" };

    private static JsonObject Trace(string source) => Query(source == "generated" ? Metadata.Value : Shipped.Value);

    [Theory]
    [MemberData(nameof(Sources))]
    public void The_lot_trace_read_is_labelled_Trace_lot_and_Jalgi_partiid(string source)
    {
        // Labels table: `lot.trace` | Trace lot | Jälgi partiid
        var label = Obj(Trace(source)["label"]);
        Assert.Equal("Trace lot", Str(label["en"]));
        Assert.Equal("Jälgi partiid", Str(label["et"]));
    }

    [Theory]
    [MemberData(nameof(Sources))]
    public void The_lot_trace_read_filters_by_item_lot_or_serial_direction_depth_and_reversed_rows(string source)
    {
        var filters = Arr(Trace(source)["filters"]).Select(f => f!.GetValue<string>()).ToArray();
        Assert.Equal(
            new[] { "direction", "includeReversed", "itemNo", "lot", "maxDepth", "serial" },
            filters.Order(StringComparer.Ordinal).ToArray());
    }

    [Theory]
    [MemberData(nameof(Sources))]
    public void The_lot_trace_rows_carry_the_columns_the_spec_lists_each_labelled_en_and_et(string source)
    {
        var columns = Arr(Trace(source)["columns"]).Select(Obj).ToDictionary(c => Str(c["name"]), StringComparer.Ordinal);
        string[] visible =
        [
            "depth", "kind", "documentNo", "firstDate", "lastDate", "itemNo", "lot", "serial", "quantity", "partyId", "partyName",
            "productionOrderNo", "untracked", "cycle", "repeat", "reversed",
        ];
        foreach (var name in visible.Append("parentId"))
        {
            Assert.True(columns.ContainsKey(name), $"lot.trace needs the column {name}; it has {string.Join(", ", columns.Keys)}.");
        }

        foreach (var name in visible)
        {
            Assert.False(string.IsNullOrWhiteSpace((string?)columns[name]["label"]?["en"]), $"{name} needs an English label.");
            Assert.False(string.IsNullOrWhiteSpace((string?)columns[name]["label"]?["et"]), $"{name} needs an Estonian label.");
        }

        // Dates are dates and the quantity is a number, so the web formats them (not text).
        Assert.Equal("date", Str(columns["firstDate"]["type"]));
        Assert.Equal("date", Str(columns["lastDate"]["type"]));
        Assert.NotEqual("text", Str(columns["quantity"]["type"]));
        Assert.NotEqual("text", Str(columns["depth"]["type"]));

        // The edge kind is an enum with every kind of trace edge, so the web can show and filter it in both languages.
        var kinds = Arr(columns["kind"]["options"]).Select(Obj).Select(o => Str(o["value"]).Replace("-", "", StringComparison.Ordinal)).ToArray();
        foreach (var kind in new[] { "purchaseReceipt", "output", "consumption", "shipment", "purchaseReturn", "salesReturn", "issue" })
        {
            Assert.Contains(kind, kinds, StringComparer.OrdinalIgnoreCase);
        }
    }

    [Theory]
    [InlineData("trace.item-not-tracked")]
    [InlineData("trace.lot-not-found")]
    [InlineData("trace.depth-invalid")]
    [InlineData("trace.cursor-invalid")]
    [InlineData("trace.cursor-too-large")]
    public void MF195_every_trace_error_code_has_en_and_et_texts(string code)
    {
        var errors = Obj(Obj(Shipped.Value["messages"])["errors"]);
        Assert.False(string.IsNullOrWhiteSpace((string?)errors[code]?["message"]?["en"]), $"{code} needs an English text.");
        Assert.False(string.IsNullOrWhiteSpace((string?)errors[code]?["message"]?["et"]), $"{code} needs an Estonian text.");
    }
}
