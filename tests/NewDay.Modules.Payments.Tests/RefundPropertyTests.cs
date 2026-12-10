using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;
using static NewDay.Modules.Payments.Tests.PaymentsTestData;
using static NewDay.Modules.Payments.Tests.RefundTestData;

namespace NewDay.Modules.Payments.Tests;

/// <summary>
/// The invariants of spec docs/specs/refunds.md over random sequences of EUR and USD sales and purchase invoices and
/// credit memos, payments received and made, vendor refunds and customer refunds (USD ones with and without a bank
/// amount), applications in both directions, unapplications and reversals (CsCheck, in memory).
/// <see cref="KernelProperties.CheckSequences"/> also proves for every sequence that simulate equals execute, a refused
/// plan changes nothing, every entry balances, every entry is audited and replay rebuilds identical state.
/// Every sequence starts with an unapplied payment made to V (PM-1, EUR) and one received from C (PR-1, EUR), and their USD
/// twins (PM-2, PR-2). Targeted refunds aim at those over-payments in their currency, often in a plan of their own (one
/// refused command refuses its whole plan); other refunds name any item, wrong ones included. Each property checks that
/// refunds of both kinds really were recorded and applied, so it cannot pass on an implementation that refuses them.
/// </summary>
public sealed class RefundPropertyTests
{
    private static readonly Guid[] Customers = [CustomerC, CustomerD];
    private static readonly string?[] Currencies = [null, Usd];
    private static readonly string[] Invoices = ["SI-1", "SI-2", "SI-3"];
    private static readonly string[] SalesCredits = ["SC-1", "SC-2"];
    private static readonly string[] Bills = ["PI-1", "PI-2", "PI-3"];
    private static readonly string[] PurchaseCredits = ["PC-1", "PC-2"];
    private static readonly string[] Received = ["PR-1", "PR-2", "PR-3", "PR-4", "PR-5", "PR-6"];
    private static readonly string[] Made = ["PM-1", "PM-2", "PM-3", "PM-4", "PM-5", "PM-6"];
    private static readonly Guid[] SettlementIds = [.. Enumerable.Range(1, 14).Select(i => new Guid($"4e1f0000-0000-4000-8000-{i:D12}"))];

    private static Gen<DateOnly> Day(int from, int to) => Gen.Int[from, to].Select(d => new DateOnly(2026, 11, d));

    private static readonly Gen<decimal> Net = Gen.OneOf(Gen.Const(100.00m), Gen.Const(350.00m));
    private static readonly Gen<decimal> Total = Gen.OneOf(Gen.Const(124.00m), Gen.Const(300.00m), Gen.Const(434.00m));
    private static readonly Gen<decimal> SmallAmount = Gen.Int[100, 30_000].Select(c => c / 100m);

    /// <summary>A refund of an over-payment of 300.00: often part of it (so two refunds can share it), sometimes more than is open.</summary>
    private static readonly Gen<decimal> TargetAmount = Gen.Int[100, 32_000].Select(c => c / 100m);

    /// <summary>A bank amount for a USD payment or refund: null, or the USD amount at a rate between 0.85 and 1.00.</summary>
    private static Gen<decimal?> BankAmount(decimal amount) =>
        Gen.OneOf(Gen.Const((decimal?)null), Gen.Int[8500, 10000].Select(r => (decimal?)Math.Max(0.01m, Math.Round(amount * r / 10000m, 2, MidpointRounding.AwayFromZero))));

    private static readonly Gen<decimal?> MaybeAmount = Gen.OneOf(Gen.Const((decimal?)null), SmallAmount.Select(a => (decimal?)a));

    private static Gen<PaymentApplication[]> Applications(string[] items, int min) =>
        Gen.Select(Gen.OneOf(items), MaybeAmount, (no, amount) => new PaymentApplication(no, amount)).Array[min, 2];

    private static readonly Gen<Command> InvoiceGen =
        Gen.Select(Gen.Guid, Gen.OneOf(Customers), Day(1, 12), Net, Gen.OneOf(Currencies), (id, customer, day, net, currency) =>
            (Command)new PostSalesInvoice(id, customer, day, [Line(1m, net)], Currency: currency));

    private static readonly Gen<Command> SalesCreditGen =
        Gen.Select(Gen.Guid, Gen.OneOf(Invoices), Day(12, 18), (id, invoice, day) => (Command)new PostSalesCreditMemo(id, invoice, day));

    private static readonly Gen<Command> BillGen =
        Gen.Select(Gen.Guid, Gen.OneOf(Bills), Day(1, 12), Total, Gen.OneOf(Currencies), (id, no, day, amount, currency) =>
            PurchasesGiven.Invoice(no, VendorV, amount, day, currency, commandId: id));

    private static readonly Gen<Command> PurchaseCreditGen =
        Gen.Select(Gen.Guid, Gen.OneOf(Bills), Day(12, 18), (id, invoice, day) => (Command)new PostPurchaseCreditMemo(id, invoice, day));

    private static readonly Gen<Command> ReceiveGen =
        Gen.Select(Gen.OneOf(SettlementIds), Gen.OneOf(Customers), Day(10, 30), Total, Gen.OneOf(Currencies), Applications([.. Invoices], 0))
            .SelectMany(t => (t.Item5 is null ? Gen.Const((decimal?)null) : BankAmount(t.Item4)).Select(bank =>
                (Command)new RecordReceivedPayment(t.Item1, t.Item2, t.Item3, Bank, t.Item4, t.Item5, null, t.Item6.Length == 0 ? null : t.Item6, null, bank)));

    private static readonly Gen<Command> PayGen =
        Gen.Select(Gen.OneOf(SettlementIds), Day(10, 30), Total, Gen.OneOf(Currencies), Applications(Bills, 0))
            .SelectMany(t => (t.Item4 is null ? Gen.Const((decimal?)null) : BankAmount(t.Item3)).Select(bank =>
                (Command)new RecordMadePayment(t.Item1, VendorV, t.Item2, Bank, t.Item3, t.Item4, null, t.Item5.Length == 0 ? null : t.Item5, null, bank)));

    /// <summary>
    /// A refund from V aimed at an over-payment the prefix made (PM-1 in EUR, PM-2 in USD), in that item's currency, part
    /// of it or more than is open (the rest stays a credit on V); a USD refund with or without a bank amount.
    /// </summary>
    private static readonly Gen<Command> TargetedVendorRefundGen =
        Gen.Select(Gen.OneOf(SettlementIds), Day(15, 30), TargetAmount, Gen.OneOf(Gen.Const(("PM-1", (string?)null)), Gen.Const(("PM-2", (string?)Usd))))
            .SelectMany(t => (t.Item4.Item2 is null ? Gen.Const((decimal?)null) : BankAmount(t.Item3)).Select(bank =>
                (Command)new RecordVendorRefund(t.Item1, VendorV, t.Item2, Bank, t.Item3, t.Item4.Item2, null, [new PaymentApplication(t.Item4.Item1)], null, bank)));

    /// <summary>A refund to C aimed at an over-payment the prefix took (PR-1 in EUR, PR-2 in USD), in that item's currency.</summary>
    private static readonly Gen<Command> TargetedCustomerRefundGen =
        Gen.Select(Gen.OneOf(SettlementIds), Day(15, 30), TargetAmount, Gen.OneOf(Gen.Const(("PR-1", (string?)null)), Gen.Const(("PR-2", (string?)Usd))))
            .SelectMany(t => (t.Item4.Item2 is null ? Gen.Const((decimal?)null) : BankAmount(t.Item3)).Select(bank =>
                (Command)new RecordCustomerRefund(t.Item1, CustomerC, t.Item2, Bank, t.Item3, t.Item4.Item2, null, [new PaymentApplication(t.Item4.Item1)], null, bank)));

    /// <summary>A refund from V applying any of V's debit items (payments made, purchase credit memos), or a wrong item now and then, or nothing.</summary>
    private static readonly Gen<Command> VendorRefundGen =
        Gen.Select(Gen.OneOf(SettlementIds), Day(15, 30), SmallAmount, Gen.OneOf(Currencies), Applications([.. Made, .. PurchaseCredits, "PI-1", "PR-1"], 0))
            .SelectMany(t => (t.Item4 is null ? Gen.Const((decimal?)null) : BankAmount(t.Item3)).Select(bank =>
                (Command)new RecordVendorRefund(t.Item1, VendorV, t.Item2, Bank, t.Item3, t.Item4, null, t.Item5.Length == 0 ? null : t.Item5, null, bank)));

    /// <summary>A refund to C or D applying any customer's credit items (payments received, sales credit memos), or a wrong item now and then, or nothing.</summary>
    private static readonly Gen<Command> CustomerRefundGen =
        Gen.Select(Gen.OneOf(SettlementIds), Gen.OneOf(Customers), Day(15, 30), SmallAmount, Gen.OneOf(Currencies), Applications([.. Received, .. SalesCredits, "SI-1", "PM-1"], 0))
            .SelectMany(t => (t.Item5 is null ? Gen.Const((decimal?)null) : BankAmount(t.Item4)).Select(bank =>
                (Command)new RecordCustomerRefund(t.Item1, t.Item2, t.Item3, Bank, t.Item4, t.Item5, null, t.Item6.Length == 0 ? null : t.Item6, null, bank)));

    private static readonly Gen<Command> ApplyGen =
        Gen.Select(Gen.OneOf(SettlementIds), Gen.OneOf([.. Received, .. Made]), Day(15, 30), Applications([.. Invoices, .. Bills, .. SalesCredits, .. PurchaseCredits, .. Received, .. Made], 1), (id, payment, day, apps) =>
            (Command)new ApplyPayment(id, payment, day, apps));

    private static readonly Gen<Command> UnapplyGen =
        Gen.Select(Gen.Guid, Gen.OneOf(SettlementIds), Day(20, 30), (id, settlement, day) => (Command)new UnapplySettlement(id, settlement, day));

    private static readonly Gen<Command> ReverseGen =
        Gen.Select(Gen.Guid, Gen.OneOf([.. Received, .. Made]), Day(20, 30), (id, payment, day) => (Command)new ReversePayment(id, payment, day));

    private static readonly Gen<Command> Commands = Gen.OneOf(
        InvoiceGen, InvoiceGen, BillGen, BillGen, SalesCreditGen, PurchaseCreditGen,
        ReceiveGen, PayGen, VendorRefundGen, CustomerRefundGen, TargetedVendorRefundGen, TargetedCustomerRefundGen,
        ApplyGen, ApplyGen, UnapplyGen, ReverseGen);

    /// <summary>A targeted refund in a plan of its own, so a refused neighbour never takes it down with it.</summary>
    private static readonly Gen<Command[]> TargetedRefundPlan =
        Gen.OneOf(TargetedVendorRefundGen, TargetedCustomerRefundGen).Select(c => new[] { c });

    /// <summary>PM-1 and PR-1 (EUR) and PM-2 and PR-2 (USD with bank amounts), all unapplied: something for refunds to settle.</summary>
    private static Command[][] Prefix() =>
    [
        [new RecordMadePayment(new Guid("4e1f0000-0000-4000-8000-0000000000a1"), VendorV, Nov10, Bank, 300.00m)],
        [new RecordReceivedPayment(new Guid("4e1f0000-0000-4000-8000-0000000000a2"), CustomerC, Nov10, Bank, 300.00m)],
        [new RecordMadePayment(new Guid("4e1f0000-0000-4000-8000-0000000000a3"), VendorV, Nov10, Bank, 300.00m, Usd, BankAmount: 270.00m)],
        [new RecordReceivedPayment(new Guid("4e1f0000-0000-4000-8000-0000000000a4"), CustomerC, Nov10, Bank, 300.00m, Usd, BankAmount: 280.00m)],
    ];

    private static readonly Gen<Command[][]> Sequences =
        Gen.OneOf(Commands.Array[1, 3], TargetedRefundPlan).Array[1, 14].Select(plans => (Command[][])[.. Prefix(), .. plans]);

    /// <summary>Company EE with the pack, C, D, V, W; USD at 0.92, 0.9137 from 15 Nov and 0.95 from 25 Nov.</summary>
    private static InMemoryKernel NewRefundKernel() => RefundKernel(
        CreateUsd(),
        UsdRate(Nov1, 0.92m),
        UsdRate(new DateOnly(2026, 11, 15), 0.9137m),
        UsdRate(Nov25, 0.95m));

    [Fact]
    public void Payables_and_receivables_equal_the_open_items_with_refunds_in_the_mix_at_all_times()
    {
        var seen = new Coverage();
        KernelProperties.CheckSequences(NewRefundKernel, Sequences, kernel => Invariants(kernel, seen), iterations: 80);

        seen.AssertExercised();
    }

    [Fact]
    public void Refunding_then_unapplying_and_reversing_everything_is_a_no_op_on_balances()
    {
        var seen = new Coverage();
        KernelProperties.CheckSequences(NewRefundKernel, Sequences, kernel => UndoEverything(kernel, seen), iterations: 50);

        seen.AssertExercised();
    }

    [Fact]
    public void Retrying_every_committed_refund_with_its_id_changes_nothing()
    {
        var retried = 0;
        Gen.Select(Gen.OneOf(VendorRefundGen, TargetedVendorRefundGen), Gen.OneOf(CustomerRefundGen, TargetedCustomerRefundGen), (v, c) => new[] { v, c }).Array[1, 6].Sample(
            pairs =>
            {
                var kernel = NewRefundKernel();
                foreach (var plan in Prefix())
                {
                    _ = Run(kernel, plan[0]);
                }

                var committed = new List<Command>();
                foreach (var command in pairs.SelectMany(p => p).DistinctBy(c => c.CommandId))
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
                    Assert.True(kernel.Execute(TestContexts.Default, CommandPlan.Of(command)).Duplicate, $"{ContractNameAttribute.Of(command.GetType())} {command.CommandId} was not recognised as a retry.");
                    retried++;
                }

                Assert.Equal(before, Snapshot(kernel));
            },
            iter: 30,
            threads: 1);

        // Not vacuous: refunds (unapplied ones always fit) must have committed and been retried.
        Assert.True(retried >= 10, $"Only {retried} refunds committed; the property retried too few to prove anything.");
    }

    private static PartyRef[] Parties => [C, SalesStreams.Party(CustomerD), V, W];

    private static void Invariants(InMemoryKernel kernel, Coverage seen)
    {
        var items = States<OpenItemState>(kernel, PaymentStreams.OpenItemCategory);
        var settlements = States<SettlementState>(kernel, PaymentStreams.SettlementCategory);
        var payments = States<PaymentState>(kernel, PaymentStreams.PaymentCategory);
        seen.Record(items, settlements);

        // Payables and receivables equal the open items, in the base currency and in USD.
        foreach (var party in Parties)
        {
            foreach (var account in new[] { Receivables, Payables })
            {
                var mine = items.Where(i => i.Item.Party == party && i.Item.Account == account).ToArray();
                Assert.Equal(Balance(kernel, account, party), mine.Sum(i => i.RemainingAccounting));
                Assert.Equal(FxPaymentTestData.UsdBalance(kernel, account, party), mine.Where(i => i.Item.Currency == Usd).Sum(i => i.Remaining));
            }
        }

        // An item's open amount is its original minus the settlements that hold, never past zero.
        foreach (var item in items.Where(i => i.ReversedOn is null))
        {
            var holding = item.Settlements.Where(s => s.UnappliedOn is null).ToArray();
            Assert.Equal(item.Item.Amount - holding.Sum(s => s.Amount), item.Remaining);
            Assert.Equal(item.Item.AmountAccounting - holding.Sum(s => s.AmountAccounting), item.RemainingAccounting);
            Assert.True(item.Remaining == 0 || Math.Sign(item.Remaining) == Math.Sign(item.Item.Amount), $"{item.Item.DocumentNo} is open past zero: {item.Remaining}");
        }

        // A refund is money in from a vendor (a credit on payables) or money out to a customer (a debit on receivables).
        foreach (var item in items.Where(i => i.Item.Kind is VendorRefundKind or CustomerRefundKind))
        {
            var vendor = item.Item.Kind == VendorRefundKind;
            var payment = Assert.Single(payments, p => p.Payment.No == item.Item.DocumentNo).Payment;
            Assert.Equal(vendor ? PaymentDirection.Received : PaymentDirection.Made, payment.Direction);
            Assert.Equal(vendor ? PurchaseStreams.VendorPartyKind : SalesStreams.CustomerPartyKind, item.Item.Party.Kind);
            Assert.Equal(vendor ? Payables : Receivables, item.Item.Account);
            Assert.Equal(OpenItemRole.Payment, item.Item.Role);
            Assert.True(vendor ? item.Item.Amount < 0 : item.Item.Amount > 0, $"{item.Item.DocumentNo} has the wrong sign: {item.Item.Amount}");
        }

        // Every settlement is of one party and nets to zero in its currency; the exchange accounts show what they realised.
        foreach (var settlement in settlements.Select(s => s.Settlement))
        {
            Assert.Equal(0m, settlement.Lines.Sum(l => l.Amount));
            Assert.Equal(-settlement.Lines.Sum(l => l.AmountAccounting), settlement.RealizedGainLoss);
            Assert.All(settlement.Lines, l => Assert.Equal(settlement.Party, items.Single(i => i.Item.DocumentNo == l.DocumentNo).Item.Party));
        }

        var holdingSettlements = settlements.Where(s => s.UnappliedOn is null).Select(s => s.Settlement).ToArray();
        Assert.Equal(-holdingSettlements.Sum(s => s.RealizedGainLoss), FxPaymentTestData.AccountBalance(kernel, Gains) + FxPaymentTestData.AccountBalance(kernel, Losses));

        // The bank G/L follows the money: + for every payment received (vendor refunds included), - for every payment made
        // (customer refunds included).
        Assert.Equal(
            payments.Where(p => p.ReversedOn is null).Sum(p => p.Payment.Direction == PaymentDirection.Received ? p.Payment.AmountAccounting : -p.Payment.AmountAccounting),
            FxPaymentTestData.AccountBalance(kernel, Bank));
    }

    private static void UndoEverything(InMemoryKernel kernel, Coverage seen)
    {
        var originals = States<OpenItemState>(kernel, PaymentStreams.OpenItemCategory)
            .Where(i => i.Item.Role != OpenItemRole.Payment)
            .ToDictionary(i => i.Item.DocumentNo, i => (i.Item.Amount, i.Item.AmountAccounting), StringComparer.Ordinal);
        seen.Record(States<OpenItemState>(kernel, PaymentStreams.OpenItemCategory), States<SettlementState>(kernel, PaymentStreams.SettlementCategory));

        foreach (var settlement in States<SettlementState>(kernel, PaymentStreams.SettlementCategory).Where(s => s.UnappliedOn is null))
        {
            _ = Run(kernel, new UnapplySettlement(Guid.NewGuid(), settlement.Settlement.SettlementId, Nov30));
        }

        foreach (var payment in States<PaymentState>(kernel, PaymentStreams.PaymentCategory).Where(p => p.ReversedOn is null))
        {
            _ = Run(kernel, new ReversePayment(Guid.NewGuid(), payment.Payment.No, Nov30));
        }

        foreach (var item in States<OpenItemState>(kernel, PaymentStreams.OpenItemCategory).Where(i => i.Item.Role != OpenItemRole.Payment))
        {
            Assert.Equal(originals[item.Item.DocumentNo], (item.Remaining, item.RemainingAccounting));
        }

        Assert.Equal(0m, FxPaymentTestData.AccountBalance(kernel, Bank));
        Assert.Equal(0m, FxPaymentTestData.AccountBalance(kernel, Gains) + FxPaymentTestData.AccountBalance(kernel, Losses));
        foreach (var party in Parties)
        {
            foreach (var account in new[] { Receivables, Payables })
            {
                // Only the documents' own booking (invoices and credit memos) is left on the control accounts.
                var documents = States<OpenItemState>(kernel, PaymentStreams.OpenItemCategory)
                    .Where(i => i.Item.Party == party && i.Item.Account == account && i.Item.Role != OpenItemRole.Payment)
                    .Sum(i => i.Item.AmountAccounting);
                Assert.Equal(documents, Balance(kernel, account, party));
            }
        }

        LedgerAssert.Balanced(kernel);
        ReplayAssert.RebuildsIdenticalState(kernel);
    }

    /// <summary>What the sequences reached: a property that never saw a refund applied proves nothing about refunds.</summary>
    private sealed class Coverage
    {
        private const int Floor = 5;

        private readonly HashSet<string> _vendorRefundsApplied = [];
        private readonly HashSet<string> _customerRefundsApplied = [];
        private readonly HashSet<string> _usdRefunds = [];
        private int _runs;

        public void Record(IEnumerable<OpenItemState> items, IEnumerable<SettlementState> settlements)
        {
            _runs++;
            var refunds = items.Where(i => i.Item.Kind is VendorRefundKind or CustomerRefundKind).ToDictionary(i => i.Item.DocumentNo, StringComparer.Ordinal);
            foreach (var settlement in settlements.Select(s => s.Settlement))
            {
                foreach (var line in settlement.Lines.Where(l => refunds.ContainsKey(l.DocumentNo)))
                {
                    var key = $"{_runs}:{line.DocumentNo}";
                    (refunds[line.DocumentNo].Item.Kind == VendorRefundKind ? _vendorRefundsApplied : _customerRefundsApplied).Add(key);
                }
            }

            foreach (var refund in refunds.Values.Where(r => r.Item.Currency == Usd))
            {
                _usdRefunds.Add($"{_runs}:{refund.Item.DocumentNo}");
            }
        }

        public void AssertExercised()
        {
            Assert.True(_vendorRefundsApplied.Count >= Floor, $"Only {_vendorRefundsApplied.Count} vendor refunds were applied.");
            Assert.True(_customerRefundsApplied.Count >= Floor, $"Only {_customerRefundsApplied.Count} customer refunds were applied.");
            Assert.True(_usdRefunds.Count >= Floor, $"Only {_usdRefunds.Count} refunds in USD were recorded.");
        }
    }

    private static string Snapshot(InMemoryKernel kernel) =>
        string.Join(
            '\n',
            [
                $"log {kernel.Log.Count}, journal {kernel.Journal.Count}, audit {kernel.Audit.Count}",
                Json(kernel.NumberSeries()),
                .. kernel.Streams().OrderBy(s => s.Key.ToString(), StringComparer.Ordinal).Select(s => $"{s.Key} v{s.Value.Version} {Json(s.Value.State)}"),
            ]);

    private static TState[] States<TState>(InMemoryKernel kernel, string category)
        where TState : class =>
        [.. kernel.Streams().Where(s => s.Key.Category == category).Select(s => Assert.IsType<TState>(s.Value.State))];
}
