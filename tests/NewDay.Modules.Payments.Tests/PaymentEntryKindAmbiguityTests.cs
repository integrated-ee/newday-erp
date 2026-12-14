using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using static NewDay.Modules.Payments.Tests.PaymentEntryKindTestData;
using static NewDay.Modules.Payments.Tests.PaymentsTestData;

namespace NewDay.Modules.Payments.Tests;

/// <summary>
/// docs/specs/slice-2/payments.md §6 decision 4 (#277, ADR 0044), the review's fail-safe: "A command applies or unapplies at
/// most one settlement, so there is at most one matching settlement." When a command's events nonetheless hold two
/// settlements that match an entry with a kind, the explainers give the entry no settlement facts rather than the wrong
/// settlement's. The events are the committed command's, with a second settlement added, explained through
/// <c>kernel.Catalog.LineExplainers</c>; today's one-settlement commands are unchanged.
/// </summary>
public sealed class PaymentEntryKindAmbiguityTests
{
    private static readonly Guid ReceiveId = new("27727700-0000-4000-8000-0000000000a1");

    private static readonly Guid OtherSettlement = new("27727700-0000-4000-8000-0000000000a2");

    /// <summary>Y50: SI-1 124.00 USD at 0.92, received in full on 20 Nov at 0.95, applying SI-1: a gain of 3.72.</summary>
    private static InMemoryKernel Y50()
    {
        var kernel = NewKernel([NewCustomer(), CreateUsd(), UsdRate(Nov1, 0.92m), UsdRate(Nov20, 0.95m), Invoice124(currency: Usd)]);
        Run(kernel, Receive(124.00m, postingDate: Nov20, currency: Usd, commandId: ReceiveId, applications: [Apply("SI-1")]));
        return kernel;
    }

    private static ExplainFact[][] ExplainWith(InMemoryKernel kernel, PostedEntry entry, Func<RecordedEvent[], IEnumerable<RecordedEvent>> events)
    {
        var audit = Assert.Single(kernel.Audit, a => a.CommandId == entry.CommandId);
        var recorded = events([.. kernel.Log.Where(e => e.CommandId == entry.CommandId)]).ToArray();
        return
        [
            .. entry.Entry.Lines.Select((_, i) =>
            {
                var context = new LineExplainContext(entry, i, audit, recorded) { DescribeSlot = kernel.Catalog.DescribeSlot };
                return kernel.Catalog.LineExplainers.SelectMany(x => x.Explain(context)).ToArray();
            }),
        ];
    }

    private static RecordedEvent Like(RecordedEvent template, Event @event) => template with { Event = @event };

    [Fact]
    public void An_exchange_entry_whose_number_two_applied_settlements_share_gets_no_settlement_facts()
    {
        var kernel = Y50();
        var exchange = EntryOf(kernel, ReceiveId, e => e.Kind == ExchangeKind);

        Assert.All(ExplainWith(kernel, exchange, e => e), facts => Assert.Equal([Family.Settlement], Families(facts)));

        var twice = ExplainWith(kernel, exchange, events =>
        {
            var applied = Assert.Single(events, e => e.Event is SettlementApplied);
            return [.. events, Like(applied, ((SettlementApplied)applied.Event) with { SettlementId = OtherSettlement })];
        });

        Assert.All(twice, facts => Assert.Empty(Families(facts)));
    }

    [Fact]
    public void A_reversed_exchange_entry_cites_the_unapplied_settlement_whose_items_include_its_document()
    {
        var kernel = Y50();
        var unapply = Unapply(ReceiveId, Nov21);
        Run(kernel, unapply);
        var reversal = EntryOf(kernel, unapply.CommandId, e => e.Kind == ExchangeKind);
        string[] Reversals(ExplainFact[] facts) => [.. facts.Where(f => f.Code == PostingLineFacts.ReversalOf).Select(f => f.Value)];

        Assert.All(ExplainWith(kernel, reversal, e => e), facts => Assert.Equal([ReceiveId.ToString("D")], Reversals(facts)));

        // A second unapplied settlement that unsettles other documents does not change which one the entry cites.
        var unrelated = ExplainWith(kernel, reversal, events =>
        {
            var unapplied = Assert.Single(events, e => e.Event is SettlementUnapplied);
            var item = events.First(e => e.Event is OpenItemUnsettled);
            return
            [
                Like(unapplied, new SettlementUnapplied(OtherSettlement, Nov21)),
                Like(item, new OpenItemUnsettled("SI-9", OtherSettlement, Nov21, 1.00m, 0.95m)),
                .. events,
            ];
        });
        Assert.All(unrelated, facts => Assert.Equal([ReceiveId.ToString("D")], Reversals(facts)));

        // Two unapplied settlements that both unsettle the entry's document: the entry cites neither.
        var ambiguous = ExplainWith(kernel, reversal, events =>
        {
            var unapplied = Assert.Single(events, e => e.Event is SettlementUnapplied);
            var item = events.First(e => e.Event is OpenItemUnsettled);
            return
            [
                .. events,
                Like(unapplied, new SettlementUnapplied(OtherSettlement, Nov21)),
                Like(item, new OpenItemUnsettled(reversal.Entry.DocumentNo!, OtherSettlement, Nov21, -1.00m, -0.95m)),
            ];
        });
        Assert.All(ambiguous, facts => Assert.Empty(Families(facts)));
    }
}
