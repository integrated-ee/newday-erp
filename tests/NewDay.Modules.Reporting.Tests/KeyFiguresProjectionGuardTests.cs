using System.Runtime.CompilerServices;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Banking;
using NewDay.Modules.Payments;
using NewDay.Modules.Sales;
using static NewDay.Modules.Reporting.Tests.KeyFiguresTestData;

namespace NewDay.Modules.Reporting.Tests;

/// <summary>
/// ADR 0030 (#403): the key figures' one-row-per-company projections fold the bank entries' and open items' states, but
/// a synchronous projection only sees the event types it registered. So every event type that changes a bank entry's
/// state must reach the company's <c>bank.account-uncleared</c> row, and every one that changes an open item's state
/// must reach its <c>payments.open-amounts</c> row; otherwise a future event (a new way to clear an entry, a new
/// settlement path) would change the lists and leave the home page's counts and amounts stale.
/// <para>
/// Which events the evolver "reacts to" is found through the catalog's public fold (<see cref="ModuleCatalog.Apply"/>):
/// every registered event type, as an instance with default members, folded into real states of HK-data after every path (and null, and each entry state with every status); an
/// event the fold returns a different state for, or throws on (it read the event's members), is one it handles. Which
/// rows an event reaches is the catalog's public routing (<see cref="ModuleCatalog.SyncProjectionRowsOf"/>) of the event as committed.
/// </para>
/// </summary>
public sealed class KeyFiguresProjectionGuardTests
{
    private static object? Fold(ModuleCatalog catalog, StreamId stream, object? state, Event e, out bool threw)
    {
        try
        {
            threw = false;
            return catalog.Apply(stream, state, e);
        }
#pragma warning disable CA1031 // Any exception means the fold's arm for this event ran and read its (default) members.
        catch (Exception)
#pragma warning restore CA1031
        {
            threw = true;
            return null;
        }
    }

    /// <summary>The registered event types whose fold into any of <paramref name="states"/> on <paramref name="stream"/> changes the state or throws.</summary>
    private static SortedSet<string> Handled(ModuleCatalog catalog, StreamId stream, IReadOnlyList<object?> states, out Dictionary<string, Event> instances)
    {
        var handled = new SortedSet<string>(StringComparer.Ordinal);
        instances = new Dictionary<string, Event>(StringComparer.Ordinal);
        foreach (var type in catalog.Events.Keys.Concat(catalog.KernelEvents.Keys).Where(t => !t.IsAbstract))
        {
            var e = (Event)RuntimeHelpers.GetUninitializedObject(type);
            instances[type.Name] = e;
            foreach (var state in states)
            {
                var after = Fold(catalog, stream, state, e, out var threw);
                if (threw || !ReferenceEquals(after, state))
                {
                    handled.Add(type.Name);
                    break;
                }
            }
        }

        return handled;
    }

    /// <summary>
    /// The handled events that do not reach <paramref name="row"/>. Each is routed as it was committed when HK-data's log
    /// has one (its own stream and members, since a key may read the event), otherwise as the default instance on
    /// <paramref name="stream"/>.
    /// </summary>
    private static string[] NotRouted(InMemoryKernel kernel, StreamId stream, StreamId row, SortedSet<string> handled, Dictionary<string, Event> instances) =>
    [
        .. handled.Where(name =>
        {
            var logged = kernel.Log.LastOrDefault(r => r.Event.GetType().Name == name && r.Stream.Category == stream.Category);
            var (on, e) = logged is null ? (stream, instances[name]) : (logged.Stream, logged.Event);
            try
            {
                return !kernel.Catalog.SyncProjectionRowsOf(on, e).Contains(row);
            }
#pragma warning disable CA1031 // A key function that cannot route the event is reported, not hidden.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                throw new Xunit.Sdk.XunitException($"Routing {name} ({(logged is null ? "default members" : "as committed")}) to {row} threw {ex.GetType().Name}.");
            }
        }),
    ];

    /// <summary>Each state as it is and with every status and with its proposal rejected, so each arm of the fold meets a state it acts on.</summary>
    private static List<object?> Variants(IEnumerable<BankEntryState> states) =>
    [
        null,
        .. states.SelectMany(s => Enum.GetValues<BankEntryStatus>().SelectMany(status => new[] { s with { Status = status }, s with { Status = status, ProposalRejected = true } })),
    ];

    private static Guid S11Line(int line) => BankEntries.Id(Tenant, Company, LhvEur, "S-11", line);

    /// <summary>
    /// HK-data and then every path once, so the log holds each event as committed: the +200.00 line matched to PR-1 and
    /// unmatched, the PM-1 proposal rejected, the fee posted and reversed, PR-1's settlement of SI-1 unapplied (both
    /// unsettled), PR-2 (not applied) reversed and S-11 voided.
    /// </summary>
    private static InMemoryKernel EveryPath()
    {
        var kernel = HkData(
            new MatchBankEntryToPayment(Id(), S11Line(1), "PR-1"),
            new UnmatchBankEntry(Id(), S11Line(1)),
            new RejectBankEntryProposal(Id(), S11Line(2), "not this payment"),
            new PostBankEntryToAccount(Id(), S11Line(3), [new BankEntryPostingLine(OtherExpenses)]),
            new ReverseBankEntryPosting(Id(), S11Line(3), Nov(30)));
        var pr1 = kernel.Log.Single(r => r.Event is PaymentRecorded { No: "PR-1" }).CommandId;
        Given(
            kernel,
            new UnapplySettlement(Id(), pr1, Nov(30)),
            new ReversePayment(Id(), "PR-2", Dec(2)),
            new VoidBankStatement(Id(), LhvEur, "S-11", "re-import"));
        return kernel;
    }

    [Fact]
    public void Every_event_a_bank_entry_folds_reaches_the_company_s_uncleared_row()
    {
        // [INVARIANT] ADR 0030: the bank.account-uncleared row sees every change of an entry's status or proposal.
        var kernel = EveryPath();
        var entries = kernel.Streams().Values.Select(s => s.State).OfType<BankEntryState>().ToArray();
        Assert.Contains(entries, s => s.Entry.Proposal is not null);
        Assert.All(
            new[] { typeof(BankEntryMatched), typeof(BankEntryUnmatched), typeof(BankEntryProposalRejected), typeof(BankEntryPostedToAccount), typeof(BankEntryPostingReversed), typeof(BankEntryVoided) },
            t => Assert.Contains(kernel.Log, r => r.Event.GetType() == t));
        var stream = BankStreams.Entry(Company, Guid.NewGuid());

        var handled = Handled(kernel.Catalog, stream, Variants(entries), out var instances);

        // The detector finds what the evolver is known to handle and nothing of another module.
        Assert.Superset(
            new SortedSet<string>(StringComparer.Ordinal)
            {
                nameof(BankEntryImported), nameof(BankEntryMatched), nameof(BankEntryUnmatched), nameof(BankEntryVoided),
                nameof(BankEntryPostedToAccount), nameof(BankEntryPostingReversed), nameof(BankEntryProposalRejected),
            },
            handled);
        Assert.DoesNotContain(nameof(SalesInvoicePosted), handled);
        Assert.DoesNotContain(nameof(OpenItemSettled), handled);

        Assert.Empty(NotRouted(kernel, stream, BankAccountFigures.Uncleared(Company), handled, instances));
    }

    [Fact]
    public void Every_event_an_open_item_folds_reaches_the_company_s_open_amounts_row()
    {
        // [INVARIANT] ADR 0030: the payments.open-amounts row sees every change of an item's remaining amount or reversal.
        var kernel = EveryPath();
        var states = kernel.Streams().Where(s => s.Key.Category == PaymentStreams.OpenItemCategory).Select(s => s.Value.State).ToList();
        Assert.Contains(states, s => s is OpenItemState { Settlements.Count: > 0 });
        Assert.All(new[] { typeof(OpenItemUnsettled), typeof(OpenItemReversed) }, t => Assert.Contains(kernel.Log, r => r.Event.GetType() == t));
        var stream = PaymentStreams.OpenItem(Company, "SI-99");

        var handled = Handled(kernel.Catalog, stream, [null, .. states], out var instances);

        Assert.Superset(
            new SortedSet<string>(StringComparer.Ordinal) { nameof(OpenItemOpened), nameof(OpenItemSettled), nameof(OpenItemUnsettled), nameof(OpenItemReversed) },
            handled);
        Assert.DoesNotContain(nameof(SalesInvoicePosted), handled);
        Assert.DoesNotContain(nameof(BankEntryMatched), handled);

        Assert.Empty(NotRouted(kernel, stream, OpenAmounts.Row(Company), handled, instances));
    }
}
