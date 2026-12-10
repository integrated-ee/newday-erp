using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Sales;
using static NewDay.Modules.Payments.Tests.PaymentsTestData;

namespace NewDay.Modules.Payments.Tests;

/// <summary>
/// The CLAUDE.md and #67 invariants for payments over random sequences of invoices, credit memos, purchase invoices,
/// payments received and made (EUR and USD at three rates), applications, unapplications and reversals (CsCheck, in
/// memory). <see cref="KernelProperties.Check"/> also proves for every sequence that simulate equals execute, a
/// refused plan changes nothing, every entry balances, every entry is audited and replay rebuilds identical state.
/// On top:
/// <list type="bullet">
/// <item>settlements reconcile open items to the control accounts: per party and account, the items' open base
/// amounts equal the ledger balance, and their open USD amounts equal the ledger's USD amounts (#67 done-when);</item>
/// <item>every item's open amount is its original minus the settlements that hold, never past zero;</item>
/// <item>every settlement nets to zero in its currency and its difference is what the gain and loss accounts show;</item>
/// <item>unapplying every settlement gives every item back exactly its original amounts and the exchange accounts zero;</item>
/// <item>every sales invoice carries its valid 7-3-1 reference; payment numbers have no gaps.</item>
/// </list>
/// </summary>
public sealed class PaymentsPropertyTests
{
    private static readonly Guid[] Customers = [CustomerC, CustomerD];
    private static readonly string?[] Currencies = [null, Usd];
    private static readonly string[] Invoices = ["SI-1", "SI-2", "SI-3", "SI-4", "SI-5", "SI-6"];
    private static readonly string[] Bills = ["PI-1", "PI-2", "PI-3"]; // purchase invoices, through PurchasesGiven (#66)
    private static readonly string[] Received = ["PR-1", "PR-2", "PR-3", "PR-4", "PR-5", "PR-6"];
    private static readonly string[] Made = ["PM-1", "PM-2", "PM-3"];
    private static readonly string[] CreditMemos = ["SC-1", "SC-2", "SC-3"];

    // Settlement-making commands draw their ids from a small pool, so unapply can name settlements that exist.
    // A reused id with another payload is refused by the kernel (kernel.command-id-reused), which the harness
    // checks changes nothing.
    private static readonly Guid[] SettlementIds = [.. Enumerable.Range(1, 12).Select(i => new Guid($"5e771e00-0000-4000-8000-{i:D12}"))];

    private static Gen<DateOnly> Day(int from, int to) => Gen.Int[from, to].Select(d => new DateOnly(2026, 11, d));

    private static readonly Gen<decimal> Cents = Gen.Int[1, 60_000].Select(c => c / 100m);

    private static readonly Gen<decimal?> MaybeAmount = Gen.OneOf(Gen.Int[0, 0].Select(_ => (decimal?)null), Gen.Int[1, 30_000].Select(c => (decimal?)(c / 100m)));

    private static Gen<PaymentApplication[]> Applications(string[] items, int min) =>
        Gen.Select(Gen.OneOf(items), MaybeAmount, (no, amount) => new PaymentApplication(no, amount)).Array[min, 2];

    private static readonly Gen<Command> InvoiceGen =
        Gen.Select(Gen.Guid, Gen.OneOf(Customers), Day(1, 15), Gen.Int[1, 50_000], Gen.OneOf(Currencies), (id, customer, day, cents, currency) =>
            (Command)new PostSalesInvoice(id, customer, day, [Line(1m, cents / 100m)], Currency: currency));

    private static readonly Gen<Command> CreditMemoGen =
        Gen.Select(Gen.OneOf(SettlementIds), Gen.OneOf(Invoices), Day(10, 30), (id, invoice, day) => (Command)new PostSalesCreditMemo(id, invoice, day));

    private static readonly Gen<Command> BillGen =
        Gen.Select(Gen.Guid, Gen.OneOf(Bills), Day(1, 15), Cents, Gen.OneOf(Currencies), (id, no, day, amount, currency) =>
            PurchasesGiven.Invoice(no, VendorV, amount, day, currency, commandId: id));

    private static readonly Gen<Command> ReceiveGen =
        Gen.Select(Gen.OneOf(SettlementIds), Gen.OneOf(Customers), Day(1, 30), Cents, Gen.OneOf(Currencies), Applications(Invoices, 0), (id, customer, day, amount, currency, apps) =>
            (Command)new RecordReceivedPayment(id, customer, day, Bank, amount, currency, null, apps.Length == 0 ? null : apps));

    private static readonly Gen<Command> PayGen =
        Gen.Select(Gen.OneOf(SettlementIds), Day(1, 30), Cents, Gen.OneOf(Currencies), Applications(Bills, 0), (id, day, amount, currency, apps) =>
            (Command)new RecordMadePayment(id, VendorV, day, Bank, amount, currency, null, apps.Length == 0 ? null : apps));

    private static readonly Gen<Command> ApplyGen =
        Gen.Select(Gen.OneOf(SettlementIds), Gen.OneOf([.. Received, .. Made]), Day(1, 30), Applications([.. Invoices, .. Bills], 1), (id, payment, day, apps) =>
            (Command)new ApplyPayment(id, payment, day, apps));

    private static readonly Gen<Command> ApplyCreditMemoGen =
        Gen.Select(Gen.OneOf(SettlementIds), Gen.OneOf(CreditMemos), Day(10, 30), Applications(Invoices, 1), (id, memo, day, apps) =>
            (Command)new ApplyCreditMemo(id, memo, day, apps));

    private static readonly Gen<Command> UnapplyGen =
        Gen.Select(Gen.Guid, Gen.OneOf(SettlementIds), Day(1, 30), (id, settlement, day) => (Command)new UnapplySettlement(id, settlement, day));

    private static readonly Gen<Command> ReverseGen =
        Gen.Select(Gen.Guid, Gen.OneOf([.. Received, .. Made]), Day(1, 30), (id, payment, day) => (Command)new ReversePayment(id, payment, day));

    internal static readonly Gen<Command> Commands = Gen.OneOf(
        InvoiceGen, InvoiceGen, InvoiceGen, BillGen, CreditMemoGen,
        ReceiveGen, ReceiveGen, ReceiveGen, PayGen, ApplyGen, ApplyGen, ApplyCreditMemoGen, UnapplyGen, UnapplyGen, ReverseGen);

    /// <summary>Company EE with the pack, customers C and D, vendor V, USD at 0.92 from 1 Nov, 0.9137 from 15 Nov and 0.95 from 25 Nov.</summary>
    internal static InMemoryKernel NewPaymentsKernel() => NewKernel(
        NewCustomer(),
        NewCustomer(CustomerD, CustomerDName),
        NewVendor(),
        CreateUsd(),
        UsdRate(Nov1, 0.92m),
        UsdRate(new DateOnly(2026, 11, 15), 0.9137m),
        UsdRate(new DateOnly(2026, 11, 25), 0.95m));

    [Fact]
    public void Random_payments_and_settlements_keep_open_items_reconciled_to_the_ledger() =>
        KernelProperties.Check(NewPaymentsKernel, Commands, Invariants, iterations: 60, maxLength: 15);

    [Fact]
    public void Unapplying_every_settlement_gives_every_item_back_exactly_its_original_amounts() =>
        KernelProperties.Check(NewPaymentsKernel, Commands, UnapplyEverything, iterations: 40, maxLength: 15);

    [Fact]
    public void Retrying_every_committed_command_with_its_id_changes_nothing() =>
        // Idempotent retries (K2): a bank import run twice, a person clicking twice, an agent retrying after a timeout.
        // Each retry is reported as a duplicate; no event, entry, number or state changes.
        KernelProperties.Sequences(Commands, maxLength: 15, maxPlanSize: 1).Sample(
            plans =>
            {
                var kernel = NewPaymentsKernel();
                var committed = new List<Command>();
                foreach (var command in plans.SelectMany(p => p).DistinctBy(c => c.CommandId))
                {
                    var result = kernel.Execute(TestContexts.Default, CommandPlan.Of(command));
                    if (result.Committed && result.Succeeded && !result.Duplicate)
                    {
                        committed.Add(command);
                    }
                }

                var before = Snapshot(kernel);
                foreach (var command in committed)
                {
                    var again = kernel.Execute(TestContexts.Default, CommandPlan.Of(command));
                    Assert.True(again.Duplicate, $"{ContractNameAttribute.Of(command.GetType())} {command.CommandId} was not recognised as a retry.");
                }

                Assert.Equal(before, Snapshot(kernel));
            },
            iter: 30,
            threads: 1);

    private static string Snapshot(InMemoryKernel kernel) =>
        string.Join(
            '\n',
            [
                $"log {kernel.Log.Count}, journal {kernel.Journal.Count}, audit {kernel.Audit.Count}",
                Json(kernel.NumberSeries()),
                .. kernel.Streams().OrderBy(s => s.Key.ToString(), StringComparer.Ordinal).Select(s => $"{s.Key} v{s.Value.Version} {Json(s.Value.State)}"),
            ]);

    private static void Invariants(InMemoryKernel kernel)
    {
        var items = States<OpenItemState>(kernel, PaymentStreams.OpenItemCategory);
        var settlements = States<SettlementState>(kernel, PaymentStreams.SettlementCategory);

        // Settlements reconcile open items to the control accounts, per party, in the base currency and in USD.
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
            Assert.Equal(item.Item.AmountAccounting - holding.Sum(s => s.AmountAccounting), item.RemainingAccounting);
            Assert.True(item.Remaining == 0 || Math.Sign(item.Remaining) == Math.Sign(item.Item.Amount), $"{item.Item.DocumentNo} is open past zero: {item.Remaining}");
            Assert.True(Math.Abs(item.Remaining) <= Math.Abs(item.Item.Amount));
            if (item.Remaining == 0)
            {
                Assert.Equal(0m, item.RemainingAccounting);
            }
        }

        foreach (var settlement in settlements.Select(s => s.Settlement))
        {
            Assert.Equal(0m, settlement.Lines.Sum(l => l.Amount));
            Assert.Equal(-settlement.Lines.Sum(l => l.AmountAccounting), settlement.RealizedGainLoss);
            Assert.Equal(settlement.RealizedGainLoss == 0, settlement.GainLossAccount is null);
            foreach (var line in settlement.Lines)
            {
                var item = items.Single(i => i.Item.DocumentNo == line.DocumentNo);
                Assert.Equal((settlement.Party, settlement.Account, settlement.Currency), (item.Item.Party, item.Item.Account, item.Item.Currency));
                Assert.Contains(item.Settlements, s => s.SettlementId == settlement.SettlementId && s.Amount == line.Amount && s.AmountAccounting == line.AmountAccounting);
            }
        }

        // The exchange accounts show exactly the differences of the settlements that hold.
        var realized = settlements.Where(s => s.UnappliedOn is null).Sum(s => s.Settlement.RealizedGainLoss);
        Assert.Equal(-realized, ExchangeBalance(kernel));

        // References and numbers.
        foreach (var invoice in items.Where(i => i.Item.Kind == OpenItemKinds.SalesInvoice))
        {
            Assert.Equal(EstonianReferenceNumber.Scheme.Create(invoice.Item.DocumentNo), invoice.Item.PaymentReference);
            Assert.True(EstonianReferenceNumber.Scheme.IsValid(invoice.Item.PaymentReference!));
        }

        var payments = States<PaymentState>(kernel, PaymentStreams.PaymentCategory).Select(p => p.Payment).ToArray();
        AssertGapless(payments.Where(p => p.Direction == PaymentDirection.Received).Select(p => p.No), "PR-");
        AssertGapless(payments.Where(p => p.Direction == PaymentDirection.Made).Select(p => p.No), "PM-");
        Assert.Equal(payments.Length, items.Count(i => i.Item.Role == OpenItemRole.Payment));
    }

    private static void UnapplyEverything(InMemoryKernel kernel)
    {
        foreach (var settlement in States<SettlementState>(kernel, PaymentStreams.SettlementCategory).Where(s => s.UnappliedOn is null))
        {
            _ = Run(kernel, new UnapplySettlement(Guid.NewGuid(), settlement.Settlement.SettlementId, Nov30));
        }

        foreach (var item in States<OpenItemState>(kernel, PaymentStreams.OpenItemCategory).Where(i => i.ReversedOn is null))
        {
            Assert.Equal((item.Item.Amount, item.Item.AmountAccounting), (item.Remaining, item.RemainingAccounting));
        }

        Assert.Equal(0m, ExchangeBalance(kernel));
        LedgerAssert.Balanced(kernel);
        ReplayAssert.RebuildsIdenticalState(kernel);
    }

    private static decimal ExchangeBalance(InMemoryKernel kernel) =>
        kernel.Journal.SelectMany(e => e.Entry.Lines).Where(l => l.Account is Gains or Losses).Sum(l => l.Amount.Amount);

    private static void AssertGapless(IEnumerable<string> numbers, string prefix)
    {
        var sorted = numbers.Select(n => int.Parse(n[prefix.Length..], System.Globalization.CultureInfo.InvariantCulture)).Order().ToArray();
        Assert.Equal(Enumerable.Range(1, sorted.Length).ToArray(), sorted);
    }

    private static TState[] States<TState>(InMemoryKernel kernel, string category)
        where TState : class =>
        [.. kernel.Streams().Where(s => s.Key.Category == category).Select(s => Assert.IsType<TState>(s.Value.State))];
}
