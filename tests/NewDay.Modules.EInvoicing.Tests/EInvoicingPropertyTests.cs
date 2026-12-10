using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;
using static NewDay.Modules.EInvoicing.Tests.EInvoicingTestData;

namespace NewDay.Modules.EInvoicing.Tests;

/// <summary>The spec's invariants (property-tested): model = posting, never half-sent, exactly once per file and number, replay.</summary>
public sealed class EInvoicingPropertyTests
{
    private static readonly string[] SaleCategories =
        [EstonianTaxCategories.Standard, EstonianTaxCategories.Reduced9, EstonianTaxCategories.Zero, EstonianTaxCategories.EuServices];

    private static readonly Gen<SalesLine> SaleLine =
        Gen.Select(Gen.Int[1, 10_000], Gen.Int[0, 1_000_000], Gen.OneOf(SaleCategories), Gen.Int[0, 999], (q, p, category, n) =>
            Line(q / 100m, p / 100m, "Item " + n.ToString(System.Globalization.CultureInfo.InvariantCulture), category));

    [Fact]
    public void Model_equals_posting_for_random_invoices_and_breaks_no_rule()
    {
        // [INVARIANT] Model = posting: lines, VAT breakdown and totals of the e-invoice equal the posted event's, and
        // EInvoiceRules.Check finds nothing (our own postings always pass, including per-line rounding, BR-CO-17).
        Gen.Select(SaleLine, SaleLine.Array[0, 29], (first, rest) => (SalesLine[])[first, .. rest])
            .Where(lines => lines.Any(l => l.Quantity * l.UnitPrice >= 0.01m))
            .Sample(
                lines =>
                {
                    var kernel = NewKernel(null, SetUp());
                    var posted = OneEvent<SalesInvoicePosted>(RunOk(kernel, new PostSalesInvoice(Id(), CustomerC, Nov5, lines)));
                    var model = OneEvent<EInvoiceSendRequested>(RunOk(kernel, Send(posted.No))).Invoice;

                    Assert.Equal(posted.Lines.Count, model.Lines.Count);
                    foreach (var (line, postedLine) in model.Lines.Zip(posted.Lines))
                    {
                        Assert.Equal((postedLine.Description, postedLine.Quantity, postedLine.UnitPrice, postedLine.Amount, postedLine.TaxRate), (line.ItemName, line.Quantity, line.NetPrice, line.NetAmount, line.Vat.Rate));
                    }

                    Assert.Equal((posted.Net, posted.Net, posted.Tax, posted.Total, posted.Total), (model.Totals.LineNetTotal, model.Totals.TaxExclusive, model.Totals.TaxTotal, model.Totals.TaxInclusive, model.Totals.Payable));
                    foreach (var group in model.Lines.Select((l, i) => (l.Vat, Posted: posted.Lines[i])).GroupBy(x => (x.Vat.Code, x.Vat.Rate)))
                    {
                        var breakdown = Assert.Single(model.VatBreakdown, b => b.CategoryCode == group.Key.Code && b.Rate == group.Key.Rate);
                        Assert.Equal(group.Sum(x => x.Posted.Amount), breakdown.TaxableAmount);
                        Assert.Equal(group.Sum(x => x.Posted.TaxAmount), breakdown.TaxAmount);
                    }

                    Assert.Empty(EInvoiceRules.Check(model));
                },
                iter: 25,
                threads: 1);
    }

    private static readonly Gen<Command> OutboundCommand = Gen.OneOf(
        Gen.Select(Gen.OneOf<string?>(null, "again", " "), Gen.OneOf("SI-1", "SI-2"), (reason, no) => (Command)Send(no, reason: reason)),
        Gen.Select(Gen.Int[1, 4], Gen.OneOf("SI-1", "SI-2"), (attempt, no) => (Command)new RecordEInvoiceSent(Id(), Si, no, attempt, new string('b', 64), 10, no + ".json", "msg-" + no + "-" + attempt.ToString(System.Globalization.CultureInfo.InvariantCulture))),
        Gen.Select(Gen.Int[1, 4], Gen.OneOf("SI-1", "SI-2"), (attempt, no) => (Command)new RecordEInvoiceSendFailure(Id(), Si, no, attempt, EInvoiceErrors.ChannelRejected, "No.")),
        Gen.Select(Gen.Int[1, 4], Gen.OneOf("SI-1", "SI-2"), Gen.OneOf(EInvoiceDeliveryState.Delivered, EInvoiceDeliveryState.ReceiverRejected), (attempt, no, status) =>
            (Command)new RecordEInvoiceDeliveryStatus(Id(), Si, no, attempt, status, status == EInvoiceDeliveryState.ReceiverRejected ? "Wrong buyer" : null)));

    [Fact]
    public void Never_half_sent_attempts_are_gapless_one_pending_at_most_and_each_ends_once()
    {
        // [INVARIANT] Never half-sent; simulate equals commit; replay rebuilds identical state (KernelProperties.Check).
        // SI-2 to Beta AS (no address) is always refused, so it never gets an outbound stream.
        KernelProperties.Check(
            () => NewKernel(null, SetUp(), Si1(), NewCustomerB(), new PostSalesInvoice(Id(), CustomerB, Nov5, [Line(1m, 10m)])),
            OutboundCommand,
            kernel =>
            {
                Assert.Null(OutboundState(kernel, "SI-2"));
                if (OutboundState(kernel) is not { } state)
                {
                    Assert.Empty(Logged<EInvoiceSendRequested>(kernel));
                    return;
                }

                Assert.Equal(Enumerable.Range(1, state.Attempts.Count), state.Attempts.Select(a => a.Attempt));
                Assert.True(state.Attempts.Count(a => a.Status == OutboundEInvoiceStatus.Requested) <= 1);
                Assert.All(state.Attempts.SkipLast(1), a => Assert.NotEqual(OutboundEInvoiceStatus.Requested, a.Status));
                Assert.Equal(state.Attempts.Count, Logged<EInvoiceSendRequested>(kernel).Count);
                foreach (var attempt in state.Attempts)
                {
                    var endings = Logged<EInvoiceSent>(kernel).Count(e => e.Attempt == attempt.Attempt) + Logged<EInvoiceSendFailed>(kernel).Count(e => e.Attempt == attempt.Attempt);
                    Assert.True(endings <= 1, $"Attempt {attempt.Attempt} ended {endings} times.");
                    Assert.Equal(attempt.Status == OutboundEInvoiceStatus.Requested ? 0 : 1, endings);
                    Assert.True(attempt.Attempt == 1 || !string.IsNullOrWhiteSpace(attempt.Reason), "Every resend has a reason.");
                }

                Assert.Equal(state.Attempts[^1].Status, state.Status);
            },
            iterations: 60,
            maxLength: 12);
    }

    private static readonly string[] Numbers = ["A-1", "A-2", " a-1 "];

    private static readonly Guid[] InboundIds = [.. Enumerable.Range(1, 6).Select(i => new Guid($"00000000-0000-4000-8000-0000000ed1{i:D2}"))];

    private static readonly Gen<Command> InboundCommand = Gen.OneOf(
        Gen.Select(Gen.Int[0, 5], Gen.Int[0, 2], Gen.Bool, (id, number, matched) =>
            (Command)Receive(D1(Numbers[number]), InboundIds[id], matched ? VendorV : null, messageId: "m-" + id.ToString(System.Globalization.CultureInfo.InvariantCulture))),
        Gen.Select(Gen.Int[0, 5], id => (Command)new DiscardInboundEInvoice(Id(), InboundIds[id], "Not ours")),
        Gen.Select(Gen.Int[0, 5], id => (Command)new ReopenInboundEInvoice(Id(), InboundIds[id], "Ours after all")),
        Gen.Select(Gen.Int[0, 5], id => (Command)new AssignInboundEInvoiceVendor(Id(), InboundIds[id], VendorV)),
        Gen.Select(Gen.Int[0, 5], Gen.Int[0, 2], (id, number) => (Command)BookD1(InboundIds[id], number: Numbers[number])));

    [Fact]
    public void Open_inbound_e_invoices_are_unique_per_file_and_per_seller_number_and_conversions_match_postings()
    {
        // [INVARIANT] Exactly once per file and per number (command level), replay, simulate equals commit.
        KernelProperties.Check(
            () => NewKernel(null, SetUp()),
            InboundCommand,
            kernel =>
            {
                var states = InboundIds.Select(id => InboundState(kernel, id)).OfType<InboundEInvoiceState>().ToArray();
                Assert.Equal(states.Length, states.Select(s => s.Received.ContentSha256).Distinct(StringComparer.Ordinal).Count());
                var open = states.Where(s => s.Status != InboundEInvoiceStatus.Discarded).ToArray();
                Assert.Equal(open.Length, open.Select(s => s.Received.Invoice!.Number.Trim().ToUpperInvariant()).Distinct(StringComparer.Ordinal).Count());
                foreach (var converted in states.Where(s => s.Status == InboundEInvoiceStatus.Converted))
                {
                    var posting = Assert.Single(Logged<PurchaseInvoicePosted>(kernel), p => p.InboundEInvoiceId == converted.InboundId);
                    Assert.Equal(posting.No, converted.PurchaseInvoiceNo);
                    Assert.Equal(converted.Received.Invoice!.Totals.Payable, posting.Total);
                }

                Assert.Equal(states.Count(s => s.Status == InboundEInvoiceStatus.Converted), Logged<PurchaseInvoicePosted>(kernel).Count);
            },
            iterations: 60,
            maxLength: 14);
    }

    [Fact]
    public void Polling_any_listing_in_any_order_records_each_number_once()
    {
        // [INVARIANT] Exactly once per file and per number through the worker: the channel lists messages again and
        // again, the same bytes under two message ids, and two files of the same number; whatever the order, each
        // number is received once and every other listing is AlreadyReceived, DuplicateFile or DuplicateNumber.
        var messages = Gen.Select(Gen.Int[0, 2], Gen.Int[0, 1], Gen.Int[0, 1], (number, variant, copy) => (Number: number, Variant: variant, Copy: copy)).Array[1, 12];
        var batches = Gen.Select(messages, Gen.Int[1, 4], (m, b) => (Messages: m, Batches: b));

        batches.Sample(
            sample =>
            {
                var rig = EInvoicingRig.Create(SetUp());
                var outcomes = new List<EInvoiceOutcome>();
                var perBatch = (sample.Messages.Length + sample.Batches - 1) / sample.Batches;
                foreach (var batch in sample.Messages.Chunk(perBatch))
                {
                    foreach (var (number, variant, copy) in batch)
                    {
                        var id = $"n{number}-v{variant}-c{copy}";
                        if (rig.Channel.Inbox.All(m => m.MessageId != id))
                        {
                            rig.Channel.Inbox.Add(new EInvoiceInboundMessage(id, Bytes(D1("B-" + number.ToString(System.Globalization.CultureInfo.InvariantCulture)), $"v{variant}"), null));
                        }
                    }

                    outcomes.AddRange(rig.Inbound.PollAsync(Company, Ct).GetAwaiter().GetResult());
                    rig.Clock.Advance(TimeSpan.FromMinutes(3));
                }

                var received = Logged<EInvoiceReceived>(rig.Kernel);
                Assert.Equal(sample.Messages.Select(m => m.Number).Distinct().Count(), received.Count);
                Assert.Equal(received.Count, received.Select(r => r.Invoice!.Number).Distinct(StringComparer.Ordinal).Count());
                Assert.All(outcomes, o => Assert.Contains(o.Kind, new[] { EInvoiceOutcomeKind.Received, EInvoiceOutcomeKind.AlreadyReceived, EInvoiceOutcomeKind.DuplicateFile, EInvoiceOutcomeKind.DuplicateNumber }));
                Assert.Equal(received.Count, outcomes.Count(o => o.Kind == EInvoiceOutcomeKind.Received));
                ReplayAssert.RebuildsIdenticalState(rig.Kernel);
            },
            iter: 25,
            threads: 1);
    }

    [Fact]
    public async Task Retrying_the_whole_outbound_flow_from_the_log_changes_nothing()
    {
        // [INVARIANT] Idempotent retries: delivering the whole log to the outbound worker again records nothing new and
        // calls the channel no more.
        var rig = EInvoicingRig.Create(SetUp(autoSend: true), Si1(), Si1() with { CommandId = Id() });
        await rig.RenderFromAsync();
        var start = 0;
        for (var round = 0; round < 3; round++)
        {
            var count = rig.Kernel.Log.Count;
            await rig.DeliverFromAsync(start);
            start = count;
        }

        var log = rig.Kernel.Log.Count;
        var sends = rig.Channel.Sends.Count;
        await rig.DeliverFromAsync(0);

        Assert.Equal(log, rig.Kernel.Log.Count);
        Assert.Equal(sends, rig.Channel.Sends.Count);
        Assert.Equal(2, Logged<EInvoiceSent>(rig.Kernel).Count);
        Assert.Equal(2, sends);
    }
}
