using System.Globalization;
using NewDay.Kernel;
using NewDay.Modules.Inventory;
using NewDay.Modules.Manufacturing;
using NewDay.Modules.Orders;
using NewDay.Modules.Purchasing;

namespace NewDay.Modules.Planning;

/// <summary>The status of a proposal set (wire <c>saved</c>, <c>accepted</c>, <c>discarded</c>).</summary>
public enum ProposalSetStatus
{
    /// <summary>Saved, waiting for a person to accept or discard it.</summary>
    Saved,
    /// <summary>Accepted: its follow-ups created the orders.</summary>
    Accepted,
    /// <summary>Discarded; nothing was created.</summary>
    Discarded,
}

/// <summary>Where a set's proposals came from, derived from whether it has a basis (planning-extensions X2): a plan read, or outside.</summary>
public enum ProposalOrigin
{
    /// <summary>Saved with the basis of a plan read.</summary>
    Plan,
    /// <summary>Saved without a basis: made by an agent or an outside planner.</summary>
    External,
}

/// <summary>The state of <c>planning-proposal-set/{company:D}:{setId}</c>: the save, then the acceptance or discard.</summary>
/// <param name="Saved">The save.</param>
/// <param name="Status">The status.</param>
/// <param name="Accepted">The accepted proposal ids (after an acceptance).</param>
/// <param name="Declined">The declined proposal ids (after an acceptance).</param>
/// <param name="FollowUps">The acceptance's follow-ups, in step order.</param>
/// <param name="AcceptedBy">Who accepted it.</param>
/// <param name="Reason">The acceptance's reason.</param>
/// <param name="DiscardedBy">Who discarded it.</param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record ProposalSetState(
    ProposalsSaved Saved,
    ProposalSetStatus Status,
    IReadOnlyList<string> Accepted,
    IReadOnlyList<string> Declined,
    IReadOnlyList<AcceptanceFollowUp> FollowUps,
    Actor? AcceptedBy,
    string? Reason,
    Actor? DiscardedBy)
{
    /// <summary>The set's origin: <see cref="ProposalOrigin.Plan"/> with a basis, otherwise <see cref="ProposalOrigin.External"/>.</summary>
    public ProposalOrigin Origin => Saved.Basis is { Length: > 0 } ? ProposalOrigin.Plan : ProposalOrigin.External;

    /// <summary>The fold of a set's stream.</summary>
    /// <param name="state">The state before.</param>
    /// <param name="event">The event.</param>
    public static ProposalSetState? Apply(ProposalSetState? state, Event @event) => @event switch
    {
        ProposalsSaved s => new ProposalSetState(s, ProposalSetStatus.Saved, [], [], [], null, null, null),
        ProposalsAccepted a when state is not null => state with
        {
            Status = ProposalSetStatus.Accepted,
            Accepted = a.Accepted,
            Declined = a.Declined,
            FollowUps = a.FollowUps,
            AcceptedBy = a.AcceptedBy,
            Reason = a.Reason,
        },
        ProposalsDiscarded d when state is not null => state with { Status = ProposalSetStatus.Discarded, DiscardedBy = d.DiscardedBy },
        _ => state,
    };
}

/// <summary>The state of <c>planning-acceptance/{company:D}:{location}</c>: how many sets were accepted there (its stream version).</summary>
/// <param name="Count">The acceptances recorded.</param>
public sealed record AcceptanceState(long Count)
{
    /// <summary>The fold of an acceptance stream.</summary>
    /// <param name="state">The state before.</param>
    /// <param name="event">The event.</param>
    public static AcceptanceState? Apply(AcceptanceState? state, Event @event) => @event is AcceptanceRecorded
        ? new AcceptanceState((state?.Count ?? 0) + 1)
        : state;
}

/// <summary>
/// The handlers of P3 (docs/specs/planning.md "Proposal sets and acceptance (P3)", planning-extensions X2):
/// <c>planning.save-proposals</c>, <c>planning.accept-proposals</c> and <c>planning.discard-proposals</c>. Pure.
/// </summary>
internal static class ProposalHandlers
{
    /// <summary>The number series of proposal sets (not gapless).</summary>
    public const string Series = "PLN";

    /// <summary>The document kind of a proposal set in <c>numbering.series</c> (docs/specs/reservation-due-date-numbering-rules.md Model §3).</summary>
    public const string SeriesKind = "planning.proposal-set";

    /// <summary>The longest set id and source.</summary>
    public const int MaxIdLength = 50;

    /// <summary>The longest external reference.</summary>
    public const int MaxExternalRefLength = 100;

    private static readonly string SaveName = PlanningHandlers.Name<SaveProposals>();
    private static readonly string AcceptName = PlanningHandlers.Name<AcceptProposals>();
    private static readonly string DiscardName = PlanningHandlers.Name<DiscardProposals>();

    /// <summary>True when <paramref name="value"/> is 1–50 characters of <c>[A-Za-z0-9._-]</c>.</summary>
    internal static bool IsId(string? value) =>
        value is { Length: > 0 and <= MaxIdLength } && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '_' or '-');

    /// <summary>The set's wire status.</summary>
    internal static string Wire(ProposalSetStatus status) => status.ToString().ToLowerInvariant();

    // ---- save ---------------------------------------------------------------------------------------------------------------

    public static Decision Save(SaveProposals c, IReadContext reads)
    {
        var company = reads.Context.Company;
        var errors = new List<TypedError>();
        var setId = c.SetId ?? c.CommandId.ToString("D");
        if (!IsId(setId))
        {
            errors.Add(new TypedError(
                PlanningErrors.SetIdInvalid,
                $"A set id is 1 to {MaxIdLength} letters, digits, '.', '_' or '-'.",
                "setId",
                "set-id-format",
                new SuggestedCommand(SaveName, "Save with a shorter id, or without a set id."),
                ErrorArgs.Of(("max", MaxIdLength.ToString(CultureInfo.InvariantCulture)))));
        }

        if (c.Source is not null && !IsId(c.Source))
        {
            errors.Add(new TypedError(
                PlanningErrors.SourceInvalid,
                $"The source is 1 to {MaxIdLength} letters, digits, '.', '_' or '-'.",
                "source",
                "source-format",
                new SuggestedCommand(SaveName, "Save with a valid source, or without one."),
                ErrorArgs.Of(("max", MaxIdLength.ToString(CultureInfo.InvariantCulture)))));
        }

        if (c.ExternalRef is { } externalRef && (externalRef.Length > MaxExternalRefLength || externalRef.Any(char.IsControl)))
        {
            errors.Add(new TypedError(
                PlanningErrors.ExternalRefInvalid,
                $"The external reference is at most {MaxExternalRefLength} printable characters.",
                "externalRef",
                "external-ref-format",
                new SuggestedCommand(SaveName, "Save with a shorter external reference."),
                ErrorArgs.Of(("max", MaxExternalRefLength.ToString(CultureInfo.InvariantCulture)))));
        }

        if (c.Basis is not null && c.Scope is null)
        {
            errors.Add(new TypedError(
                PlanningErrors.ScopeRequired,
                "A set with a plan basis needs the scope of the plan read.",
                "scope",
                "scope-with-basis",
                new SuggestedCommand(SaveName, "Save with the read's scope, or without a basis.")));
        }

        if (!PlanningHandlers.IsCode(c.LocationCode) || reads.Get<LocationState>(InventoryStreams.Location(company, c.LocationCode)) is null)
        {
            errors.Add(PlanningHandlers.LocationNotFound(c.LocationCode, "locationCode"));
            return Decision.Refuse(errors);
        }

        if (errors.Count == 0 && reads.Get<ProposalSetState>(PlanningStreams.ProposalSet(company, setId)) is not null)
        {
            errors.Add(new TypedError(
                PlanningErrors.SetExists,
                $"The set {setId} exists already.",
                "setId",
                "set-new",
                new SuggestedCommand(SaveName, "Save without a set id, or with a new one.")));
        }

        var (validated, invalid) = ProposalValidator.Validate(c.LocationCode, c.AsOf, c.Proposals ?? [], reads);
        errors.AddRange(invalid);
        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        var acceptanceVersion = reads.Get<AcceptanceState>(PlanningStreams.Acceptance(company, c.LocationCode))?.Count ?? 0L;
        var actor = reads.Context.Actor;
        var series = reads.SeriesFor(new NumberSeriesRequest(company, SeriesKind, Series, SaveName, c.AsOf, null, null, c.LocationCode, null));
        return Decision.WithNumber(series, no =>
        {
            var decision = Decision.Emit(
                PlanningStreams.ProposalSet(company, setId),
                new ProposalsSaved(
                    setId,
                    no.Value,
                    c.LocationCode,
                    c.AsOf,
                    c.Scope,
                    c.Basis,
                    c.Note,
                    c.Source,
                    c.ExternalRef,
                    acceptanceVersion,
                    validated.FollowUps,
                    validated.Proposals,
                    validated.Skipped,
                    actor));
            foreach (var skip in validated.Skipped)
            {
                decision = decision.AndWarn(Skipped(skip));
            }

            return decision;
        });
    }

    /// <summary>The warning of a skipped proposal (<c>proposals[i]</c>, args <c>id</c> and <c>reason</c>).</summary>
    internal static TypedError Skipped(SkippedProposal skip) => new(
        PlanningErrors.ProposalSkipped,
        skip.Reason == ProposalValidator.NoVendor
            ? $"Proposal {skip.Id} has no vendor, so it was not saved."
            : $"Proposal {skip.Id} draws only on purchase proposals without a vendor, so it was not saved.",
        $"proposals[{skip.Index.ToString(CultureInfo.InvariantCulture)}]",
        "proposal-has-vendor",
        new SuggestedCommand(PlanningHandlers.Name<SetSourcing>(), "Set a sourcing for the item, then read the plan again."),
        ErrorArgs.Of(("id", skip.Id), ("reason", skip.Reason)));

    // ---- accept -------------------------------------------------------------------------------------------------------------

    public static Decision Accept(AcceptProposals c, IReadContext reads)
    {
        var context = reads.Context;
        if (context.Actor.Kind != ActorKind.Person)
        {
            return Decision.Refuse(new TypedError(
                PlanningErrors.AcceptNeedsPerson,
                "Only a person may accept planning proposals.",
                "setId",
                "person-required",
                new SuggestedCommand(AcceptName, "Ask a person to accept the set.")));
        }

        var company = context.Company;
        var stream = PlanningStreams.ProposalSet(company, c.SetId ?? "");
        if (Open(reads, stream, c.SetId, AcceptName) is { } refused)
        {
            return refused;
        }

        var set = reads.Get<ProposalSetState>(stream)!;
        var saved = set.Saved;
        var errors = new List<TypedError>();
        var known = saved.Proposals.Select(p => p.Id).ToHashSet(StringComparer.Ordinal);
        var ids = c.ProposalIds ?? [.. saved.Proposals.Select(p => p.Id)];
        if (c.ProposalIds is { Count: 0 })
        {
            // An empty list accepts nothing; leave proposalIds out to accept all of the set (PE49).
            errors.Add(new TypedError(
                PlanningErrors.ProposalsRequired,
                "Name at least one proposal to accept, or leave the list out to accept all of them.",
                "proposalIds",
                "proposals-given",
                new SuggestedCommand(AcceptName, "Accept the set again with the proposals to accept, or all of them.")));
        }

        for (var i = 0; i < ids.Count; i++)
        {
            if (!known.Contains(ids[i] ?? ""))
            {
                errors.Add(new TypedError(
                    PlanningErrors.ProposalNotFound,
                    $"The set {saved.SetId} has no proposal {ids[i]}.",
                    $"proposalIds[{i.ToString(CultureInfo.InvariantCulture)}]",
                    "proposal-in-set",
                    new SuggestedCommand(AcceptName, "Open the set's record and accept its proposals."),
                    ErrorArgs.Of(("id", ids[i] ?? ""))));
            }
        }

        var chosen = ids.Where(known.Contains).ToHashSet(StringComparer.Ordinal);
        var needs = saved.Proposals
            .Where(p => chosen.Contains(p.Id))
            .SelectMany(p => p.Cuts)
            .Select(cut => cut.ProposalId)
            .OfType<string>()
            .Where(id => !chosen.Contains(id))
            .Distinct(StringComparer.Ordinal)
            .Order(DocumentNumbers.Comparer)
            .ToArray();
        if (needs.Length > 0)
        {
            errors.Add(new TypedError(
                PlanningErrors.ProposalDepends,
                $"The accepted cuts draw on {string.Join(", ", needs)}, which is not accepted.",
                "proposalIds",
                "accept-what-cuts-draw-on",
                new SuggestedCommand(AcceptName, "Accept the set again including the purchase proposals the cuts draw on."),
                ErrorArgs.Of(("needs", string.Join(", ", needs)))));
        }

        var acceptance = PlanningStreams.Acceptance(company, saved.LocationCode);
        var current = reads.Get<AcceptanceState>(acceptance)?.Count ?? 0L;
        if (current != saved.AcceptanceVersion)
        {
            errors.Add(new TypedError(
                PlanningErrors.ProposalsSuperseded,
                $"Another set was accepted at {saved.LocationCode} after {saved.SetId} was saved.",
                "setId",
                "no-acceptance-since-save",
                new SuggestedCommand(DiscardName, "Discard the set, then save proposals from a new plan read."),
                ErrorArgs.Of(("savedAt", saved.AcceptanceVersion.ToString(CultureInfo.InvariantCulture)), ("current", current.ToString(CultureInfo.InvariantCulture)))));
        }

        // C1-7: every accepted change proposal's order is read again (so a change committed in between conflicts) and must
        // still be a draft at the version the set stored; a stale set is only a warning, this refuses.
        foreach (var p in saved.Proposals.Where(p => p.ChangesOrder is not null && chosen.Contains(p.Id)).OrderBy(p => p.Id, DocumentNumbers.Comparer))
        {
            var at = c.ProposalIds is { } given ? IndexOf(given, p.Id) : -1;
            var field = at >= 0 ? $"proposalIds[{at.ToString(CultureInfo.InvariantCulture)}]" : "setId";
            if (ChangedOrder(reads, company, p, field) is { } error)
            {
                errors.Add(error);
            }
        }

        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        var accepted = saved.Proposals.Where(p => chosen.Contains(p.Id)).ToArray();
        var declined = saved.Proposals.Where(p => !chosen.Contains(p.Id)).Select(p => p.Id).ToArray();
        var followUps = FollowUps(context.Tenant, company, saved.SetId, accepted, VendorNames(reads, company, accepted));
        return Decision
            .Emit(stream, new ProposalsAccepted(saved.SetId, saved.No, [.. accepted.Select(p => p.Id)], declined, [.. followUps.Select(f => f.FollowUp)], c.Reason, context.Actor))
            .AndEmit(acceptance, new AcceptanceRecorded(saved.SetId, saved.No));
    }

    private static int IndexOf(IReadOnlyList<string> ids, string id)
    {
        for (var i = 0; i < ids.Count; i++)
        {
            if (string.Equals(ids[i], id, StringComparison.Ordinal))
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>C1-7: the refusal when the order a change proposal changes is no longer a draft at its <c>orderVersion</c>; or null.</summary>
    private static TypedError? ChangedOrder(IReadContext reads, CompanyId company, SavedProposal p, string field)
    {
        var orderNo = p.ChangesOrder!;
        (string Status, bool Draft, long Version)? order = p.Kind == ProposalKind.Production
            ? reads.GetWithVersion<ProductionOrderState>(ProductionStreams.Order(company, orderNo)) is ({ } mo, var moVersion) ? (mo.Status.ToString(), mo.Status == ProductionOrderStatus.Draft, moVersion) : null
            : reads.Get<PurchaseOrderState>(OrderStreams.PurchaseOrder(company, orderNo)) is { } po ? (po.Status.ToString(), po.Status == PurchaseOrderStatus.Draft, po.Version) : null;
        if (order is not { } o)
        {
            // Orders are never deleted; an order the set saw is always there.
            return ProposalValidator.OrderChanged(field, orderNo, p.OrderVersion, 0, p.Id, SaveName);
        }

        if (!o.Draft)
        {
            return ProposalValidator.OrderNotDraft(field, orderNo, o.Status, p.Id, SaveName);
        }

        return o.Version != p.OrderVersion ? ProposalValidator.OrderChanged(field, orderNo, p.OrderVersion, o.Version, p.Id, SaveName) : null;
    }

    /// <summary>The vendor names of the purchase proposals (the group order's first key); an unknown vendor has the empty name.</summary>
    private static Dictionary<Guid, string> VendorNames(IReadContext reads, CompanyId company, IEnumerable<SavedProposal> proposals)
    {
        var names = new Dictionary<Guid, string>();
        foreach (var vendor in proposals.Select(p => p.VendorId).OfType<Guid>().Distinct())
        {
            names[vendor] = reads.Get<VendorState>(PurchaseStreams.Vendor(company, vendor))?.Name ?? "";
        }

        return names;
    }

    /// <summary>A follow-up and the proposals it carries.</summary>
    internal sealed record PlannedFollowUp(AcceptanceFollowUp FollowUp, IReadOnlyList<SavedProposal> Proposals);

    /// <summary>
    /// The follow-ups of <paramref name="accepted"/> in step order: one per production proposal in id order, then one per
    /// vendor group (vendor name upper-cased ordinal, vendor id, currency, order date), each group's proposals in id order.
    /// </summary>
    internal static IReadOnlyList<PlannedFollowUp> FollowUps(TenantId tenant, CompanyId company, string setId, IReadOnlyList<SavedProposal> accepted, IReadOnlyDictionary<Guid, string> vendorNames)
    {
        var companyText = company.Value.ToString("D");
        var result = new List<PlannedFollowUp>();
        foreach (var p in accepted.Where(p => p.Kind == ProposalKind.Production && p.ChangesOrder is null).OrderBy(p => p.Id, DocumentNumbers.Comparer))
        {
            var id = DerivedIds.For(tenant, "planning-accept", companyText, setId, "production", p.Id);
            result.Add(new PlannedFollowUp(new AcceptanceFollowUp(id, ProposalKind.Production, [p.Id]), [p]));
        }

        var groups = accepted
            .Where(p => p.Kind == ProposalKind.Purchase && p.ChangesOrder is null && p.VendorId is not null && p.OrderDate is not null)
            .GroupBy(p => (Vendor: p.VendorId!.Value, Currency: p.Currency ?? "", OrderDate: p.OrderDate!.Value))
            .OrderBy(g => (vendorNames.GetValueOrDefault(g.Key.Vendor) ?? "").ToUpperInvariant(), StringComparer.Ordinal)
            .ThenBy(g => g.Key.Vendor.ToString("D"), StringComparer.Ordinal)
            .ThenBy(g => g.Key.Currency, StringComparer.Ordinal)
            .ThenBy(g => g.Key.OrderDate);
        foreach (var g in groups)
        {
            var id = DerivedIds.For(tenant, "planning-accept", companyText, setId, "purchase", g.Key.Vendor.ToString("D"), g.Key.Currency, PlanningHandlers.Day(g.Key.OrderDate));
            var lines = g.OrderBy(p => p.Id, DocumentNumbers.Comparer).ToArray();
            result.Add(new PlannedFollowUp(new AcceptanceFollowUp(id, ProposalKind.Purchase, [.. lines.Select(p => p.Id)]), lines));
        }

        // C1: then one production.change-order per production change proposal in id order, then one purchase.change-order
        // per changed purchase order in order number order (its change proposals in id order).
        foreach (var p in accepted.Where(p => p.Kind == ProposalKind.Production && p.ChangesOrder is not null).OrderBy(p => p.Id, DocumentNumbers.Comparer))
        {
            var id = DerivedIds.For(tenant, "planning-accept", companyText, setId, "production-change", p.ChangesOrder!);
            result.Add(new PlannedFollowUp(new AcceptanceFollowUp(id, ProposalKind.Production, [p.Id], p.ChangesOrder), [p]));
        }

        foreach (var g in accepted.Where(p => p.Kind == ProposalKind.Purchase && p.ChangesOrder is not null).GroupBy(p => p.ChangesOrder!, StringComparer.Ordinal).OrderBy(g => g.Key, DocumentNumbers.Comparer))
        {
            var id = DerivedIds.For(tenant, "planning-accept", companyText, setId, "purchase-change", g.Key);
            var lines = g.OrderBy(p => p.Id, DocumentNumbers.Comparer).ToArray();
            result.Add(new PlannedFollowUp(new AcceptanceFollowUp(id, ProposalKind.Purchase, [.. lines.Select(p => p.Id)], g.Key), lines));
        }

        return result;
    }

    // ---- discard ------------------------------------------------------------------------------------------------------------

    public static Decision Discard(DiscardProposals c, IReadContext reads)
    {
        var stream = PlanningStreams.ProposalSet(reads.Context.Company, c.SetId ?? "");
        if (Open(reads, stream, c.SetId, DiscardName) is { } refused)
        {
            return refused;
        }

        var set = reads.Get<ProposalSetState>(stream)!;
        return Decision.Emit(stream, new ProposalsDiscarded(set.Saved.SetId, set.Saved.No, reads.Context.Actor));
    }

    /// <summary>The refusal when there is no set <paramref name="setId"/>, or it is not saved; or null.</summary>
    private static Decision? Open(IReadContext reads, StreamId stream, string? setId, string command)
    {
        var set = IsId(setId) ? reads.Get<ProposalSetState>(stream) : null;
        if (set is null)
        {
            return Decision.Refuse(new TypedError(
                PlanningErrors.SetNotFound,
                $"There is no proposal set {setId}.",
                "setId",
                "set-exists",
                new SuggestedCommand(command, "Choose a set from the list of planning proposals and run the command with its id.")));
        }

        if (set.Status != ProposalSetStatus.Saved)
        {
            return Decision.Refuse(new TypedError(
                PlanningErrors.SetNotOpen,
                $"The set {set.Saved.No} is {Wire(set.Status)}, not saved.",
                "setId",
                "set-saved",
                new SuggestedCommand(SaveName, "Read the plan again and save new proposals."),
                ErrorArgs.Of(("status", Wire(set.Status)))));
        }

        return null;
    }
}

/// <summary>
/// Adds an acceptance's follow-ups to its plan (spec "The follow-ups", decision 3): one <c>production.create-order</c> per
/// accepted production proposal and one <c>purchase.create-order</c> per vendor group, exactly the commands the event's
/// <see cref="ProposalsAccepted.FollowUps"/> names, with those ids, as drafts.
/// </summary>
internal sealed class AcceptanceReactor : ISyncReactor<ProposalsAccepted>
{
    public IEnumerable<Command> React(ProposalsAccepted @event, IReadContext reads)
    {
        var set = reads.Get<ProposalSetState>(PlanningStreams.ProposalSet(reads.Context.Company, @event.SetId));
        if (set is null)
        {
            yield break;
        }

        var saved = set.Saved;
        var byId = saved.Proposals.ToDictionary(p => p.Id, StringComparer.Ordinal);
        foreach (var followUp in @event.FollowUps)
        {
            var proposals = followUp.ProposalIds.Select(id => byId[id]).ToArray();
            if (followUp.OrderNo is { } orderNo)
            {
                if (followUp.Kind == ProposalKind.Production)
                {
                    // C1: Manufacturing rescales the draft's lines from its own BOM version; a draft change posts nothing.
                    yield return new ChangeProductionOrder(followUp.CommandId, orderNo, saved.AsOf, Quantity: proposals[0].Quantity);
                }
                else if (reads.Get<PurchaseOrderState>(OrderStreams.PurchaseOrder(reads.Context.Company, orderNo)) is { } order)
                {
                    yield return PurchaseChange(followUp.CommandId, order, proposals);
                }

                continue;
            }

            if (followUp.Kind == ProposalKind.Production)
            {
                yield return Production(followUp.CommandId, saved, proposals[0]);
            }
            else
            {
                // Price rules decision 14: the binding of purchase.price is read for every purchase follow-up (it enters the
                // step's reads); a bound provider other than built-in prices the proposals whose price the save defaulted.
                var bound = reads.Get<RuleBindingState>(RuleBindings.RecordOf(reads.Context.Company, OrderSlots.PurchasePrice.Name))?.Provider;
                var ruled = bound is not null && bound != RuleBindings.BuiltIn;
                yield return Purchase(followUp.CommandId, saved, proposals, ruled);
            }
        }
    }

    /// <summary>
    /// C1: <c>purchase.change-order</c> of a draft: every line as it is (number, kind, item, quantity, explicit unit price,
    /// location, description, expected date, dimensions, production order and operation), the changed lines at their new
    /// quantity, and <c>expectedVersion</c> = the proposals' <c>orderVersion</c>. The line price stays the line's.
    /// </summary>
    private static ChangePurchaseOrder PurchaseChange(Guid id, PurchaseOrderState order, SavedProposal[] proposals)
    {
        var quantities = proposals.Where(p => p.ChangesLine is not null).ToDictionary(p => p.ChangesLine!.Value, p => p.Quantity);
        // A subcontract line stores an empty item and location; its input names none (M4).
        var lines = order.Lines.Select(l => l.Line).Select(l => new PurchaseOrderLineInput(
            l.ItemNo.Length == 0 ? null : l.ItemNo,
            quantities.TryGetValue(l.LineNo, out var quantity) ? quantity : l.Quantity,
            l.UnitPrice,
            LocationCode: l.LocationCode.Length == 0 ? null : l.LocationCode,
            Description: l.Description,
            ExpectedDate: l.ExpectedDate,
            Dimensions: l.DimensionValues,
            LineNo: l.LineNo,
            Kind: l.Kind,
            ProductionOrderNo: l.ProductionOrderNo,
            OperationNo: l.OperationNo));
        return new ChangePurchaseOrder(id, order.No, [.. lines], ExpectedVersion: proposals[0].OrderVersion);
    }

    private static CreateProductionOrder Production(Guid id, ProposalsSaved set, SavedProposal p)
    {
        // A co-product BOM (a cut item's) is ordered in batches with quantity 0 (manufacturing E24); one planned lot per stock cut.
        var lots = p.Cuts
            .Where(c => c.Lot is not null && c.OrderNo is null && c.ProposalId is null)
            .Select(c => new ProductionPlannedLot(1, c.Lot!, c.LengthUsed))
            .ToArray();
        return new CreateProductionOrder(
            id,
            p.ItemNo,
            set.LocationCode,
            p.StartDate!.Value,
            p.Batches is null ? p.Quantity : 0m,
            p.DueDate,
            BomAlternative: p.BomAlternative,
            Batches: p.Batches,
            PlannedLots: lots.Length == 0 ? null : lots,
            SourceRef: set.No + "/" + p.Id);
    }

    private static CreatePurchaseOrder Purchase(Guid id, ProposalsSaved set, SavedProposal[] lines, bool ruled)
    {
        var first = lines[0];
        return new CreatePurchaseOrder(
            id,
            first.VendorId!.Value,
            first.OrderDate!.Value,
            set.LocationCode,
            [.. lines.Select(p => new PurchaseOrderLineInput(p.ItemNo, p.Quantity, ruled && p.PriceDefaulted == true ? null : p.UnitPrice, ExpectedDate: p.DueDate))],
            first.Currency,
            SourceRef: set.No);
    }
}

/// <summary>
/// The fold of <c>planning.accepted-orders</c> (version 1): one row per follow-up of an acceptance, keyed by its command id,
/// whose order number is set when that command's create-order event is folded. A change follow-up (C1, #610) names its
/// order from the start (<see cref="AcceptanceFollowUp.OrderNo"/>; null on every create follow-up, so rows of earlier
/// acceptances fold as before). Events of other commands are ignored.
/// </summary>
internal static class AcceptedOrders
{
    public const int Version = 1;

    public static void Apply(RecordedEvent recorded, IReadModelRows<AcceptedOrderRow> rows)
    {
        switch (recorded.Event)
        {
            case ProposalsAccepted accepted:
                foreach (var f in accepted.FollowUps)
                {
                    rows.Put(f.CommandId.ToString("D"), new AcceptedOrderRow(accepted.SetId, f.Kind, f.ProposalIds, f.OrderNo));
                }

                break;
            case ProductionOrderCreated production:
                SetOrderNo(recorded.CommandId, production.OrderNo, rows);
                break;
            case PurchaseOrderCreated purchase:
                SetOrderNo(recorded.CommandId, purchase.No, rows);
                break;
        }
    }

    private static void SetOrderNo(Guid commandId, string orderNo, IReadModelRows<AcceptedOrderRow> rows)
    {
        var key = commandId.ToString("D");
        if (rows.Get(key) is { } row)
        {
            rows.Put(key, row with { OrderNo = orderNo });
        }
    }
}
