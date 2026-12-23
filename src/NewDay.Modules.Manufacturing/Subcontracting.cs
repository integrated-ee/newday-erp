using NewDay.Kernel;
using NewDay.Modules.Finance;
using NewDay.Modules.Inventory;
using NewDay.Modules.Orders;
using NewDay.Modules.Purchasing;

namespace NewDay.Modules.Manufacturing;

// Subcontracting (docs/specs/manufacturing.md section 14, increment M4, MF140–MF149, MF169, MF192, MF193, errata E43–E52,
// E65). A subcontract purchase order line names an operation of a released production order at a subcontract work center;
// Orders asks Manufacturing through purchase.subcontract-link whether it may, and Manufacturing's contributors append the
// order's rows and post its WIP when the receipt, its reversal, or an invoice or credit memo difference commits.

/// <summary>
/// A subcontract receipt line was appended to the order as a cost line (MF140, MF193), in the order stream
/// <c>production-order/{company}:{no}</c>. The order's operation counts it as done.
/// </summary>
/// <param name="OrderNo">The production order.</param>
/// <param name="OperationNo">The subcontract operation.</param>
/// <param name="ReceiptNo">The purchase receipt.</param>
/// <param name="ReceiptLineNo">The receipt line.</param>
/// <param name="PurchaseOrderNo">The purchase order.</param>
/// <param name="VendorId">The subcontractor.</param>
/// <param name="PostingDate">The receipt's date.</param>
/// <param name="Quantity">Units of the order's output received from the subcontractor.</param>
/// <param name="Value">The receipt line's value in the accounting currency: the WIP debit (subcontracting) and the GRNI credit.</param>
/// <param name="ForUnit">The unit the cost goes to, or null for the shared pool.</param>
/// <param name="MovementVersion">The production movement row the receipt wrote.</param>
[ContractName("production.subcontract-received")]
[Label("et", "Allhanketöö vastu võetud")]
public sealed record ProductionSubcontractReceived(
    [Label("en", "Production order"), Label("et", "Tootmistellimus")] string OrderNo,
    [Label("en", "Operation"), Label("et", "Operatsioon")] int OperationNo,
    [Label("en", "Receipt no."), Label("et", "Vastuvõtu nr")] string ReceiptNo,
    [Label("en", "Receipt line no."), Label("et", "Vastuvõtu rea nr")] int ReceiptLineNo,
    [Label("en", "Purchase order"), Label("et", "Ostutellimus")] string PurchaseOrderNo,
    [Label("en", "Subcontractor"), Label("et", "Alltöövõtja")] Guid VendorId,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev")] DateOnly PostingDate,
    [Label("en", "Quantity"), Label("et", "Kogus")] decimal Quantity,
    [Label("en", "Value"), Label("et", "Väärtus")] decimal Value,
    [Label("en", "For unit"), Label("et", "Ühikule")] ProductionUnit? ForUnit,
    [Label("en", "Production movement version"), Label("et", "Tootmisliikumise versioon")] long MovementVersion) : Event;

/// <summary>
/// A subcontract receipt line's reversal (<c>purchase.reverse-receipt</c>) took its cost line back out of the order
/// (MF146, erratum E48), in the order stream. The operation's done quantity falls by the line's quantity.
/// </summary>
/// <param name="OrderNo">The production order.</param>
/// <param name="OperationNo">The subcontract operation.</param>
/// <param name="ReceiptNo">The purchase receipt reversed.</param>
/// <param name="ReceiptLineNo">The receipt line.</param>
/// <param name="PostingDate">The reversal's date.</param>
/// <param name="Quantity">The quantity taken back (positive).</param>
/// <param name="Value">The value taken back (positive): the WIP credit and the GRNI debit.</param>
/// <param name="MovementVersion">The production movement row the reversal wrote.</param>
[ContractName("production.subcontract-receipt-reversed")]
[Label("et", "Allhanketöö vastuvõtt tühistatud")]
public sealed record ProductionSubcontractReceiptReversed(
    [Label("en", "Production order"), Label("et", "Tootmistellimus")] string OrderNo,
    [Label("en", "Operation"), Label("et", "Operatsioon")] int OperationNo,
    [Label("en", "Receipt no."), Label("et", "Vastuvõtu nr")] string ReceiptNo,
    [Label("en", "Receipt line no."), Label("et", "Vastuvõtu rea nr")] int ReceiptLineNo,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev")] DateOnly PostingDate,
    [Label("en", "Quantity"), Label("et", "Kogus")] decimal Quantity,
    [Label("en", "Value"), Label("et", "Väärtus")] decimal Value,
    [Label("en", "Production movement version"), Label("et", "Tootmisliikumise versioon")] long MovementVersion) : Event
{
    /// <summary>The unit the receipt's cost went to, or null for the shared pool (so the order's posted pools fold back).</summary>
    [Label("en", "For unit"), Label("et", "Ühikule")]
    public ProductionUnit? ForUnit { get; init; }
}

/// <summary>
/// The price difference of a purchase invoice (positive D = A − C) or credit memo (the invoice's D negated) on a subcontract
/// receipt line reached the order as a subcontracting cost line (MF142, MF143, erratum E65), in the order stream, open or
/// closed. Dated by the document.
/// </summary>
/// <param name="OrderNo">The production order.</param>
/// <param name="OperationNo">The subcontract operation.</param>
/// <param name="ReceiptNo">The purchase receipt matched.</param>
/// <param name="ReceiptLineNo">The receipt line.</param>
/// <param name="DocumentNo">The purchase invoice, credit memo or credit memo reversal.</param>
/// <param name="PostingDate">The document's posting date.</param>
/// <param name="Difference">The signed difference moved into WIP, in the accounting currency.</param>
/// <param name="ForUnit">The receipt line's unit, or null for the shared pool.</param>
/// <param name="MovementVersion">The production movement row the document wrote.</param>
[ContractName("production.subcontract-invoiced")]
[Label("et", "Allhanketöö hinnavahe")]
public sealed record ProductionSubcontractInvoiced(
    [Label("en", "Production order"), Label("et", "Tootmistellimus")] string OrderNo,
    [Label("en", "Operation"), Label("et", "Operatsioon")] int OperationNo,
    [Label("en", "Receipt no."), Label("et", "Vastuvõtu nr")] string ReceiptNo,
    [Label("en", "Receipt line no."), Label("et", "Vastuvõtu rea nr")] int ReceiptLineNo,
    [Label("en", "Document no."), Label("et", "Dokumendi nr")] string DocumentNo,
    [Label("en", "Posting date"), Label("et", "Kande kuupäev")] DateOnly PostingDate,
    [Label("en", "Difference"), Label("et", "Vahe")] decimal Difference,
    [Label("en", "For unit"), Label("et", "Ühikule")] ProductionUnit? ForUnit,
    [Label("en", "Production movement version"), Label("et", "Tootmisliikumise versioon")] long MovementVersion) : Event;

/// <summary>
/// A row of <c>production.subcontract-proposals</c> (MF148, erratum E49): a subcontract operation of a released order
/// with planned quantity not yet on a purchase order line, to prefill one.
/// </summary>
/// <param name="Id">The row id: <c>{orderNo}:{operationNo}</c>.</param>
/// <param name="OrderNo">The production order.</param>
/// <param name="ItemNo">The order's output item.</param>
/// <param name="OperationNo">The subcontract operation.</param>
/// <param name="WorkCenterCode">Its work center.</param>
/// <param name="VendorId">The work center's vendor.</param>
/// <param name="Quantity">The order's planned quantity less what subcontract lines of purchase orders not cancelled already order.</param>
/// <param name="UnitPrice">The operation's subcontract price on the order.</param>
public sealed record SubcontractProposalRow(
    [Hidden] string Id,
    [Label("en", "Production order"), Label("et", "Tootmistellimus"), Reference(ProductionReadNames.Order)] string OrderNo,
    [Label("en", "Item"), Label("et", "Kaup")] string ItemNo,
    [Label("en", "Operation"), Label("et", "Operatsioon")] int OperationNo,
    [Label("en", "Work center"), Label("et", "Töökeskus")] string WorkCenterCode,
    [Label("en", "Subcontractor"), Label("et", "Alltöövõtja"), Reference(PurchaseReadNames.Vendor)] Guid VendorId,
    [Label("en", "Quantity"), Label("et", "Kogus"), Scale(6)] decimal Quantity,
    [Label("en", "Unit price"), Label("et", "Ühiku hind"), Scale(6)] decimal UnitPrice);

/// <summary>Subcontracting: the link Orders asks, the contributors on purchase documents, and the proposals read.</summary>
internal static class Subcontracting
{
    private const string ProposalIndex = "manufacturing.subcontract-proposals";
    private const string OnOrderIndex = "manufacturing.subcontract-on-order";

    public static void Register(IModuleBuilder builder) => builder
        .Provide(OrderSlots.SubcontractLink, new LinkProvider())
        .Contribute<PostPurchaseReceipt>(new ReceiptContributor())
        .Contribute<ReversePurchaseReceipt>(new ReceiptReversalContributor())
        .Contribute<PostPurchaseInvoice>(new DifferenceContributor())
        .Contribute<PostPurchaseCreditMemo>(new DifferenceContributor())
        .Contribute<ReversePurchaseCreditMemo>(new DifferenceContributor())
        .ListIndex<ProductionOrderState>(ProposalIndex, ProductionStreams.OrderCategory, ProposalEntries)
        .ListIndex<PurchaseOrderState>(OnOrderIndex, OrderStreams.PurchaseOrderCategory, OnOrderEntries)
        .Query(QueryDefinition.For<SubcontractProposalRow>(ProductionReadNames.SubcontractProposals, ProductionReadNames.Order, ProposalsAsync));

    /// <summary>The order's unit as Manufacturing names it.</summary>
    internal static ProductionUnit? Unit(SubcontractUnit? unit) => unit is null ? null : new ProductionUnit(unit.ItemNo, unit.Lot, unit.Serial);

    // --- purchase.subcontract-link -----------------------------------------------------------------------------------------

    /// <summary>
    /// Answers <see cref="OrderSlots.SubcontractLink"/> (MF144, MF145, errata E44–E47): order lines need a released order and
    /// an operation at a subcontract work center of the order's vendor; receipts and their reversals an order not closed
    /// and a date not before its last row; a receipt's unit an output of the order with its tracking.
    /// </summary>
    internal sealed class LinkProvider : IChainedProvider<SubcontractLinkRequest, SubcontractLinkAnswer?>
    {
        public SubcontractLinkAnswer? Provide(SubcontractLinkRequest request, SubcontractLinkAnswer? previous, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(request);
            ArgumentNullException.ThrowIfNull(reads);
            var company = reads.Context.Company;

            // Chained: another provider's refusals stay, and Manufacturing's checks always run (review minor 2).
            var errors = new List<TypedError>(previous?.Errors ?? []);
            var links = new List<SubcontractLink>();
            var vendors = new HashSet<Guid>();
            var dated = new HashSet<string>(StringComparer.Ordinal);
            foreach (var line in request.Lines)
            {
                var at = $"lines[{line.Index}]";
                var order = ProductionOrders.Load(company, line.ProductionOrderNo, reads);
                if (order is null)
                {
                    errors.Add(At(ProductionOrders.NotFound(line.ProductionOrderNo), at + ".productionOrderNo"));
                    continue;
                }

                if (request.Purpose == SubcontractLinkPurpose.OrderLines)
                {
                    var operation = order.Operations.FirstOrDefault(o => o.OperationNo == line.OperationNo);
                    var center = operation is null ? null : reads.Get<WorkCenterState>(ManufacturingStreams.WorkCenter(company, operation.WorkCenterCode));
                    if (!line.VendorOnly)
                    {
                        if (order.Status != ProductionOrderStatus.Released)
                        {
                            errors.Add(At(ProductionOrders.NotReleased(order.No), at + ".productionOrderNo"));
                            continue;
                        }

                        if (center is not { Kind: WorkCenterKind.Subcontract })
                        {
                            errors.Add(new TypedError(
                                ProductionErrors.OperationNotSubcontracted,
                                operation is null
                                    ? $"{order.No} has no operation {line.OperationNo}."
                                    : $"Operation {line.OperationNo} of {order.No} is at {operation.WorkCenterCode}, which is not a subcontract work center.",
                                at + ".operationNo",
                                "operation-subcontracted",
                                args: ErrorArgs.Of(("order", order.No), ("operation", line.OperationNo.ToString(System.Globalization.CultureInfo.InvariantCulture)))));
                            continue;
                        }
                    }

                    if (center?.VendorId is { } vendor && vendor != request.VendorId)
                    {
                        if (vendors.Add(vendor))
                        {
                            errors.Add(new TypedError(
                                ProductionErrors.SubcontractVendorMismatch,
                                $"Operation {line.OperationNo} of {order.No} is subcontracted at {center.Code} to another vendor.",
                                "vendorId",
                                "subcontract-vendor",
                                args: ErrorArgs.Of(("vendor", vendor.ToString("D")), ("workCenter", center.Code))));
                        }

                        continue;
                    }
                }
                else
                {
                    if (order.Status == ProductionOrderStatus.Closed)
                    {
                        errors.Add(ProductionOrders.Closed(order.No, request.Field ?? at + ".productionOrderNo"));
                        continue;
                    }

                    if (order.Status != ProductionOrderStatus.Released || order.Setup is null)
                    {
                        errors.Add(At(ProductionOrders.NotReleased(order.No), request.Field ?? at + ".productionOrderNo"));
                        continue;
                    }

                    // Erratum E47: the receipt (or reversal) appends a row, so it may not go back before the order's last row.
                    if (ProductionOrders.CheckDate(order, request.Date, reads) is { } date)
                    {
                        if (dated.Add(date.Code))
                        {
                            errors.Add(date);
                        }

                        continue;
                    }

                    if (request.Purpose == SubcontractLinkPurpose.Receipt && Unit(line.ForUnit) is { } unit
                        && ProductionPostings.CheckUnit(company, order, unit, at, reads) is { } invalid)
                    {
                        errors.Add(invalid);
                        continue;
                    }
                }

                var group = order.ProductGroup ?? ManufacturingRules.Item(company, order.ItemNo, reads)?.ProductGroup ?? "";
                links.Add(new SubcontractLink(line.Index, order.ItemNo, group));
            }

            return errors.Count > 0 ? new SubcontractLinkAnswer([], errors) : new SubcontractLinkAnswer(links, []);
        }
    }

    /// <summary>The error on another field.</summary>
    private static TypedError At(TypedError error, string field) => new(error.Code, error.Message, field, error.Rule, error.Suggestion, error.Args);

    // --- the contributors --------------------------------------------------------------------------------------------------

    /// <summary>One subcontract line reaching an order: its row line, its event and its journal lines.</summary>
    private sealed record Piece(int OperationNo, decimal Quantity, decimal Value, ProductionUnit? Unit, Func<long, Event> Event, IReadOnlyList<JournalLine> Others);

    /// <summary>
    /// What reaches the orders: per order one movement row (version = the order's last + 1) holding a subcontracting line
    /// per piece, the pieces' events, the WIP lines with the order's reference, and the order's <c>production-pending</c>
    /// row; one journal entry for the document with the other lines.
    /// </summary>
    private static Contribution Build(string documentNo, DateOnly date, IReadOnlyList<(string Order, Piece Piece)> pieces, IReadContext reads)
    {
        if (pieces.Count == 0)
        {
            return Contribution.None;
        }

        var company = reads.Context.Company;
        var currency = ManufacturingRules.AccountingCurrency(reads);
        var events = new List<EmittedEvent>();
        var records = new List<RecordWrite>();
        var journal = new List<JournalLine>();
        foreach (var group in pieces.GroupBy(p => p.Order, StringComparer.Ordinal))
        {
            var order = ProductionOrders.Load(company, group.Key, reads);
            if (order?.Setup is not { } setup)
            {
                // The link checked the order when the document's lines were made; an order that is gone now cannot take them.
                return new Contribution([], [], [ProductionOrders.NotFound(group.Key)]);
            }

            var version = order.Movements + 1;
            var reference = new CostObjectRef(CostObjectKinds.ProductionOrder, order.No);
            var lines = group.Select((p, k) => new ProductionPostedLine(
                k + 1, null, null, p.Piece.OperationNo, null, p.Piece.Quantity, 0m, new CostElements(Subcontracting: p.Piece.Value), null, null, p.Piece.Unit)).ToArray();
            records.Add(new RecordWrite(
                ProductionStreams.Movement(company, order.No, version),
                new ProductionMovementRow(order.No, version, ProductionMovementKind.Subcontract, date, documentNo, lines)));
            records.Add(new RecordWrite(ProductionStreams.Pending(company, order.No), new ProductionPendingRow(order.No, true)));
            foreach (var (_, piece) in group)
            {
                events.Add(new EmittedEvent(ProductionStreams.Order(company, order.No), piece.Event(version)));
                journal.Add(ProductionPostings.Line(setup.WipAccount, piece.Value, reference, documentNo, PostingSetup.AccountName(company, setup.WipAccount, reads), currency));
                journal.AddRange(piece.Others);
            }
        }

        var posted = journal.Where(l => l.Amount.Amount != 0m).ToArray();
        return new Contribution(events, posted.Length == 0 ? [] : [new JournalEntry(date, posted, documentNo)], []) { Records = records };
    }

    /// <summary>The by-nature pair of subcontract services (decision 73): the services account debit, capitalisation credit; none without a capitalisation account.</summary>
    private static IEnumerable<JournalLine> Pair(string services, decimal amount, string documentNo, Currency currency, IReadContext reads)
    {
        var company = reads.Context.Company;
        if (reads.Get<ManufacturingSettingsState>(ManufacturingStreams.Settings(company))?.CapitalisationAccount is not { } capitalisation || amount == 0m)
        {
            yield break;
        }

        yield return new JournalLine(services, new Money(amount, currency), Dimensions.None, Description: $"{documentNo} {PostingSetup.AccountName(company, services, reads)}");
        yield return new JournalLine(capitalisation, new Money(-amount, currency), Dimensions.None, Description: $"{documentNo} {PostingSetup.AccountName(company, capitalisation, reads)}");
    }

    /// <summary>The services (price-difference) account of a product group's order posting setup.</summary>
    private static string? Services(CompanyId company, string productGroup, IReadContext reads) =>
        reads.Get<OrderPostingSetupState>(OrderStreams.PostingSetup(company, productGroup))?.PriceDifferenceAccount;

    /// <summary>The GRNI line of a receipt line (signed), in the accounting currency with the source amount when foreign.</summary>
    private static JournalLine Grni(PurchaseReceiptPostedLine line, decimal sign, Guid vendorId, string documentNo, Currency currency, IReadContext reads)
    {
        var company = reads.Context.Company;
        Money? source = null;
        if (!string.Equals(line.Currency, currency.Code, StringComparison.Ordinal))
        {
            var decimals = OrderCurrencies.Decimals(company, line.Currency, currency, reads)
                ?? throw new InvalidOperationException($"Receipt line {line.LineNo} is in {line.Currency}, which the company does not have.");
            source = new Money(sign * line.SourceValue, new Currency(line.Currency, decimals));
        }

        return new JournalLine(
            line.GrniAccount,
            new Money(sign * line.Value, currency),
            line.GrniDimensions,
            SourceAmount: source,
            Description: $"{documentNo} {PostingSetup.AccountName(company, line.GrniAccount, reads)}",
            Party: PurchaseStreams.Party(vendorId));
    }

    /// <summary>
    /// <c>purchase.post-receipt</c> (MF140): each subcontract line puts its value into the order's WIP against the receipt's
    /// GRNI with the vendor, appends its row and counts as done on the operation.
    /// </summary>
    internal sealed class ReceiptContributor : IContributor<PostPurchaseReceipt>
    {
        public Contribution Contribute(PostPurchaseReceipt command, Decision decision, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(decision);
            ArgumentNullException.ThrowIfNull(reads);
            if (decision.Events.Select(e => e.Event).OfType<PurchaseReceiptPosted>().FirstOrDefault() is not { } receipt)
            {
                return Contribution.None;
            }

            var company = reads.Context.Company;
            var currency = ManufacturingRules.AccountingCurrency(reads);
            var pieces = new List<(string, Piece)>();
            foreach (var line in receipt.Lines.Where(l => l.Kind == PurchaseOrderLineKind.Subcontract))
            {
                var unit = Unit(line.ForUnit);
                var others = new List<JournalLine> { Grni(line, -1m, receipt.VendorId, receipt.No, currency, reads) };
                if (Services(company, line.ProductGroup, reads) is { } services)
                {
                    others.AddRange(Pair(services, line.Value, receipt.No, currency, reads));
                }

                pieces.Add((line.ProductionOrderNo!, new Piece(
                    line.OperationNo!.Value,
                    line.Quantity,
                    line.Value,
                    unit,
                    version => new ProductionSubcontractReceived(line.ProductionOrderNo!, line.OperationNo!.Value, receipt.No, line.LineNo, receipt.OrderNo, receipt.VendorId, receipt.PostingDate, line.Quantity, line.Value, unit, version),
                    others)));
            }

            return Build(receipt.No, receipt.PostingDate, pieces, reads);
        }
    }

    /// <summary><c>purchase.reverse-receipt</c> (MF146): the exact opposite of the receipt's subcontract lines, dated by the reversal.</summary>
    internal sealed class ReceiptReversalContributor : IContributor<ReversePurchaseReceipt>
    {
        public Contribution Contribute(ReversePurchaseReceipt command, Decision decision, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(command);
            ArgumentNullException.ThrowIfNull(decision);
            ArgumentNullException.ThrowIfNull(reads);
            if (decision.Events.Select(e => e.Event).OfType<PurchaseReceiptReversed>().FirstOrDefault() is not { } reversed)
            {
                return Contribution.None;
            }

            var company = reads.Context.Company;
            var receipt = reads.Get<PurchaseReceiptState>(OrderStreams.PurchaseReceipt(company, reversed.ReceiptNo));
            if (receipt is null)
            {
                return Contribution.None;
            }

            var currency = ManufacturingRules.AccountingCurrency(reads);
            var pieces = new List<(string, Piece)>();
            foreach (var line in receipt.Lines.Select(l => l.Line).Where(l => l.Kind == PurchaseOrderLineKind.Subcontract))
            {
                var unit = Unit(line.ForUnit);
                var others = new List<JournalLine> { Grni(line, 1m, receipt.VendorId, receipt.No, currency, reads) };
                if (Services(company, line.ProductGroup, reads) is { } services)
                {
                    others.AddRange(Pair(services, -line.Value, receipt.No, currency, reads));
                }

                pieces.Add((line.ProductionOrderNo!, new Piece(
                    line.OperationNo!.Value,
                    -line.Quantity,
                    -line.Value,
                    unit,
                    version => new ProductionSubcontractReceiptReversed(line.ProductionOrderNo!, line.OperationNo!.Value, receipt.No, line.LineNo, reversed.PostingDate, line.Quantity, line.Value, version) { ForUnit = unit },
                    others)));
            }

            return Build(receipt.No, reversed.PostingDate, pieces, reads);
        }
    }

    /// <summary>
    /// <c>purchase.post-invoice</c>, <c>purchase.post-credit-memo</c> and <c>purchase.reverse-credit-memo</c> (MF142, MF143):
    /// the price difference D that Purchasing posted on the price-difference account for a subcontract receipt line moves
    /// into the order's WIP, open or closed, with the vendor on the price-difference line (erratum E50). A credit memo
    /// moves the invoice's D back out. Runs after Orders' matching contributors, whose receipt events it reads.
    /// </summary>
    internal sealed class DifferenceContributor : IContributor<PostPurchaseInvoice>, IContributor<PostPurchaseCreditMemo>, IContributor<ReversePurchaseCreditMemo>
    {
        public Contribution Contribute(PostPurchaseInvoice command, Decision decision, IReadContext reads) => Contribute(decision, reads);

        public Contribution Contribute(PostPurchaseCreditMemo command, Decision decision, IReadContext reads) => Contribute(decision, reads);

        public Contribution Contribute(ReversePurchaseCreditMemo command, Decision decision, IReadContext reads) => Contribute(decision, reads);

        private static Contribution Contribute(Decision decision, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(decision);
            ArgumentNullException.ThrowIfNull(reads);
            var takes = new List<(string ReceiptNo, string DocumentNo, DateOnly Date, ReceiptInvoicedLine Line, decimal Sign)>();
            foreach (var e in decision.Events.Select(e => e.Event))
            {
                switch (e)
                {
                    case PurchaseReceiptInvoiced invoiced:
                        takes.AddRange(invoiced.Lines.Select(l => (invoiced.ReceiptNo, invoiced.InvoiceNo, invoiced.PostingDate, l, 1m)));
                        break;
                    case PurchaseReceiptInvoiceCredited credited:
                        takes.AddRange(credited.Lines.Select(l => (credited.ReceiptNo, credited.CreditMemoNo, credited.PostingDate, l, -1m)));
                        break;
                }
            }

            var company = reads.Context.Company;
            Matched(decision, takes, reads);
            var currency = ManufacturingRules.AccountingCurrency(reads);
            var pieces = new List<(string, Piece)>();
            string? documentNo = null;
            DateOnly date = default;
            foreach (var take in takes.Where(t => t.Line.Difference != 0m))
            {
                var receipt = reads.Get<PurchaseReceiptState>(OrderStreams.PurchaseReceipt(company, take.ReceiptNo));
                if (receipt?.Line(take.Line.LineNo)?.Line is not { Kind: PurchaseOrderLineKind.Subcontract } line)
                {
                    continue;
                }

                documentNo = take.DocumentNo;
                date = take.Date;
                var difference = take.Sign * take.Line.Difference;
                var unit = Unit(line.ForUnit);
                var others = new List<JournalLine>();
                if (Services(company, line.ProductGroup, reads) is { } services)
                {
                    others.Add(new JournalLine(
                        services,
                        new Money(-difference, currency),
                        line.GrniDimensions,
                        Description: $"{take.DocumentNo} {PostingSetup.AccountName(company, services, reads)}",
                        Party: PurchaseStreams.Party(receipt.VendorId)));
                    others.AddRange(Pair(services, difference, take.DocumentNo, currency, reads));
                }

                pieces.Add((line.ProductionOrderNo!, new Piece(
                    line.OperationNo!.Value,
                    0m,
                    difference,
                    unit,
                    version => new ProductionSubcontractInvoiced(line.ProductionOrderNo!, line.OperationNo!.Value, receipt.No, line.LineNo, take.DocumentNo, take.Date, difference, unit, version),
                    others)));
            }

            return documentNo is null ? Contribution.None : Build(documentNo, date, pieces, reads);
        }
    }

    /// <summary>
    /// Every subcontract receipt line the posted document matched with a difference must have reached this contributor as a
    /// take in Orders' receipt events: Orders' contributors run before Manufacturing's (the module order in
    /// <c>Distribution</c>). Otherwise the difference would stay on the price-difference account unseen (review minor 1).
    /// </summary>
    private static void Matched(Decision decision, IReadOnlyList<(string ReceiptNo, string DocumentNo, DateOnly Date, ReceiptInvoicedLine Line, decimal Sign)> takes, IReadContext reads)
    {
        var company = reads.Context.Company;
        var lines = decision.Events.Select(e => e.Event).SelectMany(e => e switch
        {
            PurchaseInvoicePosted invoice => invoice.Lines,
            PurchaseCreditMemoPosted memo => memo.Lines,
            _ => [],
        });
        foreach (var match in lines.Select(l => l.Receipt).OfType<PostedReceiptMatch>().Where(m => !m.IsReturn && !m.IsCharge && m.Difference != 0m))
        {
            if (reads.Get<PurchaseReceiptState>(OrderStreams.PurchaseReceipt(company, match.ReceiptNo))?.Line(match.LineNo)?.Line is { Kind: PurchaseOrderLineKind.Subcontract }
                && !takes.Any(t => t.ReceiptNo == match.ReceiptNo && t.Line.LineNo == match.LineNo))
            {
                throw new InvalidOperationException(
                    $"Subcontract receipt line {match.ReceiptNo}:{match.LineNo} was matched with a difference but Orders recorded no take of it; Orders' contributors must run before Manufacturing's.");
            }
        }
    }

    // --- production.subcontract-proposals ----------------------------------------------------------------------------------

    /// <summary>A released order's operations with a subcontract price, one entry each (the read checks the work center).</summary>
    private static IReadOnlyList<ListIndexEntry> ProposalEntries(StreamId stream, ProductionOrderState order) =>
        order.Status != ProductionOrderStatus.Released
            ? []
            : [.. order.Operations.Where(o => o.SubcontractPrice is not null).Select(o => new ListIndexEntry(ListKeys.Company(stream), ListKeys.Join(ListKeys.Number(order.No), ListKeys.Number(o.OperationNo.ToString(System.Globalization.CultureInfo.InvariantCulture)))))];

    /// <summary>A purchase order not cancelled, once per production order its subcontract lines name.</summary>
    private static IReadOnlyList<ListIndexEntry> OnOrderEntries(StreamId stream, PurchaseOrderState order) =>
        order.Status == PurchaseOrderStatus.Cancelled
            ? []
            : [.. order.Lines.Select(l => l.Line).Where(l => l.Kind == PurchaseOrderLineKind.Subcontract && l.ProductionOrderNo is not null)
                .Select(l => l.ProductionOrderNo!).Distinct(StringComparer.Ordinal)
                .Select(no => new ListIndexEntry(OnOrderPartition(ListKeys.Company(stream), no), ListKeys.Number(order.No)))];

    private static string OnOrderPartition(string company, string productionOrderNo) => ListKeys.Filter(company, "production-order", productionOrderNo);

    /// <summary>What subcontract lines of purchase orders not cancelled order of an operation: O(purchase orders naming the order).</summary>
    private static async Task<decimal> OnOrderAsync(ReadScope scope, string productionOrderNo, int operationNo, CancellationToken ct)
    {
        var partition = OnOrderPartition(ListKeys.Company(scope.Company), productionOrderNo);
        var total = 0m;
        ListIndexCursor? after = null;
        while (true)
        {
            var page = await scope.State.ListIndexAsync(scope.Tenant, new ListIndexRead(OnOrderIndex, partition, 200) { After = after }, ct).ConfigureAwait(false);
            foreach (var row in page)
            {
                if (row.Row.State is PurchaseOrderState { Status: not PurchaseOrderStatus.Cancelled } po)
                {
                    total += po.Lines.Select(l => l.Line)
                        .Where(l => l.Kind == PurchaseOrderLineKind.Subcontract && l.ProductionOrderNo == productionOrderNo && l.OperationNo == operationNo)
                        .Sum(l => l.Quantity);
                }
            }

            if (page.Count < 200)
            {
                return total;
            }

            after = page[^1].Cursor;
        }
    }

    private static async Task<QueryPage> ProposalsAsync(ReadScope scope, QueryRequest request, CancellationToken ct)
    {
        var page = await scope.PageAsync(request, ProposalIndex, new ListIndexScan(ListKeys.Company(scope.Company), false), ct).ConfigureAwait(false);
        var rows = new List<object>();
        for (var i = 0; i < page.Rows.Count; i++)
        {
            var order = (ProductionOrderState)page.Rows[i].State;
            var key = i < page.SortKeys.Count ? page.SortKeys[i] : "";
            foreach (var operation in order.Operations.Where(o => o.SubcontractPrice is not null && (key.Length == 0 || key == ListKeys.Join(ListKeys.Number(order.No), ListKeys.Number(o.OperationNo.ToString(System.Globalization.CultureInfo.InvariantCulture))))))
            {
                if ((await scope.State.GetStateAsync(scope.Tenant, ManufacturingStreams.WorkCenter(scope.Company, operation.WorkCenterCode), ct).ConfigureAwait(false))?.State
                    is not WorkCenterState { Kind: WorkCenterKind.Subcontract, VendorId: { } vendor })
                {
                    continue;
                }

                var quantity = order.Quantity - await OnOrderAsync(scope, order.No, operation.OperationNo, ct).ConfigureAwait(false);
                if (quantity > 0m)
                {
                    rows.Add(new SubcontractProposalRow(
                        FormattableString.Invariant($"{order.No}:{operation.OperationNo}"),
                        order.No,
                        order.ItemNo,
                        operation.OperationNo,
                        operation.WorkCenterCode,
                        vendor,
                        quantity,
                        operation.SubcontractPrice!.Value));
                }
            }
        }

        return new QueryPage(rows, page.Next);
    }
}
