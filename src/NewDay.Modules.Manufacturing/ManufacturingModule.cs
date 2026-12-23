using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Host;
using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Modules.Manufacturing;

/// <summary>
/// The Manufacturing module (docs/specs/manufacturing.md, ADR 0034). Increment M1: work centers, overhead rules, BOMs and
/// routings with versions and certification, the production graph, the standard cost roll-up and the manufacturing
/// setup. Country-neutral; a localization module adds its pack's accounts and setups.
/// </summary>
public sealed class ManufacturingModule : IHostedModule
{
    /// <summary>The module name.</summary>
    public const string ModuleName = "manufacturing";

    private readonly ProductionReadOptions options;

    /// <summary>The module with the default read options.</summary>
    public ManufacturingModule()
        : this(new ProductionReadOptions())
    {
    }

    /// <summary>The module with the given read options (a test host lowers the reconciliation's bound).</summary>
    /// <param name="options">The production reads' options.</param>
    public ManufacturingModule(ProductionReadOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        this.options = options;
    }

    /// <summary>
    /// The module with the given read options and cycle settlement options, set at registration (docs/specs/manufacturing.md
    /// decision 99, "Test option"). For tests only; the product never sets the cycle settlement options.
    /// </summary>
    /// <param name="options">The production reads' options.</param>
    /// <param name="cycleSettlement">The cycle settlement's test options.</param>
    public ManufacturingModule(ProductionReadOptions options, CycleSettlementOptions cycleSettlement)
        : this(options)
    {
        ArgumentNullException.ThrowIfNull(cycleSettlement);
        CycleOptions = cycleSettlement;
    }

    /// <summary>The cycle settlement's options (#788): the defaults unless a test set them at registration.</summary>
    internal CycleSettlementOptions CycleOptions { get; } = new();

    /// <inheritdoc />
    public string Name => ModuleName;

    /// <inheritdoc />
    public void Register(IModuleBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.About(ModuleTexts.About(
            null,
            "Manufacturing",
            "Tootmine",
            "Work centers, overhead rules, bills of materials, routings and the standard cost roll-up.",
            "Töökeskused, üldkulureeglid, koosluse- ja marsruudiversioonid ning standardkulu arvutus."));
        builder
            .Event<NewDay.Modules.Inventory.CostCycleSettled>()
            .InternalRecord<NewDay.Modules.Inventory.CostCycleState>(NewDay.Modules.Inventory.InventoryM3bStreams.CostCycleCategory)
            .InternalRecord<NewDay.Modules.Inventory.CostCycleStreamState>(NewDay.Modules.Inventory.InventoryM3bStreams.CostCycleStreamCategory)
            .InternalRecord<NewDay.Modules.Inventory.CostCycleOrderRow>(NewDay.Modules.Inventory.InventoryM3bStreams.CostCycleOrderCategory)
            .InternalRecord<CostCycleLineState>(CycleSettlementStreams.LineCategory)
            .Projection<CostCycleLogState>(CycleSettlementStreams.LogCategory, CostCycleLogState.Fold)
            .RecordDirectory(CycleSettlementStreams.OrderDirectoryCategory, NewDay.Modules.Inventory.InventoryM3bStreams.CostCycleOrderCategory, CycleSettlementStreams.OrderGroup)
            .RecordDirectory(CycleSettlementStreams.CycleDirectoryCategory, NewDay.Modules.Inventory.InventoryM3bStreams.CostCycleCategory, CycleSettlementStreams.CompanyGroup)
            .RecordDirectory(CycleSettlementStreams.GraphDirectoryCategory, ManufacturingStreams.GraphItemCategory, CycleSettlementStreams.CompanyGroup)
            .Event<BomVersionSaved>()
            .Event<BomVersionCertified>()
            .Event<BomVersionClosed>()
            .Event<RoutingVersionSaved>()
            .Event<RoutingVersionCertified>()
            .Event<RoutingVersionClosed>()
            .Event<ProductionOrderCreated>()
            .Event<ProductionOrderChanged>()
            .Event<ProductionOrderReleased>()
            .Event<ProductionOrderCancelled>()
            .Event<ProductionOrderClosed>()
            .Event<ProductionOrderReopened>()
            .Event<ProductionPosted>()
            .Event<ProductionPostingReversed>()
            .Event<ProductionProgressReported>()
            .Event<ProductionCostApplied>()
            .Event<ProductionCostRowChanged>()
            .Event<ProductionVariancesSettled>()
            .Event<FixedOverheadSettled>()
            .Event<ProductionMaterialReserved>()
            .Event<ProductionReservationReleased>()
            .Event<ProductionSubcontractReceived>()
            .Event<ProductionSubcontractReceiptReversed>()
            .Event<ProductionSubcontractInvoiced>()
            .Record<WorkCenterState>(ManufacturingStreams.WorkCenterCategory)
            .Record<OverheadRuleState>(ManufacturingStreams.OverheadRuleCategory)
            .Record<ManufacturingPostingSetupState>(ManufacturingStreams.PostingSetupCategory)
            .Record<ManufacturingSettingsState>(ManufacturingStreams.SettingsCategory)
            .Record<ProductionGraphItemRow>(ManufacturingStreams.GraphItemCategory)
            .Record<BomWhereUsedState>(ManufacturingStreams.WhereUsedCategory)
            .Record<ProductionPostingState>(ProductionStreams.PostingCategory)
            .InternalRecord<ProductionMovementRow>(ProductionStreams.MovementCategory)
            .InternalRecord<ProductionPendingRow>(ProductionStreams.PendingCategory)
            .Projection<ProductionCostState>(ProductionStreams.CostCategory, (state, e) => e is ProductionCostRowChanged changed ? changed.Apply(state) : state)
            .InternalRecord<ProductionCostState>(ProductionStreams.LegacyCostCategory)
            .InternalRecord<FixedOverheadHoursRow>(ProductionStreamsM2.FixedOverheadHoursCategory)
            .InternalRecord<WorkCenterAbsorptionRow>(ProductionStreamsM2.AbsorptionCategory)
            .RecordDirectory(ProductionStreamsM2.FixedOverheadHoursDirectoryCategory, ProductionStreamsM2.FixedOverheadHoursCategory, MasterDataHandlers.CompanyPart)
            .Projection<ProductionOrderState>(ProductionStreams.OrderCategory, ProductionOrders.Fold)
            .Projection<ProductionCostLogState>(ProductionStreamsM2.CostLogCategory, ProductionCostLogState.Fold)
            .Projection<FixedOverheadSettlementState>(ProductionStreamsM2.FixedOverheadCategory, FixedOverheadSettlementState.Fold)
            .Projection<ProductionVarianceState>(ProductionStreamsM2.VarianceCategory, ProductionVarianceState.Fold)
            .InternalRecord<ProductionVariancePendingRow>(ProductionStreams.VariancePendingCategory)
            .ListIndex<ProductionVariancePendingRow>(
                ProductionStreamsM2.VariancePendingIndex,
                ProductionStreams.VariancePendingCategory,
                (stream, row) => row.Pending ? [new ListIndexEntry(ListKeys.Company(stream), row.OrderNo)] : [])
            .SyncProjectionByKeys<ProductionOpenRow>(ProductionCloseRows.OpenCategory, ProductionCloseRows.OpenEvents, ProductionCloseRows.OpenKeys, ProductionCloseRows.FoldOpen)
            .RecordProjection<NewDay.Modules.Inventory.CostInboxState, ProductionOrdersRow>(
                ProductionCloseRows.NotifiedCategory, NewDay.Modules.Inventory.InventoryM2Streams.CostInboxCategory, ProductionCloseRows.NotifiedKeys, ProductionCloseRows.FoldNotified)
            .RecordProjection<ProductionVariancePendingRow, ProductionOrdersRow>(
                ProductionCloseRows.UnsettledCategory, ProductionStreams.VariancePendingCategory, ProductionCloseRows.UnsettledKeys, ProductionCloseRows.FoldUnsettled)
            .RecordDirectory(ManufacturingStreams.OverheadRuleDirectoryCategory, ManufacturingStreams.OverheadRuleCategory, MasterDataHandlers.CompanyPart)
            .RecordProjection<ManufacturingPostingSetupState, ManufacturingAccountUsesRow>(
                ManufacturingStreams.AccountUsesCategory, ManufacturingStreams.PostingSetupCategory, MasterDataHandlers.UsesKeys, MasterDataHandlers.ApplyUses)
            .Projection<BomState>(ManufacturingStreams.BomCategory, BomHandlers.Fold)
            .Projection<RoutingState>(ManufacturingStreams.RoutingCategory, BomHandlers.Fold)
            .Handle<CreateWorkCenter>(MasterDataHandlers.CreateWorkCenter)
            .Handle<UpdateWorkCenter>(MasterDataHandlers.UpdateWorkCenter)
            .Handle<SetOverheadRule>(MasterDataHandlers.SetOverheadRule)
            .Handle<SetManufacturingPostingSetup>(MasterDataHandlers.SetPostingSetup)
            .Handle<SetManufacturingSettings>(MasterDataHandlers.SetSettings)
            .Handle<SaveBomVersion>(BomHandlers.SaveBomVersion)
            .Handle<CertifyBomVersion>(BomHandlers.CertifyBomVersion)
            .Handle<CloseBomVersion>(BomHandlers.CloseBomVersion)
            .Handle<SaveRoutingVersion>(BomHandlers.SaveRoutingVersion)
            .Handle<CertifyRoutingVersion>(BomHandlers.CertifyRoutingVersion)
            .Handle<CloseRoutingVersion>(BomHandlers.CloseRoutingVersion)
            .Handle<RollUpStandardCost>(RollUp.Handle)
            .Handle<CreateProductionOrder>(ProductionOrders.Create)
            .Handle<ChangeProductionOrder>(ProductionOrders.Change)
            .Handle<ReleaseProductionOrder>(ProductionOrders.Release)
            .Handle<CancelProductionOrder>(ProductionOrders.Cancel)
            .Handle<CloseProductionOrder>(ProductionOrders.Close)
            .Handle<ReopenProductionOrder>(ProductionOrders.Reopen)
            .Handle<ReportProductionProgress>(ProductionOrders.ReportProgress)
            .Handle<ReserveProductionMaterial>(Reservations.Reserve)
            .Handle<ReleaseProductionReservation>(Reservations.ReleaseReservation)
            .Handle<PostProductionConsumption>(ProductionPostings.Consumption)
            .Handle<PostProductionTime>(ProductionPostings.Time)
            .Handle<PostProductionOutput>(ProductionPostings.Output)
            .Handle<ReverseProductionPosting>(ProductionPostings.Reverse)
            .Handle<AdjustProductionCost>(ProductionCosting.Adjust)
            .Handle<SettleFixedOverhead>(FixedOverhead.Settle)
            .Handle<SettleProductionVariances>(ProductionVariances.Settle)
            .Handle<NewDay.Modules.Inventory.SettleCostCycle>((c, reads) => CycleSettlement.Settle(c, reads, CycleOptions))
            .Validate<NewDay.Modules.Inventory.UpdateItem>(new ProductionGraph.CycleMethodGuard())
            .Validate<NewDay.Modules.Inventory.ChangeCostingMethod>(new ProductionGraph.CycleMethodGuard())
            .Validate(new RestoreGuard())
            .Provide(FinanceSlots.AccountUses, new MasterDataHandlers.AccountUsesProvider())
            .Provide(ManufacturingSlots.Registered, new RegisteredProvider())

            // The material reservation rule (docs/specs/reservation-due-date-numbering-rules.md Model §1, ADR 0041): asked
            // per component line by release, reopen and a raising change; manufacturing.reserve-none is for an outside
            // allocator that sets reservations with production.reserve (decision 12).
            .DecisionRule(
                ManufacturingSlots.ReserveMaterial,
                ModuleTexts.Of("Material reservation", "Materjali reserveerimine"),
                ModuleTexts.Of(
                    "What a production order's component line reserves when the order is released, reopened or its quantity raised. Built-in: its planned lots first, then any lot, up to what is open and free.",
                    "Mida tootmistellimuse komponendirida reserveerib, kui tellimus väljastatakse, taasavatakse või selle kogust suurendatakse. Sisseehitatud reegel: esmalt plaanitud partiid, siis mis tahes partii, kuni avatud ja vaba koguseni."))
            .Rule(ManufacturingSlots.ReserveMaterial, ReserveNoneProvider.Definition, new ReserveNoneProvider())
            .Provide(PeriodSlots.CloseBlockers, new ProductionCloseBlockers())
            .Provide(NewDay.Modules.Inventory.InventorySlots.CycleMembers, new CycleMemberProvider())
            .Provide(NewDay.Modules.Inventory.InventorySlots.CyclePlans, new CyclePlanProvider(CycleOptions))
            .Provide(PeriodSlots.CloseBlockers, new CycleCloseBlockers(CycleOptions))
            .Explain(new ProductionLineExplainer())
            .Explain(new ReversalDifferenceExplainer())
            .Explain(new CycleLineExplainer());
        ManufacturingReads.Register(builder);
        CycleReads.Register(builder, CycleOptions);
        ProductionReads.Register(builder, options);
        ProductionOrderReads.Register(builder);
        ManufacturingListReads.Register(builder);
        Subcontracting.Register(builder);
    }

    /// <summary>
    /// Refuses the kernel's generic <c>record.restore-version</c> for records whose versions are append-only or derived
    /// (review ruling R4): production graph rows and where-used rows follow the BOM versions, a posting setup's WIP account
    /// is locked once set, and a work center's rate versions and an overhead rule's versions are append-only. Settings stay
    /// restorable.
    /// </summary>
    internal sealed class RestoreGuard : ICommandValidator<RestoreRecordVersion>
    {
        private static readonly string[] Categories =
        [
            ManufacturingStreams.GraphItemCategory,
            ManufacturingStreams.WhereUsedCategory,
            ManufacturingStreams.PostingSetupCategory,
            ManufacturingStreams.WorkCenterCategory,
            ManufacturingStreams.OverheadRuleCategory,
        ];

        public IEnumerable<TypedError> Validate(RestoreRecordVersion command, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(command);
            var category = Categories.FirstOrDefault(c => command.Record?.StartsWith(c + "/", StringComparison.Ordinal) == true);
            return category is null
                ? []
                :
                [
                    new TypedError(
                        ManufacturingErrors.RestoreNotAllowed,
                        $"Records of {category} are not set back to an earlier version; change them with their own commands.",
                        "record",
                        "manufacturing-records-append-only",
                        args: ErrorArgs.Of(("category", category))),
                ];
        }
    }

    private sealed class RegisteredProvider : IChainedProvider<CompanyId, bool>
    {
        public bool Provide(CompanyId request, bool previous, IReadContext reads) => true;
    }

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, HostedModuleContext context)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(context);
        ManufacturingServer.AddServices(services, context);
    }

    /// <inheritdoc />
    public void MapRoutes(IEndpointRouteBuilder routes) => ArgumentNullException.ThrowIfNull(routes);
}

/// <summary>The production reads' options (docs/specs/production-web.md, "production.wip-reconciliation").</summary>
public sealed record ProductionReadOptions
{
    /// <summary>At most this many explain pages of <see cref="ExplainRequest.MaxEntriesLimit"/> entries per WIP account.</summary>
    public int MaxLedgerPages { get; init; } = 1000;
}

/// <summary>
/// The cycle settlement's options (docs/specs/manufacturing.md, #788 amendment, decisions 98 and 99). Tests only: set once at
/// registration through <see cref="ManufacturingModule(ProductionReadOptions, CycleSettlementOptions)"/>, never a mutable
/// static; the product never sets them.
/// </summary>
public sealed record CycleSettlementOptions
{
    /// <summary>
    /// A fixed page budget in names that replaces the product's max(2,000 − base, 500) (decision 99, "Test option"); null
    /// (the default) is the product's budget. A page still covers at least one valued line.
    /// </summary>
    public int? PageBudget { get; init; }

    /// <summary>
    /// Build the cycle system with every line's current value read, as before #788 (MF339 compares it with decision 98's
    /// reads); false (the default) reads values only where they are inputs.
    /// </summary>
    public bool ReadAllLineValues { get; init; }
}

/// <summary>The provider slots of Manufacturing.</summary>
public static partial class ManufacturingSlots
{
    /// <summary>
    /// True when the manufacturing module is part of the system: it answers true, the default is false. A country pack
    /// skips its manufacturing setup steps without it.
    /// </summary>
    public static readonly ProviderSlot<CompanyId, bool> Registered =
        ProviderSlot.Chained<CompanyId, bool>("manufacturing.registered", _ => false);
}
