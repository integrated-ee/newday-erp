using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using NewDay.Host.Identity;
using NewDay.Kernel;
using static NewDay.Contracts.Tests.JsonRead;

namespace NewDay.Contracts.Tests;

/// <summary>
/// docs/specs/operations-web.md (#504) in the generated contracts and views of the shipped distribution: the sidebar
/// entries of Inventory and Manufacturing and the order documents in Sales and Purchases (OW1, OW3, OW8), the thin form
/// views (OW7, OW15, OW21, OW50, OW72), the list columns, search, sort, ranges, filters and option texts (section "The
/// lists", "Texts"), the record actions and related lists (OW12, OW13, OW20, OW22, OW33–OW37, OW51, OW54, OW54a, OW60,
/// OW71–OW80), the lookups (OW38, OW75), <c>OpenField</c> and <c>[Link]</c> (OW17, OW17a, OW19), <c>Each</c> (OW55) and
/// the generated-contract rows of OW95. Only contract and view names are used (no new C# type), so this file compiles
/// today and fails until the change ships.
/// </summary>
public sealed class OperationsWebContractTests
{
    private static readonly Lazy<ModuleCatalog> Catalog = new(() => ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules()));

    private static readonly Lazy<ContractSet> Contracts = new(() => ContractSet.Generate(Catalog.Value).WithCommandScopes(ScopeCatalog.Default.ScopeFor));

    private static readonly Lazy<JsonObject> Metadata = new(() => Contracts.Value.ToUiMetadata());

    private static Dictionary<string, JsonElement> Views() =>
        Catalog.Value.Views.Select(v => JsonElement.Parse(v)).ToDictionary(v => v.GetProperty("id").GetString()!, StringComparer.Ordinal);

    private static JsonElement View(string id) =>
        Views().TryGetValue(id, out var view) ? view : throw new Xunit.Sdk.XunitException($"The distribution must ship the view '{id}' (operations-web.md).");

    private static JsonObject Query(string name) =>
        Arr(Metadata.Value["queries"]).Select(Obj).SingleOrDefault(q => Str(q["name"]) == name)
            ?? throw new Xunit.Sdk.XunitException($"The UI metadata has no query '{name}' (operations-web.md).");

    private static JsonObject Record(string entity) =>
        Arr(Metadata.Value["records"]).Select(Obj).SingleOrDefault(r => Str(r["entity"]) == entity)
            ?? throw new Xunit.Sdk.XunitException($"The UI metadata has no record '{entity}' (operations-web.md).");

    private static JsonObject Column(JsonObject query, string name) =>
        Arr(query["columns"]).Select(Obj).SingleOrDefault(c => Str(c["name"]) == name)
            ?? throw new Xunit.Sdk.XunitException($"{Str(query["name"])} has no column '{name}'.");

    private static bool Hidden(JsonObject column) => column["hints"] is JsonObject hints && hints["hidden"] is JsonValue h && h.GetValue<bool>();

    private static string[] StringsOrEmpty(JsonNode? node) => node is JsonArray array ? [.. array.Select(Str)] : [];

    private static JsonObject[] Actions(JsonObject record) => record["actions"] is JsonArray a ? [.. a.Select(Obj)] : [];

    private static JsonObject Action(string entity, string command, string? en = null)
    {
        var actions = Actions(Record(entity)).Where(a => Str(a["command"]) == command).ToArray();
        if (en is not null)
        {
            actions = [.. actions.Where(a => a["label"] is JsonObject l && (string?)l["en"] == en)];
        }

        return actions.Length == 1
            ? actions[0]
            : throw new Xunit.Sdk.XunitException($"Record '{entity}' must offer exactly one action {command}{(en is null ? "" : $" labelled '{en}'")}; found {actions.Length}.");
    }

    private static Dictionary<string, string> Prefill(JsonObject action) =>
        Obj(action["prefill"]).ToDictionary(p => p.Key, p => Str(p.Value), StringComparer.Ordinal);

    private static (string En, string Et) Label(JsonNode? label) => (Str(Obj(label)["en"]), Str(Obj(label)["et"]));

    // ==== 1. Navigation (OW1, OW3, OW8) ===============================================================================

    private static readonly Dictionary<string, (string En, string Et, int Order)> Sections = new(StringComparer.Ordinal)
    {
        ["sales"] = ("Sales", "Müük", 10),
        ["purchases"] = ("Purchases", "Ost", 20),
        ["inventory"] = ("Inventory", "Ladu", 25),
        ["manufacturing"] = ("Manufacturing", "Tootmine", 27),
    };

    /// <summary>The entries table of the spec: view (= query), section, navOrder, en, et, scope, create (null: entity rule; "false"; else the form view).</summary>
    public static readonly (string Id, string Section, int NavOrder, string En, string Et, string? Scope, string? Create)[] Entries =
    [
        ("sales.order-list", "sales", 25, "Sales orders", "Müügitellimused", null, "sales.create-order"),
        ("sales.shipment-list", "sales", 27, "Shipments", "Lähetused", null, "false"),
        ("sales.return-list", "sales", 45, "Customer returns", "Kliendi tagastused", null, "sales.post-return-receipt"),
        ("purchase.order-list", "purchases", 15, "Purchase orders", "Ostutellimused", null, "purchase.create-order"),
        ("purchase.receipt-list", "purchases", 17, "Receipts", "Kauba vastuvõtud", null, "false"),
        ("purchase.return-list", "purchases", 35, "Returns to vendors", "Tagastused hankijatele", null, "purchase.post-return-shipment"),
        ("item.list", "inventory", 10, "Items", "Kaubad", null, null),
        ("location.list", "inventory", 20, "Locations", "Laod", null, null),
        ("stock.document-list", "inventory", 30, "Stock documents", "Laodokumendid", null, "stock.post-receipt"),
        ("stock.on-hand", "inventory", 40, "Stock on hand", "Laoseis", null, "false"),
        ("stock.position", "inventory", 50, "Stock value", "Laoväärtus", null, "false"),
        ("stock.ledger", "inventory", 60, "Stock ledger", "Laoliikumised", null, "false"),
        ("cost-version.list", "inventory", 70, "Cost versions", "Kuluversioonid", "standard-cost.manage", "standard-cost.create-version"),
        ("standard-cost.list", "inventory", 75, "Standard costs", "Standardkulud", "standard-cost.manage", "standard-cost.set"),
        ("inventory-posting-setup.list", "inventory", 80, "Inventory posting setup", "Varude konteerimise seadistus", "inventory.setup", "inventory.set-posting-setup"),
        ("order-posting-setup.list", "inventory", 90, "Order posting setup", "Tellimuste konteerimise seadistus", "inventory.setup", "order.set-posting-setup"),
        ("bom.list", "manufacturing", 40, "BOMs", "Kooslused", "manufacturing.setup", "bom.save-version"),
        ("routing.list", "manufacturing", 50, "Routings", "Marsruudid", "manufacturing.setup", "routing.save-version"),
        ("bom.where-used", "manufacturing", 60, "Where used", "Kasutuskohad", "manufacturing.setup", "false"),
        ("work-center.list", "manufacturing", 70, "Work centers", "Töökeskused", "manufacturing.setup", null),
        ("overhead-rule.list", "manufacturing", 80, "Overhead rules", "Üldkulu reeglid", "manufacturing.setup", "overhead-rule.set"),
    ];

    public static TheoryData<string> EntryIds() => [.. Entries.Select(e => e.Id)];

    [Theory]
    [MemberData(nameof(EntryIds))]
    public void OW1_each_entry_is_a_grid_with_its_section_place_title_scope_and_query(string id)
    {
        // [SCENARIO] OW1: every view of the entries table exists with exactly that section id, en/et title, section order,
        // navOrder, scope and query; the view id equals its query name.
        var entry = Entries.Single(e => e.Id == id);
        var view = View(id);

        Assert.Equal("grid", view.GetProperty("kind").GetString());
        Assert.Equal(id, view.GetProperty("query").GetString());
        Assert.Equal((entry.En, entry.Et), (view.GetProperty("title").GetProperty("en").GetString(), view.GetProperty("title").GetProperty("et").GetString()));
        var section = view.GetProperty("section");
        var (sectionEn, sectionEt, order) = Sections[entry.Section];
        Assert.Equal(entry.Section, section.GetProperty("id").GetString());
        Assert.Equal((sectionEn, sectionEt, order), (section.GetProperty("title").GetProperty("en").GetString(), section.GetProperty("title").GetProperty("et").GetString(), section.GetProperty("order").GetInt32()));
        Assert.Equal(entry.NavOrder, view.GetProperty("navOrder").GetInt32());
        Assert.Equal(entry.Scope, view.TryGetProperty("scope", out var scope) ? scope.GetString() : null);
    }

    [Fact]
    public void OW1_OW3_the_manufacturing_section_lists_the_production_views_at_10_to_35_before_the_M1_entries()
    {
        // [SCENARIO] OW3 as amended by production-web.md (#517, PW1): the five production views take 10, 20, 30, 32 and 35;
        // the M1 entries keep 40 … 80 (erratum E1 is superseded: the production views now exist).
        var manufacturing = Views().Values
            .Where(v => v.TryGetProperty("section", out var s) && s.GetProperty("id").GetString() == "manufacturing")
            .ToDictionary(v => v.GetProperty("navOrder").GetInt32(), v => v.GetProperty("id").GetString());

        // planning.md MRP80 (#492): Material requirements 36, Planned orders 37, Planning proposals 38 (P3), Planning setup
        // 90, Sourcing 91 (PE17) and Cutting patterns 92 (P2, PE24). shop-floor-planning-board.md §1 (#154, SF1, PB1): Shop floor
        // terminal 15 and Planning board 25 (pages, no scope).
        Assert.Equal([10, 15, 20, 25, 30, 32, 35, 36, 37, 38, 40, 50, 60, 70, 80, 90, 91, 92], manufacturing.Keys.Order());
        Assert.Equal(["production.shop-floor", "production.planning-board"], new[] { 15, 25 }.Select(n => manufacturing[n]));
        Assert.Equal(
            ["production.order-list", "production.posting-list", "production.wip", "production.wip-reconciliation", "production.absorption"],
            new[] { 10, 20, 30, 32, 35 }.Select(n => manufacturing[n]));
    }

    [Fact]
    public void OW3_the_sales_purchases_inventory_and_manufacturing_entries_in_navigation_order()
    {
        // [SCENARIO] OW3: the order of the links inside each of the four sections (titles en); planning.md MRP80 (#492) adds
        // Material requirements (36), Planned orders (37), Planning proposals (38, P3), Planning setup (90), Sourcing (91, PE17) and Cutting patterns (92,
        // P2, PE24) to Manufacturing; shop-floor-planning-board.md §1 (#154) adds Shop floor terminal (15) and Planning board (25).
        static string[] Titles(string section) => [.. Views().Values
            .Where(v => v.GetProperty("kind").GetString() is "grid" or "page")
            .Where(v => v.TryGetProperty("section", out var s) && s.GetProperty("id").GetString() == section)
            .OrderBy(v => v.GetProperty("navOrder").GetInt32())
            .Select(v => v.GetProperty("title").GetProperty("en").GetString()!)];

        // sales-invoice-drafts (#350): Invoice drafts (28), after shipments and before invoices.
        Assert.Equal(["Customers", "Quotes", "Sales orders", "Shipments", "Invoice drafts", "Sales invoices", "Sales credit memos", "Customer returns"], Titles("sales"));
        Assert.Equal(["Vendors", "Purchase orders", "Receipts", "Purchase invoices", "Purchase credit memos", "Returns to vendors", "Inbound e-invoices"], Titles("purchases"));
        Assert.Equal(
            ["Items", "Locations", "Stock documents", "Stock on hand", "Stock value", "Stock ledger", "Cost versions", "Standard costs", "Inventory posting setup", "Order posting setup"],
            Titles("inventory"));
        Assert.Equal(
            ["Production orders", "Shop floor terminal", "Production postings", "Planning board", "Work in progress", "WIP reconciliation", "Absorption", "Material requirements", "Planned orders", "Planning proposals", "BOMs", "Routings", "Where used", "Work centers", "Overhead rules", "Planning setup", "Sourcing", "Cutting patterns"],
            Titles("manufacturing"));
    }

    [Theory]
    [MemberData(nameof(EntryIds))]
    public void OW8_OW7_each_list_names_its_create_form_offers_none_with_create_false_or_falls_back_to_the_entity_rule(string id)
    {
        // [SCENARIO] OW8, OW7: `create` is false (no New whatever the entity's commands), a form view of the shipped
        // distribution, or absent (listCreate's fallback to <entity>.create, #221). Never `true`.
        var entry = Entries.Single(e => e.Id == id);
        var view = View(id);
        var has = view.TryGetProperty("create", out var create);

        switch (entry.Create)
        {
            case null:
                Assert.False(has, $"{id} takes the entity rule (<entity>.create), so it names no create.");
                break;
            case "false":
                Assert.True(has, $"{id} must say create: false (its entity has a create command it must not offer).");
                Assert.Equal(JsonValueKind.False, create.ValueKind);
                break;
            default:
                Assert.True(has && create.ValueKind == JsonValueKind.Object, $"{id} must name its create form.");
                Assert.Equal(entry.Create, create.GetProperty("view").GetString());
                Assert.Equal("form", View(entry.Create).GetProperty("kind").GetString());
                break;
        }
    }

    [Fact]
    public void OW7_no_shipped_grid_says_create_true()
    {
        Assert.DoesNotContain(Views().Values, v => v.TryGetProperty("create", out var c) && c.ValueKind == JsonValueKind.True);
    }

    // ==== Thin form views (OW7, OW15, OW21, OW50, OW72, OW73) ========================================================

    /// <summary>The thin form views: id (= command), en, et, the `$today` default or null, journal-lines preview.</summary>
    public static readonly (string Id, string En, string Et, string? Today, bool Preview)[] Forms =
    [
        ("sales.create-order", "New sales order", "Uus müügitellimus", "orderDate", false),
        ("sales.post-return-receipt", "New customer return", "Uus kliendi tagastus", "postingDate", true),
        ("purchase.create-order", "New purchase order", "Uus ostutellimus", "orderDate", false),
        ("purchase.post-return-shipment", "New return to vendor", "Uus tagastus hankijale", "postingDate", true),
        ("stock.post-receipt", "New stock receipt", "Uus laosissetulek", "postingDate", true),
        ("inventory.set-posting-setup", "Set inventory posting setup", "Määra varude konteerimine", null, false),
        ("order.set-posting-setup", "Set order posting setup", "Määra tellimuste konteerimine", null, false),
        ("standard-cost.create-version", "New cost version", "Uus kuluversioon", "effectiveDate", false),
        ("standard-cost.set", "Set standard cost", "Määra standardkulu", null, false),
        ("standard-cost.activate", "Activate standard cost", "Aktiveeri standardkulu", "postingDate", true),
        ("bom.save-version", "New BOM version", "Uus koosluse versioon", "validFrom", false),
        ("routing.save-version", "New routing version", "Uus marsruudi versioon", "validFrom", false),
        ("overhead-rule.set", "Set overhead rule", "Määra üldkulu reegel", "validFrom", false),
        ("bom.certify", "Certify BOM version", "Kinnita koosluse versioon", null, false),
        ("bom.close-version", "Close BOM version", "Sulge koosluse versioon", null, false),
        ("routing.certify", "Certify routing version", "Kinnita marsruudi versioon", null, false),
        ("routing.close-version", "Close routing version", "Sulge marsruudi versioon", null, false),
    ];

    public static TheoryData<string> FormIds() => [.. Forms.Select(f => f.Id)];

    [Theory]
    [MemberData(nameof(FormIds))]
    public void OW7_each_thin_form_view_names_its_command_with_en_et_title_defaults_and_preview(string id)
    {
        // [SCENARIO] OW7, OW15, OW21, OW50: { id, version 1, kind form, title, command } without sections (generated
        // layout), `$today` defaults, and the journal-lines preview on posting commands.
        var form = Forms.Single(f => f.Id == id);
        var view = View(id);

        Assert.Equal("form", view.GetProperty("kind").GetString());
        Assert.Equal(1, view.GetProperty("version").GetInt32());
        Assert.Equal(id, view.GetProperty("command").GetString());
        Assert.NotNull(Contracts.Value.FindCommand(id));
        Assert.Equal((form.En, form.Et), (view.GetProperty("title").GetProperty("en").GetString(), view.GetProperty("title").GetProperty("et").GetString()));
        Assert.False(view.TryGetProperty("sections", out _), $"{id} is a thin form view: generated layout, no sections.");
        Assert.False(view.TryGetProperty("section", out _));
        Assert.False(view.TryGetProperty("navOrder", out _));

        if (form.Today is null)
        {
            Assert.False(view.TryGetProperty("defaults", out var none) && none.EnumerateObject().Any(), $"{id} has no defaults.");
        }
        else
        {
            var defaults = view.GetProperty("defaults").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString());
            Assert.Equal(new Dictionary<string, string?> { [form.Today] = "$today" }, defaults);
        }

        Assert.Equal(form.Preview ? "journal-lines" : null, view.TryGetProperty("preview", out var preview) ? preview.GetString() : null);
    }

    [Theory]
    [InlineData("bom.certify", "bom-version", "draft")]
    [InlineData("bom.close-version", "bom-version", "certified")]
    [InlineData("routing.certify", "routing-version", "draft")]
    [InlineData("routing.close-version", "routing-version", "certified")]
    public void OW72_OW73_the_version_forms_pick_the_version_of_the_item_in_the_right_status(string id, string lookup, string status)
    {
        // [SCENARIO] OW72, OW73, OW76: the picker asks <lookup>?itemNo=<the form's item>&status=<draft|certified>.
        var hint = View(id).GetProperty("fieldHints").GetProperty("versionCode");

        Assert.Equal(lookup, hint.GetProperty("lookup").GetString());
        var filter = hint.GetProperty("lookupFilter").EnumerateObject().ToDictionary(p => p.Name, p => p.Value.GetString());
        Assert.Equal(new Dictionary<string, string?> { ["itemNo"] = "$itemNo", ["status"] = status }, filter);
    }

    [Fact]
    public void OW7_every_lookupFilter_of_the_version_forms_names_filters_its_lookup_declares()
    {
        // [SCENARIO] OW7: "every lookupFilter names filters its lookup declares (itemNo, status)".
        var lookups = Arr(Metadata.Value["lookups"]).Select(Obj).ToDictionary(l => Str(l["entity"]), l => StringsOrEmpty(l["filters"]), StringComparer.Ordinal);
        foreach (var id in new[] { "bom.certify", "bom.close-version", "routing.certify", "routing.close-version" })
        {
            var hint = View(id).GetProperty("fieldHints").GetProperty("versionCode");
            var lookup = hint.GetProperty("lookup").GetString()!;
            Assert.True(lookups.TryGetValue(lookup, out var filters), $"{id}: lookup '{lookup}' must be registered.");
            Assert.All(hint.GetProperty("lookupFilter").EnumerateObject(), p => Assert.Contains(p.Name, filters));
        }
    }

    // ==== The lists: columns, search, sort, ranges, filters ===========================================================

    /// <summary>
    /// The lists of the spec: visible columns in order as "name:type" (decimal(6) as "decimal6"), search, the default sort
    /// (the only sortable member, decision 6; null where the spec's default order is several columns), ranges, and the
    /// filters each must declare. Hidden members are not listed.
    /// </summary>
    public static readonly (string Query, string Columns, string Search, string? Sort, string Ranges, string Filters)[] Lists =
    [
        ("item.list", "no:text description:text unit:text productGroup:text tracking:enum costingMethod:enum blocked:boolean", "no description", "no", "", "tracking costingMethod blocked productGroup"),
        ("location.list", "code:text name:text binsRequired:boolean blocked:boolean", "code name", "code", "", "blocked"),
        ("stock.document-list", "no:text kind:enum postingDate:date locationCode:text reversed:boolean", "no", "-postingDate", "postingDate", "kind locationCode itemNo reversed"),
        ("stock.on-hand", "itemNo:text description:text unit:text locationCode:text bin:text lot:text lotExpiry:date serial:text quantity:decimal6", "itemNo description lot serial", null, "", "itemNo locationCode bin lot serial"),
        ("stock.position", "itemNo:text description:text unit:text locationCode:text quantity:decimal6 value:money unitCost:decimal6 costPending:boolean", "itemNo description", null, "", "itemNo locationCode costPending"),
        ("stock.ledger", "postingDate:date documentNo:text kind:enum itemNo:text locationCode:text bin:text lot:text serial:text quantity:decimal6 value:money cost:money costStatus:enum", "documentNo", "-postingDate", "postingDate", "itemNo locationCode documentNo"),
        ("cost-version.list", "code:text description:text effectiveDate:date", "code description", "-effectiveDate", "", ""),
        ("standard-cost.list", "itemNo:text description:text costingMethod:enum activeVersion:text activeFrom:date activeTotal:decimal6", "itemNo description", "itemNo", "", "costingMethod activeVersion"),
        ("standard-cost.version-items", "itemNo:text description:text costingMethod:enum source:enum total:decimal6 activeVersion:text activeTotal:decimal6 quantityOnHand:decimal6 revaluation:money active:boolean", "itemNo description", "itemNo", "", "versionCode costingMethod active"),
        ("inventory-posting-setup.list", "productGroup:text inventoryAccount:text adjustmentAccount:text purchasePriceVarianceAccount:text standardRevaluationAccount:text", "productGroup", "productGroup", "", ""),
        ("order-posting-setup.list", "productGroup:text grniAccount:text shippedNotInvoicedAccount:text cogsAccount:text priceDifferenceAccount:text", "productGroup", "productGroup", "", ""),
        ("sales.order-list", "no:text orderDate:date customerName:text currency:text netTotal:money status:enum shipmentStatus:enum invoiceStatus:enum changedSinceRelease:boolean", "no customerName", "-orderDate", "orderDate", "customerId status itemNo"),
        ("sales.shipment-list", "no:text orderNo:text customerName:text postingDate:date reversed:boolean", "no orderNo customerName", "-postingDate", "postingDate", "orderNo customerId reversed"),
        ("sales.return-list", "no:text customerName:text postingDate:date notCreditedQuantity:decimal6 reversed:boolean", "no customerName", "-postingDate", "postingDate", "customerId reversed"),
        ("purchase.order-list", "no:text orderDate:date vendorName:text currency:text netTotal:money status:enum receiptStatus:enum invoiceStatus:enum changedSinceIssue:boolean", "no vendorName", "-orderDate", "orderDate", "vendorId status itemNo"),
        ("purchase.receipt-list", "no:text orderNo:text vendorName:text postingDate:date opening:boolean reversed:boolean", "no orderNo vendorName", "-postingDate", "postingDate", "orderNo vendorId reversed"),
        ("purchase.return-list", "no:text vendorName:text postingDate:date notCreditedValue:money reversed:boolean", "no vendorName", "-postingDate", "postingDate", "vendorId reversed"),
        ("bom.list", "itemNo:text description:text currentVersion:text currentValidFrom:date versions:integer hasDraft:boolean", "itemNo description", "itemNo", "", "hasDraft"),
        ("routing.list", "itemNo:text description:text currentVersion:text currentValidFrom:date versions:integer hasDraft:boolean", "itemNo description", "itemNo", "", "hasDraft"),
        ("bom.where-used", "componentItemNo:text itemNo:text versionCode:text quantityPer:decimal6", "", null, "", "componentItemNo"),
        ("work-center.list", "code:text name:text kind:enum vendorName:text labourRate:decimal6 machineRate:decimal6 blocked:boolean", "code name", "code", "", "kind blocked"),
        ("overhead-rule.list", "code:text basis:enum rate:decimal6 workCenterCode:text scopeItemNo:text scopeProductGroup:text absorptionAccount:text validFrom:date", "code", "code", "", "basis"),
    ];

    public static TheoryData<string> ListNames() => [.. Lists.Select(l => l.Query)];

    private static string Shape(JsonObject column)
    {
        var type = Str(column["type"]);
        return type == "decimal" && column["scale"] is JsonValue s && s.GetValue<int>() == 6 ? "decimal6" : type;
    }

    [Theory]
    [MemberData(nameof(ListNames))]
    public void Lists_each_shows_exactly_its_columns_in_order_and_hides_the_rest(string name)
    {
        // [SCENARIO] "The lists": columns are the row's members in order; [Hidden] members (party ids, versionCode,
        // documentEntity, the ledger's version, canInvoice) are not shown.
        var expected = Lists.Single(l => l.Query == name).Columns.Split(' ');
        var visible = Arr(Query(name)["columns"]).Select(Obj).Where(c => !Hidden(c)).Select(c => $"{Str(c["name"])}:{Shape(c)}").ToArray();

        Assert.Equal(expected, visible);
    }

    [Theory]
    [MemberData(nameof(ListNames))]
    public void Lists_each_searches_sorts_and_ranges_as_the_spec_says(string name)
    {
        // [SCENARIO] "The lists" (LU10 search, decision 6 sort, decision 5 ranges): search = the named columns; the only
        // sortable member is the default order's (default order and its exact reverse only); the date ranges.
        var list = Lists.Single(l => l.Query == name);
        var query = Query(name);

        Assert.Equal(list.Search.Split(' ', StringSplitOptions.RemoveEmptyEntries), StringsOrEmpty(query["search"]));
        Assert.Equal(list.Ranges.Split(' ', StringSplitOptions.RemoveEmptyEntries), StringsOrEmpty(query["ranges"]));
        var sortable = StringsOrEmpty(query["sortable"]);
        Assert.True(sortable.Length <= 1, $"{name}: decision 6 allows the default order and its reverse only; sortable is [{string.Join(", ", sortable)}].");
        if (list.Sort is { } sort)
        {
            Assert.Equal(sort, (string?)query["defaultSort"]);
            Assert.Equal([sort.TrimStart('-')], sortable);
        }
    }

    [Theory]
    [MemberData(nameof(ListNames))]
    public void Lists_each_declares_its_filters_and_never_the_old_from_and_to(string name)
    {
        // [SCENARIO] "The lists", decision 5: the filters of the table are declared (vendorId on the purchase order and
        // receipt lists newly), and the hidden `from` / `to` are gone (OW19a, OW30a).
        var expected = Lists.Single(l => l.Query == name).Filters.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var filters = StringsOrEmpty(Query(name)["filters"]);

        Assert.All(expected, f => Assert.Contains(f, filters));
        Assert.DoesNotContain("from", filters);
        Assert.DoesNotContain("to", filters);
    }

    [Theory]
    [InlineData("stock.document-list", "itemNo")]
    [InlineData("standard-cost.version-items", "versionCode")]
    [InlineData("sales.order-list", "customerId")]
    [InlineData("sales.shipment-list", "customerId")]
    [InlineData("sales.return-list", "customerId")]
    [InlineData("purchase.order-list", "vendorId")]
    [InlineData("purchase.receipt-list", "vendorId")]
    [InlineData("purchase.return-list", "vendorId")]
    [InlineData("stock.ledger", "documentEntity")]
    [InlineData("stock.ledger", "version")]
    public void Lists_hidden_members_are_hidden(string query, string member)
    {
        Assert.True(Hidden(Column(Query(query), member)), $"{query}.{member} must be [Hidden].");
    }

    [Theory]
    [InlineData("item.list", "item")]
    [InlineData("location.list", "location")]
    [InlineData("stock.document-list", "stock-document")]
    [InlineData("stock.on-hand", "item")]
    [InlineData("stock.position", "item")]
    [InlineData("cost-version.list", "cost-version")]
    [InlineData("standard-cost.list", "standard-cost")]
    [InlineData("standard-cost.version-items", "standard-cost")]
    [InlineData("inventory-posting-setup.list", "inventory-posting-setup")]
    [InlineData("order-posting-setup.list", "order-posting-setup")]
    [InlineData("sales.order-list", "sales-order")]
    [InlineData("sales.shipment-list", "sales-shipment")]
    [InlineData("sales.return-list", "sales-return")]
    [InlineData("purchase.order-list", "purchase-order")]
    [InlineData("purchase.receipt-list", "purchase-receipt")]
    [InlineData("purchase.return-list", "purchase-return")]
    [InlineData("bom.list", "bom")]
    [InlineData("routing.list", "routing")]
    [InlineData("bom.where-used", "bom")]
    [InlineData("work-center.list", "work-center")]
    [InlineData("overhead-rule.list", "overhead-rule")]
    public void Lists_each_row_opens_the_record_of_the_entries_table(string query, string entity)
    {
        // [SCENARIO] OW1 ("Row opens"): the query's entity is the record a row opens (with OpenField where the row's id is
        // another member).
        Assert.Equal(entity, Str(Query(query)["entity"]));
        Assert.Contains(Arr(Metadata.Value["records"]).Select(r => Str(Obj(r)["entity"])), e => e == entity);
    }

    // ==== OpenField and [Link] (OW17, OW17a, OW19, OW95) ==============================================================

    [Theory]
    [InlineData("stock.on-hand", "itemNo")]
    [InlineData("stock.position", "itemNo")]
    [InlineData("bom.where-used", "itemNo")]
    [InlineData("stock.ledger", "documentNo")]
    public void OW95_OW17_queries_name_their_openField(string query, string member)
    {
        // [SCENARIO] OW17, OW95: `queries[].openField` on the four queries.
        Assert.Equal(member, (string?)Query(query)["openField"]);
        Assert.NotNull(Column(Query(query), member));
    }

    [Fact]
    public void OW95_no_other_query_has_an_openField()
    {
        var with = Arr(Metadata.Value["queries"]).Select(Obj).Where(q => q["openField"] is not null).Select(q => Str(q["name"])).Order(StringComparer.Ordinal);

        // production-web.md (#517, PW125) adds production.absorption, production.unit-costs, stock.reservations and stock.lots;
        // planning.md MRP80 and MRP81 (#492) add planning.requirements (a row opens the item).
        Assert.Equal(
            ["bom.where-used", "planning.requirements", "production.absorption", "production.unit-costs", "stock.ledger", "stock.lots", "stock.on-hand", "stock.position", "stock.reservations"],
            with);
    }

    [Fact]
    public void OW19_the_ledgers_document_number_links_to_the_record_named_by_the_hidden_documentEntity()
    {
        // [SCENARIO] OW19, OW95: [Link("documentEntity", "documentNo")] on documentNo (GJU53); documentEntity hidden.
        var ledger = Query("stock.ledger");
        var link = Obj(Obj(Column(ledger, "documentNo")["hints"])["link"]);

        Assert.Equal(("documentEntity", "documentNo"), (Str(link["entityField"]), Str(link["idField"])));
        Assert.True(Hidden(Column(ledger, "documentEntity")));
    }

    /// <summary>A toy list whose OpenField names a member the row type does not have (OW17a).</summary>
    public sealed record OpenFieldToyRow([Hidden] string Id, [Label("en", "Item"), Label("et", "Kaup")] string ItemNo);

    /// <summary>Sets the proposed <c>QueryDefinition.OpenField</c> (SIGNATURES.md): <c>WithOpenField(member)</c> or an init-only <c>OpenField</c>.</summary>
    internal static QueryDefinition WithOpenField(QueryDefinition query, string member)
    {
        var with = typeof(QueryDefinition).GetMethod("WithOpenField", BindingFlags.Public | BindingFlags.Instance, [typeof(string)]);
        if (with is not null)
        {
            try
            {
                return (QueryDefinition)with.Invoke(query, [member])!;
            }
            catch (TargetInvocationException e) when (e.InnerException is not null)
            {
                throw e.InnerException;
            }
        }

        var property = typeof(QueryDefinition).GetProperty("OpenField", BindingFlags.Public | BindingFlags.Instance);
        Assert.True(property is not null && property.CanWrite, "QueryDefinition must gain OpenField (operations-web.md, SIGNATURES.md).");
        property.SetValue(query, member);
        return query;
    }

    private sealed class OpenFieldToyModule(string member) : IModule
    {
        public string Name => "openfield";

        public void Register(IModuleBuilder builder) => builder
            .Query(WithOpenField(QueryDefinition.For<OpenFieldToyRow>("openfield.list", "openfield-row", (_, _, _) => Task.FromResult(new QueryPage([], null))), member));
    }

    [Fact]
    public void OW17a_an_openField_member_the_row_lacks_is_a_catalog_problem_naming_the_query_and_the_member()
    {
        // [SCENARIO] OW17a: a toy query naming an OpenField member its row type lacks → catalog problem naming both.
        var error = Xunit.Record.Exception(() => ContractSet.Generate(ModuleCatalog.Build([new OpenFieldToyModule("serialNo")])));

        Assert.NotNull(error);
        var text = error is ContractGenerationException g ? string.Join(" | ", g.Problems) : error.Message;
        Assert.Contains("openfield.list", text, StringComparison.Ordinal);
        Assert.Contains("serialNo", text, StringComparison.Ordinal);
    }

    [Fact]
    public void OW17a_an_openField_member_the_row_has_generates_queries_openField()
    {
        var contracts = ContractSet.Generate(ModuleCatalog.Build([new OpenFieldToyModule("itemNo")]));
        var query = Arr(contracts.ToUiMetadata()["queries"]).Select(Obj).Single(q => Str(q["name"]) == "openfield.list");

        Assert.Equal("itemNo", (string?)query["openField"]);
    }

    // ==== Option texts and column labels (section "Texts") ============================================================

    /// <summary>The option labels of section "Texts": query, column, value, en, et.</summary>
    public static readonly (string Query, string Column, string Value, string En, string Et)[] Options =
    [
        ("item.list", "tracking", "none", "None", "Puudub"),
        ("item.list", "tracking", "lot", "Lot", "Partii"),
        ("item.list", "tracking", "serial", "Serial number", "Seerianumber"),
        ("item.list", "tracking", "lot-and-serial", "Lot and serial number", "Partii ja seerianumber"),
        ("item.list", "costingMethod", "average", "Moving average", "Libisev keskmine"),
        ("item.list", "costingMethod", "fifo", "FIFO", "FIFO"),
        ("item.list", "costingMethod", "standard", "Standard", "Standardkulu"),
        ("item.list", "costingMethod", "specific", "Specific", "Individuaalne"),
        ("standard-cost.version-items", "costingMethod", "standard", "Standard", "Standardkulu"),
        ("stock.document-list", "kind", "receipt", "Receipt", "Sissetulek"),
        ("stock.document-list", "kind", "issue", "Issue", "Väljaminek"),
        ("stock.document-list", "kind", "transfer", "Transfer", "Ülekanne"),
        ("stock.document-list", "kind", "bin-move", "Bin move", "Riiulivahetus"),
        ("stock.document-list", "kind", "count", "Count", "Inventuur"),
        ("stock.ledger", "kind", "transfer-in", "Transfer in", "Ülekanne sisse"),
        ("stock.ledger", "kind", "transfer-out", "Transfer out", "Ülekanne välja"),
        ("stock.ledger", "kind", "shipment", "Shipment", "Lähetus"),
        ("stock.ledger", "kind", "purchase-receipt", "Purchase receipt", "Kauba vastuvõtt"),
        ("stock.ledger", "kind", "purchase-return", "Return to vendor", "Tagastus hankijale"),
        ("stock.ledger", "kind", "sales-return", "Customer return", "Kliendi tagastus"),
        ("stock.ledger", "kind", "standard-revaluation", "Standard revaluation", "Standardkulu ümberhindlus"),
        ("stock.ledger", "kind", "count-surplus", "Count surplus", "Inventuuri ülejääk"),
        ("stock.ledger", "kind", "reversal", "Reversal", "Tühistamine"),
        ("stock.ledger", "kind", "price-difference", "Price difference", "Hinnavahe"),
        ("stock.ledger", "costStatus", "pending", "Pending", "Ootel"),
        ("stock.ledger", "costStatus", "costed", "Costed", "Arvestatud"),
        ("purchase.order-list", "status", "draft", "Draft", "Mustand"),
        ("purchase.order-list", "status", "issued", "Issued", "Saadetud"),
        ("purchase.order-list", "status", "cancelled", "Cancelled", "Tühistatud"),
        ("purchase.order-list", "status", "closed", "Closed", "Suletud"),
        ("purchase.order-list", "receiptStatus", "none", "None", "Puudub"),
        ("purchase.order-list", "receiptStatus", "partial", "Partial", "Osaliselt"),
        ("purchase.order-list", "invoiceStatus", "full", "Full", "Täielikult"),
        ("sales.order-list", "status", "released", "Released", "Kinnitatud"),
        ("sales.order-list", "shipmentStatus", "full", "Full", "Täielikult"),
        ("sales.order-list", "invoiceStatus", "invoiced", "Invoiced", "Arveldatud"),
        ("work-center.list", "kind", "internal", "Internal", "Sisemine"),
        ("work-center.list", "kind", "subcontract", "Subcontract", "Allhange"),
        ("overhead-rule.list", "basis", "work-center-hour", "Work center hour", "Töökeskuse tund"),
        ("overhead-rule.list", "basis", "material-percent", "Material %", "Materjali %"),
        ("overhead-rule.list", "basis", "per-unit", "Per unit", "Ühiku kohta"),
        ("standard-cost.version-items", "source", "set", "Set", "Määratud"),
        ("standard-cost.version-items", "source", "roll-up", "Roll-up", "Arvutatud"),
    ];

    public static TheoryData<string, string, string, string, string> OptionRows()
    {
        var data = new TheoryData<string, string, string, string, string>();
        foreach (var o in Options)
        {
            data.Add(o.Query, o.Column, o.Value, o.En, o.Et);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(OptionRows))]
    public void Texts_option_labels_in_en_and_et(string query, string column, string value, string en, string et)
    {
        // [SCENARIO] OW10 ("Lot / Partii", "FIFO", "Moving average / Libisev keskmine"), OW19, OW30, OW78, OW80; "Texts".
        var options = Arr(Column(Query(query), column)["options"]).Select(Obj).ToArray();
        var option = options.SingleOrDefault(o => Str(o["value"]) == value)
            ?? throw new Xunit.Sdk.XunitException($"{query}.{column} has no option '{value}'.");

        Assert.Equal((en, et), Label(option["label"]));
    }

    [Theory]
    [MemberData(nameof(ListNames))]
    public void OW95_every_visible_column_and_option_of_the_new_lists_has_en_and_et_labels(string name)
    {
        foreach (var column in Arr(Query(name)["columns"]).Select(Obj).Where(c => !Hidden(c)))
        {
            var label = Obj(column["label"]);
            Assert.False(string.IsNullOrWhiteSpace((string?)label["en"]), $"{name}.{Str(column["name"])} needs an English label.");
            Assert.False(string.IsNullOrWhiteSpace((string?)label["et"]), $"{name}.{Str(column["name"])} needs an Estonian label.");
            if (column["options"] is JsonArray options)
            {
                Assert.All(options.Select(Obj), o => Assert.False(string.IsNullOrWhiteSpace((string?)Obj(o["label"])["et"]), $"{name}.{Str(column["name"])}={Str(o["value"])} needs an Estonian label."));
            }
        }
    }

    [Theory]
    [InlineData("sales.order-list", "customerName", "Customer", "Klient")]
    [InlineData("purchase.order-list", "vendorName", "Vendor", "Hankija")]
    [InlineData("purchase.receipt-list", "vendorName", "Vendor", "Hankija")]
    [InlineData("sales.return-list", "notCreditedQuantity", "Not credited", "Kreediteerimata")]
    [InlineData("purchase.return-list", "notCreditedValue", "Not credited value", "Kreediteerimata väärtus")]
    [InlineData("inventory-posting-setup.list", "purchasePriceVarianceAccount", "Purchase price variance", "Ostuhinna hälve")]
    [InlineData("inventory-posting-setup.list", "standardRevaluationAccount", "Standard revaluation", "Standardkulu ümberhindlus")]
    [InlineData("bom.list", "currentVersion", "Current version", "Kehtiv versioon")]
    [InlineData("bom.list", "currentValidFrom", "Valid from", "Kehtib alates")]
    [InlineData("bom.list", "versions", "Versions", "Versioone")]
    [InlineData("bom.list", "hasDraft", "Has draft", "Mustand olemas")]
    [InlineData("work-center.list", "labourRate", "Labour rate", "Tööjõu tunnihind")]
    [InlineData("work-center.list", "machineRate", "Machine rate", "Masinatöö tunnihind")]
    [InlineData("work-center.list", "vendorName", "Subcontractor", "Alltöövõtja")]
    [InlineData("overhead-rule.list", "scopeItemNo", "Item", "Kaup")]
    [InlineData("overhead-rule.list", "scopeProductGroup", "Product posting group", "Toote konteerimisgrupp")]
    [InlineData("overhead-rule.list", "absorptionAccount", "Absorption account", "Kapitaliseerimise konto")]
    [InlineData("cost-version.list", "effectiveDate", "Effective date", "Kehtivuse kuupäev")]
    [InlineData("standard-cost.list", "activeVersion", "Cost version", "Kuluversioon")] // FP4 wins (spec erratum)
    [InlineData("standard-cost.list", "activeFrom", "Active from", "Aktiivne alates")]
    [InlineData("standard-cost.list", "activeTotal", "Active standard", "Aktiivne standard")]
    [InlineData("standard-cost.version-items", "source", "Source", "Allikas")]
    [InlineData("standard-cost.version-items", "total", "New standard", "Uus standard")]
    [InlineData("standard-cost.version-items", "quantityOnHand", "On hand", "Laos")]
    [InlineData("standard-cost.version-items", "revaluation", "Revaluation", "Ümberhindlus")]
    [InlineData("standard-cost.version-items", "active", "Active", "Aktiivne")]
    public void Texts_new_column_labels(string query, string column, string en, string et)
    {
        Assert.Equal((en, et), Label(Column(Query(query), column)["label"]));
    }

    // ==== Records: actions and related lists ==========================================================================

    [Fact]
    public void OW12_item_offers_Edit_prefilled_with_its_fields_and_lists_on_hand_and_the_stock_ledger()
    {
        // [SCENARIO] OW12
        var edit = Action("item", "item.update", "Edit");
        Assert.Equal(("Edit", "Muuda"), Label(edit["label"]));
        var prefill = Prefill(edit);
        Assert.Equal("$self", prefill["no"]);
        foreach (var field in new[] { "description", "unit", "productGroup", "tracking", "costingMethod", "blocked" })
        {
            Assert.Equal(field, prefill[field]);
        }

        var related = Arr(Record("item")["related"]).Select(Obj).Select(r => (Query: Str(r["query"]), Filter: Str(r["filter"]))).ToArray();
        Assert.Contains(("stock.on-hand", "itemNo"), related);
        Assert.Contains(("stock.ledger", "itemNo"), related);
    }

    [Fact]
    public void OW13_location_offers_Edit_with_code_name_and_blocked()
    {
        // [SCENARIO] OW13
        var prefill = Prefill(Action("location", "location.update", "Edit"));

        Assert.Equal("$self", prefill["code"]);
        Assert.Equal(("name", "blocked"), (prefill["name"], prefill["blocked"]));
    }

    [Theory]
    [InlineData("inventory-posting-setup", "inventory.set-posting-setup", "inventoryAccount adjustmentAccount purchasePriceVarianceAccount standardRevaluationAccount")]
    [InlineData("order-posting-setup", "order.set-posting-setup", "grniAccount shippedNotInvoicedAccount cogsAccount priceDifferenceAccount")]
    public void OW20_OW22_posting_setups_offer_Edit_prefilled_with_the_group_and_the_stored_accounts(string entity, string command, string accounts)
    {
        // [SCENARIO] OW20, OW22
        var edit = Action(entity, command, "Edit");
        Assert.Equal(("Edit", "Muuda"), Label(edit["label"]));
        var prefill = Prefill(edit);
        Assert.Equal("$self", prefill["productGroup"]);
        Assert.All(accounts.Split(' '), a => Assert.Equal(a, prefill[a]));
    }

    [Fact]
    public void OW20_the_inventory_posting_setup_record_shows_the_PPV_and_standard_revaluation_accounts()
    {
        var fields = Arr(Record("inventory-posting-setup")["fields"]).Select(f => Str(Obj(f)["name"])).ToArray();
        Assert.Contains("purchasePriceVarianceAccount", fields);
        Assert.Contains("standardRevaluationAccount", fields);
    }

    [Theory]
    [InlineData("purchase-receipt", "purchase.post-invoice", "vendorId")]
    [InlineData("sales-shipment", "sales.post-invoice", "customerId")]
    public void OW33_OW34_receipts_and_shipments_offer_Invoice_with_their_not_invoiced_lines_while_canInvoice(string entity, string command, string party)
    {
        // [SCENARIO] OW33, OW34, decision 13: Invoice / Arvelda → the matched-invoice command with the party, the
        // currency, today and the hidden invoiceLines, offered only when canInvoice is "true".
        var invoice = Action(entity, command);
        Assert.Equal(("Invoice", "Arvelda"), Label(invoice["label"]));
        Assert.Equal(
            new Dictionary<string, string> { [party] = party, ["currency"] = "currency", ["postingDate"] = "$today", ["lines"] = "invoiceLines" },
            Prefill(invoice));
        Assert.Equal(("canInvoice", "true"), (Str(Obj(invoice["when"])["field"]), Str(Obj(invoice["when"])["equals"])));

        var fields = Arr(Record(entity)["fields"]).Select(Obj).ToDictionary(f => Str(f["name"]), StringComparer.Ordinal);
        Assert.True(fields.ContainsKey("canInvoice") && Hidden(fields["canInvoice"]), $"{entity}.canInvoice must be a hidden field.");
        Assert.True(fields.ContainsKey("invoiceLines") && Hidden(fields["invoiceLines"]), $"{entity}.invoiceLines must be a hidden field.");
    }

    [Fact]
    public void OW34_a_shipment_still_offers_Reverse()
    {
        Assert.Contains(Actions(Record("sales-shipment")), a => Str(a["command"]) == "sales.reverse-shipment");
    }

    [Theory]
    [InlineData("purchase-return", "purchase.reverse-return-shipment", "returnShipmentNo", "vendor")]
    [InlineData("sales-return", "sales.reverse-return-receipt", "returnReceiptNo", "customer")]
    public void OW35_OW37_return_records_show_their_lines_and_offer_Reverse_while_posted(string entity, string command, string self, string party)
    {
        // [SCENARIO] OW35–OW37: the new return records (Journal = true) with Reverse / Tühista when status = posted.
        var record = Record(entity);
        Assert.True(Bool(record["journal"]), $"{entity} shows its journal lines.");
        var fields = Arr(record["fields"]).Select(f => Str(Obj(f)["name"])).ToArray();
        Assert.All(new[] { "no", party, "postingDate", "status", "reversedOn", "lines" }, f => Assert.Contains(f, fields));

        var reverse = Action(entity, command);
        Assert.Equal(("Reverse", "Tühista"), Label(reverse["label"]));
        Assert.Equal(new Dictionary<string, string> { [self] = "$self", ["postingDate"] = "$today" }, Prefill(reverse));
        Assert.Equal(("status", "posted"), (Str(Obj(reverse["when"])["field"]), Str(Obj(reverse["when"])["equals"])));

        var statusOptions = Arr(Arr(record["fields"]).Select(Obj).Single(f => Str(f["name"]) == "status")["options"]).Select(Obj).ToArray();
        Assert.Equal(("Reversed", "Tühistatud"), Label(statusOptions.Single(o => Str(o["value"]) == "reversed")["label"]));
    }

    [Theory]
    [InlineData("purchase-return", "lineNo receiptNo receiptLineNo orderNo itemNo locationCode bin lot serials quantity value notCreditedQuantity notCreditedValue")]
    [InlineData("sales-return", "lineNo shipmentNo shipmentLineNo orderNo itemNo locationCode bin lot serials quantity value creditedQuantity notCreditedQuantity")]
    public void OW35_OW37_return_record_lines(string entity, string members)
    {
        var lines = Arr(Record(entity)["fields"]).Select(Obj).Single(f => Str(f["name"]) == "lines");
        var names = Arr(lines["fields"]).Select(f => Str(Obj(f)["name"])).ToArray();

        Assert.All(members.Split(' '), m => Assert.Contains(m, names));
    }

    [Fact]
    public void OW51_OW55_cost_version_lists_its_Items_and_offers_Activate_all_as_one_plan_over_the_standard_items_not_yet_active()
    {
        // [SCENARIO] OW51, OW55, decision 4: related Items = standard-cost.version-items by versionCode; Activate all is
        // standard-cost.activate with Each { query, filters { versionCode $self, costingMethod standard, active false },
        // rowPrefill { itemNo $row.itemNo, versionCode $self }, asked [postingDate] }.
        var record = Record("cost-version");
        var items = Arr(record["related"]).Select(Obj).Single(r => Str(r["query"]) == "standard-cost.version-items");
        Assert.Equal("versionCode", Str(items["filter"]));
        Assert.Equal(("Items", "Kaubad"), Label(items["label"]));

        var all = Action("cost-version", "standard-cost.activate", "Activate all");
        Assert.Equal(("Activate all", "Aktiveeri kõik"), Label(all["label"]));
        var each = Obj(all["each"]);
        Assert.Equal("standard-cost.version-items", Str(each["query"]));
        Assert.Equal(
            new Dictionary<string, string> { ["versionCode"] = "$self", ["costingMethod"] = "standard", ["active"] = "false" },
            Obj(each["filters"]).ToDictionary(p => p.Key, p => Str(p.Value), StringComparer.Ordinal));
        Assert.Equal(
            new Dictionary<string, string> { ["itemNo"] = "$row.itemNo", ["versionCode"] = "$self" },
            Obj(each["rowPrefill"]).ToDictionary(p => p.Key, p => Str(p.Value), StringComparer.Ordinal));
        Assert.Equal(["postingDate"], Strings(each["asked"]));
    }

    [Fact]
    public void OW54_cost_version_offers_Roll_up_from_Manufacturing_and_its_items_are_item_references()
    {
        // [SCENARIO] OW54, OW95: Roll up / Arvuta standardkulu → standard-cost.roll-up { versionCode: $self }; itemNos is a
        // list of item pickers ([Reference(item)], multiple).
        var roll = Action("cost-version", "standard-cost.roll-up");
        Assert.Equal(("Roll up", "Arvuta standardkulu"), Label(roll["label"]));
        Assert.Equal(new Dictionary<string, string> { ["versionCode"] = "$self" }, Prefill(roll));

        var command = Arr(Metadata.Value["commands"]).Select(Obj).Single(c => Str(c["name"]) == "standard-cost.roll-up");
        // Command fields are { path, kind, reference: "<entity>" }; an array of references as stock.post-count.countedBy.
        var itemNos = Arr(command["fields"]).Select(Obj).Single(f => Str(f["path"]) == "itemNos");
        Assert.Equal(("array", "item"), (Str(itemNos["kind"]), Str(itemNos["reference"])));
    }

    [Fact]
    public void OW54a_without_the_Manufacturing_module_the_cost_version_record_has_no_Roll_up_and_keeps_everything_else()
    {
        // [SCENARIO] OW54a, decision 9: Inventory never names a Manufacturing command; Manufacturing adds Roll up with
        // ExtendRecord. A distribution without Manufacturing still has the record, its Items and Activate all.
        var modules = global::NewDay.Server.Distribution.Modules().Where(m => m.Name != "manufacturing" && m.GetType().Name != "ManufacturingModule").ToArray();
        Assert.True(modules.Length < global::NewDay.Server.Distribution.Modules().Count, "the distribution ships a Manufacturing module to leave out.");
        var metadata = ContractSet.Generate(ModuleCatalog.Build(modules)).ToUiMetadata();
        var record = Arr(metadata["records"]).Select(Obj).Single(r => Str(r["entity"]) == "cost-version");
        var commands = Actions(record).Select(a => Str(a["command"])).ToArray();

        Assert.DoesNotContain("standard-cost.roll-up", commands);
        Assert.Contains("standard-cost.activate", commands);
        Assert.Contains(Arr(record["related"]).Select(Obj), r => Str(r["query"]) == "standard-cost.version-items");
        Assert.Contains(Arr(metadata["queries"]).Select(Obj), q => Str(q["name"]) == "cost-version.list");
        Assert.Contains(Arr(metadata["queries"]).Select(Obj), q => Str(q["name"]) == "standard-cost.list");
    }

    [Fact]
    public void OW60_standard_cost_offers_Set_standard_cost_and_Activate()
    {
        // [SCENARIO] OW60
        var set = Action("standard-cost", "standard-cost.set");
        Assert.Equal(("Set standard cost", "Määra standardkulu"), Label(set["label"]));
        Assert.Equal(new Dictionary<string, string> { ["itemNo"] = "$self" }, Prefill(set));

        var activate = Action("standard-cost", "standard-cost.activate");
        Assert.Equal(("Activate", "Aktiveeri"), Label(activate["label"]));
        Assert.Equal(new Dictionary<string, string> { ["itemNo"] = "$self", ["postingDate"] = "$today" }, Prefill(activate));
        Assert.Null(activate["each"]);
    }

    [Theory]
    [InlineData("bom", "bom.certify", "bom.close-version")]
    [InlineData("routing", "routing.certify", "routing.close-version")]
    public void OW71_OW74_bom_and_routing_offer_Certify_while_a_draft_and_Close_version_while_a_certified_version_exists(string entity, string certify, string close)
    {
        // [SCENARIO] OW71, OW74, OW76: hidden hasDraft / hasCertified ("true" / "false") decide the two actions.
        var c = Action(entity, certify);
        Assert.Equal(("Certify", "Kinnita"), Label(c["label"]));
        Assert.Equal(new Dictionary<string, string> { ["itemNo"] = "$self" }, Prefill(c));
        Assert.Equal(("hasDraft", "true"), (Str(Obj(c["when"])["field"]), Str(Obj(c["when"])["equals"])));

        var x = Action(entity, close);
        Assert.Equal(("Close version", "Sulge versioon"), Label(x["label"]));
        Assert.Equal(new Dictionary<string, string> { ["itemNo"] = "$self" }, Prefill(x));
        Assert.Equal(("hasCertified", "true"), (Str(Obj(x["when"])["field"]), Str(Obj(x["when"])["equals"])));

        var fields = Arr(Record(entity)["fields"]).Select(Obj).ToDictionary(f => Str(f["name"]), StringComparer.Ordinal);
        Assert.True(Hidden(fields["hasDraft"]) && Hidden(fields["hasCertified"]), $"{entity}: hasDraft and hasCertified are hidden.");
    }

    [Fact]
    public void OW71_OW77_the_bom_lists_where_it_is_used()
    {
        var used = Arr(Record("bom")["related"]).Select(Obj).Single(r => Str(r["query"]) == "bom.where-used");
        Assert.Equal("componentItemNo", Str(used["filter"]));
        Assert.Equal(("Used in", "Kasutatakse"), Label(used["label"]));
    }

    [Fact]
    public void OW79_work_center_offers_Edit_with_its_rates_copied_by_name()
    {
        // [SCENARIO] OW79: work-center.update { code: $self, name, rates, dimensions, blocked }; the record's rates have the
        // members validFrom, labourRate, machineRate (prefillFor copies them by name).
        var edit = Action("work-center", "work-center.update", "Edit");
        Assert.Equal(
            new Dictionary<string, string> { ["code"] = "$self", ["name"] = "name", ["rates"] = "rates", ["dimensions"] = "dimensions", ["blocked"] = "blocked" },
            Prefill(edit).Where(p => p.Key != "expectedVersion").ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal));
        var rates = Arr(Record("work-center")["fields"]).Select(Obj).Single(f => Str(f["name"]) == "rates");
        Assert.Equal(["validFrom", "labourRate", "machineRate"], Arr(rates["fields"]).Select(f => Str(Obj(f)["name"])));
    }

    [Fact]
    public void OW80_overhead_rule_offers_New_version_with_the_code_and_today()
    {
        // [SCENARIO] OW80
        var add = Action("overhead-rule", "overhead-rule.set");
        Assert.Equal(("New version", "Uus versioon"), Label(add["label"]));
        Assert.Equal(new Dictionary<string, string> { ["code"] = "$self", ["validFrom"] = "$today" }, Prefill(add));
    }

    [Fact]
    public void OW61_the_actions_name_only_existing_commands_and_no_M2_command()
    {
        // [SCENARIO] OW61 (actions are offered by /me/commands, so each must name a real command), "no command is added",
        // "no M2 command appears".
        foreach (var entity in new[] { "item", "location", "inventory-posting-setup", "order-posting-setup", "purchase-receipt", "sales-shipment", "purchase-return", "sales-return", "cost-version", "standard-cost", "bom", "routing", "work-center", "overhead-rule" })
        {
            foreach (var action in Actions(Record(entity)))
            {
                var command = Str(action["command"]);
                Assert.True(Contracts.Value.FindCommand(command) is not null, $"{entity} offers {command}, which is not a command of the distribution.");
                // production-web.md (#517): the overhead rule offers Settle fixed overhead; no other M1 record offers an M2
                // production command.
                Assert.False(
                    command.StartsWith("production.", StringComparison.Ordinal) && !(entity == "overhead-rule" && command == "production.settle-fixed-overhead"),
                    $"{entity} offers the M2 command {command}.");
            }
        }
    }

    // ==== Lookups (OW38, OW75) ========================================================================================

    [Theory]
    [InlineData("sales-return", "")]
    [InlineData("bom-version", "itemNo status alternative")]
    [InlineData("routing-version", "itemNo status")]
    public void OW38_OW75_the_new_lookups_and_their_filters(string entity, string filters)
    {
        var lookup = Arr(Metadata.Value["lookups"]).Select(Obj).SingleOrDefault(l => Str(l["entity"]) == entity)
            ?? throw new Xunit.Sdk.XunitException($"The lookup '{entity}' must be registered (operations-web.md).");

        Assert.Equal(filters.Split(' ', StringSplitOptions.RemoveEmptyEntries).Order(StringComparer.Ordinal), StringsOrEmpty(lookup["filters"]).Order(StringComparer.Ordinal));
    }
}
