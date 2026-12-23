using System.Text.Json.Nodes;
using NewDay.Kernel;
using NewDay.Modules.Finance;
using NewDay.Modules.Inventory;
using NewDay.Modules.Purchasing;

namespace NewDay.Modules.Manufacturing;

// docs/specs/operations-web.md (#504) section 5: the BOM, routing, work center and overhead rule lists, the work center and
// overhead rule records, Certify and Close version on BOMs and routings, the version lookups, Roll up on the cost version
// record, and the views of the Manufacturing section. Reads only: no command, event or posting.

/// <summary>One item with a BOM (or a routing) of the BOM and routing lists.</summary>
/// <param name="Id">The item no.</param>
/// <param name="ItemNo">The item.</param>
/// <param name="Description">The item's description.</param>
/// <param name="CurrentVersion">The certified, not closed version with the greatest valid-from on or before today, or null.</param>
/// <param name="CurrentValidFrom">The current version's valid-from, or null.</param>
/// <param name="Versions">The number of versions.</param>
/// <param name="HasDraft">True while a version is a draft.</param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record ManufacturingVersionListRow(
    [Hidden] string Id,
    [Label("en", "Item"), Label("et", "Kaup"), Searchable, Sortable(SortOrder.Ascending)] string ItemNo,
    [Label("en", "Description"), Label("et", "Kirjeldus"), Searchable] string Description,
    [Label("en", "Current version"), Label("et", "Kehtiv versioon")] string? CurrentVersion,
    [Label("en", "Valid from"), Label("et", "Kehtib alates")] DateOnly? CurrentValidFrom,
    [Label("en", "Versions"), Label("et", "Versioone")] int Versions,
    [Label("en", "Has draft"), Label("et", "Mustand olemas"), Filter] bool HasDraft);

/// <summary>One work center of the work center list, with the rates valid today (else its earliest).</summary>
/// <param name="Id">The code.</param>
/// <param name="Code">The code.</param>
/// <param name="Name">The name.</param>
/// <param name="Kind">Internal or subcontract.</param>
/// <param name="VendorName">The subcontractor's name, or null.</param>
/// <param name="LabourRate">The labour rate valid today, else the earliest; null without rates.</param>
/// <param name="MachineRate">The machine rate valid today, else the earliest; null without rates.</param>
/// <param name="Blocked">True when blocked.</param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record WorkCenterListRow(
    [Hidden] string Id,
    [Label("en", "Code"), Label("et", "Kood"), Searchable, Sortable(SortOrder.Ascending)] string Code,
    [Label("en", "Name"), Label("et", "Nimetus"), Searchable] string Name,
    [Label("en", "Kind"), Label("et", "Liik"), Filter, Option("internal", "en", "Internal"), Option("internal", "et", "Sisemine"), Option("subcontract", "en", "Subcontract"), Option("subcontract", "et", "Allhange")] WorkCenterKind Kind,
    [Label("en", "Subcontractor"), Label("et", "Alltöövõtja")] string? VendorName,
    [Label("en", "Labour rate"), Label("et", "Tööjõu tunnihind"), Scale(6)] decimal? LabourRate,
    [Label("en", "Machine rate"), Label("et", "Masinatöö tunnihind"), Scale(6)] decimal? MachineRate,
    [Label("en", "Blocked"), Label("et", "Blokeeritud"), Filter] bool Blocked);

/// <summary>One overhead rule of the overhead rule list, as its version valid today (else its earliest).</summary>
/// <param name="Id">The code.</param>
/// <param name="Code">The code.</param>
/// <param name="Basis">The basis.</param>
/// <param name="Rate">The rate.</param>
/// <param name="WorkCenterCode">The work center, or null.</param>
/// <param name="ScopeItemNo">The item the rule is scoped to, or null.</param>
/// <param name="ScopeProductGroup">The product posting group the rule is scoped to, or null.</param>
/// <param name="AbsorptionAccount">The absorption account.</param>
/// <param name="ValidFrom">The version's valid-from.</param>
public sealed record OverheadRuleListRow(
    [Hidden] string Id,
    [Label("en", "Code"), Label("et", "Kood"), Searchable, Sortable(SortOrder.Ascending)] string Code,
    [Label("en", "Basis"), Label("et", "Alus"), Filter, Option("work-center-hour", "en", "Work center hour"), Option("work-center-hour", "et", "Töökeskuse tund"), Option("material-percent", "en", "Material %"), Option("material-percent", "et", "Materjali %"), Option("per-unit", "en", "Per unit"), Option("per-unit", "et", "Ühiku kohta")] OverheadBasis Basis,
    [Label("en", "Rate"), Label("et", "Määr"), Scale(6)] decimal Rate,
    [Label("en", "Work center"), Label("et", "Töökeskus")] string? WorkCenterCode,
    [Label("en", "Item"), Label("et", "Kaup")] string? ScopeItemNo,
    [Label("en", "Product posting group"), Label("et", "Toote konteerimisgrupp")] string? ScopeProductGroup,
    [Label("en", "Absorption account"), Label("et", "Kapitaliseerimise konto")] string AbsorptionAccount,
    [Label("en", "Valid from"), Label("et", "Kehtib alates")] DateOnly ValidFrom);

/// <summary>The work center record (id = code).</summary>
/// <param name="Code">The code.</param>
/// <param name="Name">The name.</param>
/// <param name="Kind">Internal or subcontract.</param>
/// <param name="Vendor">The subcontractor, or null.</param>
/// <param name="Blocked">True when blocked.</param>
/// <param name="Rates">The rate versions (members named as <c>work-center.update</c>'s rates).</param>
/// <param name="Dimensions">The default dimensions.</param>
[AgentVisible(TrustReasons.CompanyText)]
[Label("en", "Work center"), Label("et", "Töökeskus")]
public sealed record WorkCenterView(
    [Label("en", "Code"), Label("et", "Kood")] string Code,
    [Label("en", "Name"), Label("et", "Nimetus")] string Name,
    [Label("en", "Kind"), Label("et", "Liik"), Option("internal", "en", "Internal"), Option("internal", "et", "Sisemine"), Option("subcontract", "en", "Subcontract"), Option("subcontract", "et", "Allhange")] WorkCenterKind Kind,
    [Label("en", "Subcontractor"), Label("et", "Alltöövõtja"), Reference(PurchaseReadNames.Vendor)] Guid? Vendor,
    [Label("en", "Blocked"), Label("et", "Blokeeritud")] bool Blocked,
    [Label("en", "Rates"), Label("et", "Määrad")] IReadOnlyList<WorkCenterRate> Rates,
    [Label("en", "Dimensions"), Label("et", "Dimensioonid")] IReadOnlyList<DimensionValueRef> Dimensions);

/// <summary>A version of an overhead rule.</summary>
/// <param name="ValidFrom">The valid-from.</param>
/// <param name="Basis">The basis.</param>
/// <param name="Rate">The rate.</param>
/// <param name="WorkCenterCode">The work center, or null.</param>
/// <param name="ScopeItemNo">The item scope, or null.</param>
/// <param name="ScopeProductGroup">The product posting group scope, or null.</param>
/// <param name="AbsorptionAccount">The absorption account.</param>
public sealed record OverheadRuleVersionView(
    [Label("en", "Valid from"), Label("et", "Kehtib alates")] DateOnly ValidFrom,
    [Label("en", "Basis"), Label("et", "Alus"), Option("work-center-hour", "en", "Work center hour"), Option("work-center-hour", "et", "Töökeskuse tund"), Option("material-percent", "en", "Material %"), Option("material-percent", "et", "Materjali %"), Option("per-unit", "en", "Per unit"), Option("per-unit", "et", "Ühiku kohta")] OverheadBasis Basis,
    [Label("en", "Rate"), Label("et", "Määr"), Scale(6)] decimal Rate,
    [Label("en", "Work center"), Label("et", "Töökeskus")] string? WorkCenterCode,
    [Label("en", "Item"), Label("et", "Kaup")] string? ScopeItemNo,
    [Label("en", "Product posting group"), Label("et", "Toote konteerimisgrupp")] string? ScopeProductGroup,
    [Label("en", "Absorption account"), Label("et", "Kapitaliseerimise konto")] string AbsorptionAccount);

/// <summary>The overhead rule record (id = code).</summary>
/// <param name="Code">The code.</param>
/// <param name="Versions">The versions, oldest first.</param>
/// <param name="Fixed">"true" when the version valid today, else the earliest, is fixed (offers Settle fixed overhead).</param>
[Label("en", "Overhead rule"), Label("et", "Üldkulu reegel")]
public sealed record OverheadRuleView(
    [Label("en", "Code"), Label("et", "Kood")] string Code,
    [Label("en", "Versions"), Label("et", "Versioonid")] IReadOnlyList<OverheadRuleVersionView> Versions,
    [Hidden] string Fixed = "false");

/// <summary>The names of the operations-web reads of Manufacturing.</summary>
public static class ManufacturingListNames
{
    /// <summary>The items with a BOM; rows <see cref="ManufacturingVersionListRow"/>.</summary>
    public const string BomList = "bom.list";

    /// <summary>The items with a routing; rows <see cref="ManufacturingVersionListRow"/>.</summary>
    public const string RoutingList = "routing.list";

    /// <summary>The work centers; rows <see cref="WorkCenterListRow"/>.</summary>
    public const string WorkCenterList = "work-center.list";

    /// <summary>The overhead rule record.</summary>
    public const string OverheadRule = "overhead-rule";

    /// <summary>The overhead rules; rows <see cref="OverheadRuleListRow"/>.</summary>
    public const string OverheadRuleList = "overhead-rule.list";

    /// <summary>The versions of an item's BOM (filters <c>itemNo</c>, <c>status</c>).</summary>
    public const string BomVersion = "bom-version";

    /// <summary>The versions of an item's routing (filters <c>itemNo</c>, <c>status</c>).</summary>
    public const string RoutingVersion = "routing-version";
}

/// <summary>The operations-web part of the Manufacturing read surface.</summary>
internal static class ManufacturingListReads
{
    private const string BomIndex = "manufacturing.bom-list";
    private const string RoutingIndex = "manufacturing.routing-list";
    private const string WorkCenterIndex = "manufacturing.work-center-list";
    private const string OverheadRuleIndex = "manufacturing.overhead-rule-list";
    private const string OverheadRuleLookupIndex = "manufacturing.overhead-rule-lookup";

    /// <summary>Version 2 (list-usability-2 section 7, #327): word keys folded (marks off), so a search without accents is a prefix read.</summary>
    private const int OverheadRuleLookupVersion = 2;

    /// <summary>Language-neutral rate detail for an overhead rule option (#535).</summary>
    private static string RateDetail(OverheadRuleVersion v)
    {
        var rate = (v.Rate / 1.000000000000000000000000000000000m).ToString(System.Globalization.CultureInfo.InvariantCulture);
        return v.Basis switch
        {
            OverheadBasis.WorkCenterHour => $"{rate} / h",
            OverheadBasis.MaterialPercent => $"{rate} %",
            _ => rate,
        };
    }

    /// <summary>A rule's lookup option: code · code · language-neutral rate of its version valid on <paramref name="today"/>.</summary>
    private static LookupOption RuleOption(OverheadRuleState rule, DateOnly today) =>
        new(rule.Code, rule.Code, Today(rule, today) is { } v ? RateDetail(v) : null);

    internal static Dictionary<string, string> Labels(string en, string et) => new(StringComparer.Ordinal) { ["en"] = en, ["et"] = et };

    private static Dictionary<string, string> Map(params (string Key, string Value)[] pairs) =>
        pairs.ToDictionary(p => p.Key, p => p.Value, StringComparer.Ordinal);

    /// <summary>Certify while a draft exists and Close version while a certified version exists (the version is picked in the form).</summary>
    internal static RecordAction[] VersionActions<TCertify, TClose>()
        where TCertify : Command
        where TClose : Command =>
    [
        new RecordAction(ManufacturingRules.Name<TCertify>(), Map(("itemNo", "$self")), Labels("Certify", "Kinnita"), WhenField: "hasDraft", WhenEquals: "true"),
        new RecordAction(ManufacturingRules.Name<TClose>(), Map(("itemNo", "$self")), Labels("Close version", "Sulge versioon"), WhenField: "hasCertified", WhenEquals: "true"),
    ];

    internal static void Register(IModuleBuilder builder)
    {
        builder
            .ListIndex<BomState>(BomIndex, ManufacturingStreams.BomCategory, (s, b) => [new(ListKeys.Company(s), ListKeys.Join(b.ItemNo, b.Alternative))])
            .ListIndex<RoutingState>(RoutingIndex, ManufacturingStreams.RoutingCategory, (s, r) => [new(ListKeys.Company(s), r.ItemNo)])
            .ListIndex<WorkCenterState>(WorkCenterIndex, ManufacturingStreams.WorkCenterCategory, (s, w) => [new(ListKeys.Company(s), w.Code)])
            .ListIndex<OverheadRuleState>(OverheadRuleIndex, ManufacturingStreams.OverheadRuleCategory, (s, o) => [new(ListKeys.Company(s), o.Code)])
            .ListIndex<OverheadRuleState>(OverheadRuleLookupIndex, OverheadRuleLookupVersion, ManufacturingStreams.OverheadRuleCategory, (s, o) => o.Versions.Count == 0 ? [] : ListKeys.Lookup(ListKeys.Company(s), o.Code, RuleOption(o, DateOnly.MaxValue)))
            .Lookup(new LookupDefinition(
                ManufacturingListNames.OverheadRule,
                (scope, text, limit, ct) => scope.LookupAsync(OverheadRuleLookupIndex, text, limit, r => RuleOption((OverheadRuleState)r.State, scope.Today), r => ((OverheadRuleState)r.State).Code, ct)))
            .Query(QueryDefinition.For<ManufacturingVersionListRow>(ManufacturingListNames.BomList, ManufacturingReadNames.Bom, BomListAsync))
            .Query(QueryDefinition.For<ManufacturingVersionListRow>(ManufacturingListNames.RoutingList, ManufacturingReadNames.Routing, RoutingListAsync))
            .Query(QueryDefinition.For<WorkCenterListRow>(ManufacturingListNames.WorkCenterList, ManufacturingReadNames.WorkCenter, WorkCenterListAsync))
            .Query(QueryDefinition.For<OverheadRuleListRow>(ManufacturingListNames.OverheadRuleList, ManufacturingListNames.OverheadRule, OverheadRuleListAsync))
            .RecordRead(RecordReadDefinition.For<WorkCenterView>(ManufacturingReadNames.WorkCenter, ManufacturingStreams.WorkCenterCategory, ReadWorkCenterAsync) with
            {
                TitleField = "name",
                Actions =
                [
                    new RecordAction(
                        ManufacturingRules.Name<UpdateWorkCenter>(),
                        Map(("code", "$self"), ("name", "name"), ("rates", "rates"), ("dimensions", "dimensions"), ("blocked", "blocked")),
                        Labels("Edit", "Muuda")),
                ],
            })
            .RecordRead(RecordReadDefinition.For<OverheadRuleView>(ManufacturingListNames.OverheadRule, ManufacturingStreams.OverheadRuleCategory, ReadOverheadRuleAsync) with
            {
                TitleField = "code",
                Related = [new RelatedList("absorption", ProductionReadNames.Absorption, "ruleCode", Labels("Absorption by month", "Kapitaliseerimine kuude kaupa"))],
                Actions =
                [
                    new RecordAction(ManufacturingRules.Name<SetOverheadRule>(), Map(("code", "$self"), ("validFrom", "$today")), Labels("New version", "Uus versioon")),
                    new RecordAction(ManufacturingRules.Name<SettleFixedOverhead>(), Map(("ruleCode", "$self")), Labels("Settle fixed overhead", "Arvelda püsiüldkulud"), WhenField: "fixed", WhenEquals: "true"),
                ],
            })
            .Lookup(new LookupDefinition(ManufacturingListNames.BomVersion, (_, _, _, _) => Task.FromResult<IReadOnlyList<LookupOption>>([])) { Filters = ["itemNo", "status", "alternative"], FilteredSearch = BomVersionsAsync })
            .Lookup(new LookupDefinition(ManufacturingListNames.RoutingVersion, (_, _, _, _) => Task.FromResult<IReadOnlyList<LookupOption>>([])) { Filters = ["itemNo", "status"], FilteredSearch = RoutingVersionsAsync })
            .ExtendRecord(
                StandardCostReadNames.CostVersion,
                actions: [new RecordAction(ManufacturingRules.Name<RollUpStandardCost>(), Map(("versionCode", "$self")), Labels("Roll up", "Arvuta standardkulu"))]);
        foreach (var view in ManufacturingViews.All)
        {
            builder.View(view);
        }
    }

    /// <summary>The wire name of an enum value (kebab case, as the JSON contracts).</summary>
    private static string Wire<TEnum>(TEnum value)
        where TEnum : struct, Enum => System.Text.Json.JsonNamingPolicy.KebabCaseLower.ConvertName(value.ToString());

    private static string? Code(string? id)
    {
        var text = Uri.UnescapeDataString(id ?? "");
        return ManufacturingRules.IsCode(text) ? text : null;
    }

    private static async Task<StateRow?> RowAsync(ReadScope scope, StreamId stream, CancellationToken ct) =>
        await scope.State.GetStateAsync(scope.Tenant, stream, ct).ConfigureAwait(false);

    /// <summary>The item, read once per read.</summary>
    private static async ValueTask<ItemState?> ItemAsync(ReadScope scope, Dictionary<string, ItemState?> items, string no, CancellationToken ct)
    {
        if (!items.TryGetValue(no, out var item))
        {
            item = (await RowAsync(scope, InventoryStreams.Item(scope.Company, no), ct).ConfigureAwait(false))?.State as ItemState;
            items[no] = item;
        }

        return item;
    }

    /// <summary>The current version: certified, not closed, the greatest valid-from on or before today.</summary>
    private static (string Code, DateOnly ValidFrom)? Current(IEnumerable<(string Code, DateOnly ValidFrom, VersionStatus Status)> versions, DateOnly today) =>
        versions.Where(v => v.Status == VersionStatus.Certified && v.ValidFrom <= today)
            .OrderByDescending(v => v.ValidFrom)
            .Select(v => ((string Code, DateOnly ValidFrom)?)(v.Code, v.ValidFrom))
            .FirstOrDefault();

    private static Task<QueryPage> BomListAsync(ReadScope scope, QueryRequest request, CancellationToken ct) =>
        VersionListAsync<BomState>(scope, request, BomIndex, b => b.ItemNo, b => b.Versions.Select(v => (v.VersionCode, v.ValidFrom, v.Status)), ct);

    private static Task<QueryPage> RoutingListAsync(ReadScope scope, QueryRequest request, CancellationToken ct) =>
        VersionListAsync<RoutingState>(scope, request, RoutingIndex, r => r.ItemNo, r => r.Versions.Select(v => (v.VersionCode, v.ValidFrom, v.Status)), ct);

    private static async Task<QueryPage> VersionListAsync<TState>(
        ReadScope scope,
        QueryRequest request,
        string index,
        Func<TState, string> itemNo,
        Func<TState, IEnumerable<(string Code, DateOnly ValidFrom, VersionStatus Status)>> versions,
        CancellationToken ct)
        where TState : class
    {
        var hasDraft = request.Filters.GetValueOrDefault("hasDraft");
        var searching = ListKeys.SearchText(request.Search).Length > 0;
        var items = new Dictionary<string, ItemState?>(StringComparer.Ordinal);
        var scan = new ListIndexScan(ListKeys.Company(scope.Company), request.Sort?.Descending ?? false)
        {
            Keep = hasDraft is null ? null : r => r.State is TState s && ListPaging.FilterText(versions(s).Any(v => v.Status == VersionStatus.Draft)) == hasDraft,
            KeepAsync = searching
                ? async (r, token) => r.State is TState s
                    && ListKeys.SearchMatches(request.Search, itemNo(s), (await ItemAsync(scope, items, itemNo(s), token).ConfigureAwait(false))?.Description)
                : null,
        };
        var page = await scope.PageAsync(request, index, scan, ct).ConfigureAwait(false);
        foreach (var row in page.Rows)
        {
            await ItemAsync(scope, items, itemNo((TState)row.State), ct).ConfigureAwait(false);
        }

        return page.ToQueryPage(r =>
        {
            var s = (TState)r.State;
            var all = versions(s).ToArray();
            var current = Current(all, scope.Today);
            var no = itemNo(s);
            return new ManufacturingVersionListRow(no, no, items.GetValueOrDefault(no)?.Description ?? no, current?.Code, current?.ValidFrom, all.Length, all.Any(v => v.Status == VersionStatus.Draft));
        });
    }

    private static async Task<QueryPage> WorkCenterListAsync(ReadScope scope, QueryRequest request, CancellationToken ct)
    {
        var kind = request.Filters.GetValueOrDefault("kind");
        var blocked = request.Filters.GetValueOrDefault("blocked");
        var checks = ListKeys.SearchText(request.Search).Length > 0 || kind is not null || blocked is not null;
        var scan = new ListIndexScan(ListKeys.Company(scope.Company), request.Sort?.Descending ?? false)
        {
            Keep = checks
                ? r => r.State is WorkCenterState w
                    && ListKeys.SearchMatches(request.Search, w.Code, w.Name)
                    && (kind is null || Wire(w.Kind) == kind)
                    && (blocked is null || ListPaging.FilterText(w.Blocked) == blocked)
                : null,
        };
        var page = await scope.PageAsync(request, WorkCenterIndex, scan, ct).ConfigureAwait(false);
        var vendors = new Dictionary<Guid, string?>();
        foreach (var w in page.Rows.Select(r => (WorkCenterState)r.State))
        {
            if (w.VendorId is { } v && !vendors.ContainsKey(v))
            {
                vendors[v] = ((await RowAsync(scope, PurchaseStreams.Vendor(scope.Company, v), ct).ConfigureAwait(false))?.State as VendorState)?.Name;
            }
        }

        return page.ToQueryPage(r =>
        {
            var w = (WorkCenterState)r.State;
            var rate = WorkCenterRates.On(w.Rates, scope.Today) ?? w.Rates.OrderBy(x => x.ValidFrom).FirstOrDefault();
            return new WorkCenterListRow(w.Code, w.Code, w.Name, w.Kind, w.VendorId is { } v ? vendors.GetValueOrDefault(v) : null, rate?.LabourRate, rate?.MachineRate, w.Blocked);
        });
    }

    /// <summary>The version valid today, else the earliest.</summary>
    private static OverheadRuleVersion? Today(OverheadRuleState rule, DateOnly today) =>
        rule.Versions.Where(v => v.ValidFrom <= today).OrderByDescending(v => v.ValidFrom).FirstOrDefault()
            ?? rule.Versions.OrderBy(v => v.ValidFrom).FirstOrDefault();

    private static async Task<QueryPage> OverheadRuleListAsync(ReadScope scope, QueryRequest request, CancellationToken ct)
    {
        var basis = request.Filters.GetValueOrDefault("basis");
        var checks = ListKeys.SearchText(request.Search).Length > 0 || basis is not null;
        var scan = new ListIndexScan(ListKeys.Company(scope.Company), request.Sort?.Descending ?? false)
        {
            Keep = checks
                ? r => r.State is OverheadRuleState o
                    && ListKeys.SearchMatches(request.Search, o.Code)
                    && (basis is null || (Today(o, scope.Today) is { } v && Wire(v.Basis) == basis))
                : null,
        };
        var page = await scope.PageAsync(request, OverheadRuleIndex, scan, ct).ConfigureAwait(false);
        return new QueryPage(
            [.. page.Rows.Select(r => (OverheadRuleState)r.State).Where(o => o.Versions.Count > 0).Select(o =>
            {
                var v = Today(o, scope.Today)!;
                return (object)new OverheadRuleListRow(o.Code, o.Code, v.Basis, v.Rate, v.WorkCenterCode, v.Scope?.ItemNo, v.Scope?.ProductGroup, v.AbsorptionAccount, v.ValidFrom);
            })],
            page.Next);
    }

    private static async Task<RecordSnapshot?> ReadWorkCenterAsync(ReadScope scope, string id, CancellationToken ct)
    {
        if (Code(id) is not { } code || await RowAsync(scope, ManufacturingStreams.WorkCenter(scope.Company, code), ct).ConfigureAwait(false) is not { State: WorkCenterState w } row)
        {
            return null;
        }

        return new RecordSnapshot(row.Stream, row.Version, new WorkCenterView(w.Code, w.Name, w.Kind, w.VendorId, w.Blocked, w.Rates, w.Dimensions));
    }

    private static async Task<RecordSnapshot?> ReadOverheadRuleAsync(ReadScope scope, string id, CancellationToken ct)
    {
        if (Code(id) is not { } code || await RowAsync(scope, ManufacturingStreams.OverheadRule(scope.Company, code), ct).ConfigureAwait(false) is not { State: OverheadRuleState o } row)
        {
            return null;
        }

        return new RecordSnapshot(row.Stream, row.Version, new OverheadRuleView(
            o.Code,
            [.. o.Versions.OrderBy(v => v.ValidFrom).Select(v => new OverheadRuleVersionView(v.ValidFrom, v.Basis, v.Rate, v.WorkCenterCode, v.Scope?.ItemNo, v.Scope?.ProductGroup, v.AbsorptionAccount))],
            Today(o, scope.Today)?.Behaviour == OverheadBehaviour.Fixed ? "true" : "false"));
    }

    /// <summary>
    /// The versions of every alternative of the item, one option per alternative and version (review minor 4): equal codes
    /// of different alternatives stay apart, the label naming an alternative other than 1.
    /// </summary>
    private static async Task<IReadOnlyList<LookupOption>> BomVersionsAsync(ReadScope scope, LookupRequest request, CancellationToken ct)
    {
        if (Code(request.Filters.GetValueOrDefault("itemNo")) is not { } item)
        {
            return [];
        }

        var status = request.Filters.GetValueOrDefault("status");
        var alternative = request.Filters.GetValueOrDefault("alternative");
        if (alternative is not null && !ManufacturingRules.IsCode(alternative))
        {
            return [];
        }

        return [.. (await ManufacturingReads.BomAlternativesAsync(scope, item, ct).ConfigureAwait(false))
            .Select(r => (BomState)r.State)
            .Where(b => alternative is null || string.Equals(b.Alternative, alternative, StringComparison.Ordinal))
            .SelectMany(b => b.Versions.Select(v => (b.Alternative, Version: v)))
            .DistinctBy(x => (x.Alternative, x.Version.VersionCode))
            .Where(x => status is null || Wire(x.Version.Status) == status)
            .Where(x => ListKeys.SearchMatches(request.Text, x.Version.VersionCode))
            .Take(request.Limit)
            .Select(x => new LookupOption(
                x.Version.VersionCode,
                x.Alternative == "1" ? x.Version.VersionCode : $"{x.Version.VersionCode} ({x.Alternative})",
                x.Version.ValidFrom.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)))];
    }

    private static async Task<IReadOnlyList<LookupOption>> RoutingVersionsAsync(ReadScope scope, LookupRequest request, CancellationToken ct) =>
        Code(request.Filters.GetValueOrDefault("itemNo")) is { } item
            && (await RowAsync(scope, ManufacturingStreams.Routing(scope.Company, item), ct).ConfigureAwait(false))?.State is RoutingState routing
            ? VersionOptions(routing.Versions.Select(v => (v.VersionCode, v.ValidFrom, v.Status)), request)
            : [];

    private static LookupOption[] VersionOptions(IEnumerable<(string Code, DateOnly ValidFrom, VersionStatus Status)> versions, LookupRequest request)
    {
        var status = request.Filters.GetValueOrDefault("status");
        return [.. versions
            .Where(v => status is null || Wire(v.Status) == status)
            .Where(v => ListKeys.SearchMatches(request.Text, v.Code))
            .Take(request.Limit)
            .Select(v => new LookupOption(v.Code, v.Code, v.ValidFrom.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)))];
    }
}

/// <summary>The views of the Manufacturing section (operations-web.md "Navigation" and "Thin form views").</summary>
internal static class ManufacturingViews
{
    private static JsonObject Section() => new()
    {
        ["id"] = "manufacturing",
        ["title"] = new JsonObject { ["en"] = "Manufacturing", ["et"] = "Tootmine" },
        ["order"] = 27,
    };

    private static string Grid(string query, int navOrder, string en, string et, string? create, params string[] filters) =>
        Grid(query, navOrder, en, et, "manufacturing.setup", create, filters);

    /// <summary>A grid in the section with its own scope (null: every member sees it).</summary>
    private static string Grid(string query, int navOrder, string en, string et, string? scope, string? create, string[] filters)
    {
        var view = new JsonObject
        {
            ["id"] = query,
            ["version"] = 1,
            ["kind"] = "grid",
            ["title"] = new JsonObject { ["en"] = en, ["et"] = et },
            ["query"] = query,
            ["section"] = Section(),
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

    private static string Form(string command, string en, string et, string? today = null, (string Lookup, string Status)? version = null, bool preview = false, JsonObject? fieldHints = null, JsonObject? queryPreview = null)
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

        if (version is { } v)
        {
            view["fieldHints"] = new JsonObject
            {
                ["versionCode"] = new JsonObject
                {
                    ["lookup"] = v.Lookup,
                    ["lookupFilter"] = new JsonObject { ["itemNo"] = "$itemNo", ["status"] = v.Status },
                },
            };
        }
        else if (fieldHints is not null)
        {
            view["fieldHints"] = fieldHints;
        }

        if (queryPreview is not null)
        {
            view["queryPreview"] = queryPreview;
        }

        return view.ToJsonString();
    }

    /// <summary>An app page in the Manufacturing section (docs/specs/shop-floor-planning-board.md, #154).</summary>
    private static string Page(string id, string page, int navOrder, string en, string et, string[] enKeywords, string[] etKeywords) => new JsonObject
    {
        ["id"] = id,
        ["version"] = 1,
        ["kind"] = "page",
        ["title"] = new JsonObject { ["en"] = en, ["et"] = et },
        ["page"] = page,
        ["section"] = Section(),
        ["navOrder"] = navOrder,
        ["keywords"] = new JsonObject
        {
            ["en"] = new JsonArray([.. enKeywords.Select(k => (JsonNode)k)]),
            ["et"] = new JsonArray([.. etKeywords.Select(k => (JsonNode)k)]),
        },
    }.ToJsonString();

    /// <summary>A line-number or lot picker hint (mechanism 6): the lookup and its filters.</summary>
    private static JsonObject Picker(string lookup, params (string Name, string Value)[] filters) => new()
    {
        ["lookup"] = lookup,
        ["lookupFilter"] = new JsonObject([.. filters.Select(f => KeyValuePair.Create(f.Name, (JsonNode?)f.Value))]),
    };

    private static JsonObject Hints(params (string Field, JsonObject Hint)[] hints) =>
        new([.. hints.Select(h => KeyValuePair.Create(h.Field, (JsonNode?)h.Hint))]);

    private static JsonObject ComponentLine() => Picker("production-component-line", ("orderNo", "$orderNo"));

    /// <summary>
    /// Every view Manufacturing ships: the production entries at 10–35 and their forms (docs/specs/production-web.md
    /// "Sections and entries", "Thin form views", "Forms with line grids"), then the M1 setup entries at 40–80.
    /// </summary>
    internal static readonly string[] All =
    [
        Grid(ProductionReadNames.OrderList, 10, "Production orders", "Tootmistellimused", null, "production.create-order", ["itemNo", "locationCode", "status", "startDate"]),
        Page(
            "production.shop-floor",
            "shop-floor",
            15,
            "Shop floor terminal",
            "Tootmistsehhi terminal",
            ["shop floor", "terminal", "operator", "capture", "time", "consumption", "output"],
            ["tootmistsehh", "terminal", "operaator", "tööaeg", "materjalikulu", "toodang"]),
        Grid(ProductionReadNames.PostingList, 20, "Production postings", "Tootmiskanded", null, "false", ["kind", "orderNo", "reversed", "itemNo", "postingDate"]),
        Page(
            "production.planning-board",
            "planning-board",
            25,
            "Planning board",
            "Planeerimistahvel",
            ["planning board", "schedule", "gantt", "capacity", "work center", "reschedule"],
            ["planeerimistahvel", "graafik", "tootmisplaan", "töökeskus", "ajastamine"]),
        Grid(ProductionReadNames.Wip, 30, "Work in progress", "Lõpetamata toodang", null, "false", ["closed"]),
        Grid(ProductionReadNames.WipReconciliation, 32, "WIP reconciliation", "Lõpetamata toodangu võrdlus", "cost.adjust", "false", ["differenceOnly"]),
        Grid(ProductionReadNames.Absorption, 35, "Absorption", "Kapitaliseerimine", null, "false", ["workCenterCode", "ruleCode", "period"]),
        Form("production.create-order", "New production order", "Uus tootmistellimus", "startDate"),
        Form("production.release-order", "Release production order", "Vabasta tootmistellimus", "postingDate"),
        Form("production.cancel-order", "Cancel production order", "Tühista tootmistellimus"),
        Form("production.report-progress", "Report progress", "Teata valmidusastmest", "postingDate"),
        Form("production.reverse-posting", "Reverse production posting", "Tühista tootmiskanne", "postingDate", preview: true),
        Form("production.reserve", "Reserve material", "Reserveeri materjal", fieldHints: Hints(
            ("componentLineNo", ComponentLine()),
            ("lot", Picker("production-component-lot", ("orderNo", "$orderNo"), ("componentLineNo", "$componentLineNo"))))),
        Form("production.release-reservation", "Release reservation", "Vabasta reserveering", fieldHints: Hints(("componentLineNo", ComponentLine()))),
        Form("production.close-order", "Close production order", "Sulge tootmistellimus", "postingDate", preview: true),
        Form("production.reopen-order", "Reopen production order", "Ava tootmistellimus uuesti", "postingDate", preview: true),
        Form("production.adjust-cost", "Update production cost", "Uuenda tootmise kulu", preview: true),
        Form("production.settle-variances", "Settle production variances", "Arvelda tootmise hälbed", preview: true),
        Form("production.settle-fixed-overhead", "Settle fixed overhead", "Arvelda püsiüldkulud", preview: true, queryPreview: new JsonObject
        {
            ["query"] = ProductionReadNames.FixedOverheadActual,
            ["filters"] = new JsonObject { ["ruleCode"] = "$ruleCode", ["period"] = "$period" },
            ["title"] = new JsonObject { ["en"] = "Actual fixed overhead", ["et"] = "Tegelikud püsiüldkulud" },
        }),
        Form("production.post-consumption", "Post consumption", "Konteeri materjalikulu", "postingDate", preview: true, fieldHints: Hints(("lines[].componentLineNo", ComponentLine()))),
        Form("production.post-time", "Post time", "Konteeri tööaeg", "postingDate", preview: true, fieldHints: Hints(("lines[].operationNo", Picker("production-operation", ("orderNo", "$orderNo"))))),
        Form("production.post-output", "Post output", "Konteeri toodang", "postingDate", preview: true, fieldHints: Hints(("lines[].outputLineNo", Picker("production-output-line", ("orderNo", "$orderNo"))))),
        Form("production.change-order", "Change production order", "Muuda tootmistellimust", "postingDate"),
        Grid(ManufacturingListNames.BomList, 40, "BOMs", "Kooslused", "bom.save-version", "hasDraft"),
        Grid(ManufacturingListNames.RoutingList, 50, "Routings", "Marsruudid", "routing.save-version", "hasDraft"),
        Grid(ManufacturingReadNames.BomWhereUsed, 60, "Where used", "Kasutuskohad", "false", "componentItemNo"),
        Grid(ManufacturingListNames.WorkCenterList, 70, "Work centers", "Töökeskused", null, "kind", "blocked"),
        Grid(ManufacturingListNames.OverheadRuleList, 80, "Overhead rules", "Üldkulu reeglid", "overhead-rule.set", "basis"),
        Form("bom.save-version", "New BOM version", "Uus koosluse versioon", "validFrom"),
        Form("routing.save-version", "New routing version", "Uus marsruudi versioon", "validFrom"),
        Form("overhead-rule.set", "Set overhead rule", "Määra üldkulu reegel", "validFrom"),
        Form("bom.certify", "Certify BOM version", "Kinnita koosluse versioon", version: (ManufacturingListNames.BomVersion, "draft")),
        Form("bom.close-version", "Close BOM version", "Sulge koosluse versioon", version: (ManufacturingListNames.BomVersion, "certified")),
        Form("routing.certify", "Certify routing version", "Kinnita marsruudi versioon", version: (ManufacturingListNames.RoutingVersion, "draft")),
        Form("routing.close-version", "Close routing version", "Sulge marsruudi versioon", version: (ManufacturingListNames.RoutingVersion, "certified")),
    ];
}
