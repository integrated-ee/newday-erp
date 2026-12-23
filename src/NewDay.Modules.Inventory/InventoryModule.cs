using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Host;
using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Modules.Inventory;

/// <summary>
/// The Inventory module, part A (docs/specs/inventory.md, ADR 0032): items, locations and bins, the inventory posting
/// setup, stock receipts, issues, transfers, bin moves and counts at a provisional value with their reversal, the stock
/// ledger and the on-hand reads. Counters are checked through the kernel's <see cref="KernelSlots.CompanyMember"/>.
/// Inventory accounts are protected through finance's <see cref="FinanceSlots.AccountUses"/>; every inventory line
/// carries a <see cref="StockRef"/>. Part B (docs/specs/costing.md): average and FIFO costing in the cost streams,
/// <c>cost.adjust</c>, the cost-pending close blocker and the costing worker, which the module's server edge runs in the
/// host (<see cref="IHostedModule"/>). Country-neutral: a localization module adds its pack's setup.
/// </summary>
public sealed class InventoryModule : IHostedModule
{
    /// <summary>The module name.</summary>
    public const string ModuleName = "inventory";

    private readonly CostingOptions _costing;

    /// <summary>The module as the product registers it.</summary>
    public InventoryModule()
        : this(new CostingOptions())
    {
    }

    /// <summary>The module with the costing's test options. For tests only; the product never sets them.</summary>
    /// <param name="costing">The costing's options, set at registration.</param>
    public InventoryModule(CostingOptions costing)
    {
        ArgumentNullException.ThrowIfNull(costing);
        _costing = costing;
    }

    /// <inheritdoc />
    public string Name => ModuleName;

    /// <inheritdoc />
    public void Register(IModuleBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.About(ModuleTexts.About(null, "Inventory", "Laoarvestus", "Items, locations and bins, stock receipts, issues, transfers and counts, and what is on hand.", "Kaubad, laod ja riiulid, laosissetulekud, -väljaminekud, laoliikumised ja inventuurid ning laoseis."));
        builder
            .Event<StockReceiptPosted>()
            .Event<StockIssuePosted>()
            .Event<StockTransferPosted>()
            .Event<StockBinsMoved>()
            .Event<StockCountPosted>()
            .Event<StockDocumentReversed>()
            .Event<StockMovementPosted>()
            .Event<CostApplied>()
            .Event<CostVersionCreated>()
            .Event<StandardCostSet>()
            .Event<StandardCostRolledUp>()
            .Event<StandardCostActivated>()
            .Event<LotAttributesCorrected>()
            .Event<StockReservationChanged>()
            .Event<CostingMethodChanged>()
            .Event<LateCostRuleSet>()
            .Record<ItemState>(InventoryStreams.ItemCategory)
            .Record<LocationState>(InventoryStreams.LocationCategory)
            .Record<InventoryPostingSetupState>(InventoryStreams.PostingSetupCategory)
            .InternalRecord<CostInboxState>(InventoryM2Streams.CostInboxCategory)
            .InternalRecord<CostNoticeState>(InventoryM2Streams.CostNoticeCategory)
            .InternalRecord<CostLayerState>(InventoryM2Streams.CostLayerCategory)
            .InternalRecord<CostTakeState>(InventoryM2Streams.CostTakeCategory)
            .InternalRecord<CostLineState>(InventoryM2Streams.CostLineCategory)
            .InternalRecord<CogsAdjustmentState>(InventoryM2Streams.CogsAdjustmentCategory)
            .Projection<StockState>(InventoryStreams.StockCategory, InventoryFolds.Stock)
            .Projection<StockDocumentState>(InventoryStreams.DocumentCategory, InventoryFolds.Document)
            .Projection<MethodChangeState>(InventoryStreams.MethodChangeCategory, InventoryFolds.MethodChange)
            .Projection<LotCorrectionState>(InventoryStreams.LotCorrectionCategory, LotHandlers.CorrectionFold)
            .SyncProjection<StockReservationChanged, ReservationState>(InventoryM2Streams.ReservationCategory, InventoryFolds.ReservationKey, InventoryFolds.Reservation)
            .SyncProjection<StockMovementPosted, StockMovementRow>(InventoryStreams.MovementCategory, InventoryFolds.MovementKey, InventoryFolds.Movement)
            .SyncProjection<StockMovementPosted, StockDirectoryRow>(InventoryStreams.DirectoryCategory, InventoryFolds.DirectoryKey, InventoryFolds.Directory)
            .SyncProjection<StockMovementPosted, ItemMovedRow>(InventoryStreams.ItemMovedCategory, InventoryFolds.ItemMovedKey, InventoryFolds.ItemMoved)
            .SyncProjectionByKeys<StockLotState>(InventoryStreams.LotCategory, [typeof(StockMovementPosted), typeof(LotAttributesCorrected)], InventoryFolds.LotKeys, InventoryFolds.LotRow, keepVersions: true)
            .SyncProjectionByKeys<StockMovementPosted, StockSerialState>(InventoryStreams.SerialCategory, InventoryFolds.SerialKeys, InventoryFolds.Serial)
            .SyncProjectionByKeys<StockMovementPosted, StockOnHandState>(InventoryStreams.OnHandCategory, InventoryFolds.OnHandKeys, InventoryFolds.OnHand)
            .SyncProjectionByKeys<TraceEdgeRow>(InventoryTraceStreams.EdgeCategory, [typeof(StockMovementPosted), typeof(StockReceiptPosted)], TraceEdges.Keys, TraceEdges.Apply)
            .SyncProjectionByKeys<TraceDegreeRow>(InventoryTraceStreams.DegreeCategory, [typeof(StockMovementPosted)], TraceEdges.DegreeKeys, TraceEdges.ApplyDegree)
            .Projection<CostState>(InventoryStreams.CostCategory, CostFolds.Cost)
            .Projection<LateCostRuleState>(InventoryM3Streams.LateCostRuleCategory, LateCostRules.Fold)
            .SyncProjection<StockMovementPosted, LateCostLatestRow>(InventoryM3Streams.LateCostLatestCategory, LateCostRules.LatestKey, LateCostRules.Latest)
            .Projection<CostVersionState>(StandardCostStreams.CostVersionCategory, StandardCostHandlers.CostVersion)
            .Projection<StandardCostState>(StandardCostStreams.StandardCostCategory, StandardCostHandlers.StandardCost)
            .SyncProjectionByKeys<CostApplied, CostMovementRow>(InventoryStreams.CostMovementCategory, CostFolds.MovementKeys, CostFolds.Movement)
            .SyncProjectionByKeys<CostPostedRow>(CostCloseRows.PostedCategory, CostCloseRows.PostedEvents, CostCloseRows.PostedKeys, CostCloseRows.FoldPosted)
            .SyncProjectionByKeys<CostReachedRow>(CostCloseRows.ReachedCategory, CostCloseRows.ReachedEvents, CostCloseRows.ReachedKeys, CostCloseRows.FoldReached)
            .RecordProjection<CostInboxState, CostNotifiedRow>(CostCloseRows.NotifiedCategory, InventoryM2Streams.CostInboxCategory, CostCloseRows.NotifiedKeys, CostCloseRows.FoldNotified)
            .RecordProjection<InventoryPostingSetupState, InventoryAccountUsesRow>(InventoryStreams.AccountUsesCategory, InventoryStreams.PostingSetupCategory, PostingSetupHandlers.UsesKeys, PostingSetupHandlers.ApplyUses)
            .Handle<CreateItem>(ItemHandlers.Create)
            .Handle<UpdateItem>(ItemHandlers.Update)
            .Validate(new ItemHandlers.GenericRestoreGuard())
            .Handle<CreateLocation>(LocationHandlers.Create)
            .Handle<UpdateLocation>(LocationHandlers.Update)
            .Handle<SetInventoryPostingSetup>(PostingSetupHandlers.Set)
            .Handle<PostStockReceipt>(StockPosting.Receipt)
            .Handle<PostStockIssue>(StockPosting.Issue)
            .Handle<PostStockTransfer>(StockPosting.Transfer)
            .Handle<MoveStockBins>(StockPosting.MoveBins)
            .Handle<PostStockCount>(StockPosting.Count)
            .Handle<ReverseStockDocument>(StockPosting.Reverse)
            .Handle<AdjustCost>((command, reads) => CostAdjustment.Adjust(command, reads, _costing))
            .Handle<CorrectLotAttributes>(LotHandlers.Correct)
            .Handle<ChangeCostingMethod>(StockPosting.ChangeCostingMethod)
            .Handle<ReverseCostingMethodChange>(StockPosting.ReverseCostingMethodChange)
            .Handle<CreateCostVersion>(StandardCostHandlers.CreateVersion)
            .Handle<SetStandardCost>(StandardCostHandlers.Set)
            .Handle<ActivateStandardCost>(StandardCostHandlers.Activate)
            .Handle<SetLateCostRule>(LateCostRules.Set)
            .Provide(FinanceSlots.AccountUses, new PostingSetupHandlers.AccountUsesProvider())
            .Provide(InventorySlots.Registered, new InventoryRegisteredProvider())
            .Provide(InventorySlots.DocumentRecords, new StockDocumentRecordProvider())
            .Provide(PeriodSlots.CloseBlockers, new CostCloseBlockers())
            .Explain(new InventoryLineExplainer())
            .Explain(new CostLineExplainer());
        InventoryReads.Register(builder);
        LotReads.Register(builder);
        MethodChangeReads.Register(builder);
        CogsAdjustmentReads.Register(builder);
        LotTraceReads.Register(builder);
    }

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, HostedModuleContext context)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(context);
        InventoryServer.AddServices(services, context);
    }

    /// <inheritdoc />
    public void MapRoutes(IEndpointRouteBuilder routes) => ArgumentNullException.ThrowIfNull(routes);
}

/// <summary>
/// The costing's options (docs/specs/manufacturing.md, "Forwarding is paged"). Tests only: set once at registration through
/// <see cref="InventoryModule(CostingOptions)"/>, never a mutable static; the product never sets them.
/// </summary>
public sealed record CostingOptions
{
    /// <summary>
    /// A fixed number of names in which a batch passes late costs on, in place of the product's 2,500 names and at least 500; null (the
    /// default) is the product's. A short history then has as many pages as a long one. It takes about 10 names to get one line further.
    /// </summary>
    public int? PageBudget { get; init; }
}
