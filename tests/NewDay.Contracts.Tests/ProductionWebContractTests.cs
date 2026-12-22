using System.Text.Json;
using System.Text.Json.Nodes;
using NewDay.Host.Identity;
using NewDay.Kernel;
using static NewDay.Contracts.Tests.JsonRead;

namespace NewDay.Contracts.Tests;

/// <summary>
/// docs/specs/production-web.md (#517) in the generated contracts and views of the shipped distribution: the five
/// navigation entries (PW1, PW7), the thin form views and the forms with line grids with their defaults, previews, field
/// hints and query previews (PW6's contract side), the list columns, filters, search, sort, ranges, pickers and openField,
/// the records' related lists, hidden members and <c>[Warnings]</c> hints, the lookups, and PW125: labels, references,
/// options, hints, <c>keepWhenEmpty</c> and the array item contract on the M2 commands, and the texts that change. Only
/// contract and view names are used (no new C# type), so this file compiles today and fails until the change ships.
/// </summary>
public sealed class ProductionWebContractTests
{
    private static readonly Lazy<ModuleCatalog> Catalog = new(() => ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules()));

    private static readonly Lazy<ContractSet> Contracts = new(() => ContractSet.Generate(Catalog.Value).WithCommandScopes(ScopeCatalog.Default.ScopeFor));

    private static readonly Lazy<JsonObject> Metadata = new(() => Contracts.Value.ToUiMetadata());

    private static Dictionary<string, JsonElement> Views() =>
        Catalog.Value.Views.Select(v => JsonElement.Parse(v)).ToDictionary(v => v.GetProperty("id").GetString()!, StringComparer.Ordinal);

    private static JsonObject View(string id) =>
        Views().TryGetValue(id, out var view)
            ? JsonNode.Parse(view.GetRawText())!.AsObject()
            : throw new Xunit.Sdk.XunitException($"The distribution must ship the view '{id}' (production-web.md).");

    private static JsonObject Query(string name) =>
        Arr(Metadata.Value["queries"]).Select(Obj).SingleOrDefault(q => Str(q["name"]) == name)
            ?? throw new Xunit.Sdk.XunitException($"The UI metadata has no query '{name}' (production-web.md).");

    private static JsonObject Record(string entity) =>
        Arr(Metadata.Value["records"]).Select(Obj).SingleOrDefault(r => Str(r["entity"]) == entity)
            ?? throw new Xunit.Sdk.XunitException($"The UI metadata has no record '{entity}' (production-web.md).");

    private static JsonObject Command(string name) =>
        Arr(Metadata.Value["commands"]).Select(Obj).SingleOrDefault(c => Str(c["name"]) == name)
            ?? throw new Xunit.Sdk.XunitException($"The UI metadata has no command '{name}'.");

    private static JsonObject Field(string command, string path) =>
        Arr(Command(command)["fields"]).Select(Obj).SingleOrDefault(f => Str(f["path"]) == path)
            ?? throw new Xunit.Sdk.XunitException($"{command} has no field '{path}'.");

    private static JsonObject Column(JsonObject query, string name) =>
        Arr(query["columns"]).Select(Obj).SingleOrDefault(c => Str(c["name"]) == name)
            ?? throw new Xunit.Sdk.XunitException($"{Str(query["name"])} has no column '{name}'.");

    private static JsonObject RecordField(string entity, string name) =>
        Arr(Record(entity)["fields"]).Select(Obj).SingleOrDefault(f => Str(f["name"]) == name)
            ?? throw new Xunit.Sdk.XunitException($"Record '{entity}' has no field '{name}'.");

    private static bool Hidden(JsonObject column) => column["hints"] is JsonObject hints && hints["hidden"] is JsonValue h && h.GetValue<bool>();

    private static string[] Visible(JsonObject query) => [.. Arr(query["columns"]).Select(Obj).Where(c => !Hidden(c)).Select(c => Str(c["name"]))];

    private static (string En, string Et) Label(JsonNode? label) => (Str(Obj(label)["en"]), Str(Obj(label)["et"]));

    private static string[] StringsOrEmpty(JsonNode? node) => node is JsonArray array ? [.. array.Select(Str)] : [];

    // ==== PW1, PW7: navigation =========================================================================================

    public static TheoryData<string, int, string, string, string?, string> Entries() => new()
    {
        { "production.order-list", 10, "Production orders", "Tootmistellimused", null, "production.create-order" },
        { "production.posting-list", 20, "Production postings", "Tootmiskanded", null, "false" },
        { "production.wip", 30, "Work in progress", "Lõpetamata toodang", null, "false" },
        { "production.wip-reconciliation", 32, "WIP reconciliation", "Lõpetamata toodangu võrdlus", "cost.adjust", "false" },
        { "production.absorption", 35, "Absorption", "Kapitaliseerimine", null, "false" },
    };

    [Theory]
    [MemberData(nameof(Entries))]
    public void PW1_PW7_each_production_entry_is_a_grid_of_its_query_in_the_manufacturing_section(string id, int navOrder, string en, string et, string? scope, string create)
    {
        // [SCENARIO] PW1: section manufacturing, en/et titles, navOrder, scope, query, create. PW7: only Production orders
        // names a New form (production.create-order); the other four say create: false.
        var view = View(id);
        Assert.Equal(("grid", id, "manufacturing", navOrder), (Str(view["kind"]), Str(view["query"]), Str(Obj(view["section"])["id"]), (int)Num(view["navOrder"])));
        Assert.Equal((en, et), Label(view["title"]));
        Assert.Equal(scope, view["scope"] is JsonValue s ? s.GetValue<string>() : null);
        // create is { view } as in every shipped grid (OW7, erratum PW-E19): the form view it names runs the command.
        if (create == "false")
        {
            Assert.True(view["create"] is null || view["create"]!.ToJsonString() == "false", $"{id} create: {view["create"]?.ToJsonString()}");
        }
        else
        {
            Assert.Equal(create, Str(View(Str(Obj(view["create"])["view"]))["command"]));
        }
    }

    [Fact]
    public void PW1_RN61_no_two_views_of_a_section_share_a_navOrder()
    {
        var placed = Views().Values
            .Where(v => v.TryGetProperty("section", out _) && v.TryGetProperty("navOrder", out _))
            .GroupBy(v => (v.GetProperty("section").GetProperty("id").GetString(), v.GetProperty("navOrder").GetInt32()))
            .Where(g => g.Count() > 1)
            .Select(g => $"{g.Key}: {string.Join(", ", g.Select(v => v.GetProperty("id").GetString()))}");
        Assert.Empty(placed);
    }

    [Theory]
    [InlineData("production.shop-floor", "shop-floor", 15, "Shop floor terminal", "Tootmistsehhi terminal")]
    [InlineData("production.planning-board", "planning-board", 25, "Planning board", "Planeerimistahvel")]
    public void SF1_PB1_shop_floor_and_planning_board_are_page_views_in_manufacturing(string id, string page, int navOrder, string en, string et)
    {
        // [SCENARIO] SF1, PB1 (docs/specs/shop-floor-planning-board.md, #154)
        var view = View(id);
        Assert.Equal(("page", page, "manufacturing", navOrder), (Str(view["kind"]), Str(view["page"]), Str(Obj(view["section"])["id"]), (int)Num(view["navOrder"])));
        Assert.Equal((en, et), Label(view["title"]));
        Assert.Null(view["scope"]);
    }

    // ==== Thin form views and the forms with line grids =================================================================

    public static TheoryData<string, string, string, string?, bool> Forms() => new()
    {
        { "production.create-order", "New production order", "Uus tootmistellimus", "startDate", false },
        { "production.release-order", "Release production order", "Vabasta tootmistellimus", "postingDate", false },
        { "production.cancel-order", "Cancel production order", "Tühista tootmistellimus", null, false },
        { "production.report-progress", "Report progress", "Teata valmidusastmest", "postingDate", false },
        { "production.reverse-posting", "Reverse production posting", "Tühista tootmiskanne", "postingDate", true },
        { "production.reserve", "Reserve material", "Reserveeri materjal", null, false },
        { "production.release-reservation", "Release reservation", "Vabasta reserveering", null, false },
        { "production.close-order", "Close production order", "Sulge tootmistellimus", "postingDate", true },
        { "production.reopen-order", "Reopen production order", "Ava tootmistellimus uuesti", "postingDate", true },
        { "production.adjust-cost", "Update production cost", "Uuenda tootmise kulu", null, true },
        { "production.settle-variances", "Settle production variances", "Arvelda tootmise hälbed", null, true },
        { "production.settle-fixed-overhead", "Settle fixed overhead", "Arvelda püsiüldkulud", null, true },
        { "item.change-costing-method", "Change costing method", "Muuda kulumeetodit", "postingDate", true },
        { "item.reverse-costing-method-change", "Reverse costing method change", "Tühista kulumeetodi muutus", "postingDate", true },
        { "lot.correct-attributes", "Correct lot dimensions", "Paranda partii mõõtmeid", null, false },
        { "production.post-consumption", "Post consumption", "Konteeri materjalikulu", "postingDate", true },
        { "production.post-time", "Post time", "Konteeri tööaeg", "postingDate", true },
        { "production.post-output", "Post output", "Konteeri toodang", "postingDate", true },
        { "production.change-order", "Change production order", "Muuda tootmistellimust", "postingDate", false },
    };

    [Theory]
    [MemberData(nameof(Forms))]
    public void PW6_each_form_view_names_its_command_title_defaults_and_preview(string id, string en, string et, string? today, bool journal)
    {
        // [SCENARIO] "Thin form views", "Forms with line grids": { id, version 1, kind form, title, command }, no sections,
        // the $today defaults, preview journal-lines for the posting commands.
        var view = View(id);
        Assert.Equal(("form", id, 1), (Str(view["kind"]), Str(view["command"]), (int)Num(view["version"])));
        Assert.Equal((en, et), Label(view["title"]));
        Assert.Null(view["sections"]);
        Assert.NotNull(Contracts.Value.FindCommand(id));
        Assert.Equal(today is null ? "{}" : $"{{\"{today}\":\"$today\"}}", (view["defaults"] ?? new JsonObject()).ToJsonString());
        Assert.Equal(journal ? "journal-lines" : null, view["preview"] is JsonValue p ? p.GetValue<string>() : null);
    }

    [Theory]
    [InlineData("production.reserve", "componentLineNo", "production-component-line", "{\"orderNo\":\"$orderNo\"}")]
    [InlineData("production.reserve", "lot", "production-component-lot", "{\"orderNo\":\"$orderNo\",\"componentLineNo\":\"$componentLineNo\"}")]
    [InlineData("production.release-reservation", "componentLineNo", "production-component-line", "{\"orderNo\":\"$orderNo\"}")]
    [InlineData("production.post-consumption", "lines[].componentLineNo", "production-component-line", "{\"orderNo\":\"$orderNo\"}")]
    [InlineData("production.post-time", "lines[].operationNo", "production-operation", "{\"orderNo\":\"$orderNo\"}")]
    [InlineData("production.post-output", "lines[].outputLineNo", "production-output-line", "{\"orderNo\":\"$orderNo\"}")]
    [InlineData("lot.correct-attributes", "lot", "lot", "{\"itemNo\":\"$itemNo\"}")]
    public void PW116_the_line_number_and_lot_pickers_are_field_hints_with_their_lookup_filters(string view, string field, string lookup, string filter)
    {
        // [SCENARIO] "Thin form views" / "Forms with line grids" line pickers (mechanism 6); each lookup declares the
        // filters the hint names.
        var hint = Obj(Obj(View(view)["fieldHints"])[field]);
        Assert.Equal(lookup, (string?)hint["lookup"] ?? lookup);
        Assert.Equal(filter, Obj(hint["lookupFilter"]).ToJsonString());
        var declared = Arr(Metadata.Value["lookups"]).Select(Obj).Single(l => Str(l["entity"]) == lookup);
        Assert.All(Obj(hint["lookupFilter"]).Select(p => p.Key), k => Assert.Contains(k, StringsOrEmpty(declared["filters"])));
    }

    [Theory]
    [InlineData("production.settle-fixed-overhead", "production.fixed-overhead-actual", "{\"ruleCode\":\"$ruleCode\",\"period\":\"$period\"}", "Actual fixed overhead", "Tegelikud püsiüldkulud")]
    [InlineData("item.change-costing-method", "item.costing-method-change-effect", "{\"itemNo\":\"$itemNo\",\"date\":\"$postingDate\"}", "Effect of the change", "Muutuse mõju")]
    public void PW115_the_query_previews_name_a_query_its_declared_filters_and_fields_of_the_command(string view, string query, string filters, string en, string et)
    {
        // [SCENARIO] PW6 / mechanism 5 (contract side): every queryPreview names a query, its declared filters and fields
        // of the command.
        var preview = Obj(View(view)["queryPreview"]);
        Assert.Equal((query, filters), (Str(preview["query"]), Obj(preview["filters"]).ToJsonString()));
        Assert.Equal((en, et), Label(preview["title"]));
        var declared = StringsOrEmpty(Query(query)["filters"]);
        foreach (var (name, value) in Obj(preview["filters"]))
        {
            Assert.Contains(name, declared);
            Assert.NotNull(Field(view, Str(value).TrimStart('$')));
        }
    }

    // ==== The lists ======================================================================================================

    [Fact]
    public void Lists_the_order_list_columns_search_sort_filters_pickers_and_range()
    {
        var q = Query("production.order-list");
        Assert.Equal(["orderNo", "itemNo", "description", "locationCode", "status", "startDate", "dueDate", "quantity", "outputQuantity"], Visible(q));
        Assert.Equal(["description", "itemNo", "orderNo"], StringsOrEmpty(q["search"]).Order(StringComparer.Ordinal));
        Assert.Equal(["startDate"], StringsOrEmpty(q["ranges"]));
        Assert.Contains("status", StringsOrEmpty(q["filters"]));
        Assert.DoesNotContain("from", StringsOrEmpty(q["filters"]));
        Assert.Equal(("production-order", "item", "location"), (Str(q["entity"]), Str(Obj(q["filterLookups"])["itemNo"]), Str(Obj(q["filterLookups"])["locationCode"])));
        Assert.Equal(
            [("draft", "Draft", "Mustand"), ("released", "Released", "Vabastatud"), ("closed", "Closed", "Suletud"), ("cancelled", "Cancelled", "Tühistatud")],
            Options(Column(q, "status")));
    }

    [Fact]
    public void Lists_the_posting_list_wip_reconciliation_and_absorption()
    {
        var postings = Query("production.posting-list");
        Assert.Equal(["no", "postingDate", "kind", "orderNo", "value", "reversed"], Visible(postings));
        Assert.Equal(["no", "orderNo"], StringsOrEmpty(postings["search"]).Order(StringComparer.Ordinal));
        Assert.Equal(["postingDate"], StringsOrEmpty(postings["ranges"]));
        Assert.Equal("production-posting", Str(postings["entity"]));
        Assert.Equal([("consumption", "Consumption", "Materjalikulu"), ("time", "Time", "Tööaeg"), ("output", "Output", "Toodang")], Options(Column(postings, "kind")));
        Assert.True(Hidden(Column(postings, "itemNo")) || !Visible(postings).Contains("itemNo"));

        var wip = Query("production.wip");
        Assert.Equal(["orderNo", "itemNo", "description", "status", "charged", "attributed", "wip", "reversalDifference", "costPending"], Visible(wip));
        Assert.Contains("closed", StringsOrEmpty(wip["filters"]));
        Assert.Equal("production-order", Str(wip["entity"]));

        var reconciliation = Query("production.wip-reconciliation");
        Assert.Equal(["orderNo", "ledgerWip", "charged", "attributed", "difference"], Visible(reconciliation));
        Assert.Contains("differenceOnly", StringsOrEmpty(reconciliation["filters"]));

        var absorption = Query("production.absorption");
        Assert.Equal(["period", "workCenterCode", "ruleCode", "hours", "labour", "machine", "overhead", "normalCapacityHours", "actualFixedOverhead", "volumeVariance", "settlement", "correctedHours", "correctedOverhead", "returnedReduction"], Visible(absorption));
        Assert.Equal(["period"], StringsOrEmpty(absorption["ranges"]));
        Assert.Equal(("overhead-rule", "ruleCode"), (Str(absorption["entity"]), Str(absorption["openField"])));
        Assert.True(Hidden(Column(absorption, "warnings")));
        Assert.True(Hidden(Column(absorption, "returns")));
        Assert.Equal(
            [("not-settled", "Not settled", "Arveldamata"), ("settled", "Settled", "Arveldatud"), ("stale", "Stale", "Aegunud"), ("actual-changed", "Actual changed", "Tegelik muutunud")],
            Options(Column(absorption, "settlement")));
        Assert.Equal(("Month", "Kuu"), Label(Column(absorption, "period")["label"]));
    }

    [Fact]
    public void Lists_unit_costs_reservations_and_lots_open_their_records()
    {
        var unit = Query("production.unit-costs");
        Assert.Equal(("production-posting", "documentNo"), (Str(unit["entity"]), Str(unit["openField"])));
        Assert.Equal(("Customer", "Klient"), Label(Column(unit, "customerName")["label"]));
        Assert.True(Hidden(Column(unit, "customerId")));
        Assert.True(Hidden(Column(unit, "shipmentEntity")));

        var reservations = Query("stock.reservations");
        Assert.Equal(("production-order", "orderNo"), (Str(reservations["entity"]), Str(reservations["openField"])));
        Assert.Equal(["itemNo", "locationCode", "orderNo", "componentLineNo", "lot", "quantity", "creationSequence"], Visible(reservations));
        Assert.Equal(("Creation sequence", "Loomise järjekord"), Label(Column(reservations, "creationSequence")["label"]));

        var lots = Query("stock.lots");
        Assert.Equal(("stock-lot", "lotId"), (Str(lots["entity"]), Str(lots["openField"])));
        Assert.True(Hidden(Column(lots, "lotId")));
        Assert.Equal(("Reserved", "Reserveeritud"), Label(Column(lots, "reserved")["label"]));
    }

    private static (string Value, string En, string Et)[] Options(JsonObject column) =>
        [.. Arr(column["options"]).Select(Obj).Select(o => (Str(o["value"]), Str(Obj(o["label"])["en"]), Str(Obj(o["label"])["et"])))];

    // ==== Records ========================================================================================================

    [Fact]
    public void Records_production_order_related_lists_hidden_members_and_warnings()
    {
        var record = Record("production-order");
        Assert.Equal(
            [("unit-costs", "production.unit-costs", "orderNo", "Unit costs", "Ühikute omahind"), ("postings", "production.posting-list", "orderNo", "Postings", "Kanded"), ("reservations", "stock.reservations", "orderNo", "Reservations", "Reserveeringud")],
            Arr(record["related"]).Select(Obj).Select(r => (Str(r["id"]), Str(r["query"]), Str(r["filter"]), Str(Obj(r["label"])["en"]), Str(Obj(r["label"])["et"]))));

        foreach (var hidden in new[] { "canChange", "canCancel", "canReportProgress", "canUpdateCost", "hasReservations", "consumptionLines", "timeLines", "outputLines", "progressPrefill", "nextFromVersion", "nextSources" })
        {
            Assert.True(Hidden(RecordField("production-order", hidden)), $"production-order.{hidden} must be hidden.");
        }

        Assert.Equal(("Cleared from WIP", "Lõpetamata toodangust maha kantud"), Label(RecordField("production-order", "attributed")["label"]));
        Assert.Equal(("Variances to settle from", "Hälbed arveldamata alates"), Label(RecordField("production-order", "variancesUnsettledFrom")["label"]));
    }

    [Theory]
    [InlineData("production-order")]
    [InlineData("stock-document")]
    [InlineData("inventory-posting-setup")]
    [InlineData("order-posting-setup")]
    public void PW114_the_warnings_member_of_the_four_records_carries_the_Warnings_hint(string entity)
    {
        // [SCENARIO] mechanism 4 / PW125: "the warnings members of the four records carry [Warnings]" (command-warnings.md:
        // type lines, hints { warnings: true }, no fields).
        var warnings = RecordField(entity, "warnings");
        Assert.True(Obj(warnings["hints"])["warnings"] is JsonValue w && w.GetValue<bool>(), $"{entity}.warnings: {warnings.ToJsonString()}");
        Assert.Equal("lines", Str(warnings["type"]));
        Assert.Null(warnings["fields"]);
    }

    [Fact]
    public void Records_posting_stock_lot_and_item_and_overhead_rule()
    {
        var posting = Record("production-posting");
        Assert.Equal(("no", true), (Str(posting["titleField"]), Bool(posting["journal"])));
        Assert.True(Hidden(RecordField("production-posting", "orderOpen")));
        Assert.Equal(("Reversed on", "Tühistatud kuupäeval"), Label(RecordField("production-posting", "reversedOn")["label"]));

        var lot = Record("stock-lot");
        Assert.Equal(("lot", true), (Str(lot["titleField"]), Bool(lot["history"])));
        Assert.True(Hidden(RecordField("stock-lot", "attributes")));
        Assert.True(Hidden(RecordField("stock-lot", "hasAttributes")));

        var item = Record("item");
        var related = Arr(item["related"]).Select(Obj).Select(r => (Str(r["query"]), Str(r["filter"]), Str(Obj(r["label"])["en"]))).ToArray();
        Assert.Contains(("stock.lots", "itemNo", "Lots"), related);
        Assert.Contains(("production.order-list", "itemNo", "Production orders"), related);
        Assert.Contains(("stock.reservations", "itemNo", "Reserved for production"), related);
        Assert.Equal(("Costing method changed on", "Kulumeetod muudetud"), Label(RecordField("item", "methodChangedOn")["label"]));

        Assert.Contains(Arr(Record("location")["related"]).Select(Obj), r => Str(r["query"]) == "stock.lots" && Str(r["filter"]) == "locationCode");
        var rule = Record("overhead-rule");
        Assert.True(Hidden(RecordField("overhead-rule", "fixed")));
        Assert.Contains(Arr(rule["related"]).Select(Obj), r => Str(r["query"]) == "production.absorption" && Str(r["filter"]) == "ruleCode" && Label(r["label"]) == ("Absorption by month", "Kapitaliseerimine kuude kaupa"));
    }

    // ==== Lookups ========================================================================================================

    [Theory]
    [InlineData("production-order", "")]
    [InlineData("production-posting", "")]
    [InlineData("overhead-rule", "")]
    [InlineData("production-component-line", "orderNo")]
    [InlineData("production-operation", "orderNo")]
    [InlineData("production-output-line", "orderNo")]
    [InlineData("production-component-lot", "componentLineNo orderNo")]
    public void Lookups_the_new_lookups_and_their_filters(string entity, string filters)
    {
        var lookup = Arr(Metadata.Value["lookups"]).Select(Obj).SingleOrDefault(l => Str(l["entity"]) == entity)
            ?? throw new Xunit.Sdk.XunitException($"The UI metadata has no lookup '{entity}' (production-web.md).");
        Assert.Equal(filters, string.Join(' ', StringsOrEmpty(lookup["filters"]).Order(StringComparer.Ordinal)));
    }

    // ==== PW125: labels, references, options, hints, keepWhenEmpty, items =============================================

    private static readonly string[] Labelled =
    [
        "production.create-order", "production.change-order", "production.release-order", "production.cancel-order",
        "production.post-consumption", "production.post-time", "production.report-progress", "production.post-output",
        "production.reverse-posting", "production.reserve", "production.release-reservation", "production.close-order",
        "production.reopen-order", "production.adjust-cost", "production.settle-variances", "production.settle-fixed-overhead",
        "item.change-costing-method", "item.reverse-costing-method-change", "lot.correct-attributes",
    ];

    [Fact]
    public void PW125_every_M2_command_and_member_has_en_and_et_labels()
    {
        var missing = new List<string>();
        foreach (var name in Labelled)
        {
            var command = Command(name);
            if (Obj(command["labels"])["et"] is null)
            {
                missing.Add(name);
            }

            missing.AddRange(Arr(command["fields"]).Select(Obj).Where(f => Obj(f["labels"])["en"] is null || Obj(f["labels"])["et"] is null).Select(f => $"{name}.{Str(f["path"])}"));
        }

        Assert.Empty(missing);
        Assert.Equal(("Production order", "Tootmistellimus"), Label(Field("production.post-output", "orderNo")["labels"]));
        Assert.Equal(("Production posting", "Tootmiskanne"), Label(Field("production.reverse-posting", "documentNo")["labels"]));
        Assert.Equal(("Serial numbers", "Seerianumbrid"), Label(Field("production.post-output", "lines[].serials")["labels"]));
        Assert.Equal(("Change production order", "Muuda tootmistellimust"), Label(Command("production.change-order")["labels"]));
    }

    [Theory]
    [InlineData("production.create-order", "itemNo", "item")]
    [InlineData("production.create-order", "locationCode", "location")]
    [InlineData("production.post-output", "orderNo", "production-order")]
    [InlineData("production.reverse-posting", "documentNo", "production-posting")]
    [InlineData("production.post-consumption", "lines[].itemNo", "item")]
    [InlineData("production.post-consumption", "lines[].forUnit.itemNo", "item")]
    [InlineData("production.settle-fixed-overhead", "ruleCode", "overhead-rule")]
    [InlineData("item.change-costing-method", "restatementAccount", "posting-account")]
    [InlineData("lot.correct-attributes", "lot", "lot")]
    public void PW125_the_references_on_the_M2_commands(string command, string path, string reference)
    {
        Assert.Equal(reference, (string?)Field(command, path)["reference"]);
    }

    [Fact]
    public void PW125_hints_keepWhenEmpty_money_and_importance()
    {
        Assert.Equal(
            ("Leave empty to keep the quantity; a new quantity rescales the lines.", "Jäta tühjaks, et kogus jääks samaks; uus kogus skaleerib read."),
            (Str(Obj(Field("production.change-order", "quantity")["hints"])["en"]), Str(Obj(Field("production.change-order", "quantity")["hints"])["et"])));
        foreach (var lines in new[] { "components", "operations" })
        {
            var field = Field("production.change-order", lines);
            Assert.Equal("Leave empty to keep the lines; fill in to replace them.", Str(Obj(field["hints"])["en"]));
            Assert.True(Bool(field["keepWhenEmpty"]));
        }

        var keep = Arr(Metadata.Value["commands"]).Select(Obj)
            .SelectMany(c => Arr(c["fields"]).Select(Obj).Where(f => f["keepWhenEmpty"] is JsonValue k && k.GetValue<bool>()).Select(f => $"{Str(c["name"])}.{Str(f["path"])}"));
        Assert.Equal(["production.change-order.components", "production.change-order.operations"], keep.Order(StringComparer.Ordinal));

        Assert.True(Bool(Field("production.settle-fixed-overhead", "actualFixedOverhead")["money"]));
        foreach (var (command, path) in new[] { ("production.post-consumption", "lines[].bin"), ("production.post-time", "lines[].labourHours"), ("production.post-output", "lines[].lotExpiry") })
        {
            Assert.Equal("tertiary", (string?)Obj(Field(command, path)["ui"])["importance"]);
        }
    }

    [Theory]
    [InlineData("production.post-output", "lines[].serials", "text")]
    [InlineData("production.reserve", "serials", "text")]
    [InlineData("calendar.create", "nonWorkingDays", "date")]
    [InlineData("identity.assign-role", "companies", "uuid")]
    [InlineData("location.create", "bins", "text")]
    [InlineData("overhead-rule.set", "expenseAccounts", "text")]
    public void PW125_every_scalar_array_field_says_the_kind_of_its_items(string command, string path, string kind)
    {
        var items = Obj(Field(command, path)["items"]);
        Assert.Equal(kind, Str(items["kind"]));
        Assert.Null(items["options"]);
    }

    [Fact]
    public void PW125_an_enum_list_carries_its_options_and_a_lines_array_carries_no_items()
    {
        var items = Obj(Field("item.update", "lotAttributes")["items"]);
        Assert.Equal("enum", Str(items["kind"]));
        Assert.Equal(
            [("width", "Width", "Laius"), ("thickness", "Thickness", "Paksus"), ("length", "Length", "Pikkus"), ("weight", "Weight", "Kaal")],
            Arr(items["options"]).Select(Obj).Select(o => (Str(o["value"]), Str(Obj(o["label"])["en"]), Str(Obj(o["label"])["et"]))));

        var noItems = Arr(Metadata.Value["commands"]).Select(Obj)
            .SelectMany(c => Arr(c["fields"]).Select(Obj).Select(f => (Command: Str(c["name"]), Field: f)))
            .Where(x => Str(x.Field["kind"]) == "array")
            .Where(x =>
            {
                var path = Str(x.Field["path"]);
                var objectItems = Arr(Command(x.Command)["fields"]).Select(Obj).Any(f => Str(f["path"]).StartsWith(path + "[].", StringComparison.Ordinal));
                return objectItems == (x.Field["items"] is JsonObject);
            })
            .Select(x => $"{x.Command}.{Str(x.Field["path"])}")
            .ToList();
        Assert.Empty(noItems);
    }

    [Fact]
    public void PW125_the_option_labels_of_sharing_to_and_opening_value()
    {
        Assert.Equal(
            [("planned", "Planned share", "Plaanitud osa"), ("equivalent-units", "Equivalent units", "Ekvivalentühikud")],
            FieldOptions(Field("production.create-order", "sharing")));
        Assert.Equal(
            [("carrying", "Carrying amount", "Bilansiline väärtus"), ("fifo", "FIFO value", "FIFO väärtus")],
            FieldOptions(Field("item.change-costing-method", "openingValue")));
        Assert.Contains(FieldOptions(Field("item.change-costing-method", "to")), o => o.Value == "fifo");
    }

    private static (string Value, string En, string Et)[] FieldOptions(JsonObject field) =>
        [.. Arr(field["options"]).Select(o => o is JsonObject opt
            ? (Str(opt["value"]), Str(Obj(opt["label"])["en"]), Str(Obj(opt["label"])["et"]))
            : throw new Xunit.Sdk.XunitException($"{Str(field["path"])}: options must carry their en/et labels, got {field["options"]!.ToJsonString()}"))];

    // ==== Texts that change ==============================================================================================

    [Theory]
    [InlineData("reservation.short", "Line {line} is short of {shortage} {item}.", "Real {line} on puudu {shortage} kaupa {item}.")]
    [InlineData("production.over-output", "{requested} more is above the {allowed} allowed: {planned} planned, {output} output so far.", "Veel {requested} on üle lubatud {allowed}: plaanitud {planned}, toodetud seni {output}.")]
    [InlineData("production.backdated", "The order already has a posting on {lastDate}; post on or after that date.", "Tellimusel on juba kanne kuupäevaga {lastDate}; konteeri sellest kuupäevast alates.")]
    [InlineData("production.variance-previous-unsettled", "Settle the variances of {order} for {period} first.", "Arvelda tellimuse {order} hälbed kõigepealt perioodiks {period}.")]
    // manufacturing.md E90 / production-web.md PW-E30 (#515): the cap is per order, so the texts name the order.
    [InlineData("production.wip-reconciliation-too-large", "Production order {order} has more entries on WIP account {account} than the reconciliation reads.", "Tootmistellimusel {order} on lõpetamata toodangu kontol {account} rohkem kandeid, kui võrdlus loeb.")]
    public void Texts_the_error_and_warning_texts_that_change(string code, string en, string et)
    {
        var message = Obj(Obj(Obj(Metadata.Value["messages"])["errors"])[code]);
        Assert.Equal((en, et), Label(message["message"]));
    }

    [Fact]
    public void Texts_stock_reserved_says_reserveeritud_and_no_shipped_text_says_broneer()
    {
        var reserved = Obj(Obj(Obj(Metadata.Value["messages"])["errors"])["stock.reserved"]);
        Assert.Contains("reserveeritud", Str(Obj(reserved["message"])["et"]), StringComparison.Ordinal);
        Assert.DoesNotContain("roneer", Metadata.Value.ToJsonString(), StringComparison.Ordinal);
    }

    [Fact]
    public void No_command_is_added_and_the_new_queries_are_in_REST_and_the_contracts()
    {
        // [SCENARIO] PW125 "No command is added." No query has an MCP tool of its own (erratum PW-E20): the new queries
        // are in the UI metadata, REST serves them through OpenAPI's one generic /queries/{name} path (ProductionWebRestTests
        // read each), and since spec mcp-parity (#578, MP2) MCP reaches them through the generic `query` tool's `name` enum,
        // not through a tool of their own.
        Assert.True(Obj(Contracts.Value.ToOpenApi()["paths"]).ContainsKey("/queries/{name}"));
        var queries = Arr(Metadata.Value["queries"]).Select(q => Str(Obj(q)["name"])).ToHashSet(StringComparer.Ordinal);
        foreach (var query in new[] { "production.posting-list", "stock.reservations", "production.unit-costs", "production.absorption" })
        {
            Assert.Contains(query, queries);
        }

        var tools = Arr(Contracts.Value.ToMcpTools()["tools"]).Select(Obj).ToArray();
        var toolNames = tools.Select(t => Str(t["name"])).ToArray();
        var queryNames = Arr(Obj(Obj(Obj(Assert.Single(tools, t => Str(t["name"]) == "query")["inputSchema"])["properties"])["name"])["enum"])
            .Select(n => Str(n)).ToHashSet(StringComparer.Ordinal);
        foreach (var query in new[] { "production.posting-list", "production.wip-reconciliation", "production.absorption", "production.unit-costs", "stock.reservations" })
        {
            // No tool of its own: no tool name equals the query or mentions its own part, in either separator style.
            var own = query[(query.IndexOf('.', StringComparison.Ordinal) + 1)..];
            Assert.DoesNotContain(toolNames, n => n == query
                || n.Contains(own, StringComparison.Ordinal)
                || n.Contains(own.Replace('-', '_'), StringComparison.Ordinal));

            // Company-scoped, so reached through the generic query tool (spec mcp-parity MP2).
            Assert.Contains(query, queryNames);
        }
        Assert.DoesNotContain(Arr(Metadata.Value["commands"]).Select(c => Str(Obj(c)["name"])), n => n.StartsWith("production.", StringComparison.Ordinal) && !Labelled.Contains(n));
    }

    [Fact]
    public void Issue535_mock_production_views_match_server_views()
    {
        // #535: web/mock/productionViews.json is checked against the server's registered production views
        // (Inventory's item.change-costing-method + Manufacturing's production.* views) so the mock cannot drift.
        var serverViews = Catalog.Value.Views
            .Select(v => JsonNode.Parse(v)!.AsObject())
            .Where(o =>
            {
                var id = Str(o["id"]);
                return id == "item.change-costing-method" || id.StartsWith("production.", StringComparison.Ordinal);
            })
            .ToArray();
        var rendered = new JsonArray(serverViews.Select(o => (JsonNode)o.DeepClone()).ToArray())
            .ToJsonString(new JsonSerializerOptions { WriteIndented = true, Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping })
            .Replace("\r\n", "\n", StringComparison.Ordinal) + "\n";

        var path = Path.Combine(ContractSnapshots.RepoRoot, "web", "mock", "productionViews.json");
        if (string.Equals(Environment.GetEnvironmentVariable(ContractSnapshots.UpdateVariable), "1", StringComparison.Ordinal))
        {
            File.WriteAllText(path, rendered, new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }

        Assert.True(File.Exists(path), $"Missing {path}; run with {ContractSnapshots.UpdateVariable}=1 to generate.");
        var actual = File.ReadAllText(path).Replace("\r\n", "\n", StringComparison.Ordinal);
        Assert.Equal(rendered, actual);
    }
}
