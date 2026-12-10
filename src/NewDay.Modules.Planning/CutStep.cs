using System.Globalization;
using NewDay.Kernel;
using NewDay.Modules.Inventory;
using NewDay.Modules.Manufacturing;

namespace NewDay.Modules.Planning;

/// <summary>
/// The cut step of docs/specs/planning.md P2 ("Cutting"): for a cut item, step 3 of phase 2 takes the fitting candidates (an
/// alternative of the item and a coil of its pattern's input) in the order <c>planning.cut-candidate-order</c> answers (its
/// built-in: class rank, cost per unit, available length, alternative, input item, coil key), first-fit decreasing; then
/// new supply of the material by its replenishment (a purchase whose vendor <c>planning.sourcing-choice</c> chooses, or a
/// production proposal, erratum PE32), the offer the cut slot puts first, sized by <c>planning.lot-size</c> and cut from
/// its virtual coils (planning-extensions X3). Pure: no clock, no I/O.
/// </summary>
internal sealed partial class Planner
{
    private readonly Dictionary<string, List<CoilSource>> sources = new(StringComparer.Ordinal);

    private static decimal Round2(decimal value) => decimal.Round(value, 2, MidpointRounding.AwayFromZero);

    private static decimal Round3(decimal value) => decimal.Round(value, 3, MidpointRounding.AwayFromZero);

    /// <summary>The cut step for what is left of <paramref name="row"/> of the cut item <paramref name="item"/>.</summary>
    private void Cut(ItemPlan item, RowBuilder row)
    {
        var patterns = item.Input.Patterns
            .Where(p => plans.ContainsKey(p.InputItemNo) && item.Input.Boms.ContainsKey(p.Alternative))
            .OrderBy(p => p.Alternative, StringComparer.Ordinal)
            .ToArray();

        foreach (var candidate in Candidates(item, row, patterns))
        {
            if (row.Remaining <= 0m)
            {
                return;
            }

            if (candidate.Own is { } own)
            {
                // A late receipt of the cut item itself (class 4): no cut, an incoming part.
                var take = Math.Min(row.Remaining, own.Available);
                if (take > 0m)
                {
                    own.Available -= take;
                    row.AddIncoming(own.Receipt, take, LotClass.Incoming);
                }

                continue;
            }

            // A group of equal virtual coils is one candidate: its coils are cut one after another (erratum PE32).
            while (TakeCoil(item, row, candidate.Pattern!, candidate.Source!, candidate.Group) > 0m && candidate.Group is { Count: > 0 })
            {
            }
        }

        // New supply of a material (class 5) for what is still uncovered; each one gives at least a batch, or it is dropped
        // and the rest stays uncovered.
        while (row.Remaining > 0m && Supply(item, row, patterns))
        {
        }

        if (row.Remaining > 0m)
        {
            row.Uncovered += row.Remaining;
            row.Remaining = 0m;
        }
    }

    /// <summary>
    /// The fitting candidates of a requirement, in the order <c>planning.cut-candidate-order</c> answers at stage
    /// <c>coils</c> (X3, PX3-1): asked once, with the candidates in canonical order, when there is at least one.
    /// </summary>
    private List<CutCandidate> Candidates(ItemPlan item, RowBuilder row, CutPatternState[] patterns)
    {
        var list = new List<(CutCandidate Candidate, CutCandidateEntry Entry)>();
        foreach (var pattern in patterns)
        {
            var material = plans[pattern.InputItemNo];
            foreach (var source in Sources(material, item))
            {
                if (source.Skip || (source.Width ?? 0m) < pattern.UsedWidth)
                {
                    continue;
                }

                // A lot is one coil; a virtual source's groups are numbered by group order, a left-over coil first (PE32(7)).
                var groups = source.Coils.OrderBy(g => g, GroupOrder).ToArray();
                for (var index = 0; index < groups.Length; index++)
                {
                    var group = groups[index];
                    var left = source.Left(group);
                    var (date, _) = Target(item, pattern.Alternative, source.AvailableOn, row.Date);
                    var option = Option(item, pattern, date, warn: false);
                    if (left < (option?.Ell ?? pattern.PieceLength))
                    {
                        continue;
                    }

                    var cost = CostPerUnit(source.Cost, option);
                    var kind = source.Slot is not null ? CutSourceKind.Lot : source.Receipt is not null ? CutSourceKind.Receipt : CutSourceKind.PlannedSupply;
                    var rank = source.Slot is { } lot ? material.SupplyRank(lot) : source.Receipt is { } receipt ? material.SupplyRank(receipt) : null;
                    list.Add((
                        new CutCandidate(pattern, source, group, null),
                        new CutCandidateEntry(
                            kind,
                            source.Class,
                            pattern.Alternative,
                            pattern.InputItemNo,
                            source.Lot,
                            source.OrderNo,
                            source.LineNo ?? 0,
                            source.Supply?.Id,
                            group is null ? 0 : index,
                            group?.Count ?? 1,
                            source.Width,
                            left,
                            kind == CutSourceKind.Lot ? null : source.AvailableOn,
                            date,
                            option?.Ell,
                            option?.N,
                            source.Cost,
                            cost,
                            rank,
                            null)));
                }
            }
        }

        // The cut item's own late receipts are class 4 candidates (no width or length test).
        foreach (var slot in item.Receipts.Where(r => r.Available > 0m && r.Receipt.Date > row.Date))
        {
            list.Add((
                new CutCandidate(null, null, null, slot),
                new CutCandidateEntry(
                    CutSourceKind.OwnReceipt, LotClass.Incoming, null, null, null, slot.Receipt.OrderNo, slot.Receipt.LineNo, null, 0, 1, null,
                    slot.Available, slot.Receipt.Date, null, null, null, null, null, item.SupplyRank(slot), null)));
        }

        if (list.Count == 0)
        {
            return [];
        }

        var canonical = list.OrderBy(x => x.Entry, CanonicalCoils).ToArray();
        var order = rules.OrderCutCandidates(new CutCandidateOrderRequest(
            input.Company,
            input.LocationCode,
            item.Input.ItemNo,
            input.AsOf,
            CutStage.Coils,
            row.Kind,
            row.OrderNo,
            row.LineNo,
            row.Date,
            row.Remaining,
            [.. canonical.Select(x => x.Entry)])).Order;
        return [.. order.Select(i => canonical[i].Candidate)];
    }

    /// <summary>A source's coil groups by group order, a left-over coil before the group's whole coils (PE32(7)).</summary>
    private static readonly IComparer<CoilGroup?> GroupOrder = Comparer<CoilGroup?>.Create(CoilGroup.Compare);

    /// <summary>
    /// The canonical order of stage <c>coils</c> (spec X3): alternative, input item (ordinal), lots before receipts before
    /// planned supply, each by its key (lot, order number and line, proposal id; ordinal), then the coil; the own receipts
    /// last, by order number (ordinal), then line.
    /// </summary>
    private static readonly IComparer<CutCandidateEntry> CanonicalCoils = Comparer<CutCandidateEntry>.Create((a, b) =>
    {
        var ownA = a.Source == CutSourceKind.OwnReceipt;
        var ownB = b.Source == CutSourceKind.OwnReceipt;
        var c = ownA.CompareTo(ownB);
        if (c == 0)
        {
            c = string.CompareOrdinal(a.Alternative, b.Alternative);
        }

        if (c == 0)
        {
            c = string.CompareOrdinal(a.InputItemNo, b.InputItemNo);
        }

        if (c == 0)
        {
            c = ((int)a.Source).CompareTo((int)b.Source);
        }

        if (c == 0)
        {
            c = string.CompareOrdinal(a.Lot, b.Lot);
        }

        if (c == 0)
        {
            c = string.CompareOrdinal(a.OrderNo, b.OrderNo);
        }

        if (c == 0)
        {
            c = a.LineNo.CompareTo(b.LineNo);
        }

        if (c == 0)
        {
            c = string.CompareOrdinal(a.ProposalId, b.ProposalId);
        }

        return c != 0 ? c : a.Coil.CompareTo(b.Coil);
    });

    /// <summary>The cost per unit of a cut on <paramref name="option"/> at material cost <paramref name="m"/>; null when either is unknown.</summary>
    private static decimal? CostPerUnit(decimal? m, CutOption? option) =>
        option is null || m is not { } cost ? null : Round6(((cost * option.Ell) - option.ByProduct + option.Operation) / option.N);

    /// <summary>
    /// The proposal a cut of <paramref name="alternative"/> available on <paramref name="availableOn"/> would go into for a need
    /// on <paramref name="d"/>: the latest proposal of the item and alternative when its due date is within the batching window
    /// and it starts on or after the coil's availability (its start kept), else a new one and its start.
    /// </summary>
    private (DateOnly Start, ProposalBuilder? Join) Target(ItemPlan item, string alternative, DateOnly availableOn, DateOnly d)
    {
        // Only a cut proposal can be joined by a cut (erratum PE32(n)).
        var latest = proposals.LastOrDefault(p => p.ItemNo == item.Input.ItemNo && p.Cut is not null && p.Alternative == alternative);
        if (latest is not null && latest.DueDate >= d.AddDays(-Window(item)) && latest.StartDate >= availableOn)
        {
            return (latest.StartDate!.Value, latest);
        }

        var start = d.AddDays(-Lead(item));
        if (start < input.AsOf)
        {
            start = input.AsOf;
        }

        return (start < availableOn ? availableOn : start, null);
    }

    /// <summary>
    /// The pattern on the BOM version valid on <paramref name="date"/>: its piece length ℓ (with the line's scrap, erratum
    /// PE32), geometric length, output per batch, by-product value and run cost per batch. Null when no version is valid then
    /// (<c>planning.no-bom-version</c>) or the pattern does not match it (<c>planning.pattern-mismatch</c>), each warned
    /// once when <paramref name="warn"/>.
    /// </summary>
    private CutOption? Option(ItemPlan item, CutPatternState pattern, DateOnly date, bool warn)
    {
        var version = PlanLoader.ValidOn(item.Input.Boms[pattern.Alternative], date);
        if (version is null)
        {
            if (warn)
            {
                WarnNoBomVersion(item.Input.ItemNo, date, "so its cut there is not planned");
            }

            return null;
        }

        if (!CutPatterns.Matches(pattern, version, plans.GetValueOrDefault(pattern.InputItemNo)?.Input.Item))
        {
            if (warn)
            {
                Warn(
                    PlanningErrors.PatternMismatch + "|" + item.Input.ItemNo + "|" + pattern.Alternative + "|" + version.VersionCode,
                    new TypedError(
                        PlanningErrors.PatternMismatch,
                        $"The cutting pattern of {item.Input.ItemNo} alternative {pattern.Alternative} does not match BOM version {version.VersionCode}.",
                        "itemNo",
                        "pattern-matches-bom-version",
                        new SuggestedCommand(PlanningHandlers.Name<SetCutPattern>(), "Set the cutting pattern again for that version."),
                        ErrorArgs.Of(("item", item.Input.ItemNo), ("alternative", pattern.Alternative), ("version", version.VersionCode))));
            }

            return null;
        }

        var n = version.Outputs.Where(o => o.ItemNo == item.Input.ItemNo).Sum(o => o.QuantityPerBatch);
        var line = version.Lines[0];
        var ell = Ell(line);
        if (n <= 0m || ell <= 0m)
        {
            return null;
        }

        var byProduct = version.Outputs.Where(o => o.Role == BomOutputRole.ByProduct).Sum(o => (o.FixedValue ?? 0m) * o.QuantityPerBatch);
        return new CutOption(pattern, version, ell, line.QuantityPer, n, byProduct, Operation(item, date));
    }

    /// <summary>ℓ: the line's quantity per batch with its scrap, round6, as Manufacturing's order consumes it (PE20, PE32).</summary>
    private static decimal Ell(BomLine line) => Round6(line.QuantityPer * (1m + (line.ScrapPercent / 100m)));

    /// <summary>Warns <c>planning.no-bom-version</c> once per item and date.</summary>
    private void WarnNoBomVersion(string itemNo, DateOnly date, string what)
    {
        var day = PlanningHandlers.Day(date);
        Warn(
            PlanningErrors.NoBomVersion + "|" + itemNo + "|" + day,
            new TypedError(
                PlanningErrors.NoBomVersion,
                $"{itemNo} has no certified BOM version valid on {day}, {what}.",
                "itemNo",
                "plan-bom-version",
                new SuggestedCommand(ContractNameAttribute.Of(typeof(CertifyBomVersion))!, "Certify a BOM version valid on that date."),
                ErrorArgs.Of(("item", itemNo), ("date", day))));
    }

    /// <summary>The run cost of one batch: Σ run hours × (labour rate × crew + machine rate) at the rates valid on <paramref name="date"/>.</summary>
    private decimal Operation(ItemPlan item, DateOnly date)
    {
        var routing = item.Input.Routing?.Versions
            .Where(v => v.Status == VersionStatus.Certified && v.ValidFrom <= date)
            .OrderBy(v => v.ValidFrom)
            .LastOrDefault();
        var cost = 0m;
        foreach (var op in routing?.Operations ?? [])
        {
            if (input.WorkCenters.GetValueOrDefault(op.WorkCenterCode) is { } center && WorkCenterRates.On(center.Rates, date) is { } rate)
            {
                cost += op.RunHours * ((rate.LabourRate * op.CrewSize) + rate.MachineRate);
            }
        }

        return cost;
    }

    /// <summary>Takes whole batches from one coil of <paramref name="source"/> for <paramref name="row"/>; returns the batches taken.</summary>
    private decimal TakeCoil(ItemPlan item, RowBuilder row, CutPatternState pattern, CoilSource source, CoilGroup? group)
    {
        if (row.Remaining <= 0m || group is { Count: <= 0 })
        {
            return 0m;
        }

        var (start, join) = Target(item, pattern.Alternative, source.AvailableOn, row.Date);
        if (Option(item, pattern, start, warn: true) is not { } option)
        {
            return 0m;
        }

        var cutOn = join?.Cut ?? option;
        var needed = Math.Ceiling(row.Remaining / cutOn.N);
        var batches = Math.Min(needed, Math.Floor(source.Left(group) / cutOn.Ell));
        if (batches <= 0m)
        {
            return 0m;
        }

        var proposal = join;
        if (proposal is null)
        {
            var due = start.AddDays(Lead(item));
            proposal = new ProposalBuilder("P-" + (proposals.Count + 1).ToString(CultureInfo.InvariantCulture), ProposalKind.Production, item)
            {
                Alternative = pattern.Alternative,
                StartDate = start,
                DueDate = due,
                Late = due > row.Date,
                Version = option.Version,
                Cut = option,
            };
            proposal.Batches = 0m;
            proposals.Add(proposal);
        }

        var cut = proposal.Cut!;
        proposal.Batches = (proposal.Batches ?? 0m) + batches;
        proposal.Quantity = proposal.Batches.Value * cut.N;
        proposal.Serve(row, Math.Min(row.Remaining, batches * cut.N));
        var length = batches * cut.Ell;
        source.Use(group, length);
        proposal.AddCut(source, batches, length);
        source.Supply?.Peg(proposal.Id + "/1", length);
        return batches;
    }

    /// <summary>
    /// New supply of a material for what is left of <paramref name="row"/>, by the material's replenishment (erratum PE32;
    /// X3 PX3-3, PX3-4): per alternative in code order, a purchase of the version <c>planning.sourcing-choice</c> chooses among
    /// the fitting usable ones (asked with each one's cut cost per unit), or a production proposal of the material; none gives
    /// no supply (<c>planning.replenishment-none</c>). <c>planning.cut-candidate-order</c> (stage <c>new-supply</c>) orders the
    /// offers and the first is made. The supply, sized by <c>planning.lot-size</c> with <c>Cut</c>, becomes class 5 virtual
    /// coils the cut draws on. With no offer left, a purchase with no vendor of the first fitting alternative's input (erratum
    /// PE31 (e)). False when nothing could be cut (the supply is then dropped).
    /// </summary>
    private bool Supply(ItemPlan item, RowBuilder row, CutPatternState[] patterns)
    {
        var s = row.Date.AddDays(-Lead(item));
        var options = new List<SupplyOption>();
        var declined = new HashSet<string>(StringComparer.Ordinal);
        foreach (var pattern in patterns)
        {
            var material = plans[pattern.InputItemNo];
            switch (material.Input.Replenishment)
            {
                case PlanningReplenishment.Purchase:
                    if (!HasNominalWidth(material))
                    {
                        break;
                    }

                    if (CutPurchase(item, row, pattern, material, s, out var wasDeclined) is { } purchase)
                    {
                        options.Add(purchase);
                    }
                    else if (wasDeclined)
                    {
                        declined.Add(material.Input.ItemNo);
                    }

                    break;
                case PlanningReplenishment.Production when material.Input.IsCut:
                    // A slitting chain (the material is itself cut from coils) is not planned in P2 (erratum PE32(n)).
                    WarnCutChain(item, material);
                    break;
                case PlanningReplenishment.Production:
                    if (!HasNominalWidth(material))
                    {
                        break;
                    }

                    var (from, due) = P1Dates(material, s);
                    if (Fit(item, row, pattern, material, due) is { } produced)
                    {
                        options.Add(new SupplyOption(pattern, material, null, true, from, due, due <= s, Lead(material), Average(material), produced.Option, produced.Start));
                    }

                    break;
                default:
                    WarnReplenishmentNone(material);
                    break;
            }
        }

        ProposalBuilder supply;
        SupplyOption chosen;
        if (options.Count > 0)
        {
            // The offers in canonical order: alternative (ordinal; the patterns' order), at most one per alternative.
            var order = rules.OrderCutCandidates(new CutCandidateOrderRequest(
                input.Company,
                input.LocationCode,
                item.Input.ItemNo,
                input.AsOf,
                CutStage.NewSupply,
                row.Kind,
                row.OrderNo,
                row.LineNo,
                row.Date,
                row.Remaining,
                [.. options.Select(Offer)])).Order;
            chosen = options[order[0]];
            var material = chosen.Material;
            var p = material.Input.Parameters;
            var id = "P-" + (proposals.Count + 1).ToString(CultureInfo.InvariantCulture);
            if (chosen.Sourcing is { } c)
            {
                supply = new ProposalBuilder(id, ProposalKind.Purchase, material)
                {
                    VendorId = c.Sourcing.VendorId,
                    VendorName = c.Sourcing.VendorName,
                    Currency = c.Version.Currency,
                    UnitPrice = c.Version.UnitPrice,
                    OrderDate = c.OrderDate,
                    DueDate = c.Arrival,
                    Late = c.Arrival > s,
                    Minimum = EffectiveMinimum(c.Version, p),
                    Multiple = EffectiveMultiple(c.Version, p),
                    SourcingMinimum = c.Version.MinimumQuantity,
                    SourcingMultiple = c.Version.OrderMultiple,
                };
            }
            else
            {
                supply = new ProposalBuilder(id, ProposalKind.Production, material)
                {
                    Alternative = material.Input.Alternative,
                    StartDate = chosen.Start,
                    DueDate = chosen.Arrival,
                    Late = chosen.Arrival > s,
                    Version = PlanLoader.ValidOn(material.Input.Bom, chosen.Start),
                    Minimum = p?.MinimumQuantity ?? 0m,
                    Multiple = p?.OrderMultiple ?? 0m,
                };
            }
        }
        else if (Vendorless(item, row, patterns, s) is { } fallback)
        {
            // No offer left: P1's purchase with no vendor, dated with the material's lead time (erratum PE31 (e); X3 PX3-4).
            // A declined material warns planning.cut-sourcing-declined only, not also planning.no-sourcing (PX53, PX53b).
            chosen = fallback;
            var material = chosen.Material;
            if (!declined.Contains(material.Input.ItemNo))
            {
                WarnNoSourcing(material);
            }

            supply = new ProposalBuilder("P-" + (proposals.Count + 1).ToString(CultureInfo.InvariantCulture), ProposalKind.Purchase, material)
            {
                OrderDate = chosen.Start,
                DueDate = chosen.Arrival,
                Late = chosen.Arrival > s,
                Minimum = material.Input.Parameters?.MinimumQuantity ?? 0m,
                Multiple = material.Input.Parameters?.OrderMultiple ?? 0m,
            };
        }
        else
        {
            return false;
        }

        var nominal = chosen.Material.Input.Parameters!;
        supply.CoilLength = nominal.NominalLength is > 0m ? nominal.NominalLength : null;
        supply.CutSupply = true;

        // The supply's size is planning.lot-size's answer with Cut (PX3-7): built-in whole coils of the nominal length.
        var cutBatches = Math.Ceiling(row.Remaining / chosen.Option.N);
        supply.SizeCut(this, cutBatches * chosen.Option.Ell, new CutSupplySize(supply.CoilLength, chosen.Option.Ell, cutBatches, null));
        var source = CoilSource.Virtual(LotClass.Purchase, supply.Id, null, null, supply, null, supply.DueDate, nominal.NominalWidth, chosen.M, Split(supply.Quantity, nominal.NominalLength));
        var list = Sources(chosen.Material, item);
        list.Add(source);
        proposals.Add(supply);

        var taken = 0m;
        foreach (var group in source.Coils.OfType<CoilGroup>().ToArray())
        {
            while (row.Remaining > 0m && group.Count > 0)
            {
                var batches = TakeCoil(item, row, chosen.Pattern, source, group);
                if (batches <= 0m)
                {
                    break;
                }

                taken += batches;
            }
        }

        if (taken > 0m)
        {
            return true;
        }

        // Never leave a supply in the plan that no cut draws on (erratum PE32).
        proposals.Remove(supply);
        list.Remove(source);
        return false;
    }

    /// <summary>
    /// X3 (PX3-3, PX3-4): the purchase offer of one alternative. The fitting usable versions of its material (each costed on
    /// its own join and start) are offered to <c>planning.sourcing-choice</c> in X1's canonical order with the cut need; the
    /// chosen one is the offer. Null when no version fits (nothing is asked), or when the rule declines (warned
    /// <c>planning.cut-sourcing-declined</c>; <paramref name="declined"/> true).
    /// </summary>
    private SupplyOption? CutPurchase(ItemPlan item, RowBuilder row, CutPatternState pattern, ItemPlan material, DateOnly s, out bool declined)
    {
        declined = false;
        var fitting = new List<(Candidate Sourcing, CutOption Option, DateOnly Start)>();
        foreach (var sourcing in Candidates(material, s))
        {
            if (Fit(item, row, pattern, material, sourcing.Arrival) is { } fit)
            {
                fitting.Add((sourcing, fit.Option, fit.Start));
            }
        }

        if (fitting.Count == 0)
        {
            return null;
        }

        // X1's canonical order: vendor id (D, ordinal), then valid-from.
        var canonical = fitting
            .OrderBy(f => f.Sourcing.Sourcing.VendorId.ToString("D"), StringComparer.Ordinal)
            .ThenBy(f => f.Sourcing.Version.ValidFrom)
            .ToArray();
        var request = new SourcingChoiceRequest(
            input.Company,
            input.LocationCode,
            material.Input.ItemNo,
            input.AsOf,
            s,
            [.. canonical.Select(f => ToRequest(f.Sourcing))],
            new SourcingCutNeed(item.Input.ItemNo, pattern.Alternative, [.. canonical.Select(f => CostPerUnit(f.Sourcing.Cost, f.Option))]));
        if (rules.ChooseSourcing(request).Candidate is not { } index)
        {
            declined = true;
            WarnCutSourcingDeclined(item, material);
            return null;
        }

        var (c, option, start) = canonical[index];
        return new SupplyOption(pattern, material, c, false, c.OrderDate, c.Arrival, c.Arrival <= s, c.Version.LeadTimeDays, c.Cost, option, start);
    }

    /// <summary>A new-supply offer as <c>planning.cut-candidate-order</c> sees it (stage <c>new-supply</c>).</summary>
    private static CutCandidateEntry Offer(SupplyOption o) => new(
        o.Produce ? CutSourceKind.NewProduction : CutSourceKind.NewPurchase,
        LotClass.Purchase,
        o.Pattern.Alternative,
        o.Material.Input.ItemNo,
        null,
        null,
        0,
        null,
        0,
        0,
        o.Material.Input.Parameters?.NominalWidth,
        null,
        o.Arrival,
        o.CutStart,
        o.Option.Ell,
        o.Option.N,
        o.M,
        o.CutCost,
        null,
        new CutSupplyOffer(
            o.Sourcing?.Sourcing.VendorId,
            o.Sourcing?.Sourcing.VendorName,
            o.Sourcing?.Version.ValidFrom,
            o.Sourcing?.Version.Currency,
            o.Sourcing?.Version.UnitPrice,
            o.Lead,
            o.Start,
            o.Arrival,
            o.OnTime));

    /// <summary>
    /// X3 (PX3-4): <c>planning.cut-sourcing-declined</c>, once per material and provider, with the arg <c>cutItem</c>; the
    /// provider is left out when none is bound and a refinement declined (erratum PXE23).
    /// </summary>
    private void WarnCutSourcingDeclined(ItemPlan item, ItemPlan material)
    {
        var (itemNo, materialNo) = (item.Input.ItemNo, material.Input.ItemNo);
        var provider = rules.SourcingProvider;
        Warn(
            PlanningErrors.CutSourcingDeclined + "|" + materialNo + "|" + provider,
            new TypedError(
                PlanningErrors.CutSourcingDeclined,
                $"The company's vendor choice{(provider is null ? "" : $" ({provider})")} chose none of the vendors for {materialNo}, so {materialNo} is not bought for cutting {itemNo}.",
                "itemNo",
                "plan-sourcing-chosen",
                new SuggestedCommand(ContractNameAttribute.Of(typeof(SetRuleBinding))!, $"Bind {PlanningRules.SourcingChoiceSlot} to another provider or to {RuleBindings.BuiltIn}."),
                ErrorArgs.Of(("item", materialNo), ("provider", provider), ("cutItem", itemNo))));
    }

    /// <summary>
    /// The cut option of <paramref name="pattern"/> for supply of <paramref name="material"/> arriving on
    /// <paramref name="arrival"/>, and the start the cut would use (joining included); null (warned) when no BOM version or a
    /// mismatch, and null when the material's coils do not fit it.
    /// </summary>
    private (CutOption Option, DateOnly Start)? Fit(ItemPlan item, RowBuilder row, CutPatternState pattern, ItemPlan material, DateOnly arrival)
    {
        var (start, join) = Target(item, pattern.Alternative, arrival, row.Date);
        var option = Option(item, pattern, start, warn: true);
        var cutOn = join?.Cut ?? option;
        return option is not null && cutOn is not null && Fits(material, pattern, cutOn) ? (cutOn, start) : null;
    }

    /// <summary>The vendorless purchase of PE31 (e): the first alternative (code order) whose purchased input's coils fit it.</summary>
    private SupplyOption? Vendorless(ItemPlan item, RowBuilder row, CutPatternState[] patterns, DateOnly s)
    {
        foreach (var pattern in patterns)
        {
            var material = plans[pattern.InputItemNo];
            if (material.Input.Replenishment != PlanningReplenishment.Purchase || material.Input.Parameters?.NominalWidth is null)
            {
                continue;
            }

            var (order, due) = P1Dates(material, s);
            if (Fit(item, row, pattern, material, due) is { } fit)
            {
                return new SupplyOption(pattern, material, null, false, order, due, due <= s, Lead(material), null, fit.Option, fit.Start);
            }
        }

        return null;
    }

    /// <summary>P1's dates of a proposal without a sourcing needed on <paramref name="need"/>: start (or order) need − lead, due need; moved to <c>asOf</c> when earlier.</summary>
    private (DateOnly Start, DateOnly Due) P1Dates(ItemPlan material, DateOnly need)
    {
        var lead = Lead(material);
        var start = need.AddDays(-lead);
        return start < input.AsOf ? (input.AsOf, input.AsOf.AddDays(lead)) : (start, need);
    }

    /// <summary>Whether supply of <paramref name="material"/> fits <paramref name="pattern"/>: its nominal width, and a nominal length of at least ℓ (PE32).</summary>
    private static bool Fits(ItemPlan material, CutPatternState pattern, CutOption option) =>
        material.Input.Parameters is { NominalWidth: { } width } p
        && width >= pattern.UsedWidth
        && (p.NominalLength is not { } length || length >= option.Ell);

    /// <summary>True when the material has a nominal width; else warns <c>planning.nominal-width-missing</c> once (its virtual coils fit nothing).</summary>
    private bool HasNominalWidth(ItemPlan material)
    {
        if (material.Input.Parameters?.NominalWidth is not null)
        {
            return true;
        }

        var itemNo = material.Input.ItemNo;
        Warn(
            PlanningErrors.NominalWidthMissing + "|" + itemNo,
            new TypedError(
                PlanningErrors.NominalWidthMissing,
                $"{itemNo} has no nominal width, so its incoming and proposed coils are not cut.",
                "itemNo",
                "virtual-coils-need-nominal-width",
                new SuggestedCommand(PlanningHandlers.Name<SetItemPlanningParameters>(), "Set the item's nominal width."),
                ErrorArgs.Of(("item", itemNo))));
        return false;
    }

    private void WarnCutChain(ItemPlan item, ItemPlan material)
    {
        var (itemNo, materialNo) = (item.Input.ItemNo, material.Input.ItemNo);
        Warn(
            PlanningErrors.CutChainUnsupported + "|" + itemNo + "|" + materialNo,
            new TypedError(
                PlanningErrors.CutChainUnsupported,
                $"{materialNo} is itself cut from coils, so the plan does not propose supply of it for {itemNo}.",
                "itemNo",
                "no-cut-chains",
                new SuggestedCommand(PlanningHandlers.Name<SetItemPlanningParameters>(), "Plan the material on its own first, or order it by hand."),
                ErrorArgs.Of(("item", itemNo), ("material", materialNo))));
    }

    private void WarnReplenishmentNone(ItemPlan material)
    {
        var itemNo = material.Input.ItemNo;
        Warn(
            PlanningErrors.ReplenishmentNone + "|" + itemNo,
            new TypedError(
                PlanningErrors.ReplenishmentNone,
                $"{itemNo} is not replenished by planning; part of its demand is uncovered.",
                "itemNo",
                "plan-replenishment",
                new SuggestedCommand(PlanningHandlers.Name<SetItemPlanningParameters>(), "Set a replenishment for the item."),
                ErrorArgs.Of(("item", itemNo))));
    }

    private void WarnNoSourcing(ItemPlan material)
    {
        var itemNo = material.Input.ItemNo;
        Warn(
            PlanningErrors.NoSourcing + "|" + itemNo,
            new TypedError(
                PlanningErrors.NoSourcing,
                $"{itemNo} has no usable sourcing; its purchase proposal has no vendor.",
                "itemNo",
                "plan-sourcing",
                new SuggestedCommand(PlanningHandlers.Name<SetSourcing>(), "Set a sourcing for the item."),
                ErrorArgs.Of(("item", itemNo))));
    }

    /// <summary>The stock's average cost of a material, round6; null with nothing on hand (unknown, never 0; erratum PE32).</summary>
    private static decimal? Average(ItemPlan material) =>
        material.Input.Stock is { Quantity: > 0m } stock ? Round6(stock.Value / stock.Quantity) : null;

    /// <summary>A quantity as groups of equal virtual coils of the nominal length, the last one shorter (one coil when it is not set).</summary>
    private static List<CoilGroup> Split(decimal quantity, decimal? nominalLength)
    {
        if (quantity <= 0m)
        {
            return [];
        }

        if (nominalLength is not { } n || n <= 0m)
        {
            return [new CoilGroup(quantity, 1, 0)];
        }

        var full = (int)Math.Floor(quantity / n);
        var rest = quantity - (full * n);
        var groups = new List<CoilGroup>();
        if (full > 0)
        {
            groups.Add(new CoilGroup(n, full, 0));
        }

        if (rest > 0m)
        {
            groups.Add(new CoilGroup(rest, 1, 1));
        }

        return groups;
    }

    /// <summary>
    /// The coil sources of a material: its lots (classes 1–3) and open receipts (class 4, split into virtual coils when first
    /// used, after phase 1), then the supply the cut step made (class 5).
    /// </summary>
    private List<CoilSource> Sources(ItemPlan material, ItemPlan cutItem)
    {
        if (sources.TryGetValue(material.Input.ItemNo, out var list))
        {
            return list;
        }

        list = [];
        var p = material.Input.Parameters;
        var stock = material.Input.Stock;
        foreach (var slot in material.Lots.Where(l => l.Supply.Lot is not null))
        {
            var lot = slot.Supply.Lot!;
            var dims = material.Input.LotDimensions.GetValueOrDefault(lot);
            var onHand = slot.Supply.Quantity;

            // The class by the quantity on hand (PE25, kept by PE32).
            var remnant = (p?.RemnantLength is { } rl && onHand < rl) || (p?.NominalWidth is { } nw && dims?.Width is { } w && w < nw);
            var cls = remnant ? LotClass.Remnant : dims?.Length is { } l && onHand < l ? LotClass.Opened : LotClass.New;
            list.Add(CoilSource.OfLot(cls, lot, slot, dims?.Width, LotCosts.UnitCost(stock, lot)));
        }

        var receipts = material.Receipts.Where(r => r.Available > 0m).ToArray();
        var width = receipts.Length > 0 && HasNominalWidth(material) ? p!.NominalWidth : null;
        foreach (var slot in receipts)
        {
            var r = slot.Receipt;
            decimal? m = Average(material);
            var skip = width is null;
            if (r is { Currency: { } currency, UnitPrice: { } price })
            {
                var rate = Rate(currency, input.AsOf, cutItem.Input.ItemNo);
                skip |= rate is null;
                m = rate is { } x ? Round6(price * x) : null;
            }

            var source = CoilSource.Virtual(LotClass.Incoming, r.OrderNo + "/" + r.LineNo.ToString(CultureInfo.InvariantCulture), r.OrderNo, r.LineNo, null, slot, r.Date, width, m, Split(slot.Available, p?.NominalLength));
            source.Skip = skip;
            list.Add(source);
        }

        sources[material.Input.ItemNo] = list;
        return list;
    }

    /// <summary>The planned-component row of a cut proposal on its input item, already covered by the sources it cuts.</summary>
    private void MaterialRow(ProposalBuilder proposal)
    {
        var material = proposal.Cut!.Pattern.InputItemNo;
        var start = proposal.StartDate!.Value;
        var row = new RowBuilder(RequirementKind.PlannedComponent, proposal.Id, 1, start, start, false, proposal.CutList.Sum(c => c.Length));
        foreach (var (source, _, length) in proposal.CutList)
        {
            if (source.Slot is not null)
            {
                row.Add(CoverageSource.Stock, source.Lot, null, length, source.Class);
            }
            else if (source.Receipt is { } receipt)
            {
                row.AddIncoming(receipt.Receipt, length, LotClass.Incoming);
            }
            else
            {
                row.AddProposed(source.Supply!, length, LotClass.Purchase);
            }
        }

        if (!planned.TryGetValue(material, out var rows))
        {
            planned[material] = rows = [];
        }

        rows.Add(row);
    }

    /// <summary>The shortest ℓ (with scrap, on the pattern's own BOM version) of the scope's patterns on <paramref name="material"/>; an end piece is shorter.</summary>
    private decimal ShortestEll(string material) =>
        plans.Values
            .SelectMany(p => p.Input.Patterns.Select(pattern => (Plan: p, Pattern: pattern)))
            .Where(x => x.Pattern.InputItemNo == material)
            .Select(x => x.Plan.Input.Boms.GetValueOrDefault(x.Pattern.Alternative)?.Versions
                .Where(v => v.VersionCode == x.Pattern.VersionCode)
                .Select(v => (decimal?)Ell(v.Lines[0]))
                .LastOrDefault() ?? x.Pattern.PieceLength)
            .DefaultIfEmpty(0m)
            .Min();

    /// <summary>A candidate of the cut step: a coil (group) of a source for a pattern, or a late receipt of the cut item itself (<see cref="Own"/>).</summary>
    private sealed record CutCandidate(CutPatternState? Pattern, CoilSource? Source, CoilGroup? Group, ReceiptSlot? Own);

    /// <summary>A pattern on a BOM version: ℓ (with scrap), the geometric length, output per batch n, by-product value b and run cost o per batch.</summary>
    private sealed record CutOption(CutPatternState Pattern, BomVersionState Version, decimal Ell, decimal Geometric, decimal N, decimal ByProduct, decimal Operation);

    /// <summary>A way to supply a material for the cut: a sourcing version, a production proposal, or (no sourcing) a vendorless purchase.</summary>
    private sealed record SupplyOption(CutPatternState Pattern, ItemPlan Material, Candidate? Sourcing, bool Produce, DateOnly Start, DateOnly Arrival, bool OnTime, int Lead, decimal? M, CutOption Option, DateOnly CutStart)
    {
        public decimal? CutCost => CostPerUnit(M, Option);
    }

    /// <summary>
    /// Equal virtual coils, kept as one length with a count so a split stays bounded (erratum PE32). <see cref="Order"/> is the
    /// position in the source; a coil left over from a cut keeps its group's order and sorts before the group's whole coils.
    /// </summary>
    private sealed class CoilGroup(decimal length, int count, int order, int sub = 1)
    {
        public decimal Length { get; } = length;

        public int Count { get; set; } = count;

        public int Order { get; } = order;

        public int Sub { get; } = sub;

        public static int Compare(CoilGroup? a, CoilGroup? b)
        {
            var c = (a?.Order ?? 0).CompareTo(b?.Order ?? 0);
            return c != 0 ? c : (a?.Sub ?? 0).CompareTo(b?.Sub ?? 0);
        }
    }

    /// <summary>
    /// Where cuts come from: a lot (one coil, its slot), a receipt line or a supply proposal (virtual coils), with its class,
    /// width, availability date and material cost per length (null when unknown).
    /// </summary>
    private sealed class CoilSource
    {
        private readonly List<CoilGroup> groups = [];

        private CoilSource()
        {
        }

        public LotClass Class { get; private init; }

        public string Text { get; private init; } = "";

        public string? Lot { get; private init; }

        public string? OrderNo { get; private init; }

        public int? LineNo { get; private init; }

        public ProposalBuilder? Supply { get; private init; }

        public LotSlot? Slot { get; private init; }

        public ReceiptSlot? Receipt { get; private init; }

        public DateOnly AvailableOn { get; private init; }

        public decimal? Width { get; private init; }

        public decimal? Cost { get; private init; }

        public bool Skip { get; set; }

        /// <summary>The coil groups with coils left; a lot is one coil (no group).</summary>
        public IEnumerable<CoilGroup?> Coils => Slot is not null ? [null] : groups.Where(g => g.Count > 0).Select(g => (CoilGroup?)g);

        /// <summary>The length left on the source after the plan (PE25): the lot's available, or the sum of its virtual coils.</summary>
        public decimal LeftTotal => Slot?.Available ?? groups.Sum(g => g.Length * g.Count);

        public static CoilSource OfLot(LotClass cls, string lot, LotSlot slot, decimal? width, decimal? cost) => new()
        {
            Class = cls,
            Text = lot,
            Lot = lot,
            Slot = slot,
            AvailableOn = DateOnly.MinValue,
            Width = width,
            Cost = cost,
        };

        public static CoilSource Virtual(LotClass cls, string text, string? orderNo, int? lineNo, ProposalBuilder? supply, ReceiptSlot? receipt, DateOnly availableOn, decimal? width, decimal? cost, List<CoilGroup> coils)
        {
            var source = new CoilSource
            {
                Class = cls,
                Text = text,
                OrderNo = orderNo,
                LineNo = lineNo,
                Supply = supply,
                Receipt = receipt,
                AvailableOn = availableOn,
                Width = width,
                Cost = cost,
            };
            source.groups.AddRange(coils);
            return source;
        }

        public decimal Left(CoilGroup? group) => Slot?.Available ?? group!.Length;

        /// <summary>Cuts <paramref name="length"/> from one coil: of the lot, or of the group (its rest joins an equal leftover coil).</summary>
        public void Use(CoilGroup? group, decimal length)
        {
            if (Slot is not null)
            {
                Slot.Available -= length;
                return;
            }

            group!.Count--;
            var rest = group.Length - length;
            if (rest > 0m)
            {
                var same = groups.FirstOrDefault(g => g.Order == group.Order && g.Sub == 0 && g.Length == rest);
                if (same is not null)
                {
                    same.Count++;
                }
                else
                {
                    groups.Add(new CoilGroup(rest, 1, group.Order, 0));
                }
            }

            if (Receipt is not null)
            {
                Receipt.Available -= length;
            }
        }
    }

    /// <summary>The cut members of a proposal (P2).</summary>
    private sealed partial class ProposalBuilder
    {
        private readonly List<(CoilSource Source, decimal Batches, decimal Length)> cuts = [];
        private readonly Dictionary<string, decimal> piecesTaken = new(StringComparer.Ordinal);

        /// <summary>The pattern and its version of a cut proposal; null for any other proposal.</summary>
        public CutOption? Cut { get; init; }

        public bool IsCut => Cut is not null;

        /// <summary>The cuts, one per source in the order the sources were first taken, batches and length summed.</summary>
        public IReadOnlyList<(CoilSource Source, decimal Batches, decimal Length)> CutList => cuts;

        public void AddCut(CoilSource source, decimal batches, decimal length)
        {
            var at = cuts.FindIndex(c => ReferenceEquals(c.Source, source));
            if (at >= 0)
            {
                cuts[at] = (source, cuts[at].Batches + batches, cuts[at].Length + length);
            }
            else
            {
                cuts.Add((source, batches, length));
            }
        }

        /// <summary>True for supply the cut step created (a purchase or production proposal of a material).</summary>
        public bool CutSupply { get; set; }

        /// <summary>The nominal coil length a cut-step supply is sized in, or null.</summary>
        public decimal? CoilLength { get; set; }

        /// <summary>The co-product pieces of <paramref name="itemNo"/> per batch (another item's pieces of the pattern; decision 10).</summary>
        private decimal PiecesPerBatch(string itemNo) =>
            Cut is { } cut && itemNo != ItemNo && cut.Version.Outputs.Any(o => o.ItemNo == itemNo && o.Role == BomOutputRole.CoProduct)
                ? cut.Pattern.Pieces.Where(p => p.ItemNo == itemNo).Sum(p => p.Count)
                : 0m;

        /// <summary>The pieces of <paramref name="itemNo"/> this cut proposal makes that no requirement has taken yet.</summary>
        public decimal PiecesLeft(string itemNo) => (PiecesPerBatch(itemNo) * (Batches ?? 0m)) - piecesTaken.GetValueOrDefault(itemNo);

        public void TakePieces(string itemNo, decimal quantity) => piecesTaken[itemNo] = piecesTaken.GetValueOrDefault(itemNo) + quantity;

        public IReadOnlyList<ExcessPiece> ExcessPieces() =>
            Cut is null
                ? []
                : [.. Cut.Pattern.Pieces.Select(p => p.ItemNo).Distinct(StringComparer.Ordinal)
                    .Select(i => new ExcessPiece(i, PiecesLeft(i)))
                    .Where(e => e.Count > 0m)];

        public decimal? MaterialCost =>
            Cut is null || cuts.Any(c => c.Source.Cost is null) ? null : Round2(cuts.Sum(c => c.Length * c.Source.Cost!.Value));

        public decimal? ByProductValue => Cut is null ? null : Round2(Cut.ByProduct * (Batches ?? 0m));

        public decimal? OperationCost => Cut is null ? null : Round2(Cut.Operation * (Batches ?? 0m));

        public decimal? TotalCost => MaterialCost is { } m ? m - ByProductValue!.Value + OperationCost!.Value : null;

        public decimal? CostPerUnit => TotalCost is { } t && Quantity > 0m ? Round6(t / Quantity) : null;

        public IReadOnlyList<ProposalCut> Cuts(Planner planner)
        {
            if (Cut is not { } option)
            {
                return [];
            }

            var pattern = option.Pattern;
            var itemWidth = pattern.Pieces.Where(p => p.ItemNo == ItemNo).Sum(p => p.Width * p.Count);
            var otherWidth = pattern.UsedWidth - itemWidth;
            var shortest = planner.ShortestEll(pattern.InputItemNo);
            return [.. cuts.Select(c =>
            {
                var s = c.Source;
                var width = s.Width ?? pattern.UsedWidth;

                // Areas on the pattern's geometric length, not ℓ with scrap (erratum PE32).
                var area = c.Batches * option.Geometric / 1000m;
                var left = s.LeftTotal;
                bool? end = s.Slot is null || left == 0m ? null : left < shortest;
                return new ProposalCut(
                    s.Text,
                    s.Class,
                    s.Lot,
                    s.OrderNo,
                    s.LineNo,
                    s.Supply?.Id,
                    c.Batches,
                    c.Length,
                    left,
                    end,
                    Round3(width * area),
                    Round3(itemWidth * area),
                    Round3(otherWidth * area),
                    Round3((width - pattern.UsedWidth) * area),
                    width > 0m ? Round2(itemWidth * 100m / width) : 0m,
                    width > 0m ? Round2((width - pattern.UsedWidth) * 100m / width) : 0m);
            })];
        }
    }
}
