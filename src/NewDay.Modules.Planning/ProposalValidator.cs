using System.Globalization;
using NewDay.Kernel;
using NewDay.Modules.Finance;
using NewDay.Modules.Inventory;
using NewDay.Modules.Manufacturing;
using NewDay.Modules.Orders;
using NewDay.Modules.Purchasing;

namespace NewDay.Modules.Planning;

/// <summary>What the save validator keeps of a list of proposals: the stored proposals, the skipped ones and the follow-up count.</summary>
/// <param name="Proposals">The proposals to store, in the order given, with the figures the validator computed.</param>
/// <param name="Skipped">The proposals left out (no vendor, or a cut proposal that draws only on such a purchase).</param>
/// <param name="FollowUps">Production proposals + purchase groups (vendor, currency, order date) of the stored proposals.</param>
internal sealed record ValidatedProposals(IReadOnlyList<SavedProposal> Proposals, IReadOnlyList<SkippedProposal> Skipped, int FollowUps);

/// <summary>
/// The save validator of <c>planning.save-proposals</c> (docs/specs/planning.md "Proposal sets and acceptance (P3)"): it
/// checks each proposal against master data, the lots, receipts and purchase proposals its cuts draw on, and the cutting
/// pattern of its BOM alternative, and computes the figures the plan read shows for a cut proposal (the same rules as
/// <see cref="Planner"/>'s cut step). Pure: it reads only through <see cref="IReadContext"/>. The set record runs it again
/// over a set without a basis (planning-extensions decision 11).
/// </summary>
internal static class ProposalValidator
{
    /// <summary>The most follow-ups a set may need (production proposals + purchase groups).</summary>
    public const int MaxFollowUps = 249;

    /// <summary>The most proposals one save takes.</summary>
    public const int MaxProposals = 500;

    /// <summary>The longest proposal id (PE48): <c>PLN-n/{id}</c> stays within the 50 characters of a sourceRef.</summary>
    public const int MaxProposalIdLength = 30;

    /// <summary>True when <paramref name="id"/> is 1–30 characters of <c>[A-Za-z0-9._-]</c> (PE48).</summary>
    internal static bool IsProposalId(string? id) => id is { Length: <= MaxProposalIdLength } && ProposalHandlers.IsId(id);

    /// <summary>The skip reason of a purchase without a vendor.</summary>
    public const string NoVendor = "no-vendor";

    /// <summary>The skip reason of a cut proposal whose cuts all draw on skipped purchases.</summary>
    public const string DependsOnSkipped = "depends-on-skipped";

    private static readonly string SaveName = PlanningHandlers.Name<SaveProposals>();

    private static decimal Round2(decimal value) => decimal.Round(value, 2, MidpointRounding.AwayFromZero);

    private static decimal Round3(decimal value) => decimal.Round(value, 3, MidpointRounding.AwayFromZero);

    private static decimal Round6(decimal value) => decimal.Round(value, 6, MidpointRounding.AwayFromZero);

    /// <summary>A number as error text: invariant, without trailing zeros (erratum PXE4).</summary>
    internal static string Number(decimal value) => (value / 1.000000000000000000000000000000000m).ToString(CultureInfo.InvariantCulture);

    private static bool Whole(decimal value) => value > 0m && value == decimal.Truncate(value);

    /// <summary>
    /// Validates <paramref name="proposals"/> for a set at <paramref name="location"/> planned on <paramref name="asOf"/>.
    /// Returns the stored proposals and skips, and every refusal (empty when the proposals can be saved).
    /// </summary>
    public static (ValidatedProposals Result, IReadOnlyList<TypedError> Errors) Validate(
        string location,
        DateOnly asOf,
        IReadOnlyList<ProposalInput> proposals,
        IReadContext reads)
    {
        var run = new Run(reads, location, asOf, proposals);
        return run.Validate();
    }

    /// <summary>The stored proposal <paramref name="p"/> as the input that would save it again (the re-check of a set without a basis).</summary>
    public static ProposalInput ToInput(SavedProposal p) => (p.Kind == ProposalKind.Purchase
        ? new ProposalInput(p.Id, p.Kind, p.ItemNo, p.DueDate, Quantity: p.Quantity, OrderDate: p.OrderDate, VendorId: p.VendorId, UnitPrice: p.UnitPrice, Currency: p.Currency)
        : new ProposalInput(
            p.Id,
            p.Kind,
            p.ItemNo,
            p.DueDate,
            Quantity: p.Batches is null ? p.Quantity : null,
            Batches: p.Batches,
            StartDate: p.StartDate,
            BomAlternative: p.BomAlternative,
            Cuts: p.Cuts.Count == 0 ? null : [.. p.Cuts.Select(ToCut)]))
        with { ChangesOrder = p.ChangesOrder, ChangesLine = p.ChangesLine, OrderVersion = p.OrderVersion, QuantityBefore = p.QuantityBefore };

    /// <summary>A cut of a plan read or a stored set as the input that names its one source (erratum PE40).</summary>
    public static ProposalCutInput ToCut(ProposalCut c) => new(
        c.Batches,
        Lot: c.ProposalId is null && c.OrderNo is null ? c.Lot : null,
        Receipt: c.OrderNo is { } order && c.LineNo is { } line ? new CutReceipt(order, line) : null,
        PurchaseProposal: c.ProposalId);

    /// <summary>A plan row of <c>planning.proposals</c> as the input the web's <i>Save proposals</i> sends (erratum PE40).</summary>
    /// <remarks>
    /// A purchase proposal is sent without its price: the read's price is the sourcing default, which the save fills itself
    /// and marks <see cref="SavedProposal.PriceDefaulted"/> (price-rules decision 14).
    /// </remarks>
    public static ProposalInput ToInput(ProposalRow row) => (row.Kind == ProposalKind.Purchase
        ? new ProposalInput(row.Id, row.Kind, row.ItemNo, row.DueDate, Quantity: row.Quantity, OrderDate: row.OrderDate, VendorId: row.VendorId, Currency: row.Currency)
        : new ProposalInput(
            row.Id,
            row.Kind,
            row.ItemNo,
            row.DueDate,
            Quantity: row.Batches is null ? row.Quantity : null,
            Batches: row.Batches,
            StartDate: row.StartDate,
            BomAlternative: row.Alternative,
            Cuts: row.Cuts.Count == 0 ? null : [.. row.Cuts.Select(ToCut)]))
        with { ChangesOrder = row.ChangesOrder, ChangesLine = row.ChangesLine, OrderVersion = row.OrderVersion, QuantityBefore = row.QuantityBefore };

    /// <summary>
    /// The follow-ups of stored proposals: one per production proposal (new and change), one per purchase group of new
    /// proposals and one per purchase order that change proposals change (C1).
    /// </summary>
    public static int FollowUpCount(IEnumerable<SavedProposal> proposals)
    {
        var list = proposals.ToArray();
        return list.Count(p => p.Kind == ProposalKind.Production)
            + list.Where(p => p.Kind == ProposalKind.Purchase && p.ChangesOrder is null).Select(p => (p.VendorId, p.Currency, p.OrderDate)).Distinct().Count()
            + list.Where(p => p.Kind == ProposalKind.Purchase && p.ChangesOrder is not null).Select(p => p.ChangesOrder).Distinct(StringComparer.Ordinal).Count();
    }

    /// <summary>A pattern on its BOM version: ℓ (with scrap), the geometric length, output per batch, by-product value and run cost per batch.</summary>
    private sealed record CutOption(CutPatternState Pattern, decimal Ell, decimal Geometric, decimal N, decimal ByProduct, decimal Operation);

    /// <summary>A purchase proposal of the set as a cut sees it: its item, quantity and unit cost in base currency (null when unknown).</summary>
    private sealed record PurchaseSupply(string ItemNo, decimal Quantity, decimal? Cost);

    /// <summary>One validation: the reads, the lengths the set's cuts used so far, and the errors.</summary>
    private sealed class Run(IReadContext reads, string location, DateOnly asOf, IReadOnlyList<ProposalInput> proposals)
    {
        private readonly CompanyId company = reads.Context.Company;
        private readonly List<TypedError> errors = [];
        private readonly Dictionary<(string Item, string Lot), decimal> lotUsed = [];
        private readonly Dictionary<(string Order, int Line), decimal> receiptUsed = [];
        private readonly Dictionary<string, decimal> purchaseUsed = new(StringComparer.Ordinal);

        // Each stored cut's source: its length is left after every cut of the set on it (as the read's), set once all are counted.
        private readonly Dictionary<ProposalCut, Func<ProposalCut>> finals = new(ReferenceEqualityComparer.Instance);
        private readonly Dictionary<string, decimal?> purchaseCost = new(StringComparer.Ordinal);
        private IReadOnlyList<CutPatternState>? allPatterns;

        // C1: the orders (production) and order lines (purchase) a change proposal of the set changes, with its id.
        private readonly Dictionary<(ProposalKind Kind, string Order, int? Line), string> changed = [];

        public (ValidatedProposals Result, IReadOnlyList<TypedError> Errors) Validate()
        {
            var list = proposals ?? [];
            if (list.Count > MaxProposals)
            {
                // The cap comes first: a set over it is refused before any proposal is read (PE51).
                errors.Add(new TypedError(
                    PlanningErrors.ProposalSetTooLarge,
                    $"The set has {list.Count} proposals; at most {MaxProposals} are saved at once.",
                    "proposals",
                    "proposal-set-size",
                    new SuggestedCommand(SaveName, "Split the proposals into smaller sets."),
                    ErrorArgs.Of(("proposals", list.Count.ToString(CultureInfo.InvariantCulture)), ("max", MaxProposals.ToString(CultureInfo.InvariantCulture)))));
                return (new ValidatedProposals([], [], 0), errors);
            }

            var skipped = Skips(list);
            var saved = new List<SavedProposal>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            for (var i = 0; i < list.Count; i++)
            {
                var p = list[i];
                if (p is null)
                {
                    errors.Add(Error(PlanningErrors.ProposalsRequired, "A proposal is empty.", $"proposals[{i}]", "proposal-given", "Remove the empty proposal."));
                    continue;
                }

                if (!IsProposalId(p.Id))
                {
                    // PE48: the id becomes part of the order's sourceRef (PLN-n/{id}, at most 50) and names the proposal on accept.
                    errors.Add(new TypedError(
                        PlanningErrors.ProposalIdInvalid,
                        $"A proposal id is 1 to {MaxProposalIdLength} letters, digits, '.', '_' or '-'.",
                        $"proposals[{i.ToString(CultureInfo.InvariantCulture)}].id",
                        "proposal-id-format",
                        new SuggestedCommand(SaveName, "Give the proposal a shorter id of letters, digits, '.', '_' or '-'."),
                        ErrorArgs.Of(("max", MaxProposalIdLength.ToString(CultureInfo.InvariantCulture)))));
                    continue;
                }

                if (!seen.Add(p.Id ?? ""))
                {
                    errors.Add(Error(PlanningErrors.ProposalDuplicateId, $"Two proposals have the id '{p.Id}'.", $"proposals[{i}].id", "proposal-id-unique", "Give each proposal its own id."));
                    continue;
                }

                if (skipped.ContainsKey(p.Id ?? ""))
                {
                    continue;
                }

                var stored = p.ChangesOrder is not null ? Change(p, i)
                    : p.Kind == ProposalKind.Purchase ? Purchase(p, i)
                    : Production(p, i, skipped);
                if (stored is not null)
                {
                    saved.Add(stored);
                }
            }

            var skips = list
                .Select((p, i) => (p, i))
                .Where(x => x.p is not null && skipped.ContainsKey(x.p.Id ?? ""))
                .Select(x => new SkippedProposal(x.i, x.p.Id ?? "", skipped[x.p.Id ?? ""]))
                .ToArray();
            saved = [.. saved.Select(Final)];
            var followUps = FollowUpCount(saved);
            if (errors.Count == 0)
            {
                if (saved.Count == 0)
                {
                    errors.Add(Error(PlanningErrors.ProposalsRequired, "No proposal is left to save.", "proposals", "proposals-given", "Read the plan's proposals and save what it returns.", Suggest(SaveName)));
                }
                else if (followUps > MaxFollowUps)
                {
                    errors.Add(new TypedError(
                        PlanningErrors.ProposalSetTooLarge,
                        $"The set would create {followUps} orders; at most {MaxFollowUps} are created at once.",
                        "proposals",
                        "proposal-set-follow-ups",
                        new SuggestedCommand(SaveName, "Split the proposals into two sets."),
                        ErrorArgs.Of(("followUps", followUps.ToString(CultureInfo.InvariantCulture)), ("max", MaxFollowUps.ToString(CultureInfo.InvariantCulture)))));
                }
            }

            return (new ValidatedProposals(saved, skips, followUps), errors);
        }

        /// <summary>A stored proposal whose cuts show what is left of their sources after every cut of the set.</summary>
        private SavedProposal Final(SavedProposal p) =>
            p.Cuts.Count == 0 ? p : p with { Cuts = [.. p.Cuts.Select(c => finals.TryGetValue(c, out var final) ? final() : c)] };

        /// <summary>The ids skipped, with the reason: purchases without a vendor, then cut proposals whose cuts all draw on them.</summary>
        private static Dictionary<string, string> Skips(IReadOnlyList<ProposalInput> list)
        {
            var skipped = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var p in list.Where(p => p is { Kind: ProposalKind.Purchase, VendorId: null, ChangesOrder: null }))
            {
                skipped.TryAdd(p.Id ?? "", NoVendor);
            }

            foreach (var p in list.Where(p => p is { Kind: ProposalKind.Production, Cuts.Count: > 0 }))
            {
                if (p.Cuts!.All(c => c?.PurchaseProposal is { } id && skipped.TryGetValue(id, out var reason) && reason == NoVendor))
                {
                    skipped.TryAdd(p.Id ?? "", DependsOnSkipped);
                }
            }

            return skipped;
        }

        // ---- purchase ---------------------------------------------------------------------------------------------------------

        private SavedProposal? Purchase(ProposalInput p, int i)
        {
            var before = errors.Count;
            Item(p.ItemNo, $"proposals[{i}].itemNo");
            var vendor = reads.Get<VendorState>(PurchaseStreams.Vendor(company, p.VendorId!.Value));
            if (vendor is null)
            {
                errors.Add(new TypedError(
                    PurchaseErrors.VendorNotFound,
                    "The vendor does not exist.",
                    $"proposals[{i}].vendorId",
                    "vendor-exists",
                    new SuggestedCommand(ContractNameAttribute.Of(typeof(CreateVendor))!, "Create the vendor first."),
                    ErrorArgs.Of(("vendorId", p.VendorId.Value.ToString("D")))));
            }
            else if (vendor.Blocked)
            {
                errors.Add(new TypedError(PurchaseErrors.VendorBlocked, "The vendor is blocked.", $"proposals[{i}].vendorId", "vendor-not-blocked", args: ErrorArgs.Of(("vendorId", p.VendorId.Value.ToString("D")))));
            }

            if (p.Quantity is not > 0m)
            {
                errors.Add(QuantityInvalid($"proposals[{i}].quantity"));
            }

            if (p.OrderDate is not { } orderDate)
            {
                errors.Add(DateInvalid($"proposals[{i}].orderDate", "A purchase proposal needs an order date."));
                return null;
            }

            if (p.DueDate < orderDate)
            {
                errors.Add(DateInvalid($"proposals[{i}].dueDate", "The due date is before the order date."));
            }

            if (errors.Count > before)
            {
                return null;
            }

            var (currency, price) = PriceOf(p, orderDate);
            // Price rules decision 14: a price the save filled from sourcing is marked, so a bound purchase.price prices it at acceptance.
            var defaulted = p.UnitPrice is null && price is not null ? true : (bool?)null;
            return new SavedProposal(p.Id, p.Kind, p.ItemNo, p.Quantity!.Value, null, null, orderDate, p.DueDate, null, p.VendorId, currency, price, [], null, null, null, null, null, defaulted);
        }

        /// <summary>The currency (given, else the sourcing's on the order date, else the base currency) and the price (given, else the sourcing's).</summary>
        private (string? Currency, decimal? Price) PriceOf(ProposalInput p, DateOnly orderDate)
        {
            var version = PlanningHandlers.IsCode(p.ItemNo) && p.VendorId is { } vendor
                ? reads.Get<SourcingState>(PlanningStreams.Sourcing(company, p.ItemNo, vendor))?.Versions
                    .Where(v => v.ValidFrom <= orderDate)
                    .OrderBy(v => v.ValidFrom)
                    .LastOrDefault()
                : null;
            var currency = p.Currency is { Length: > 0 } given ? given.ToUpperInvariant()
                : version?.Currency ?? reads.Use<CompanyState, string?>(FinanceStreams.Company(company), s => s?.BaseCurrency);
            var price = p.UnitPrice ?? (version is not null && string.Equals(version.Currency, currency, StringComparison.Ordinal) ? version.UnitPrice : null);
            return (currency, price);
        }

        /// <summary>The purchase proposal <paramref name="id"/> of the set as a cut source, or null when the set has none (or it is not a purchase).</summary>
        private PurchaseSupply? Supply(string id)
        {
            var p = proposals.FirstOrDefault(x => x is not null && x.Id == id);
            // C1: a cut never draws on a change proposal (planning.cut-source-invalid).
            if (p is not { Kind: ProposalKind.Purchase, OrderDate: { } orderDate, Quantity: { } quantity, ChangesOrder: null })
            {
                return null;
            }

            if (!purchaseCost.TryGetValue(id, out var cost))
            {
                var (currency, price) = PriceOf(p, orderDate);
                cost = price is { } x && Rate(currency, orderDate) is { } rate ? Round6(x * rate) : null;
                purchaseCost[id] = cost;
            }

            return new PurchaseSupply(p.ItemNo, quantity, cost);
        }

        private decimal? Rate(string? currency, DateOnly date)
        {
            var lookup = ExchangeRates.Lookup(company, currency, date, null, reads);
            return lookup.Error is null ? lookup.Rate : null;
        }

        // ---- change proposals (C1) ------------------------------------------------------------------------------------------

        /// <summary>
        /// A change proposal (docs/specs/planning.md C1, <c>planning.save-proposals</c>): after the item check (and, for
        /// production, P3's alternative check) the order exists and an acceptance created it, it matches the proposal, it is a
        /// draft at <c>orderVersion</c> with <c>quantityBefore</c>, the quantity grows, no batches or cuts, the given dates,
        /// vendor, currency and price are the order's, and no other proposal of the set changes it. The first problem only.
        /// The stored proposal takes the order's dates, alternative, vendor, currency and price.
        /// </summary>
        private SavedProposal? Change(ProposalInput p, int i)
        {
            var before = errors.Count;
            Item(p.ItemNo, $"proposals[{i}].itemNo");
            if (errors.Count > before)
            {
                return null;
            }

            if (p.Kind == ProposalKind.Production)
            {
                var alternative = p.BomAlternative is { Length: > 0 } a ? a : "1";
                if (!PlanningHandlers.IsCode(alternative) || reads.Get<BomState>(ManufacturingStreams.Bom(company, p.ItemNo, alternative)) is null)
                {
                    errors.Add(AlternativeUnknown(p.ItemNo, alternative, $"proposals[{i}].bomAlternative"));
                    return null;
                }
            }

            var orderNo = p.ChangesOrder!;
            var stored = p.Kind == ProposalKind.Production ? ChangeProduction(p, i, orderNo) : ChangePurchase(p, i, orderNo);
            if (stored is null)
            {
                return null;
            }

            var key = (p.Kind, orderNo, p.Kind == ProposalKind.Purchase ? p.ChangesLine : null);
            if (changed.TryGetValue(key, out var first))
            {
                var args = new List<(string Name, string? Value)> { ("order", orderNo), ("first", first) };
                if (key.Item3 is { } line)
                {
                    args.Add(("line", line.ToString(CultureInfo.InvariantCulture)));
                }

                errors.Add(Error(
                    PlanningErrors.ChangeDuplicate,
                    $"The order {orderNo} is already changed by proposal {first} of this set.",
                    $"proposals[{i}].changesOrder",
                    "one-change-per-order",
                    "Save one change proposal per order or order line.",
                    null,
                    [.. args]));
                return null;
            }

            changed[key] = p.Id;
            return stored;
        }

        private SavedProposal? ChangeProduction(ProposalInput p, int i, string orderNo)
        {
            // C1E2: a production order's version is its stream version (the number of events it holds), as in the basis.
            var (order, orderVersion) = PlanningHandlers.IsCode(orderNo) ? reads.GetWithVersion<ProductionOrderState>(ProductionStreams.Order(company, orderNo)) : (null, 0L);
            if (order is null || !AcceptanceOrders.Created(reads, company, orderNo, order.SourceRef))
            {
                return NotFound(p, i, orderNo);
            }

            var alternative = order.BomAlternative ?? "1";
            var bomVersion = reads.Get<BomState>(ManufacturingStreams.Bom(company, order.ItemNo, alternative))?.Versions.FirstOrDefault(v => v.VersionCode == order.BomVersion);
            var mismatch =
                order.LocationCode != location ? "changesOrder"
                : order.ItemNo != p.ItemNo ? "itemNo"
                : order.Batches is not null ? "changesOrder"
                : p.BomAlternative is { Length: > 0 } given && given != alternative ? "bomAlternative"
                : bomVersion is not { Kind: not BomKind.CoProduct } || !Planner.Unedited(order, bomVersion) ? "changesOrder"
                : null;
            if (mismatch is not null)
            {
                return Mismatch(i, mismatch, orderNo);
            }

            if (order.Status != ProductionOrderStatus.Draft)
            {
                return NotDraft(i, orderNo, order.Status.ToString());
            }

            if (Versioned(p, i, orderNo, orderVersion, order.Quantity) is false)
            {
                return null;
            }

            var due = order.DueDate ?? order.StartDate;
            mismatch =
                p.Batches is not null ? "batches"
                : p.Cuts is { Count: > 0 } ? "cuts"
                : p.StartDate is { } start && start != order.StartDate ? "startDate"
                : p.DueDate != due ? "dueDate"
                : null;
            if (mismatch is not null)
            {
                return Mismatch(i, mismatch, orderNo);
            }

            return new SavedProposal(p.Id, p.Kind, p.ItemNo, p.Quantity!.Value, null, order.StartDate, null, due, alternative, null, null, null, [], null, null, null, null, null)
            {
                ChangesOrder = orderNo,
                OrderVersion = orderVersion,
                QuantityBefore = order.Quantity,
            };
        }

        private SavedProposal? ChangePurchase(ProposalInput p, int i, string orderNo)
        {
            var order = PlanningHandlers.IsCode(orderNo) ? reads.Get<PurchaseOrderState>(OrderStreams.PurchaseOrder(company, orderNo)) : null;
            if (order is null || !AcceptanceOrders.Created(reads, company, orderNo, order.SourceRef))
            {
                return NotFound(p, i, orderNo);
            }

            var line = p.ChangesLine is { } lineNo ? order.Line(lineNo)?.Line : null;
            var mismatch =
                line is null || line.Kind != PurchaseOrderLineKind.Item || line.LocationCode != location ? "changesLine"
                : line.ItemNo != p.ItemNo ? "itemNo"
                : null;
            if (mismatch is not null)
            {
                return Mismatch(i, mismatch, orderNo);
            }

            if (order.Status != PurchaseOrderStatus.Draft)
            {
                return NotDraft(i, orderNo, order.Status.ToString());
            }

            if (Versioned(p, i, orderNo, order.Version, line!.Quantity) is false)
            {
                return null;
            }

            var due = line.ExpectedDate ?? order.ExpectedDate ?? order.OrderDate;
            mismatch =
                p.Batches is not null ? "batches"
                : p.Cuts is { Count: > 0 } ? "cuts"
                : p.OrderDate is { } orderDate && orderDate != order.OrderDate ? "orderDate"
                : p.DueDate != due ? "dueDate"
                : p.VendorId is { } vendor && vendor != order.VendorId ? "vendorId"
                : p.Currency is { Length: > 0 } currency && !string.Equals(currency.ToUpperInvariant(), order.Currency, StringComparison.Ordinal) ? "currency"
                : p.UnitPrice is { } price && price != line.UnitPrice ? "unitPrice"
                : null;
            if (mismatch is not null)
            {
                return Mismatch(i, mismatch, orderNo);
            }

            return new SavedProposal(p.Id, p.Kind, p.ItemNo, p.Quantity!.Value, null, null, order.OrderDate, due, null, order.VendorId, order.Currency, line.UnitPrice, [], null, null, null, null, null)
            {
                ChangesOrder = orderNo,
                ChangesLine = line.LineNo,
                OrderVersion = order.Version,
                QuantityBefore = line.Quantity,
            };
        }

        /// <summary>The version, quantity-before and quantity checks of a change proposal; false (with the error) on the first problem.</summary>
        private bool Versioned(ProposalInput p, int i, string orderNo, long current, decimal quantityBefore)
        {
            if (p.OrderVersion != current)
            {
                errors.Add(OrderChanged($"proposals[{i}].orderVersion", orderNo, p.OrderVersion, current, null, SaveName));
                return false;
            }

            if (p.QuantityBefore != quantityBefore)
            {
                Mismatch(i, "quantityBefore", orderNo);
                return false;
            }

            if (p.Quantity is not { } quantity || quantity <= quantityBefore)
            {
                errors.Add(Error(
                    PlanningErrors.QuantityInvalid,
                    $"The new quantity of the order {orderNo} must be above its quantity before, {Number(quantityBefore)}.",
                    $"proposals[{i}].quantity",
                    "greater-than",
                    "Save the change proposal with a quantity above the order's.",
                    null,
                    ("min", Number(quantityBefore))));
                return false;
            }

            return true;
        }

        private SavedProposal? NotFound(ProposalInput p, int i, string orderNo)
        {
            // The order of the other kind: the proposal names an order of another module (C1, "it is of the proposal's kind").
            var other = !PlanningHandlers.IsCode(orderNo) ? null
                : p.Kind == ProposalKind.Production ? (object?)reads.Get<PurchaseOrderState>(OrderStreams.PurchaseOrder(company, orderNo))
                : reads.Get<ProductionOrderState>(ProductionStreams.Order(company, orderNo));
            if (other is not null)
            {
                return Mismatch(i, "kind", orderNo);
            }

            errors.Add(Error(
                PlanningErrors.OrderNotFound,
                $"There is no draft order {orderNo} that a planning acceptance created.",
                $"proposals[{i}].changesOrder",
                "order-created-by-acceptance",
                "Read the planned orders again (planning.proposals) and save what the plan gives.",
                null,
                ("order", orderNo)));
            return null;
        }

        private SavedProposal? Mismatch(int i, string member, string orderNo)
        {
            errors.Add(Error(
                PlanningErrors.ChangeMismatch,
                $"The change proposal's {member} does not match the order {orderNo}.",
                $"proposals[{i}].{member}",
                "change-matches-order",
                "Read the planned orders again (planning.proposals) and save the change proposal as the plan gives it.",
                null,
                ("member", member),
                ("order", orderNo)));
            return null;
        }

        private SavedProposal? NotDraft(int i, string orderNo, string status)
        {
            errors.Add(OrderNotDraft($"proposals[{i}].changesOrder", orderNo, status, null, SaveName));
            return null;
        }

        // ---- production -------------------------------------------------------------------------------------------------------

        private SavedProposal? Production(ProposalInput p, int i, IReadOnlyDictionary<string, string> skipped)
        {
            var before = errors.Count;
            Item(p.ItemNo, $"proposals[{i}].itemNo");
            if (p.StartDate is not { } start)
            {
                errors.Add(DateInvalid($"proposals[{i}].startDate", "A production proposal needs a start date."));
                return null;
            }

            if (p.DueDate < start)
            {
                errors.Add(DateInvalid($"proposals[{i}].dueDate", "The due date is before the start date."));
            }

            var alternative = p.BomAlternative is { Length: > 0 } a ? a : "1";
            var cuts = p.Cuts ?? [];
            if (cuts.Count > 0)
            {
                var stored = Cut(p, i, start, alternative, cuts, skipped);
                return errors.Count > before ? null : stored;
            }

            var bom = PlanningHandlers.IsCode(p.ItemNo) && PlanningHandlers.IsCode(alternative)
                ? reads.Get<BomState>(ManufacturingStreams.Bom(company, p.ItemNo, alternative))
                : null;
            if (bom is null)
            {
                errors.Add(AlternativeUnknown(p.ItemNo, alternative, $"proposals[{i}].bomAlternative"));
                return null;
            }

            decimal quantity;
            if (p.Batches is { } batches)
            {
                var perBatch = PlanLoader.ValidOn(bom, start) is { Kind: BomKind.CoProduct } version
                    ? version.Outputs.Where(o => o.ItemNo == p.ItemNo).Sum(o => o.QuantityPerBatch)
                    : 0m;
                if (!Whole(batches) || perBatch <= 0m)
                {
                    errors.Add(QuantityInvalid($"proposals[{i}].batches"));
                    return null;
                }

                quantity = batches * perBatch;
            }
            else if (p.Quantity is > 0m and var q)
            {
                quantity = q;
            }
            else
            {
                errors.Add(QuantityInvalid($"proposals[{i}].quantity"));
                return null;
            }

            return errors.Count > before
                ? null
                : new SavedProposal(p.Id, p.Kind, p.ItemNo, quantity, p.Batches, start, null, p.DueDate, alternative, null, null, null, [], null, null, null, null, null);
        }

        /// <summary>A cut proposal: its pattern on the BOM version valid on the start date, then each cut in order.</summary>
        private SavedProposal? Cut(ProposalInput p, int i, DateOnly start, string alternative, IReadOnlyList<ProposalCutInput> cuts, IReadOnlyDictionary<string, string> skipped)
        {
            var field = $"proposals[{i}].bomAlternative";
            var pattern = PlanningHandlers.IsCode(p.ItemNo) && PlanningHandlers.IsCode(alternative)
                ? reads.Get<CutPatternState>(PlanningStreams.CutPattern(company, p.ItemNo, alternative))
                : null;
            if (pattern is null || pattern.Blocked)
            {
                errors.Add(Error(
                    PlanningErrors.PatternNotFound,
                    $"{p.ItemNo} alternative {alternative} has no active cutting pattern.",
                    field,
                    "cut-pattern-active",
                    "Set a cutting pattern for the alternative, or choose another one.",
                    Suggest(PlanningHandlers.Name<SetCutPattern>()),
                    ("item", p.ItemNo),
                    ("alternative", alternative)));
                return null;
            }

            var bom = reads.Get<BomState>(ManufacturingStreams.Bom(company, p.ItemNo, alternative));
            if (bom is null)
            {
                errors.Add(AlternativeUnknown(p.ItemNo, alternative, field));
                return null;
            }

            if (Option(p.ItemNo, pattern, bom, start) is not { } option)
            {
                var version = PlanLoader.ValidOn(bom, start);
                errors.Add(new TypedError(
                    PlanningErrors.PatternMismatch,
                    $"The cutting pattern of {p.ItemNo} alternative {alternative} does not match the BOM version valid on {PlanningHandlers.Day(start)}.",
                    field,
                    "pattern-matches-bom-version",
                    new SuggestedCommand(PlanningHandlers.Name<SetCutPattern>(), "Set the cutting pattern again for that version, or choose another start date."),
                    ErrorArgs.Of(("version", version?.VersionCode ?? ""))));
                return null;
            }

            var before = errors.Count;
            var stored = new List<(ProposalCut Cut, decimal? Cost)>();
            var given = 0m;
            var cutBatchesValid = true;
            for (var j = 0; j < cuts.Count; j++)
            {
                var c = cuts[j];
                var path = $"proposals[{i}].cuts[{j}]";
                if (c is not null && Whole(c.Batches))
                {
                    given += c.Batches;
                }
                else
                {
                    cutBatchesValid = false;
                }

                if (c is not null && c.PurchaseProposal is { } pp && skipped.ContainsKey(pp))
                {
                    // A cut that draws on a skipped purchase is dropped; the cut proposal keeps its other cuts.
                    continue;
                }

                if (CutOf(c, path, option, location) is { } cut)
                {
                    stored.Add(cut);
                }
            }

            if (cutBatchesValid && p.Batches is { } batches && batches != given)
            {
                errors.Add(QuantityInvalid($"proposals[{i}].batches"));
            }

            if (errors.Count > before)
            {
                return null;
            }

            var total = stored.Sum(s => s.Cut.Batches);
            var quantity = total * option.N;
            decimal? material = stored.Any(s => s.Cost is null) ? null : Round2(stored.Sum(s => s.Cut.LengthUsed * s.Cost!.Value));
            var byProduct = Round2(option.ByProduct * total);
            var operation = Round2(option.Operation * total);
            decimal? totalCost = material is { } m ? m - byProduct + operation : null;
            decimal? perUnit = totalCost is { } t && quantity > 0m ? Round6(t / quantity) : null;
            return new SavedProposal(
                p.Id,
                p.Kind,
                p.ItemNo,
                quantity,
                total,
                start,
                null,
                p.DueDate,
                alternative,
                null,
                null,
                null,
                [.. stored.Select(s => s.Cut)],
                material,
                byProduct,
                operation,
                totalCost,
                perUnit);
        }

        /// <summary>The cut option of <paramref name="pattern"/> on the BOM version valid on <paramref name="date"/>; null on a mismatch (as the cut step's).</summary>
        private CutOption? Option(string itemNo, CutPatternState pattern, BomState bom, DateOnly date)
        {
            var version = PlanLoader.ValidOn(bom, date);
            var input = PlanningHandlers.IsCode(pattern.InputItemNo) ? reads.Get<ItemState>(InventoryStreams.Item(company, pattern.InputItemNo)) : null;
            if (version is null || !CutPatterns.Matches(pattern, version, input))
            {
                return null;
            }

            var n = version.Outputs.Where(o => o.ItemNo == itemNo).Sum(o => o.QuantityPerBatch);
            var line = version.Lines[0];
            var ell = Ell(line);
            if (n <= 0m || ell <= 0m)
            {
                return null;
            }

            var byProduct = version.Outputs.Where(o => o.Role == BomOutputRole.ByProduct).Sum(o => (o.FixedValue ?? 0m) * o.QuantityPerBatch);
            return new CutOption(pattern, ell, line.QuantityPer, n, byProduct, Operation(itemNo, date));
        }

        private static decimal Ell(BomLine line) => Round6(line.QuantityPer * (1m + (line.ScrapPercent / 100m)));

        /// <summary>The run cost of one batch on <paramref name="date"/>: Σ run hours × (labour rate × crew + machine rate).</summary>
        private decimal Operation(string itemNo, DateOnly date)
        {
            var routing = reads.Get<RoutingState>(ManufacturingStreams.Routing(company, itemNo))?.Versions
                .Where(v => v.Status == VersionStatus.Certified && v.ValidFrom <= date)
                .OrderBy(v => v.ValidFrom)
                .LastOrDefault();
            var cost = 0m;
            foreach (var op in routing?.Operations ?? [])
            {
                if (PlanningHandlers.IsCode(op.WorkCenterCode)
                    && reads.Get<WorkCenterState>(ManufacturingStreams.WorkCenter(company, op.WorkCenterCode)) is { } center
                    && WorkCenterRates.On(center.Rates, date) is { } rate)
                {
                    cost += op.RunHours * ((rate.LabourRate * op.CrewSize) + rate.MachineRate);
                }
            }

            return cost;
        }

        // ---- one cut ----------------------------------------------------------------------------------------------------------

        private (ProposalCut Cut, decimal? Cost)? CutOf(ProposalCutInput? c, string path, CutOption option, string at)
        {
            if (c is null)
            {
                errors.Add(SourceInvalid(path, "A cut needs batches and one source."));
                return null;
            }

            if (!Whole(c.Batches))
            {
                errors.Add(QuantityInvalid(path + ".batches"));
                return null;
            }

            var sources = (c.Lot is { Length: > 0 } ? 1 : 0) + (c.Receipt is not null ? 1 : 0) + (c.PurchaseProposal is { Length: > 0 } ? 1 : 0);
            if (sources != 1)
            {
                errors.Add(SourceInvalid(path, "A cut draws on exactly one source: a lot, a receipt or a purchase proposal."));
                return null;
            }

            var pattern = option.Pattern;
            var material = pattern.InputItemNo;
            var length = c.Batches * option.Ell;
            var parameters = reads.Get<ItemPlanningParametersState>(PlanningStreams.Item(company, material, at));
            if (c.Lot is { Length: > 0 } lot)
            {
                return LotCut(c, lot, path, option, length, parameters, at);
            }

            if (c.Receipt is { } receipt)
            {
                var order = PlanningHandlers.IsCode(receipt.OrderNo) ? reads.Get<PurchaseOrderState>(OrderStreams.PurchaseOrder(company, receipt.OrderNo)) : null;
                var line = order?.Line(receipt.LineNo);
                if (order is null || line is null
                    || order.Status is not (PurchaseOrderStatus.Draft or PurchaseOrderStatus.Issued)
                    || line.Line.Kind != PurchaseOrderLineKind.Item
                    || !string.Equals(line.Line.ItemNo, material, StringComparison.Ordinal)
                    || !string.Equals(line.Line.LocationCode, at, StringComparison.Ordinal))
                {
                    errors.Add(SourceInvalid(path, $"{receipt.OrderNo}/{receipt.LineNo} is no open receipt of {material} at {at}."));
                    return null;
                }

                var outstanding = order.Outstanding(line);
                var key = (order.No, receipt.LineNo);
                var used = receiptUsed.GetValueOrDefault(key) + length;
                receiptUsed[key] = used;
                if (used > outstanding)
                {
                    errors.Add(OverSource(path, outstanding, used));
                    return null;
                }

                var rate = Rate(order.Currency, asOf);
                decimal? cost = rate is { } x ? Round6(line.Line.UnitPrice * x) : null;
                var text = order.No + "/" + receipt.LineNo.ToString(CultureInfo.InvariantCulture);
                var receiptCut = Figures(text, LotClass.Incoming, null, order.No, receipt.LineNo, null, c.Batches, length, outstanding - used, null, parameters?.NominalWidth, option);
                finals[receiptCut] = () => receiptCut with { LengthLeft = outstanding - receiptUsed[key] };
                return (receiptCut, cost);
            }

            var id = c.PurchaseProposal!;
            if (Supply(id) is not { } supply || !string.Equals(supply.ItemNo, material, StringComparison.Ordinal))
            {
                errors.Add(SourceInvalid(path, $"{id} is no purchase proposal of {material} in this set."));
                return null;
            }

            var taken = purchaseUsed.GetValueOrDefault(id) + length;
            purchaseUsed[id] = taken;
            if (taken > supply.Quantity)
            {
                errors.Add(OverSource(path, supply.Quantity, taken));
                return null;
            }

            var purchaseCut = Figures(id, LotClass.Purchase, null, null, null, id, c.Batches, length, supply.Quantity - taken, null, parameters?.NominalWidth, option);
            finals[purchaseCut] = () => purchaseCut with { LengthLeft = supply.Quantity - purchaseUsed[id] };
            return (purchaseCut, supply.Cost);
        }

        private (ProposalCut Cut, decimal? Cost)? LotCut(ProposalCutInput c, string lot, string path, CutOption option, decimal length, ItemPlanningParametersState? parameters, string at)
        {
            var pattern = option.Pattern;
            var expected = pattern.InputItemNo;
            var (item, stock, onHand) = FindLot(lot, expected, at);
            if (item is null)
            {
                errors.Add(Error(
                    PlanningErrors.CutLotNotFound,
                    $"Lot {lot} has no stock at {at}.",
                    path + ".lot",
                    "cut-lot-in-stock",
                    "Choose a lot with stock at the location.",
                    Suggest(SaveName),
                    ("lot", lot)));
                return null;
            }

            if (!string.Equals(item, expected, StringComparison.Ordinal))
            {
                errors.Add(Error(
                    PlanningErrors.CutLotWrongItem,
                    $"Lot {lot} is of {item}, but the cutting pattern needs {expected}.",
                    path + ".lot",
                    "cut-lot-of-pattern-input",
                    $"Choose a lot of {expected}.",
                    Suggest(SaveName),
                    ("lot", lot),
                    ("item", item),
                    ("expected", expected)));
                return null;
            }

            var attributes = reads.Get<StockLotState>(InventoryStreams.Lot(company, item, lot))?.Attributes;
            if (attributes?.Width is { } width && width < pattern.UsedWidth)
            {
                errors.Add(Error(
                    PlanningErrors.CutTooNarrow,
                    $"Lot {lot} is {Number(width)} mm wide; the pattern uses {Number(pattern.UsedWidth)} mm.",
                    path + ".lot",
                    "cut-lot-wide-enough",
                    "Choose a wider lot, or another alternative.",
                    Suggest(SaveName),
                    ("width", Number(width)),
                    ("usedWidth", Number(pattern.UsedWidth))));
                return null;
            }

            var reserved = stock?.ReservedByLot.Where(r => r.Lot == lot).Sum(r => r.Quantity) ?? 0m;
            var available = Math.Max(0m, onHand - reserved);
            var key = (item, lot);
            var used = lotUsed.GetValueOrDefault(key) + length;
            lotUsed[key] = used;
            if (used > available)
            {
                errors.Add(Error(
                    PlanningErrors.CutOverLength,
                    $"The set's cuts on lot {lot} need {Number(used)}; {Number(available)} is available.",
                    path + ".batches",
                    "cut-within-available-length",
                    "Cut fewer batches, or cut from another lot.",
                    Suggest(SaveName),
                    ("lot", lot),
                    ("available", Number(available)),
                    ("needed", Number(used))));
                return null;
            }

            // The class by the quantity on hand, as the cut step's (PE25, PE32).
            var remnant = (parameters?.RemnantLength is { } rl && onHand < rl) || (parameters?.NominalWidth is { } nw && attributes?.Width is { } w && w < nw);
            var cls = remnant ? LotClass.Remnant : attributes?.Length is { } l && onHand < l ? LotClass.Opened : LotClass.New;
            var left = available - used;
            bool? endPiece = left == 0m ? null : left < ShortestEll(item);
            var lotCut = Figures(lot, cls, lot, null, null, null, c.Batches, length, left, endPiece, attributes?.Width, option);
            finals[lotCut] = () =>
            {
                var rest = available - lotUsed[key];
                return lotCut with { LengthLeft = rest, EndPiece = rest == 0m ? null : rest < ShortestEll(item) };
            };
            return (lotCut, LotCosts.UnitCost(stock, lot));
        }

        /// <summary>The item of <paramref name="lot"/> with stock at <paramref name="at"/>: the expected item first, then the inputs of the company's patterns.</summary>
        private (string? Item, StockState? Stock, decimal OnHand) FindLot(string lot, string expected, string at)
        {
            var candidates = new List<string> { expected };
            candidates.AddRange(Patterns().Select(p => p.InputItemNo).Where(i => !string.Equals(i, expected, StringComparison.Ordinal)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal));
            foreach (var candidate in candidates.Where(PlanningHandlers.IsCode))
            {
                var stock = reads.Get<StockState>(InventoryStreams.Stock(company, candidate, at));
                var onHand = stock?.Buckets.Where(b => b.Lot == lot).Sum(b => b.Quantity) ?? 0m;
                if (onHand > 0m)
                {
                    return (candidate, stock, onHand);
                }
            }

            return (null, null, 0m);
        }

        /// <summary>Every cut pattern of the company (the pattern directory).</summary>
        private IReadOnlyList<CutPatternState> Patterns()
        {
            if (allPatterns is null)
            {
                var keys = reads.Get<RecordKeys>(PlanningStreams.CutPatternDirectory(company))?.Keys ?? [];
                allPatterns = [.. keys
                    .Select(k => reads.Get<CutPatternState>(StreamId.For(PlanningStreams.CutPatternCategory, k)))
                    .OfType<CutPatternState>()];
            }

            return allPatterns;
        }

        /// <summary>The shortest ℓ (with scrap, on the pattern's own BOM version) of the company's active patterns on <paramref name="material"/>.</summary>
        private decimal ShortestEll(string material) =>
            Patterns()
                .Where(p => !p.Blocked && p.InputItemNo == material)
                .Select(p => reads.Get<BomState>(ManufacturingStreams.Bom(company, p.ItemNo, p.Alternative))?.Versions
                    .Where(v => v.VersionCode == p.VersionCode)
                    .Select(v => (decimal?)Ell(v.Lines[0]))
                    .LastOrDefault() ?? p.PieceLength)
                .DefaultIfEmpty(0m)
                .Min();

        /// <summary>A cut's figures as the plan read shows them: areas on the geometric length, the yield and the width scrap.</summary>
        private static ProposalCut Figures(string text, LotClass cls, string? lot, string? orderNo, int? lineNo, string? proposalId, decimal batches, decimal length, decimal left, bool? endPiece, decimal? sourceWidth, CutOption option)
        {
            var pattern = option.Pattern;
            var itemWidth = pattern.Pieces.Where(x => x.ItemNo == pattern.ItemNo).Sum(x => x.Width * x.Count);
            var otherWidth = pattern.UsedWidth - itemWidth;
            var width = sourceWidth ?? pattern.UsedWidth;
            var area = batches * option.Geometric / 1000m;
            return new ProposalCut(
                text,
                cls,
                lot,
                orderNo,
                lineNo,
                proposalId,
                batches,
                length,
                left,
                endPiece,
                Round3(width * area),
                Round3(itemWidth * area),
                Round3(otherWidth * area),
                Round3((width - pattern.UsedWidth) * area),
                width > 0m ? Round2(itemWidth * 100m / width) : 0m,
                width > 0m ? Round2((width - pattern.UsedWidth) * 100m / width) : 0m);
        }

        // ---- errors -----------------------------------------------------------------------------------------------------------

        private void Item(string? itemNo, string field)
        {
            var item = PlanningHandlers.IsCode(itemNo) ? reads.Get<ItemState>(InventoryStreams.Item(company, itemNo!)) : null;
            if (item is null)
            {
                errors.Add(PlanningHandlers.ItemNotFound(itemNo, field));
            }
            else if (item.Blocked)
            {
                errors.Add(new TypedError(InventoryErrors.ItemBlocked, $"Item {item.No} is blocked.", field, "item-not-blocked", args: ErrorArgs.Of(("item", item.No))));
            }
        }

        private static TypedError AlternativeUnknown(string item, string alternative, string field) => new(
            PlanningErrors.BomAlternativeUnknown,
            $"{item} has no BOM with alternative {alternative}.",
            field,
            "proposal-alternative-exists",
            new SuggestedCommand(PlanningHandlers.Name<SaveBomVersion>(), "Save a BOM version with this alternative, or choose an existing one."),
            ErrorArgs.Of(("item", item), ("alternative", alternative)));

        private static TypedError QuantityInvalid(string field) =>
            Error(PlanningErrors.QuantityInvalid, "The quantity must be above 0, and batches whole.", field, "proposal-quantity-positive-whole-batches", "Save with a positive quantity and whole batches.");

        private static TypedError DateInvalid(string field, string message) =>
            Error(PlanningErrors.DateInvalid, message, field, "proposal-due-on-or-after-start", "Save with a due date on or after the start or order date.");

        private static TypedError SourceInvalid(string field, string message) =>
            Error(PlanningErrors.CutSourceInvalid, message, field, "cut-source-of-pattern-input", "Read the plan's receipts and purchase proposals.", Suggest(SaveName));

        private static TypedError OverSource(string field, decimal available, decimal needed) =>
            Error(
                PlanningErrors.CutSourceInvalid,
                $"The cuts need {Number(needed)} of a source with {Number(available)}.",
                field,
                "cut-within-source-length",
                "Cut fewer batches from the source, or cut from another one.",
                Suggest(SaveName),
                ("available", Number(available)),
                ("needed", Number(needed)));

        // A refusal whose next step is a read (stock.lots, planning.proposals) suggests the save again: a suggestion must be
        // a command (E28); the next step's text names the read.
        private static string Suggest(string command) => command;

        private static TypedError Error(string code, string message, string field, string rule, string next, string? command = null, params (string Name, string? Value)[] args) =>
            new(code, message, field, rule, new SuggestedCommand(command ?? SaveName, next), args.Length == 0 ? null : ErrorArgs.Of(args));
    }

    /// <summary>C1: <c>planning.order-not-draft</c> (args order, status lower case, and proposal at acceptance).</summary>
    internal static TypedError OrderNotDraft(string field, string orderNo, string status, string? proposal, string command)
    {
        var wire = status.ToLowerInvariant();
        var args = new List<(string Name, string? Value)> { ("order", orderNo), ("status", wire) };
        if (proposal is not null)
        {
            args.Add(("proposal", proposal));
        }

        return new TypedError(
            PlanningErrors.OrderNotDraft,
            $"The order {orderNo} is {wire}; only a draft order is changed by planning.",
            field,
            "order-is-draft",
            new SuggestedCommand(command, "Read the planned orders again (planning.proposals): the plan proposes a new order instead."),
            ErrorArgs.Of([.. args]));
    }

    /// <summary>C1: <c>planning.order-changed</c> (args order, version, current, and proposal at acceptance).</summary>
    internal static TypedError OrderChanged(string field, string orderNo, long? version, long current, string? proposal, string command)
    {
        var args = new List<(string Name, string? Value)>
        {
            ("order", orderNo),
            ("version", version?.ToString(CultureInfo.InvariantCulture) ?? ""),
            ("current", current.ToString(CultureInfo.InvariantCulture)),
        };
        if (proposal is not null)
        {
            args.Add(("proposal", proposal));
        }

        return new TypedError(
            PlanningErrors.OrderChanged,
            $"The order {orderNo} has changed since the plan read it (version {version?.ToString(CultureInfo.InvariantCulture) ?? "none"}, now {current.ToString(CultureInfo.InvariantCulture)}).",
            field,
            "order-at-version",
            new SuggestedCommand(command, "Read the planned orders again (planning.proposals) and save new proposals."),
            ErrorArgs.Of([.. args]));
    }
}
