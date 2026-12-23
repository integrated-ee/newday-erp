using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Documents;
using static NewDay.Modules.EInvoicing.Tests.EInvoicingTestData;
using static NewDay.Modules.EInvoicing.Tests.SeamKit;

namespace NewDay.Modules.EInvoicing.Tests;

/// <summary>
/// docs/specs/e-invoice-channel-seams.md, scenarios 3 (ES20, ES22–ES29h) and decisions 10–13: what cannot be sent now waits
/// in a table and the subscriber goes on; after 24 hours it is given up where somebody sees it. "Round" is
/// <see cref="EInvoiceDeliveries.RetryDueAsync"/>, the clock is moved by hand, and T is the first failure.
/// </summary>
public sealed class SendWaitTests
{
    private static readonly DateTimeOffset T = Start;

    private const string ChannelUnavailable = EInvoiceErrors.ChannelUnavailable;

    private static TimeSpan Minutes(double minutes) => TimeSpan.FromMinutes(minutes);

    /// <summary>Auto-send on and SI-1 posted to C, who is on the operator's list; the register was never synced.</summary>
    private static (SendRig Rig, RegisterChannel Channel) PostedBeforeTheFirstSync()
    {
        var clock = new TestClock(T);
        var kernel = NewCompanyKernel(clock, SetUp(autoSend: true), Customer(Buyer1, "Acme", "10000001", country: Home), InvoiceTo(Buyer1));
        var channel = new RegisterChannel(clock) { Listed = ["10000001"] };
        return (new SendRig(kernel, clock, channel), channel);
    }

    /// <summary><paramref name="count"/> invoices posted without auto-send, each requested by a person, on a channel without a register.</summary>
    private static SendRig Requested(int count, EInvoiceWorkerOptions? options = null, DateTimeOffset? at = null, EInvoiceProviderSet? providers = null)
    {
        var clock = new TestClock(at ?? T);
        var kernel = NewCompanyKernel(clock, SetUp(), Customer(Buyer1, "Acme", "10000001", country: Home));
        for (var i = 1; i <= count; i++)
        {
            Given(kernel, Person, InvoiceTo(Buyer1), Send(Number(i)));
        }

        return new SendRig(kernel, clock, new SeamChannel(clock), options, providers);
    }

    private static string Number(int number) => "SI-" + number.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static OutboundEInvoiceStatus? Status(SendRig rig, string number) => OutboundState(rig.Kernel, number)?.Status;

    // ---- An automatic send that waits for the first copy (ES20, ES22–ES24) -----------------------------------------------

    [Fact]
    public async Task ES20_before_the_first_sync_a_posting_waits_and_the_subscriber_goes_on()
    {
        // [SCENARIO] ES20
        var (rig, channel) = PostedBeforeTheFirstSync();
        var posting = Posting(rig.Kernel);
        var logged = rig.Kernel.Log.Count;

        var outcome = await rig.DeliverAsync(posting);

        Assert.Equal((EInvoiceOutcomeKind.Waiting, Si, "SI-1"), (outcome.Kind, outcome.DocumentType, outcome.DocumentNo));
        Assert.Empty(channel.Calls);
        Assert.Equal(0, channel.Lists);
        Assert.Equal(logged, rig.Kernel.Log.Count);
        var row = Assert.Single(await rig.RowsAsync());
        Assert.Equal((Tenant, posting.Stream, posting.Version, T, T + Minutes(1), 1), (row.Tenant, row.Stream, row.Version, row.FirstFailureAt, row.NextAt, row.Failures));

        // The next event of the log is not held up: a posting made with auto-send off.
        RunOk(rig.Kernel, SetUp());
        RunOk(rig.Kernel, InvoiceTo(Buyer1));
        Assert.Equal(EInvoiceOutcomeKind.Ignored, (await rig.DeliverAsync(Posting(rig.Kernel, "SI-2"))).Kind);
    }

    [Fact]
    public async Task ES22_a_posting_waits_for_the_first_copy_as_long_as_it_takes_and_is_then_sent_once()
    {
        // [SCENARIO] ES22: another instance's first sync takes three hours. The tries follow the pauses of ES29: each
        // further one is 1, 2, 4, 8 and then 15 minutes after the one before.
        var (rig, channel) = PostedBeforeTheFirstSync();
        var posting = Posting(rig.Kernel);
        await rig.DeliverAsync(posting);

        var waiting = await rig.RoundsUntilAsync(T + Minutes(180));

        Assert.Equal([1, 3, 7, 15, 30, 45, 60, 75, 90, 105, 120, 135, 150, 165, 180], waiting.Select(w => (w.At - T).TotalMinutes));
        Assert.All(waiting, w => Assert.Equal((EInvoiceOutcomeKind.Waiting, "SI-1"), (w.Outcome.Kind, w.Outcome.DocumentNo)));
        Assert.Equal((T, 16), ((await rig.RowAsync(posting))!.FirstFailureAt, (await rig.RowAsync(posting))!.Failures));

        Assert.Equal(EInvoiceRegisterSyncKind.Completed, (await new EInvoiceRegisterSync(rig.Receivers, rig.Clock).RunAsync(channel, Ct)).Kind);
        var after = await rig.RoundsUntilAsync(T + Minutes(195));

        Assert.Equal((T + Minutes(195), EInvoiceOutcomeKind.Requested), (Assert.Single(after).At, after[0].Outcome.Kind));
        var request = Request(rig.Kernel);
        Assert.Equal(EInvoiceOutboundWorker.AutoSendCommandId(Tenant, posting), request.CommandId);
        Assert.Empty(await rig.RowsAsync());
        Assert.Equal(EInvoiceOutcomeKind.Sent, (await rig.DeliverAsync(request)).Kind);
        Assert.Empty(await rig.RoundsUntilAsync(T + Minutes(300)));
        Assert.Equal(["SI-1"], channel.SentNumbers);
        Assert.Empty(channel.Checks);
    }

    [Fact]
    public async Task ES23_after_24_hours_without_a_copy_the_document_shows_why_it_was_not_sent()
    {
        // [SCENARIO] ES23: the refusal names the last sync's error, not the first one's.
        var (rig, channel) = PostedBeforeTheFirstSync();
        var sync = new EInvoiceRegisterSync(rig.Receivers, rig.Clock);
        channel.ListFault = () => new EInvoiceChannelUnavailableException("connection refused");
        await sync.RunAsync(channel, Ct);
        await rig.DeliverAsync(Posting(rig.Kernel));
        await rig.RoundsUntilAsync(T + TimeSpan.FromHours(20));
        channel.ListFault = () => new EInvoiceChannelUnavailableException("timeout after 120 s");
        await sync.RunAsync(channel, Ct);

        var waiting = await rig.RoundsUntilAsync(T + TimeSpan.FromHours(24) - Minutes(1));

        Assert.All(waiting, w => Assert.Equal(EInvoiceOutcomeKind.Waiting, w.Outcome.Kind));
        Assert.Empty(Logged<EInvoiceAutoSendRefused>(rig.Kernel));
        Assert.Single(await rig.RowsAsync());

        var given = await rig.RoundsUntilAsync(T + TimeSpan.FromHours(24) + Minutes(15));

        Assert.Equal((EInvoiceOutcomeKind.AutoSendRefused, "SI-1"), (Assert.Single(given).Outcome.Kind, given[0].Outcome.DocumentNo));
        var refused = Assert.Single(Logged<EInvoiceAutoSendRefused>(rig.Kernel));
        var problem = Assert.Single(refused.Problems);
        Assert.Equal((Si, "SI-1", ReceiverCheckUnavailable), (refused.DocumentType, refused.DocumentNo, problem.Code));
        Assert.Contains("timeout after 120 s", problem.Message, StringComparison.Ordinal);
        Assert.Equal("refused", (await ViewAsync(rig.Kernel)).Status);
        Assert.Empty(await rig.RowsAsync());
        Assert.Empty(channel.Calls);

        // A person can send it without giving a reason (N35), and without a warning.
        var byHand = RunOk(rig.Kernel, Send());
        Assert.Empty(byHand.Warnings);
        Assert.Equal(1, OneEvent<EInvoiceSendRequested>(byHand).Attempt);
    }

    [Fact]
    public async Task ES23_the_24_hours_count_from_the_first_failure_not_from_the_posting()
    {
        // [SCENARIO] Decision 14: a server that was itself off for two days still sends. The posting is two days old when
        // the subscriber gets it, and has 24 hours from then.
        var (rig, channel) = PostedBeforeTheFirstSync();
        rig.Clock.Now = T + TimeSpan.FromDays(2);

        Assert.Equal(EInvoiceOutcomeKind.Waiting, (await rig.DeliverAsync(Posting(rig.Kernel))).Kind);
        var waiting = await rig.RoundsUntilAsync(T + TimeSpan.FromDays(2) + TimeSpan.FromHours(23));
        Assert.All(waiting, w => Assert.Equal(EInvoiceOutcomeKind.Waiting, w.Outcome.Kind));

        await new EInvoiceRegisterSync(rig.Receivers, rig.Clock).RunAsync(channel, Ct);
        Assert.Equal(EInvoiceOutcomeKind.Requested, Assert.Single(await rig.RoundsUntilAsync(rig.Clock.Now + Minutes(15))).Outcome.Kind);
    }

    [Fact]
    public async Task ES24_a_posting_that_a_person_sent_meanwhile_is_not_refused()
    {
        // [SCENARIO] ES24: sent by hand at T + 2 h. Whether the worker sees that at its next try or after 24 hours, it says
        // so once, and never refuses.
        var (rig, channel) = PostedBeforeTheFirstSync();
        await rig.DeliverAsync(Posting(rig.Kernel));
        await rig.RoundsUntilAsync(T + TimeSpan.FromHours(2));
        RunOk(rig.Kernel, Send());
        Assert.Equal(EInvoiceOutcomeKind.Sent, (await rig.DeliverAsync(Request(rig.Kernel))).Kind);

        var rounds = await rig.RoundsUntilAsync(T + TimeSpan.FromHours(24) + Minutes(15));

        Assert.Equal(EInvoiceOutcomeKind.AlreadyRecorded, Assert.Single(rounds, r => r.Outcome.Kind != EInvoiceOutcomeKind.Waiting).Outcome.Kind);
        Assert.Empty(Logged<EInvoiceAutoSendRefused>(rig.Kernel));
        Assert.Equal((OutboundEInvoiceStatus.Sent, 1), (OutboundState(rig.Kernel)!.Status, OutboundState(rig.Kernel)!.Attempts.Count));
        Assert.Empty(await rig.RowsAsync());
        Assert.Equal(["SI-1"], channel.SentNumbers);
    }

    // ---- A request that waits for the channel (ES25–ES28a) ------------------------------------------------------------------

    [Fact]
    public async Task ES25_one_waiting_document_does_not_hold_up_another_for_more_than_the_pause()
    {
        // [SCENARIO] ES25: the channel cannot be reached for SI-1 only.
        var rig = Requested(2);
        rig.Channel.SendFault = number => number == "SI-1" ? new EInvoiceChannelUnavailableException("connection refused") : null;

        Assert.Equal(EInvoiceOutcomeKind.Waiting, (await rig.DeliverAsync(Request(rig.Kernel, "SI-1"))).Kind);
        rig.Clock.Advance(TimeSpan.FromSeconds(10));
        Assert.Equal(EInvoiceOutcomeKind.Waiting, (await rig.DeliverAsync(Request(rig.Kernel, "SI-2"))).Kind);

        Assert.Equal(["SI-1"], rig.Channel.SentNumbers); // SI-2 was not tried during the pause
        Assert.Equal((OutboundEInvoiceStatus.Requested, 1), (Status(rig, "SI-1"), OutboundState(rig.Kernel)!.Attempts.Count));
        Assert.Equal((T + TimeSpan.FromSeconds(10), 1), ((await rig.RowAsync(Request(rig.Kernel, "SI-2")))!.FirstFailureAt, (await rig.RowAsync(Request(rig.Kernel, "SI-2")))!.Failures));

        var rounds = await rig.RoundsUntilAsync(T + Minutes(10));

        var sent = Assert.Single(rounds, r => r.Outcome.Kind == EInvoiceOutcomeKind.Sent);
        Assert.Equal("SI-2", sent.Outcome.DocumentNo);
        Assert.InRange(sent.At - T, Minutes(1), Minutes(4));
        Assert.Equal((OutboundEInvoiceStatus.Requested, OutboundEInvoiceStatus.Sent), (Status(rig, "SI-1"), Status(rig, "SI-2")));
        Assert.Equal(Request(rig.Kernel, "SI-1").Stream, Assert.Single(await rig.RowsAsync()).Stream);
        Assert.Single(rig.Channel.SentNumbers, "SI-2");
    }

    [Fact]
    public async Task A_credit_note_goes_out_while_its_invoice_waits()
    {
        // [SCENARIO] "Documents do not wait for each other. A credit note can reach the buyer before its waiting invoice"
        // (decision 11).
        var rig = Requested(1);
        rig.Channel.SendFault = number => number == "SI-1" ? new EInvoiceChannelUnavailableException("connection refused") : null;
        await rig.DeliverAsync(Request(rig.Kernel, "SI-1"));
        Given(rig.Kernel, Person, CreditSi1(), Send("SC-1", Sc));
        rig.Clock.Advance(TimeSpan.FromSeconds(61));

        var credit = await rig.DeliverAsync(Request(rig.Kernel, "SC-1"));

        Assert.Equal((EInvoiceOutcomeKind.Sent, "SC-1"), (credit.Kind, credit.DocumentNo));
        Assert.Equal(OutboundEInvoiceStatus.Sent, OutboundState(rig.Kernel, "SC-1", Sc)!.Status);
        Assert.Equal(OutboundEInvoiceStatus.Requested, Status(rig, "SI-1"));
        Assert.Equal(Request(rig.Kernel, "SI-1").Stream, Assert.Single(await rig.RowsAsync()).Stream);
    }

    [Fact]
    public async Task What_waits_is_still_sent_when_the_company_is_archived_meanwhile()
    {
        // [SCENARIO] "A company you archive can still send for up to 24 hours", with company-archive decision 3: the worker
        // follows events from before the archive. Nobody else can send in the company any more.
        var rig = PostedAndRequested();
        rig.Channel.GoDown();
        await rig.DeliverAsync(Posting(rig.Kernel, "SI-1"));
        await rig.DeliverAsync(Request(rig.Kernel, "SI-2"));
        Assert.Equal(2, (await rig.RowsAsync()).Count);
        RunOk(rig.Kernel, new ArchiveCompany(Id()));
        Assert.False(Run(rig.Kernel, Send("SI-1")).Succeeded);

        rig.Channel.ComeUp();
        var rounds = await rig.RoundsUntilAsync(T + Minutes(5));

        Assert.Equal([(EInvoiceOutcomeKind.Requested, "SI-1"), (EInvoiceOutcomeKind.Sent, "SI-2")], rounds.Where(r => r.Outcome.Kind != EInvoiceOutcomeKind.Waiting).Select(r => (r.Outcome.Kind, r.Outcome.DocumentNo)).OrderBy(r => r.DocumentNo, StringComparer.Ordinal));
        Assert.Equal(EInvoiceOutcomeKind.Sent, (await rig.DeliverAsync(Request(rig.Kernel, "SI-1"))).Kind);
        Assert.Equal((OutboundEInvoiceStatus.Sent, OutboundEInvoiceStatus.Sent), (Status(rig, "SI-1"), Status(rig, "SI-2")));
        Assert.Empty(await rig.RowsAsync());
    }

    [Fact]
    public async Task ES26_an_outage_costs_one_call_a_minute_however_many_documents_wait()
    {
        // [SCENARIO] ES26: 100 requests, then ten minutes of rounds. The rounds are a little more than a minute apart, so
        // each finds the pause of the one before over.
        var rig = Requested(100);
        rig.Channel.GoDown();
        for (var i = 1; i <= 100; i++)
        {
            Assert.Equal(EInvoiceOutcomeKind.Waiting, (await rig.DeliverAsync(Request(rig.Kernel, Number(i)))).Kind);
            rig.Clock.Advance(TimeSpan.FromMilliseconds(200));
        }

        Assert.Single(rig.Channel.Calls);
        Assert.Equal(100, (await rig.RowsAsync()).Count);

        for (var i = 1; i <= 10; i++)
        {
            rig.Clock.Advance(TimeSpan.FromSeconds(61));
            await rig.RoundAsync();
        }

        var calls = rig.Channel.Calls;
        Assert.Equal(11, calls.Count);
        Assert.All(calls.Zip(calls.Skip(1)), pair => Assert.True(pair.Second - pair.First >= Minutes(1), $"Two calls {pair.Second - pair.First} apart."));
        Assert.Equal(100, (await rig.RowsAsync()).Count);
        Assert.Empty(Logged<EInvoiceSendFailed>(rig.Kernel));
    }

    [Fact]
    public async Task ES27_when_the_channel_answers_again_the_same_file_goes_under_the_same_key()
    {
        // [SCENARIO] ES27 with N25. T is 20:00 UTC, so the five hours cross midnight: neither the file nor its key may
        // follow the clock.
        var evening = new DateTimeOffset(2026, 11, 5, 20, 0, 0, TimeSpan.Zero);
        var rig = Requested(2, at: evening);
        rig.Channel.SendFault = number => number == "SI-1" ? new EInvoiceChannelUnavailableException("connection refused") : null;
        await rig.DeliverAsync(Request(rig.Kernel, "SI-1"));
        await rig.DeliverAsync(Request(rig.Kernel, "SI-2"));
        var outage = await rig.RoundsUntilAsync(evening + TimeSpan.FromHours(5));
        Assert.DoesNotContain(outage, r => r.Outcome.DocumentNo == "SI-1" && r.Outcome.Kind != EInvoiceOutcomeKind.Waiting);

        rig.Channel.ComeUp();
        var rounds = await rig.RoundsUntilAsync(evening + TimeSpan.FromHours(5) + Minutes(16));

        Assert.Equal(("SI-1", EInvoiceOutcomeKind.Sent), (Assert.Single(rounds).Outcome.DocumentNo, rounds[0].Outcome.Kind));
        var tries = rig.Channel.Sends.Where(s => s.Message.DocumentNo == "SI-1").Select(s => s.Message).ToArray();
        Assert.True(tries.Length > 5, $"Only {tries.Length} tries in five hours.");
        Assert.Equal((tries[0].MessageKey, tries[0].FileId, tries[0].FileName), (tries[^1].MessageKey, tries[^1].FileId, tries[^1].FileName));
        Assert.Equal(tries[0].Content.ToArray(), tries[^1].Content.ToArray());
        Assert.Empty(await rig.RowsAsync());
        Assert.Equal(1, Assert.Single(Logged<EInvoiceSent>(rig.Kernel), s => s.DocumentNo == "SI-1").Attempt);
    }

    [Fact]
    public async Task ES28_after_24_hours_the_attempt_fails_with_the_last_cause_and_nobody_claims_it_did_not_arrive()
    {
        // [SCENARIO] ES28
        var rig = Requested(1);
        rig.Channel.GoDown("connection refused");
        await rig.DeliverAsync(Request(rig.Kernel));
        await rig.RoundsUntilAsync(T + TimeSpan.FromHours(23));
        rig.Channel.GoDown("timeout after 120 s");
        await rig.RoundsUntilAsync(T + TimeSpan.FromHours(24) - Minutes(1));
        Assert.Equal(OutboundEInvoiceStatus.Requested, Status(rig, "SI-1"));

        var rounds = await rig.RoundsUntilAsync(T + TimeSpan.FromHours(24) + Minutes(16));

        Assert.Equal((EInvoiceOutcomeKind.Failed, "SI-1"), (Assert.Single(rounds).Outcome.Kind, rounds[0].Outcome.DocumentNo));
        var failed = Assert.Single(Logged<EInvoiceSendFailed>(rig.Kernel));
        Assert.Equal((1, ChannelUnavailable), (failed.Attempt, failed.Code));
        Assert.Contains("timeout after 120 s", failed.Message, StringComparison.Ordinal);
        Assert.Contains("not known", failed.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("not sent", failed.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(await rig.RowsAsync());

        // It may have arrived, so a resend needs a reason (N29).
        Assert.Equal(EInvoiceErrors.ReasonRequired, Assert.Single(Run(rig.Kernel, Send()).Errors).Code);
        Assert.Equal(2, OneEvent<EInvoiceSendRequested>(RunOk(rig.Kernel, Send(reason: "The operator did not get it"))).Attempt);
    }

    [Fact]
    public async Task ES28a_one_call_is_enough_to_give_up_everything_that_waited_24_hours()
    {
        // [SCENARIO] ES28a
        var rig = Requested(3);
        rig.Channel.GoDown();
        foreach (var number in new[] { "SI-1", "SI-2", "SI-3" })
        {
            await rig.DeliverAsync(Request(rig.Kernel, number));
        }

        var calls = rig.Channel.Calls.Count;
        rig.Clock.Now = T + TimeSpan.FromHours(24) + Minutes(1);

        var round = await rig.RoundAsync();

        Assert.Equal(calls + 1, rig.Channel.Calls.Count);
        Assert.Equal(["SI-1", "SI-2", "SI-3"], round.Where(o => o.Kind == EInvoiceOutcomeKind.Failed).Select(o => o.DocumentNo).Order(StringComparer.Ordinal));
        Assert.Equal(["SI-1", "SI-2", "SI-3"], Logged<EInvoiceSendFailed>(rig.Kernel).Where(f => f.Code == ChannelUnavailable).Select(f => f.DocumentNo).Order(StringComparer.Ordinal));
        Assert.Empty(await rig.RowsAsync());
    }

    [Fact]
    public async Task ES28a_a_channel_that_works_again_after_24_hours_still_gets_the_document()
    {
        // [SCENARIO] Decision 12: given up "at a try that fails again". The server was off from T on; after a day it tries
        // once more, and the try works.
        var rig = Requested(1);
        rig.Channel.GoDown();
        await rig.DeliverAsync(Request(rig.Kernel));
        rig.Channel.ComeUp();
        rig.Clock.Now = T + TimeSpan.FromHours(30);
        rig.Restart();

        Assert.Equal(EInvoiceOutcomeKind.Sent, Assert.Single(await rig.RoundAsync()).Kind);
        Assert.Empty(Logged<EInvoiceSendFailed>(rig.Kernel));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task After_24_hours_the_next_failure_is_the_last_one_whatever_it_is(bool automatic)
    {
        // [SCENARIO] Decision 12: "at a try that fails again, whatever the failure". The channel can be reached again; now the
        // receiver check breaks (an automatic send) or the format does (a request). It is the first such error of five.
        SendRig rig;
        RecordedEvent waits;
        if (automatic)
        {
            (rig, var channel) = PostedBeforeTheFirstSync();
            await rig.GivenRegisterAsync("10000001");
            channel.NumberFault = _ => new InvalidOperationException("A defect.");
            waits = Posting(rig.Kernel);
        }
        else
        {
            rig = Requested(1, providers: new EInvoiceProviderSet([new BrokenFormat()], [FakeChannel.Info]));
            waits = Request(rig.Kernel);
        }

        await rig.GivenRowAsync(waits, T - TimeSpan.FromHours(24) + Minutes(1), T - Minutes(1), failures: 98);
        Assert.Equal(EInvoiceOutcomeKind.Waiting, Assert.Single(await rig.RoundAsync()).Kind); // 23 h 59 min: it moves on
        Assert.Equal(T + Minutes(15), (await rig.RowAsync(waits))!.NextAt);

        var last = Assert.Single(await rig.RoundsUntilAsync(T + Minutes(30)));

        Assert.Equal((T + Minutes(15), automatic ? EInvoiceOutcomeKind.AutoSendRefused : EInvoiceOutcomeKind.Failed), (last.At, last.Outcome.Kind));
        Assert.Equal(
            automatic ? [ReceiverCheckUnavailable] : [ChannelUnavailable],
            Logged<EInvoiceAutoSendRefused>(rig.Kernel).SelectMany(r => r.Problems).Select(p => p.Code).Concat(Logged<EInvoiceSendFailed>(rig.Kernel).Select(f => f.Code)));
        Assert.Empty(await rig.RowsAsync());
        Assert.Empty(rig.Channel.Calls);
    }

    // ---- The row, the pauses and the limits (ES29–ES29e) ------------------------------------------------------------------

    [Fact]
    public void ES29_the_pauses_are_1_2_4_8_and_then_15_minutes()
    {
        // [SCENARIO] ES29
        Assert.Equal([1, 2, 4, 8, 15, 15, 15], Enumerable.Range(1, 7).Select(failures => EInvoiceDeliveries.Pause(failures).TotalMinutes));
        Assert.Equal(15, EInvoiceDeliveries.Pause(100).TotalMinutes);
        Assert.Equal((TimeSpan.FromHours(24), TimeSpan.FromMinutes(1)), (EInvoiceDeliveries.GiveUpAfter, EInvoiceDeliveries.CallPause));
    }

    [Fact]
    public async Task ES29_an_event_that_is_delivered_again_after_a_restart_keeps_its_first_failure()
    {
        // [SCENARIO] ES29: a crash between the row and the log's cursor delivers the event again.
        var rig = Requested(1);
        var request = Request(rig.Kernel);
        rig.Channel.GoDown();
        await rig.DeliverAsync(request);
        await rig.RoundsUntilAsync(T + Minutes(3));
        Assert.Equal((T, T + Minutes(7), 3), await FirstNextFailuresAsync());

        rig.Restart();
        rig.Clock.Now = T + Minutes(5);
        Assert.Equal(EInvoiceOutcomeKind.Waiting, (await rig.DeliverAsync(request)).Kind);

        Assert.Equal(T, (await FirstNextFailuresAsync()).First);
        await rig.RoundsUntilAsync(T + TimeSpan.FromHours(24) - Minutes(1));
        Assert.Empty(Logged<EInvoiceSendFailed>(rig.Kernel));
        await rig.RoundsUntilAsync(T + TimeSpan.FromHours(24) + Minutes(16));
        Assert.Single(Logged<EInvoiceSendFailed>(rig.Kernel));

        async Task<(DateTimeOffset First, DateTimeOffset Next, int Failures)> FirstNextFailuresAsync()
        {
            var row = Assert.Single(await rig.RowsAsync());
            return (row.FirstFailureAt, row.NextAt, row.Failures);
        }
    }

    [Fact]
    public async Task ES29a_a_send_the_format_cannot_write_fails_after_five_deliveries_without_a_row()
    {
        // [SCENARIO] ES29a: thrown on, so the subscriber delivers it again as today.
        var rig = Requested(1, providers: new EInvoiceProviderSet([new BrokenFormat()], [FakeChannel.Info]));
        var request = Request(rig.Kernel);

        for (var delivery = 1; delivery < 5; delivery++)
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => rig.DeliverAsync(request));
            rig.Clock.Advance(TimeSpan.FromSeconds(1 << delivery));
        }

        Assert.Empty(Logged<EInvoiceSendFailed>(rig.Kernel));
        Assert.Equal(EInvoiceOutcomeKind.Failed, (await rig.DeliverAsync(request)).Kind);

        Assert.Equal(EInvoiceErrors.ChannelRejected, Assert.Single(Logged<EInvoiceSendFailed>(rig.Kernel)).Code);
        Assert.Empty(await rig.RowsAsync());
        Assert.Empty(rig.Channel.Calls);
    }

    [Fact]
    public async Task ES29a_a_send_whose_pdf_does_not_come_gets_a_row_at_its_first_delivery()
    {
        // [SCENARIO] ES29a as changed by #907 and by the review of #971: the row is due at once, and the log goes on. How it
        // goes on is ES29v9 and ES29v10 in PdfRequiredTests.
        var rig = Requested(1, new EInvoiceWorkerOptions(AttachPdf: true));
        var request = Request(rig.Kernel);

        Assert.Equal(EInvoiceOutcomeKind.Waiting, (await rig.DeliverAsync(request)).Kind);

        var row = Assert.Single(await rig.RowsAsync());
        Assert.Equal((T, T, 1), (row.FirstFailureAt, row.NextAt, row.Failures));
        Assert.Empty(Logged<EInvoiceSendFailed>(rig.Kernel));
        Assert.Empty(rig.Channel.Calls);
    }

    [Fact]
    public async Task ES29a_a_send_without_a_connection_for_the_channel_fails_at_once_without_a_row()
    {
        // [SCENARIO] ES29a
        var rig = Requested(1);
        rig.Restart(channels: []);

        Assert.Equal(EInvoiceOutcomeKind.Failed, (await rig.DeliverAsync(Request(rig.Kernel))).Kind);

        Assert.Equal(ChannelUnavailable, Assert.Single(Logged<EInvoiceSendFailed>(rig.Kernel)).Code);
        Assert.Empty(await rig.RowsAsync());
    }

    [Fact]
    public Task The_waiting_rows_are_kept_per_tenant_the_earliest_due_first() => WaitStoreChecks.ContractAsync(new InMemoryEInvoiceWaitStore());

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ES29c_an_automatic_send_that_used_up_its_tries_is_refused_on_the_document(bool register)
    {
        // [SCENARIO] ES29c: the receiver check breaks each time, with an error that is not "unreachable". Today it is dropped.
        var clock = new TestClock(T);
        var kernel = NewCompanyKernel(clock, SetUp(autoSend: true), Customer(Buyer1, "Acme", "10000001", country: Home), InvoiceTo(Buyer1));
        var channel = register
            ? new RegisterChannel(clock) { NumberFault = _ => new InvalidOperationException("A defect.") }
            : new SeamChannel(clock) { CheckFault = _ => new InvalidOperationException("A defect.") };
        var rig = new SendRig(kernel, clock, channel);
        await rig.GivenRegisterAsync("10000001");
        var posting = Posting(kernel);

        for (var delivery = 1; delivery < 5; delivery++)
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => rig.DeliverAsync(posting));
        }

        Assert.Empty(Logged<EInvoiceAutoSendRefused>(kernel));
        Assert.Equal(EInvoiceOutcomeKind.AutoSendRefused, (await rig.DeliverAsync(posting)).Kind);

        var refused = Assert.Single(Logged<EInvoiceAutoSendRefused>(kernel));
        Assert.Equal(("SI-1", EInvoiceErrors.ChannelRejected), (refused.DocumentNo, Assert.Single(refused.Problems).Code));
        Assert.Equal(OutboundEInvoiceStatus.Refused, OutboundState(kernel)!.Status);
        Assert.Empty(await rig.RowsAsync());

        // Delivered again after a crash before the cursor moved, and as broken as before: recorded once.
        rig.Restart();
        for (var delivery = 1; delivery <= 5; delivery++)
        {
            await Record.ExceptionAsync(() => rig.DeliverAsync(posting));
        }

        Assert.Single(Logged<EInvoiceAutoSendRefused>(kernel));
    }

    [Fact]
    public async Task ES29c_an_unmarked_posting_is_never_recorded_however_often_its_handling_breaks()
    {
        // [SCENARIO] ES29c, the unmarked posting: auto-send was off when it was posted and is on now. The database fails
        // while the worker looks whether it is marked, for four deliveries and once more during the fifth.
        var clock = new TestClock(T);
        var kernel = NewCompanyKernel(clock, SetUp(), Customer(Buyer1, "Acme", "10000001", country: Home), InvoiceTo(Buyer1), SetUp(autoSend: true));
        var state = new FaultyStateStore(kernel, stream => stream.Category == EInvoicingStreams.AutoSendCategory) { Left = 5 };
        var rig = new SendRig(kernel, clock, new SeamChannel(clock), state: state);
        var posting = Posting(kernel);
        var logged = kernel.Log.Count;

        for (var delivery = 1; delivery <= 5; delivery++)
        {
            var thrown = await Record.ExceptionAsync(() => rig.DeliverAsync(posting));
            Assert.True(thrown is null or InvalidOperationException, $"Delivery {delivery}: {thrown}");
        }

        Assert.Equal(5, state.Faults); // Test setup: the handling did break.
        Assert.Equal(EInvoiceOutcomeKind.Ignored, (await rig.DeliverAsync(posting)).Kind);
        await rig.Worker.GiveUpAsync(posting, new InvalidOperationException("The state could not be read."), Ct);

        Assert.Equal(logged, kernel.Log.Count);
        Assert.Empty(await rig.RowsAsync());
        Assert.Empty(rig.Channel.Calls);
    }

    [Fact]
    public async Task ES29d_a_server_without_the_channels_connection_says_so_on_each_document()
    {
        // [SCENARIO] ES29d, new events: SI-1 posted and marked, SI-2 requested.
        var rig = PostedAndRequested();
        rig.Restart(channels: []);

        Assert.Equal(EInvoiceOutcomeKind.AutoSendRefused, (await rig.DeliverAsync(Posting(rig.Kernel, "SI-1"))).Kind);
        Assert.Equal(EInvoiceOutcomeKind.Failed, (await rig.DeliverAsync(Request(rig.Kernel, "SI-2"))).Kind);

        AssertBothSayUnavailable(rig);
        Assert.Empty(await rig.RowsAsync());
    }

    [Fact]
    public async Task ES29d_waiting_rows_end_the_same_way_when_the_connection_is_gone()
    {
        // [SCENARIO] ES29d, "the same when both had waiting rows".
        var rig = PostedAndRequested();
        rig.Channel.GoDown();
        Assert.Equal(EInvoiceOutcomeKind.Waiting, (await rig.DeliverAsync(Posting(rig.Kernel, "SI-1"))).Kind);
        Assert.Equal(EInvoiceOutcomeKind.Waiting, (await rig.DeliverAsync(Request(rig.Kernel, "SI-2"))).Kind);
        rig.Restart(channels: []);
        rig.Clock.Advance(Minutes(2));

        var round = await rig.RoundAsync();

        Assert.Equal([(EInvoiceOutcomeKind.AutoSendRefused, "SI-1"), (EInvoiceOutcomeKind.Failed, "SI-2")], round.Select(o => (o.Kind, o.DocumentNo)).Order());
        AssertBothSayUnavailable(rig);
        Assert.Empty(await rig.RowsAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ES29d_a_document_a_person_has_sent_is_not_refused_when_the_connection_is_gone(bool waiting)
    {
        // [SCENARIO] ES29d with ES24: a person sent SI-1 before the subscriber came to its posting (or while it waited).
        // Then the connection went. The document stays sent, and the posting is done with: nothing throws, nothing waits.
        var rig = SendRig.Create(new TestClock(T), SetUp(autoSend: true), Customer(Buyer1, "Acme", "10000001", country: Home), InvoiceTo(Buyer1), Send());
        Assert.Equal(EInvoiceOutcomeKind.Sent, (await rig.DeliverAsync(Request(rig.Kernel))).Kind);
        rig.Restart(channels: []);
        if (waiting)
        {
            await rig.GivenRowAsync(Posting(rig.Kernel), T - Minutes(60), T - Minutes(1), failures: 7);
            await rig.RoundAsync();
        }
        else
        {
            await rig.DeliverAsync(Posting(rig.Kernel));
        }

        Assert.Empty(Logged<EInvoiceAutoSendRefused>(rig.Kernel));
        Assert.Equal((OutboundEInvoiceStatus.Sent, 1), (OutboundState(rig.Kernel)!.Status, OutboundState(rig.Kernel)!.Attempts.Count));
        Assert.Empty(await rig.RowsAsync());
    }

    /// <summary>SI-1 posted with auto-send on, SI-2 posted with it off and requested by a person.</summary>
    private static SendRig PostedAndRequested() =>
        SendRig.Create(new TestClock(T), SetUp(autoSend: true), Customer(Buyer1, "Acme", "10000001", country: Home), InvoiceTo(Buyer1), SetUp(), InvoiceTo(Buyer1), Send("SI-2"));

    private static void AssertBothSayUnavailable(SendRig rig)
    {
        var refused = Assert.Single(Logged<EInvoiceAutoSendRefused>(rig.Kernel));
        Assert.Equal(("SI-1", ChannelUnavailable), (refused.DocumentNo, Assert.Single(refused.Problems).Code));
        var failed = Assert.Single(Logged<EInvoiceSendFailed>(rig.Kernel));
        Assert.Equal(("SI-2", ChannelUnavailable), (failed.DocumentNo, failed.Code));
    }

    [Fact]
    public async Task ES29e_a_document_with_a_broken_file_moves_only_its_own_row_and_fails_at_the_fifth_error()
    {
        // [SCENARIO] ES29e: all three wait for a channel that was out; it is back when SI-1's PDF cannot be read.
        var rig = Requested(3, new EInvoiceWorkerOptions(AttachPdf: true));
        await rig.RenderAsync("SI-1", "SI-2", "SI-3");
        rig.Channel.GoDown();
        foreach (var number in new[] { "SI-1", "SI-2", "SI-3" })
        {
            Assert.Equal(EInvoiceOutcomeKind.Waiting, (await rig.DeliverAsync(Request(rig.Kernel, number))).Kind);
            rig.Clock.Advance(TimeSpan.FromSeconds(1));
        }

        rig.Channel.ComeUp();
        var calls = rig.Channel.Calls.Count;
        var pdf = rig.Kernel.State<DocumentRenderState>(DocumentStreams.Document(Company, DocumentTypes.SalesInvoice, "SI-1"))!.Rendered!.Sha256;
        rig.Blobs.Broken = key => key == ContentStore.KeyOf(Tenant, Company, pdf);
        rig.Clock.Now = T + Minutes(2);

        var first = await rig.RoundAsync();

        Assert.Equal(["SI-2", "SI-3"], first.Where(o => o.Kind == EInvoiceOutcomeKind.Sent).Select(o => o.DocumentNo));
        Assert.Equal(["SI-2", "SI-3"], rig.Channel.SentNumbers.Skip(calls));
        var row = Assert.Single(await rig.RowsAsync());
        Assert.Equal((Request(rig.Kernel, "SI-1").Stream, T, T + Minutes(4), 2), (row.Stream, row.FirstFailureAt, row.NextAt, row.Failures));

        var errors = 1;
        while (errors < 5)
        {
            Assert.Equal(OutboundEInvoiceStatus.Requested, Status(rig, "SI-1"));
            Assert.True(rig.Clock.Now < T + TimeSpan.FromHours(2), "SI-1's five errors must come within the pauses.");
            var faults = rig.Blobs.Faults;
            rig.Clock.Advance(Minutes(1));
            await rig.RoundAsync();
            errors += rig.Blobs.Faults > faults ? 1 : 0;
        }

        Assert.Equal(("SI-1", EInvoiceErrors.ChannelRejected), (Assert.Single(Logged<EInvoiceSendFailed>(rig.Kernel)).DocumentNo, Logged<EInvoiceSendFailed>(rig.Kernel)[0].Code));
        Assert.Empty(await rig.RowsAsync());
        Assert.Equal(calls + 2, rig.Channel.Calls.Count);
    }

    // ---- What comes before the pause (ES29f–ES29h) --------------------------------------------------------------------------

    [Fact]
    public async Task ES29f_during_the_pause_only_an_event_that_needs_a_call_or_its_pdf_waits()
    {
        // [SCENARIO] ES29f: the channel was unreachable ten seconds ago. SI-1 is posted without auto-send, SI-2 is sent
        // already, SI-3's PDF is not rendered, SI-4's is. Changed by the review of #971: SI-3 waits for its PDF in a row.
        var rig = Requested(4, new EInvoiceWorkerOptions(AttachPdf: true));
        await rig.RenderAsync("SI-2", "SI-4");
        Assert.Equal(EInvoiceOutcomeKind.Sent, (await rig.DeliverAsync(Request(rig.Kernel, "SI-2"))).Kind);
        var calls = rig.Channel.Calls.Count;
        rig.Pause.Start(rig.Channel.Code);
        rig.Clock.Advance(TimeSpan.FromSeconds(10));

        Assert.Equal(EInvoiceOutcomeKind.Ignored, (await rig.DeliverAsync(Posting(rig.Kernel, "SI-1"))).Kind);
        Assert.Equal(EInvoiceOutcomeKind.AlreadyRecorded, (await rig.DeliverAsync(Request(rig.Kernel, "SI-2"))).Kind);
        Assert.Equal(EInvoiceOutcomeKind.Waiting, (await rig.DeliverAsync(Request(rig.Kernel, "SI-3"))).Kind);
        Assert.Equal(Request(rig.Kernel, "SI-3").Stream, Assert.Single(await rig.RowsAsync()).Stream);

        Assert.Equal(EInvoiceOutcomeKind.Waiting, (await rig.DeliverAsync(Request(rig.Kernel, "SI-4"))).Kind);

        Assert.Equal(
            [Request(rig.Kernel, "SI-3").Stream, Request(rig.Kernel, "SI-4").Stream],
            (await rig.RowsAsync()).Select(r => r.Stream).OrderBy(s => s.Key, StringComparer.Ordinal));
        Assert.Equal(calls, rig.Channel.Calls.Count);
    }

    [Fact]
    public async Task ES29g_a_round_during_the_pause_settles_what_needs_no_call_and_ends_at_the_first_that_does()
    {
        // [SCENARIO] ES29g: SI-1's attempt was ended meanwhile; SI-2 has waited an hour.
        var rig = Requested(2);
        RunOk(rig.Kernel, SetupAndSendTests.Failed(1));
        await rig.GivenRowAsync(Request(rig.Kernel, "SI-1"), T - Minutes(60), T - Minutes(5), failures: 6);
        var waits = await rig.GivenRowAsync(Request(rig.Kernel, "SI-2"), T - Minutes(60), T - Minutes(1), failures: 7);
        rig.Pause.Start(rig.Channel.Code);
        rig.Clock.Advance(TimeSpan.FromSeconds(10));
        var logged = rig.Kernel.Log.Count;

        var round = await rig.RoundAsync();

        Assert.Equal("SI-1", Assert.Single(round, o => o.Kind == EInvoiceOutcomeKind.AlreadyRecorded).DocumentNo);
        Assert.Equal([waits], await rig.RowsAsync());
        Assert.Equal(logged, rig.Kernel.Log.Count);
        Assert.Empty(rig.Channel.Calls);
    }

    [Fact]
    public async Task ES29h_a_pause_does_not_keep_anything_waiting_beyond_24_hours()
    {
        // [SCENARIO] ES29h. The rows, the longest due first: SI-1's request has waited an hour; SI-2's request and SI-3's
        // automatic send 24 hours; SI-4's request 24 hours, and it is finished already; SI-5's 24 hours, and it is not due.
        var clock = new TestClock(T);
        var rig = SendRig.Create(
            clock,
            SetUp(),
            Customer(Buyer1, "Acme", "10000001", country: Home),
            InvoiceTo(Buyer1), Send("SI-1"), InvoiceTo(Buyer1), Send("SI-2"),
            SetUp(autoSend: true), InvoiceTo(Buyer1), SetUp(),
            InvoiceTo(Buyer1), Send("SI-4"), InvoiceTo(Buyer1), Send("SI-5"),
            SetupAndSendTests.Sent(1) with { DocumentNo = "SI-4" });
        var day = T - TimeSpan.FromHours(24) - Minutes(5);
        var hour = await rig.GivenRowAsync(Request(rig.Kernel, "SI-1"), T - Minutes(60), T - Minutes(9), failures: 6);
        await rig.GivenRowAsync(Request(rig.Kernel, "SI-2"), day, T - Minutes(8), failures: 99, lastError: "timeout after 120 s");
        await rig.GivenRowAsync(Posting(rig.Kernel, "SI-3"), day, T - Minutes(7), failures: 99);
        await rig.GivenRowAsync(Request(rig.Kernel, "SI-4"), day, T - Minutes(6), failures: 99);
        var notDue = await rig.GivenRowAsync(Request(rig.Kernel, "SI-5"), day, T + Minutes(5), failures: 99);
        rig.Pause.Start(rig.Channel.Code);
        clock.Advance(TimeSpan.FromSeconds(10));

        var round = await rig.RoundAsync();

        Assert.Empty(rig.Channel.Calls);
        Assert.Equal([hour, notDue], await rig.RowsAsync());
        Assert.Equal("SI-2", Assert.Single(round, o => o.Kind == EInvoiceOutcomeKind.Failed).DocumentNo);
        Assert.Equal("SI-3", Assert.Single(round, o => o.Kind == EInvoiceOutcomeKind.AutoSendRefused).DocumentNo);
        Assert.Equal("SI-4", Assert.Single(round, o => o.Kind == EInvoiceOutcomeKind.AlreadyRecorded).DocumentNo);
        var failed = Assert.Single(Logged<EInvoiceSendFailed>(rig.Kernel));
        Assert.Equal(("SI-2", ChannelUnavailable), (failed.DocumentNo, failed.Code));
        Assert.Contains("timeout after 120 s", failed.Message, StringComparison.Ordinal);
        var refused = Assert.Single(Logged<EInvoiceAutoSendRefused>(rig.Kernel));
        Assert.Equal(("SI-3", ReceiverCheckUnavailable), (refused.DocumentNo, Assert.Single(refused.Problems).Code));

        // SI-5 is given up in the first round after it is due; SI-1, tried first, ends that round and waits on.
        rig.Channel.GoDown();
        clock.Now = T + Minutes(6);
        var next = await rig.RoundAsync();

        Assert.Equal("SI-5", Assert.Single(next, o => o.Kind == EInvoiceOutcomeKind.Failed).DocumentNo);
        Assert.Equal(["SI-1"], rig.Channel.SentNumbers);
        Assert.Equal(hour.Stream, Assert.Single(await rig.RowsAsync()).Stream);
        Assert.Equal(OutboundEInvoiceStatus.Requested, Status(rig, "SI-1"));
    }

    [Fact]
    public async Task ES29h_new_documents_that_keep_starting_the_pause_cannot_hold_one_for_ever()
    {
        // [INVARIANT] "No event waits longer after its first failure than 24 hours, one pause and the minute to the next
        // round, also when new events keep starting the pause": ten seconds before every round another document finds the
        // channel unreachable, so no round may call.
        var rig = Requested(1);
        rig.Channel.GoDown();
        await rig.DeliverAsync(Request(rig.Kernel));
        DateTimeOffset? given = null;
        while (given is null && rig.Clock.Now < T + TimeSpan.FromHours(26))
        {
            rig.Clock.Advance(TimeSpan.FromSeconds(50));
            rig.Pause.Start(rig.Channel.Code);
            rig.Clock.Advance(TimeSpan.FromSeconds(10));
            given = (await rig.RoundAsync()).Any(o => o.Kind == EInvoiceOutcomeKind.Failed) ? rig.Clock.Now : null;
        }

        Assert.NotNull(given);
        Assert.InRange(given.Value - T, TimeSpan.FromHours(24), TimeSpan.FromHours(24) + Minutes(16));
        Assert.Equal(ChannelUnavailable, Assert.Single(Logged<EInvoiceSendFailed>(rig.Kernel)).Code);
        Assert.Single(rig.Channel.Calls);
        Assert.Empty(await rig.RowsAsync());
    }

    [Fact]
    public async Task A_round_or_a_delivery_that_is_stopped_with_the_server_counts_as_no_failure()
    {
        // [SCENARIO] "The rows survive a restart" (decision 11): the server stops while the operator is answering. The row
        // is as it was, and an event without a row gets none; the subscriber delivers it again.
        var rig = Requested(2);
        var row = await rig.GivenRowAsync(Request(rig.Kernel, "SI-1"), T - Minutes(60), T - Minutes(1), failures: 7);
        using var stopping = new CancellationTokenSource();
        rig.Channel.SendFault = _ =>
        {
            stopping.Cancel();
            return new OperationCanceledException(stopping.Token);
        };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => rig.Deliveries.RetryDueAsync(stopping.Token));
        Assert.Equal([row], await rig.RowsAsync());

        rig.Restart();
        using var stoppingAgain = new CancellationTokenSource();
        rig.Channel.SendFault = _ =>
        {
            stoppingAgain.Cancel();
            return new OperationCanceledException(stoppingAgain.Token);
        };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => rig.Deliveries.HandleAsync(Request(rig.Kernel, "SI-2"), stoppingAgain.Token));
        Assert.Equal([row], await rig.RowsAsync());
        Assert.Empty(Logged<EInvoiceSendFailed>(rig.Kernel));
    }

    // ---- The parts the deliveries are made of ----------------------------------------------------------------------------------

    [Fact]
    public void The_pause_lasts_a_minute_from_the_last_unreachable_answer_and_is_per_channel()
    {
        // [SCENARIO] Decision 11, "a pause of one minute without calls to that channel". It is over after exactly a minute:
        // a document is due again a minute after its first failure (ES29), and the round of that minute must be able to call.
        var clock = new TestClock(T);
        var pause = new EInvoiceCallPause(clock);
        Assert.False(pause.IsOn("fake"));

        pause.Start("fake");
        Assert.Equal((true, false), (pause.IsOn("fake"), pause.IsOn("other")));
        clock.Now = T + TimeSpan.FromSeconds(59);
        Assert.True(pause.IsOn("fake"));
        pause.Start("fake");
        clock.Now = T + TimeSpan.FromSeconds(118);
        Assert.True(pause.IsOn("fake"));
        clock.Now = T + TimeSpan.FromSeconds(119);
        Assert.False(pause.IsOn("fake"));
    }

    [Fact]
    public async Task The_worker_starts_the_pause_and_throws_instead_of_calling_while_it_lasts()
    {
        // [SCENARIO] The signatures' contract, which N27's shape rests on: the worker throws and records nothing.
        var rig = Requested(2);
        var logged = rig.Kernel.Log.Count;
        rig.Channel.GoDown();

        await Assert.ThrowsAsync<EInvoiceChannelUnavailableException>(() => rig.Worker.HandleAsync(Request(rig.Kernel, "SI-1"), Ct));
        Assert.True(rig.Pause.IsOn(rig.Channel.Code));
        rig.Channel.ComeUp();
        await Assert.ThrowsAsync<EInvoiceCallPausedException>(() => rig.Worker.HandleAsync(Request(rig.Kernel, "SI-2"), Ct));

        Assert.Equal(["SI-1"], rig.Channel.SentNumbers);
        Assert.Equal(logged, rig.Kernel.Log.Count);
        rig.Clock.Advance(TimeSpan.FromSeconds(61));
        Assert.Equal(EInvoiceOutcomeKind.Sent, (await rig.Worker.HandleAsync(Request(rig.Kernel, "SI-2"), Ct)).Kind);
    }

    [Fact]
    public async Task The_pause_holds_an_automatic_sends_receiver_check_too()
    {
        // [SCENARIO] Decisions 10 and 11 on a channel without a register: the check is a call.
        var clock = new TestClock(T);
        var rig = SendRig.Create(clock, SetUp(autoSend: true), Customer(Buyer1, "Acme", "10000001", country: Home), InvoiceTo(Buyer1), InvoiceTo(Buyer1));
        rig.Channel.GoDown();

        Assert.Equal(EInvoiceOutcomeKind.Waiting, (await rig.DeliverAsync(Posting(rig.Kernel, "SI-1"))).Kind);
        Assert.Equal(EInvoiceOutcomeKind.Waiting, (await rig.DeliverAsync(Posting(rig.Kernel, "SI-2"))).Kind);
        Assert.Single(rig.Channel.Checks);

        rig.Channel.ComeUp();
        var rounds = await rig.RoundsUntilAsync(T + Minutes(5));
        Assert.Equal(["SI-1", "SI-2"], rounds.Where(r => r.Outcome.Kind == EInvoiceOutcomeKind.Requested).Select(r => r.Outcome.DocumentNo).Order(StringComparer.Ordinal));
        Assert.Empty(await rig.RowsAsync());
    }

    [Fact]
    public async Task The_retries_let_unreachable_paused_and_unknown_receivers_through_without_counting()
    {
        // [SCENARIO] The signatures: "EInvoiceRetries no longer counts" these three. Twelve deliveries each, well over the 5
        // tries of an unexpected error, record nothing.
        var retries = new EInvoiceRetries();
        var rig = Requested(1);
        rig.Channel.GoDown();
        for (var i = 0; i < 12; i++)
        {
            await Assert.ThrowsAsync<EInvoiceChannelUnavailableException>(() => retries.HandleAsync(rig.Worker, Request(rig.Kernel), Ct));
            await Assert.ThrowsAsync<EInvoiceCallPausedException>(() => retries.HandleAsync(rig.Worker, Request(rig.Kernel), Ct));
            rig.Clock.Advance(TimeSpan.FromSeconds(61));
        }

        Assert.Equal(OutboundEInvoiceStatus.Requested, Status(rig, "SI-1"));

        var (unsynced, _) = PostedBeforeTheFirstSync();
        for (var i = 0; i < 12; i++)
        {
            await Assert.ThrowsAsync<EInvoiceReceiversUnknownException>(() => retries.HandleAsync(unsynced.Worker, Posting(unsynced.Kernel), Ct));
        }

        Assert.Null(OutboundState(unsynced.Kernel));
    }

    [Fact]
    public async Task A_marked_posting_the_kernel_cannot_take_now_is_tried_again_not_refused()
    {
        // [SCENARIO] Decision 13 with period-close decision 18: kernel.locks-exhausted is a condition of the moment. In a
        // round it moves the row like any other failure; the next round requests the send.
        var clock = new TestClock(T);
        var kernel = NewCompanyKernel(clock, SetUp(autoSend: true), Customer(Buyer1, "Acme", "10000001", country: Home), InvoiceTo(Buyer1));
        var locks = new LocksExhaustedKernel(kernel, plan => plan.Commands.Any(c => c is SendEInvoice));
        var channel = new RegisterChannel(clock);
        var rig = new SendRig(kernel, clock, channel, workerKernel: locks);
        await rig.DeliverAsync(Posting(kernel));
        await rig.GivenRegisterAsync("10000001");

        var rounds = await rig.RoundsUntilAsync(T + Minutes(10));

        Assert.Equal(1, locks.Refusals); // Test setup: the first send was answered locks-exhausted.
        Assert.Equal(EInvoiceOutcomeKind.Requested, Assert.Single(rounds, r => r.Outcome.Kind != EInvoiceOutcomeKind.Waiting).Outcome.Kind);
        Assert.Empty(Logged<EInvoiceAutoSendRefused>(kernel));
        Assert.Empty(await rig.RowsAsync());
    }
}
