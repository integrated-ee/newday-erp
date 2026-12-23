using System.Text.Json;
using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Modules.Sales.Tests;

/// <summary>
/// ADR 0008 item 6: the read surface of Slice 1 as the finance and sales modules register it. The web app
/// opens these entities, queries and lookups by name, so a missing or renamed one is a broken screen.
/// No Docker: only the catalog is built.
/// </summary>
public sealed class SalesReadRegistrationTests
{
    /// <summary>Built per use, so a failing build fails each test with its own exception rather than a type initializer's.</summary>
    private static ModuleCatalog Catalog => ModuleCatalog.Build(SalesTestData.AllModules());

    private static QueryDefinition Query(string name) => Assert.Single(Catalog.Queries, q => q.Name == name);

    private static RecordReadDefinition Record(string entity) => Assert.Single(Catalog.RecordReads, r => r.Entity == entity);

    [Fact]
    public void The_slice_registers_its_records_queries_and_lookups()
    {
        // [SCENARIO] ADR 0008 item 6: records customer, sales-invoice, sales-credit-memo; queries customer.list,
        // sales.invoice-list, sales.credit-memo-list and the tenant-wide company.list; six lookups.
        // Slice 2 currencies X60-X61 add finance's currency record and currency.list.
        // Chart of accounts A1, A6, A8, A17-A18 (#220, #227) add the account record, account.list,
        // account.journal-line-list and the account and posting-account lookups.
        // Services J64 (#61) adds finance's calendar record, calendar.list and the calendar lookup.
        // ui-polish U40-U47 (#249) add finance's setup records and lists and the business-posting-group lookup.
        // Standalone credit memos SCM62 (#405) add the sales-credit-memo lookup (the reversal's creditMemoNo picker).
        // posting-groups-setup.md PG9 (#58, #717) adds finance's resource-posting-group record, lookup and list;
        // PG20-PG22 add the tax-treatment-mapping record and list (no lookup).
        // sales-invoice-drafts.md (#350) adds the sales-invoice-draft record and sales.invoice-draft-list (no lookup).
        string[] setupRecords =
        [
            FinanceReadNames.CustomerPostingGroup, FinanceReadNames.VendorPostingGroup, FinanceReadNames.ProductGroup, FinanceReadNames.GeneralPostingSetup,
            FinanceReadNames.TaxCategory, FinanceReadNames.AccountingPeriod, FinanceReadNames.NumberSeries, FinanceReadNames.ResourcePostingGroup, FinanceReadNames.TaxTreatmentMapping,
        ];
        string[] setupLists =
        [
            FinanceReadNames.CustomerPostingGroupList, FinanceReadNames.VendorPostingGroupList, FinanceReadNames.ProductPostingGroupList, FinanceReadNames.GeneralPostingSetupList,
            FinanceReadNames.TaxCategoryList, FinanceReadNames.AccountingPeriodList, FinanceReadNames.NumberSeriesList, FinanceReadNames.ResourcePostingGroupList, FinanceReadNames.TaxTreatmentMappingList,
        ];
        Assert.Equal(
            new[] { FinanceReadNames.Account, FinanceReadNames.Calendar, FinanceReadNames.Currency, SalesReadNames.Customer, SalesReadNames.CreditMemo, SalesReadNames.Invoice, SalesReadNames.InvoiceDraft }.Concat(setupRecords).Order(StringComparer.Ordinal).ToArray(),
            Catalog.RecordReads.Select(r => r.Entity).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(
            new[] { FinanceReadNames.AccountList, FinanceReadNames.AccountJournalLines, FinanceReadNames.CalendarList, FinanceReadNames.CompanyList, FinanceReadNames.CurrencyList, SalesReadNames.CustomerList, SalesReadNames.CreditMemoList, SalesReadNames.InvoiceDraftList, SalesReadNames.InvoiceList }.Concat(setupLists).Order(StringComparer.Ordinal).ToArray(),
            Catalog.Queries.Select(q => q.Name).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(
            new[] { FinanceReadNames.Account, FinanceReadNames.PostingAccount, FinanceReadNames.Calendar, FinanceReadNames.Country, FinanceReadNames.Currency, SalesReadNames.Customer, SalesReadNames.CreditMemo, FinanceReadNames.CustomerPostingGroup, FinanceReadNames.ProductGroup, SalesReadNames.Invoice, FinanceReadNames.TaxCategory, FinanceReadNames.BusinessPostingGroup, FinanceReadNames.ResourcePostingGroup }.Order(StringComparer.Ordinal).ToArray(),
            Catalog.Lookups.Select(l => l.Entity).Order(StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public void Records_read_their_own_categories_and_views()
    {
        // [SCENARIO] A record's history is its stream's: customer -> sales.customer, invoice -> sales.invoice,
        // credit memo -> sales.credit-memo. The view types are the generated metadata's source.
        Assert.Equal((SalesStreams.CustomerCategory, typeof(CustomerView)), (Record(SalesReadNames.Customer).Category, Record(SalesReadNames.Customer).ViewType));
        Assert.Equal((SalesStreams.InvoiceCategory, typeof(SalesInvoiceView)), (Record(SalesReadNames.Invoice).Category, Record(SalesReadNames.Invoice).ViewType));
        Assert.Equal((SalesStreams.CreditMemoCategory, typeof(SalesCreditMemoView)), (Record(SalesReadNames.CreditMemo).Category, Record(SalesReadNames.CreditMemo).ViewType));
    }

    [Fact]
    public void Query_filters_are_the_rows_filter_columns()
    {
        // [SCENARIO] ADR 0008 item 6: the invoice list filters by customer (a customer's invoices); the credit memo
        // list by customer and by invoice (an invoice's credit memos); the customer list only by an unknown
        // country (docs/specs/slice-4/parties.md P62); any other filter is refused as query.unknown-filter. The invoice list also filters by status
        // (docs/specs/slice-4/list-usability.md LU1, LU30).
        Assert.Equal(["unknownCountry"], Query(SalesReadNames.CustomerList).Filters);
        Assert.Equal(["customerId", "status"], Query(SalesReadNames.InvoiceList).Filters);
        Assert.Equal(["customerId", "invoiceNo"], Query(SalesReadNames.CreditMemoList).Filters.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void The_company_list_is_tenant_wide_and_the_sales_lists_are_per_company()
    {
        // [SCENARIO] company.list answers GET /companies and must never be served per company by /queries; every
        // sales list returns only the caller's company's rows.
        Assert.Equal(ReadScopeKind.Tenant, Query(FinanceReadNames.CompanyList).Scope);
        Assert.Equal(typeof(CompanyRow), Query(FinanceReadNames.CompanyList).RowType);
        Assert.All(
            new[] { SalesReadNames.CustomerList, SalesReadNames.InvoiceList, SalesReadNames.CreditMemoList },
            name => Assert.Equal(ReadScopeKind.Company, Query(name).Scope));
        Assert.Equal((SalesReadNames.Customer, typeof(CustomerListRow)), (Query(SalesReadNames.CustomerList).Entity, Query(SalesReadNames.CustomerList).RowType));
        Assert.Equal((SalesReadNames.Invoice, typeof(SalesInvoiceListRow)), (Query(SalesReadNames.InvoiceList).Entity, Query(SalesReadNames.InvoiceList).RowType));
        Assert.Equal((SalesReadNames.CreditMemo, typeof(SalesCreditMemoListRow)), (Query(SalesReadNames.CreditMemoList).Entity, Query(SalesReadNames.CreditMemoList).RowType));
    }

    [Fact]
    public void The_sales_module_ships_the_invoice_and_credit_memo_forms_and_the_customer_and_invoice_lists()
    {
        // [SCENARIO] ADR 0008 item 6: the designed views the web app used from its mock now come from the server:
        // the invoice and credit memo forms submit their posting commands, the lists show their queries.
        var views = Catalog.Views.Select(v => JsonElement.Parse(v)).ToDictionary(v => v.GetProperty("id").GetString()!, StringComparer.Ordinal);
        Assert.Superset(new HashSet<string>(["sales.invoice", "sales.credit-memo", "customer.list", "sales.invoice-list"], StringComparer.Ordinal), views.Keys.ToHashSet(StringComparer.Ordinal));

        Assert.Equal(("form", "sales.post-invoice"), (Str(views["sales.invoice"], "kind"), Str(views["sales.invoice"], "command")));
        Assert.Equal(("form", "sales.post-credit-memo"), (Str(views["sales.credit-memo"], "kind"), Str(views["sales.credit-memo"], "command")));
        Assert.Equal(("grid", SalesReadNames.CustomerList), (Str(views["customer.list"], "kind"), Str(views["customer.list"], "query")));
        Assert.Equal("grid", Str(views["sales.invoice-list"], "kind"));
    }

    [Fact]
    public void The_sales_invoice_list_names_the_designed_invoice_form_that_creates_its_rows()
    {
        // [SCENARIO] #221: a grid view may name the form that creates its rows; Sales invoices names the designed
        // form "sales.invoice" (New sales invoice / Uus müügiarve), so the list offers it. The customer list keeps
        // the customer.create fallback and names none.
        var views = Catalog.Views.Select(v => JsonElement.Parse(v)).ToDictionary(v => v.GetProperty("id").GetString()!, StringComparer.Ordinal);

        var list = views["sales.invoice-list"];
        Assert.True(list.TryGetProperty("create", out var create), "sales.invoice-list must declare \"create\".");
        Assert.Equal(JsonValueKind.Object, create.ValueKind);
        Assert.Equal("sales.invoice", Str(create, "view"));

        var form = views[Str(create, "view")!];
        Assert.Equal(("form", "sales.post-invoice"), (Str(form, "kind"), Str(form, "command")));
        var title = form.GetProperty("title");
        Assert.Equal(("New sales invoice", "Uus müügiarve"), (Str(title, "en"), Str(title, "et")));

        Assert.False(views["customer.list"].TryGetProperty("create", out _), "customer.list keeps the customer.create fallback.");
    }

    [Fact]
    public void Every_create_a_sales_grid_names_is_a_form_view_the_module_ships()
    {
        // [SCENARIO] #221: validateView refuses a grid whose create names an unknown or non-form view; the
        // module's own views must pass that rule, or the web app drops the list.
        var views = Catalog.Views.Select(v => JsonElement.Parse(v)).ToDictionary(v => v.GetProperty("id").GetString()!, StringComparer.Ordinal);
        foreach (var (id, view) in views)
        {
            if (!view.TryGetProperty("create", out var create))
            {
                continue;
            }

            Assert.Equal("grid", Str(view, "kind"));
            var target = Str(create, "view");
            Assert.NotNull(target);
            Assert.True(views.TryGetValue(target!, out var form), $"{id} names create view '{target}', which no module ships.");
            Assert.Equal("form", Str(form, "kind"));
        }
    }

    private static string? Str(JsonElement view, string property) =>
        view.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}
