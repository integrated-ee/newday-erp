using System.Globalization;
using NewDay.Kernel;

namespace NewDay.Modules.Finance;

/// <summary>
/// The setup behind a posting, readable (docs/specs/ui-polish.md U40-U48, #249): customer, vendor and product posting
/// groups, the general posting setup, tax categories, accounting periods and number series each get a list, a record with
/// its History and an Edit prefilled from the record, and a grid view in the Setup section of the navigation. Setup tables
/// are small, so their lists read the company's category whole (paged-read-models, "Not in this change") and page in
/// memory. Reads only; company-scoped.
/// </summary>
internal static class SetupReads
{
    /// <summary>The most rows a setup list reads per company.</summary>
    private const int MaxRows = 5000;

    /// <summary>
    /// The category the accounting period record is registered under. A period is one row of the company's calendar
    /// stream (<see cref="Periods.Calendar"/>), which holds every period, so no stream leads to one period: the record's
    /// History is the calendar's, but a <c>period.*</c> commit does not land on a period (U52).
    /// </summary>
    internal const string AccountingPeriodCategory = "finance.accounting-period";

    /// <summary>The navigation section of every setup list (U48; its order: spec reports-and-navigation-ui RN60).</summary>
    private const string Section = """{ "id": "setup", "title": { "en": "Setup", "et": "Seadistus" }, "order": 90 }""";

    internal static IModuleBuilder Register(IModuleBuilder builder)
    {
        builder
            .RecordRead(RecordReadDefinition.For<CustomerPostingGroupRow>(FinanceReadNames.CustomerPostingGroup, FinanceStreams.CustomerPostingGroupCategory, ReadCustomerGroupAsync) with
            {
                TitleField = "code",
                History = true,
                Actions =
                [
                    new RecordAction(
                        "posting.update-customer-group",
                        new Dictionary<string, string> { ["code"] = "$self", ["description"] = "description", ["receivablesAccount"] = "receivablesAccount" },
                        Labels("Edit", "Muuda")),
                ],
            })
            .RecordRead(RecordReadDefinition.For<VendorPostingGroupRow>(FinanceReadNames.VendorPostingGroup, FinanceStreams.VendorPostingGroupCategory, ReadVendorGroupAsync) with
            {
                TitleField = "code",
                History = true,
                Actions =
                [
                    new RecordAction(
                        "posting.update-vendor-group",
                        new Dictionary<string, string> { ["code"] = "$self", ["description"] = "description", ["payablesAccount"] = "payablesAccount" },
                        Labels("Edit", "Muuda")),
                ],
            })
            .RecordRead(RecordReadDefinition.For<ProductPostingGroupRow>(FinanceReadNames.ProductGroup, FinanceStreams.ProductPostingGroupCategory, ReadProductGroupAsync) with
            {
                TitleField = "code",
                History = true,
                Actions =
                [
                    new RecordAction(
                        "posting.update-product-group",
                        new Dictionary<string, string> { ["code"] = "$self", ["description"] = "description" },
                        Labels("Edit", "Muuda")),
                ],
            })
            .RecordRead(RecordReadDefinition.For<ResourcePostingGroupRow>(FinanceReadNames.ResourcePostingGroup, FinanceStreams.ResourcePostingGroupCategory, ReadResourceGroupAsync) with
            {
                TitleField = "code",
                History = true,
                Actions =
                [
                    new RecordAction(
                        "posting.update-resource-group",
                        new Dictionary<string, string>
                        {
                            ["code"] = "$self",
                            ["description"] = "description",
                            ["productGroup"] = "productGroup",
                            ["costAccount"] = "costAccount",
                        },
                        Labels("Edit", "Muuda")),
                ],
            })
            .RecordRead(RecordReadDefinition.For<GeneralPostingSetupRow>(FinanceReadNames.GeneralPostingSetup, FinanceStreams.GeneralPostingSetupCategory, ReadGeneralSetupAsync) with
            {
                TitleField = "id",
                History = true,
                Actions =
                [
                    new RecordAction(
                        "posting.set-general-setup",
                        new Dictionary<string, string>
                        {
                            ["businessGroup"] = "businessGroup",
                            ["productGroup"] = "productGroup",
                            ["salesAccount"] = "salesAccount",
                            ["purchaseAccount"] = "purchaseAccount",
                        },
                        Labels("Edit", "Muuda")),
                ],
            })
            .RecordRead(RecordReadDefinition.For<TaxCategoryView>(FinanceReadNames.TaxCategory, FinanceStreams.TaxCategoryCategory, ReadTaxCategoryAsync) with
            {
                TitleField = "code",
                History = true,
                Actions =
                [
                    new RecordAction(
                        "tax.update-category",
                        new Dictionary<string, string>
                        {
                            ["code"] = "$self",
                            ["name"] = "name",
                            ["payableAccount"] = "payableAccount",
                            ["deductibleAccount"] = "deductibleAccount",
                            ["reverseChargePayableAccount"] = "reverseChargePayableAccount",
                            ["reportCode"] = "reportCode",
                            ["invoiceNote"] = "invoiceNote",
                        },
                        Labels("Edit", "Muuda")),
                    new RecordAction(
                        "tax.set-rate",
                        new Dictionary<string, string> { ["category"] = "$self", ["validFrom"] = "$today" },
                        Labels("Set tax rate", "Määra maksumäär")),
                ],
            })
            .RecordRead(RecordReadDefinition.For<TaxTreatmentMappingView>(FinanceReadNames.TaxTreatmentMapping, FinanceStreams.TaxTreatmentMappingCategory, ReadTaxTreatmentMappingAsync) with
            {
                // Only the treatments the read serves: a domestic mapping row is no record (#745).
                Locate = RecordReadDefinition.LocateRows(
                    (scope, id) => MappedTreatment(id) is { } t ? [FinanceStreams.TaxTreatmentMapping(scope.Company, t)] : [],
                    (_, state) => state is TaxTreatmentMappingState),
                TitleField = "treatment",
                History = true,
                Actions =
                [
                    new RecordAction(
                        "tax.set-treatment-mapping",
                        new Dictionary<string, string> { ["treatment"] = "$self", ["rows"] = "rows" },
                        Labels("Edit", "Muuda")),
                ],
            })
            .RecordRead(RecordReadDefinition.For<AccountingPeriodRow>(FinanceReadNames.AccountingPeriod, AccountingPeriodCategory, ReadPeriodAsync) with
            {
                // A period is a row of the company's period calendar, a stream outside this category (#745).
                Locate = async (scope, id, ct) => await PeriodAsync(scope, id, ct).ConfigureAwait(false) is { } found ? found.Row.Stream : null,
                TitleField = "id",
                StatusField = "status",
                History = true,
                Actions =
                [
                    new RecordAction(
                        ContractNameAttribute.Of(typeof(ClosePeriod))!,
                        new Dictionary<string, string> { ["start"] = "start" },
                        Labels("Close period", "Sulge periood"),
                        WhenField: "status",
                        WhenEquals: PeriodStatusCode(PeriodStatus.Open)),
                    new RecordAction(
                        ContractNameAttribute.Of(typeof(ReopenPeriod))!,
                        new Dictionary<string, string> { ["start"] = "start" },
                        Labels("Reopen period", "Ava periood uuesti"),
                        WhenField: "status",
                        WhenEquals: PeriodStatusCode(PeriodStatus.Closed)),
                ],
            })
            .RecordRead(RecordReadDefinition.For<NumberSeriesRow>(FinanceReadNames.NumberSeries, NumberSeries.DefinitionCategory, ReadNumberSeriesAsync) with
            {
                TitleField = "code",
                History = true,
            })
            .Query(QueryDefinition.For<CustomerPostingGroupRow>(FinanceReadNames.CustomerPostingGroupList, FinanceReadNames.CustomerPostingGroup, CustomerGroupListAsync))
            .Query(QueryDefinition.For<VendorPostingGroupRow>(FinanceReadNames.VendorPostingGroupList, FinanceReadNames.VendorPostingGroup, VendorGroupListAsync))
            .Query(QueryDefinition.For<ProductPostingGroupRow>(FinanceReadNames.ProductPostingGroupList, FinanceReadNames.ProductGroup, ProductGroupListAsync))
            .Query(QueryDefinition.For<ResourcePostingGroupRow>(FinanceReadNames.ResourcePostingGroupList, FinanceReadNames.ResourcePostingGroup, ResourceGroupListAsync))
            .Query(QueryDefinition.For<GeneralPostingSetupRow>(FinanceReadNames.GeneralPostingSetupList, FinanceReadNames.GeneralPostingSetup, GeneralSetupListAsync))
            .Query(QueryDefinition.For<TaxCategoryListRow>(FinanceReadNames.TaxCategoryList, FinanceReadNames.TaxCategory, TaxCategoryListAsync))
            .Query(QueryDefinition.For<TaxTreatmentMappingListRow>(FinanceReadNames.TaxTreatmentMappingList, FinanceReadNames.TaxTreatmentMapping, TaxTreatmentMappingListAsync))
            .Query(QueryDefinition.For<AccountingPeriodRow>(FinanceReadNames.AccountingPeriodList, FinanceReadNames.AccountingPeriod, PeriodListAsync))
            .Query(QueryDefinition.For<NumberSeriesRow>(FinanceReadNames.NumberSeriesList, FinanceReadNames.NumberSeries, NumberSeriesListAsync))
            .Lookup(new LookupDefinition(FinanceReadNames.BusinessPostingGroup, BusinessGroupsAsync))
            .Lookup(new LookupDefinition(FinanceReadNames.ResourcePostingGroup, ResourceGroupsAsync));
        foreach (var view in Views)
        {
            builder.View(view);
        }

        return builder;
    }

    /// <summary>The setup lists' grid views, in navigation order (U48), and the number series list's define form.</summary>
    internal static IReadOnlyList<string> Views { get; } =
    [
        Grid(10, FinanceReadNames.CustomerPostingGroupList, "Customer posting groups", "Kliendi konteerimisgrupid", ["code", "description", "receivablesAccount", "receivablesAccountName"]),
        Grid(20, FinanceReadNames.VendorPostingGroupList, "Vendor posting groups", "Hankija konteerimisgrupid", ["code", "description", "payablesAccount", "payablesAccountName"]),
        Grid(30, FinanceReadNames.ProductPostingGroupList, "Product posting groups", "Toote konteerimisgrupid", ["code", "description"]),
        Grid(35, FinanceReadNames.ResourcePostingGroupList, "Resource posting groups", "Ressursi konteerimisgrupid", ["code", "description", "productGroup", "costAccount", "costAccountName"]),
        Grid(
            40,
            FinanceReadNames.GeneralPostingSetupList,
            "General posting setup",
            "Üldine konteerimisseadistus",
            ["businessGroup", "productGroup", "salesAccount", "salesAccountName", "purchaseAccount", "purchaseAccountName"]),
        Grid(50, FinanceReadNames.TaxCategoryList, "Tax categories", "Maksukategooriad", ["code", "name", "treatment", "currentRate", "currentRateValidFrom", "payableAccount", "deductibleAccount"], ["treatment"]),
        Grid(55, FinanceReadNames.TaxTreatmentMappingList, "VAT treatment mappings", "Käibemaksukohtlemise vastavused", ["treatment", "rowCount", "version"], ["treatment"]),
        Grid(60, FinanceReadNames.AccountingPeriodList, "Accounting periods", "Aruandeperioodid", ["start", "end", "status", "allowedCommands"], ["status", "start"]),
        Grid(70, FinanceReadNames.NumberSeriesList, "Number series", "Numbriseeriad", ["code", "family", "prefix", "width", "lastNumber", "nextNumber"], create: DefineNumberSeriesView),
        DefineNumberSeriesForm,
    ];

    /// <summary>The form view the number series list offers as *Define number series* (numbering-rules decision 26, RDN105).</summary>
    internal const string DefineNumberSeriesView = "number-series.define";

    /// <summary>
    /// The *Define number series* form: the generated form of <c>number-series.define</c> (no sections, so every field of
    /// the contract with its hints), named so the number series list can offer it as its create action (#221). The list
    /// offers it only when the session permits the command (Model §4 "Number series setup").
    /// </summary>
    private const string DefineNumberSeriesForm = """
        {
          "id": "number-series.define",
          "version": 1,
          "kind": "form",
          "title": { "et": "Määra numbriseeria", "en": "Define number series" },
          "command": "number-series.define"
        }
        """;

    /// <summary>The section and scope members every setup list view carries (U48), as JSON members.</summary>
    internal const string SetupMembers = "\"section\": " + Section + ",\n  \"scope\": \"setup.admin\"";

    /// <summary>A setup list's grid view at <paramref name="navOrder"/> in the Setup section (spec reports-and-navigation-ui RN60), with optional filter fields and create form view (#221).</summary>
    private static string Grid(int navOrder, string id, string en, string et, string[] columns, string[]? filters = null, string? create = null) =>
        "{\n  \"id\": \"" + id + "\",\n  \"version\": 1,\n  \"kind\": \"grid\",\n  \"title\": { \"et\": \"" + et + "\", \"en\": \"" + en + "\" },\n  \"query\": \""
        + id + "\",\n  " + SetupMembers + ",\n  \"navOrder\": " + navOrder.ToString(CultureInfo.InvariantCulture) + ",\n  \"columns\": [" + string.Join(", ", columns.Select(c => "{ \"field\": \"" + c + "\" }")) + "]"
        + (filters is null ? "" : ",\n  \"filters\": [" + string.Join(", ", filters.Select(f => "{ \"field\": \"" + f + "\" }")) + "]")
        + (create is null ? "" : ",\n  \"create\": { \"view\": \"" + create + "\" }") + "\n}";

    private static Dictionary<string, string> Labels(string en, string et) => new(StringComparer.Ordinal) { ["en"] = en, ["et"] = et };

    // ---- posting groups ---------------------------------------------------------------------------------------------

    private static async Task<RecordSnapshot?> ReadCustomerGroupAsync(ReadScope scope, string id, CancellationToken cancellationToken)
    {
        if (!FinanceCodes.IsValid(id)
            || (await scope.State.GetStateAsync(scope.Tenant, FinanceStreams.CustomerPostingGroup(scope.Company, id), cancellationToken).ConfigureAwait(false)) is not { State: CustomerPostingGroupState group } row)
        {
            return null;
        }

        var names = new AccountNames(scope);
        return new RecordSnapshot(row.Stream, row.Version, await CustomerGroupRowAsync(group, names, cancellationToken).ConfigureAwait(false));
    }

    private static async Task<QueryPage> CustomerGroupListAsync(ReadScope scope, QueryRequest request, CancellationToken cancellationToken)
    {
        var names = new AccountNames(scope);
        var rows = new List<CustomerPostingGroupRow>();
        foreach (var group in await StatesAsync<CustomerPostingGroupState>(scope, FinanceStreams.CustomerPostingGroupCategory, cancellationToken).ConfigureAwait(false))
        {
            rows.Add(await CustomerGroupRowAsync(group, names, cancellationToken).ConfigureAwait(false));
        }

        return ListPaging.Page(scope, rows, request, r => r.Code, Codes<CustomerPostingGroupRow>(r => r.Code));
    }

    private static async Task<CustomerPostingGroupRow> CustomerGroupRowAsync(CustomerPostingGroupState g, AccountNames names, CancellationToken cancellationToken) =>
        new(g.Code, g.Code, g.Description, g.ReceivablesAccount, await names.NameAsync(g.ReceivablesAccount, cancellationToken).ConfigureAwait(false));

    private static async Task<RecordSnapshot?> ReadVendorGroupAsync(ReadScope scope, string id, CancellationToken cancellationToken)
    {
        if (!FinanceCodes.IsValid(id)
            || (await scope.State.GetStateAsync(scope.Tenant, FinanceStreams.VendorPostingGroup(scope.Company, id), cancellationToken).ConfigureAwait(false)) is not { State: VendorPostingGroupState group } row)
        {
            return null;
        }

        var names = new AccountNames(scope);
        return new RecordSnapshot(row.Stream, row.Version, await VendorGroupRowAsync(group, names, cancellationToken).ConfigureAwait(false));
    }

    private static async Task<QueryPage> VendorGroupListAsync(ReadScope scope, QueryRequest request, CancellationToken cancellationToken)
    {
        var names = new AccountNames(scope);
        var rows = new List<VendorPostingGroupRow>();
        foreach (var group in await StatesAsync<VendorPostingGroupState>(scope, FinanceStreams.VendorPostingGroupCategory, cancellationToken).ConfigureAwait(false))
        {
            rows.Add(await VendorGroupRowAsync(group, names, cancellationToken).ConfigureAwait(false));
        }

        return ListPaging.Page(scope, rows, request, r => r.Code, Codes<VendorPostingGroupRow>(r => r.Code));
    }

    private static async Task<VendorPostingGroupRow> VendorGroupRowAsync(VendorPostingGroupState g, AccountNames names, CancellationToken cancellationToken) =>
        new(g.Code, g.Code, g.Description, g.PayablesAccount, await names.NameAsync(g.PayablesAccount, cancellationToken).ConfigureAwait(false));

    private static async Task<RecordSnapshot?> ReadProductGroupAsync(ReadScope scope, string id, CancellationToken cancellationToken) =>
        FinanceCodes.IsValid(id)
        && (await scope.State.GetStateAsync(scope.Tenant, FinanceStreams.ProductPostingGroup(scope.Company, id), cancellationToken).ConfigureAwait(false)) is { State: ProductPostingGroupState g } row
            ? new RecordSnapshot(row.Stream, row.Version, new ProductPostingGroupRow(g.Code, g.Code, g.Description))
            : null;

    private static async Task<QueryPage> ProductGroupListAsync(ReadScope scope, QueryRequest request, CancellationToken cancellationToken) =>
        ListPaging.Page(
            scope,
            (await StatesAsync<ProductPostingGroupState>(scope, FinanceStreams.ProductPostingGroupCategory, cancellationToken).ConfigureAwait(false))
                .Select(g => new ProductPostingGroupRow(g.Code, g.Code, g.Description)),
            request,
            r => r.Code,
            Codes<ProductPostingGroupRow>(r => r.Code));

    private static async Task<RecordSnapshot?> ReadResourceGroupAsync(ReadScope scope, string id, CancellationToken cancellationToken)
    {
        if (!FinanceCodes.IsValid(id)
            || (await scope.State.GetStateAsync(scope.Tenant, FinanceStreams.ResourcePostingGroup(scope.Company, id), cancellationToken).ConfigureAwait(false)) is not { State: ResourcePostingGroupState group } row)
        {
            return null;
        }

        var names = new AccountNames(scope);
        return new RecordSnapshot(row.Stream, row.Version, await ResourceGroupRowAsync(group, names, cancellationToken).ConfigureAwait(false));
    }

    private static async Task<QueryPage> ResourceGroupListAsync(ReadScope scope, QueryRequest request, CancellationToken cancellationToken)
    {
        var names = new AccountNames(scope);
        var rows = new List<ResourcePostingGroupRow>();
        foreach (var group in await StatesAsync<ResourcePostingGroupState>(scope, FinanceStreams.ResourcePostingGroupCategory, cancellationToken).ConfigureAwait(false))
        {
            rows.Add(await ResourceGroupRowAsync(group, names, cancellationToken).ConfigureAwait(false));
        }

        return ListPaging.Page(scope, rows, request, r => r.Code, Codes<ResourcePostingGroupRow>(r => r.Code));
    }

    private static async Task<ResourcePostingGroupRow> ResourceGroupRowAsync(ResourcePostingGroupState g, AccountNames names, CancellationToken cancellationToken) =>
        new(g.Code, g.Code, g.Description, g.ProductGroup, g.CostAccount, await names.NameAsync(g.CostAccount, cancellationToken).ConfigureAwait(false));

    private static async Task<IReadOnlyList<LookupOption>> ResourceGroupsAsync(ReadScope scope, string text, int limit, CancellationToken cancellationToken) =>
        LookupDefinition.Match(
            (await StatesAsync<ResourcePostingGroupState>(scope, FinanceStreams.ResourcePostingGroupCategory, cancellationToken).ConfigureAwait(false))
                .OrderBy(g => g.Code, StringComparer.Ordinal)
                .Select(g => new LookupOption(g.Code, g.Code, g.Description)),
            text,
            limit);

    /// <summary>The customer and the vendor posting groups by code, each code once (the customer group's description first), U47.</summary>
    private static async Task<IReadOnlyList<LookupOption>> BusinessGroupsAsync(ReadScope scope, string text, int limit, CancellationToken cancellationToken)
    {
        var customers = (await StatesAsync<CustomerPostingGroupState>(scope, FinanceStreams.CustomerPostingGroupCategory, cancellationToken).ConfigureAwait(false))
            .Select(g => new LookupOption(g.Code, g.Code, g.Description));
        var vendors = (await StatesAsync<VendorPostingGroupState>(scope, FinanceStreams.VendorPostingGroupCategory, cancellationToken).ConfigureAwait(false))
            .Select(g => new LookupOption(g.Code, g.Code, g.Description));
        var options = customers.Concat(vendors)
            .GroupBy(o => o.Id, StringComparer.Ordinal)
            .Select(g => g.First())
            .OrderBy(o => o.Id, StringComparer.Ordinal);
        return LookupDefinition.Match(options, text, limit);
    }

    // ---- general posting setup --------------------------------------------------------------------------------------

    private static async Task<RecordSnapshot?> ReadGeneralSetupAsync(ReadScope scope, string id, CancellationToken cancellationToken)
    {
        var parts = id.Split(':');
        if (parts.Length != 2 || !FinanceCodes.IsValid(parts[0]) || !FinanceCodes.IsValid(parts[1])
            || (await scope.State.GetStateAsync(scope.Tenant, FinanceStreams.GeneralPostingSetup(scope.Company, parts[0], parts[1]), cancellationToken).ConfigureAwait(false)) is not { State: GeneralPostingSetupState setup } row)
        {
            return null;
        }

        return new RecordSnapshot(row.Stream, row.Version, await GeneralSetupRowAsync(setup, new AccountNames(scope), cancellationToken).ConfigureAwait(false));
    }

    private static async Task<QueryPage> GeneralSetupListAsync(ReadScope scope, QueryRequest request, CancellationToken cancellationToken)
    {
        var names = new AccountNames(scope);
        var rows = new List<GeneralPostingSetupRow>();
        foreach (var setup in await StatesAsync<GeneralPostingSetupState>(scope, FinanceStreams.GeneralPostingSetupCategory, cancellationToken).ConfigureAwait(false))
        {
            rows.Add(await GeneralSetupRowAsync(setup, names, cancellationToken).ConfigureAwait(false));
        }

        // Business group, then product group: the separator sorts below every code character; codes ordinal.
        return ListPaging.Page(
            scope,
            rows,
            request,
            r => ListKeys.Join(r.BusinessGroup, r.ProductGroup),
            new Dictionary<string, Func<GeneralPostingSetupRow, string?>>(StringComparer.Ordinal) { ["businessGroup"] = r => r.BusinessGroup, ["productGroup"] = r => r.ProductGroup });
    }

    private static async Task<GeneralPostingSetupRow> GeneralSetupRowAsync(GeneralPostingSetupState s, AccountNames names, CancellationToken cancellationToken) =>
        new(
            s.BusinessGroup + ":" + s.ProductGroup,
            s.BusinessGroup,
            s.ProductGroup,
            s.SalesAccount,
            await names.NameAsync(s.SalesAccount, cancellationToken).ConfigureAwait(false),
            s.PurchaseAccount,
            await names.NameAsync(s.PurchaseAccount, cancellationToken).ConfigureAwait(false));

    // ---- tax categories ---------------------------------------------------------------------------------------------

    private static async Task<RecordSnapshot?> ReadTaxCategoryAsync(ReadScope scope, string id, CancellationToken cancellationToken)
    {
        if (!FinanceCodes.IsValid(id)
            || (await scope.State.GetStateAsync(scope.Tenant, FinanceStreams.TaxCategory(scope.Company, id), cancellationToken).ConfigureAwait(false)) is not { State: TaxCategoryState c } row)
        {
            return null;
        }

        return new RecordSnapshot(row.Stream, row.Version, new TaxCategoryView(
            c.Code,
            c.Name,
            TreatmentCode(c.Treatment),
            c.RateOn(scope.Today)?.Percent,
            [.. c.Rates.OrderBy(r => r.ValidFrom).Select(r => new TaxRateRow(r.ValidFrom, r.Percent))],
            c.PayableAccount,
            c.DeductibleAccount,
            c.ReverseChargePayableAccount,
            c.ReportCode,
            c.InvoiceNote));
    }

    private static async Task<QueryPage> TaxCategoryListAsync(ReadScope scope, QueryRequest request, CancellationToken cancellationToken) =>
        ListPaging.Page(
            scope,
            (await StatesAsync<TaxCategoryState>(scope, FinanceStreams.TaxCategoryCategory, cancellationToken).ConfigureAwait(false)).Select(c =>
            {
                var today = c.RateOn(scope.Today);
                return new TaxCategoryListRow(c.Code, c.Code, c.Name, TreatmentCode(c.Treatment), today?.Percent, today?.ValidFrom, c.PayableAccount, c.DeductibleAccount);
            }),
            request,
            r => r.Code,
            Codes<TaxCategoryListRow>(r => r.Code));

    /// <summary>A treatment as rows and records show it: the enum member in kebab case, as commands take it.</summary>
    internal static string TreatmentCode(TaxTreatment treatment) => treatment switch
    {
        TaxTreatment.Normal => "normal",
        TaxTreatment.ReverseCharge => "reverse-charge",
        TaxTreatment.ZeroRated => "zero-rated",
        TaxTreatment.Exempt => "exempt",
        TaxTreatment.OutsideScope => "outside-scope",
        _ => treatment.ToString().ToLowerInvariant(),
    };

    // ---- VAT treatment mappings -------------------------------------------------------------------------------------

    /// <summary>The treatment a <c>tax-treatment-mapping</c> id names: <c>eu</c> or <c>non-eu</c>; null for any other id.</summary>
    private static PartyVatTreatment? MappedTreatment(string id) => id switch
    {
        "eu" => PartyVatTreatment.Eu,
        "non-eu" => PartyVatTreatment.NonEu,
        _ => null,
    };

    private static async Task<RecordSnapshot?> ReadTaxTreatmentMappingAsync(ReadScope scope, string id, CancellationToken cancellationToken)
    {
        if (MappedTreatment(id) is not { } t
            || (await scope.State.GetStateAsync(scope.Tenant, FinanceStreams.TaxTreatmentMapping(scope.Company, t), cancellationToken).ConfigureAwait(false)) is not { State: TaxTreatmentMappingState mapping } row)
        {
            return null;
        }

        return new RecordSnapshot(row.Stream, row.Version, new TaxTreatmentMappingView(
            TaxCategoryDefaults.Code(mapping.Treatment),
            [.. mapping.Rows.Select(r => new TaxTreatmentMappingRowView(
                r.Direction == TaxDirection.Sales ? "sales" : "purchase",
                r.Category,
                r.EffectiveCategory,
                r.ProductGroup))]));
    }

    private static async Task<QueryPage> TaxTreatmentMappingListAsync(ReadScope scope, QueryRequest request, CancellationToken cancellationToken) =>
        ListPaging.Page(
            scope,
            (await StatesAsync<TaxTreatmentMappingState>(scope, FinanceStreams.TaxTreatmentMappingCategory, cancellationToken).ConfigureAwait(false))
                .Select(m =>
                {
                    var code = TaxCategoryDefaults.Code(m.Treatment);
                    return new TaxTreatmentMappingListRow(code, code, m.Rows.Count, m.Version);
                }),
            request,
            r => r.Treatment,
            new Dictionary<string, Func<TaxTreatmentMappingListRow, string?>>(StringComparer.Ordinal) { ["treatment"] = r => r.Treatment });

    // ---- accounting periods -----------------------------------------------------------------------------------------

    /// <summary>The period a record id (its first day, <c>yyyy-MM-dd</c>) names and the calendar row holding it; null when there is none.</summary>
    private static async Task<(StateRow Row, AccountingPeriod Period)?> PeriodAsync(ReadScope scope, string id, CancellationToken cancellationToken) =>
        DateOnly.TryParseExact(id, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var start)
        && (await scope.State.GetStateAsync(scope.Tenant, Periods.Calendar(scope.Company), cancellationToken).ConfigureAwait(false)) is { State: PeriodCalendar calendar } row
        && calendar.Periods.FirstOrDefault(p => p.Start == start) is { } period
            ? (row, period)
            : null;

    private static async Task<RecordSnapshot?> ReadPeriodAsync(ReadScope scope, string id, CancellationToken cancellationToken) =>
        await PeriodAsync(scope, id, cancellationToken).ConfigureAwait(false) is { } found
            ? new RecordSnapshot(found.Row.Stream, found.Row.Version, PeriodRow(found.Period))
            : null;

    private static async Task<QueryPage> PeriodListAsync(ReadScope scope, QueryRequest request, CancellationToken cancellationToken)
    {
        var calendar = (await scope.State.GetStateAsync(scope.Tenant, Periods.Calendar(scope.Company), cancellationToken).ConfigureAwait(false))?.State as PeriodCalendar;
        return ListPaging.Page(scope, (calendar?.Periods ?? []).Select(PeriodRow), request);
    }

    private static AccountingPeriodRow PeriodRow(AccountingPeriod p) => new(
        p.Start.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        p.Start,
        p.End,
        PeriodStatusCode(p.Status),
        p.Status == PeriodStatus.SoftClosed && p.AllowedCommands.Count > 0 ? string.Join(", ", p.AllowedCommands) : null);

    private static string PeriodStatusCode(PeriodStatus status) => status switch
    {
        PeriodStatus.SoftClosed => "soft-closed",
        PeriodStatus.Closed => "closed",
        _ => "open",
    };

    // ---- number series ----------------------------------------------------------------------------------------------

    private static async Task<RecordSnapshot?> ReadNumberSeriesAsync(ReadScope scope, string id, CancellationToken cancellationToken)
    {
        if (!NumberSeries.IsValidCode(id)
            || (await scope.State.GetStateAsync(scope.Tenant, NumberSeries.Definition(scope.Company, id), cancellationToken).ConfigureAwait(false)) is not { State: NumberSeriesState series } row)
        {
            return null;
        }

        var families = await FamiliesAsync(scope, cancellationToken).ConfigureAwait(false);
        return new RecordSnapshot(row.Stream, row.Version, await SeriesRowAsync(scope, series, families, cancellationToken).ConfigureAwait(false));
    }

    private static async Task<QueryPage> NumberSeriesListAsync(ReadScope scope, QueryRequest request, CancellationToken cancellationToken)
    {
        // The page is chosen on the rows without their numbers (no member the list searches, filters or sorts by), and only
        // the page's rows read their last number, so a page reads O(page) counters, not one per series (#626, L20).
        var families = await FamiliesAsync(scope, cancellationToken).ConfigureAwait(false);
        var states = (await StatesAsync<NumberSeriesState>(scope, NumberSeries.DefinitionCategory, cancellationToken).ConfigureAwait(false))
            .ToDictionary(s => s.Code, StringComparer.Ordinal);
        var unnumbered = states.Values.Select(s => new NumberSeriesRow(s.Code, s.Code, s.Prefix, s.Width, null, "", families.GetValueOrDefault(s.Code)));
        var page = ListPaging.Page(scope, unnumbered, request, r => r.Code, Codes<NumberSeriesRow>(r => r.Code));
        var rows = new List<object>(page.Rows.Count);
        foreach (var row in page.Rows.Cast<NumberSeriesRow>())
        {
            rows.Add(await SeriesRowAsync(scope, states[row.Code], families, cancellationToken).ConfigureAwait(false));
        }

        return page with { Rows = rows };
    }

    /// <summary>The last committed number (the kernel's counter, never a simulated draw) and the next one (U46).</summary>
    private static async Task<NumberSeriesRow> SeriesRowAsync(ReadScope scope, NumberSeriesState series, IReadOnlyDictionary<string, string> families, CancellationToken cancellationToken)
    {
        var last = await scope.State.LastNumberAsync(scope.Tenant, scope.Company, series.Code, cancellationToken).ConfigureAwait(false) ?? 0;
        return new NumberSeriesRow(series.Code, series.Code, series.Prefix, series.Width, last > 0 ? Format(series, last) : null, Format(series, last + 1), families.GetValueOrDefault(series.Code));
    }

    /// <summary>
    /// The family of every series <c>number-series.prefixes/{company}</c> lists as a <see cref="NumberSeriesKind.Member"/>: its
    /// code before the first "." (#626). Empty while the record is absent or not indexed, so the read never fails on it and a
    /// base or a legacy code has no family.
    /// </summary>
    private static async Task<IReadOnlyDictionary<string, string>> FamiliesAsync(ReadScope scope, CancellationToken cancellationToken)
    {
        if ((await scope.State.GetStateAsync(scope.Tenant, Numbering.Prefixes(scope.Company), cancellationToken).ConfigureAwait(false))?.State is not NumberSeriesPrefixesState { Indexed: true } record)
        {
            return new Dictionary<string, string>(StringComparer.Ordinal);
        }

        var families = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var series in record.Series)
        {
            var dot = series.Code.IndexOf('.', StringComparison.Ordinal);
            if (series.Kind == NumberSeriesKind.Member && dot > 0)
            {
                families[series.Code] = series.Code[..dot];
            }
        }

        return families;
    }

    private static string Format(NumberSeriesState series, long sequence) => NumberSeries.Format(series.Prefix, series.Width, sequence);

    // ---- shared -----------------------------------------------------------------------------------------------------

    /// <summary>A list's <c>code</c> column in ordinal order (docs/specs/list-usability-2.md section 1 "Orders").</summary>
    private static Dictionary<string, Func<TRow, string?>> Codes<TRow>(Func<TRow, string> code) => new(StringComparer.Ordinal) { ["code"] = code };

    private static async Task<IReadOnlyList<TState>> StatesAsync<TState>(ReadScope scope, string category, CancellationToken cancellationToken) =>
        [.. (await scope.AllStatesWithinCapAsync(category, scope.CompanyPrefix, MaxRows, cancellationToken).ConfigureAwait(false)).Select(r => r.State).OfType<TState>()];

    /// <summary>The names of the company's accounts, each read once per request (a setup list names a few accounts many times).</summary>
    private sealed class AccountNames(ReadScope scope)
    {
        private readonly Dictionary<string, string?> _names = new(StringComparer.Ordinal);

        public async Task<string?> NameAsync(string? account, CancellationToken cancellationToken)
        {
            if (account is null || !FinanceCodes.IsValid(account))
            {
                return null;
            }

            if (!_names.TryGetValue(account, out var name))
            {
                name = (await scope.State.GetStateAsync(scope.Tenant, FinanceStreams.Account(scope.Company, account), cancellationToken).ConfigureAwait(false))?.State is AccountState a ? a.Name : null;
                _names[account] = name;
            }

            return name;
        }
    }
}
