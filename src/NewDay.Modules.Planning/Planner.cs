using System.Globalization;
using NewDay.Kernel;
using NewDay.Modules.Finance;
using NewDay.Modules.Inventory;
using NewDay.Modules.Manufacturing;

namespace NewDay.Modules.Planning;

/// <summary>A rate lookup: the rate in base currency per unit of <c>currency</c> on <c>date</c>, or the lookup's error code.</summary>
internal delegate (decimal Rate, string? Error) RateLookup(string currency, DateOnly date);

/// <summary>
/// The pure planner of docs/specs/planning.md P1: phase 1 nets each item's firm demand against its reservations, stock
/// and receipts; phase 2 plans the items by level, covering the rest from earlier proposals' excess, leftover supply and
/// new or joined proposals, and explodes each item's production proposals into planned-component demand. State in,
/// rows and proposals out: no clock, no I/O. The coverage order, the vendor choice and the lot size are asked of the four
/// decision rules (docs/specs/planning-extensions.md X1) through <see cref="IPlanningRules"/>; the phase structure is fixed.
/// </summary>
internal sealed partial class Planner
{
    private readonly PlanInput input;
    private readonly RateLookup rate;
    private readonly IPlanningRules rules;
    private readonly List<ProposalBuilder> proposals = [];
    private readonly Dictionary<string, List<RowBuilder>> planned = new(StringComparer.Ordinal);
    private readonly List<TypedError> warnings = [];
    private readonly HashSet<string> warned = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ItemPlan> plans = new(StringComparer.Ordinal);

    /// <summary>The item being planned: the one an overflow is reported for.</summary>
    private string current = "";

    private Planner(PlanInput input, RateLookup rate, IPlanningRules rules)
    {
        this.input = input;
        this.rate = rate;
        this.rules = rules;
    }

    /// <summary>
    /// Plans <paramref name="input"/>, asking <paramref name="rules"/>. Throws <see cref="QueryRefusedException"/>
    /// <c>planning.amount-out-of-range</c> on an overflow, bound or not (decision 8), and lets
    /// <see cref="RuleRefusedException"/> and <see cref="StreamNotLoadedException"/> through.
    /// </summary>
    /// <param name="input">The loaded input.</param>
    /// <param name="rate">The rate lookup.</param>
    /// <param name="rules">The rules.</param>
    internal static PlanResult Plan(PlanInput input, RateLookup rate, IPlanningRules rules)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(rules);
        var planner = new Planner(input, rate, rules);
        try
        {
            return planner.Run();
        }
        catch (OverflowException)
        {
            throw new QueryRefusedException(new TypedError(
                PlanningErrors.AmountOutOfRange,
                $"The plan of {planner.current} has an amount too large to compute.",
                "itemNo",
                "plan-amounts-in-range",
                new SuggestedCommand(PlanningHandlers.Name<SetItemPlanningParameters>(), "Correct the item's demand, sourcing or parameters, or plan fewer items."),
                ErrorArgs.Of(("item", planner.current))));
        }
    }

    private static decimal Round6(decimal value) => decimal.Round(value, 6, MidpointRounding.AwayFromZero);

    private PlanResult Run()
    {
        warnings.AddRange(input.Warnings);
        var states = input.Items.Select(i => new ItemPlan(i, input, this)).ToArray();
        foreach (var state in states)
        {
            plans[state.Input.ItemNo] = state;
        }

        // Phase 1: firm demand, item by item (items do not share supply).
        foreach (var item in states)
        {
            current = item.Input.ItemNo;
            item.NetFirmDemand();
        }

        // Phase 2: in planning order (the input's order: by level, cut items first by their longest piece length).
        var scope = new HashSet<string>(input.Items.Select(i => i.ItemNo), StringComparer.Ordinal);
        foreach (var item in states)
        {
            current = item.Input.ItemNo;
            var requirements = item.Rows.Where(r => r.Remaining > 0m)
                .Concat((planned.GetValueOrDefault(item.Input.ItemNo) ?? []).Where(r => r.Remaining > 0m));
            foreach (var requirement in OrderDemands(item.Input, PlanningPhase.Net, requirements))
            {
                Cover(item, requirement);
            }

            Explode(item, scope);
        }

        var basis = input.Basis;
        // The rows in the order level, item number, demand order.
        var rows = new List<RequirementRow>();
        foreach (var item in states.OrderBy(s => s.Input.Level).ThenBy(s => s.Input.ItemNo, StringComparer.Ordinal))
        {
            var all = item.Rows.Concat(planned.GetValueOrDefault(item.Input.ItemNo) ?? []).OrderBy(r => r, RowBuilder.DemandOrder);
            rows.AddRange(all.Select(r => r.ToRow(item.Input, input, basis)));
        }

        var header = new PlanHeader(
            input.AsOf,
            input.HorizonEnd,
            input.LocationCode,
            [.. input.Items.Select(i => new PlanScopeItem(i.ItemNo, i.Level))],
            warnings,
            basis);
        return new PlanResult(header, rows, [.. proposals.Select(p => p.ToRow(input, basis, this))]);
    }

    /// <summary>
    /// <paramref name="rows"/> in the order <c>planning.demand-order</c> covers them (decision 6: once per item and phase;
    /// a phase with no demand is not asked). The request lists them in canonical order: kind rank, document (ordinal;
    /// null first), line, date.
    /// </summary>
    private List<RowBuilder> OrderDemands(ItemInput item, PlanningPhase phase, IEnumerable<RowBuilder> rows)
    {
        var canonical = rows
            .OrderBy(r => (int)r.Kind)
            .ThenBy(r => r.OrderNo, StringComparer.Ordinal)
            .ThenBy(r => r.LineNo)
            .ThenBy(r => r.Date)
            .ToArray();
        if (canonical.Length == 0)
        {
            return [];
        }

        var request = new DemandOrderRequest(
            input.Company,
            input.LocationCode,
            item.ItemNo,
            input.AsOf,
            phase,
            [.. canonical.Select(r => new DemandEntry(r.Kind, r.OrderNo, r.LineNo, r.Date, r.PastDue, r.Remaining))]);
        return [.. rules.OrderDemands(request).Order.Select(i => canonical[i])];
    }

    private void Warn(string key, TypedError warning)
    {
        if (warned.Add(key))
        {
            warnings.Add(warning);
        }
    }

    // ---- phase 2 --------------------------------------------------------------------------------------------------------

    private void Cover(ItemPlan item, RowBuilder row)
    {
        // 1. The excess of the item's earlier proposals and (P2) the pieces of the item that other items' cut proposals make,
        //    available from their due dates, in id order.
        foreach (var proposal in proposals.Where(p => p.DueDate <= row.Date))
        {
            if (row.Remaining <= 0m)
            {
                return;
            }

            if (proposal.ItemNo == item.Input.ItemNo)
            {
                var take = Math.Min(row.Remaining, proposal.Excess);
                if (take > 0m)
                {
                    proposal.Serve(row, take);
                }
            }
            else if (proposal.PiecesLeft(item.Input.ItemNo) is > 0m and var left)
            {
                var take = Math.Min(row.Remaining, left);
                proposal.TakePieces(item.Input.ItemNo, take);
                row.AddProposed(proposal, take);
            }
        }

        // 2. Stock and receipts phase 1 left over (a cut item's on-time receipts only: its late ones are class 4 candidates).
        item.TakeSupply(row, onTimeOnly: item.Input.IsCut);
        if (row.Remaining <= 0m)
        {
            return;
        }

        // 3. A proposal, by replenishment; for a cut item, the cut step.
        switch (item.Input.Replenishment)
        {
            case PlanningReplenishment.Production when item.Input.IsCut:
                Cut(item, row);
                break;
            case PlanningReplenishment.Production:
                Produce(item, row);
                break;
            case PlanningReplenishment.Purchase:
                Purchase(item, row);
                break;
            default:
                row.Uncovered += row.Remaining;
                row.Remaining = 0m;
                Warn(
                    PlanningErrors.ReplenishmentNone + "|" + item.Input.ItemNo,
                    new TypedError(
                        PlanningErrors.ReplenishmentNone,
                        $"{item.Input.ItemNo} is not replenished by planning; part of its demand is uncovered.",
                        "itemNo",
                        "plan-replenishment",
                        new SuggestedCommand(PlanningHandlers.Name<SetItemPlanningParameters>(), "Set a replenishment for the item."),
                        ErrorArgs.Of(("item", item.Input.ItemNo))));
                break;
        }
    }

    private static int Window(ItemPlan item) => item.Input.Parameters?.BatchWindowDays ?? 0;

    private static int Lead(ItemPlan item) => item.Input.Parameters?.LeadTimeDays ?? 0;

    private void Produce(ItemPlan item, RowBuilder row)
    {
        var d = row.Date;
        var latest = proposals.LastOrDefault(p => p.ItemNo == item.Input.ItemNo && p.Kind == ProposalKind.Production);
        if (latest is not null && latest.DueDate >= d.AddDays(-Window(item)))
        {
            latest.Serve(row, row.Remaining);
            latest.Resize(this);
            return;
        }

        // 2b (C1): join a draft order an acceptance created.
        if (JoinDraft(item, row, ProposalKind.Production, null) is { } draft)
        {
            var change = new ProposalBuilder(NextId(), ProposalKind.Production, item)
            {
                Alternative = draft.Alternative,
                StartDate = draft.StartOrOrderDate,
                DueDate = draft.DueDate,
                Late = draft.DueDate > d,
                Version = draft.Version,
                Minimum = item.Input.Parameters?.MinimumQuantity ?? 0m,
                Multiple = item.Input.Parameters?.OrderMultiple ?? 0m,
                ChangesOrder = draft.OrderNo,
                OrderVersion = draft.OrderVersion,
                QuantityBefore = draft.Quantity,
            };
            proposals.Add(change);
            change.Serve(row, row.Remaining);
            change.Resize(this);
            return;
        }

        var lead = Lead(item);
        var start = d.AddDays(-lead);
        var due = d;
        if (start < input.AsOf)
        {
            start = input.AsOf;
            due = input.AsOf.AddDays(lead);
        }

        var version = PlanLoader.ValidOn(item.Input.Bom, start);
        var proposal = new ProposalBuilder(NextId(), ProposalKind.Production, item)
        {
            Alternative = item.Input.Alternative,
            StartDate = start,
            DueDate = due,
            Late = due > d,
            Version = version,
            Minimum = item.Input.Parameters?.MinimumQuantity ?? 0m,
            Multiple = item.Input.Parameters?.OrderMultiple ?? 0m,
        };
        proposals.Add(proposal);
        proposal.Serve(row, row.Remaining);
        proposal.Resize(this);
    }

    private void Purchase(ItemPlan item, RowBuilder row)
    {
        var d = row.Date;
        var (choice, declined) = Choose(item, d);
        var latest = proposals.LastOrDefault(p => p.ItemNo == item.Input.ItemNo && p.Kind == ProposalKind.Purchase);
        if (latest is not null && latest.VendorId == choice?.Sourcing.VendorId && latest.DueDate >= d.AddDays(-Window(item)))
        {
            latest.Serve(row, row.Remaining);
            latest.Resize(this);
            return;
        }

        // 2b (C1): join a draft order line of the chosen vendor in the chosen version's currency.
        if (choice is { } chosen && JoinDraft(item, row, ProposalKind.Purchase, chosen) is { } draft)
        {
            var change = new ProposalBuilder(NextId(), ProposalKind.Purchase, item)
            {
                VendorId = draft.VendorId,
                VendorName = chosen.Sourcing.VendorName,
                Currency = draft.Currency,
                UnitPrice = draft.UnitPrice,
                OrderDate = draft.StartOrOrderDate,
                DueDate = draft.DueDate,
                Late = draft.DueDate > d,
                Minimum = EffectiveMinimum(chosen.Version, item.Input.Parameters),
                Multiple = EffectiveMultiple(chosen.Version, item.Input.Parameters),
                SourcingMinimum = chosen.Version.MinimumQuantity,
                SourcingMultiple = chosen.Version.OrderMultiple,
                ChangesOrder = draft.OrderNo,
                ChangesLine = draft.LineNo,
                OrderVersion = draft.OrderVersion,
                QuantityBefore = draft.Quantity,
            };
            proposals.Add(change);
            change.Serve(row, row.Remaining);
            change.Resize(this);
            return;
        }

        DateOnly order;
        DateOnly due;
        if (choice is { } c)
        {
            order = c.OrderDate;
            due = c.Arrival;
        }
        else
        {
            var lead = Lead(item);
            order = d.AddDays(-lead);
            due = d;
            if (order < input.AsOf)
            {
                order = input.AsOf;
                due = input.AsOf.AddDays(lead);
            }

            if (declined)
            {
                // Decision 12: the company's sourcing rule declined every candidate (the built-in rule never does). Without a
                // bound provider only a refinement can have declined: the warning then names no provider (no arg).
                var provider = rules.SourcingProvider;
                Warn(
                    PlanningErrors.SourcingDeclined + "|" + item.Input.ItemNo + "|" + provider,
                    new TypedError(
                        PlanningErrors.SourcingDeclined,
                        $"The company's vendor choice{(provider is null ? "" : $" ({provider})")} chose none of the vendors for {item.Input.ItemNo}; it is proposed without a vendor.",
                        "itemNo",
                        "plan-sourcing-chosen",
                        new SuggestedCommand(ContractNameAttribute.Of(typeof(SetRuleBinding))!, $"Bind {PlanningRules.SourcingChoiceSlot} to another provider or to {RuleBindings.BuiltIn}."),
                        ErrorArgs.Of(("item", item.Input.ItemNo), ("provider", provider))));
            }
            else
            {
                Warn(
                    PlanningErrors.NoSourcing + "|" + item.Input.ItemNo,
                    new TypedError(
                        PlanningErrors.NoSourcing,
                        $"{item.Input.ItemNo} has no usable sourcing; its purchase proposal has no vendor.",
                        "itemNo",
                        "plan-sourcing",
                        new SuggestedCommand(PlanningHandlers.Name<SetSourcing>(), "Set a sourcing for the item."),
                        ErrorArgs.Of(("item", item.Input.ItemNo))));
            }
        }

        var proposal = new ProposalBuilder(NextId(), ProposalKind.Purchase, item)
        {
            VendorId = choice?.Sourcing.VendorId,
            VendorName = choice?.Sourcing.VendorName,
            Currency = choice?.Version.Currency,
            UnitPrice = choice?.Version.UnitPrice,
            OrderDate = order,
            DueDate = due,
            Late = due > d,
            Minimum = EffectiveMinimum(choice?.Version, item.Input.Parameters),
            Multiple = EffectiveMultiple(choice?.Version, item.Input.Parameters),
            SourcingMinimum = choice?.Version.MinimumQuantity,
            SourcingMultiple = choice?.Version.OrderMultiple,
        };
        proposals.Add(proposal);
        proposal.Serve(row, row.Remaining);
        proposal.Resize(this);
    }

    /// <summary>The next proposal id, <c>P-n</c>.</summary>
    private string NextId() => "P-" + (proposals.Count + 1).ToString(CultureInfo.InvariantCulture);

    /// <summary>
    /// Phase 2 step 2b (C1, #610): the item's qualifying draft orders (lines) that no change proposal of this read changes
    /// yet, in canonical order (due date, order number in number order, line); with at least one, asks
    /// <c>planning.draft-order-join</c> and returns the one it chooses, or null. A purchase's candidates are of the chosen
    /// vendor in the chosen sourcing version's currency (<paramref name="choice"/>).
    /// </summary>
    private DraftSupply? JoinDraft(ItemPlan item, RowBuilder row, ProposalKind kind, Candidate? choice)
    {
        var candidates = item.Input.Drafts
            .Where(x => kind == ProposalKind.Production
                ? x.LineNo is null
                : x.LineNo is not null && choice is { } c && x.VendorId == c.Sourcing.VendorId && x.Currency == c.Version.Currency)
            .Where(x => !proposals.Any(p => p.ChangesOrder == x.OrderNo && p.ChangesLine == x.LineNo))
            .OrderBy(x => x.DueDate)
            .ThenBy(x => x.OrderNo, DocumentNumbers.Comparer)
            .ThenBy(x => x.LineNo ?? 0)
            .ToArray();
        if (candidates.Length == 0)
        {
            return null;
        }

        var request = new DraftOrderJoinRequest(
            input.Company,
            input.LocationCode,
            item.Input.ItemNo,
            kind,
            input.AsOf,
            row.Date,
            row.Remaining,
            Window(item),
            item.Input.Parameters?.JoinDraftOrders ?? false,
            choice?.Sourcing.VendorId,
            choice?.Version.Currency,
            [.. candidates.Select(x => new DraftOrderCandidate(x.OrderNo, x.LineNo, x.OrderVersion, x.StartOrOrderDate, x.DueDate, x.Quantity))]);
        return rules.JoinDraftOrder(request).Candidate is { } index ? candidates[index] : null;
    }

    /// <summary>The quantity of a BOM line for <paramref name="scale"/> (quantity or batches), as Manufacturing plans an order's line: round6(per × (1 + scrap %) × scale).</summary>
    internal static decimal LineQuantity(BomLine line, decimal scale) => Round6(line.QuantityPer * (1m + (line.ScrapPercent / 100m)) * scale);

    /// <summary>
    /// C1-6: true when every line of <paramref name="version"/> is on <paramref name="order"/> as Manufacturing planned it for
    /// the order's quantity (same line number and item, planned, that expected quantity), so <c>production.change-order</c>
    /// with a new quantity rescales exactly those lines and overwrites no edit. Lines a person added after them do not matter.
    /// </summary>
    internal static bool Unedited(ProductionOrderState order, BomVersionState version)
    {
        for (var i = 0; i < version.Lines.Count; i++)
        {
            var line = version.Lines[i];
            var component = order.Components.FirstOrDefault(c => c.LineNo == i + 1);
            if (component is null || component.Unplanned || component.ItemNo != line.ComponentItemNo || component.ExpectedQuantity != LineQuantity(line, order.Quantity))
            {
                return false;
            }
        }

        return true;
    }

    private readonly record struct Candidate(SourcingInput Sourcing, SourcingVersion Version, DateOnly OrderDate, DateOnly Arrival, decimal Cost, bool OnTime);

    /// <summary>Every usable sourcing version of <paramref name="item"/> for a need on <paramref name="d"/>, with its order date, arrival and cost.</summary>
    private List<Candidate> Candidates(ItemPlan item, DateOnly d)
    {
        var candidates = new List<Candidate>();
        foreach (var sourcing in item.Input.Sourcings)
        {
            if (sourcing.VendorBlocked)
            {
                continue;
            }

            for (var i = 0; i < sourcing.Versions.Count; i++)
            {
                var v = sourcing.Versions[i];
                var o = Max(input.AsOf, d.AddDays(-v.LeadTimeDays), v.ValidFrom);
                if (i + 1 < sourcing.Versions.Count && o >= sourcing.Versions[i + 1].ValidFrom)
                {
                    continue;
                }

                if (v.Blocked)
                {
                    continue;
                }

                if (Rate(v.Currency, o, item.Input.ItemNo) is not { } r)
                {
                    continue;
                }

                var arrival = o.AddDays(v.LeadTimeDays);
                candidates.Add(new Candidate(sourcing, v, o, arrival, Round6(v.UnitPrice * r), arrival <= d));
            }
        }

        return candidates;
    }

    /// <summary>The rate of <paramref name="currency"/> on <paramref name="date"/>, or null with the warning <c>planning.rate-missing</c> (one per currency and date).</summary>
    private decimal? Rate(string currency, DateOnly date, string itemNo)
    {
        var (r, error) = rate(currency, date);
        if (error is null)
        {
            return r;
        }

        var day = PlanningHandlers.Day(date);
        Warn(
            PlanningErrors.RateMissing + "|" + currency + "|" + day,
            new TypedError(
                PlanningErrors.RateMissing,
                $"Sourcings in {currency} were skipped: no usable rate on {day} ({error}).",
                "itemNo",
                "plan-rate",
                new SuggestedCommand("currency.set-exchange-rate", "Set the exchange rate."),
                ErrorArgs.Of(("currency", currency), ("date", day), ("error", error), ("item", itemNo))));
        return null;
    }

    /// <summary>
    /// The sourcing version <c>planning.sourcing-choice</c> chooses for a need on <paramref name="d"/> (spec "Purchase
    /// proposals"), or null for none; <c>Declined</c> when the rule chose none of the candidates it was offered.
    /// </summary>
    private (Candidate? Choice, bool Declined) Choose(ItemPlan item, DateOnly d)
    {
        // The canonical order: vendor id (D, ordinal), then valid-from (the loader's order).
        var candidates = Candidates(item, d)
            .OrderBy(c => c.Sourcing.VendorId.ToString("D"), StringComparer.Ordinal)
            .ThenBy(c => c.Version.ValidFrom)
            .ToArray();
        var request = new SourcingChoiceRequest(
            input.Company,
            input.LocationCode,
            item.Input.ItemNo,
            input.AsOf,
            d,
            [.. candidates.Select(ToRequest)]);
        return rules.ChooseSourcing(request).Candidate is { } index
            ? (candidates[index], false)
            : (null, candidates.Length > 0);
    }

    /// <summary>A usable sourcing version as <c>planning.sourcing-choice</c> offers it.</summary>
    private static SourcingCandidate ToRequest(Candidate c) => new(
        c.Sourcing.VendorId,
        c.Sourcing.VendorName,
        c.Version.ValidFrom,
        c.Version.Currency,
        c.Version.UnitPrice,
        c.Version.LeadTimeDays,
        c.Version.MinimumQuantity,
        c.Version.OrderMultiple,
        c.OrderDate,
        c.Arrival,
        c.OnTime,
        c.Cost);

    /// <summary>
    /// The minimum a purchase is sized with (decision 23, #600): the larger of the chosen sourcing's and the item's, so a
    /// sourcing minimum below the item's never lowers it; the item's alone without a sourcing.
    /// </summary>
    private static decimal EffectiveMinimum(SourcingVersion? sourcing, ItemPlanningParametersState? item) =>
        Math.Max(sourcing?.MinimumQuantity ?? 0m, item?.MinimumQuantity ?? 0m);

    /// <summary>The multiple a purchase is sized with (decision 23, #600): the chosen sourcing's when set, else the item's.</summary>
    private static decimal EffectiveMultiple(SourcingVersion? sourcing, ItemPlanningParametersState? item) =>
        sourcing is { OrderMultiple: > 0m } ? sourcing.OrderMultiple : item?.OrderMultiple ?? 0m;

    private static DateOnly Max(DateOnly a, DateOnly b, DateOnly c) => a > b ? (a > c ? a : c) : (b > c ? b : c);

    /// <summary>Explodes the item's production proposals into planned-component demand of their inputs.</summary>
    private void Explode(ItemPlan item, HashSet<string> scope)
    {
        foreach (var proposal in proposals.Where(p => p.ItemNo == item.Input.ItemNo && p.Kind == ProposalKind.Production))
        {
            if (proposal.IsCut)
            {
                MaterialRow(proposal);
                continue;
            }

            if (proposal.Version is not { } version)
            {
                // No certified version of the BOM is valid on the start date: the proposal stands, its inputs are unknown.
                var day = PlanningHandlers.Day(proposal.StartDate!.Value);
                Warn(
                    PlanningErrors.NoBomVersion + "|" + item.Input.ItemNo + "|" + day,
                    new TypedError(
                        PlanningErrors.NoBomVersion,
                        $"{item.Input.ItemNo} has no certified BOM version valid on {day}, so the inputs of its proposal are not planned.",
                        "itemNo",
                        "plan-bom-version",
                        new SuggestedCommand(ContractNameAttribute.Of(typeof(CertifyBomVersion))!, "Certify a BOM version valid on that date."),
                        ErrorArgs.Of(("item", item.Input.ItemNo), ("date", day))));
                continue;
            }

            var scale = version.Kind == BomKind.CoProduct ? proposal.Batches ?? 0m : proposal.Quantity;
            var start = proposal.StartDate!.Value;

            // C1-6: a change proposal adds only the increase of each line of the order's own BOM version, dated the order's
            // start (asOf and past due when the start is before it).
            var date = proposal.ChangesOrder is not null && start < input.AsOf ? input.AsOf : start;
            for (var i = 0; i < version.Lines.Count; i++)
            {
                var line = version.Lines[i];
                var quantity = proposal.QuantityBefore is { } before
                    ? LineQuantity(line, scale) - LineQuantity(line, before)
                    : LineQuantity(line, scale);
                if (quantity <= 0m || !scope.Contains(line.ComponentItemNo))
                {
                    continue;
                }

                if (!planned.TryGetValue(line.ComponentItemNo, out var rows))
                {
                    planned[line.ComponentItemNo] = rows = [];
                }

                rows.Add(new RowBuilder(
                    RequirementKind.PlannedComponent,
                    proposal.Id,
                    i + 1,
                    start,
                    date,
                    date != start,
                    quantity));
            }
        }
    }

    // ---- an item's supply and rows ----------------------------------------------------------------------------------

    /// <summary>One item's supply and firm rows while it is planned.</summary>
    private sealed class ItemPlan
    {
        private readonly Planner planner;
        private readonly List<LotSlot> lots;
        private readonly List<ReceiptSlot> receipts;

        /// <summary>The item's stock and receipts in the order <c>planning.supply-order</c> takes them.</summary>
        private readonly List<object> supplies;

        /// <summary>X3 (PX3-5): each lot or receipt slot's place in the supply-order answer.</summary>
        private readonly Dictionary<object, int> ranks = new(ReferenceEqualityComparer.Instance);

        /// <summary>The item's lots in lot order, with what is still available.</summary>
        public IReadOnlyList<LotSlot> Lots => lots;

        /// <summary>The item's receipts in date order, with what is still outstanding.</summary>
        public IReadOnlyList<ReceiptSlot> Receipts => receipts;
        private readonly Dictionary<(string Order, int Line), List<(LotSlot? Slot, string? Lot, decimal Quantity)>> reserved = [];

        public ItemPlan(ItemInput item, PlanInput plan, Planner planner)
        {
            this.planner = planner;
            planner.current = item.ItemNo;
            Input = item;
            lots = [.. item.Lots.Select(l => new LotSlot(l))];
            receipts = [.. item.Receipts
                .OrderBy(r => r.Date)
                .ThenBy(r => r.OrderNo, DocumentNumbers.Comparer)
                .ThenBy(r => r.LineNo)
                .Select(r => new ReceiptSlot(r))];
            supplies = OrderSupplies(plan);
            for (var position = 0; position < supplies.Count; position++)
            {
                ranks[supplies[position]] = position;
            }

            var lotOrder = supplies.OfType<LotSlot>().ToArray();

            // Reservations hold stock before netting, in two passes so no lot is handed out twice: first every part
            // reserved for a lot takes it off that lot (at most what the lot has), then the parts for no lot take what
            // is left, in creation order, from the lots in the supply order's order.
            var entries = item.Reservations.OrderBy(e => e.CreationSequence).ToArray();
            var held = entries.Select(_ => new List<(LotSlot? Slot, string? Lot, decimal Quantity)>()).ToArray();
            for (var e = 0; e < entries.Length; e++)
            {
                foreach (var lot in entries[e].Lots.Where(l => l.Lot is not null && l.Quantity > 0m))
                {
                    var slot = lots.FirstOrDefault(s => s.Supply.Key == lot.Lot);
                    var take = slot is null ? 0m : Math.Min(lot.Quantity, slot.Available);
                    if (take > 0m)
                    {
                        slot!.Available -= take;
                        held[e].Add((slot, lot.Lot, take));
                    }
                }
            }

            for (var e = 0; e < entries.Length; e++)
            {
                foreach (var lot in entries[e].Lots.Where(l => l.Lot is null && l.Quantity > 0m))
                {
                    var left = lot.Quantity;
                    foreach (var slot in lotOrder)
                    {
                        if (left <= 0m)
                        {
                            break;
                        }

                        var take = Math.Min(left, slot.Available);
                        if (take > 0m)
                        {
                            slot.Available -= take;
                            left -= take;
                            held[e].Add((slot, slot.Supply.Key, take));
                        }
                    }
                }
            }

            for (var e = 0; e < entries.Length; e++)
            {
                var key = (entries[e].OrderNo, entries[e].ComponentLineNo);
                reserved[key] = reserved.TryGetValue(key, out var earlier) ? [.. earlier, .. held[e]] : held[e];
            }

            var rows = new List<RowBuilder>();
            foreach (var demand in item.Demands)
            {
                var date = demand.Date < plan.AsOf ? plan.AsOf : demand.Date;
                if (date > plan.HorizonEnd)
                {
                    continue;
                }

                rows.Add(new RowBuilder(demand.Kind, demand.OrderNo, demand.LineNo, demand.Date, date, demand.Date < plan.AsOf, demand.Quantity)
                {
                    PlannedLots = demand.PlannedLots,
                });
            }

            if (item.Parameters is { SafetyStock: > 0m } p)
            {
                rows.Add(new RowBuilder(RequirementKind.SafetyStock, null, 0, plan.AsOf, plan.AsOf, false, p.SafetyStock));
            }

            Rows = [.. rows.OrderBy(r => r, RowBuilder.DemandOrder)];
        }

        public ItemInput Input { get; }

        public IReadOnlyList<RowBuilder> Rows { get; }

        /// <summary>
        /// X3 (PX3-5): the position p in the item's <c>planning.supply-order</c> answer whose entry is <paramref name="slot"/>
        /// (a lot or receipt slot); null when the slot is not in it.
        /// </summary>
        public int? SupplyRank(object slot) => ranks.TryGetValue(slot, out var rank) ? rank : null;

        /// <summary>
        /// The item's lots and receipts in the order <c>planning.supply-order</c> answers (decision 6: once per item, before
        /// the reservations; an item with neither is not asked, erratum PXE9). The request lists the stock by lot (null
        /// first), then serial, and the receipts by order number, then line.
        /// </summary>
        private List<object> OrderSupplies(PlanInput plan)
        {
            object[] canonical =
            [
                .. lots.OrderBy(l => l.Supply.Lot, StringComparer.Ordinal).ThenBy(l => l.Supply.Serial, StringComparer.Ordinal),
                .. receipts.OrderBy(r => r.Receipt.OrderNo, StringComparer.Ordinal).ThenBy(r => r.Receipt.LineNo),
            ];
            if (canonical.Length == 0)
            {
                return [];
            }

            var request = new SupplyOrderRequest(
                plan.Company,
                plan.LocationCode,
                Input.ItemNo,
                plan.AsOf,
                [.. canonical.Select(s => s is LotSlot l
                    ? new SupplyEntry(CoverageSource.Stock, l.Supply.Lot, l.Supply.Serial, l.Supply.Expiry, null, 0, null, l.Supply.Quantity)
                    : new SupplyEntry(CoverageSource.Incoming, null, null, null, ((ReceiptSlot)s).Receipt.OrderNo, ((ReceiptSlot)s).Receipt.LineNo, ((ReceiptSlot)s).Receipt.Date, ((ReceiptSlot)s).Receipt.Quantity))]);
            return [.. planner.rules.OrderSupplies(request).Order.Select(i => canonical[i])];
        }

        /// <summary>Phase 1: each firm demand, in the demand rule's order, from its own reservation, stock, then receipts.</summary>
        public void NetFirmDemand()
        {
            foreach (var row in planner.OrderDemands(Input, PlanningPhase.Firm, Rows))
            {
                if (row.Kind == RequirementKind.ProductionComponent && reserved.TryGetValue((row.OrderNo!, row.LineNo), out var parts))
                {
                    for (var i = 0; i < parts.Count && row.Remaining > 0m; i++)
                    {
                        var take = Math.Min(row.Remaining, parts[i].Quantity);
                        if (take <= 0m)
                        {
                            continue;
                        }

                        parts[i] = (parts[i].Slot, parts[i].Lot, parts[i].Quantity - take);
                        row.Add(CoverageSource.Reserved, parts[i].Slot?.Supply.Lot ?? (parts[i].Slot is null ? parts[i].Lot : null), parts[i].Slot?.Supply.Serial, take);
                    }
                }

                // P3 (MRP75): a draft order's planned lots first, from the stock of those lots, then the usual order.
                foreach (var (lot, planned) in row.PlannedLots)
                {
                    if (row.Remaining <= 0m)
                    {
                        break;
                    }

                    var slot = lots.FirstOrDefault(l => l.Supply.Lot == lot && l.Supply.Serial is null);
                    var take = slot is null ? 0m : Math.Min(Math.Min(row.Remaining, planned), slot.Available);
                    if (take > 0m)
                    {
                        slot!.Available -= take;
                        row.Add(CoverageSource.Stock, lot, null, take, plannedLot: true);
                    }
                }

                TakeSupply(row);
            }
        }

        /// <summary>
        /// Covers what is left of <paramref name="row"/> from available stock and receipts in the supply rule's order (the
        /// built-in: stock in lot order, then receipts in date order); only receipts due on or before the row's date when
        /// <paramref name="onTimeOnly"/>.
        /// </summary>
        public void TakeSupply(RowBuilder row, bool onTimeOnly = false)
        {
            foreach (var supply in supplies)
            {
                if (row.Remaining <= 0m)
                {
                    return;
                }

                if (supply is LotSlot lot)
                {
                    var take = Math.Min(row.Remaining, lot.Available);
                    if (take > 0m)
                    {
                        lot.Available -= take;
                        row.Add(CoverageSource.Stock, lot.Supply.Lot, lot.Supply.Serial, take);
                    }

                    continue;
                }

                var slot = (ReceiptSlot)supply;
                if (onTimeOnly && slot.Receipt.Date > row.Date)
                {
                    continue;
                }

                var taken = Math.Min(row.Remaining, slot.Available);
                if (taken > 0m)
                {
                    slot.Available -= taken;
                    row.AddIncoming(slot.Receipt, taken);
                }
            }
        }
    }

    /// <summary>A lot (or serial, or untracked stock) of an item while it is planned: what is still available.</summary>
    private sealed class LotSlot(LotSupply supply)
    {
        public LotSupply Supply { get; } = supply;

        public decimal Available { get; set; } = supply.Quantity;
    }

    /// <summary>A scheduled receipt while it is planned: what is still outstanding.</summary>
    private sealed class ReceiptSlot(ReceiptSupply receipt)
    {
        public ReceiptSupply Receipt { get; } = receipt;

        public decimal Available { get; set; } = receipt.Quantity;
    }

    /// <summary>A requirement row while it is covered.</summary>
    private sealed class RowBuilder(RequirementKind kind, string? orderNo, int lineNo, DateOnly ownDate, DateOnly date, bool pastDue, decimal quantity)
    {
        /// <summary>Date, then kind rank, then document number in number order, then line.</summary>
        public static readonly IComparer<RowBuilder> DemandOrder = Comparer<RowBuilder>.Create((a, b) =>
        {
            var c = a.Date.CompareTo(b.Date);
            if (c == 0)
            {
                c = ((int)a.Kind).CompareTo((int)b.Kind);
            }

            if (c == 0)
            {
                c = DocumentNumbers.Comparer.Compare(a.OrderNo ?? "", b.OrderNo ?? "");
            }

            return c != 0 ? c : a.LineNo.CompareTo(b.LineNo);
        });

        private readonly List<CoveragePart> parts = [];

        public RequirementKind Kind { get; } = kind;

        public string? OrderNo { get; } = orderNo;

        public int LineNo { get; } = lineNo;

        public DateOnly OwnDate { get; } = ownDate;

        public DateOnly Date { get; } = date;

        public bool PastDue { get; } = pastDue;

        public decimal Quantity { get; } = quantity;

        public decimal Remaining { get; set; } = quantity;

        public decimal Uncovered { get; set; }

        /// <summary>P3: the planned lots of a draft production order's component line (MRP75), covered first in phase 1.</summary>
        public IReadOnlyList<(string Lot, decimal Quantity)> PlannedLots { get; init; } = [];

        public string? Document => OrderNo is null ? null : OrderNo + "/" + LineNo.ToString(CultureInfo.InvariantCulture);

        public void Add(CoverageSource source, string? lot, string? serial, decimal quantity, LotClass? lotClass = null, bool plannedLot = false)
        {
            parts.Add(new CoveragePart(source, lot, serial is null ? null : [serial], null, null, null, null, false, quantity, lotClass, plannedLot));
            Remaining -= quantity;
        }

        public void AddIncoming(ReceiptSupply receipt, decimal quantity, LotClass? lotClass = null)
        {
            parts.Add(new CoveragePart(CoverageSource.Incoming, null, null, receipt.OrderNo, receipt.LineNo, null, receipt.Date, receipt.Date > Date, quantity, lotClass));
            Remaining -= quantity;
        }

        public void AddProposed(ProposalBuilder proposal, decimal quantity, LotClass? lotClass = null)
        {
            if (parts.Count > 0 && parts[^1] is { Source: CoverageSource.Proposed } last && last.ProposalId == proposal.Id && last.Class == lotClass)
            {
                parts[^1] = last with { Quantity = last.Quantity + quantity };
            }
            else
            {
                parts.Add(new CoveragePart(CoverageSource.Proposed, null, null, null, null, proposal.Id, proposal.DueDate, proposal.DueDate > Date, quantity, lotClass));
            }

            Remaining -= quantity;
        }

        public RequirementRow ToRow(ItemInput item, PlanInput plan, string basis)
        {
            decimal Sum(CoverageSource s) => parts.Where(p => p.Source == s).Sum(p => p.Quantity);
            var uncovered = Uncovered + Math.Max(0m, Remaining);
            var status = uncovered > 0m ? CoverageStatus.Uncovered
                : parts.Any(p => p.Late) ? CoverageStatus.Late
                : parts.Any(p => p.Source == CoverageSource.Proposed) ? CoverageStatus.Proposed
                : CoverageStatus.Covered;
            return new RequirementRow(
                item.ItemNo + "|" + (Document ?? "safety-stock"),
                item.ItemNo,
                item.Level,
                Kind,
                Document,
                Date,
                PastDue,
                Quantity,
                Sum(CoverageSource.Reserved),
                Sum(CoverageSource.Stock),
                Sum(CoverageSource.Incoming),
                Sum(CoverageSource.Proposed),
                uncovered,
                status,
                [.. parts],
                plan.LocationCode,
                plan.AsOf,
                plan.HorizonDays,
                basis);
        }
    }

    /// <summary>A proposal while it is planned.</summary>
    private sealed partial class ProposalBuilder(string id, ProposalKind kind, ItemPlan item)
    {
        private readonly List<(string? Document, decimal Quantity)> pegging = [];

        public ItemPlan Item { get; } = item;

        public string Id { get; } = id;

        public ProposalKind Kind { get; } = kind;

        public string ItemNo { get; } = item.Input.ItemNo;

        public string? Alternative { get; init; }

        public Guid? VendorId { get; init; }

        public string? VendorName { get; init; }

        public string? Currency { get; init; }

        public decimal? UnitPrice { get; init; }

        public DateOnly? StartDate { get; init; }

        public DateOnly? OrderDate { get; init; }

        public DateOnly DueDate { get; init; }

        public bool Late { get; init; }

        public BomVersionState? Version { get; init; }

        /// <summary>The effective minimum: for a purchase with a chosen sourcing the larger of the sourcing's and the item's (#600), else the item's.</summary>
        public decimal Minimum { get; init; }

        /// <summary>The effective multiple: for a purchase with a chosen sourcing the sourcing's when set, else the item's (#600).</summary>
        public decimal Multiple { get; init; }

        /// <summary>The chosen sourcing's minimum (0 when unset) of a purchase with a sourcing; null otherwise (#600).</summary>
        public decimal? SourcingMinimum { get; init; }

        /// <summary>The chosen sourcing's multiple (0 when unset) of a purchase with a sourcing; null otherwise (#600).</summary>
        public decimal? SourcingMultiple { get; init; }

        /// <summary>C1: the draft order a change proposal raises; null for a new proposal.</summary>
        public string? ChangesOrder { get; init; }

        /// <summary>C1: the purchase order line a change proposal raises; null for production and new proposals.</summary>
        public int? ChangesLine { get; init; }

        /// <summary>C1: the order's version the plan read.</summary>
        public long? OrderVersion { get; init; }

        /// <summary>C1: the order's (line's) quantity before the change; null for a new proposal.</summary>
        public decimal? QuantityBefore { get; init; }

        public decimal Served { get; set; }

        public decimal Quantity { get; set; }

        public decimal? Batches { get; set; }

        /// <summary>Quantity − quantityBefore (a change proposal's, C1-5; 0 for a new one) − what it serves.</summary>
        public decimal Excess => Quantity - (QuantityBefore ?? 0m) - Served;

        /// <summary>Serves <paramref name="quantity"/> of <paramref name="row"/>: one pegging entry and one coverage part per row.</summary>
        public void Serve(RowBuilder row, decimal quantity)
        {
            Served += quantity;
            var document = row.Document;
            var at = pegging.Count > 0 && pegging[^1].Document == document && document is not null ? pegging.Count - 1 : -1;
            if (at >= 0)
            {
                pegging[at] = (document, pegging[at].Quantity + quantity);
            }
            else
            {
                pegging.Add((document, quantity));
            }

            row.AddProposed(this, quantity);
        }

        /// <summary>
        /// Sizes the proposal to what it serves by <c>planning.lot-size</c> (asked once per sizing, new or joined; the
        /// built-in: whole batches, or the minimum then a multiple, whole units for serials). A supply the cut step made is
        /// asked with <c>Cut</c> and its quantity as the floor (X3, PX3-7; erratum PE32(o)).
        /// </summary>
        public void Resize(Planner planner)
        {
            if (CutSupply)
            {
                SizeCut(planner, Served, new CutSupplySize(CoilLength, null, null, Quantity));
                return;
            }

            decimal? perBatch = Kind == ProposalKind.Production && Version is { Kind: BomKind.CoProduct } version
                ? version.Outputs.FirstOrDefault(o => o.ItemNo == ItemNo)?.QuantityPerBatch ?? (version.Outputs.Count > 0 ? version.Outputs[0].QuantityPerBatch : 1m)
                : null;
            Apply(planner.rules.SizeLot(LotRequest(planner, (QuantityBefore ?? 0m) + Served, perBatch, null)));
        }

        /// <summary>
        /// X3 (PX3-7): sizes a supply the cut step creates or resizes by <c>planning.lot-size</c> with <paramref name="cut"/>;
        /// the output per batch is the material's own on a co-product version, with no fallback (as the cut step sized before X3).
        /// On a resize the supply never shrinks: an answer below <see cref="CutSupplySize.Floor"/> (cuts already draw on its
        /// coils) leaves the quantity and batches it has, so a provider that ignores <c>Cut</c> never refuses the read.
        /// </summary>
        public void SizeCut(Planner planner, decimal served, CutSupplySize cut)
        {
            decimal? perBatch = Kind == ProposalKind.Production && Version is { Kind: BomKind.CoProduct } version
                && version.Outputs.FirstOrDefault(o => o.ItemNo == ItemNo)?.QuantityPerBatch is > 0m and var own
                    ? own
                    : null;
            var size = planner.rules.SizeLot(LotRequest(planner, served, perBatch, cut));
            if (cut.Floor is { } floor && size.Quantity < floor)
            {
                return;
            }

            Apply(size);
        }

        private void Apply(LotSize size)
        {
            Quantity = size.Quantity;
            Batches = size.Batches;
        }

        private LotSizeRequest LotRequest(Planner planner, decimal served, decimal? perBatch, CutSupplySize? cut) => new(
            planner.input.Company,
            planner.input.LocationCode,
            ItemNo,
            Kind,
            Id,
            Kind == ProposalKind.Purchase ? VendorId : null,
            Kind == ProposalKind.Production ? Alternative : null,
            (Kind == ProposalKind.Production ? StartDate : OrderDate) ?? DueDate,
            DueDate,
            served,
            Minimum,
            Multiple,
            Item.Input.Item?.Tracking == ItemTracking.Serial,
            perBatch,
            cut,
            Item.Input.Parameters?.MinimumQuantity ?? 0m,
            Item.Input.Parameters?.OrderMultiple ?? 0m,
            Kind == ProposalKind.Purchase ? SourcingMinimum : null,
            Kind == ProposalKind.Purchase ? SourcingMultiple : null,
            ChangesOrder,
            QuantityBefore);

        /// <summary>Adds <paramref name="quantity"/> to the pegging entry of <paramref name="document"/> (one entry per document).</summary>
        public void Peg(string document, decimal quantity)
        {
            Served += quantity;
            var at = pegging.FindIndex(p => p.Document == document);
            if (at >= 0)
            {
                pegging[at] = (document, pegging[at].Quantity + quantity);
            }
            else
            {
                pegging.Add((document, quantity));
            }
        }

        public ProposalRow ToRow(PlanInput plan, string basis, Planner planner) => new(
            Id,
            Kind,
            ItemNo,
            Kind == ProposalKind.Production ? Alternative : null,
            VendorId,
            VendorName,
            Currency,
            UnitPrice,
            Quantity,
            Batches,
            Excess,
            StartDate,
            OrderDate,
            DueDate,
            Late,
            [.. pegging.Select(p => new ProposalPegging(p.Document, p.Quantity))],
            ExcessPieces(),
            Cuts(planner),
            MaterialCost,
            ByProductValue,
            OperationCost,
            TotalCost,
            CostPerUnit,
            plan.LocationCode,
            plan.AsOf,
            plan.HorizonDays,
            basis,
            ChangesOrder,
            ChangesLine,
            OrderVersion,
            QuantityBefore);
    }
}

/// <summary>Document numbers in number order: the series text, then the number (so SO-2 comes before SO-10).</summary>
internal static class DocumentNumbers
{
    public static readonly IComparer<string> Comparer = Comparer<string>.Create(Compare);

    private static int Compare(string? a, string? b)
    {
        var (sa, na) = Split(a ?? "");
        var (sb, nb) = Split(b ?? "");
        var c = string.CompareOrdinal(sa, sb);
        if (c != 0)
        {
            return c;
        }

        c = na.Length.CompareTo(nb.Length);
        if (c != 0)
        {
            return c;
        }

        c = string.CompareOrdinal(na, nb);
        return c != 0 ? c : string.CompareOrdinal(a, b);
    }

    private static (string Series, string Number) Split(string no)
    {
        var end = no.Length;
        while (end > 0 && char.IsAsciiDigit(no[end - 1]))
        {
            end--;
        }

        return (no[..end], no[end..].TrimStart('0'));
    }
}
