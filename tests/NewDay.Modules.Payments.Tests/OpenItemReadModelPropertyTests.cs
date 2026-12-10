using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Sales;
using static NewDay.Modules.Payments.Tests.PaymentsTestData;

namespace NewDay.Modules.Payments.Tests;

/// <summary>
/// docs/specs/paged-read-models.md L38 (#251) over the payments property generator (invoices, credit memos, purchase
/// invoices, payments received and made in EUR and USD, applications, unapplications and reversals): the open items
/// read model is exactly the items with something open, each once, in due-date and number order, with their remaining
/// amounts; closed and reversed items are exactly the rest; per party and control account the listed items' open base
/// amounts are the ledger balance; and the replayed kernel lists the same. <see cref="KernelProperties.Check"/> adds
/// simulate = execute, refusals change nothing and replay = state for every sequence.
/// </summary>
public sealed class OpenItemReadModelPropertyTests
{
    private static readonly (Guid Id, PartyRef Party)[] Parties = [(CustomerC, C), (CustomerD, SalesStreams.Party(CustomerD)), (VendorV, V)];

    [Fact]
    public void L38_the_open_items_read_model_is_the_open_items_in_order_and_reconciles_to_the_ledger() =>
        KernelProperties.Check(PaymentsPropertyTests.NewPaymentsKernel, PaymentsPropertyTests.Commands, Invariants, iterations: 50, maxLength: 15);

    private static void Invariants(InMemoryKernel kernel)
    {
        var items = kernel.Streams()
            .Where(s => s.Key.Category == PaymentStreams.OpenItemCategory)
            .Select(s => Assert.IsType<OpenItemState>(s.Value.State))
            .ToArray();
        var limit = 1 + (items.Length % 4);

        static (string, decimal)[] Expect(IEnumerable<OpenItemState> states) =>
            [.. OpenItemReads.InListOrder(states).Select(i => (i.Item.DocumentNo, i.Remaining))];

        static (string, decimal)[] Got(IEnumerable<OpenItemListRow> rows) => [.. rows.Select(r => (r.Number, r.Remaining))];

        // Company-wide, then per party: open items only, in order, each once.
        Assert.Equal(Expect(items.Where(i => i.IsOpen)), Got(OpenItemReads.All(kernel, OpenItemReads.Filters(), limit)));
        foreach (var (id, party) in Parties)
        {
            var open = OpenItemReads.All(kernel, OpenItemReads.Filters(id), limit);
            Assert.Equal(Expect(items.Where(i => i.IsOpen && i.Item.Party == party)), Got(open));
            Assert.All(open, r => Assert.Equal(OpenItemStatus.Open, r.Status));

            Assert.Equal(
                Expect(items.Where(i => !i.IsOpen && i.ReversedOn is null && i.Item.Party == party)),
                Got(OpenItemReads.All(kernel, OpenItemReads.Filters(id, OpenItemStatus.Closed), limit)));
            Assert.Equal(
                Expect(items.Where(i => i.ReversedOn is not null && i.Item.Party == party)),
                Got(OpenItemReads.All(kernel, OpenItemReads.Filters(id, OpenItemStatus.Reversed), limit)));

            // What the customer's Open items list shows adds up to the party's ledger balance on each control account.
            var listed = open.Select(r => r.Number).ToHashSet(StringComparer.Ordinal);
            foreach (var account in new[] { Receivables, Payables })
            {
                Assert.Equal(
                    Balance(kernel, account, party),
                    items.Where(i => listed.Contains(i.Item.DocumentNo) && i.Item.Account == account).Sum(i => i.RemainingAccounting));
            }
        }

        // Replay = state: the rebuilt kernel lists exactly the same rows.
        var replayed = kernel.Replay();
        Assert.Equal(Json(OpenItemReads.All(kernel, OpenItemReads.Filters(), limit)), Json(OpenItemReads.All(replayed, OpenItemReads.Filters(), limit)));
        Assert.Equal(
            Json(OpenItemReads.All(kernel, OpenItemReads.Filters(CustomerC, OpenItemStatus.Closed), limit)),
            Json(OpenItemReads.All(replayed, OpenItemReads.Filters(CustomerC, OpenItemStatus.Closed), limit)));
    }
}
