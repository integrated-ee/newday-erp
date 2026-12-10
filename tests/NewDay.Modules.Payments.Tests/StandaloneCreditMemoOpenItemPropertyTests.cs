using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;
using static NewDay.Modules.Payments.Tests.PaymentsTestData;

namespace NewDay.Modules.Payments.Tests;

/// <summary>
/// docs/specs/standalone-credit-memos.md invariant "payables and receivables equal the open items" (#405), over random
/// sequences of sales and purchase invoices, standalone sales and purchase credit memos (EUR and USD at three rates),
/// payments received and made, applications of credit memos and payments, unapplications, payment reversals and credit
/// memo reversals, after a fixed set of opening documents that the generator applies credit memos to
/// (party, currency and date matching, so applications succeed often). <see cref="KernelProperties.CheckSequences"/> also proves simulate = execute, refusals change nothing, every
/// entry balances and is audited, and replay rebuilds identical state. On top: per party and control account the open
/// base amounts of the items equal the ledger balance and their open USD amounts the ledger's USD source amounts; an
/// item is never open past zero; a reversed credit memo item is closed at zero; and the open items read model lists
/// exactly the open items.
/// </summary>
public sealed class StandaloneCreditMemoOpenItemPropertyTests
{
    private static readonly Guid[] Customers = [CustomerC, CustomerD];
    private static readonly string?[] Currencies = [null, Usd];
    private static readonly string[] Invoices = ["SI-1", "SI-2", "SI-3", "SI-4"];
    private static readonly string[] Bills = ["PI-1", "PI-2", "PI-3"];
    private static readonly string[] SalesMemos = ["SC-1", "SC-2", "SC-3"];
    private static readonly string[] PurchaseMemos = ["PC-1", "PC-2", "PC-3"];
    private static readonly string[] Payments = ["PR-1", "PR-2", "PM-1", "PM-2"];
    private static readonly string[] VendorNumbers = ["CN-1", "CN-2", "CN-3", "CN-4"];
    private static readonly Guid[] SettlementIds = [.. Enumerable.Range(1, 10).Select(i => new Guid($"5c0e1e00-0000-4000-8000-{i:D12}"))];

    private static Gen<DateOnly> Day(int from, int to) => Gen.Int[from, to].Select(d => new DateOnly(2026, 11, d));

    private static readonly Gen<decimal> Cents = Gen.Int[1, 60_000].Select(c => c / 100m);

    private static readonly Gen<decimal?> MaybeAmount = Gen.OneOf(Gen.Int[0, 0].Select(_ => (decimal?)null), Gen.Int[1, 30_000].Select(c => (decimal?)(c / 100m)));

    private static Gen<PaymentApplication[]> Applications(string[] items, int min) =>
        Gen.Select(Gen.OneOf(items), MaybeAmount, (no, amount) => new PaymentApplication(no, amount)).Array[min, 2];

    private static readonly Gen<Command> InvoiceGen =
        Gen.Select(Gen.Guid, Gen.OneOf(Customers), Day(1, 15), Cents, Gen.OneOf(Currencies), (id, customer, day, amount, currency) =>
            (Command)new PostSalesInvoice(id, customer, day, [Line(1m, amount)], Currency: currency));

    private static readonly Gen<Command> BillGen =
        Gen.Select(Gen.Guid, Gen.OneOf(Bills), Day(1, 15), Cents, Gen.OneOf(Currencies), (id, no, day, amount, currency) =>
            PurchasesGiven.Invoice(no, VendorV, amount, day, currency, commandId: id));

    private static readonly Gen<Command> PurchaseMemoGen =
        Gen.Select(Gen.Guid, Gen.OneOf(VendorNumbers), Day(1, 25), Cents, Gen.OneOf(Currencies), (id, number, day, amount, currency) =>
            (Command)new PostStandalonePurchaseCreditMemo(id, VendorV, number, day, day, [new PurchaseLine("Returned", 1m, amount, EstonianAccounts.Purchases, EstonianTaxCategories.Exempt)], "OLD-1", null, currency));

    private static readonly Gen<Command> SalesMemoGen =
        Gen.Select(Gen.Guid, Gen.OneOf(Customers), Day(1, 25), Cents, Gen.OneOf(Currencies), (id, customer, day, amount, currency) =>
            (Command)new PostStandaloneSalesCreditMemo(id, customer, day, "2025-0142", [Line(1m, amount)], Currency: currency));

    private static readonly Gen<Command> ApplyMemoGen =
        Gen.Select(Gen.OneOf(SettlementIds), Gen.OneOf([.. SalesMemos, .. PurchaseMemos]), Day(5, 30), Applications([.. Invoices, .. Bills], 1), (id, memo, day, apps) =>
            (Command)new ApplyCreditMemo(id, memo, day, apps));

    private static readonly Gen<Command> ReceiveGen =
        Gen.Select(Gen.OneOf(SettlementIds), Gen.OneOf(Customers), Day(1, 30), Cents, Gen.OneOf(Currencies), Applications([.. Invoices, .. SalesMemos], 0), (id, customer, day, amount, currency, apps) =>
            (Command)new RecordReceivedPayment(id, customer, day, Bank, amount, currency, null, apps.Length == 0 ? null : apps));

    private static readonly Gen<Command> PayGen =
        Gen.Select(Gen.OneOf(SettlementIds), Day(1, 30), Cents, Gen.OneOf(Currencies), Applications([.. Bills, .. PurchaseMemos], 0), (id, day, amount, currency, apps) =>
            (Command)new RecordMadePayment(id, VendorV, day, Bank, amount, currency, null, apps.Length == 0 ? null : apps));

    private static readonly Gen<Command> UnapplyGen =
        Gen.Select(Gen.Guid, Gen.OneOf(SettlementIds), Day(5, 30), (id, settlement, day) => (Command)new UnapplySettlement(id, settlement, day));

    private static readonly Gen<Command> ReverseMemoGen =
        Gen.Select(Gen.Guid, Gen.Bool, Gen.Int[1, 3], Day(5, 30), (id, sales, no, day) => sales
            ? (Command)new ReverseSalesCreditMemo(id, FormattableString.Invariant($"SC-{no}"), day)
            : new ReversePurchaseCreditMemo(id, FormattableString.Invariant($"PC-{no}"), day));

    private static readonly Gen<Command> ReversePaymentGen =
        Gen.Select(Gen.Guid, Gen.OneOf(Payments), Day(5, 30), (id, payment, day) => (Command)new ReversePayment(id, payment, day));

    // Applications that can succeed: a credit memo of the opening documents (see Opening) to an open invoice of the
    // same party and currency, dated on or after both. Random applications alone nearly always name another party's
    // document, another currency or a date before the item, so the settled path would hardly be exercised.
    private static readonly (string Memo, string Target)[] Matching =
        [("SC-1", "SI-1"), ("SC-2", "SI-2"), ("SC-3", "SI-3"), ("PC-1", "PI-1"), ("PC-2", "PI-2")];

    private static readonly Gen<Command> MatchedApplyGen =
        Gen.Select(Gen.OneOf(SettlementIds), Gen.OneOf(Matching), Day(8, 30), MaybeAmount, (id, pair, day, amount) =>
            (Command)new ApplyCreditMemo(id, pair.Memo, day, [new PaymentApplication(pair.Target, amount)]));

    private static readonly Gen<Command> Commands = Gen.Frequency(
        (3, InvoiceGen), (2, BillGen), (3, PurchaseMemoGen), (3, SalesMemoGen), (2, ApplyMemoGen), (4, MatchedApplyGen),
        (2, ReceiveGen), (2, PayGen), (2, UnapplyGen), (2, ReverseMemoGen), (1, ReversePaymentGen));

    private static readonly DateOnly Day2 = new(2026, 11, 2);
    private static readonly DateOnly Day3 = new(2026, 11, 3);
    private static readonly DateOnly Day4 = new(2026, 11, 4);
    private static readonly DateOnly Day5 = new(2026, 11, 5);
    private static readonly DateOnly Day6 = new(2026, 11, 6);
    private static readonly DateOnly Day7 = new(2026, 11, 7);

    /// <summary>
    /// The opening documents of every sequence, one plan each, in date order on a fresh kernel so their numbers are
    /// known: SI-1 (C, EUR), SI-2 (C, USD), SI-3 (D, EUR), PI-1 (V, EUR), PI-2 (V, USD), then standalone credit memos
    /// SC-1 (C, EUR), SC-2 (C, USD), SC-3 (D, EUR), PC-1 (V, EUR), PC-2 (V, USD). Amounts are random.
    /// </summary>
    private static readonly Gen<Command[][]> Opening =
        Gen.Select(Cents.Array[10, 10], Gen.Guid.Array[10, 10], (amount, id) => new Command[][]
        {
            [new PostSalesInvoice(id[0], CustomerC, Day2, [Line(1m, amount[0])])],
            [new PostSalesInvoice(id[1], CustomerC, Day2, [Line(1m, amount[1])], Currency: Usd)],
            [new PostSalesInvoice(id[2], CustomerD, Day3, [Line(1m, amount[2])])],
            [PurchasesGiven.Invoice("PI-OPEN-1", VendorV, amount[3], Day3, null, commandId: id[3])],
            [PurchasesGiven.Invoice("PI-OPEN-2", VendorV, amount[4], Day4, Usd, commandId: id[4])],
            [new PostStandaloneSalesCreditMemo(id[5], CustomerC, Day5, "2025-0142", [Line(1m, amount[5])])],
            [new PostStandaloneSalesCreditMemo(id[6], CustomerC, Day5, "2025-0143", [Line(1m, amount[6])], Currency: Usd)],
            [new PostStandaloneSalesCreditMemo(id[7], CustomerD, Day6, "2025-0144", [Line(1m, amount[7])])],
            [new PostStandalonePurchaseCreditMemo(id[8], VendorV, "CN-OPEN-1", Day6, Day6, [new PurchaseLine("Returned", 1m, amount[8], EstonianAccounts.Purchases, EstonianTaxCategories.Exempt)], "OLD-1", null, null)],
            [new PostStandalonePurchaseCreditMemo(id[9], VendorV, "CN-OPEN-2", Day7, Day7, [new PurchaseLine("Returned", 1m, amount[9], EstonianAccounts.Purchases, EstonianTaxCategories.Exempt)], "OLD-2", null, Usd)],
        });

    private static readonly Gen<Command[][]> Sequences =
        Gen.Select(Opening, KernelProperties.Sequences(Commands, maxLength: 15), (opening, rest) => (Command[][])[.. opening, .. rest]);

    private static int standaloneItems;
    private static int settledSalesItems;
    private static int settledPurchaseItems;

    [Fact]
    public void Payables_and_receivables_equal_the_open_items_with_standalone_credit_memos()
    {
        standaloneItems = 0;
        settledSalesItems = 0;
        settledPurchaseItems = 0;

        KernelProperties.CheckSequences(PaymentsPropertyTests.NewPaymentsKernel, Sequences, Invariants, iterations: 60);

        // Guards the property: standalone credit memos must have opened items and some must have been applied.
        Assert.True(standaloneItems > 0, "No standalone credit memo opened an item in any sequence.");
        Assert.True(settledSalesItems > 0, "No standalone sales credit memo item was ever applied in any sequence.");
        Assert.True(settledPurchaseItems > 0, "No standalone purchase credit memo item was ever applied in any sequence.");
    }

    private static void Invariants(InMemoryKernel kernel)
    {
        var items = kernel.Streams()
            .Where(s => s.Key.Category == PaymentStreams.OpenItemCategory)
            .Select(s => Assert.IsType<OpenItemState>(s.Value.State))
            .ToArray();
        var memoItems = items.Where(i => i.Item.Kind is OpenItemKinds.PurchaseCreditMemo or OpenItemKinds.SalesCreditMemo).ToArray();
        standaloneItems += memoItems.Length;
        settledSalesItems += memoItems.Count(i => i.Item.Kind == OpenItemKinds.SalesCreditMemo && i.Settlements.Count > 0);
        settledPurchaseItems += memoItems.Count(i => i.Item.Kind == OpenItemKinds.PurchaseCreditMemo && i.Settlements.Count > 0);

        foreach (var party in new[] { C, SalesStreams.Party(CustomerD), V })
        {
            foreach (var account in new[] { Receivables, Payables })
            {
                var mine = items.Where(i => i.Item.Party == party && i.Item.Account == account).ToArray();
                Assert.Equal(Balance(kernel, account, party), mine.Sum(i => i.RemainingAccounting));
                var usdLedger = kernel.Journal.SelectMany(e => e.Entry.Lines)
                    .Where(l => l.Account == account && l.Party == party && l.SourceAmount?.Currency.Code == Usd)
                    .Sum(l => l.SourceAmount!.Value.Amount);
                Assert.Equal(usdLedger, mine.Where(i => i.Item.Currency == Usd).Sum(i => i.Remaining));
            }
        }

        foreach (var item in items)
        {
            var holding = item.Settlements.Where(s => s.UnappliedOn is null).ToArray();
            if (item.ReversedOn is not null)
            {
                Assert.Empty(holding);
                Assert.Equal((0m, 0m), (item.Remaining, item.RemainingAccounting));
                continue;
            }

            Assert.Equal(item.Item.Amount - holding.Sum(s => s.Amount), item.Remaining);
            Assert.True(item.Remaining == 0 || Math.Sign(item.Remaining) == Math.Sign(item.Item.Amount), $"{item.Item.DocumentNo} is open past zero: {item.Remaining}");
            Assert.True(Math.Abs(item.Remaining) <= Math.Abs(item.Item.Amount));
        }

        // A credit memo item has the credit memo's sign: + on payables (the vendor owes it), − on receivables.
        Assert.All(memoItems, i => Assert.Equal(i.Item.Kind == OpenItemKinds.PurchaseCreditMemo ? 1 : -1, Math.Sign(i.Item.Amount)));
        Assert.All(memoItems, i => Assert.Equal(OpenItemRole.CreditMemo, i.Item.Role));

        // The read model lists exactly the open items, each once.
        Assert.Equal(
            items.Where(i => i.IsOpen && i.ReversedOn is null).Select(i => i.Item.DocumentNo).Order(StringComparer.Ordinal).ToArray(),
            OpenItemReads.All(kernel, OpenItemReads.Filters(), 4).Select(r => r.Number).Order(StringComparer.Ordinal).ToArray());
    }
}
