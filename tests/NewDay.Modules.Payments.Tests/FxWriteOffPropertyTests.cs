using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Sales;
using static NewDay.Modules.Payments.Tests.FxPaymentTestData;
using static NewDay.Modules.Payments.Tests.PaymentsTestData;

namespace NewDay.Modules.Payments.Tests;

/// <summary>
/// The invariants of spec fx-payments-write-off over random sequences of EUR and USD sales and purchase invoices, payments
/// received and made (USD ones with and without a bank amount), applications with and without <c>writeOffRemainder</c>,
/// write-offs, unapplications and reversals (CsCheck, in memory). <see cref="KernelProperties.Check"/> also proves for
/// every sequence that simulate equals execute, a refused plan changes nothing, every entry balances, every entry is
/// audited and replay rebuilds identical state. Random commands rarely leave a remainder within the 1.00 tolerance, so
/// about a third of each sequence is a short payment of a test bill (a number the test chooses) followed by a write-off
/// at payment time or by <c>settlement.write-off</c>; each property also checks that it really exercised bank amounts and
/// both kinds of write-off, so it cannot pass on an implementation that refuses them.
/// </summary>
public sealed class FxWriteOffPropertyTests
{
    private const decimal Tolerance = 1.00m;

    // Accounts nothing else in these sequences posts to.
    private const string PropertyGains = "3100";
    private const string PropertyLosses = "4500";

    private static readonly Guid[] Customers = [CustomerC, CustomerD];
    private static readonly string?[] Currencies = [null, Usd];
    private static readonly string[] Invoices = ["SI-1", "SI-2", "SI-3", "SI-4"];
    private static readonly string[] Bills = ["PI-1", "PI-2", "PI-3"];
    private static readonly string[] Received = ["PR-1", "PR-2", "PR-3", "PR-4", "PR-5"];
    private static readonly string[] Made = ["PM-1", "PM-2", "PM-3"];
    private static readonly Guid[] SettlementIds = [.. Enumerable.Range(1, 12).Select(i => new Guid($"f0e1e000-0000-4000-8000-{i:D12}"))];

    private static Gen<DateOnly> Day(int from, int to) => Gen.Int[from, to].Select(d => new DateOnly(2026, 11, d));

    // Invoice nets 100.00 or 350.00 give totals 124.00 and 434.00 (24 % VAT); payments are those totals or their sum,
    // give or take up to 1.50.
    private static readonly Gen<decimal> Net = Gen.OneOf(Gen.Const(100.00m), Gen.Const(350.00m));
    private static readonly Gen<decimal> Total = Gen.OneOf(Gen.Const(124.00m), Gen.Const(434.00m), Gen.Const(558.00m));
    private static readonly Gen<decimal> NearTotal = Gen.Select(Total, Gen.Int[-150, 150], (t, c) => t + (c / 100m)).Where(a => a > 0m);

    /// <summary>A bank amount for a USD payment: null, or the USD amount at a rate between 0.85 and 1.00.</summary>
    private static Gen<decimal?> BankAmount(decimal amount) =>
        Gen.OneOf(Gen.Const((decimal?)null), Gen.Int[8500, 10000].Select(r => (decimal?)Math.Round(amount * r / 10000m, 2, MidpointRounding.AwayFromZero)));

    private static readonly Gen<decimal?> MaybeAmount = Gen.OneOf(Gen.Const((decimal?)null), NearTotal.Select(a => (decimal?)a));

    private static Gen<PaymentApplication[]> Applications(string[] items, int min) =>
        Gen.Select(Gen.OneOf(items), MaybeAmount, Gen.Bool, (no, amount, writeOff) => new PaymentApplication(no, amount, writeOff)).Array[min, 2];

    private static readonly Gen<Command> InvoiceGen =
        Gen.Select(Gen.Guid, Gen.OneOf(Customers), Day(1, 15), Net, Gen.OneOf(Currencies), (id, customer, day, net, currency) =>
            (Command)new PostSalesInvoice(id, customer, day, [Line(1m, net)], Currency: currency));

    private static readonly Gen<Command> BillGen =
        Gen.Select(Gen.Guid, Gen.OneOf(Bills), Day(1, 15), Total, Gen.OneOf(Currencies), (id, no, day, amount, currency) =>
            PurchasesGiven.Invoice(no, VendorV, amount, day, currency, commandId: id));

    private static readonly Gen<Command> ReceiveGen =
        Gen.Select(Gen.OneOf(SettlementIds), Gen.OneOf(Customers), Day(1, 30), NearTotal, Gen.OneOf(Currencies), Applications(Invoices, 0))
            .SelectMany(t => (t.Item5 is null ? Gen.Const((decimal?)null) : BankAmount(t.Item4)).Select(bank =>
                (Command)new RecordReceivedPayment(t.Item1, t.Item2, t.Item3, Bank, t.Item4, t.Item5, null, t.Item6.Length == 0 ? null : t.Item6, null, bank)));

    private static readonly Gen<Command> PayGen =
        Gen.Select(Gen.OneOf(SettlementIds), Day(1, 30), NearTotal, Gen.OneOf(Currencies), Applications(Bills, 0))
            .SelectMany(t => (t.Item4 is null ? Gen.Const((decimal?)null) : BankAmount(t.Item3)).Select(bank =>
                (Command)new RecordMadePayment(t.Item1, VendorV, t.Item2, Bank, t.Item3, t.Item4, null, t.Item5.Length == 0 ? null : t.Item5, null, bank)));

    private static readonly Gen<Command> ApplyGen =
        Gen.Select(Gen.OneOf(SettlementIds), Gen.OneOf([.. Received, .. Made]), Day(1, 30), Applications([.. Invoices, .. Bills], 1), (id, payment, day, apps) =>
            (Command)new ApplyPayment(id, payment, day, apps));

    private static readonly Gen<Command> WriteOffGen =
        Gen.Select(Gen.OneOf(SettlementIds), Gen.OneOf([.. Invoices, .. Bills, .. Received, .. Made]), Day(5, 30), (id, no, day) =>
            (Command)new WriteOffOpenItem(id, no, day, "Rounding"));

    private static readonly Gen<Command> UnapplyGen =
        Gen.Select(Gen.Guid, Gen.OneOf(SettlementIds), Day(1, 30), (id, settlement, day) => (Command)new UnapplySettlement(id, settlement, day));

    private static readonly Gen<Command> ReverseGen =
        Gen.Select(Gen.Guid, Gen.OneOf([.. Received, .. Made]), Day(1, 30), (id, payment, day) => (Command)new ReversePayment(id, payment, day));

    private static readonly Gen<Command> Commands = Gen.OneOf(
        InvoiceGen, InvoiceGen, InvoiceGen, BillGen, BillGen,
        ReceiveGen, ReceiveGen, ReceiveGen, PayGen, PayGen, ApplyGen, WriteOffGen, WriteOffGen, WriteOffGen, UnapplyGen, ReverseGen);

    /// <summary>The vendor of the test payables module, whose bills carry the number the test chooses.</summary>
    private static PartyRef BillVendor => PurchasesGiven.Party(OtherModuleVendor);

    /// <summary>
    /// The path random commands rarely reach (a remainder within the tolerance): a bill with a fresh number, in EUR or USD,
    /// paid short by 0.01 to 1.00 (a USD payment with or without a bank amount), and the rest written off either by the
    /// payment's <c>writeOffRemainder</c> in the same plan, or by <c>settlement.write-off</c> in the same plan or a later one.
    /// </summary>
    private static readonly Gen<Command[][]> ShortPayment =
        Gen.Select(Gen.Guid, Total, Gen.OneOf(Currencies), Gen.Int[1, 100], Gen.Int[0, 2], Day(1, 15), Day(15, 30))
            .SelectMany(t => (t.Item3 is null ? Gen.Const((decimal?)null) : BankAmount(t.Item2 - (t.Item4 / 100m))).Select(bank =>
            {
                var (id, total, currency, shortBy, mode, billed, paid) = t;
                var no = "TB-" + id.ToString("N")[..10];
                var amount = total - (shortBy / 100m);
                var bill = new PostTestBill(Guid.NewGuid(), OtherModuleVendor, no, billed, total, currency);
                var pay = new RecordMadePayment(Guid.NewGuid(), OtherModuleVendor, paid, Bank, amount, currency, null, [new PaymentApplication(no, null, WriteOffRemainder: mode == 0)], null, bank);
                var writeOff = new WriteOffOpenItem(Guid.NewGuid(), no, paid, "Bank charges");
                return mode switch
                {
                    0 => new Command[][] { [bill, pay] },
                    1 => [[bill, pay, writeOff]],
                    _ => [[bill], [pay], [writeOff]],
                };
            }));

    /// <summary>
    /// The repeat of spec WO14: a bill paid short by 0.51 to 1.00 and the rest written off; the payment's settlement
    /// unapplied (the write-off stays); paid short again by the same amount; and the rest written off again, by
    /// <c>settlement.write-off</c> or the payment-time flag. Two such write-offs exceed the 1.00 tolerance together, so the
    /// second must be refused (the per-item invariant below).
    /// </summary>
    private static readonly Gen<Command[][]> RepeatedWriteOff =
        Gen.Select(Gen.Guid, Gen.Int[51, 100], Gen.Bool, (id, cents, flag) =>
        {
            var no = "TR-" + id.ToString("N")[..10];
            var shortBy = cents / 100m;
            var first = new RecordMadePayment(Guid.NewGuid(), OtherModuleVendor, Nov10, Bank, 124.00m - shortBy, null, null, [new PaymentApplication(no)]);
            var second = new RecordMadePayment(Guid.NewGuid(), OtherModuleVendor, Nov13, Bank, 124.00m - shortBy - shortBy, null, null, [new PaymentApplication(no, null, WriteOffRemainder: flag)]);
            Command[][] plans =
            [
                [new PostTestBill(Guid.NewGuid(), OtherModuleVendor, no, Nov5, 124.00m)],
                [first],
                [new WriteOffOpenItem(Guid.NewGuid(), no, Nov11, "Bank charges")],
                [new UnapplySettlement(Guid.NewGuid(), first.CommandId, Nov12)],
                [second],
            ];
            return flag ? plans : [.. plans, [new WriteOffOpenItem(Guid.NewGuid(), no, Nov13, "Bank charges")]];
        });

    /// <summary>Random plans of up to three commands, with short payments written off and the WO14 repeat mixed in.</summary>
    private static readonly Gen<Command[][]> Sequences =
        Gen.OneOf(Commands.Array[1, 3].Select(plan => new[] { plan }), Commands.Array[1, 3].Select(plan => new[] { plan }), ShortPayment, ShortPayment, RepeatedWriteOff)
            .Array[1, 10]
            .Select(parts => parts.SelectMany(p => p).ToArray());

    /// <summary>Company EE with the pack, C, D, V, USD at 0.92 / 0.9137 from 15 Nov / 0.95 from 25 Nov, write-off setup 1.00 to 3100 / 4500.</summary>
    private static InMemoryKernel NewFxKernel() => NewKernel(
        NewCustomer(),
        NewCustomer(CustomerD, CustomerDName),
        NewVendor(),
        CreateUsd(),
        UsdRate(Nov1, 0.92m),
        UsdRate(new DateOnly(2026, 11, 15), 0.9137m),
        UsdRate(new DateOnly(2026, 11, 25), 0.95m),
        new SetPaymentSetup(Id(), WriteOffTolerance: Tolerance, WriteOffGainsAccount: PropertyGains, WriteOffLossesAccount: PropertyLosses),
        OtherModuleVendorCreated());

    [Fact]
    public void Control_accounts_equal_open_items_and_every_settlement_balances_with_its_write_offs_at_all_times()
    {
        var seen = new Coverage();
        KernelProperties.CheckSequences(NewFxKernel, Sequences, kernel => Invariants(kernel, seen), iterations: 80);

        seen.AssertExercised();
    }

    [Fact]
    public void Paying_then_unapplying_and_reversing_everything_is_a_no_op_on_balances()
    {
        var seen = new Coverage();
        KernelProperties.CheckSequences(NewFxKernel, Sequences, kernel => UndoEverything(kernel, seen), iterations: 50);

        seen.AssertExercised();
    }

    [Fact]
    public void Retrying_every_committed_command_with_its_id_changes_nothing() =>
        KernelProperties.Sequences(Commands, maxLength: 15, maxPlanSize: 1).Sample(
            plans =>
            {
                var kernel = NewFxKernel();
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

    private static void Invariants(InMemoryKernel kernel, Coverage seen)
    {
        var items = States<OpenItemState>(kernel, PaymentStreams.OpenItemCategory);
        var settlements = States<SettlementState>(kernel, PaymentStreams.SettlementCategory);
        var payments = States<PaymentState>(kernel, PaymentStreams.PaymentCategory).Select(p => p.Payment).ToArray();
        seen.Record(payments, settlements);

        // Control accounts equal open items at all times, in the base currency and in USD.
        foreach (var party in new[] { C, SalesStreams.Party(CustomerD), V, BillVendor })
        {
            foreach (var account in new[] { Receivables, Payables })
            {
                var mine = items.Where(i => i.Item.Party == party && i.Item.Account == account).ToArray();
                Assert.Equal(Balance(kernel, account, party), mine.Sum(i => i.RemainingAccounting));
                Assert.Equal(UsdBalance(kernel, account, party), mine.Where(i => i.Item.Currency == Usd).Sum(i => i.Remaining));
            }
        }

        foreach (var item in items.Where(i => i.ReversedOn is null))
        {
            var holding = item.Settlements.Where(s => s.UnappliedOn is null).ToArray();
            Assert.Equal(item.Item.Amount - holding.Sum(s => s.Amount), item.Remaining);
            Assert.Equal(item.Item.AmountAccounting - holding.Sum(s => s.AmountAccounting), item.RemainingAccounting);
            Assert.True(item.Remaining == 0 || Math.Sign(item.Remaining) == Math.Sign(item.Item.Amount), $"{item.Item.DocumentNo} is open past zero: {item.Remaining}");
            if (item.Remaining == 0)
            {
                Assert.Equal(0m, item.RemainingAccounting);
            }
        }

        // Every settlement: item-currency lines equal the write-offs; the base difference net of write-offs is the
        // realised result; every write-off is within the tolerance and on the account of its direction.
        foreach (var settlement in settlements.Select(s => s.Settlement))
        {
            var writeOffs = settlement.WriteOffs ?? [];
            Assert.Equal(writeOffs.Sum(w => w.Amount), settlement.Lines.Sum(l => l.Amount));
            Assert.Equal(-(settlement.Lines.Sum(l => l.AmountAccounting) - writeOffs.Sum(w => w.AmountAccounting)), settlement.RealizedGainLoss);
            Assert.Equal(settlement.RealizedGainLoss == 0, settlement.GainLossAccount is null);
            foreach (var writeOff in writeOffs)
            {
                Assert.True(Math.Abs(writeOff.AmountAccounting) <= Tolerance, $"{writeOff.DocumentNo}: {writeOff.AmountAccounting} is above the tolerance.");
                Assert.Equal(writeOff.AmountAccounting > 0 ? PropertyLosses : PropertyGains, writeOff.Account);
                Assert.Contains(settlement.Lines, l => l.DocumentNo == writeOff.DocumentNo);
            }
        }

        // The exchange accounts show the realised results, the write-off accounts the written-off amounts, of the
        // settlements that hold.
        var holdingSettlements = settlements.Where(s => s.UnappliedOn is null).Select(s => s.Settlement).ToArray();
        Assert.Equal(-holdingSettlements.Sum(s => s.RealizedGainLoss), AccountBalance(kernel, Gains) + AccountBalance(kernel, Losses));
        Assert.Equal(holdingSettlements.Sum(s => (s.WriteOffs ?? []).Sum(w => w.AmountAccounting)), AccountBalance(kernel, PropertyGains) + AccountBalance(kernel, PropertyLosses));

        // The tolerance is cumulative per item (spec WO14): the write-offs in force on one item stay within it together.
        foreach (var item in holdingSettlements.SelectMany(s => s.WriteOffs ?? []).GroupBy(w => w.DocumentNo, StringComparer.Ordinal))
        {
            var total = item.Sum(w => w.AmountAccounting);
            Assert.True(Math.Abs(total) <= Tolerance, $"{item.Key}: {total} written off in force, above the tolerance of {Tolerance}.");
        }

        // A payment with a bank amount is booked at it: the bank line is the bank amount, without a source amount.
        foreach (var payment in payments.Where(p => p.BankAmount is not null))
        {
            Assert.Equal(payment.BankAmount, payment.AmountAccounting);
            var bankLine = Assert.Single(Entries(kernel, payment.No)[0].Entry.Lines, l => l.Account == Bank);
            Assert.Equal(payment.Direction == PaymentDirection.Received ? payment.BankAmount : -payment.BankAmount, bankLine.Amount.Amount);
            Assert.Null(bankLine.SourceAmount);
        }
    }

    private static void UndoEverything(InMemoryKernel kernel, Coverage seen)
    {
        var originals = States<OpenItemState>(kernel, PaymentStreams.OpenItemCategory)
            .Where(i => i.Item.Role != OpenItemRole.Payment)
            .ToDictionary(i => i.Item.DocumentNo, i => (i.Item.Amount, i.Item.AmountAccounting), StringComparer.Ordinal);
        seen.Record(States<PaymentState>(kernel, PaymentStreams.PaymentCategory).Select(p => p.Payment).ToArray(), States<SettlementState>(kernel, PaymentStreams.SettlementCategory));

        // The bank account moved by exactly the payments' base amounts (the bank amounts where given).
        var payments = States<PaymentState>(kernel, PaymentStreams.PaymentCategory).Where(p => p.ReversedOn is null).Select(p => p.Payment).ToArray();
        Assert.Equal(
            payments.Sum(p => p.Direction == PaymentDirection.Received ? p.AmountAccounting : -p.AmountAccounting),
            AccountBalance(kernel, Bank));

        foreach (var settlement in States<SettlementState>(kernel, PaymentStreams.SettlementCategory).Where(s => s.UnappliedOn is null))
        {
            _ = Run(kernel, new UnapplySettlement(Guid.NewGuid(), settlement.Settlement.SettlementId, Nov30));
        }

        foreach (var payment in payments)
        {
            _ = Run(kernel, new ReversePayment(Guid.NewGuid(), payment.No, Nov30));
        }

        foreach (var item in States<OpenItemState>(kernel, PaymentStreams.OpenItemCategory).Where(i => i.Item.Role != OpenItemRole.Payment))
        {
            Assert.Equal(originals[item.Item.DocumentNo], (item.Remaining, item.RemainingAccounting));
        }

        Assert.Equal(0m, AccountBalance(kernel, Bank));
        Assert.Equal(0m, AccountBalance(kernel, Gains) + AccountBalance(kernel, Losses));
        Assert.Equal(0m, AccountBalance(kernel, PropertyGains) + AccountBalance(kernel, PropertyLosses));
        foreach (var party in new[] { C, SalesStreams.Party(CustomerD), V, BillVendor })
        {
            foreach (var account in new[] { Receivables, Payables })
            {
                // Only the invoices' own booking is left on the control accounts.
                Assert.Equal(
                    States<OpenItemState>(kernel, PaymentStreams.OpenItemCategory)
                        .Where(i => i.Item.Party == party && i.Item.Account == account && i.Item.Role != OpenItemRole.Payment)
                        .Sum(i => i.Item.AmountAccounting),
                    Balance(kernel, account, party));
            }
        }

        LedgerAssert.Balanced(kernel);
        ReplayAssert.RebuildsIdenticalState(kernel);
    }

    /// <summary>What the random sequences reached: a property that never saw a bank amount or a write-off proves nothing about them.</summary>
    private sealed class Coverage
    {
        // Each run draws about 1.8 short payments per sequence and nearly all of them commit, so a run of 50 sequences
        // makes dozens of write-offs of each kind; these floors only fail when write-offs are (almost) always refused.
        private const int Floor = 5;

        private int _bankAmounts;
        private int _atPaymentTime;
        private int _standalone;
        private int _usd;

        public void Record(IEnumerable<PaymentRecorded> payments, IEnumerable<SettlementState> settlements)
        {
            _bankAmounts += payments.Count(p => p.BankAmount is not null);
            foreach (var settlement in settlements.Select(s => s.Settlement).Where(s => s.WriteOffs is { Count: > 0 }))
            {
                if (settlement.Reason is null)
                {
                    _atPaymentTime++;
                }
                else
                {
                    _standalone++;
                }

                if (settlement.Currency == Usd)
                {
                    _usd++;
                }
            }
        }

        public void AssertExercised()
        {
            Assert.True(_bankAmounts >= Floor, $"Only {_bankAmounts} payments with a bank amount were recorded.");
            Assert.True(_atPaymentTime >= Floor, $"Only {_atPaymentTime} write-offs were made at payment time (writeOffRemainder).");
            Assert.True(_standalone >= Floor, $"Only {_standalone} write-offs were made by settlement.write-off.");
            Assert.True(_usd >= Floor, $"Only {_usd} write-offs were of USD items.");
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
