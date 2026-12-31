using System.Text.Json;
using NewDay.Kernel;

namespace NewDay.Contracts.Tests;

/// <summary>
/// docs/specs/reports-and-navigation-ui.md section 6 (#365) in the shipped distribution: the sidebar is data. Every grid
/// and page view names its section (id, en/et title, order), its place in the section (navOrder) and the scope that
/// shows it (RN60); every entry has exactly one place (RN61, the invariant; nine sections since operations-web.md OW1); the reporting module ships the Reports
/// page view (RN62). Amends ui-polish U48 (currencies in Finance) and U10 (the credit memo list in Sales).
/// </summary>
public sealed class NavigationSectionsContractTests
{
    private static readonly Dictionary<string, (string En, string Et, int Order)> Sections = new(StringComparer.Ordinal)
    {
        ["sales"] = ("Sales", "Müük", 10),
        ["purchases"] = ("Purchases", "Ost", 20),
        ["inventory"] = ("Inventory", "Ladu", 25), // operations-web.md (#504), amends RN61
        ["manufacturing"] = ("Manufacturing", "Tootmine", 27), // operations-web.md (#504), amends RN61
        ["finance"] = ("Finance", "Finants", 30),
        ["projects"] = ("Projects and services", "Projektid ja teenused", 40),
        ["crm"] = ("CRM", "Kliendisuhted", 50),
        ["banking"] = ("Banking and inbox", "Pank ja sisendkaust", 60),
        ["setup"] = ("Setup", "Seadistus", 90),
    };

    private static List<JsonElement> ShippedViews() =>
        [.. ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules()).Views.Select(v => JsonElement.Parse(v))];

    private static Dictionary<string, JsonElement> ViewsById() =>
        ShippedViews().ToDictionary(v => v.GetProperty("id").GetString()!, StringComparer.Ordinal);

    private static string Kind(JsonElement view) => view.GetProperty("kind").GetString()!;

    private static bool InNavigation(JsonElement view) => Kind(view) is "grid" or "page";

    private static string? Scope(JsonElement view) => view.TryGetProperty("scope", out var scope) ? scope.GetString() : null;

    /// <summary>Every navigation entry of the spec's table: view id, section, navOrder, scope.</summary>
    private static readonly (string Id, string Section, int NavOrder, string? Scope)[] Table =
    [
        ("customer.list", "sales", 10, null),
        ("sales.quote-list", "sales", 20, null),
        ("sales.invoice-list", "sales", 30, null),
        ("sales.credit-memo-list", "sales", 40, null),
        ("sales.order-list", "sales", 25, null), // operations-web.md (#504), decision 1
        ("sales.shipment-list", "sales", 27, null),
        ("sales.invoice-draft-list", "sales", 28, null), // sales-invoice-drafts.md (#350): after shipments, before invoices
        ("sales.return-list", "sales", 45, null),
        ("vendor.list", "purchases", 10, null),
        ("purchase.invoice-list", "purchases", 20, null),
        ("purchase.credit-memo-list", "purchases", 30, null),
        ("e-invoice.inbound-list", "purchases", 40, null),
        ("purchase.order-list", "purchases", 15, null),
        ("purchase.receipt-list", "purchases", 17, null),
        ("purchase.return-list", "purchases", 35, null),
        ("item.list", "inventory", 10, null), // operations-web.md (#504): the Inventory section
        ("location.list", "inventory", 20, null),
        ("stock.document-list", "inventory", 30, null),
        ("stock.on-hand", "inventory", 40, null),
        ("stock.position", "inventory", 50, null),
        ("stock.ledger", "inventory", 60, null),
        ("cost-version.list", "inventory", 70, "standard-cost.manage"),
        ("standard-cost.list", "inventory", 75, "standard-cost.manage"),
        ("inventory-posting-setup.list", "inventory", 80, "inventory.setup"),
        ("order-posting-setup.list", "inventory", 90, "inventory.setup"),
        ("production.order-list", "manufacturing", 10, null), // production-web.md (#517, PW1): the production entries first
        ("production.shop-floor", "manufacturing", 15, null), // shop-floor-planning-board.md (#154, SF1)
        ("production.posting-list", "manufacturing", 20, null),
        ("production.planning-board", "manufacturing", 25, null), // shop-floor-planning-board.md (#154, PB1)
        ("production.wip", "manufacturing", 30, null),
        ("production.wip-reconciliation", "manufacturing", 32, "cost.adjust"),
        ("production.absorption", "manufacturing", 35, null),
        ("bom.list", "manufacturing", 40, "manufacturing.setup"), // operations-web.md (#504): the Manufacturing section
        ("routing.list", "manufacturing", 50, "manufacturing.setup"),
        ("bom.where-used", "manufacturing", 60, "manufacturing.setup"),
        ("work-center.list", "manufacturing", 70, "manufacturing.setup"),
        ("overhead-rule.list", "manufacturing", 80, "manufacturing.setup"),
        ("planning.requirements", "manufacturing", 36, null), // planning.md MRP80 (#492): the plan grids and Planning setup
        ("planning.proposals", "manufacturing", 37, null),
        ("planning.proposal-set-list", "manufacturing", 38, null), // planning.md MRP80 (P3): Planning proposals
        ("planning.item-parameter-list", "manufacturing", 90, "planning.setup"),
        ("planning.sourcing-list", "manufacturing", 91, "planning.setup"), // planning.md PE17: sourcing is its own entry
        ("planning.cut-pattern-list", "manufacturing", 92, "planning.setup"), // planning.md PE24 (P2): the cut patterns are their own entry
        ("account.list", "finance", 10, null),
        ("journal.list", "finance", 20, null),
        ("journal.recurring-list", "finance", 25, null), // recurring-journal-ui RJ70 (#366)
        ("open-item.list", "finance", 30, null),
        ("reporting.reports", "finance", 40, "reporting.read"),
        ("tax-returns.vat-returns", "finance", 45, "reporting.read"),
        ("reporting.annual-report", "finance", 47, "reporting.read"), // annual-report.md AR60 (#89): the page, right after VAT returns
        ("currency.list", "finance", 50, null),
        ("fiscal-year.list", "finance", 60, "setup.admin"), // year-end-close section 9, erratum YEE25 (#71)
        ("project.list", "projects", 10, null),
        ("resource.list", "projects", 20, null),
        ("project-entry.list", "projects", 30, null),
        ("contract.list", "projects", 40, null),
        ("contact.list", "crm", 10, null),
        ("crm.opportunity-list", "crm", 20, null),
        ("follow-up.list", "crm", 5, null), // sales-assistant.md SA83 (#582): the app page Follow-ups, first in CRM
        ("inbox.items", "banking", 10, null),
        ("bank-account.list", "banking", 20, null),
        ("bank-entry.list", "banking", 30, null),
        ("bank-entry.proposals", "banking", 40, null),
        ("bank-statement.list", "banking", 50, null),
        ("bank.statement-upload", "banking", 60, null),
        ("payment-file.list", "banking", 70, null),
        ("customer-posting-group.list", "setup", 10, "setup.admin"),
        ("vendor-posting-group.list", "setup", 20, "setup.admin"),
        ("product-posting-group.list", "setup", 30, "setup.admin"),
        ("resource-posting-group.list", "setup", 35, "setup.admin"), // posting-groups-setup PG9 (#58)
        ("general-posting-setup.list", "setup", 40, "setup.admin"),
        ("tax-category.list", "setup", 50, "setup.admin"),
        ("tax-treatment-mapping.list", "setup", 55, "setup.admin"), // posting-groups-setup PG22 (#58)
        ("accounting-period.list", "setup", 60, "setup.admin"),
        ("number-series.list", "setup", 70, "setup.admin"),
        ("calendar.list", "setup", 80, "setup.admin"),
        ("documents.company-logo", "setup", 85, "documents.admin"), // invoice-logo-and-address CL34 (#503): the page Company logo
        ("e-invoice.channel", "setup", 86, "setup.admin"), // e-invoice-channel-seams ES94 (#84): the page E-invoicing
        ("identity.people", "setup", 90, "identity.admin"),
        ("schedule.list", "setup", 100, "setup.admin"),
        ("activity.list", "setup", 110, null),
        ("system.modules", "setup", 120, null), // spec system-modules SM23 (#408)
    ];

    public static TheoryData<string, string, int, string?> Entries()
    {
        var data = new TheoryData<string, string, int, string?>();
        foreach (var (id, section, navOrder, scope) in Table)
        {
            data.Add(id, section, navOrder, scope);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Entries))]
    public void RN60_each_shipped_list_and_page_has_its_section_place_and_scope(string id, string section, int navOrder, string? scope)
    {
        // [SCENARIO] RN60: the sidebar groups come from the views, not from web code.
        var views = ViewsById();
        Assert.True(views.TryGetValue(id, out var view), $"{id} must be a shipped view.");

        Assert.True(view.TryGetProperty("section", out var s), $"{id} must name its navigation section.");
        var (en, et, order) = Sections[section];
        Assert.Equal(section, s.GetProperty("id").GetString());
        Assert.Equal((en, et), (s.GetProperty("title").GetProperty("en").GetString(), s.GetProperty("title").GetProperty("et").GetString()));
        Assert.True(s.TryGetProperty("order", out var o), $"{id}: the section must carry its order.");
        Assert.Equal(order, o.GetInt32());
        Assert.True(view.TryGetProperty("navOrder", out var n), $"{id} must carry its navOrder.");
        Assert.Equal(navOrder, n.GetInt32());
        Assert.Equal(scope, Scope(view));
    }

    [Fact]
    public void RN60_every_grid_and_page_view_of_the_distribution_is_in_the_table()
    {
        // A list added later must be given a place in the spec's table (and here), not fall into an untitled group.
        var listed = Table.Select(row => row.Id).ToHashSet(StringComparer.Ordinal);

        var unplaced = ShippedViews().Where(InNavigation).Select(v => v.GetProperty("id").GetString()!).Where(id => !listed.Contains(id)).ToArray();

        Assert.Empty(unplaced);
    }

    [Fact]
    public void RN61_every_entry_has_one_place_and_every_view_of_a_section_agrees_on_its_title_and_order()
    {
        // [SCENARIO] RN61 (invariant), amended by operations-web.md OW1: one of the nine sections, a navOrder unique in the
        // section, one title and order per section id.
        var entries = ShippedViews().Where(InNavigation).ToList();
        Assert.NotEmpty(entries);

        foreach (var view in entries)
        {
            var id = view.GetProperty("id").GetString();
            Assert.True(view.TryGetProperty("section", out var s), $"{id} has no section.");
            var sectionId = s.GetProperty("id").GetString()!;
            Assert.True(Sections.ContainsKey(sectionId), $"{id}: section '{sectionId}' is not one of the nine.");
            Assert.True(view.TryGetProperty("navOrder", out var n) && n.ValueKind == JsonValueKind.Number, $"{id} has no navOrder.");
        }

        foreach (var group in entries.GroupBy(v => v.GetProperty("section").GetProperty("id").GetString()!, StringComparer.Ordinal))
        {
            var shapes = group.Select(v => v.GetProperty("section"))
                .Select(s => (En: s.GetProperty("title").GetProperty("en").GetString(), Et: s.GetProperty("title").GetProperty("et").GetString(), Order: s.TryGetProperty("order", out var o) ? o.GetInt32() : -1))
                .Distinct()
                .ToArray();
            Assert.True(shapes.Length == 1, $"Section '{group.Key}' is declared differently by its views: {string.Join(" | ", shapes)}");

            var orders = group.Select(v => v.GetProperty("navOrder").GetInt32()).ToArray();
            Assert.True(orders.Length == orders.Distinct().Count(), $"Section '{group.Key}' has two entries at one navOrder: {string.Join(", ", orders)}");
        }
    }

    [Fact]
    public void RN61_navOrder_20_of_finance_is_left_for_the_general_journals_of_363()
    {
        var finance = ShippedViews().Where(InNavigation)
            .Where(v => v.TryGetProperty("section", out var s) && s.GetProperty("id").GetString() == "finance")
            .ToDictionary(v => v.GetProperty("navOrder").GetInt32(), v => v.GetProperty("id").GetString());

        // Amended by recurring-journal-ui RJ70 (#366): Recurring journals at 25, right after General journals.
        // Amended by annual-report.md AR60 (#89): Annual report at 47, right after VAT returns.
        Assert.Equal(["account.list", "journal.list", "journal.recurring-list", "open-item.list", "reporting.reports", "tax-returns.vat-returns", "reporting.annual-report", "currency.list", "fiscal-year.list"], finance.OrderBy(e => e.Key).Select(e => e.Value).ToArray());
        if (finance.TryGetValue(20, out var journals))
        {
            Assert.Contains("journal", journals, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void RN62_the_reporting_module_ships_the_reports_page_view()
    {
        // [SCENARIO] RN62: Reports is a page view, so it sits in the sidebar and the palette like any list.
        Assert.True(ViewsById().TryGetValue("reporting.reports", out var view), "reporting.reports must be a shipped view.");

        Assert.Equal("page", Kind(view));
        Assert.Equal("reports", view.GetProperty("page").GetString());
        Assert.Equal(("Reports", "Aruanded"), (view.GetProperty("title").GetProperty("en").GetString(), view.GetProperty("title").GetProperty("et").GetString()));
        Assert.Equal(1, view.GetProperty("version").GetInt32());
        Assert.False(view.TryGetProperty("query", out _), "a page view shows no query.");
        Assert.False(view.TryGetProperty("command", out _), "a page view runs no command.");
        Assert.Equal("reporting.read", Scope(view));

        var keywords = view.GetProperty("keywords");
        string[] Words(string language) => [.. keywords.GetProperty(language).EnumerateArray().Select(k => k.GetString()!)];
        Assert.Equal(["report", "trial balance", "balance sheet", "income statement", "aged"], Words("en"));
        Assert.Equal(["aruanne", "proovibilanss", "bilanss", "kasumiaruanne", "võlgnevused"], Words("et"));
    }

    [Fact]
    public void RN62_a_page_view_names_its_page_and_no_form_view_has_a_section_or_navOrder()
    {
        var views = ShippedViews();

        Assert.All(views.Where(v => Kind(v) == "page"), v =>
        {
            Assert.False(string.IsNullOrWhiteSpace(v.TryGetProperty("page", out var page) ? page.GetString() : null), $"{v.GetProperty("id").GetString()} names no page.");
            Assert.False(v.TryGetProperty("query", out _));
            Assert.False(v.TryGetProperty("columns", out _));
        });
        Assert.All(views.Where(v => Kind(v) == "form"), v =>
        {
            Assert.False(v.TryGetProperty("section", out _), $"{v.GetProperty("id").GetString()}: a form is not a navigation entry.");
            Assert.False(v.TryGetProperty("navOrder", out _), $"{v.GetProperty("id").GetString()}: a form is not a navigation entry.");
        });
    }
}
