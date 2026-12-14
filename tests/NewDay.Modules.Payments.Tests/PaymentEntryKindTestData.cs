using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using static NewDay.Modules.Payments.Tests.PaymentsTestData;

namespace NewDay.Modules.Payments.Tests;

/// <summary>
/// Helpers of docs/specs/slice-2/payments.md §6 "The entry says what kind it is" (#277, ADR 0044): the three kinds
/// payments marks its entries with (decision 3), the fact families explain gives a line (payment, settlement, and the
/// payments' <c>reversal.of</c>), and the explainers reached directly through <c>kernel.Catalog.LineExplainers</c> on a
/// committed entry or on that entry rebuilt with another kind (the spec's test notes; as PartySnapshotExplainTests).
/// </summary>
public static class PaymentEntryKindTestData
{
    public const string PaymentKind = "payments.payment";
    public const string ExchangeKind = "payments.exchange-difference";
    public const string WriteOffKind = "payments.write-off";

    /// <summary>The fact families a line can get from payments (decision 4's table, Y79 "no line gets more than one family").</summary>
    public enum Family
    {
        /// <summary><c>payment.*</c> (E9, E10).</summary>
        Payment,

        /// <summary><c>settlement.*</c> (Y71, WO12).</summary>
        Settlement,

        /// <summary><c>reversal.of</c> sourced to a payment or a settlement (E11, E12).</summary>
        Reversal,
    }

    /// <summary>True for a fact sourced to a payments stream (payment, settlement, open item).</summary>
    public static bool FromPayments(ExplainFact fact) =>
        fact.Source is { } source && source.Category.StartsWith("payments.", StringComparison.Ordinal);

    /// <summary>The payments families among <paramref name="facts"/>.</summary>
    public static Family[] Families(IEnumerable<ExplainFact> facts)
    {
        var list = facts.ToArray();
        var families = new List<Family>();
        if (list.Any(f => f.Code.StartsWith("payment.", StringComparison.Ordinal)))
        {
            families.Add(Family.Payment);
        }

        if (list.Any(f => f.Code.StartsWith("settlement.", StringComparison.Ordinal)))
        {
            families.Add(Family.Settlement);
        }

        if (list.Any(f => f.Code == PostingLineFacts.ReversalOf && FromPayments(f)))
        {
            families.Add(Family.Reversal);
        }

        return [.. families];
    }

    /// <summary>The facts' (code, value, source) whose code starts with one of <paramref name="prefixes"/>, in order.</summary>
    public static (string Code, string Value, StreamId? Source)[] Facts(IEnumerable<ExplainFact> facts, params string[] prefixes) =>
        [.. facts.Where(f => prefixes.Length == 0 || prefixes.Any(p => f.Code.StartsWith(p, StringComparison.Ordinal))).Select(f => (f.Code, f.Value, f.Source))];

    /// <summary>The committed entry of <paramref name="commandId"/> that <paramref name="which"/> picks; fails unless exactly one.</summary>
    public static PostedEntry EntryOf(InMemoryKernel kernel, Guid commandId, Func<JournalEntry, bool> which) =>
        Assert.Single(kernel.Journal, e => e.CommandId == commandId && which(e.Entry));

    /// <summary>The committed entries of <paramref name="commandId"/>, in journal order.</summary>
    public static PostedEntry[] EntriesOf(InMemoryKernel kernel, Guid commandId) =>
        [.. kernel.Journal.Where(e => e.CommandId == commandId)];

    /// <summary>True when the entry has a line on <paramref name="account"/> of <paramref name="amount"/>.</summary>
    public static bool Has(JournalEntry entry, string account, decimal amount) =>
        entry.Lines.Any(l => l.Account == account && l.Amount.Amount == amount);

    /// <summary>Explains every line of a committed entry through the kernel's explain (the real path, with the stored kind).</summary>
    public static ExplainedEntry Explain(InMemoryKernel kernel, PostedEntry entry)
    {
        var explanation = kernel.Explainer().ExplainAsync(TestContexts.Default, new ExplainRequest(new EntryTarget(entry.Sequence)), CancellationToken.None).GetAwaiter().GetResult();
        Assert.NotNull(explanation);
        return Assert.Single(explanation.Entries);
    }

    /// <summary>The entry rebuilt with <paramref name="kind"/> (null: as committed before this change), same lines, number, text and closing mark.</summary>
    public static PostedEntry WithKind(PostedEntry entry, string? kind, string? documentNo = null) =>
        entry with
        {
            Entry = new JournalEntry(entry.Entry.PostingDate, entry.Entry.Lines, documentNo ?? entry.Entry.DocumentNo, entry.Entry.Description, entry.Entry.Closing, kind: kind),
        };

    /// <summary>
    /// The facts every installed line explainer gives each line of <paramref name="entry"/> (which may be a rebuilt entry),
    /// with the audit record and events of the command that committed it: index by index.
    /// </summary>
    public static ExplainFact[][] ExplainDirectly(InMemoryKernel kernel, PostedEntry entry)
    {
        var audit = Assert.Single(kernel.Audit, a => a.CommandId == entry.CommandId);
        var events = kernel.Log.Where(e => e.CommandId == entry.CommandId).ToArray();
        return
        [
            .. entry.Entry.Lines.Select((_, i) =>
            {
                var context = new LineExplainContext(entry, i, audit, events) { DescribeSlot = kernel.Catalog.DescribeSlot };
                return kernel.Catalog.LineExplainers.SelectMany(x => x.Explain(context)).ToArray();
            }),
        ];
    }
}
