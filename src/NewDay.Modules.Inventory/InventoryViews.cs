using System.Text.Json.Nodes;

namespace NewDay.Modules.Inventory;

/// <summary>
/// The views of the Inventory section (docs/specs/operations-web.md "Navigation" and "Thin form views"): a grid per list
/// at its place in the section, and the thin form views (generated layout) the lists and records create with.
/// </summary>
internal static class InventoryViews
{
    private static readonly JsonObject Section = new()
    {
        ["id"] = "inventory",
        ["title"] = new JsonObject { ["en"] = "Inventory", ["et"] = "Ladu" },
        ["order"] = 25,
    };

    /// <summary>A grid view of <paramref name="query"/> (the view id is the query name).</summary>
    /// <param name="section">The navigation section.</param>
    /// <param name="query">The query.</param>
    /// <param name="navOrder">The place in the section.</param>
    /// <param name="en">The English title.</param>
    /// <param name="et">The title in the second language (`et`).</param>
    /// <param name="scope">The scope that shows it, or null for every member.</param>
    /// <param name="create">The create form view, "false" for none, or null for the entity rule.</param>
    /// <param name="filters">The filters of the bar, in the query's order (LV50).</param>
    internal static string Grid(JsonObject section, string query, int navOrder, string en, string et, string? scope = null, string? create = null, string[]? filters = null)
    {
        var view = new JsonObject
        {
            ["id"] = query,
            ["version"] = 1,
            ["kind"] = "grid",
            ["title"] = new JsonObject { ["en"] = en, ["et"] = et },
            ["query"] = query,
            ["section"] = section.DeepClone(),
            ["navOrder"] = navOrder,
        };
        if (scope is not null)
        {
            view["scope"] = scope;
        }

        if (filters is { Length: > 0 })
        {
            view["filters"] = new JsonArray([.. filters.Select(f => (JsonNode)new JsonObject { ["field"] = f })]);
        }

        if (create == "false")
        {
            view["create"] = false;
        }
        else if (create is not null)
        {
            view["create"] = new JsonObject { ["view"] = create };
        }

        return view.ToJsonString();
    }

    /// <summary>A thin form view of <paramref name="command"/>: generated layout, optional <c>$today</c> default and preview.</summary>
    internal static string Form(string command, string en, string et, string? today = null, bool preview = false, JsonObject? fieldHints = null, JsonObject? queryPreview = null)
    {
        var view = new JsonObject
        {
            ["id"] = command,
            ["version"] = 1,
            ["kind"] = "form",
            ["title"] = new JsonObject { ["en"] = en, ["et"] = et },
            ["command"] = command,
        };
        if (today is not null)
        {
            view["defaults"] = new JsonObject { [today] = "$today" };
        }

        if (preview)
        {
            view["preview"] = "journal-lines";
        }

        if (fieldHints is not null)
        {
            view["fieldHints"] = fieldHints;
        }

        if (queryPreview is not null)
        {
            view["queryPreview"] = queryPreview;
        }

        return view.ToJsonString();
    }

    /// <summary>Every view the inventory module ships.</summary>
    internal static readonly string[] All =
    [
        Grid(Section, InventoryReadNames.ItemList, 10, "Items", "Kaubad", filters: ["tracking", "costingMethod", "blocked"]),
        Grid(Section, InventoryReadNames.LocationList, 20, "Locations", "Laod", filters: ["blocked"]),
        Grid(Section, InventoryReadNames.StockDocumentList, 30, "Stock documents", "Laodokumendid", create: "stock.post-receipt", filters: ["kind", "locationCode", "itemNo", "reversed", "postingDate"]),
        Grid(Section, InventoryReadNames.OnHand, 40, "Stock on hand", "Laoseis", create: "false", filters: ["itemNo", "locationCode"]),
        Grid(Section, InventoryReadNames.Position, 50, "Stock value", "Laoväärtus", create: "false", filters: ["itemNo", "locationCode", "costPending"]),
        Grid(Section, InventoryReadNames.Ledger, 60, "Stock ledger", "Laoliikumised", create: "false", filters: ["itemNo", "locationCode", "postingDate"]),
        Grid(Section, InventoryListNames.CostVersionList, 70, "Cost versions", "Kuluversioonid", "standard-cost.manage", "standard-cost.create-version"),
        Grid(Section, InventoryListNames.StandardCostList, 75, "Standard costs", "Standardkulud", "standard-cost.manage", "standard-cost.set", filters: ["costingMethod", "activeVersion"]),
        Grid(Section, InventoryListNames.PostingSetupList, 80, "Inventory posting setup", "Varude konteerimise seadistus", "inventory.setup", "inventory.set-posting-setup"),
        Form("stock.post-receipt", "New stock receipt", "Uus laosissetulek", "postingDate", preview: true),
        Form("inventory.set-posting-setup", "Set inventory posting setup", "Määra varude konteerimine"),
        Form("standard-cost.create-version", "New cost version", "Uus kuluversioon", "effectiveDate"),
        Form("standard-cost.set", "Set standard cost", "Määra standardkulu"),
        Form("standard-cost.activate", "Activate standard cost", "Aktiveeri standardkulu", "postingDate", preview: true),
        Form(
            "item.change-costing-method",
            "Change costing method",
            "Muuda kulumeetodit",
            "postingDate",
            preview: true,
            queryPreview: new JsonObject
            {
                ["query"] = InventoryM2ReadNames.CostingMethodChangeEffect,
                ["filters"] = new JsonObject { ["itemNo"] = "$itemNo", ["date"] = "$postingDate" },
                ["title"] = new JsonObject { ["en"] = "Effect of the change", ["et"] = "Muutuse mõju" },
            }),
        Form("item.reverse-costing-method-change", "Reverse costing method change", "Tühista kulumeetodi muutus", "postingDate", preview: true),
        Form(
            "lot.correct-attributes",
            "Correct lot dimensions",
            "Paranda partii mõõtmeid",
            fieldHints: new JsonObject { ["lot"] = new JsonObject { ["lookup"] = "lot", ["lookupFilter"] = new JsonObject { ["itemNo"] = "$itemNo" } } }),
    ];

    /// <summary>The Inventory section (Orders' order posting setup list sits in it too).</summary>
    internal static JsonObject InventorySection => (JsonObject)Section.DeepClone();
}
