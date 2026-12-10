using System.Globalization;
using NewDay.Kernel;

namespace NewDay.Modules.Planning;

/// <summary>A row of <c>planning.proposal-set-list</c> (P3, PE37): a saved set, newest first.</summary>
[Label("en", "Planning proposals")]
[Label("et", "Planeerimise ettepanekud")]
public sealed record ProposalSetListRow(
    [Hidden, Label("en", "Set id"), Label("et", "Komplekti id")] string Id,
    [Label("en", "Set"), Label("et", "Komplekt")] string SetId,
    [Label("en", "Number"), Label("et", "Number"), Sortable(SortOrder.Descending)] string No,
    [Label("en", "Status"), Label("et", "Olek"), Filter,
     Option("saved", "en", "Saved"), Option("saved", "et", "Salvestatud"),
     Option("accepted", "en", "Accepted"), Option("accepted", "et", "Kinnitatud"),
     Option("discarded", "en", "Discarded"), Option("discarded", "et", "Loobutud")] ProposalSetStatus Status,
    [Label("en", "Location"), Label("et", "Ladu"), Filter(Lookup = "location")] string LocationCode,
    [Label("en", "Origin"), Label("et", "Päritolu"), Filter,
     Option("plan", "en", "Based on plan read"), Option("plan", "et", "Plaani lugemise põhjal"),
     Option("external", "en", "External"), Option("external", "et", "Väline")] ProposalOrigin Origin,
    [Label("en", "Planning date"), Label("et", "Planeerimise kuupäev")] DateOnly AsOf,
    [Label("en", "Source system"), Label("et", "Lähtesüsteem")] string? Source);

/// <summary>A proposal of the set record: what was saved, with the figures, and its status in the set.</summary>
public sealed record ProposalSetProposalView(
    [Label("en", "Proposal"), Label("et", "Ettepanek")] string Id,
    [Label("en", "Status"), Label("et", "Olek"),
     Option("saved", "en", "Saved"), Option("saved", "et", "Salvestatud"),
     Option("accepted", "en", "Accepted"), Option("accepted", "et", "Kinnitatud"),
     Option("declined", "en", "Declined"), Option("declined", "et", "Tagasi lükatud")] string Status,
    [Label("en", "Kind"), Label("et", "Liik"),
     Option("production", "en", "Production"), Option("production", "et", "Tootmine"),
     Option("purchase", "en", "Purchase"), Option("purchase", "et", "Ost")] ProposalKind Kind,
    [Label("en", "Item"), Label("et", "Kaup"), Reference("item")] string ItemNo,
    [Label("en", "BOM alternative"), Label("et", "Koosluse alternatiiv")] string? BomAlternative,
    [Label("en", "Vendor"), Label("et", "Hankija"), Reference("vendor")] Guid? VendorId,
    [Label("en", "Currency"), Label("et", "Valuuta")] string? Currency,
    [Label("en", "Unit price"), Label("et", "Ühiku hind"), Scale(6)] decimal? UnitPrice,
    [Label("en", "Quantity"), Label("et", "Kogus"), Scale(6)] decimal Quantity,
    [Label("en", "Batches"), Label("et", "Partiide arv"), Scale(6)] decimal? Batches,
    [Label("en", "Start date"), Label("et", "Alguskuupäev")] DateOnly? StartDate,
    [Label("en", "Order date"), Label("et", "Tellimuse kuupäev")] DateOnly? OrderDate,
    [Label("en", "Due date"), Label("et", "Tähtaeg")] DateOnly DueDate,
    [Label("en", "Cuts"), Label("et", "Lõiked")] IReadOnlyList<ProposalCut> Cuts,
    [Label("en", "Material"), Label("et", "Materjal")] decimal? MaterialCost,
    [Label("en", "By-products"), Label("et", "Kõrvalsaadused")] decimal? ByProductValue,
    [Label("en", "Operations"), Label("et", "Operatsioonid")] decimal? OperationCost,
    [Label("en", "Total cost"), Label("et", "Kogukulu")] decimal? TotalCost,
    [Label("en", "Cost per unit"), Label("et", "Ühiku kulu")] decimal? CostPerUnit);

/// <summary>An order an acceptance created (from <c>planning.accepted-orders</c>); the number is null while being recorded.</summary>
public sealed record ProposalSetOrderView(
    [Hidden, Label("en", "Command"), Label("et", "Käsk")] Guid CommandId,
    [Label("en", "Kind"), Label("et", "Liik"),
     Option("production", "en", "Production"), Option("production", "et", "Tootmine"),
     Option("purchase", "en", "Purchase"), Option("purchase", "et", "Ost")] ProposalKind Kind,
    [Label("en", "Proposals"), Label("et", "Ettepanekud")] IReadOnlyList<string> ProposalIds,
    [Label("en", "Order"), Label("et", "Tellimus")] string? OrderNo,
    [Label("en", "Being recorded"), Label("et", "Salvestamisel")] bool BeingRecorded);

/// <summary>The record <c>planning-proposal-set</c> (P3, PE37; planning-extensions X2).</summary>
[Label("en", "Planning proposal set"), Label("et", "Planeerimise ettepanekute komplekt")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record ProposalSetView(
    [Label("en", "Set"), Label("et", "Komplekt")] string SetId,
    [Label("en", "Number"), Label("et", "Number")] string No,
    [Label("en", "Status"), Label("et", "Olek"),
     Option("saved", "en", "Saved"), Option("saved", "et", "Salvestatud"),
     Option("accepted", "en", "Accepted"), Option("accepted", "et", "Kinnitatud"),
     Option("discarded", "en", "Discarded"), Option("discarded", "et", "Loobutud")] ProposalSetStatus Status,
    [Label("en", "Origin"), Label("et", "Päritolu"),
     Option("plan", "en", "Based on plan read"), Option("plan", "et", "Plaani lugemise põhjal"),
     Option("external", "en", "External"), Option("external", "et", "Väline")] ProposalOrigin Origin,
    [Label("en", "Source system"), Label("et", "Lähtesüsteem")] string? Source,
    [Label("en", "External reference"), Label("et", "Väline viide")] string? ExternalRef,
    [Label("en", "Saved by"), Label("et", "Salvestaja")] Actor SavedBy,
    [Label("en", "Planning date"), Label("et", "Planeerimise kuupäev")] DateOnly AsOf,
    [Label("en", "Location"), Label("et", "Ladu"), Reference("location")] string LocationCode,
    [Label("en", "Plan scope"), Label("et", "Plaani ulatus")] ProposalScope? Scope,
    [Label("en", "Note"), Label("et", "Märkus")] string? Note,
    [Label("en", "Plan basis"), Label("et", "Plaani alus")] string? Basis,
    [Label("en", "Acceptances at save"), Label("et", "Kinnitusi salvestamisel")] long AcceptanceVersion,
    [Label("en", "Proposals"), Label("et", "Ettepanekud")] IReadOnlyList<ProposalSetProposalView> Proposals,
    [Label("en", "Created orders"), Label("et", "Loodud tellimused")] IReadOnlyList<ProposalSetOrderView> CreatedOrders,
    [Hidden, Warnings, Label("en", "Warnings"), Label("et", "Hoiatused")] IReadOnlyList<TypedError> Warnings,
    [Hidden] IReadOnlyList<string> ProposalIds);

/// <summary>The list, the record and the read model of P3: <c>planning.proposal-set-list</c> and <c>planning-proposal-set</c>.</summary>
internal static class ProposalReads
{
    /// <summary>The list index of proposal sets.</summary>
    internal const string SetIndex = "planning.proposal-sets";

    /// <summary>The index entries of a set: by company, status, location and origin; key its number (newest first when descending).</summary>
    internal static IReadOnlyList<ListIndexEntry> SetEntries(StreamId stream, ProposalSetState state)
    {
        var company = ListKeys.Company(stream);
        var key = ListKeys.Number(state.Saved.No);
        return
        [
            new(company, key),
            new(ListKeys.Filter(company, "status", ProposalHandlers.Wire(state.Status)), key),
            new(ListKeys.Filter(company, "location", state.Saved.LocationCode), key),
            new(ListKeys.Filter(company, "origin", Wire(state.Origin)), key),
        ];
    }

    private static string Wire(ProposalOrigin origin) => origin.ToString().ToLowerInvariant();

    /// <summary><c>planning.proposal-set-list</c>: newest first; one filter is the partition, the others are checks.</summary>
    internal static async Task<QueryPage> SetListAsync(ReadScope scope, QueryRequest request, CancellationToken ct)
    {
        var company = ListKeys.Company(scope.Company);
        var status = request.Filters.GetValueOrDefault("status");
        var location = request.Filters.GetValueOrDefault("locationCode");
        var origin = request.Filters.GetValueOrDefault("origin");
        var partition = status is not null ? ListKeys.Filter(company, "status", status)
            : location is not null ? ListKeys.Filter(company, "location", location)
            : origin is not null ? ListKeys.Filter(company, "origin", origin)
            : company;
        var scan = new ListIndexScan(partition, request.Sort?.Descending ?? true)
        {
            Keep = r => r.State is ProposalSetState s
                && (status is null || ProposalHandlers.Wire(s.Status) == status)
                && (location is null || s.Saved.LocationCode == location)
                && (origin is null || Wire(s.Origin) == origin),
        };
        var page = await scope.PageAsync(request, SetIndex, scan, ct).ConfigureAwait(false);
        return page.ToQueryPage(r =>
        {
            var s = (ProposalSetState)r.State;
            return new ProposalSetListRow(s.Saved.SetId, s.Saved.SetId, s.Saved.No, s.Status, s.Saved.LocationCode, s.Origin, s.Saved.AsOf, s.Saved.Source);
        });
    }

    /// <summary>The record read of <c>planning-proposal-set</c>, with its actions (<i>Accept</i>, <i>Discard</i>) while the set is saved.</summary>
    internal static RecordReadDefinition Record()
    {
        var setId = new Dictionary<string, string> { ["setId"] = "setId" };
        return RecordReadDefinition.For<ProposalSetView>(PlanningReadNames.ProposalSet, PlanningStreams.ProposalSetCategory, ReadSetAsync) with
        {
            TitleField = "no",
            NumberField = "no",
            StatusField = "status",
            Actions =
            [
                new RecordAction(
                    PlanningHandlers.Name<AcceptProposals>(),
                    new Dictionary<string, string> { ["setId"] = "setId", ["proposalIds"] = "proposalIds" },
                    ModuleTexts.Of("Accept", "Kinnita"),
                    WhenField: "status",
                    WhenEquals: "saved"),
                new RecordAction(
                    PlanningHandlers.Name<DiscardProposals>(),
                    setId,
                    ModuleTexts.Of("Discard", "Loobu"),
                    WhenField: "status",
                    WhenEquals: "saved"),
            ],
        };
    }

    private static async Task<RecordSnapshot?> ReadSetAsync(ReadScope scope, string id, CancellationToken ct)
    {
        if (!ProposalHandlers.IsId(id))
        {
            return null;
        }

        var stream = PlanningStreams.ProposalSet(scope.Company, id);
        if (await scope.State.GetStateAsync(scope.Tenant, stream, ct).ConfigureAwait(false) is not { State: ProposalSetState state } row)
        {
            return null;
        }

        var saved = state.Saved;
        var accepted = state.Accepted.ToHashSet(StringComparer.Ordinal);
        var proposals = saved.Proposals.Select(p => new ProposalSetProposalView(
            p.Id,
            state.Status != ProposalSetStatus.Accepted ? "saved" : accepted.Contains(p.Id) ? "accepted" : "declined",
            p.Kind,
            p.ItemNo,
            p.BomAlternative,
            p.VendorId,
            p.Currency,
            p.UnitPrice,
            p.Quantity,
            p.Batches,
            p.StartDate,
            p.OrderDate,
            p.DueDate,
            p.Cuts,
            p.MaterialCost,
            p.ByProductValue,
            p.OperationCost,
            p.TotalCost,
            p.CostPerUnit)).ToArray();

        var orders = new List<ProposalSetOrderView>(state.FollowUps.Count);
        foreach (var f in state.FollowUps)
        {
            var model = await scope.ReadModels.GetAsync<AcceptedOrderRow>(PlanningReadNames.AcceptedOrders, f.CommandId.ToString("D"), ct).ConfigureAwait(false);
            orders.Add(new ProposalSetOrderView(f.CommandId, f.Kind, f.ProposalIds, model?.OrderNo, model?.OrderNo is null));
        }

        var warnings = new List<TypedError>(saved.Skipped.Select(ProposalHandlers.Skipped));
        if (state.Status == ProposalSetStatus.Saved)
        {
            warnings.AddRange(await OpenWarningsAsync(scope, state, ct).ConfigureAwait(false));
        }

        return new RecordSnapshot(stream, row.Version, new ProposalSetView(
            saved.SetId,
            saved.No,
            state.Status,
            state.Origin,
            saved.Source,
            saved.ExternalRef,
            saved.SavedBy,
            saved.AsOf,
            saved.LocationCode,
            saved.Scope,
            saved.Note,
            saved.Basis,
            saved.AcceptanceVersion,
            proposals,
            orders,
            warnings,
            [.. saved.Proposals.Select(p => p.Id)]));
    }

    /// <summary>
    /// The warnings of a saved set: superseded when its location had an acceptance since the save (PE43); with a basis, stale
    /// when the recomputed basis differs (or stale-check-failed when the recomputation is refused, planning-extensions
    /// decision 8); without one, the save validator's refusals now (decision 11).
    /// </summary>
    private static async Task<IReadOnlyList<TypedError>> OpenWarningsAsync(ReadScope scope, ProposalSetState state, CancellationToken ct)
    {
        var saved = state.Saved;
        var warnings = new List<TypedError>();
        var acceptance = await scope.State.GetStateAsync(scope.Tenant, PlanningStreams.Acceptance(scope.Company, saved.LocationCode), ct).ConfigureAwait(false);
        var current = (acceptance?.State as AcceptanceState)?.Count ?? 0L;
        if (current != saved.AcceptanceVersion)
        {
            warnings.Add(new TypedError(
                PlanningErrors.ProposalsSuperseded,
                $"Another set was accepted at {saved.LocationCode} after this one was saved.",
                "setId",
                "no-acceptance-since-save",
                new SuggestedCommand(PlanningHandlers.Name<DiscardProposals>(), "Discard the set, then save proposals from a new plan read."),
                ErrorArgs.Of(("savedAt", saved.AcceptanceVersion.ToString(CultureInfo.InvariantCulture)), ("current", current.ToString(CultureInfo.InvariantCulture)))));
        }

        if (saved.Basis is { Length: > 0 } basis)
        {
            if (saved.Scope is { } planScope && await StaleAsync(scope, saved, planScope, basis, ct).ConfigureAwait(false) is { } stale)
            {
                warnings.Add(stale);
            }
        }
        else if (scope.Committed is { } committed)
        {
            var inputs = saved.Proposals.Select(ProposalValidator.ToInput).ToArray();
            var (_, errors) = await committed.ReadCommittedAsync(
                new CommandContext(scope.Tenant, scope.Company, saved.SavedBy),
                reads => ProposalValidator.Validate(saved.LocationCode, saved.AsOf, inputs, reads),
                ct).ConfigureAwait(false);
            warnings.AddRange(errors);
        }

        return warnings;
    }

    /// <summary>The stale warning when the basis of the set's scope, location and date differs now; null when it is the same.</summary>
    private static async Task<TypedError?> StaleAsync(ReadScope scope, ProposalsSaved saved, ProposalScope planScope, string basis, CancellationToken ct)
    {
        PlanResult plan;
        try
        {
            plan = await PlanningReads.PlanAsync(scope, new PlanRequest(saved.LocationCode, planScope.ItemNo, saved.AsOf, planScope.HorizonDays), ct).ConfigureAwait(false);
        }
        catch (QueryRefusedException e)
        {
            var args = new List<(string, string?)> { ("code", e.Error.Code) };
            foreach (var name in new[] { "slot", "provider" })
            {
                if (e.Error.Args?.GetValueOrDefault(name) is { } value)
                {
                    args.Add((name, value));
                }
            }

            return new TypedError(
                PlanningErrors.StaleCheckFailed,
                $"The plan could not be read again to check whether it changed ({e.Error.Code}).",
                "basis",
                "plan-readable",
                new SuggestedCommand(PlanningReadNames.Requirements, "Read the plan to see why it is refused."),
                ErrorArgs.Of([.. args]));
        }

        return plan.Header.Basis == basis
            ? null
            : new TypedError(
                PlanningErrors.ProposalsStale,
                "The plan has changed since the set was saved.",
                "basis",
                "basis-unchanged",
                new SuggestedCommand(PlanningReadNames.Proposals, "Read the plan again and save a new set, or accept this one as it is."));
    }
}
