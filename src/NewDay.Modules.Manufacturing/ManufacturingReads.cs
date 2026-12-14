using NewDay.Kernel;

namespace NewDay.Modules.Manufacturing;

/// <summary>
/// The reads of Manufacturing (docs/specs/manufacturing.md §2, MF1, MF10, MF16): the work center lookup, the <c>bom</c>
/// and <c>routing</c> records and the <c>bom.where-used</c> list of certified BOM versions that use a component.
/// </summary>
internal static class ManufacturingReads
{
    private const string WorkCenterLookupIndex = "manufacturing.work-center-lookup";

    /// <summary>Version 2 (list-usability-2 section 7, #327): word keys folded (marks off), so a search without accents is a prefix read.</summary>
    private const int WorkCenterLookupVersion = 2;
    private const string WhereUsedIndex = "manufacturing.bom-where-used";
    private const string ComponentFilter = "componentItemNo";

    public static void Register(IModuleBuilder builder) => builder
        .ListIndex<WorkCenterState>(WorkCenterLookupIndex, WorkCenterLookupVersion, ManufacturingStreams.WorkCenterCategory, (s, w) => ListKeys.Lookup(ListKeys.Company(s), w.Code, WorkCenterOption(w)))
        .ListIndex<BomWhereUsedState>(WhereUsedIndex, ManufacturingStreams.WhereUsedCategory, WhereUsedEntries)
        .Lookup(new LookupDefinition(
            ManufacturingReadNames.WorkCenter,
            (scope, text, limit, ct) => scope.LookupAsync(WorkCenterLookupIndex, text, limit, r => WorkCenterOption((WorkCenterState)r.State), r => ((WorkCenterState)r.State).Code, ct)))
        .RecordRead(RecordReadDefinition.For<BomView>(ManufacturingReadNames.Bom, ManufacturingStreams.BomCategory, ReadBomAsync) with
        {
            // A multi-stream record whose id is the item: its stream is the first alternative's, as the read orders them (#745).
            Locate = LocateBomAsync,
            TitleField = "itemNo",
            Related = [new RelatedList("used-in", ManufacturingReadNames.BomWhereUsed, ComponentFilter, ManufacturingListReads.Labels("Used in", "Kasutatakse"))],
            Actions = ManufacturingListReads.VersionActions<CertifyBomVersion, CloseBomVersion>(),
        })
        .RecordRead(RecordReadDefinition.For<RoutingView>(ManufacturingReadNames.Routing, ManufacturingStreams.RoutingCategory, ReadRoutingAsync) with
        {
            TitleField = "itemNo",
            Actions = ManufacturingListReads.VersionActions<CertifyRoutingVersion, CloseRoutingVersion>(),
        })
        .Query(QueryDefinition.For<BomWhereUsedRow>(ManufacturingReadNames.BomWhereUsed, ManufacturingReadNames.Bom, WhereUsedAsync).WithOpenField("itemNo"));

    private static LookupOption WorkCenterOption(WorkCenterState w) => new(w.Code, w.Name);

    private static IReadOnlyList<ListIndexEntry> WhereUsedEntries(StreamId stream, BomWhereUsedState row)
    {
        if (!row.Certified)
        {
            return [];
        }

        var company = ListKeys.Company(stream);
        return
        [
            new(company, ListKeys.Join(row.ComponentItemNo, row.ItemNo, row.VersionCode)),
            new(ListKeys.Filter(company, "component", row.ComponentItemNo), ListKeys.Join(row.ItemNo, row.VersionCode)),
        ];
    }

    private static async Task<QueryPage> WhereUsedAsync(ReadScope scope, QueryRequest request, CancellationToken ct)
    {
        var company = ListKeys.Company(scope.Company);
        var component = request.Filters.GetValueOrDefault(ComponentFilter);
        var partition = component is null ? company : ListKeys.Filter(company, "component", component);
        var page = await scope.PageAsync(request, WhereUsedIndex, new ListIndexScan(partition, false), ct).ConfigureAwait(false);
        return page.ToQueryPage(r =>
        {
            var w = (BomWhereUsedState)r.State;
            return new BomWhereUsedRow(r.Stream.Key, w.ComponentItemNo, w.ItemNo, w.VersionCode, w.QuantityPer);
        });
    }

    private static string Flag(bool value) => value ? "true" : "false";

    private static string? Id(string id)
    {
        var text = Uri.UnescapeDataString(id ?? "");
        return ManufacturingRules.IsCode(text) ? text : null;
    }

    private static async Task<RecordSnapshot?> ReadBomAsync(ReadScope scope, string id, CancellationToken ct)
    {
        if (Id(id) is not { } item)
        {
            return null;
        }

        // Every alternative of the item (M3): the record lists each one's versions, the default alternative first.
        var rows = await BomAlternativesAsync(scope, item, ct).ConfigureAwait(false);
        if (rows.Count == 0)
        {
            return null;
        }

        var versions = rows.SelectMany(r => ((BomState)r.State).Versions.Select(v => v with { Alternative = ((BomState)r.State).Alternative })).ToArray();
        var streams = rows.Count > 1 ? rows.Select(r => r.Stream).ToArray() : null;
        return new RecordSnapshot(rows[0].Stream, rows.Sum(r => r.Version), new BomView(item, versions, Flag(versions.Any(v => v.Status == VersionStatus.Draft)), Flag(versions.Any(v => v.Status == VersionStatus.Certified))), streams);
    }

    /// <summary>
    /// The stream a <c>bom</c> record read names: its first alternative's, from the BOM state rows alone (#745). Alternative 1,
    /// which the read puts first, is one row read; only an item without it costs the bounded scan of its alternatives.
    /// </summary>
    private static async Task<StreamId?> LocateBomAsync(ReadScope scope, string id, CancellationToken ct)
    {
        if (Id(id) is not { } item)
        {
            return null;
        }

        var first = ManufacturingStreams.Bom(scope.Company, item);
        if (await scope.State.GetStateAsync(scope.Tenant, first, ct).ConfigureAwait(false) is { State: BomState { Alternative: "1" } bom } && bom.ItemNo == item)
        {
            return first;
        }

        return await BomAlternativesAsync(scope, item, ct).ConfigureAwait(false) is [var row, ..] ? row.Stream : null;
    }

    /// <summary>The BOM streams of every alternative of an item, alternative 1 first, then by alternative.</summary>
    internal static async Task<IReadOnlyList<StateRow>> BomAlternativesAsync(ReadScope scope, string item, CancellationToken ct)
    {
        var rows = await scope.AllStatesWithinCapAsync(ManufacturingStreams.BomCategory, ManufacturingStreams.BomAlternativesPrefix(scope.Company, item), MaxAlternatives, ct).ConfigureAwait(false);
        return [.. rows.Where(r => r.State is BomState b && b.ItemNo == item)
            .OrderBy(r => ((BomState)r.State).Alternative == "1" ? 0 : 1)
            .ThenBy(r => ((BomState)r.State).Alternative, StringComparer.Ordinal)];
    }

    /// <summary>The most BOM alternatives one item's record read holds.</summary>
    private const int MaxAlternatives = 1000;

    private static async Task<RecordSnapshot?> ReadRoutingAsync(ReadScope scope, string id, CancellationToken ct)
    {
        if (Id(id) is not { } item
            || await scope.State.GetStateAsync(scope.Tenant, ManufacturingStreams.Routing(scope.Company, item), ct).ConfigureAwait(false) is not { State: RoutingState routing } row)
        {
            return null;
        }

        return new RecordSnapshot(row.Stream, row.Version, new RoutingView(routing.ItemNo, routing.Versions, Flag(routing.Versions.Any(v => v.Status == VersionStatus.Draft)), Flag(routing.Versions.Any(v => v.Status == VersionStatus.Certified))));
    }
}
