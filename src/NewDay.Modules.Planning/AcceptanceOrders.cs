using NewDay.Kernel;
using NewDay.Modules.Manufacturing;
using NewDay.Modules.Orders;

namespace NewDay.Modules.Planning;

/// <summary>A create-order follow-up of an acceptance whose order is not created yet: its kind and, for production, its proposal.</summary>
/// <param name="Kind">Production or purchase.</param>
/// <param name="ProposalId">The production proposal the follow-up carries; null for a purchase group.</param>
public sealed record PendingCreatedOrder(ProposalKind Kind, string? ProposalId);

/// <summary>
/// The synchronous row <c>planning.acceptance-orders/{company:D}:{sha256(setNo)}</c> (C1, #610, #680): the orders the
/// acceptance of one set created. The acceptance's <see cref="ProposalsAccepted"/> lists its create-order follow-ups as
/// pending; each <c>production.order-created</c> or <c>purchase.order-created</c> that one of them makes in the same
/// commit takes its pending entry and adds its number. An order made later, by hand, with the same source text finds
/// nothing pending and is never added, so the row never trusts a source text alone; hashing the set part keeps free-text
/// <c>sourceRef</c> values out of stream keys, locks and audit reads.
/// </summary>
/// <param name="Pending">The create follow-ups still to come (empty once the acceptance committed).</param>
/// <param name="OrderNos">The numbers of the orders the acceptance created, in step order.</param>
public sealed record AcceptanceOrdersState(IReadOnlyList<PendingCreatedOrder> Pending, IReadOnlyList<string> OrderNos);

/// <summary>
/// Which draft orders a planning acceptance created (planning.md C1-3). A handler cannot read the asynchronous read model
/// <c>planning.accepted-orders</c>, and a synchronous fold does not see the command id of an event; so this synchronous
/// projection ties each created order to its acceptance within the commit that created both (the follow-ups commit with
/// the acceptance, in step order). The save validator and the plan read both look an order up here, so the save accepts
/// exactly the change proposals a read can make, and the read's basis records the row.
/// </summary>
internal static class AcceptanceOrders
{
    /// <summary>The event types the row folds.</summary>
    public static readonly IReadOnlyCollection<Type> Events = [typeof(ProposalsAccepted), typeof(ProductionOrderCreated), typeof(PurchaseOrderCreated)];

    /// <summary>The row an event touches: the acceptance's set, or the set its order's source text names; null for none.</summary>
    /// <param name="stream">The event's stream (<c>{company:D}:…</c>).</param>
    /// <param name="event">The event.</param>
    public static string? Key(StreamId stream, Event @event) => @event switch
    {
        ProposalsAccepted a when a.FollowUps.Any(f => f.OrderNo is null) => PlanningStreams.AcceptanceOrdersKey(PlanningStreams.CompanyPart(stream), a.No),
        ProductionOrderCreated c when Split(c.SourceRef) is { Proposal: not null } source => PlanningStreams.AcceptanceOrdersKey(PlanningStreams.CompanyPart(stream), source.SetNo),
        PurchaseOrderCreated p when Split(p.SourceRef) is { Proposal: null } source => PlanningStreams.AcceptanceOrdersKey(PlanningStreams.CompanyPart(stream), source.SetNo),
        _ => null,
    };

    /// <summary>The fold (pure).</summary>
    /// <param name="row">The row before.</param>
    /// <param name="input">The event and its stream.</param>
    public static AcceptanceOrdersState? Apply(AcceptanceOrdersState? row, SyncFoldInput input)
    {
        switch (input.Event)
        {
            case ProposalsAccepted a:
                return new AcceptanceOrdersState(
                    [.. a.FollowUps.Where(f => f.OrderNo is null).Select(f => new PendingCreatedOrder(f.Kind, f.Kind == ProposalKind.Production ? f.ProposalIds[0] : null))],
                    row?.OrderNos ?? []);
            case ProductionOrderCreated c when row is not null && Split(c.SourceRef) is { Proposal: { } proposal }:
                return Take(row, p => p.Kind == ProposalKind.Production && p.ProposalId == proposal, c.OrderNo);
            case PurchaseOrderCreated p when row is not null:
                return Take(row, x => x.Kind == ProposalKind.Purchase, p.No);
            default:
                return row;
        }
    }

    /// <summary>True when the acceptance of the set the order's source text names created <paramref name="orderNo"/>.</summary>
    /// <param name="reads">The handler's reads (the row enters its read set).</param>
    /// <param name="company">The company.</param>
    /// <param name="orderNo">The order.</param>
    /// <param name="sourceRef">The order's source text.</param>
    public static bool Created(IReadContext reads, CompanyId company, string orderNo, string? sourceRef) =>
        Split(sourceRef) is { } source
        && reads.Get<AcceptanceOrdersState>(PlanningStreams.AcceptanceOrders(company, source.SetNo)) is { } row
        && row.OrderNos.Contains(orderNo, StringComparer.Ordinal);

    /// <summary>The set number and, for a production order, the proposal of a source text <c>PLN-n</c> or <c>PLN-n/P-k</c>; null when there is none.</summary>
    /// <param name="sourceRef">The source text.</param>
    public static (string SetNo, string? Proposal)? Split(string? sourceRef)
    {
        var text = sourceRef?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        var slash = text.LastIndexOf('/');
        if (slash < 0)
        {
            return (text, null);
        }

        var setNo = text[..slash];
        var proposal = text[(slash + 1)..];
        return setNo.Length == 0 || proposal.Length == 0 ? null : (setNo, proposal);
    }

    private static AcceptanceOrdersState Take(AcceptanceOrdersState row, Func<PendingCreatedOrder, bool> match, string orderNo)
    {
        var at = -1;
        for (var i = 0; i < row.Pending.Count; i++)
        {
            if (match(row.Pending[i]))
            {
                at = i;
                break;
            }
        }

        return at < 0
            ? row
            : new AcceptanceOrdersState([.. row.Pending.Where((_, i) => i != at)], [.. row.OrderNos, orderNo]);
    }
}
