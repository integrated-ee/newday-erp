using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Modules.Inventory;

// docs/specs/operations-web.md (#504): the inventory posting setup list, the cost version and standard cost lists and
// records with Activate all, Edit on item, location and posting setup, and the grid and thin form views of the Inventory
// section. Reads only: no command, event or posting.

/// <summary>One product group of the inventory posting setup list.</summary>
/// <param name="Id">The product group.</param>
/// <param name="ProductGroup">The product posting group.</param>
/// <param name="InventoryAccount">The inventory account.</param>
/// <param name="AdjustmentAccount">The adjustment account.</param>
/// <param name="PurchasePriceVarianceAccount">The purchase price variance account, or null.</param>
/// <param name="StandardRevaluationAccount">The standard revaluation account, or null.</param>
public sealed record InventoryPostingSetupListRow(
    [Hidden] string Id,
    [Label("en", "Product posting group"), Label("et", "Toote konteerimisgrupp"), Searchable, Sortable(SortOrder.Ascending)] string ProductGroup,
    [Label("en", "Inventory account"), Label("et", "Varude konto")] string InventoryAccount,
    [Label("en", "Adjustment account"), Label("et", "Korrektsioonikonto")] string AdjustmentAccount,
    [Label("en", "Purchase price variance"), Label("et", "Ostuhinna hälve")] string? PurchasePriceVarianceAccount,
    [Label("en", "Standard revaluation"), Label("et", "Standardkulu ümberhindlus")] string? StandardRevaluationAccount);

/// <summary>One cost version of the cost version list.</summary>
/// <param name="Id">The code.</param>
/// <param name="Code">The code.</param>
/// <param name="Description">The description.</param>
/// <param name="EffectiveDate">The effective date.</param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record CostVersionListRow(
    [Hidden] string Id,
    [Label("en", "Code"), Label("et", "Kood"), Searchable] string Code,
    [Label("en", "Description"), Label("et", "Kirjeldus"), Searchable] string Description,
    [Label("en", "Effective date"), Label("et", "Kehtivuse kuupäev"), Sortable(SortOrder.Descending)] DateOnly EffectiveDate);

/// <summary>The cost version record.</summary>
/// <param name="Code">The code.</param>
/// <param name="Description">The description.</param>
/// <param name="EffectiveDate">The effective date.</param>
[AgentVisible(TrustReasons.CompanyText)]
[Label("en", "Cost version"), Label("et", "Kuluversioon")]
public sealed record CostVersionView(
    [Label("en", "Code"), Label("et", "Kood")] string Code,
    [Label("en", "Description"), Label("et", "Kirjeldus")] string Description,
    [Label("en", "Effective date"), Label("et", "Kehtivuse kuupäev")] DateOnly EffectiveDate);

/// <summary>One item with a standard cost entry, in the standard cost list.</summary>
/// <param name="Id">The item no.</param>
/// <param name="ItemNo">The item no.</param>
/// <param name="Description">The item's description.</param>
/// <param name="CostingMethod">The item's costing method.</param>
/// <param name="ActiveVersion">The active cost version, or null.</param>
/// <param name="ActiveFrom">The date the active version took effect, or null.</param>
/// <param name="ActiveTotal">The active standard (the active entry's total), or null.</param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record StandardCostListRow(
    [Hidden] string Id,
    [Label("en", "Item"), Label("et", "Kaup"), Searchable, Sortable(SortOrder.Ascending)] string ItemNo,
    [Label("en", "Description"), Label("et", "Kirjeldus"), Searchable] string Description,
    [Label("en", "Costing method"), Label("et", "Kuluarvestuse meetod"), Filter, Option("average", "en", "Moving average"), Option("average", "et", "Libisev keskmine"), Option("fifo", "en", "FIFO"), Option("fifo", "et", "FIFO"), Option("standard", "en", "Standard"), Option("standard", "et", "Standardkulu"), Option("specific", "en", "Specific"), Option("specific", "et", "Individuaalne")] CostingMethod CostingMethod,
    [Label("en", "Cost version"), Label("et", "Kuluversioon"), Filter(Lookup = StandardCostReadNames.CostVersion)] string? ActiveVersion,
    [Label("en", "Active from"), Label("et", "Aktiivne alates")] DateOnly? ActiveFrom,
    [Label("en", "Active standard"), Label("et", "Aktiivne standard"), Scale(6)] decimal? ActiveTotal);

/// <summary>One item of a cost version (the cost version record's Items, and Activate all's rows).</summary>
/// <param name="Id">The item no.</param>
/// <param name="ItemNo">The item no.</param>
/// <param name="Description">The item's description.</param>
/// <param name="CostingMethod">The item's costing method.</param>
/// <param name="Source">Set by hand or rolled up.</param>
/// <param name="Total">The version's standard for the item.</param>
/// <param name="ActiveVersion">The item's active version; null for an item that is not standard.</param>
/// <param name="ActiveTotal">The item's active standard; null for an item that is not standard.</param>
/// <param name="QuantityOnHand">The quantity on hand over every location.</param>
/// <param name="Revaluation">What activating this version would post: round(Q × new) − V summed over the item's positions; null for an item that is not standard.</param>
/// <param name="Active">True when this version is the item's active one; null for an item that is not standard.</param>
/// <param name="VersionCode">The cost version (the required filter).</param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record StandardCostVersionItemRow(
    [Hidden] string Id,
    [Label("en", "Item"), Label("et", "Kaup"), Searchable, Sortable(SortOrder.Ascending)] string ItemNo,
    [Label("en", "Description"), Label("et", "Kirjeldus"), Searchable] string Description,
    [Label("en", "Costing method"), Label("et", "Kuluarvestuse meetod"), Filter, Option("average", "en", "Moving average"), Option("average", "et", "Libisev keskmine"), Option("fifo", "en", "FIFO"), Option("fifo", "et", "FIFO"), Option("standard", "en", "Standard"), Option("standard", "et", "Standardkulu"), Option("specific", "en", "Specific"), Option("specific", "et", "Individuaalne")] CostingMethod CostingMethod,
    [Label("en", "Source"), Label("et", "Allikas"), Option("set", "en", "Set"), Option("set", "et", "Määratud"), Option("roll-up", "en", "Roll-up"), Option("roll-up", "et", "Arvutatud")] StandardCostSource Source,
    [Label("en", "New standard"), Label("et", "Uus standard"), Scale(6)] decimal Total,
    [Label("en", "Active version"), Label("et", "Aktiivne versioon")] string? ActiveVersion,
    [Label("en", "Active standard"), Label("et", "Aktiivne standard"), Scale(6)] decimal? ActiveTotal,
    [Label("en", "On hand"), Label("et", "Laos"), Scale(6)] decimal QuantityOnHand,
    [Label("en", "Revaluation"), Label("et", "Ümberhindlus"), Money] decimal? Revaluation,
    [Label("en", "Active"), Label("et", "Aktiivne"), Filter] bool? Active,
    [Hidden, Filter] string VersionCode)
{
    /// <summary>The item's active standard (manufacturing MF180's name for <see cref="ActiveTotal"/>).</summary>
    [Hidden]
    public decimal? CurrentStandard => ActiveTotal;

    /// <summary>The version's standard (manufacturing MF180's name for <see cref="Total"/>).</summary>
    [Hidden]
    public decimal NewStandard => Total;

    /// <summary>Per location of a standard item, the quantity and the revaluation activating the version would post (MF180).</summary>
    [Hidden]
    public IReadOnlyList<StandardRevaluationPreview> Locations { get; init; } = [];
}

/// <summary>A component of a standard cost entry's cost sheet.</summary>
/// <param name="ItemNo">The component.</param>
/// <param name="QuantityPer">The quantity per unit.</param>
/// <param name="UnitCost">The component's standard.</param>
public sealed record StandardCostComponentView(
    [Label("en", "Component"), Label("et", "Komponent")] string ItemNo,
    [Label("en", "Quantity per"), Label("et", "Kogus ühiku kohta"), Scale(6)] decimal QuantityPer,
    [Label("en", "Unit cost"), Label("et", "Ühiku omahind"), Scale(6)] decimal UnitCost);

/// <summary>An operation of a standard cost entry's cost sheet.</summary>
/// <param name="OperationNo">The operation.</param>
/// <param name="WorkCenterCode">The work center.</param>
/// <param name="Hours">The hours per unit.</param>
/// <param name="CrewSize">The crew size.</param>
/// <param name="LabourRate">The labour rate.</param>
/// <param name="MachineRate">The machine rate.</param>
/// <param name="OverheadRate">The overhead rate.</param>
/// <param name="SubcontractPrice">The subcontract price, or null.</param>
public sealed record StandardCostOperationView(
    [Label("en", "Operation"), Label("et", "Operatsioon")] int OperationNo,
    [Label("en", "Work center"), Label("et", "Töökeskus")] string WorkCenterCode,
    [Label("en", "Hours"), Label("et", "Tunnid"), Scale(6)] decimal Hours,
    [Label("en", "Crew size"), Label("et", "Meeskond"), Scale(6)] decimal CrewSize,
    [Label("en", "Labour rate"), Label("et", "Tööjõu tunnihind"), Scale(6)] decimal LabourRate,
    [Label("en", "Machine rate"), Label("et", "Masinatöö tunnihind"), Scale(6)] decimal MachineRate,
    [Label("en", "Overhead rate"), Label("et", "Üldkulu määr"), Scale(6)] decimal OverheadRate,
    [Label("en", "Subcontract price"), Label("et", "Allhanke hind"), Scale(6)] decimal? SubcontractPrice);

/// <summary>One cost version's entry of the standard cost record.</summary>
/// <param name="Version">The cost version.</param>
/// <param name="Source">Set by hand or rolled up.</param>
/// <param name="Material">Material, single-level.</param>
/// <param name="MaterialOverhead">Material overhead, single-level.</param>
/// <param name="Labour">Labour, single-level.</param>
/// <param name="Machine">Machine, single-level.</param>
/// <param name="ManufacturingOverhead">Manufacturing overhead, single-level.</param>
/// <param name="Subcontracting">Subcontracting, single-level.</param>
/// <param name="RolledUpMaterial">Material, rolled up.</param>
/// <param name="RolledUpMaterialOverhead">Material overhead, rolled up.</param>
/// <param name="RolledUpLabour">Labour, rolled up.</param>
/// <param name="RolledUpMachine">Machine, rolled up.</param>
/// <param name="RolledUpManufacturingOverhead">Manufacturing overhead, rolled up.</param>
/// <param name="RolledUpSubcontracting">Subcontracting, rolled up.</param>
/// <param name="Total">The standard.</param>
/// <param name="Active">True when this is the item's active version.</param>
/// <param name="Components">The cost sheet's components (a roll-up), else empty.</param>
/// <param name="Operations">The cost sheet's operations (a roll-up), else empty.</param>
public sealed record StandardCostEntryView(
    [Label("en", "Cost version"), Label("et", "Kuluversioon")] string Version,
    [Label("en", "Source"), Label("et", "Allikas"), Option("set", "en", "Set"), Option("set", "et", "Määratud"), Option("roll-up", "en", "Roll-up"), Option("roll-up", "et", "Arvutatud")] StandardCostSource Source,
    [Label("en", "Material"), Label("et", "Materjal"), Scale(6)] decimal Material,
    [Label("en", "Material overhead"), Label("et", "Materjali üldkulu"), Scale(6)] decimal MaterialOverhead,
    [Label("en", "Labour"), Label("et", "Tööjõud"), Scale(6)] decimal Labour,
    [Label("en", "Machine"), Label("et", "Masinatöö"), Scale(6)] decimal Machine,
    [Label("en", "Manufacturing overhead"), Label("et", "Tootmise üldkulu"), Scale(6)] decimal ManufacturingOverhead,
    [Label("en", "Subcontracting"), Label("et", "Allhange"), Scale(6)] decimal Subcontracting,
    [Label("en", "Material, rolled up"), Label("et", "Materjal, kokku"), Scale(6)] decimal RolledUpMaterial,
    [Label("en", "Material overhead, rolled up"), Label("et", "Materjali üldkulu, kokku"), Scale(6)] decimal RolledUpMaterialOverhead,
    [Label("en", "Labour, rolled up"), Label("et", "Tööjõud, kokku"), Scale(6)] decimal RolledUpLabour,
    [Label("en", "Machine, rolled up"), Label("et", "Masinatöö, kokku"), Scale(6)] decimal RolledUpMachine,
    [Label("en", "Manufacturing overhead, rolled up"), Label("et", "Tootmise üldkulu, kokku"), Scale(6)] decimal RolledUpManufacturingOverhead,
    [Label("en", "Subcontracting, rolled up"), Label("et", "Allhange, kokku"), Scale(6)] decimal RolledUpSubcontracting,
    [Label("en", "Standard"), Label("et", "Standard"), Scale(6)] decimal Total,
    [Label("en", "Active"), Label("et", "Aktiivne")] bool Active,
    [Label("en", "Components"), Label("et", "Komponendid")] IReadOnlyList<StandardCostComponentView> Components,
    [Label("en", "Operations"), Label("et", "Operatsioonid")] IReadOnlyList<StandardCostOperationView> Operations);

/// <summary>The standard cost record of an item (id = item no.).</summary>
/// <param name="ItemNo">The item no.</param>
/// <param name="ActiveVersion">The active cost version, or null.</param>
/// <param name="ActiveFrom">The date the active version took effect, or null.</param>
/// <param name="Entries">The entries, one per cost version.</param>
[Label("en", "Standard cost"), Label("et", "Standardkulu")]
public sealed record StandardCostView(
    [Label("en", "Item"), Label("et", "Kaup")] string ItemNo,
    [Label("en", "Active version"), Label("et", "Aktiivne versioon")] string? ActiveVersion,
    [Label("en", "Active from"), Label("et", "Aktiivne alates")] DateOnly? ActiveFrom,
    [Label("en", "Entries"), Label("et", "Kirjed")] IReadOnlyList<StandardCostEntryView> Entries);

/// <summary>The read names of the standard cost and posting setup lists (operations-web.md).</summary>
public static class InventoryListNames
{
    /// <summary>The inventory posting setups by product group; rows <see cref="InventoryPostingSetupListRow"/>.</summary>
    public const string PostingSetupList = "inventory-posting-setup.list";

    /// <summary>The cost versions, newest effective date first; rows <see cref="CostVersionListRow"/>.</summary>
    public const string CostVersionList = "cost-version.list";

    /// <summary>The standard cost record of an item.</summary>
    public const string StandardCost = "standard-cost";

    /// <summary>The items with a standard cost entry; rows <see cref="StandardCostListRow"/>.</summary>
    public const string StandardCostList = "standard-cost.list";

    /// <summary>The items of a cost version (filter <c>versionCode</c>, required); rows <see cref="StandardCostVersionItemRow"/>.</summary>
    public const string VersionItems = "standard-cost.version-items";
}

/// <summary>The operations-web part of the inventory read surface.</summary>
internal static partial class InventoryReads
{
    private const string PostingSetupIndex = "inventory.posting-setup-list";
    private const string CostVersionIndex = "inventory.cost-version-list";
    private const string StandardCostIndex = "inventory.standard-cost-list";

    private static Dictionary<string, string> Map(params (string Key, string Value)[] pairs) =>
        pairs.ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);

    /// <summary>Registers the operations-web reads, records, actions and views (operations-web.md).</summary>
    internal static IModuleBuilder RegisterOperations(IModuleBuilder builder)
    {
        builder
            .ListIndex<InventoryPostingSetupState>(PostingSetupIndex, InventoryStreams.PostingSetupCategory, (s, p) => [new(ListKeys.Company(s), p.ProductGroup)])
            .ListIndex<CostVersionState>(CostVersionIndex, StandardCostStreams.CostVersionCategory, (s, v) => [new(ListKeys.Company(s), ListKeys.Join(ListKeys.DateDescending(v.EffectiveDate), v.Code))])
            .ListIndex<StandardCostState>(StandardCostIndex, StandardCostStreams.StandardCostCategory, StandardCostEntries)
            .Query(QueryDefinition.For<InventoryPostingSetupListRow>(InventoryListNames.PostingSetupList, InventoryReadNames.PostingSetup, PostingSetupListAsync))
            .Query(QueryDefinition.For<CostVersionListRow>(InventoryListNames.CostVersionList, StandardCostReadNames.CostVersion, CostVersionListAsync))
            .Query(QueryDefinition.For<StandardCostListRow>(InventoryListNames.StandardCostList, InventoryListNames.StandardCost, StandardCostListAsync))
            .Query(QueryDefinition.For<StandardCostVersionItemRow>(InventoryListNames.VersionItems, InventoryListNames.StandardCost, VersionItemsAsync))
            .RecordRead(RecordReadDefinition.For<CostVersionView>(StandardCostReadNames.CostVersion, StandardCostStreams.CostVersionCategory, ReadCostVersionAsync) with
            {
                TitleField = "description",
                NumberField = "code",
                Related = [new RelatedList("items", InventoryListNames.VersionItems, "versionCode", Labels("Items", "Kaubad"))],
                Actions =
                [
                    new RecordAction(
                        InventoryRules.Name<ActivateStandardCost>(),
                        new Dictionary<string, string>(StringComparer.Ordinal),
                        Labels("Activate all", "Aktiveeri kõik"),
                        Each: new RecordActionEach(
                            InventoryListNames.VersionItems,
                            Map(("versionCode", "$self"), ("costingMethod", "standard"), ("active", "false")),
                            Map(("itemNo", "$row.itemNo"), ("versionCode", "$self")),
                            ["postingDate"])),
                ],
            })
            .RecordRead(RecordReadDefinition.For<StandardCostView>(InventoryListNames.StandardCost, StandardCostStreams.StandardCostCategory, ReadStandardCostAsync) with
            {
                TitleField = "itemNo",
                Actions =
                [
                    new RecordAction(InventoryRules.Name<SetStandardCost>(), Map(("itemNo", "$self")), Labels("Set standard cost", "Määra standardkulu")),
                    new RecordAction(InventoryRules.Name<ActivateStandardCost>(), Map(("itemNo", "$self"), ("postingDate", "$today")), Labels("Activate", "Aktiveeri")),
                ],
            })
            .ExtendRecord(
                InventoryReadNames.Item,
                actions:
                [
                    new RecordAction(
                        InventoryRules.Name<UpdateItem>(),
                        Map(("no", "$self"), ("description", "description"), ("unit", "unit"), ("productGroup", "productGroup"), ("tracking", "tracking"), ("costingMethod", "costingMethod"), ("blocked", "blocked"), ("lotAttributes", "lotAttributes")),
                        Labels("Edit", "Muuda")),
                ])
            .ExtendRecord(
                InventoryReadNames.Location,
                actions: [new RecordAction(InventoryRules.Name<UpdateLocation>(), Map(("code", "$self"), ("name", "name"), ("blocked", "blocked")), Labels("Edit", "Muuda"))])
            .ExtendRecord(
                InventoryReadNames.PostingSetup,
                actions:
                [
                    new RecordAction(
                        InventoryRules.Name<SetInventoryPostingSetup>(),
                        Map(("productGroup", "$self"), ("inventoryAccount", "inventoryAccount"), ("adjustmentAccount", "adjustmentAccount"), ("purchasePriceVarianceAccount", "purchasePriceVarianceAccount"), ("standardRevaluationAccount", "standardRevaluationAccount")),
                        Labels("Edit", "Muuda")),
                ]);
        foreach (var view in InventoryViews.All)
        {
            builder.View(view);
        }

        return builder;
    }

    private static IReadOnlyList<ListIndexEntry> StandardCostEntries(StreamId stream, StandardCostState s)
    {
        if (s.Entries.Count == 0)
        {
            return [];
        }

        var company = ListKeys.Company(stream);
        var entries = new List<ListIndexEntry> { new(company, s.ItemNo) };
        if (s.ActiveVersion is { } active)
        {
            entries.Add(new(ListKeys.Filter(company, "active-version", active), s.ItemNo));
        }

        entries.AddRange(s.Entries.Select(e => e.VersionCode).Distinct(StringComparer.Ordinal).Select(v => new ListIndexEntry(ListKeys.Filter(company, "version", v), s.ItemNo)));
        return entries;
    }

    private static async Task<QueryPage> PostingSetupListAsync(ReadScope scope, QueryRequest request, CancellationToken ct)
    {
        var scan = new ListIndexScan(ListKeys.Company(scope.Company), request.Sort?.Descending ?? false)
        {
            Keep = ListKeys.SearchText(request.Search).Length > 0 ? r => r.State is InventoryPostingSetupState s && ListKeys.SearchMatches(request.Search, s.ProductGroup) : null,
        };
        return (await scope.PageAsync(request, PostingSetupIndex, scan, ct).ConfigureAwait(false)).ToQueryPage(r =>
        {
            var s = (InventoryPostingSetupState)r.State;
            return new InventoryPostingSetupListRow(s.ProductGroup, s.ProductGroup, s.InventoryAccount, s.AdjustmentAccount, s.PurchasePriceVarianceAccount, s.StandardRevaluationAccount);
        });
    }

    /// <summary>Newest effective date first, then code; the ascending sort is the exact reverse.</summary>
    private static async Task<QueryPage> CostVersionListAsync(ReadScope scope, QueryRequest request, CancellationToken ct)
    {
        var scan = new ListIndexScan(ListKeys.Company(scope.Company), request.Sort is { Descending: false })
        {
            Keep = ListKeys.SearchText(request.Search).Length > 0 ? r => r.State is CostVersionState v && ListKeys.SearchMatches(request.Search, v.Code, v.Description) : null,
        };
        return (await scope.PageAsync(request, CostVersionIndex, scan, ct).ConfigureAwait(false)).ToQueryPage(r =>
        {
            var v = (CostVersionState)r.State;
            return new CostVersionListRow(v.Code, v.Code, v.Description, v.EffectiveDate);
        });
    }

    private static async Task<QueryPage> StandardCostListAsync(ReadScope scope, QueryRequest request, CancellationToken ct)
    {
        var company = ListKeys.Company(scope.Company);
        var version = request.Filters.GetValueOrDefault("activeVersion");
        var method = request.Filters.GetValueOrDefault("costingMethod");
        var searching = ListKeys.SearchText(request.Search).Length > 0;
        var items = new Dictionary<string, ItemState?>(StringComparer.Ordinal);
        var scan = new ListIndexScan(version is null ? company : ListKeys.Filter(company, "active-version", version), request.Sort?.Descending ?? false)
        {
            KeepAsync = searching || method is not null
                ? async (r, token) =>
                {
                    if (r.State is not StandardCostState s)
                    {
                        return false;
                    }

                    var item = await ItemOfAsync(scope, items, s.ItemNo, token).ConfigureAwait(false);
                    return (method is null || (item is not null && InventoryRules.Wire(item.CostingMethod) == method))
                        && (!searching || ListKeys.SearchMatches(request.Search, s.ItemNo, item?.Description));
                }
                : null,
        };
        var page = await scope.PageAsync(request, StandardCostIndex, scan, ct).ConfigureAwait(false);
        foreach (var no in page.Rows.Select(r => ((StandardCostState)r.State).ItemNo))
        {
            await ItemOfAsync(scope, items, no, ct).ConfigureAwait(false);
        }

        return page.ToQueryPage(r =>
        {
            var s = (StandardCostState)r.State;
            var item = items.GetValueOrDefault(s.ItemNo);
            var active = s.Entries.FirstOrDefault(e => e.VersionCode == s.ActiveVersion);
            return new StandardCostListRow(s.ItemNo, s.ItemNo, item?.Description ?? s.ItemNo, item?.CostingMethod ?? CostingMethod.Average, s.ActiveVersion, s.ActiveFrom, active?.Elements.Total);
        });
    }

    /// <summary>
    /// The items of one cost version in item order (operations-web.md): the description and costing method from the item,
    /// the on-hand quantity and the revaluation activation would post from the item's stock positions.
    /// </summary>
    private static async Task<QueryPage> VersionItemsAsync(ReadScope scope, QueryRequest request, CancellationToken ct)
    {
        if (request.Filters.GetValueOrDefault("versionCode") is not { Length: > 0 } version)
        {
            throw new QueryRefusedException(new TypedError(
                "query.invalid-filter",
                "The items of a cost version need the filter versionCode.",
                "versionCode",
                "query-filter-required"));
        }

        var company = ListKeys.Company(scope.Company);
        var method = request.Filters.GetValueOrDefault("costingMethod");
        var activeFilter = request.Filters.GetValueOrDefault("active");
        var searching = ListKeys.SearchText(request.Search).Length > 0;
        var items = new Dictionary<string, ItemState?>(StringComparer.Ordinal);
        var scan = new ListIndexScan(ListKeys.Filter(company, "version", version), request.Sort?.Descending ?? false)
        {
            KeepAsync = searching || method is not null || activeFilter is not null
                ? async (r, token) =>
                {
                    if (r.State is not StandardCostState s)
                    {
                        return false;
                    }

                    var item = await ItemOfAsync(scope, items, s.ItemNo, token).ConfigureAwait(false);
                    var standard = item?.CostingMethod == CostingMethod.Standard;
                    bool? active = standard ? s.ActiveVersion == version : null;
                    return (method is null || (item is not null && InventoryRules.Wire(item.CostingMethod) == method))
                        && (activeFilter is null || (active is { } a && ListPaging.FilterText(a) == activeFilter))
                        && (!searching || ListKeys.SearchMatches(request.Search, s.ItemNo, item?.Description));
                }
                : null,
        };
        var page = await scope.PageAsync(request, StandardCostIndex, scan, ct).ConfigureAwait(false);
        var decimals = (await RowAsync(scope, FinanceStreams.Company(scope.Company), ct).ConfigureAwait(false))?.State is CompanyState c ? c.BaseCurrencyDecimals : 2;
        var rows = new List<object>(page.Rows.Count);
        foreach (var r in page.Rows)
        {
            var s = (StandardCostState)r.State;
            var item = await ItemOfAsync(scope, items, s.ItemNo, ct).ConfigureAwait(false);
            var entry = s.Entries.First(e => e.VersionCode == version);
            var standard = item?.CostingMethod == CostingMethod.Standard;
            var positions = await PositionsOfAsync(scope, company, s.ItemNo, ct).ConfigureAwait(false);
            var quantity = positions.Sum(p => p.Quantity);
            decimal? revaluation = standard
                ? positions.Sum(p => decimal.Round(p.Quantity * entry.Elements.Total, decimals, MidpointRounding.AwayFromZero) - p.Value)
                : null;
            var activeEntry = standard ? s.Entries.FirstOrDefault(e => e.VersionCode == s.ActiveVersion) : null;
            rows.Add(new StandardCostVersionItemRow(
                s.ItemNo,
                s.ItemNo,
                item?.Description ?? s.ItemNo,
                item?.CostingMethod ?? CostingMethod.Average,
                entry.Source,
                entry.Elements.Total,
                standard ? s.ActiveVersion : null,
                activeEntry?.Elements.Total,
                quantity,
                revaluation,
                standard ? s.ActiveVersion == version : null,
                version)
            {
                Locations = standard
                    ? [.. positions.OrderBy(p => p.LocationCode, StringComparer.Ordinal).Select(p => new StandardRevaluationPreview(
                        p.LocationCode, p.Quantity, decimal.Round(p.Quantity * entry.Elements.Total, decimals, MidpointRounding.AwayFromZero) - p.Value))]
                    : [],
            });
        }

        return new QueryPage([.. rows], page.Next);
    }

    /// <summary>Every stock position of an item (the position index's item partition).</summary>
    private static async Task<IReadOnlyList<StockState>> PositionsOfAsync(ReadScope scope, string company, string item, CancellationToken ct)
    {
        var positions = new List<StockState>();
        ListIndexCursor? after = null;
        while (true)
        {
            var page = await scope.State.ListIndexAsync(scope.Tenant, new ListIndexRead(PositionIndex, ItemPartition(company, item), ListIndexReads.ScanBatch) { After = after }, ct).ConfigureAwait(false);
            positions.AddRange(page.Select(p => p.Row.State).OfType<StockState>());
            if (page.Count < ListIndexReads.ScanBatch)
            {
                return positions;
            }

            after = page[^1].Cursor;
        }
    }

    private static async Task<RecordSnapshot?> ReadCostVersionAsync(ReadScope scope, string id, CancellationToken ct)
    {
        if (Id(id) is not { } code || await RowAsync(scope, StandardCostStreams.CostVersion(scope.Company, code), ct).ConfigureAwait(false) is not { State: CostVersionState v } row)
        {
            return null;
        }

        return new RecordSnapshot(row.Stream, row.Version, new CostVersionView(v.Code, v.Description, v.EffectiveDate));
    }

    private static async Task<RecordSnapshot?> ReadStandardCostAsync(ReadScope scope, string id, CancellationToken ct)
    {
        if (Id(id) is not { } no || await RowAsync(scope, StandardCostStreams.StandardCost(scope.Company, no), ct).ConfigureAwait(false) is not { State: StandardCostState s } row || s.Entries.Count == 0)
        {
            return null;
        }

        return new RecordSnapshot(row.Stream, row.Version, new StandardCostView(
            s.ItemNo,
            s.ActiveVersion,
            s.ActiveFrom,
            [.. s.Entries.Select(e => new StandardCostEntryView(
                e.VersionCode,
                e.Source,
                e.Elements.Material,
                e.Elements.MaterialOverhead,
                e.Elements.Labour,
                e.Elements.Machine,
                e.Elements.ManufacturingOverhead,
                e.Elements.Subcontracting,
                e.RolledUp.Material,
                e.RolledUp.MaterialOverhead,
                e.RolledUp.Labour,
                e.RolledUp.Machine,
                e.RolledUp.ManufacturingOverhead,
                e.RolledUp.Subcontracting,
                e.Elements.Total,
                e.VersionCode == s.ActiveVersion,
                [.. (e.Sheet?.Components ?? []).Select(c => new StandardCostComponentView(c.ItemNo, c.QuantityPer, c.UnitCost))],
                [.. (e.Sheet?.Operations ?? []).Select(o => new StandardCostOperationView(o.OperationNo, o.WorkCenterCode, o.Hours, o.CrewSize, o.LabourRate, o.MachineRate, o.OverheadRate, o.SubcontractPrice))]))]));
    }
}
