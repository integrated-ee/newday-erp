using System.Text.Json;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Finance.Tests.ChartOfAccountsGiven;
using static NewDay.Modules.Finance.Tests.TestData;

namespace NewDay.Modules.Finance.Tests;

/// <summary>
/// docs/specs/ui-polish.md section 3 (#249): the setup behind a posting can be opened and read. Each setup table has a
/// list (company-scoped, in its order), a record with its History stream and an Edit prefilled from the record, a grid
/// view under the Setup section shown to setup.admin, and pickers on its change forms. Country-neutral: the company is
/// in country XX with the small chart of <see cref="ChartOfAccountsGiven"/> (1200 Receivables, 2100 Payables, 3000
/// Revenue, 4000 Purchases, 2410 VAT payable).
/// </summary>
public sealed class SetupReadSurfaceTests
{
    private static readonly TaxRate Rate2024 = new(new DateOnly(2024, 1, 1), 20m);
    private static readonly TaxRate Rate2025 = new(new DateOnly(2025, 1, 1), 22m);
    private static readonly TaxRate Rate2025H2 = new(new DateOnly(2025, 7, 1), 24m);

    /// <summary>The setup of U40-U44 in the default company, and group OTHER in the other company.</summary>
    private static InMemoryKernel SetupKernel()
    {
        var kernel = NewKernel();
        Given(
            kernel,
            new CreateCustomerPostingGroup(Id(), "EU", "EU customers"),
            new CreateCustomerPostingGroup(Id(), "DOMESTIC", "Domestic customers", "1200"),
            new CreateVendorPostingGroup(Id(), "DOMESTIC", "Domestic vendors", "2100"),
            new CreateProductPostingGroup(Id(), "SERVICES", "Services"),
            new CreateProductPostingGroup(Id(), "GOODS", "Goods"),
            new SetGeneralPostingSetup(Id(), "EU", "SERVICES", "3000"),
            new SetGeneralPostingSetup(Id(), "DOMESTIC", "SERVICES", "3000", "4000"),
            new SetGeneralPostingSetup(Id(), "DOMESTIC", "GOODS", "3000", "4000"),
            new CreateTaxCategory(Id(), "STD", "Standard", TaxTreatment.Normal, [Rate2025H2, Rate2024, Rate2025], new TaxPointRule(TaxPointBasis.DocumentDate), "2410"),
            new CreateTaxCategory(Id(), "ZERO", "Zero rated", TaxTreatment.ZeroRated, [], new TaxPointRule(TaxPointBasis.DocumentDate)),
            new ClosePeriod(Id(), new DateOnly(2026, 6, 1)),
            new SoftClosePeriod(Id(), new DateOnly(2026, 7, 1), ["sales.post-invoice"]));
        Given(kernel, Other, new CreateCustomerPostingGroup(Id(), "OTHER", "Other company's customers"));
        return kernel;
    }

    private static Task<List<TRow>> ListAsync<TRow>(InMemoryKernel kernel, string query) =>
        PagedReadProbe.AllAsync<TRow>(kernel, query, null, QueryDefinition.DefaultLimit, Ct);

    private static async Task<RecordSnapshot?> ReadAsync(InMemoryKernel kernel, string entity, string id, ReadScope? scope = null) =>
        await Record(kernel, entity).Read(scope ?? Scope(kernel), id, Ct);

    private static RecordAction Action(InMemoryKernel kernel, string entity, string command) =>
        Assert.Single(Record(kernel, entity).Actions, a => a.Command == command);

    private static Dictionary<string, JsonElement> Views(InMemoryKernel kernel) =>
        kernel.Catalog.Views.Select(v => JsonElement.Parse(v)).ToDictionary(v => v.GetProperty("id").GetString()!, StringComparer.Ordinal);

    // ---- U40 customer posting groups ---------------------------------------------------------------------------

    [Fact]
    public async Task U40_customer_posting_groups_are_listed_by_code_with_the_receivables_account_and_its_name()
    {
        var kernel = SetupKernel();

        var rows = await ListAsync<CustomerPostingGroupRow>(kernel, FinanceReadNames.CustomerPostingGroupList);

        Assert.Equal(
            [
                new CustomerPostingGroupRow("DOMESTIC", "DOMESTIC", "Domestic customers", "1200", "Receivables"),
                new CustomerPostingGroupRow("EU", "EU", "EU customers", null, null),
            ],
            rows);
    }

    [Fact]
    public async Task U40_a_customer_posting_group_record_has_its_values_its_stream_and_a_prefilled_edit()
    {
        // [SCENARIO] U40: "Change customer posting group asks for Code, Description and Receivables account as empty
        // fields; the current values are not loaded." The record's Edit prefills them; the code is the record itself.
        var kernel = SetupKernel();
        Given(kernel, new UpdateCustomerPostingGroup(Id(), "DOMESTIC", "Home market"));

        var record = await ReadAsync(kernel, FinanceReadNames.CustomerPostingGroup, "DOMESTIC");

        Assert.NotNull(record);
        Assert.Equal(new CustomerPostingGroupRow("DOMESTIC", "DOMESTIC", "Home market", "1200", "Receivables"), record.Values);
        Assert.Equal(FinanceStreams.CustomerPostingGroupCategory, record.Stream.Category);
        Assert.Equal(FinanceStreams.CustomerPostingGroupCategory, Record(kernel, FinanceReadNames.CustomerPostingGroup).Category);
        Assert.Equal(2L, record.Version);
        Assert.True(Record(kernel, FinanceReadNames.CustomerPostingGroup).History);

        var edit = Action(kernel, FinanceReadNames.CustomerPostingGroup, "posting.update-customer-group");
        Assert.Equal("$self", edit.Prefill["code"]);
        Assert.Equal("description", edit.Prefill["description"]);
        Assert.Equal("receivablesAccount", edit.Prefill["receivablesAccount"]);
        Assert.Equal(("Edit", "Muuda"), (edit.Labels?["en"], edit.Labels?["et"]));
    }

    [Fact]
    public async Task U45_another_companys_setup_is_never_listed_or_opened()
    {
        var kernel = SetupKernel();

        var rows = await ListAsync<CustomerPostingGroupRow>(kernel, FinanceReadNames.CustomerPostingGroupList);
        var other = await ReadAsync(kernel, FinanceReadNames.CustomerPostingGroup, "OTHER");
        var unknown = await ReadAsync(kernel, FinanceReadNames.CustomerPostingGroup, "NOPE");

        Assert.DoesNotContain(rows, r => r.Code == "OTHER");
        Assert.Null(other);
        Assert.Null(unknown);
    }

    // ---- U41 vendor and product posting groups ----------------------------------------------------------------

    [Fact]
    public async Task U41_vendor_and_product_posting_groups_are_listed_by_code_and_open_with_a_prefilled_edit()
    {
        var kernel = SetupKernel();

        var vendors = await ListAsync<VendorPostingGroupRow>(kernel, FinanceReadNames.VendorPostingGroupList);
        var products = await ListAsync<ProductPostingGroupRow>(kernel, FinanceReadNames.ProductPostingGroupList);
        var services = await ReadAsync(kernel, FinanceReadNames.ProductGroup, "SERVICES");
        var vendor = await ReadAsync(kernel, FinanceReadNames.VendorPostingGroup, "DOMESTIC");

        Assert.Equal([new VendorPostingGroupRow("DOMESTIC", "DOMESTIC", "Domestic vendors", "2100", "Payables")], vendors);
        Assert.Equal([new ProductPostingGroupRow("GOODS", "GOODS", "Goods"), new ProductPostingGroupRow("SERVICES", "SERVICES", "Services")], products);
        Assert.Equal(new ProductPostingGroupRow("SERVICES", "SERVICES", "Services"), services?.Values);
        Assert.Equal(FinanceStreams.ProductPostingGroupCategory, services?.Stream.Category);
        Assert.Equal(FinanceStreams.VendorPostingGroupCategory, vendor?.Stream.Category);

        var editVendor = Action(kernel, FinanceReadNames.VendorPostingGroup, "posting.update-vendor-group");
        Assert.Equal(("$self", "description", "payablesAccount"), (editVendor.Prefill["code"], editVendor.Prefill["description"], editVendor.Prefill["payablesAccount"]));
        var editProduct = Action(kernel, FinanceReadNames.ProductGroup, "posting.update-product-group");
        Assert.Equal(("$self", "description"), (editProduct.Prefill["code"], editProduct.Prefill["description"]));
    }

    // ---- U42 general posting setup ------------------------------------------------------------------------------

    [Fact]
    public async Task U42_the_general_posting_setup_lists_business_by_product_group_with_account_names()
    {
        // [SCENARIO] U42: "why SI-2's revenue went to 3000": DOMESTIC × SERVICES → 3000 Revenue.
        var kernel = SetupKernel();

        var rows = await ListAsync<GeneralPostingSetupRow>(kernel, FinanceReadNames.GeneralPostingSetupList);

        Assert.Equal(
            [
                new GeneralPostingSetupRow("DOMESTIC:GOODS", "DOMESTIC", "GOODS", "3000", "Revenue", "4000", "Purchases"),
                new GeneralPostingSetupRow("DOMESTIC:SERVICES", "DOMESTIC", "SERVICES", "3000", "Revenue", "4000", "Purchases"),
                new GeneralPostingSetupRow("EU:SERVICES", "EU", "SERVICES", "3000", "Revenue", null, null),
            ],
            rows);
    }

    [Fact]
    public async Task U42_a_general_posting_setup_record_opens_by_business_and_product_group_and_edits_prefilled()
    {
        var kernel = SetupKernel();
        Given(kernel, new SetGeneralPostingSetup(Id(), "EU", "SERVICES", "3000", "4000"));

        var record = await ReadAsync(kernel, FinanceReadNames.GeneralPostingSetup, "EU:SERVICES");
        var missing = await ReadAsync(kernel, FinanceReadNames.GeneralPostingSetup, "EU:GOODS");

        Assert.Equal(new GeneralPostingSetupRow("EU:SERVICES", "EU", "SERVICES", "3000", "Revenue", "4000", "Purchases"), record?.Values);
        Assert.Equal(FinanceStreams.GeneralPostingSetupCategory, record?.Stream.Category);
        Assert.Equal(2L, record?.Version);
        Assert.Null(missing);

        var edit = Action(kernel, FinanceReadNames.GeneralPostingSetup, "posting.set-general-setup");
        Assert.Equal(
            ("businessGroup", "productGroup", "salesAccount", "purchaseAccount"),
            (edit.Prefill["businessGroup"], edit.Prefill["productGroup"], edit.Prefill["salesAccount"], edit.Prefill["purchaseAccount"]));
    }

    // ---- U43 tax categories ---------------------------------------------------------------------------------------

    [Fact]
    public async Task U43_tax_categories_show_the_rate_valid_on_the_reads_today()
    {
        // [SCENARIO] U43: on 30 Nov 2026 STD is 24% (from 2025-07-01); on 30 Jun 2025 it was 22% (from 2025-01-01): the
        // list reads the dated table for today, not the newest row. ZERO has no row.
        var kernel = SetupKernel();
        var query = Query(kernel, FinanceReadNames.TaxCategoryList);

        var now = await query.Read(Scope(kernel) with { Today = new DateOnly(2026, 11, 30) }, new QueryRequest(new Dictionary<string, string>(), null, 100), Ct);
        var then = await query.Read(Scope(kernel) with { Today = new DateOnly(2025, 6, 30) }, new QueryRequest(new Dictionary<string, string>(), null, 100), Ct);

        Assert.Equal(
            [
                new TaxCategoryListRow("STD", "STD", "Standard", "normal", 24m, new DateOnly(2025, 7, 1), "2410", null),
                new TaxCategoryListRow("ZERO", "ZERO", "Zero rated", "zero-rated", null, null, null, null),
            ],
            now.Rows.Cast<TaxCategoryListRow>());
        var std = Assert.IsType<TaxCategoryListRow>(then.Rows[0]);
        Assert.Equal((22m, new DateOnly(2025, 1, 1)), (std.CurrentRate, std.CurrentRateValidFrom));
    }

    [Fact]
    public async Task U43_a_tax_category_record_lists_every_dated_rate_oldest_first_and_offers_edit_and_set_rate()
    {
        var kernel = SetupKernel();
        Given(kernel, new SetTaxRate(Id(), "STD", new DateOnly(2027, 1, 1), 25m));

        var record = await ReadAsync(kernel, FinanceReadNames.TaxCategory, "STD", Scope(kernel) with { Today = new DateOnly(2026, 11, 30) });

        var view = Assert.IsType<TaxCategoryView>(record?.Values);
        Assert.Equal(("STD", "Standard", "normal", 24m), (view.Code, view.Name, view.Treatment, view.CurrentRate));
        Assert.Equal(
            [new TaxRateRow(new DateOnly(2024, 1, 1), 20m), new TaxRateRow(new DateOnly(2025, 1, 1), 22m), new TaxRateRow(new DateOnly(2025, 7, 1), 24m), new TaxRateRow(new DateOnly(2027, 1, 1), 25m)],
            view.Rates);
        Assert.Equal(FinanceStreams.TaxCategoryCategory, record!.Stream.Category);

        var edit = Action(kernel, FinanceReadNames.TaxCategory, "tax.update-category");
        Assert.Equal(("$self", "name"), (edit.Prefill["code"], edit.Prefill["name"]));
        var setRate = Action(kernel, FinanceReadNames.TaxCategory, "tax.set-rate");
        Assert.Equal("$self", setRate.Prefill["category"]);
    }

    // ---- U44 accounting periods -------------------------------------------------------------------------------------

    [Fact]
    public async Task U44_the_periods_are_listed_latest_first_with_their_status()
    {
        var kernel = SetupKernel();

        var rows = await ListAsync<AccountingPeriodRow>(kernel, FinanceReadNames.AccountingPeriodList);

        Assert.Equal(12, rows.Count);
        Assert.Equal(Enumerable.Range(1, 12).Reverse().Select(m => new DateOnly(2026, m, 1)), rows.Select(r => r.Start));
        Assert.All(rows, r => Assert.Equal(r.Start.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture), r.Id));
        Assert.Equal(new AccountingPeriodRow("2026-06-01", new DateOnly(2026, 6, 1), new DateOnly(2026, 6, 30), "closed", null), Assert.Single(rows, r => r.Start.Month == 6));
        Assert.Equal(new AccountingPeriodRow("2026-07-01", new DateOnly(2026, 7, 1), new DateOnly(2026, 7, 31), "soft-closed", "sales.post-invoice"), Assert.Single(rows, r => r.Start.Month == 7));
        Assert.All(rows.Where(r => r.Start.Month is not 6 and not 7), r => Assert.Equal(("open", (string?)null), (r.Status, r.AllowedCommands)));
    }

    [Fact]
    public async Task U44_a_closed_period_offers_reopen_and_an_open_one_close()
    {
        // [SCENARIO] U44: the actions follow the status; period.close is offered on the surface like period.reopen.
        var kernel = SetupKernel();

        var june = await ReadAsync(kernel, FinanceReadNames.AccountingPeriod, "2026-06-01");
        var record = Record(kernel, FinanceReadNames.AccountingPeriod);

        Assert.Equal("closed", Assert.IsType<AccountingPeriodRow>(june?.Values).Status);
        Assert.Equal(Periods.Calendar(Company), june!.Stream);
        var reopen = Assert.Single(record.Actions, a => a.Command == "period.reopen");
        Assert.Equal(("start", "status", "closed"), (reopen.Prefill["start"], reopen.WhenField, reopen.WhenEquals));
        var close = Assert.Single(record.Actions, a => a.Command == "period.close");
        Assert.Equal(("start", "status", "open"), (close.Prefill["start"], close.WhenField, close.WhenEquals));
        Assert.Equal("period.close", kernel.Catalog.SurfacedKernelCommands[typeof(ClosePeriod)]);
        var labels = typeof(ClosePeriod).GetCustomAttributes(typeof(LabelAttribute), false).Cast<LabelAttribute>().ToDictionary(l => l.Language, l => l.Text, StringComparer.Ordinal);
        Assert.Equal(("Close period", "Sulge periood"), (labels.GetValueOrDefault("en"), labels.GetValueOrDefault("et")));
        Assert.Null(await ReadAsync(kernel, FinanceReadNames.AccountingPeriod, "2025-06-01"));
    }

    // ---- U46 number series (no draws: finance alone draws none) ---------------------------------------------------

    [Fact]
    public async Task U46_a_series_shows_its_last_and_next_number_padded_to_its_width()
    {
        var kernel = NewKernel();
        Given(kernel, new DefineNumberSeries(Id(), "X", "X-", 5, LastSequence: 41), new DefineNumberSeries(Id(), "NEW", "N", 0));
        Given(kernel, Other, new DefineNumberSeries(Id(), "OTHER", "O-", 0));

        var rows = await ListAsync<NumberSeriesRow>(kernel, FinanceReadNames.NumberSeriesList);

        Assert.Equal(
            [
                new NumberSeriesRow("NEW", "NEW", "N", 0, null, "N1"),
                new NumberSeriesRow("X", "X", "X-", 5, "X-00041", "X-00042"),
            ],
            rows);
        Assert.Equal(41L, await ((IStateStore)kernel).LastNumberAsync(TestContexts.Default.Tenant, Company, "X", Ct));
        Assert.Null(await ((IStateStore)kernel).LastNumberAsync(TestContexts.Default.Tenant, Company, "OTHER", Ct));
    }

    // ---- U47 pickers on the setup forms ------------------------------------------------------------------------------

    [Theory]
    [InlineData(typeof(SetGeneralPostingSetup), "businessGroup", FinanceReadNames.BusinessPostingGroup)]
    [InlineData(typeof(SetGeneralPostingSetup), "productGroup", FinanceReadNames.ProductGroup)]
    [InlineData(typeof(SetGeneralPostingSetup), "salesAccount", FinanceReadNames.PostingAccount)]
    [InlineData(typeof(SetGeneralPostingSetup), "purchaseAccount", FinanceReadNames.PostingAccount)]
    [InlineData(typeof(CreateCustomerPostingGroup), "receivablesAccount", FinanceReadNames.PostingAccount)]
    [InlineData(typeof(UpdateCustomerPostingGroup), "receivablesAccount", FinanceReadNames.PostingAccount)]
    [InlineData(typeof(UpdateCustomerPostingGroup), "code", FinanceReadNames.CustomerPostingGroup)]
    [InlineData(typeof(CreateVendorPostingGroup), "payablesAccount", FinanceReadNames.PostingAccount)]
    [InlineData(typeof(UpdateVendorPostingGroup), "payablesAccount", FinanceReadNames.PostingAccount)]
    [InlineData(typeof(UpdateVendorPostingGroup), "code", FinanceReadNames.VendorPostingGroup)]
    [InlineData(typeof(UpdateProductPostingGroup), "code", FinanceReadNames.ProductGroup)]
    [InlineData(typeof(UpdateTaxCategory), "code", FinanceReadNames.TaxCategory)]
    [InlineData(typeof(SetTaxRate), "category", FinanceReadNames.TaxCategory)]
    public void U47_setup_command_fields_are_pickers_of_their_entity(Type command, string field, string entity)
    {
        // [SCENARIO] U47: "Set general posting setup is four free-text fields — no pickers for the groups or the accounts".
        var member = Assert.Single(ReadMembers.Of(command), m => m.Name == field);

        Assert.Equal(entity, member.Get<ReferenceAttribute>()?.Entity);
    }

    [Fact]
    public async Task U47_the_business_posting_group_picker_offers_customer_and_vendor_groups_by_code_each_once()
    {
        var kernel = SetupKernel();
        Given(kernel, new CreateVendorPostingGroup(Id(), "FOREIGN", "Foreign vendors"));

        var options = await Lookup(kernel, FinanceReadNames.BusinessPostingGroup).Search(Scope(kernel), "", LookupDefinition.DefaultLimit, Ct);
        var foreign = await Lookup(kernel, FinanceReadNames.BusinessPostingGroup).Search(Scope(kernel), "for", LookupDefinition.DefaultLimit, Ct);

        Assert.Equal(["DOMESTIC", "EU", "FOREIGN"], options.Select(o => o.Id).ToArray());
        Assert.All(options, o => Assert.Equal(o.Id, o.Label));
        Assert.Equal("Foreign vendors", Assert.Single(foreign).Detail);
        Assert.DoesNotContain(options, o => o.Id == "OTHER");
    }

    // ---- U48 the setup views ------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(FinanceReadNames.CustomerPostingGroupList, "Customer posting groups", "Kliendi konteerimisgrupid")]
    [InlineData(FinanceReadNames.VendorPostingGroupList, "Vendor posting groups", "Hankija konteerimisgrupid")]
    [InlineData(FinanceReadNames.ProductPostingGroupList, "Product posting groups", "Toote konteerimisgrupid")]
    [InlineData(FinanceReadNames.GeneralPostingSetupList, "General posting setup", "Üldine konteerimisseadistus")]
    [InlineData(FinanceReadNames.TaxCategoryList, "Tax categories", "Maksukategooriad")]
    [InlineData(FinanceReadNames.AccountingPeriodList, "Accounting periods", "Aruandeperioodid")]
    [InlineData(FinanceReadNames.NumberSeriesList, "Number series", "Numbriseeriad")]
    public void U48_each_setup_list_is_a_grid_view_in_the_setup_section_for_setup_admins(string id, string? en, string? et)
    {
        var views = Views(NewKernel());

        Assert.True(views.TryGetValue(id, out var view), $"{id} must be a shipped view.");
        Assert.Equal("grid", view.GetProperty("kind").GetString());
        Assert.Equal(id, view.GetProperty("query").GetString());
        if (en is not null)
        {
            Assert.Equal((en, et), (view.GetProperty("title").GetProperty("en").GetString(), view.GetProperty("title").GetProperty("et").GetString()));
        }

        var section = view.GetProperty("section");
        Assert.Equal("setup", section.GetProperty("id").GetString());
        Assert.Equal(("Setup", "Seadistus"), (section.GetProperty("title").GetProperty("en").GetString(), section.GetProperty("title").GetProperty("et").GetString()));
        Assert.Equal("setup.admin", view.GetProperty("scope").GetString());
    }

    [Fact]
    public void U48_the_chart_of_accounts_and_currencies_are_in_finance_not_setup()
    {
        // Amended by docs/specs/reports-and-navigation-ui.md RN60 (#365): every list has a section; the chart of
        // accounts and the currencies are everyday accounting (Finance), and currencies no longer need setup.admin.
        var views = Views(NewKernel());

        foreach (var id in new[] { FinanceReadNames.AccountList, FinanceReadNames.CurrencyList })
        {
            Assert.True(views[id].TryGetProperty("section", out var section), $"{id} must name its section (RN60).");
            Assert.Equal("finance", section.GetProperty("id").GetString());
            Assert.False(views[id].TryGetProperty("scope", out _), $"{id} is shown to everyone.");
        }
    }
}
