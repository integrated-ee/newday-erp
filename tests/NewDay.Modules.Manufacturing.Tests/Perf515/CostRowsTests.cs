using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests.Perf515;

/// <summary>
/// #515 item 2, erratum E87: an order's production cost row and the cost layer, cost take and cost notice rows are internal
/// costing rows, not versioned master data. A person cannot set one back with <c>record.restore-version</c>
/// (<c>record.not-a-record</c>), their history shows no saved master-data version, and what one costing batch writes
/// does not grow with the number of earlier batches of the order (today the whole cost state, with every output line so
/// far, is saved again on every batch, so the writes grow O(n) per batch and O(n²) per order).
/// </summary>
public sealed class CostRowsTests
{
    private static readonly string[] InternalCategories =
    [
        ProductionStreams.CostCategory,
        InventoryM2Streams.CostLayerCategory,
        InventoryM2Streams.CostTakeCategory,
        InventoryM2Streams.CostNoticeCategory,
    ];

    /// <summary>#539: every costing worker record category (Inventory + Manufacturing) is registered as an internal record.</summary>
    private static readonly string[] AllInternalCostingCategories =
    [
        InventoryM2Streams.CostInboxCategory,
        InventoryM2Streams.CostNoticeCategory,
        InventoryM2Streams.CostLayerCategory,
        InventoryM2Streams.CostTakeCategory,
        InventoryM2Streams.CostLineCategory,
        InventoryM2Streams.CogsAdjustmentCategory,
        InventoryM3bStreams.CostCycleCategory,
        InventoryM3bStreams.CostCycleStreamCategory,
        InventoryM3bStreams.CostCycleOrderCategory,
        CycleSettlementStreams.LineCategory,
        ProductionStreams.MovementCategory,
        ProductionStreams.PendingCategory,
        ProductionStreams.LegacyCostCategory,
        ProductionStreamsM2.FixedOverheadHoursCategory,
        ProductionStreamsM2.AbsorptionCategory,
        ProductionStreams.VariancePendingCategory,
    ];

    /// <summary>A row of the category that exists after G-K, or, when the implementation keeps none there, a key that would be one.</summary>
    private static StreamId RowOf(InMemoryKernel kernel, string category, string order) =>
        kernel.Streams().Keys.Where(s => s.Category == category).OrderBy(s => s.ToString(), StringComparer.Ordinal).Cast<StreamId?>().FirstOrDefault()
        ?? category switch
        {
            ProductionStreams.CostCategory => ProductionStreams.Cost(Company, order),
            InventoryM2Streams.CostLayerCategory => InventoryM2Streams.CostLayer(Company, R, Plant, 1, 1),
            InventoryM2Streams.CostTakeCategory => InventoryM2Streams.CostTake(Company, R, Plant, 1, 1, 1),
            _ => InventoryM2Streams.CostNotice(Company, "production:" + order, 1),
        };

    [Fact]
    public void E87_restoring_a_version_of_an_internal_costing_row_is_refused_not_a_record()
    {
        // [SCENARIO] E87: G-K (MO-2: consumption of SW and R lot L-R1 at a provisional value, two outputs) gives the order's
        // cost row, layers of R and K, takes of R and the notice of RESIN's base adjustment. record.restore-version on any
        // of them, version 1: refused record.not-a-record on `record`, nothing written.
        var h = NewHarness();
        var order = GK(h).Order;

        foreach (var category in InternalCategories)
        {
            var row = RowOf(h.Kernel, category, order);
            var result = h.Refuse(new RestoreRecordVersion(Id(), row.ToString(), 1));
            var error = Assert.Single(result.Errors);
            Assert.True(error.Code == RecordErrorCodes.NotARecord, $"{row}: {error.Code} ({error.Message})");
            Assert.Equal("record", error.Field);
        }
    }

    [Fact]
    public async Task E87_the_history_of_an_internal_costing_row_shows_no_saved_master_data_version()
    {
        // [SCENARIO] E87: the History tab of the order's cost row and of the layer, take and notice rows lists no change
        // without events (the form a saved master-data version takes); whatever they show is backed by events.
        var h = NewHarness();
        var order = GK(h).Order;
        var history = new ExplainService(h.Kernel.Catalog, h.Kernel);

        foreach (var category in InternalCategories)
        {
            var row = RowOf(h.Kernel, category, order);
            var changes = (await history.GetHistoryAsync(TestContexts.Default, new HistoryRequest(row), Ct)).Changes;
            Assert.True(changes.All(c => c.Events.Count > 0), $"{row} shows {changes.Count(c => c.Events.Count == 0)} saved master-data versions.");
        }
    }

    /// <summary>What the cost commands of one step wrote: their events and saved versions, as canonical JSON characters.</summary>
    private static int CostWrites(ManufacturingHarness h, Command step)
    {
        var audited = h.Kernel.Audit.Count;
        h.Run(step);
        var batch = h.Kernel.Audit.Skip(audited)
            .Where(a => a.CommandName is "production.adjust-cost" or "cost.adjust")
            .Select(a => a.CommandId)
            .ToHashSet();
        Assert.NotEmpty(batch);
        var events = h.Kernel.Log.Where(e => batch.Contains(e.CommandId)).Sum(e => KernelJson.Canonical(e.Event).Length);
        var versions = h.Kernel.RecordVersions.Where(v => batch.Contains(v.CommandId)).Sum(v => KernelJson.Canonical(v.State).Length);
        return events + versions;
    }

    private static void AssertFlat(IReadOnlyList<int> written, string what)
    {
        // Slack for digits that lengthen (document and version numbers): 512 characters over 30 batches.
        var growth = written[39] - written[9];
        Assert.True(growth <= 512, $"{what}: batch 40 wrote {written[39]} characters, batch 10 {written[9]}: {growth} more. Per batch: {string.Join(", ", written)}");
    }

    [Fact]
    public void E87_what_a_costing_batch_writes_does_not_grow_with_the_earlier_batches_of_the_order()
    {
        // [SCENARIO] E87: K order of 40 (planned sharing), SW 400 consumed up front; then 40 outputs of 1, each its own
        // costing batch. Under planned sharing an output leaves the earlier outputs' values as they are (D = 40 throughout),
        // so each batch has the same work. What the cost commands of a batch write (their events and saved versions, as
        // canonical JSON) must not grow with the batch's position: batch 40 writes about what batch 10 wrote. Then E91:
        // replaying the log rebuilds identical state after all 40 batches.
        var h = NewHarness(StockIn(Nov(1), Plant, RLine(Sw, 1000m, 0.10m)));
        var order = OrderNo(h.Run(CreateOrder(K, 40m, Nov(2))));
        h.Run(Release(order, Nov(2)));
        h.Run(Consume(order, Nov(2), Comp(1, 400m)));

        var written = Enumerable.Range(0, 40).Select(_ => CostWrites(h, Output(order, Nov(3), 1m))).ToList();

        // All 40 planned units are out, so the order's WIP is fully attributed to them.
        Assert.Equal(0m, WipOf(h.Kernel, order));
        Assert.True(StockBalance(h.Kernel, FinishedGoods, K, Plant) > 0m);
        AssertFlat(written, "K, planned sharing");
        ReplayAssert.RebuildsIdenticalState(h.Kernel);
    }

    [Fact]
    public void E87_a_serial_order_with_a_unit_pool_per_unit_writes_no_more_per_batch_as_units_add_up()
    {
        // [SCENARIO] E92 (#515 review): M order of 40 (specific, serial). For each unit SN-i: 1 h of FIT time for that unit
        // (its own unit pool), then its output. Each step adds one pool and one output and changes no earlier one, so what
        // a batch writes must not carry every earlier unit's pool or output again (today the changed-row event's header
        // carries all unit pools and the order's detail whole). Replay rebuilds identical state.
        var h = NewHarness();
        var order = OrderNo(h.Run(CreateOrder(M, 40m, Nov(2))));
        h.Run(Release(order, Nov(2)));

        var written = new List<int>();
        for (var i = 1; i <= 40; i++)
        {
            var unit = Unit(M, $"SN-{i}");
            var time = CostWrites(h, Time(order, Nov(3), Op(10, 1m, forUnit: unit)));
            var output = CostWrites(h, OutputSerial(order, Nov(3), $"SN-{i}"));
            written.Add(time + output);
        }

        AssertFlat(written, "M, a unit pool per serial");
        ReplayAssert.RebuildsIdenticalState(h.Kernel);
    }

    [Fact]
    public async Task Issue539_all_costing_worker_rows_are_internal_records_and_history_reads_only_latest_version()
    {
        var h = NewHarness();
        var order = GK(h).Order;

        foreach (var category in AllInternalCostingCategories)
        {
            Assert.True(h.Kernel.Catalog.IsInternalRecord(category), $"{category} must be registered with InternalRecord.");
            var row = h.Kernel.Streams().Keys
                .Where(s => s.Category == category)
                .OrderBy(s => s.ToString(), StringComparer.Ordinal)
                .Cast<StreamId?>()
                .FirstOrDefault()
                ?? StreamId.For(category, $"{Company.Value:D}:{order}");

            var refused = h.Refuse(new RestoreRecordVersion(Id(), row.ToString(), 1));
            var error = Assert.Single(refused.Errors);
            Assert.True(error.Code == RecordErrorCodes.NotARecord, $"{row}: {error.Code} ({error.Message})");
            Assert.Equal("record", error.Field);
        }

        // ExplainService.GetHistoryAsync on an internal record must read only the latest version, never all versions.
        var layer = RowOf(h.Kernel, InventoryM2Streams.CostLayerCategory, order);
        var noFullRead = new ForbidFullRecordVersionsHistory(h.Kernel);
        var explain = new ExplainService(h.Kernel.Catalog, noFullRead);
        var history = await explain.GetHistoryAsync(TestContexts.Default, new HistoryRequest(layer), Ct);
        Assert.Empty(history.Changes);
        Assert.Equal(await h.Kernel.ReadLatestRecordVersionAsync(TestContexts.Default.Tenant, layer, Ct), history.Version);
        Assert.True(history.Version >= 1);
        Assert.Equal(1, noFullRead.LatestVersionCalls);
    }

    private sealed class ForbidFullRecordVersionsHistory(IKernelHistory inner) : IKernelHistory
    {
        public int LatestVersionCalls { get; private set; }

        public Task<IReadOnlyList<StoredRecordVersion>> ReadRecordVersionsAsync(TenantId tenant, StreamId record, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException($"ReadRecordVersionsAsync should not be called for internal record {record}.");

        public Task<long> ReadLatestRecordVersionAsync(TenantId tenant, StreamId record, CancellationToken cancellationToken = default)
        {
            LatestVersionCalls++;
            return inner.ReadLatestRecordVersionAsync(tenant, record, cancellationToken);
        }

        public Task<EntryTotals> SummarizeEntriesAsync(TenantId tenant, CompanyId company, EntryQuery query, CancellationToken cancellationToken = default) =>
            inner.SummarizeEntriesAsync(tenant, company, query, cancellationToken);

        public Task<IReadOnlyList<PostedEntry>> FindEntriesAsync(TenantId tenant, CompanyId company, EntryQuery query, int limit, long? after = null, CancellationToken cancellationToken = default) =>
            inner.FindEntriesAsync(tenant, company, query, limit, after, cancellationToken);

        public Task<IReadOnlyList<AuditRecord>> FindAuditAsync(TenantId tenant, IReadOnlyCollection<Guid> commandIds, CancellationToken cancellationToken = default) =>
            inner.FindAuditAsync(tenant, commandIds, cancellationToken);

        public Task<IReadOnlyList<RecordedEvent>> FindEventsAsync(TenantId tenant, IReadOnlyCollection<Guid> commandIds, CancellationToken cancellationToken = default) =>
            inner.FindEventsAsync(tenant, commandIds, cancellationToken);

        public Task<IReadOnlyList<RecordedEvent>> ReadStreamAsync(TenantId tenant, StreamId stream, CancellationToken cancellationToken = default) =>
            inner.ReadStreamAsync(tenant, stream, cancellationToken);
    }
}
