using System.Globalization;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Payments;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;
using static NewDay.Modules.Orders.Tests.OrdersTestData;
using static NewDay.Modules.Orders.Tests.SalesOrdersTestData;

namespace NewDay.Modules.Orders.Tests;

/// <summary>
/// docs/specs/slice-2/payments.md §6 Y84 and its part of Y75 (#277, ADR 0044): reversing a USD credit memo whose
/// on-posting settlement realised an exchange difference, on the sales side (SC-1 for SI-1) and the purchase side (PC-1
/// for PI-1). The reversal command posts two entries: the credit memo's own reversing entry (sales or purchasing) and
/// payments' reversed exchange entry. The reversed exchange entry is the payments kind <c>payments.exchange-difference</c>
/// and every line gets <c>reversal.of</c> the on-posting settlement; the memo's own reversing entry has no kind and gets no
/// <c>reversal.of</c>.
/// <para>
/// Here, not in the payments tests: only the credit memo of an invoice that invoices shipments or receipts can be reversed
/// (OR126, B2), so these givens need orders. A credit memo is posted at its invoice's exchange rate (purchases decision 8),
/// so the difference on posting comes from the base part of a partial settlement: SI-1 (PI-1) is first paid a little in
/// USD, and the credit memo then settles the rest. The given searches a small set of such payments for one whose credit
/// memo settlement realises a difference, and fails as a precondition if there is none.
/// </para>
/// <para>
/// The oracle for which entry is which is the events, never the kind: the reversed exchange entry is the one whose lines
/// are the negated exchange lines of the memo's on-posting <see cref="SettlementApplied"/> (control −R for the party, gain
/// or loss account +R); the memo's own reversing entry is the other one.
/// </para>
/// </summary>
public sealed class PaymentEntryKindCreditMemoReversalTests
{
    private const string ExchangeKind = "payments.exchange-difference";

    private static readonly decimal[] SmallPayments = [0.05m, 0.07m, 0.03m, 0.01m, 0.10m, 0.13m, 1.11m, 3.33m, 7.77m, 11.11m, 0.55m];

    /// <summary>The given of one side: the kernel, the memo's on-posting settlement, and the reversal's result.</summary>
    private sealed record Given(InMemoryKernel Kernel, SettlementApplied OnPosting, Guid MemoCommand, Guid ReversalCommand, ExecutionResult Reversal);

    private static Given SalesSide()
    {
        foreach (var paid in SmallPayments)
        {
            var kernel = NewSalesKernel(
                St1(),
                CreateSoIn(Usd, C1, Nov(3), Main, SoLine(W, 8m, 20.00m)),
                Release("SO-1"),
                Ship("SO-1", Nov(5), ShLine(1, 5m, A01)),
                SalesInvoiceIn(Usd, C1, Nov(10), FromShipment("SH-1", 1, 5m, 20.00m)),
                new RecordReceivedPayment(Id(), C1, Nov(20), EstonianAccounts.Bank, paid, Usd, null, [new PaymentApplication("SI-1")]));
            var memo = SalesCreditMemo("SI-1", Nov(21));
            var settlement = OnPostingSettlement(Run(kernel, memo));
            if (settlement is { RealizedGainLoss: not 0m })
            {
                var reverse = ReverseSalesMemo("SC-1", Nov(22));
                return new(kernel, settlement, memo.CommandId, reverse.CommandId, Run(kernel, reverse));
            }
        }

        Assert.Fail("Precondition: no partial USD payment of SI-1 leaves a credit memo settlement on posting that realises an exchange difference (spec question on Y84's given).");
        return null!;
    }

    private static Given PurchaseSide()
    {
        foreach (var paid in SmallPayments)
        {
            var kernel = NewKernel(
                UsdOrder(),
                Issue("PO-1"),
                Receive("PO-1", Nov(10), RcLine(1, 10m)),
                InvoiceIn(Usd, V2, "US-9", Nov(10), new PurchaseLine("Widget", 10m, 3.00m, Account: null, TaxCategory: EstonianTaxCategories.Standard, ReceiptNo: "GR-1", ReceiptLineNo: 1)),
                new RecordMadePayment(Id(), V2, Nov(20), EstonianAccounts.Bank, paid, Usd, null, [new PaymentApplication("PI-1")]));
            var memo = CreditMemo("PI-1", Nov(21));
            var settlement = OnPostingSettlement(Run(kernel, memo));
            if (settlement is { RealizedGainLoss: not 0m })
            {
                var reverse = ReverseCreditMemo("PC-1", Nov(22));
                return new(kernel, settlement, memo.CommandId, reverse.CommandId, Run(kernel, reverse));
            }
        }

        Assert.Fail("Precondition: no partial USD payment of PI-1 leaves a credit memo settlement on posting that realises an exchange difference (spec question on Y84's given).");
        return null!;
    }

    private static SettlementApplied? OnPostingSettlement(ExecutionResult memo) =>
        memo.Events.Select(e => e.Event).OfType<SettlementApplied>().SingleOrDefault();

    public static TheoryData<string> Sides => new() { "sales", "purchase" };

    private static Given Side(string side) => side == "sales" ? SalesSide() : PurchaseSide();

    // ---- the model -------------------------------------------------------------------------------------------------

    private static string Signature(IEnumerable<(string Account, decimal Amount, PartyRef? Party)> lines) =>
        string.Join(" | ", lines
            .Where(l => l.Amount != 0m)
            .Select(l => string.Create(CultureInfo.InvariantCulture, $"{l.Account} {l.Amount:0.00##} {l.Party}"))
            .Order(StringComparer.Ordinal));

    private static string LinesOf(JournalEntry entry) =>
        Signature(entry.Lines.Where(l => l.Ledger is null).Select(l => (l.Account, l.Amount.Amount, l.Party)));

    /// <summary>The settlement's exchange entry (Y50): control +R for the party, the gain or loss account −R.</summary>
    private static string ExchangeSignature(SettlementApplied s, int sign) =>
        Signature([(s.Account, sign * s.RealizedGainLoss, s.Party), (s.GainLossAccount!, -sign * s.RealizedGainLoss, null)]);

    /// <summary>
    /// The reversal command's entries split by the model: payments' reversed exchange entry, and the other modules' entries
    /// (the memo's own reversing entry, and on the sales side the orders entry that gives SH-1 its take back, OR126).
    /// </summary>
    private static (PostedEntry Exchange, PostedEntry[] Others) Split(Given given)
    {
        var entries = given.Kernel.Journal.Where(e => e.CommandId == given.ReversalCommand).ToArray();
        var expected = ExchangeSignature(given.OnPosting, -1);
        var exchange = Assert.Single(entries, e => LinesOf(e.Entry) == expected);
        var others = entries.Where(e => !ReferenceEquals(e, exchange)).ToArray();
        Assert.True(others.Length >= 1, "The reversal posts the memo's own reversing entry besides the reversed exchange entry.");
        return (exchange, others);
    }

    private static ExplainedEntry Explain(InMemoryKernel kernel, PostedEntry entry)
    {
        var explanation = kernel.Explainer().ExplainAsync(TestContexts.Default, new ExplainRequest(new EntryTarget(entry.Sequence)), CancellationToken.None).GetAwaiter().GetResult();
        Assert.NotNull(explanation);
        return Assert.Single(explanation.Entries);
    }

    private static ExplainFact[][] ExplainDirectly(InMemoryKernel kernel, PostedEntry entry)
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

    private static PostedEntry WithoutKind(PostedEntry entry) =>
        entry with { Entry = new JournalEntry(entry.Entry.PostingDate, entry.Entry.Lines, entry.Entry.DocumentNo, entry.Entry.Description, entry.Entry.Closing, kind: null) };

    private static bool FromPayments(ExplainFact fact) =>
        fact.Source is { } source && source.Category.StartsWith("payments.", StringComparison.Ordinal);

    private static void AssertReversalOfSettlementOnly(ExplainFact[] facts, Guid settlement, string where)
    {
        var reversal = Assert.Single(facts, f => f.Code == PostingLineFacts.ReversalOf);
        Assert.Equal(settlement.ToString("D"), reversal.Value);
        Assert.True(FromPayments(reversal), $"{where}: reversal.of is sourced to {reversal.Source}, not the settlement.");
        Assert.DoesNotContain(facts, f => f.Code.StartsWith("payment.", StringComparison.Ordinal) || f.Code.StartsWith("settlement.", StringComparison.Ordinal));
    }

    private static void AssertNoPaymentsFacts(ExplainFact[] facts, string where)
    {
        Assert.False(facts.Any(f => f.Code == PostingLineFacts.ReversalOf), $"{where}: gets reversal.of {string.Join(", ", facts.Where(f => f.Code == PostingLineFacts.ReversalOf).Select(f => f.Value))}.");
        Assert.False(facts.Any(FromPayments), $"{where}: gets payments facts {string.Join(", ", facts.Where(FromPayments).Select(f => f.Code))}.");
        Assert.DoesNotContain(facts, f => f.Code.StartsWith("payment.", StringComparison.Ordinal) || f.Code.StartsWith("settlement.", StringComparison.Ordinal));
    }

    // ---- Y84 -------------------------------------------------------------------------------------------------------

    [Theory]
    [MemberData(nameof(Sides))]
    public void Y84_the_given_reverses_an_on_posting_settlement_that_realised_an_exchange_difference(string side)
    {
        // [SCENARIO] Y84 given: the credit memo's on-posting settlement realised a difference, and the reversal unapplies it.
        var given = Side(side);

        Assert.NotEqual(0m, given.OnPosting.RealizedGainLoss);
        Assert.NotNull(given.OnPosting.GainLossAccount);
        var unapplied = Assert.Single(given.Reversal.Events.Select(e => e.Event).OfType<SettlementUnapplied>());
        Assert.Equal(given.OnPosting.SettlementId, unapplied.SettlementId);
        Split(given);
    }

    [Theory]
    [MemberData(nameof(Sides))]
    public void Y84_the_on_posting_exchange_entry_of_the_credit_memo_is_an_exchange_difference_and_the_memos_entry_has_no_kind(string side)
    {
        // [SCENARIO] Y84 / Y73: in the memo's command, payments' exchange entry carries its kind; the memo's entry none.
        var given = Side(side);
        var entries = given.Kernel.Journal.Where(e => e.CommandId == given.MemoCommand).ToArray();
        var expected = ExchangeSignature(given.OnPosting, 1);
        var exchange = Assert.Single(entries, e => LinesOf(e.Entry) == expected);

        Assert.Equal(ExchangeKind, exchange.Entry.Kind);
        Assert.All(entries.Where(e => !ReferenceEquals(e, exchange)), e => Assert.Null(e.Entry.Kind));
    }

    [Theory]
    [MemberData(nameof(Sides))]
    public void Y84_the_reversed_exchange_entry_has_kind_exchange_difference_and_every_line_gets_reversal_of_the_settlement(string side)
    {
        // [SCENARIO] Y84: "The reversed exchange entry has kind payments.exchange-difference, and each line gets reversal.of =
        // the on-posting settlement's id (E12)."
        var given = Side(side);
        var (exchange, _) = Split(given);

        Assert.Equal(ExchangeKind, exchange.Entry.Kind);
        var explained = Explain(given.Kernel, exchange);
        Assert.Equal(ExchangeKind, explained.Kind);
        Assert.Equal(exchange.Entry.Lines.Count, explained.Lines.Count);
        Assert.All(explained.Lines, line => AssertReversalOfSettlementOnly([.. line.Facts], given.OnPosting.SettlementId, $"{side} reversed exchange line {line.Index}"));

        // The result of the command carries the kind too.
        Assert.Contains(given.Reversal.JournalEntries, e => e.Kind == ExchangeKind && LinesOf(e) == LinesOf(exchange.Entry));
    }

    [Theory]
    [MemberData(nameof(Sides))]
    public void Y84_the_memos_own_reversing_entry_has_no_kind_and_gets_no_reversal_of(string side)
    {
        // [SCENARIO] Y84: "The memo's own reversing entry has no kind and gets no reversal.of: only its own module's facts.
        // Before this change both entries got reversal.of." The same holds for every other entry of the reversal command.
        var given = Side(side);
        var (_, others) = Split(given);

        Assert.All(others, memo =>
        {
            Assert.Null(memo.Entry.Kind);
            var explained = Explain(given.Kernel, memo);
            Assert.Null(explained.Kind);
            Assert.All(explained.Lines, line => AssertNoPaymentsFacts([.. line.Facts], $"{side} reversing entry {memo.Entry.DocumentNo} line {line.Index} ({line.Line.Account})"));
        });
    }

    // ---- Y75: the same entries without a kind, as committed before this change -------------------------------------

    [Theory]
    [MemberData(nameof(Sides))]
    public void Y75_without_a_kind_the_reversed_exchange_entry_still_gets_reversal_of_through_the_reversed_exchange_shape(string side)
    {
        // [SCENARIO] Y75: "In Y84, the reversed exchange entry gets reversal.of through the reversed exchange shape from the
        // events" (decision 5: a SettlementUnapplied outside settlement.unapply).
        var given = Side(side);
        var (exchange, _) = Split(given);

        var facts = ExplainDirectly(given.Kernel, WithoutKind(exchange));

        Assert.Equal(exchange.Entry.Lines.Count, facts.Length);
        for (var i = 0; i < facts.Length; i++)
        {
            AssertReversalOfSettlementOnly(facts[i], given.OnPosting.SettlementId, $"{side} reversed exchange line {i} without kind");
        }
    }

    [Theory]
    [MemberData(nameof(Sides))]
    public void Y75_without_a_kind_the_memos_own_reversing_entry_gets_no_reversal_of(string side)
    {
        // [SCENARIO] Y75: "The credit memo's own reversing entry gets none (its lines are not that shape)."
        var given = Side(side);
        var (_, others) = Split(given);

        foreach (var memo in others)
        {
            var facts = ExplainDirectly(given.Kernel, WithoutKind(memo));

            Assert.Equal(memo.Entry.Lines.Count, facts.Length);
            for (var i = 0; i < facts.Length; i++)
            {
                AssertNoPaymentsFacts(facts[i], $"{side} reversing entry {memo.Entry.DocumentNo} line {i} ({memo.Entry.Lines[i].Account}) without kind");
            }
        }
    }
}
