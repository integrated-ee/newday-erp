using System.Text.Json.Serialization;
using NewDay.Kernel;

namespace NewDay.Modules.Planning;

// The contract of P3 (docs/specs/planning.md "Proposal sets and acceptance", planning-extensions X2; #492, #549):
// registered by PlanningModule; the handlers are in ProposalHandlers, the validator in ProposalValidator and the reads in
// ProposalReads. tests/NewDay.Modules.Planning.Tests/Proposals/SIGNATURES-P3.md is the index.

/// <summary>The plan parameters a set's proposals were read with: the top items and the horizon (<c>scope</c>).</summary>
/// <param name="ItemNo">The top items of the read, 1–20.</param>
/// <param name="HorizonDays">The read's horizon, 1–366 (90 by default).</param>
public sealed record ProposalScope(
    [Label("en", "Items"), Label("et", "Kaubad"), Reference("item")] IReadOnlyList<string> ItemNo,
    [Label("en", "Horizon (days)"), Label("et", "Horisont (päeva)")] int HorizonDays = 90);

/// <summary>A receipt a cut draws on: an open purchase order line of the pattern's input item.</summary>
/// <param name="OrderNo">The order.</param>
/// <param name="LineNo">The line.</param>
public sealed record CutReceipt(
    [Label("en", "Order"), Label("et", "Tellimus")] string OrderNo,
    [Label("en", "Line"), Label("et", "Rida")] int LineNo);

/// <summary>
/// One cut of a saved cut proposal: whole <paramref name="Batches"/> from exactly one source, a lot with stock at the
/// location, a receipt, or a purchase proposal of the same set.
/// </summary>
/// <param name="Batches">Whole batches, ≥ 1.</param>
/// <param name="Lot">A lot of the pattern's input item with stock at the location.</param>
/// <param name="Receipt">An open receipt of the pattern's input item.</param>
/// <param name="PurchaseProposal">The id of a purchase proposal of this set, of the pattern's input item.</param>
public sealed record ProposalCutInput(
    [Label("en", "Batches"), Label("et", "Partiide arv")] decimal Batches,
    [Label("en", "Lot"), Label("et", "Partii")] string? Lot = null,
    [Label("en", "Receipt"), Label("et", "Laekumine")] CutReceipt? Receipt = null,
    [Label("en", "Purchase proposal"), Label("et", "Ostuettepanek")] string? PurchaseProposal = null);

/// <summary>
/// One proposal given to <see cref="SaveProposals"/>. A purchase has <paramref name="VendorId"/> (null: no vendor, skipped
/// with a warning), <paramref name="Quantity"/>, <paramref name="OrderDate"/> and optionally <paramref name="UnitPrice"/>
/// and <paramref name="Currency"/>; a production proposal has <paramref name="BomAlternative"/>, <paramref name="Quantity"/>
/// or <paramref name="Batches"/>, <paramref name="StartDate"/>, and for a cut item <paramref name="Cuts"/>. A change
/// proposal (C1, #610) names the draft order an acceptance created (<paramref name="ChangesOrder"/>, the purchase line
/// <paramref name="ChangesLine"/>), the version the plan read (<paramref name="OrderVersion"/>) and its quantity then
/// (<paramref name="QuantityBefore"/>); <paramref name="Quantity"/> is the new total.
/// </summary>
public sealed record ProposalInput(
    [Label("en", "Proposal"), Label("et", "Ettepanek")] string Id,
    [Label("en", "Kind"), Label("et", "Liik"), Option("production", "en", "Production"), Option("production", "et", "Tootmine"), Option("purchase", "en", "Purchase"), Option("purchase", "et", "Ost")] ProposalKind Kind,
    [Label("en", "Item"), Label("et", "Kaup"), Reference("item")] string ItemNo,
    [Label("en", "Due date"), Label("et", "Tähtaeg")] DateOnly DueDate,
    [Label("en", "Quantity"), Label("et", "Kogus")] decimal? Quantity = null,
    [Label("en", "Batches"), Label("et", "Partiide arv")] decimal? Batches = null,
    [Label("en", "Start date"), Label("et", "Alguskuupäev")] DateOnly? StartDate = null,
    [Label("en", "Order date"), Label("et", "Tellimuse kuupäev")] DateOnly? OrderDate = null,
    [Label("en", "BOM alternative"), Label("et", "Koosluse alternatiiv")] string? BomAlternative = null,
    [Label("en", "Vendor"), Label("et", "Hankija"), Reference("vendor")] Guid? VendorId = null,
    [Label("en", "Unit price"), Label("et", "Ühiku hind")] decimal? UnitPrice = null,
    [Label("en", "Currency"), Label("et", "Valuuta"), Reference("currency")] string? Currency = null,
    [Label("en", "Cuts"), Label("et", "Lõiked")] IReadOnlyList<ProposalCutInput>? Cuts = null,
    [Label("en", "Changes order"), Label("et", "Muudab tellimust")] string? ChangesOrder = null,
    [Label("en", "Order line"), Label("et", "Tellimuse rida")] int? ChangesLine = null,
    [Label("en", "Order version"), Label("et", "Tellimuse versioon")] long? OrderVersion = null,
    [Label("en", "Quantity before"), Label("et", "Kogus enne")] decimal? QuantityBefore = null);

/// <summary>
/// <c>planning.save-proposals</c> (scope <c>planning.propose</c>, any actor): validates and stores the given proposals as
/// a set (number from series <c>PLN</c>), appending <see cref="ProposalsSaved"/> to
/// <c>planning-proposal-set/{company}:{setId}</c>. Runs no planner. Simulating it is the cut validator.
/// </summary>
[ContractName("planning.save-proposals")]
[Label("en", "Save proposals")]
[Label("et", "Salvesta ettepanekud")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record SaveProposals(
    Guid CommandId,
    [Label("en", "Location"), Label("et", "Ladu"), Reference("location")] string LocationCode,
    [Label("en", "Planning date"), Label("et", "Planeerimise kuupäev")] DateOnly AsOf,
    [Label("en", "Proposals"), Label("et", "Ettepanekud")] IReadOnlyList<ProposalInput> Proposals,
    [Label("en", "Set"), Label("et", "Komplekt")] string? SetId = null,
    [Label("en", "Plan scope"), Label("et", "Plaani ulatus")] ProposalScope? Scope = null,
    [Label("en", "Plan basis"), Label("et", "Plaani alus")] string? Basis = null,
    [Label("en", "Note"), Label("et", "Märkus")] string? Note = null,
    [Label("en", "Source system"), Label("et", "Lähtesüsteem")] string? Source = null,
    [Label("en", "External reference"), Label("et", "Väline viide")] string? ExternalRef = null) : Command(CommandId);

/// <summary>
/// <c>planning.accept-proposals</c> (scope <c>planning.approve</c>, a person only): accepts the set's proposals (all when
/// <paramref name="ProposalIds"/> is null); <c>AcceptanceReactor</c> adds the create-order follow-ups to the same plan.
/// </summary>
[ContractName("planning.accept-proposals")]
[Hint("en", "Person only: an agent, plugin or system actor is refused planning.accept-proposals. Accepts a saved proposal set (all its proposals, or proposalIds) and creates draft production and purchase orders in the same plan; simulate it to see every order with its number.")]
[Hint("et", "Ainult inimene: agent, plugin või süsteem saab keeldumise planning.accept-proposals. Kinnitab salvestatud ettepanekute komplekti (kõik ettepanekud või proposalIds) ja loob samas plaanis tootmis- ja ostutellimuste mustandid; simuleeri, et näha iga tellimust koos numbriga.")]
[Label("en", "Accept proposals")]
[Label("et", "Kinnita ettepanekud")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record AcceptProposals(
    Guid CommandId,
    [Label("en", "Set"), Label("et", "Komplekt")] string SetId,
    [Label("en", "Proposals"), Label("et", "Ettepanekud")] IReadOnlyList<string>? ProposalIds = null,
    [Label("en", "Reason"), Label("et", "Põhjus")] string? Reason = null) : Command(CommandId);

/// <summary><c>planning.discard-proposals</c> (scope <c>planning.propose</c>): discards a saved set.</summary>
[ContractName("planning.discard-proposals")]
[RequiresReason]
[Label("en", "Discard proposals")]
[Label("et", "Loobu ettepanekutest")]
public sealed record DiscardProposals(
    Guid CommandId,
    [Label("en", "Set"), Label("et", "Komplekt")] string SetId) : Command(CommandId);

/// <summary>A stored proposal of a set, with the figures the handler computed (the cut proposal's cuts and costs).</summary>
public sealed record SavedProposal(
    string Id,
    ProposalKind Kind,
    string ItemNo,
    decimal Quantity,
    decimal? Batches,
    DateOnly? StartDate,
    DateOnly? OrderDate,
    DateOnly DueDate,
    string? BomAlternative,
    Guid? VendorId,
    string? Currency,
    decimal? UnitPrice,
    IReadOnlyList<ProposalCut> Cuts,
    decimal? MaterialCost,
    decimal? ByProductValue,
    decimal? OperationCost,
    decimal? TotalCost,
    decimal? CostPerUnit,
    bool? PriceDefaulted = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ChangesOrder = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? ChangesLine = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? OrderVersion = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? QuantityBefore = null);

/// <summary>A proposal the save did not store: its index in the command, its id and <c>no-vendor</c> or <c>depends-on-skipped</c>.</summary>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record SkippedProposal(int Index, string Id, string Reason);

/// <summary><c>planning.proposals-saved</c>, on <c>planning-proposal-set/{company}:{setId}</c>.</summary>
[ContractName("planning.proposals-saved")]
[Label("en", "Proposals saved"), Label("et", "Ettepanekud salvestatud")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record ProposalsSaved(
    string SetId,
    string No,
    string LocationCode,
    DateOnly AsOf,
    ProposalScope? Scope,
    string? Basis,
    string? Note,
    string? Source,
    string? ExternalRef,
    long AcceptanceVersion,
    int FollowUps,
    IReadOnlyList<SavedProposal> Proposals,
    IReadOnlyList<SkippedProposal> Skipped,
    Actor SavedBy) : Event;

/// <summary>
/// A follow-up command an acceptance runs: its id, the kind of order it creates or changes and the proposals it carries;
/// <c>OrderNo</c> names the draft order a change follow-up changes (C1, #610), null for a create.
/// </summary>
public sealed record AcceptanceFollowUp(
    Guid CommandId,
    ProposalKind Kind,
    IReadOnlyList<string> ProposalIds,
    [Label("en", "Order"), Label("et", "Tellimus")][property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? OrderNo = null);

/// <summary><c>planning.proposals-accepted</c>, on the set: the accepted and declined ids and the follow-ups in step order.</summary>
[ContractName("planning.proposals-accepted")]
[Label("en", "Proposals accepted"), Label("et", "Ettepanekud kinnitatud")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record ProposalsAccepted(
    string SetId,
    string No,
    IReadOnlyList<string> Accepted,
    IReadOnlyList<string> Declined,
    IReadOnlyList<AcceptanceFollowUp> FollowUps,
    string? Reason,
    Actor AcceptedBy) : Event;

/// <summary><c>planning.acceptance-recorded</c>, on <c>planning-acceptance/{company}:{locationCode}</c>.</summary>
[ContractName("planning.acceptance-recorded")]
[Label("en", "Acceptance recorded"), Label("et", "Kinnitus registreeritud")]
public sealed record AcceptanceRecorded(string SetId, string No) : Event;

/// <summary><c>planning.proposals-discarded</c>, on the set.</summary>
[ContractName("planning.proposals-discarded")]
[Label("en", "Proposals discarded"), Label("et", "Ettepanekutest loobutud")]
public sealed record ProposalsDiscarded(string SetId, string No, Actor DiscardedBy) : Event;

/// <summary>
/// A row of the asynchronous read model <c>planning.accepted-orders</c>, keyed by the follow-up's command id (<c>D</c>
/// format): the set, the kind, the proposals and, once its create-order event is folded, the order number.
/// </summary>
public sealed record AcceptedOrderRow(string SetId, ProposalKind Kind, IReadOnlyList<string> ProposalIds, string? OrderNo);

/// <summary>
/// The scheduler's input of <c>planning.save-proposals</c> (registered in <c>NewDay.Server</c>): reads
/// <c>planning.proposals</c> for the step's <c>locationCode</c> and <c>scope</c> with <c>asOf</c> = the occurrence's local
/// date, every page, and fills <c>asOf</c>, <c>proposals</c> and <c>basis</c>; with no proposals it returns
/// <see cref="ScheduledInputResult.Nothing"/> with the reason <c>planning.nothing-to-save</c> (field <c>scope</c>).
/// </summary>
/// <param name="readScope">The read scope of an occurrence's company (the host builds it from its kernel).</param>
public sealed class PlanningProposalsInput(Func<ScheduledInputRequest, ReadScope> readScope) : IScheduledInput
{
    private readonly Func<ScheduledInputRequest, ReadScope> _readScope = readScope ?? throw new ArgumentNullException(nameof(readScope));

    /// <inheritdoc />
    public string Command => "planning.save-proposals";

    /// <inheritdoc />
    public async Task<ScheduledInputResult> PrepareAsync(ScheduledInputRequest request, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Command is not SaveProposals step || step.Scope is not { } scope)
        {
            return new ScheduledInputResult(null, [new TypedError(
                PlanningErrors.ScopeRequired,
                "A scheduled save of proposals needs the location and the scope of the plan to read.",
                "scope",
                "scope-with-schedule",
                new SuggestedCommand("schedule.update", "Give the step a locationCode and a scope."))]);
        }

        PlanResult plan;
        try
        {
            // The company's collation, as the host's reads set it (docs/specs/list-usability-2.md section 7).
            var readScope = _readScope(request);
            readScope = readScope with { Collation = await readScope.CollationAsync(cancellationToken).ConfigureAwait(false) };
            plan = await PlanningReads.PlanAsync(
                readScope,
                new PlanRequest(step.LocationCode, scope.ItemNo, request.OccurrenceDate, scope.HorizonDays),
                cancellationToken).ConfigureAwait(false);
        }
        catch (QueryRefusedException e)
        {
            return new ScheduledInputResult(null, [e.Error]);
        }

        if (plan.Proposals.Count == 0)
        {
            return ScheduledInputResult.Nothing(new TypedError(
                PlanningErrors.NothingToSave,
                "The plan has nothing to propose on this date, so no set was saved.",
                "scope",
                "plan-has-proposals",
                new SuggestedCommand(PlanningReadNames.Requirements, "Nothing is needed: the next occurrence plans again.")));
        }

        return new ScheduledInputResult(
            step with { AsOf = request.OccurrenceDate, Proposals = [.. plan.Proposals.Select(ProposalValidator.ToInput)], Basis = plan.Header.Basis },
            []);
    }
}
