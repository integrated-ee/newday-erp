using NewDay.Contracts;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using static NewDay.Modules.Payments.Tests.FxPaymentTestData;
using static NewDay.Modules.Payments.Tests.PaymentEntryKindTestData;
using static NewDay.Modules.Payments.Tests.PaymentsTestData;

namespace NewDay.Modules.Payments.Tests;

/// <summary>
/// docs/specs/slice-2/payments.md §6 "The entry says what kind it is" (#277, ADR 0044), in memory: payments marks the
/// entries it posts (decision 3: Y73), the kind decides which facts an entry's lines get even when a settlement entry has
/// the same lines as a payment (decision 4: Y74, Y76), simulate shows the kinds commit stores (Y77), and an entry without
/// a kind keeps today's shape rules (decision 5: Y75, the explainers reached through <c>kernel.Catalog.LineExplainers</c>
/// with the committed entry rebuilt with <c>kind: null</c>). Each fixture is its own kernel and company.
/// </summary>
public sealed class PaymentEntryKindTests
{
    /// <summary>The same command id in every layout, so settlement ids and their facts compare equal across kernels.</summary>
    private static readonly Guid ReceiveId = new("27727700-0000-4000-8000-000000000001");

    private static readonly Guid PayId = new("27727700-0000-4000-8000-000000000002");

    private static StreamId Pr1 => PaymentStreams.Payment(Company, "PR-1");

    private static StreamId Pm1 => PaymentStreams.Payment(Company, "PM-1");

    // ---- givens ------------------------------------------------------------------------------------------------------

    /// <summary>Y50's givens: USD 0.92 from 1 Nov, 0.95 from 20 Nov; SI-1 = 124.00 USD (114.08); <paramref name="setup"/> first when given.</summary>
    private static InMemoryKernel Y50Kernel(SetPaymentSetup? setup = null) =>
        NewKernel([NewCustomer(), CreateUsd(), UsdRate(Nov1, 0.92m), UsdRate(Nov20, 0.95m), .. setup is null ? Array.Empty<Command>() : [setup], Invoice124(currency: Usd)]);

    /// <summary>Y50 / Y74's command: 124.00 USD received from C on 20 Nov into 1020, applying SI-1.</summary>
    private static RecordReceivedPayment Y50Receive() => Receive(124.00m, postingDate: Nov20, currency: Usd, commandId: ReceiveId, applications: [Apply("SI-1")]);

    /// <summary>Y74's givens: Y50's, with the realised gains account set to the bank account 1020.</summary>
    private static InMemoryKernel Y74Kernel() => Y50Kernel(new SetPaymentSetup(Id(), RealizedGainsAccount: Bank));

    /// <summary>Y74's purchase side: V's PI-1 of 1000.00 USD at 0.92 (920.00), USD 0.95 from 20 Nov, <paramref name="setup"/> first when given.</summary>
    private static InMemoryKernel MadeKernel(SetPaymentSetup? setup = null) =>
        NewKernel([NewVendor(), CreateUsd(), UsdRate(Nov1, 0.92m), UsdRate(Nov20, 0.95m), .. setup is null ? Array.Empty<Command>() : [setup], PurchaseInvoice("PI-1", 1000.00m, currency: Usd)]);

    /// <summary>1000.00 USD paid to V on 20 Nov from 1020, applying PI-1 (at 0.95: 950.00, a realised loss of 30.00).</summary>
    private static RecordMadePayment MadePay() => Pay(1000.00m, postingDate: Nov20, currency: Usd, commandId: PayId, applications: [Apply("PI-1")]);

    /// <summary>The payment entry and the exchange entry of the receive in the Y50/Y74 layout, told apart by amount (not by kind or shape).</summary>
    private static (PostedEntry Payment, PostedEntry Exchange) ReceivedEntries(InMemoryKernel kernel) =>
        (EntryOf(kernel, ReceiveId, e => Has(e, Receivables, -117.80m)), EntryOf(kernel, ReceiveId, e => Has(e, Receivables, 3.72m)));

    private static (PostedEntry Payment, PostedEntry Exchange) MadeEntries(InMemoryKernel kernel) =>
        (EntryOf(kernel, PayId, e => Has(e, Payables, 950.00m)), EntryOf(kernel, PayId, e => Has(e, Payables, -30.00m)));

    private static ExplainedLine On(ExplainedEntry entry, string account) => Assert.Single(entry.Lines, l => l.Line.Account == account);

    private static (string Account, decimal Amount, PartyRef? Party, string? Text)[] Shape(JournalEntry entry) =>
        [.. entry.Lines.Select(l => (l.Account, l.Amount.Amount, l.Party, l.Description))];

    // ---- Y73: payments marks its entries ------------------------------------------------------------------------------

    [Fact]
    public void Y73_Y50s_payment_entry_is_a_payment_and_its_exchange_entry_an_exchange_difference()
    {
        // [SCENARIO] Y73: Y50 committed. Kind payments.payment on the payment entry PR-1 and payments.exchange-difference
        // on its exchange entry; the command result returns the kinds the kernel stores.
        var kernel = Y50Kernel();
        var result = Run(kernel, Y50Receive());

        var (payment, exchange) = ReceivedEntries(kernel);

        Assert.Equal(("PR-1", PaymentKind), (payment.Entry.DocumentNo, payment.Entry.Kind));
        Assert.Equal(("PR-1", ExchangeKind), (exchange.Entry.DocumentNo, exchange.Entry.Kind));
        Assert.Equal(
            EntriesOf(kernel, ReceiveId).Select(e => e.Entry.Kind).ToArray(),
            result.JournalEntries.Select(e => e.Kind).ToArray());
    }

    [Fact]
    public void Y73_WO2s_write_off_entry_is_a_write_off()
    {
        // [SCENARIO] Y73: WO2 committed (write-off setup of fx-payments-write-off): kind payments.write-off on the write-off
        // entry; the payment that left the 0.02 is a payment.
        var kernel = NewKernel(NewCustomer(), WriteOffSetup(), V1Invoice());
        var receive = ReceiveFor(433.98m, Apply("SI-1"));
        Run(kernel, receive);
        var writeOff = WriteOff("SI-1", Nov12);
        Run(kernel, writeOff);

        Assert.Equal(PaymentKind, Assert.Single(EntriesOf(kernel, receive.CommandId)).Entry.Kind);
        var entry = Assert.Single(EntriesOf(kernel, writeOff.CommandId));
        Assert.Equal([(Receivables, -0.02m), (WriteOffLosses, 0.02m)], AccountsAndAmounts(entry.Entry));
        Assert.Equal(WriteOffKind, entry.Entry.Kind);
    }

    [Fact]
    public void Y73_Y47s_reversing_entry_is_a_payment()
    {
        // [SCENARIO] Y73: Y10's PR-1 reversed (Y47): payments.payment on the reversing entry, as on the entry it reverses.
        var kernel = NewKernel(NewCustomer(), V1Invoice());
        var record = Receive(434.00m);
        Run(kernel, record);
        var reverse = new ReversePayment(Id(), "PR-1", Nov11);
        Run(kernel, reverse);

        Assert.Equal(PaymentKind, Assert.Single(EntriesOf(kernel, record.CommandId)).Entry.Kind);
        var reversal = Assert.Single(EntriesOf(kernel, reverse.CommandId));
        Assert.Equal([(Bank, -434.00m), (Receivables, 434.00m)], AccountsAndAmounts(reversal.Entry));
        Assert.Equal(PaymentKind, reversal.Entry.Kind);
    }

    [Fact]
    public void Y73_SI_1s_entry_has_no_kind()
    {
        // [SCENARIO] Y73: SI-1 posted: no other module's entries get a kind in this change (decision 3).
        var kernel = NewKernel(NewCustomer());
        var invoice = V1Invoice();
        Run(kernel, invoice);

        Assert.Null(Assert.Single(EntriesOf(kernel, invoice.CommandId)).Entry.Kind);
    }

    [Fact]
    public void Y73_a_payment_made_and_its_exchange_entry_carry_their_kinds_and_a_credit_memos_own_entry_none()
    {
        // Decision 3: "The payment's own entry (received, made and both refunds)" and payments' entries inside another
        // module's command. Y53's payment made; Y2's credit memo, whose settlement posts no exchange entry.
        var kernel = MadeKernel();
        Run(kernel, MadePay());
        var (payment, exchange) = MadeEntries(kernel);
        Assert.Equal((PaymentKind, ExchangeKind), (payment.Entry.Kind, exchange.Entry.Kind));

        var sales = NewKernel(NewCustomer(), V1Invoice());
        var memo = CreditMemo("SI-1", Nov20);
        Run(sales, memo);
        Assert.Null(Assert.Single(EntriesOf(sales, memo.CommandId)).Entry.Kind);
    }

    [Fact]
    public void Y73_a_vendor_refund_and_a_customer_refund_are_payments()
    {
        // Decision 3: "both refunds". A refund received from V and a refund paid to C, each unapplied.
        var kernel = NewKernel(NewCustomer(), NewVendor());
        var fromVendor = new RecordVendorRefund(Id(), VendorV, Nov10, Bank, 50.00m);
        var toCustomer = new RecordCustomerRefund(Id(), CustomerC, Nov10, Bank, 40.00m);
        Run(kernel, fromVendor);
        Run(kernel, toCustomer);

        Assert.Equal(PaymentKind, Assert.Single(EntriesOf(kernel, fromVendor.CommandId)).Entry.Kind);
        Assert.Equal(PaymentKind, Assert.Single(EntriesOf(kernel, toCustomer.CommandId)).Entry.Kind);
    }

    // ---- Y74: the kind decides, also when the lines coincide ------------------------------------------------------------

    [Fact]
    public void Y74_the_two_entries_have_the_same_shape_but_their_kinds_tell_them_apart()
    {
        // [SCENARIO] Y74's premise: with the gains account 1020 the exchange entry (1200 +3.72 for C, 1020 −3.72) has the
        // shape of a payment entry (1020 +117.80, 1200 −117.80 for C), so the shape cannot tell them apart; the kinds do.
        var kernel = Y74Kernel();
        Run(kernel, Y50Receive());
        var (payment, exchange) = ReceivedEntries(kernel);

        Assert.Equal([(Bank, 117.80m, (PartyRef?)null), (Receivables, -117.80m, C)], payment.Entry.Lines.Select(l => (l.Account, l.Amount.Amount, l.Party)).ToArray());
        Assert.Equal([(Receivables, 3.72m, (PartyRef?)C), (Bank, -3.72m, null)], exchange.Entry.Lines.Select(l => (l.Account, l.Amount.Amount, l.Party)).ToArray());
        Assert.Equal((PaymentKind, ExchangeKind), (payment.Entry.Kind, exchange.Entry.Kind));
    }

    [Fact]
    public void Y74_the_payment_entrys_lines_get_the_payments_facts_only()
    {
        // [SCENARIO] Y74 payment entry: 1020 +117.80, 1200 −117.80 (C). Both lines: E9's payment.no PR-1, payment.direction
        // received, payment.amount 124.00, and E6's USD currency and rate 0.95. 1200 also party.name and payment.applied-to
        // SI-1. No settlement.* fact.
        var kernel = Y74Kernel();
        Run(kernel, Y50Receive());
        var payment = Explain(kernel, ReceivedEntries(kernel).Payment);

        var e9 = new (string, string, StreamId?)[]
        {
            (PaymentLineFacts.No, "PR-1", Pr1),
            (PaymentLineFacts.Direction, "received", Pr1),
            (PaymentLineFacts.Amount, "124.00", Pr1),
        };
        foreach (var line in payment.Lines)
        {
            Assert.Equal(e9, Facts(line.Facts, PaymentLineFacts.No, PaymentLineFacts.Direction, PaymentLineFacts.Amount));
            Assert.Contains((PostingLineFacts.Currency, Usd, (StreamId?)Pr1), Facts(line.Facts, "document."));
            Assert.Contains((PostingLineFacts.ExchangeRate, "0.95", (StreamId?)FinanceStreams.Currency(Company, Usd)), Facts(line.Facts, "document."));
            Assert.Empty(Facts(line.Facts, "settlement."));
            Assert.Equal([Family.Payment], Families(line.Facts));
        }

        var control = On(payment, Receivables);
        Assert.Equal([(PartySnapshotFacts.Name, CustomerName, (StreamId?)Pr1)], Facts(control.Facts, "party."));
        Assert.Equal([(PaymentLineFacts.AppliedTo, "SI-1", (StreamId?)PaymentStreams.OpenItem(Company, "SI-1"))], Facts(control.Facts, PaymentLineFacts.AppliedTo));
        Assert.Empty(Facts(On(payment, Bank).Facts, "party.", PaymentLineFacts.AppliedTo));
    }

    [Fact]
    public void Y74_the_exchange_entrys_lines_get_Y71s_facts_only()
    {
        // [SCENARIO] Y74 exchange entry: 1200 +3.72 (C, source 0.00 USD), 1020 −3.72. Its lines get Y71's facts only
        // (settlement.id, settlement.item PR-1 and SI-1, settlement.realized 3.72) and no payment.* or party.* fact.
        var kernel = Y74Kernel();
        Run(kernel, Y50Receive());
        var exchange = Explain(kernel, ReceivedEntries(kernel).Exchange);
        var settlement = PaymentStreams.Settlement(Company, ReceiveId);

        foreach (var line in exchange.Lines)
        {
            Assert.Empty(Facts(line.Facts, "payment."));
            Assert.Empty(Facts(line.Facts, "party."));
            Assert.Equal([Family.Settlement], Families(line.Facts));
            Assert.Equal([(SettlementFacts.Id, ReceiveId.ToString("D"), (StreamId?)settlement)], Facts(line.Facts, SettlementFacts.Id));
        }

        var gain = On(exchange, Bank);
        Assert.Equal(
            new (string, string, StreamId?)[]
            {
                (SettlementFacts.Id, ReceiveId.ToString("D"), settlement),
                (SettlementFacts.Item, "PR-1: -124.00 USD, -117.80 EUR", PaymentStreams.OpenItem(Company, "PR-1")),
                (SettlementFacts.Item, "SI-1: 124.00 USD, 114.08 EUR", PaymentStreams.OpenItem(Company, "SI-1")),
                (SettlementFacts.Realized, "3.72", settlement),
            },
            Facts(gain.Facts, "settlement."));
    }

    [Fact]
    public void Y74_with_the_bank_as_gains_account_each_line_gets_exactly_what_it_gets_when_the_accounts_differ()
    {
        // [SCENARIO] Y74 against Y50/Y71: the same command in a company whose gains account is 3510 (the lines differ) and in
        // one whose gains account is 1020 (the lines coincide). Every line of both entries gets the same facts, in the same
        // order, with the same values and sources: the coinciding accounts change nothing.
        var y50 = Y50Kernel();
        Run(y50, Y50Receive());
        var y74 = Y74Kernel();
        Run(y74, Y50Receive());

        var (y50Payment, y50Exchange) = ReceivedEntries(y50);
        var (y74Payment, y74Exchange) = ReceivedEntries(y74);

        static string[][] AllFacts(ExplainedEntry e) => [.. e.Lines.Select(l => l.Facts.Select(f => $"{f.Code}={f.Value}@{f.Source}").ToArray())];
        Assert.Equal(AllFacts(Explain(y50, y50Payment)), AllFacts(Explain(y74, y74Payment)));
        Assert.Equal(AllFacts(Explain(y50, y50Exchange)), AllFacts(Explain(y74, y74Exchange)));
    }

    [Fact]
    public void Y74_the_exchange_entrys_party_line_shows_its_stored_text_only_and_the_payments_names_the_customer()
    {
        // [SCENARIO] Y74 "Visible change" (ADR 0024): the exchange entry's 1200 line no longer gets party.name, so its text
        // in results and explain is the stored text (PR-1 SI-1); the payment's 1200 line still reads PR-1 Acme OÜ.
        var kernel = Y74Kernel();
        var result = Run(kernel, Y50Receive());
        var (payment, exchange) = ReceivedEntries(kernel);

        var explainedPayment = On(Explain(kernel, payment), Receivables);
        var explainedExchange = On(Explain(kernel, exchange), Receivables);
        Assert.Equal("PR-1 " + CustomerName, JournalLineText.Display(explainedPayment.Line, explainedPayment.Facts));
        Assert.Equal("PR-1 SI-1", JournalLineText.Display(explainedExchange.Line, explainedExchange.Facts));

        var wire = CommandResult.From(result, kernel.Catalog, TestContexts.Default);
        var entries = Assert.Single(wire.Steps).JournalEntries;
        var wirePayment = Assert.Single(entries, e => e.Lines.Any(l => l.Account == Receivables && l.Amount == -117.80m));
        var wireExchange = Assert.Single(entries, e => e.Lines.Any(l => l.Account == Receivables && l.Amount == 3.72m));
        Assert.Equal("PR-1 " + CustomerName, Assert.Single(wirePayment.Lines, l => l.Account == Receivables).Description);
        Assert.Equal("PR-1 SI-1", Assert.Single(wireExchange.Lines, l => l.Account == Receivables).Description);
        Assert.Equal((PaymentKind, ExchangeKind), (wirePayment.Kind, wireExchange.Kind));
    }

    [Fact]
    public void Y74_a_payment_made_at_a_loss_with_the_bank_as_losses_account_tells_its_two_entries_apart()
    {
        // [SCENARIO] Y74 "The same with payment.record-made V, PI-1 in USD at a loss, and realised losses account 1020":
        // payment entry 2100 +950.00 (V), 1020 −950.00 gets payment facts (made) only; the exchange entry 2100 −30.00 (V),
        // 1020 +30.00 gets settlement facts only; and each line's facts equal those of the same command with 4510.
        var kernel = MadeKernel(new SetPaymentSetup(Id(), RealizedLossesAccount: Bank));
        Run(kernel, MadePay());
        var (payment, exchange) = MadeEntries(kernel);
        Assert.Equal([(Payables, 950.00m), (Bank, -950.00m)], AccountsAndAmounts(payment.Entry));
        Assert.Equal([(Payables, -30.00m), (Bank, 30.00m)], AccountsAndAmounts(exchange.Entry));

        var explainedPayment = Explain(kernel, payment);
        var explainedExchange = Explain(kernel, exchange);

        Assert.All(explainedPayment.Lines, l => Assert.Equal([Family.Payment], Families(l.Facts)));
        Assert.Contains((PaymentLineFacts.Direction, "made", (StreamId?)Pm1), Facts(On(explainedPayment, Payables).Facts, "payment."));
        Assert.Equal([(PartySnapshotFacts.Name, VendorName, (StreamId?)Pm1)], Facts(On(explainedPayment, Payables).Facts, "party."));
        Assert.All(explainedExchange.Lines, l =>
        {
            Assert.Equal([Family.Settlement], Families(l.Facts));
            Assert.Empty(Facts(l.Facts, "party."));
        });
        Assert.Equal("-30.00", Assert.Single(On(explainedExchange, Bank).Facts, f => f.Code == SettlementFacts.Realized).Value);

        var normal = MadeKernel();
        Run(normal, MadePay());
        var (normalPayment, normalExchange) = MadeEntries(normal);
        static string[][] AllFacts(ExplainedEntry e) => [.. e.Lines.Select(l => l.Facts.Select(f => $"{f.Code}={f.Value}@{f.Source}").ToArray())];
        Assert.Equal(AllFacts(Explain(normal, normalPayment)), AllFacts(explainedPayment));
        Assert.Equal(AllFacts(Explain(normal, normalExchange)), AllFacts(explainedExchange));
    }

    [Fact]
    public void A_payment_and_its_write_off_on_the_same_two_accounts_are_told_apart_by_their_kinds()
    {
        // ADR 0044 "content is not unique": a payment and a write-off on the same two accounts. PR-1 433.98 applying SI-1 and
        // writing off the rest to 1020 (write-off losses account = bank): the write-off entry 1200 −0.02 (C), 1020 +0.02
        // gets WO12's facts and no payment facts; the payment entry gets payment facts and no settlement facts.
        var kernel = NewKernel(NewCustomer(), new SetPaymentSetup(Id(), WriteOffTolerance: 1.00m, WriteOffGainsAccount: Bank, WriteOffLossesAccount: Bank), V1Invoice());
        var receive = Receive(433.98m, applications: [ApplyAndWriteOff("SI-1")]);
        Run(kernel, receive);

        var payment = EntryOf(kernel, receive.CommandId, e => Has(e, Receivables, -433.98m));
        var writeOff = EntryOf(kernel, receive.CommandId, e => Has(e, Receivables, -0.02m));
        Assert.Equal((PaymentKind, WriteOffKind), (payment.Entry.Kind, writeOff.Entry.Kind));
        Assert.Equal([(Receivables, -0.02m), (Bank, 0.02m)], AccountsAndAmounts(writeOff.Entry));

        Assert.All(Explain(kernel, payment).Lines, l => Assert.Equal([Family.Payment], Families(l.Facts)));
        var explainedWriteOff = Explain(kernel, writeOff);
        Assert.All(explainedWriteOff.Lines, l =>
        {
            Assert.DoesNotContain(Family.Payment, Families(l.Facts));
            Assert.DoesNotContain(Family.Reversal, Families(l.Facts));
            Assert.Empty(Facts(l.Facts, "party."));
        });
        var bankLine = On(explainedWriteOff, Bank);
        Assert.Equal("0.02", Assert.Single(bankLine.Facts, f => f.Code == SettlementFacts.WrittenOff).Value);
        Assert.Equal(receive.CommandId.ToString("D"), Assert.Single(bankLine.Facts, f => f.Code == SettlementFacts.Id).Value);
    }

    // ---- Y76: the reversals keep their kinds ---------------------------------------------------------------------------

    [Fact]
    public void Y76_unapplying_Y74s_settlement_reverses_the_exchange_entry_with_its_kind_and_reversal_of_the_settlement_only()
    {
        // [SCENARIO] Y76: Y74 committed; settlement.unapply on 21 Nov. The reversing exchange entry has kind
        // payments.exchange-difference and each line gets only reversal.of = the settlement id (E12).
        var kernel = Y74Kernel();
        Run(kernel, Y50Receive());
        var unapply = Unapply(ReceiveId, Nov21);
        Run(kernel, unapply);

        var reversal = Assert.Single(EntriesOf(kernel, unapply.CommandId));
        Assert.Equal([(Receivables, -3.72m), (Bank, 3.72m)], AccountsAndAmounts(reversal.Entry));
        Assert.Equal(ExchangeKind, reversal.Entry.Kind);

        var explained = Explain(kernel, reversal);
        Assert.All(explained.Lines, line =>
        {
            Assert.Equal([(PostingLineFacts.ReversalOf, ReceiveId.ToString("D"), (StreamId?)PaymentStreams.Settlement(Company, ReceiveId))], Facts(line.Facts, PostingLineFacts.ReversalOf));
            Assert.Equal([Family.Reversal], Families(line.Facts));
            Assert.Empty(Facts(line.Facts, "party."));
        });
    }

    [Fact]
    public void Y76_then_reversing_PR_1_reverses_the_payment_entry_with_its_kind_and_reversal_of_PR_1_only()
    {
        // [SCENARIO] Y76: then payment.reverse PR-1 on 21 Nov. The reversing payment entry has kind payments.payment, and
        // each line gets only reversal.of PR-1 (E11), with no payment.no and no settlement.* facts.
        var kernel = Y74Kernel();
        Run(kernel, Y50Receive());
        Run(kernel, Unapply(ReceiveId, Nov21));
        var reverse = new ReversePayment(Id(), "PR-1", Nov21);
        Run(kernel, reverse);

        var reversal = Assert.Single(EntriesOf(kernel, reverse.CommandId));
        Assert.Equal([(Bank, -117.80m), (Receivables, 117.80m)], AccountsAndAmounts(reversal.Entry));
        Assert.Equal(PaymentKind, reversal.Entry.Kind);

        var explained = Explain(kernel, reversal);
        Assert.All(explained.Lines, line =>
        {
            Assert.Equal([(PostingLineFacts.ReversalOf, "PR-1", (StreamId?)Pr1)], Facts(line.Facts, PostingLineFacts.ReversalOf));
            Assert.Empty(Facts(line.Facts, PaymentLineFacts.No));
            Assert.Equal([Family.Reversal], Families(line.Facts));
        });
    }

    [Fact]
    public void Y76_a_reversed_write_off_keeps_its_kind_and_cites_the_settlement()
    {
        // Decision 3 "Reversals keep the kind" and decision 4's table (SettlementUnapplied: reversal.of the settlement) for
        // a write-off: WO10's reversing entry is a write-off whose lines cite the write-off's settlement only.
        var kernel = NewKernel(NewCustomer(), WriteOffSetup(), V1Invoice(), ReceiveFor(433.98m, Apply("SI-1")));
        var writeOff = WriteOff("SI-1", Nov12);
        Run(kernel, writeOff);
        var unapply = Unapply(writeOff.CommandId, Nov13);
        Run(kernel, unapply);

        var reversal = Assert.Single(EntriesOf(kernel, unapply.CommandId));
        Assert.Equal(WriteOffKind, reversal.Entry.Kind);
        Assert.All(Explain(kernel, reversal).Lines, line =>
        {
            Assert.Equal([Family.Reversal], Families(line.Facts));
            Assert.Equal(writeOff.CommandId.ToString("D"), Assert.Single(line.Facts, f => f.Code == PostingLineFacts.ReversalOf).Value);
        });
    }

    // ---- Y77: simulate equals commit ---------------------------------------------------------------------------------

    [Fact]
    public void Y77_the_simulation_of_Y74_shows_both_kinds_and_the_lines_and_texts_execute_returns_and_the_kernel_stores()
    {
        // [SCENARIO] Y77: simulate Y74, then execute it. The simulation shows the two entries with kind payments.payment and
        // payments.exchange-difference and the same lines and line texts (ADR 0024) as the execution returns and the
        // kernel stores; the simulation writes nothing; a retry with the same command id is a duplicate and posts no
        // third entry.
        var kernel = Y74Kernel();
        var command = Y50Receive();
        var journalBefore = kernel.Journal.Count;
        var logBefore = kernel.Log.Count;

        var simulated = kernel.Simulate(TestContexts.Default, CommandPlan.Of(command));

        Assert.True(simulated.Succeeded, Json(simulated.Errors));
        Assert.Equal((journalBefore, logBefore), (kernel.Journal.Count, kernel.Log.Count));
        Assert.Equal([ExchangeKind, PaymentKind], simulated.JournalEntries.Select(e => e.Kind).Order(StringComparer.Ordinal).ToArray());
        var simulatedWire = Assert.Single(CommandResult.From(simulated, kernel.Catalog, TestContexts.Default).Steps).JournalEntries;
        Assert.Equal([ExchangeKind, PaymentKind], simulatedWire.Select(e => e.Kind).Order(StringComparer.Ordinal).ToArray());

        var executed = Run(kernel, command);
        var executedWire = Assert.Single(CommandResult.From(executed, kernel.Catalog, TestContexts.Default).Steps).JournalEntries;

        Assert.Equal(Json(simulatedWire), Json(executedWire));
        var stored = EntriesOf(kernel, ReceiveId).Select(p => p.Entry).ToArray();
        Assert.Equal(executed.JournalEntries.Select(e => e.Kind).ToArray(), stored.Select(e => e.Kind).ToArray());
        Assert.Equal(executed.JournalEntries.Select(Shape).ToArray(), stored.Select(Shape).ToArray());
        Assert.Equal(simulated.JournalEntries.Select(e => (e.Kind, Shape(e).Length)).ToArray(), stored.Select(e => (e.Kind, Shape(e).Length)).ToArray());

        var retry = kernel.Execute(TestContexts.Default, CommandPlan.Of(command));
        Assert.True(retry.Duplicate);
        Assert.Equal(2, EntriesOf(kernel, ReceiveId).Length);
    }

    [Fact]
    public void JournalEntryOutcome_carries_the_entrys_kind()
    {
        // Decision 6: JournalEntryOutcome (simulate and execute results over REST and MCP) gains an optional kind.
        var kernel = Y74Kernel();
        Run(kernel, Y50Receive());
        var (payment, exchange) = ReceivedEntries(kernel);

        Assert.Equal(PaymentKind, JournalEntryOutcome.From(payment.Entry).Kind);
        Assert.Equal(ExchangeKind, JournalEntryOutcome.From(exchange.Entry, null, null).Kind);
        var invoice = Assert.Single(kernel.Journal, e => e.Entry.DocumentNo == "SI-1");
        Assert.Null(JournalEntryOutcome.From(invoice.Entry).Kind);
    }

    // ---- decision 4: the kind alone decides --------------------------------------------------------------------------

    [Fact]
    public void Decision_4_the_kind_alone_decides_which_facts_an_entry_gets_not_its_lines()
    {
        // [SCENARIO] Decision 4 "Which explainer. The kind alone decides which facts an entry can get, and the line shape
        // is not checked": Y50's exchange entry (1200 / 3510, not a payment's shape) rebuilt with kind payments.payment gets
        // the payment's facts and no settlement facts; Y50's payment entry rebuilt as an exchange difference gets the
        // settlement's facts and no payment facts.
        var kernel = Y50Kernel();
        Run(kernel, Y50Receive());
        var (payment, exchange) = ReceivedEntries(kernel);

        var exchangeAsPayment = ExplainDirectly(kernel, WithKind(exchange, PaymentKind));
        var paymentAsExchange = ExplainDirectly(kernel, WithKind(payment, ExchangeKind));

        Assert.All(exchangeAsPayment, facts =>
        {
            Assert.Equal([Family.Payment], Families(facts));
            Assert.Contains((PaymentLineFacts.No, "PR-1", (StreamId?)Pr1), Facts(facts, PaymentLineFacts.No));
        });
        Assert.All(paymentAsExchange, facts =>
        {
            Assert.Equal([Family.Settlement], Families(facts));
            Assert.Contains((SettlementFacts.Id, ReceiveId.ToString("D"), (StreamId?)PaymentStreams.Settlement(Company, ReceiveId)), Facts(facts, SettlementFacts.Id));
        });
    }

    [Theory]
    [InlineData("payments.other")]
    [InlineData("sales.invoice")]
    [InlineData("test.payment")]
    public void Decision_4_an_entry_with_a_kind_not_in_the_table_gets_no_payments_facts(string kind)
    {
        // [SCENARIO] Decision 4 "Other kinds. An entry with a kind not in this table gets no payments facts", although its
        // lines are exactly a payment's and its command recorded the payment.
        var kernel = Y50Kernel();
        Run(kernel, Y50Receive());
        var (payment, exchange) = ReceivedEntries(kernel);

        foreach (var entry in new[] { payment, exchange })
        {
            Assert.All(ExplainDirectly(kernel, WithKind(entry, kind)), facts =>
            {
                Assert.Empty(Families(facts));
                Assert.DoesNotContain(facts, FromPayments);
            });
        }
    }

    [Fact]
    public void Decision_4_the_event_is_the_one_with_the_entrys_document_number()
    {
        // [SCENARIO] Decision 4 "Which event. The event that supplies the facts is the one in the same command with the
        // entry's document number": the same entries with another number find no event and get no payments facts.
        var kernel = Y50Kernel();
        Run(kernel, Y50Receive());
        var (payment, exchange) = ReceivedEntries(kernel);

        Assert.All(ExplainDirectly(kernel, WithKind(payment, PaymentKind, documentNo: "PR-9")), facts => Assert.Empty(Families(facts)));
        Assert.All(ExplainDirectly(kernel, WithKind(exchange, ExchangeKind, documentNo: "PR-9")), facts => Assert.Empty(Families(facts)));
        Assert.All(ExplainDirectly(kernel, payment), facts => Assert.Equal([Family.Payment], Families(facts)));
    }

    // ---- Y75: entries without a kind keep today's rules -----------------------------------------------------------------

    [Fact]
    public void Y75_Y11s_payment_entry_without_a_kind_gets_E9s_facts_by_its_shape()
    {
        // [SCENARIO] Y75: Y11's payment entry PR-1 as committed before this change (kind null) gets what E9 says, found by
        // the shape rules: exactly the facts the same entry gets with its kind.
        var kernel = NewKernel(NewCustomer(), V1Invoice());
        var receive = ReceiveFor(434.00m, Apply("SI-1"));
        Run(kernel, receive);
        var entry = Assert.Single(EntriesOf(kernel, receive.CommandId));

        var old = ExplainDirectly(kernel, WithKind(entry, null));

        Assert.All(old, facts => Assert.Contains((PaymentLineFacts.No, "PR-1", (StreamId?)Pr1), Facts(facts, PaymentLineFacts.No)));
        Assert.Contains((PaymentLineFacts.AppliedTo, "SI-1", (StreamId?)PaymentStreams.OpenItem(Company, "SI-1")), Facts(old[1], PaymentLineFacts.AppliedTo));
        Assert.Equal(
            ExplainDirectly(kernel, WithKind(entry, PaymentKind)).Select(f => Facts(f)).ToArray(),
            old.Select(f => Facts(f)).ToArray());
    }

    [Fact]
    public void Y75_Y50s_payment_and_exchange_entries_without_a_kind_get_E9_and_Y71s_facts_by_their_shapes()
    {
        // [SCENARIO] Y75: Y50's payment and exchange entries without a kind get what E9 and Y71 say today.
        var kernel = Y50Kernel();
        Run(kernel, Y50Receive());
        var (payment, exchange) = ReceivedEntries(kernel);

        var oldPayment = ExplainDirectly(kernel, WithKind(payment, null));
        var oldExchange = ExplainDirectly(kernel, WithKind(exchange, null));

        Assert.All(oldPayment, facts => Assert.Equal([Family.Payment], Families(facts)));
        Assert.All(oldExchange, facts => Assert.Equal([Family.Settlement], Families(facts)));
        var gainIndex = exchange.Entry.Lines.ToList().FindIndex(l => l.Account == Gains);
        Assert.Equal("3.72", Assert.Single(oldExchange[gainIndex], f => f.Code == SettlementFacts.Realized).Value);
        Assert.Equal(ExplainDirectly(kernel, payment).Select(f => Facts(f)).ToArray(), oldPayment.Select(f => Facts(f)).ToArray());
        Assert.Equal(ExplainDirectly(kernel, exchange).Select(f => Facts(f)).ToArray(), oldExchange.Select(f => Facts(f)).ToArray());
    }

    [Fact]
    public void Y75_in_the_Y74_layout_without_kinds_the_exchange_entry_still_gets_both_sets_of_facts()
    {
        // [SCENARIO] Y75 known limit (decision 5): "In the Y74 layout without kinds, the exchange entry's lines still get
        // both sets of facts." With its kind it gets the settlement's only (Y74).
        var kernel = Y74Kernel();
        Run(kernel, Y50Receive());
        var exchange = ReceivedEntries(kernel).Exchange;

        Assert.All(ExplainDirectly(kernel, WithKind(exchange, null)), facts =>
            Assert.Equal([Family.Payment, Family.Settlement], Families(facts)));
        Assert.All(ExplainDirectly(kernel, exchange), facts => Assert.Equal([Family.Settlement], Families(facts)));
    }

    [Fact]
    public void Y75_Y54s_reversing_exchange_entry_without_a_kind_gets_reversal_of_the_settlement_on_every_line()
    {
        // [SCENARIO] Y75: Y54's reversing entry (settlement.unapply) without a kind gets reversal.of the settlement on every
        // line, as today.
        var kernel = Y50Kernel();
        Run(kernel, Y50Receive());
        var unapply = Unapply(ReceiveId, Nov21);
        Run(kernel, unapply);
        var reversal = Assert.Single(EntriesOf(kernel, unapply.CommandId));

        Assert.All(ExplainDirectly(kernel, WithKind(reversal, null)), facts =>
        {
            Assert.Equal([(PostingLineFacts.ReversalOf, ReceiveId.ToString("D"), (StreamId?)PaymentStreams.Settlement(Company, ReceiveId))], Facts(facts, PostingLineFacts.ReversalOf));
            Assert.Equal([Family.Reversal], Families(facts));
        });
    }

    [Fact]
    public void Y75_Y47s_reversing_entry_without_a_kind_gets_reversal_of_the_payment_by_its_document_number()
    {
        // Decision 5 "PaymentReversed. Today's rule: the entry has the payment's document number."
        var kernel = NewKernel(NewCustomer());
        Run(kernel, Receive(434.00m));
        var reverse = new ReversePayment(Id(), "PR-1", Nov11);
        Run(kernel, reverse);
        var reversal = Assert.Single(EntriesOf(kernel, reverse.CommandId));

        Assert.All(ExplainDirectly(kernel, WithKind(reversal, null)), facts =>
            Assert.Equal([(PostingLineFacts.ReversalOf, "PR-1", (StreamId?)Pr1)], Facts(facts, PostingLineFacts.ReversalOf)));
    }
}
