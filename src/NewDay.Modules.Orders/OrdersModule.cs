using NewDay.Kernel;
using NewDay.Modules.Finance;
using NewDay.Modules.Inventory;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;

namespace NewDay.Modules.Orders;

/// <summary>
/// The Orders module (docs/specs/orders.md, ADR 0033). O1 "procure to pay with stock": the order posting setup, purchase
/// orders with their versions, purchase receipts that post stock against goods received not invoiced (GRNI) and their
/// reversal, and the matching of purchase invoices to receipts through Purchasing's <see cref="PurchasingSlots.ReceiptMatch"/>
/// slot, with the price difference's share still on hand moved to stock. O2 "order to cash": sales orders with their
/// versions, shipments that take stock out at the average cost against shipped not invoiced (SNI) and their reversal,
/// the matching of sales invoices to shipments through Sales' <see cref="SalesSlots.ShipmentMatch"/> slot that moves the
/// cost from SNI to the cost of goods sold, and item availability. O3 "returns": returns to vendors (fixed to the receipt
/// line) credited by the vendor's credit memo, customer returns (a partial follows of the shipment line), and partial
/// credit memos of invoices matched to shipments.
/// Orders references Finance, Purchasing, Sales and Inventory; none of them references it. Country-neutral.
/// </summary>
public sealed class OrdersModule : IModule
{
    /// <summary>The module name.</summary>
    public const string ModuleName = "orders";

    /// <inheritdoc />
    public string Name => ModuleName;

    /// <inheritdoc />
    public void Register(IModuleBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.About(ModuleTexts.About(null, "Orders", "Tellimused", "Purchase and sales orders, receipts and shipments, and invoices matched to them.", "Ostu- ja müügitellimused, kauba vastuvõtud ja lähetused ning nendega seotud arved."));
        var price = new PurchaseOrderPriceDefaulter();
        var salesPrice = new SalesOrderPriceDefaulter();
        builder
            .Event<OrderPostingSetupSet>()
            .Event<PurchaseOrderCreated>()
            .Event<PurchaseOrderChanged>()
            .Event<PurchaseOrderIssued>()
            .Event<PurchaseOrderCancelled>()
            .Event<PurchaseOrderClosed>()
            .Event<PurchaseOrderReopened>()
            .Event<PurchaseOrderReceived>()
            .Event<PurchaseOrderReceiptReversed>()
            .Event<PurchaseReceiptPosted>()
            .Event<PurchaseReceiptReversed>()
            .Event<PurchaseReceiptInvoiced>()
            .Event<PurchaseReceiptInvoiceCredited>()
            .Event<PurchaseReceiptCharged>()
            .Event<SalesOrderCreated>()
            .Event<SalesOrderChanged>()
            .Event<SalesOrderReleased>()
            .Event<SalesOrderCancelled>()
            .Event<SalesOrderClosed>()
            .Event<SalesOrderReopened>()
            .Event<SalesOrderShipped>()
            .Event<SalesOrderShipmentReversed>()
            .Event<SalesShipmentPosted>()
            .Event<SalesShipmentReversed>()
            .Event<SalesShipmentInvoiced>()
            .Event<SalesShipmentInvoiceCredited>()
            .Event<PurchaseReturnShipmentPosted>()
            .Event<PurchaseReturnShipmentReversed>()
            .Event<PurchaseReturnShipmentCredited>()
            .Event<PurchaseReturnShipmentCreditReversed>()
            .Event<PurchaseReceiptReturnPosted>()
            .Event<PurchaseReceiptReturnReversed>()
            .Event<SalesReturnReceiptPosted>()
            .Event<SalesReturnReceiptReversed>()
            .Event<SalesReturnReceiptCredited>()
            .Event<SalesReturnReceiptCreditReversed>()
            .Event<SalesShipmentReturnPosted>()
            .Event<SalesShipmentReturnReversed>()
            .Projection<OrderPostingSetupState>(OrderStreams.PostingSetupCategory, OrderSetupHandlers.Apply)
            .SyncProjection<OrderPostingSetupSet, OrderAccountUsesRow>(OrderStreams.AccountUsesCategory, OrderSetupHandlers.UsesKey, OrderSetupHandlers.ApplyUses)
            .Projection<PurchaseOrderState>(OrderStreams.PurchaseOrderCategory, OrderFolds.Order)
            .Projection<PurchaseReceiptState>(OrderStreams.PurchaseReceiptCategory, OrderFolds.Receipt)
            .SyncProjection<PurchaseOrderInvoicedRow>(
                OrderStreams.PurchaseOrderInvoicedCategory,
                [typeof(PurchaseReceiptInvoiced), typeof(PurchaseReceiptInvoiceCredited)],
                OrderFolds.InvoicedKey,
                OrderFolds.Invoiced)
            .Projection<SalesOrderState>(OrderStreams.SalesOrderCategory, SalesOrderFolds.Order)
            .Projection<SalesShipmentState>(OrderStreams.SalesShipmentCategory, SalesOrderFolds.Shipment)
            .SyncProjection<SalesOrderInvoicedRow>(
                OrderStreams.SalesOrderInvoicedCategory,
                [typeof(SalesShipmentInvoiced), typeof(SalesShipmentInvoiceCredited)],
                SalesOrderFolds.InvoicedKey,
                SalesOrderFolds.Invoiced)
            .Projection<PurchaseReturnState>(OrderStreams.PurchaseReturnCategory, OrderFolds.PurchaseReturn)
            .Projection<SalesReturnState>(OrderStreams.SalesReturnCategory, SalesOrderFolds.SalesReturn)
            .Handle<SetOrderPostingSetup>(OrderSetupHandlers.Set)
            .Default<CreatePurchaseOrder>(price)
            .Default<ChangePurchaseOrder>(price)
            .Handle<CreatePurchaseOrder>(PurchaseOrderHandlers.Create)
            .Handle<ChangePurchaseOrder>(PurchaseOrderHandlers.Change)
            .Handle<IssuePurchaseOrder>(PurchaseOrderHandlers.Issue)
            .Handle<CancelPurchaseOrder>(PurchaseOrderHandlers.Cancel)
            .Handle<ClosePurchaseOrder>(PurchaseOrderHandlers.Close)
            .Handle<ReopenPurchaseOrder>(PurchaseOrderHandlers.Reopen)
            .Handle<PostPurchaseReceipt>(ReceiptHandlers.Post)
            .Handle<ReversePurchaseReceipt>(ReceiptHandlers.Reverse)
            .Contribute(new ReceiptMatching.InvoiceContributor())
            .Contribute(new ReceiptMatching.CreditMemoContributor())
            .Contribute(new ReceiptMatching.CreditMemoReversalContributor())
            .Default<CreateSalesOrder>(salesPrice)
            .Default<ChangeSalesOrder>(salesPrice)
            .Handle<CreateSalesOrder>(SalesOrderHandlers.Create)
            .Handle<ChangeSalesOrder>(SalesOrderHandlers.Change)
            .Handle<ReleaseSalesOrder>(SalesOrderHandlers.Release)
            .Handle<CancelSalesOrder>(SalesOrderHandlers.Cancel)
            .Handle<CloseSalesOrder>(SalesOrderHandlers.Close)
            .Handle<ReopenSalesOrder>(SalesOrderHandlers.Reopen)
            .Handle<PostSalesShipment>(ShipmentHandlers.Post)
            .Handle<ReverseSalesShipment>(ShipmentHandlers.Reverse)
            .Contribute(new ShipmentMatching.InvoiceContributor())
            .Contribute(new ShipmentMatching.CreditMemoContributor())
            .Contribute(new ShipmentMatching.CreditMemoReversalContributor())
            .Handle<PostPurchaseReturnShipment>(PurchaseReturnHandlers.Post)
            .Handle<ReversePurchaseReturnShipment>(PurchaseReturnHandlers.Reverse)
            .Contribute(new ReceiptMatching.StandaloneCreditMemoContributor())
            .Handle<PostSalesReturnReceipt>(SalesReturnHandlers.Post)
            .Handle<ReverseSalesReturnReceipt>(SalesReturnHandlers.Reverse)
            .Provide(FinanceSlots.AccountUses, new OrderSetupHandlers.AccountUsesProvider())
            .Provide(PurchasingSlots.ReceiptMatch, new ReceiptMatching.Provider())
            .Provide(SalesSlots.ShipmentMatch, new ShipmentMatching.Provider())
            .Provide(InventorySlots.DocumentSources, new ReceiptHandlers.DocumentSourceProvider())
            .Provide(InventorySlots.DocumentSources, new ShipmentHandlers.DocumentSourceProvider())
            .Provide(InventorySlots.DocumentSources, new PurchaseReturnHandlers.DocumentSourceProvider())
            .Provide(InventorySlots.DocumentSources, new SalesReturnHandlers.DocumentSourceProvider())
            .Provide(InventorySlots.DocumentRecords, new LedgerDocumentRecords())
            .Provide(InventorySlots.PartyNames, new TracePartyNames())
            .Provide(OrderSlots.Registered, new OrdersRegisteredProvider())
            .Explain(new OrderLineExplainer())

            // The price rules (docs/specs/price-rules.md, ADR 0041): asked by the order defaulters for a line without a price.
            .DecisionRule(
                OrderSlots.SalesPrice,
                ModuleTexts.Of("Sales price", "Müügihind"),
                ModuleTexts.Of(
                    "The unit price of a sales order line given without one. Built-in: none, so a price must be given.",
                    "Ilma hinnata antud müügitellimuse rea ühikuhind. Sisseehitatud reegel ei anna hinda, seega tuleb hind sisestada."))
            .DecisionRule(
                OrderSlots.PurchasePrice,
                ModuleTexts.Of("Purchase price", "Ostuhind"),
                ModuleTexts.Of(
                    "The unit price of a purchase order line given without one. Built-in: the unit cost on hand at the line's location, in the order currency.",
                    "Ilma hinnata antud ostutellimuse rea ühikuhind. Sisseehitatud reegel: rea lao keskmine ühikukulu tellimuse valuutas."));
        // Derived policy facts (docs/specs/policy-order-totals.md decision 10): order totals for conditions over them.
        OrderPolicyFacts.Register(builder);
        OrderReads.Register(builder);
        SalesOrderReads.Register(builder);
        OrderOperationsReads.Register(builder);
    }
}
