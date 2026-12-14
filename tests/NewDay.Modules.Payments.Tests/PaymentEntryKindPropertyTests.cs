using System.Globalization;
using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;
using static NewDay.Modules.Payments.Tests.PaymentEntryKindTestData;
using static NewDay.Modules.Payments.Tests.PaymentsTestData;

namespace NewDay.Modules.Payments.Tests;

/// <summary>
/// docs/specs/slice-2/payments.md §6 Y79 (#277, ADR 0044), property-tested with CsCheck: E14's random sequences (sales
/// invoices and credit memos, purchase invoices and credit memos, payments received and made, applications,
/// unapplications, reversals), plus write-offs (by command and at payment time), standalone credit memos and their
/// reversals, in companies whose realised gains, realised losses or write-off accounts are the bank account. Every line of
/// every entry is explained.
/// <para>
/// The oracle is a model of each committed step, never the kind and never the explainers' shape rules: from the step's
/// events and the posting rules of the spec (a payment's entry: bank and control line of the base amount; a settlement's
/// realised difference R: control +R for the party, gain or loss account −R; a settlement's write-offs: per write-off its
/// control line −w and its write-off account line +w), the model lists the payments entries the step must have posted
/// with their lines and kind, and the reversals of earlier ones that <c>payment.reverse</c> and <c>settlement.unapply</c>
/// undo. The step's actual entries are matched to the model's by lines and kind; each matched entry's lines carry exactly
/// the model's family of facts (payment facts on a payment entry, settlement facts on an exchange or write-off entry,
/// <c>reversal.of</c> the payment or settlement on a reversal), and every entry the model gives to another module has no
/// kind and no payments facts. <see cref="KernelProperties.Check"/> also proves simulate equals execute, balance and replay.
/// </para>
/// <para>
/// Not covered here: the reversal of a credit memo that settled on posting (it needs a credit memo of an invoice that
/// invoices shipments, so the orders module: Y84, PaymentEntryKindCreditMemoReversalTests in the orders tests).
/// </para>
/// </summary>
public sealed class PaymentEntryKindPropertyTests
{
    private static readonly Guid[] Customers = [CustomerC, CustomerD];
    private static readonly string?[] Currencies = [null, Usd];
    private static readonly string[] Invoices = ["SI-1", "SI-2", "SI-3", "SI-4"];
    private static readonly string[] Bills = ["PI-1", "PI-2", "PI-3"];
    private static readonly string[] SalesMemos = ["SC-1", "SC-2", "SC-3"];
    private static readonly string[] PurchaseMemos = ["PC-1", "PC-2"];
    private static readonly string[] Payments = ["PR-1", "PR-2", "PR-3", "PM-1", "PM-2"];
    private static readonly string[] Items = [.. Invoices, .. Bills, .. SalesMemos, .. PurchaseMemos, .. Payments];
    private static readonly string[] Memos = [.. SalesMemos, .. PurchaseMemos];
    private static readonly Guid[] SettlementIds = [.. Enumerable.Range(1, 10).Select(i => new Guid($"27790000-0000-4000-8000-{i:D12}"))];
    private static readonly string[] ProductGroups = [EstonianPostingGroups.Services, EstonianPostingGroups.Goods];
    private static readonly string[] TaxCategories = [EstonianTaxCategories.Standard, EstonianTaxCategories.Zero];

    private static Gen<DateOnly> Day(int from, int to) => Gen.Int[from, to].Select(d => new DateOnly(2026, 11, d));

    private static readonly Gen<decimal> Cents = Gen.Int[1, 60_000].Select(c => c / 100m);

    private static readonly Gen<SalesLine> SalesLineGen =
        Gen.Select(Gen.Int[1, 3], Cents, Gen.OneOf(ProductGroups), Gen.OneOf(TaxCategories), (qty, price, group, tax) => new SalesLine("Line", qty, price, group, tax));

    private static Gen<PaymentApplication[]> Applications(string[] items) =>
        Gen.Select(Gen.OneOf(items), Gen.Bool, (no, writeOff) => new PaymentApplication(no, WriteOffRemainder: writeOff)).Array[0, 2];

    private static readonly Gen<Command> InvoiceGen =
        Gen.Select(Gen.Guid, Gen.OneOf(Customers), Day(1, 15), SalesLineGen.Array[1, 3], Gen.OneOf(Currencies), (id, customer, day, lines, currency) =>
            (Command)new PostSalesInvoice(id, customer, day, lines, Currency: currency));

    private static readonly Gen<Command> CreditMemoGen =
        Gen.Select(Gen.Guid, Gen.OneOf(Invoices), Day(16, 30), (id, invoice, day) => (Command)new PostSalesCreditMemo(id, invoice, day));

    private static readonly Gen<Command> StandaloneMemoGen =
        Gen.Select(Gen.Guid, Gen.OneOf(Customers), Day(5, 20), SalesLineGen.Array[1, 2], Gen.OneOf(Currencies), (id, customer, day, lines, currency) =>
            (Command)new PostStandaloneSalesCreditMemo(id, customer, day, "EXT-1", lines, Currency: currency));

    private static readonly Gen<Command> ReverseMemoGen =
        Gen.Select(Gen.Guid, Gen.OneOf(SalesMemos), Day(20, 30), (id, memo, day) => (Command)new ReverseSalesCreditMemo(id, memo, day));

    private static readonly Gen<Command> BillGen =
        Gen.Select(Gen.Guid, Gen.OneOf(Bills), Day(1, 15), Cents, Gen.OneOf(Currencies), (id, no, day, amount, currency) =>
            PurchasesGiven.Invoice(no, VendorV, amount, day, currency, commandId: id));

    private static readonly Gen<Command> PurchaseMemoGen =
        Gen.Select(Gen.Guid, Gen.OneOf(Bills), Day(16, 30), (id, bill, day) => (Command)new PostPurchaseCreditMemo(id, bill, day));

    private static readonly Gen<Command> ReceiveGen =
        Gen.Select(Gen.OneOf(SettlementIds), Gen.OneOf(Customers), Day(1, 30), Cents, Gen.OneOf(Currencies), Applications([.. Invoices, .. SalesMemos]), (id, customer, day, amount, currency, apps) =>
            (Command)new RecordReceivedPayment(id, customer, day, Bank, amount, currency, null, apps.Length == 0 ? null : apps));

    private static readonly Gen<Command> PayGen =
        Gen.Select(Gen.OneOf(SettlementIds), Day(1, 30), Cents, Gen.OneOf(Currencies), Applications([.. Bills, .. PurchaseMemos]), (id, day, amount, currency, apps) =>
            (Command)new RecordMadePayment(id, VendorV, day, Bank, amount, currency, null, apps.Length == 0 ? null : apps));

    private static readonly Gen<Command> ApplyGen =
        Gen.Select(Gen.OneOf(SettlementIds), Gen.OneOf(Payments), Day(10, 30), Applications(Items), (id, payment, day, apps) =>
            (Command)new ApplyPayment(id, payment, day, apps.Length == 0 ? [new PaymentApplication("SI-1")] : apps));

    private static readonly Gen<Command> ApplyMemoGen =
        Gen.Select(Gen.OneOf(SettlementIds), Gen.OneOf(Memos), Day(16, 30), Applications(Items), (id, memo, day, apps) =>
            (Command)new ApplyCreditMemo(id, memo, day, apps.Length == 0 ? [new PaymentApplication("SI-1")] : apps));

    private static readonly Gen<Command> WriteOffGen =
        Gen.Select(Gen.OneOf(SettlementIds), Gen.OneOf(Items), Day(10, 30), (id, item, day) => (Command)new WriteOffOpenItem(id, item, day, "Rounding by the payer"));

    private static readonly Gen<Command> UnapplyGen =
        Gen.Select(Gen.Guid, Gen.OneOf(SettlementIds), Day(1, 30), (id, settlement, day) => (Command)new UnapplySettlement(id, settlement, day));

    private static readonly Gen<Command> ReverseGen =
        Gen.Select(Gen.Guid, Gen.OneOf(Payments), Day(1, 30), (id, payment, day) => (Command)new ReversePayment(id, payment, day));

    private static readonly Gen<Command> Commands = Gen.OneOf(
        InvoiceGen, InvoiceGen, InvoiceGen, CreditMemoGen, StandaloneMemoGen, ReverseMemoGen, BillGen, BillGen, PurchaseMemoGen,
        ReceiveGen, ReceiveGen, ReceiveGen, PayGen, PayGen, ApplyGen, ApplyMemoGen, WriteOffGen, UnapplyGen, UnapplyGen, ReverseGen);

    // Scripted parts on the other module's bills (TestPayablesModule), whose numbers the part chooses, so every sequence
    // reaches exchange differences, write-offs and their reversals, and the coinciding layouts are really tried.
    private static readonly Gen<decimal> Total = Gen.OneOf(Gen.Const(124.00m), Gen.Const(434.00m), Gen.Const(1116.43m));

    /// <summary>
    /// A bill of <c>total</c> on 3 Nov (USD at 0.92 or EUR), paid on 25 Nov (USD at 0.95: a realised loss) short by
    /// 0.00–1.50; the rest written off at payment time or by <c>settlement.write-off</c>, or left open; then nothing, the
    /// settlements unapplied, or unapplied and every unapplied made payment reversed.
    /// </summary>
    private static readonly Gen<Command[][]> BillPart =
        Gen.Select(Gen.Guid, Total, Gen.OneOf(Currencies), Gen.Int[0, 150], Gen.Int[0, 2], Gen.Int[0, 2])
            .Select(t =>
            {
                var (id, total, currency, shortBy, writeOff, undo) = t;
                var no = "TB-" + id.ToString("N")[..10];
                var pay = new RecordMadePayment(Guid.NewGuid(), OtherModuleVendor, new DateOnly(2026, 11, 25), Bank, total - (shortBy / 100m), currency, null, [new PaymentApplication(no, null, WriteOffRemainder: writeOff == 0)]);
                var byCommand = new WriteOffOpenItem(Guid.NewGuid(), no, new DateOnly(2026, 11, 26), "Bank charges");
                var plans = new List<Command[]> { new Command[] { new PostTestBill(Guid.NewGuid(), OtherModuleVendor, no, Nov3, total, currency) }, new Command[] { pay } };
                if (writeOff == 1)
                {
                    plans.Add([byCommand]);
                }

                if (undo >= 1)
                {
                    if (writeOff == 1)
                    {
                        plans.Add([new UnapplySettlement(Guid.NewGuid(), byCommand.CommandId, new DateOnly(2026, 11, 27))]);
                    }

                    plans.Add([new UnapplySettlement(Guid.NewGuid(), pay.CommandId, new DateOnly(2026, 11, 27))]);
                }

                if (undo == 2)
                {
                    // The payment's number is not known here: try every PM number; only an unapplied, unreversed payment reverses.
                    plans.AddRange(Enumerable.Range(1, 6).Select(n => new Command[] { new ReversePayment(Guid.NewGuid(), $"PM-{n}", new DateOnly(2026, 11, 28)) }));
                }

                return plans.ToArray();
            });

    private static readonly Gen<Command[][]> Sequences =
        Gen.OneOf(Commands.Select(c => new[] { new[] { c } }), Commands.Select(c => new[] { new[] { c } }), Commands.Select(c => new[] { new[] { c } }), BillPart)
            .Array[1, 12]
            .Select(parts => parts.SelectMany(p => p).ToArray());

    /// <summary>The accounts the company posts realised differences and write-offs to.</summary>
    public enum Accounts
    {
        /// <summary>The pack's 3510 / 4510 and the givens' write-off accounts 3100 / 4900.</summary>
        Separate,

        /// <summary>Every one of them is the bank account 1020.</summary>
        AllBank,

        /// <summary>Realised gains and write-off losses on 1020, the others separate.</summary>
        Mixed,
    }

    private static SetPaymentSetup Setup(Accounts accounts) => accounts switch
    {
        Accounts.AllBank => new SetPaymentSetup(Id(), RealizedGainsAccount: Bank, RealizedLossesAccount: Bank, WriteOffTolerance: 100_000m, WriteOffGainsAccount: Bank, WriteOffLossesAccount: Bank),
        Accounts.Mixed => new SetPaymentSetup(Id(), RealizedGainsAccount: Bank, WriteOffTolerance: 100_000m, WriteOffGainsAccount: FxPaymentTestData.WriteOffGains, WriteOffLossesAccount: Bank),
        _ => new SetPaymentSetup(Id(), WriteOffTolerance: 100_000m, WriteOffGainsAccount: FxPaymentTestData.WriteOffGains, WriteOffLossesAccount: FxPaymentTestData.WriteOffLosses),
    };

    private static Func<InMemoryKernel> NewModelKernel(Accounts accounts) => () => NewKernel(
        NewCustomer(),
        NewCustomer(CustomerD, CustomerDName),
        NewVendor(),
        CreateUsd(),
        UsdRate(Nov1, 0.92m),
        UsdRate(new DateOnly(2026, 11, 15), 0.9137m),
        UsdRate(new DateOnly(2026, 11, 25), 0.95m),
        Setup(accounts),
        OtherModuleVendorCreated());

    [Theory]
    [InlineData(Accounts.Separate)]
    [InlineData(Accounts.AllBank)]
    [InlineData(Accounts.Mixed)]
    public void Y79_every_payments_entry_has_its_models_kind_and_family_of_facts_and_every_other_entry_neither(Accounts accounts)
    {
        var seen = new Coverage();
        KernelProperties.CheckSequences(NewModelKernel(accounts), Sequences, kernel => EveryEntryAsTheModelSays(kernel, seen), iterations: 40);

        seen.AssertExercised();
    }

    /// <summary>What the runs reached, so a generator that stops producing a kind of entry fails instead of passing vacuously.</summary>
    private sealed class Coverage
    {
        private const int Floor = 3;

        private readonly Dictionary<string, int> _seen = new(StringComparer.Ordinal);

        public void Record(string what) => _seen[what] = _seen.GetValueOrDefault(what) + 1;

        public void AssertExercised()
        {
            string[] needed =
            [
                $"{PaymentKind}/{Family.Payment}",
                $"{ExchangeKind}/{Family.Settlement}",
                $"{WriteOffKind}/{Family.Settlement}",
                $"{PaymentKind}/{Family.Reversal}",
                $"{ExchangeKind}/{Family.Reversal}",
                $"{WriteOffKind}/{Family.Reversal}",
                "other",
            ];
            var report = string.Join(", ", _seen.OrderBy(s => s.Key, StringComparer.Ordinal).Select(s => $"{s.Key}={s.Value}"));
            Assert.All(needed, n => Assert.True(_seen.GetValueOrDefault(n) >= Floor, $"The sequences reached {n} {_seen.GetValueOrDefault(n)} times (at least {Floor} needed): {report}"));
        }
    }


    // ---- the model ---------------------------------------------------------------------------------------------------

    /// <summary>A canonical, order-free text of an entry's non-zero lines (account, amount, party).</summary>
    private static string Signature(IEnumerable<(string Account, decimal Amount, PartyRef? Party)> lines) =>
        string.Join(" | ", lines
            .Where(l => l.Amount != 0m)
            .Select(l => string.Create(CultureInfo.InvariantCulture, $"{l.Account} {l.Amount:0.00##} {l.Party}"))
            .Order(StringComparer.Ordinal));

    private static (string, decimal, PartyRef?)[] Negated(IEnumerable<(string Account, decimal Amount, PartyRef? Party)> lines) =>
        [.. lines.Select(l => (l.Account, -l.Amount, l.Party))];

    /// <summary>A payment's entry: the bank line and the control line of its base amount (Y10, Y16).</summary>
    private static (string, decimal, PartyRef?)[] PaymentLines(PaymentRecorded p) =>
        p.Direction == PaymentDirection.Received
            ? [(p.BankAccount, p.AmountAccounting, null), (p.ControlAccount, -p.AmountAccounting, p.Party)]
            : [(p.ControlAccount, p.AmountAccounting, p.Party), (p.BankAccount, -p.AmountAccounting, null)];

    /// <summary>A settlement's exchange entry (Model, Y50, Y51): control +R for the party, the gain or loss account −R; none when R is 0.</summary>
    private static (string, decimal, PartyRef?)[]? ExchangeLines(SettlementApplied s) =>
        s.RealizedGainLoss == 0m || s.GainLossAccount is null
            ? null
            : [(s.Account, s.RealizedGainLoss, s.Party), (s.GainLossAccount, -s.RealizedGainLoss, null)];

    /// <summary>A settlement's write-off entry (WO2, SettlementWriteOff): per write-off its control line −w and its account line +w; none without a non-zero line.</summary>
    private static (string, decimal, PartyRef?)[]? WriteOffLines(SettlementApplied s)
    {
        if (s.WriteOffs is not { Count: > 0 } writeOffs)
        {
            return null;
        }

        (string, decimal, PartyRef?)[] lines = [.. writeOffs.SelectMany(w => new (string, decimal, PartyRef?)[] { (s.Account, -w.AmountAccounting, s.Party), (w.Account, w.AmountAccounting, null) })];
        return lines.Any(l => l.Item2 != 0m) ? lines : null;
    }

    /// <summary>What the model says one payments entry of a step is.</summary>
    private sealed record Expected(string Signature, string Kind, Family Family, string Value, string What);

    private static void EveryEntryAsTheModelSays(InMemoryKernel kernel, Coverage seen)
    {
        var explainer = kernel.Explainer();
        var payments = new Dictionary<string, (string, decimal, PartyRef?)[]>(StringComparer.Ordinal);
        var settlements = new Dictionary<Guid, ((string, decimal, PartyRef?)[]? Exchange, (string, decimal, PartyRef?)[]? WriteOff)>();

        foreach (var audit in kernel.Audit)
        {
            var expected = new List<Expected>();
            foreach (var recorded in kernel.Log.Where(e => e.CommandId == audit.CommandId))
            {
                switch (recorded.Event)
                {
                    case PaymentRecorded p:
                        payments[p.No] = PaymentLines(p);
                        expected.Add(new(Signature(payments[p.No]), PaymentKind, Family.Payment, p.No, $"payment {p.No}"));
                        break;
                    case SettlementApplied s:
                        var exchange = ExchangeLines(s);
                        var writeOff = WriteOffLines(s);
                        settlements[s.SettlementId] = (exchange, writeOff);
                        if (exchange is not null)
                        {
                            expected.Add(new(Signature(exchange), ExchangeKind, Family.Settlement, s.SettlementId.ToString("D"), $"exchange difference of {s.SettlementId}"));
                        }

                        if (writeOff is not null)
                        {
                            expected.Add(new(Signature(writeOff), WriteOffKind, Family.Settlement, s.SettlementId.ToString("D"), $"write-off of {s.SettlementId}"));
                        }

                        break;
                    case PaymentReversed r:
                        expected.Add(new(Signature(Negated(payments[r.No])), PaymentKind, Family.Reversal, r.No, $"reversal of payment {r.No}"));
                        break;
                    case SettlementUnapplied u:
                        var (applied, written) = settlements[u.SettlementId];
                        if (applied is not null)
                        {
                            expected.Add(new(Signature(Negated(applied)), ExchangeKind, Family.Reversal, u.SettlementId.ToString("D"), $"reversed exchange difference of {u.SettlementId}"));
                        }

                        if (written is not null)
                        {
                            expected.Add(new(Signature(Negated(written)), WriteOffKind, Family.Reversal, u.SettlementId.ToString("D"), $"reversed write-off of {u.SettlementId}"));
                        }

                        break;
                }
            }

            var actual = kernel.Journal.Where(e => e.CommandId == audit.CommandId).ToList();
            string Describe() => $"{audit.CommandName} {audit.CommandId}: expected [{string.Join("; ", expected.Select(x => $"{x.What} {x.Kind} {{{x.Signature}}}"))}], posted [{string.Join("; ", actual.Select(a => $"{a.Entry.DocumentNo} {a.Entry.Kind ?? "(no kind)"} {{{Signature(a.Entry.Lines.Where(l => l.Ledger is null).Select(l => (l.Account, l.Amount.Amount, l.Party)))}}}"))}]";

            foreach (var x in expected)
            {
                var match = actual.FirstOrDefault(a =>
                    string.Equals(a.Entry.Kind, x.Kind, StringComparison.Ordinal)
                    && Signature(a.Entry.Lines.Where(l => l.Ledger is null).Select(l => (l.Account, l.Amount.Amount, l.Party))) == x.Signature);
                Assert.True(match is not null, $"No entry with kind {x.Kind} for the {x.What}. {Describe()}");
                actual.Remove(match);
                seen.Record($"{x.Kind}/{x.Family}");
                var entry = Explained(explainer, match);
                Assert.Equal(match.Entry.Kind, entry.Kind);
                foreach (var line in entry.Lines)
                {
                    var where = $"{x.What}, line {line.Index} ({line.Line.Account} {line.Line.Amount.Amount}). {Describe()}";
                    Assert.True(Families(line.Facts).SequenceEqual([x.Family]), $"{where}: families [{string.Join(", ", Families(line.Facts))}], expected [{x.Family}].");
                    var code = x.Family switch
                    {
                        Family.Payment => PaymentLineFacts.No,
                        Family.Settlement => SettlementFacts.Id,
                        _ => PostingLineFacts.ReversalOf,
                    };
                    Assert.True(line.Facts.Any(f => f.Code == code && f.Value == x.Value), $"{where}: no {code} = {x.Value}.");
                }
            }

            // Every entry the model does not give to payments was posted by another module: no kind, no payments facts.
            foreach (var other in actual)
            {
                seen.Record("other");
                Assert.True(other.Entry.Kind is null, $"{other.Entry.DocumentNo} has kind {other.Entry.Kind}, but the model says another module posted it. {Describe()}");
                var entry = Explained(explainer, other);
                Assert.Null(entry.Kind);
                Assert.All(entry.Lines, line => Assert.True(
                    Families(line.Facts).Length == 0,
                    $"{other.Entry.DocumentNo} line {line.Index} ({line.Line.Account}) of another module's entry gets payments facts [{string.Join(", ", Families(line.Facts))}]. {Describe()}"));
            }
        }
    }

    private static ExplainedEntry Explained(ExplainService explainer, PostedEntry posted)
    {
        var explanation = explainer.ExplainAsync(TestContexts.Default, new ExplainRequest(new EntryTarget(posted.Sequence)), CancellationToken.None).GetAwaiter().GetResult();
        Assert.NotNull(explanation);
        return Assert.Single(explanation.Entries);
    }

    // ---- Y76 unit: a payment's reversal is a payment -----------------------------------------------------------------

    private static readonly Gen<Command> AnyPayment =
        Gen.Select(Gen.Int[0, 3], Day(1, 20), Cents, Gen.OneOf(Currencies), (direction, day, amount, currency) => direction switch
        {
            0 => (Command)new RecordReceivedPayment(Guid.NewGuid(), CustomerC, day, Bank, amount, currency),
            1 => new RecordMadePayment(Guid.NewGuid(), VendorV, day, Bank, amount, currency),
            2 => new RecordVendorRefund(Guid.NewGuid(), VendorV, day, Bank, amount, currency),
            _ => new RecordCustomerRefund(Guid.NewGuid(), CustomerC, day, Bank, amount, currency),
        });

    [Fact]
    public void Y76_for_any_recorded_payment_its_entry_and_the_entry_reversing_it_are_payments() =>
        // [SCENARIO] Y76 unit: "for any PaymentRecorded p, PaymentEntry(p, …).Reverse(d).Kind == payments.payment", through
        // the commands (PaymentEntry is internal): received, made and both refunds, EUR and USD, any amount and date.
        Gen.Select(AnyPayment, Gen.Int[0, 10]).Sample(
            (record, later) =>
            {
                var kernel = NewKernel(NewCustomer(), NewVendor(), CreateUsd(), UsdRate(Nov1, 0.92m));
                var recorded = kernel.Execute(TestContexts.Default, CommandPlan.Of(record));
                if (!recorded.Committed)
                {
                    return; // a payment the rules refuse has no entry to reverse
                }

                var payment = Assert.Single(recorded.Events.Select(e => e.Event).OfType<PaymentRecorded>());
                var reverse = new ReversePayment(Guid.NewGuid(), payment.No, payment.PostingDate.AddDays(later));
                var reversed = Run(kernel, reverse);

                Assert.Equal(PaymentKind, Assert.Single(recorded.JournalEntries).Kind);
                var reversal = Assert.Single(reversed.JournalEntries);
                Assert.Equal(PaymentKind, reversal.Kind);
                Assert.Equal(Assert.Single(recorded.JournalEntries).Lines.Select(l => -l.Amount.Amount), reversal.Lines.Select(l => l.Amount.Amount));
            },
            iter: 40);
}
