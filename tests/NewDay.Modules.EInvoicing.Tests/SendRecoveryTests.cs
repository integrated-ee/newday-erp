using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.EInvoicing.Tests.EInvoicingTestData;
using static NewDay.Modules.EInvoicing.Tests.SeamKit;

namespace NewDay.Modules.EInvoicing.Tests;

/// <summary>
/// docs/specs/e-invoice-channel-seams.md, decision 11a (#925): a send request that is pending and has no waiting row gets one
/// again when the send loop starts, under its own key and with the environment it was asked in. A request from before the
/// environment was recorded is not sent; the document says so, and a person can send it again.
/// </summary>
public sealed class SendRecoveryTests
{
    private static readonly DateTimeOffset T = Start;

    private const string ChannelUnavailable = EInvoiceErrors.ChannelUnavailable;

    private static TimeSpan Minutes(double minutes) => TimeSpan.FromMinutes(minutes);

    private static string Number(int number) => "SI-" + number.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>SI-1, SI-2, … posted without auto-send; the first <paramref name="requested"/> of them requested by a person.</summary>
    private static SendRig Rig(int posted, int requested, string environment = EInvoiceEnvironments.Local)
    {
        var clock = new TestClock(T);
        var kernel = NewCompanyKernelIn(environment, clock, SetUp(), Customer(Buyer1, "Acme", "10000001", country: Home));
        for (var i = 1; i <= posted; i++)
        {
            Given(kernel, Person, InvoiceTo(Buyer1));
            if (i <= requested)
            {
                Given(kernel, Person, Send(Number(i)));
            }
        }

        return new SendRig(kernel, clock, new SeamChannel(clock, environment));
    }

    /// <summary>A request as a version before #925 stored it: it does not say which environment it was asked in.</summary>
    private static RecordedEvent GivenOlderRequest(InMemoryKernel kernel, string number = "SI-1")
    {
        kernel.Seed(Outbound(number), new EInvoiceSendRequested(Si, number, 1, FakeChannel.ChannelCode, TestJsonFormat.FormatCode, null, Si1Model(), "Europe/Tallinn"));
        return Request(kernel, number);
    }

    private static async Task LoseRowAsync(SendRig rig, RecordedEvent request) =>
        await rig.Waiting.RemoveAsync(Tenant, request.Stream, request.Version, Ct);

    // ---- The request says which environment it was asked in -------------------------------------------------------------------

    [Theory]
    [InlineData(EInvoiceEnvironments.Local)]
    [InlineData(EInvoiceEnvironments.Test)]
    [InlineData(EInvoiceEnvironments.Live)]
    public async Task ES29w_a_request_says_which_environment_it_was_asked_in(string environment)
    {
        // [SCENARIO] ES29w: by hand, in a simulation, and by an automatic send.
        var rig = Rig(posted: 2, requested: 1, environment);
        Assert.Equal(environment, Assert.IsType<EInvoiceSendRequested>(Request(rig.Kernel).Event).Environment);
        var simulated = await rig.Kernel.SimulateAsync(SignIn(rig.Kernel, Person), CommandPlan.Of(Send("SI-2")), Ct);
        Assert.Equal(environment, OneEvent<EInvoiceSendRequested>(simulated).Environment);

        RunOk(rig.Kernel, SetUp(autoSend: true));
        RunOk(rig.Kernel, InvoiceTo(Buyer1));
        Assert.Equal(EInvoiceOutcomeKind.Requested, (await rig.DeliverAsync(Posting(rig.Kernel, "SI-3"))).Kind);
        Assert.Equal(environment, Assert.IsType<EInvoiceSendRequested>(Request(rig.Kernel, "SI-3").Event).Environment);
    }

    // ---- Requests without a row --------------------------------------------------------------------------------------------------

    [Fact]
    public async Task ES29w1_a_request_that_lost_its_row_is_sent_again_under_the_same_key()
    {
        // [SCENARIO] ES29w1: the operator took the document and the answer was lost, so only the key keeps the buyer from
        // getting it twice. Changed by the review of #971: 3 hours pass, not 30; after 30 it is ES29w1a. Changed by the review
        // of #1010: a try reached the channel, so the row's 24 hours count from the request (ES29w1c).
        var rig = Rig(posted: 1, requested: 1);
        var request = Request(rig.Kernel);
        rig.Channel.LoseAnswer = _ => new EInvoiceChannelUnavailableException("timeout after 120 s");
        Assert.Equal(EInvoiceOutcomeKind.Waiting, (await rig.DeliverAsync(request)).Kind);
        await LoseRowAsync(rig, request);
        await rig.RoundsUntilAsync(T + TimeSpan.FromHours(3));
        Assert.Single(rig.Channel.Sends);
        Assert.Equal(OutboundEInvoiceStatus.Requested, OutboundState(rig.Kernel)!.Status);

        rig.Channel.LoseAnswer = null;
        rig.Restart();
        var now = rig.Clock.Now;
        var recovered = Assert.Single(await rig.Deliveries.RecoverAsync(Ct));

        Assert.Equal((EInvoiceOutcomeKind.Waiting, Si, "SI-1"), (recovered.Kind, recovered.DocumentType, recovered.DocumentNo));
        Assert.Single(rig.Channel.Sends); // the round sends, not the recovery
        var row = Assert.Single(await rig.RowsAsync());
        Assert.Equal((request.Stream, request.Version, request.CommittedAt, EInvoiceEnvironments.Local, false), (row.Stream, row.Version, row.FirstFailureAt, row.Environment, row.Answered));
        Assert.True(row.NextAt <= now, "The request is due at once.");

        Assert.Equal(EInvoiceOutcomeKind.Sent, Assert.Single(await rig.RoundAsync()).Kind);
        Assert.Equal(2, rig.Channel.Sends.Count);
        Assert.Equal(EInvoiceOutboundWorker.RecordCommandId(Tenant, request), rig.Channel.Sends[1].Message.MessageKey);
        Assert.Equal(rig.Channel.Sends[0].Message.MessageKey, rig.Channel.Sends[1].Message.MessageKey);
        Assert.Equal(rig.Channel.Sends[0].Message.Content.ToArray(), rig.Channel.Sends[1].Message.Content.ToArray());
        Assert.Single(rig.Channel.Delivered);
        Assert.Empty(await rig.RowsAsync());
    }

    [Fact]
    public async Task ES29w1a_a_request_that_lost_its_row_a_day_after_it_may_have_reached_the_channel_is_not_sent_again()
    {
        // [SCENARIO] ES29w1a (review of #971, written with the code): after 30 hours the channel may no longer know the key and
        // would take the file as a second e-invoice. The pin of the attempt keeps no time; it is never older than the request.
        var rig = Rig(posted: 1, requested: 1);
        var request = Request(rig.Kernel);
        rig.Channel.LoseAnswer = _ => new EInvoiceChannelUnavailableException("timeout after 120 s");
        Assert.Equal(EInvoiceOutcomeKind.Waiting, (await rig.DeliverAsync(request)).Kind);
        await LoseRowAsync(rig, request);
        await rig.RoundsUntilAsync(T + TimeSpan.FromHours(30));

        rig.Channel.LoseAnswer = null;
        rig.Restart();
        var recovered = Assert.Single(await rig.Deliveries.RecoverAsync(Ct));

        Assert.Equal((EInvoiceOutcomeKind.Failed, "SI-1"), (recovered.Kind, recovered.DocumentNo));
        var failed = Assert.Single(Logged<EInvoiceSendFailed>(rig.Kernel));
        Assert.Equal(ChannelUnavailable, failed.Code);
        Assert.Contains("It is not known whether the e-invoice arrived.", failed.Message, StringComparison.Ordinal);
        Assert.Empty(await rig.RowsAsync());
        Assert.Empty(await rig.RoundAsync());
        Assert.Single(rig.Channel.Sends);
    }

    [Fact]
    public async Task ES29w1c_a_request_that_lost_its_row_after_a_try_keeps_the_24_hours_of_the_request()
    {
        // [SCENARIO] ES29w1c (review of #1010, written with the code): found 23 hours after the request, it is tried in the hour
        // that is left, not for another 24. The channel knows a key for 24 hours after the first failure and until the next try,
        // and the first failure cannot have come before the request.
        var rig = Rig(posted: 1, requested: 1);
        var request = Request(rig.Kernel);
        rig.Channel.LoseAnswer = _ => new EInvoiceChannelUnavailableException("timeout after 120 s");
        Assert.Equal(EInvoiceOutcomeKind.Waiting, (await rig.DeliverAsync(request)).Kind);
        await LoseRowAsync(rig, request);
        rig.Clock.Advance(TimeSpan.FromHours(23));
        rig.Channel.LoseAnswer = null;
        rig.Channel.GoDown();
        rig.Restart();

        Assert.Equal(EInvoiceOutcomeKind.Waiting, Assert.Single(await rig.Deliveries.RecoverAsync(Ct)).Kind);
        Assert.Equal(request.CommittedAt, Assert.Single(await rig.RowsAsync()).FirstFailureAt);
        var before = rig.Channel.Sends.Count;
        await rig.RoundsUntilAsync(request.CommittedAt + TimeSpan.FromHours(24) - Minutes(1));

        Assert.True(rig.Channel.Sends.Count > before + 1, "It is tried again in the hour that is left.");
        Assert.Empty(Logged<EInvoiceSendFailed>(rig.Kernel));

        await rig.RoundsUntilAsync(request.CommittedAt + TimeSpan.FromHours(24) + Minutes(16));

        var failed = Assert.Single(Logged<EInvoiceSendFailed>(rig.Kernel));
        Assert.Equal(ChannelUnavailable, failed.Code);
        Assert.Contains("It is not known whether the e-invoice arrived.", failed.Message, StringComparison.Ordinal);
        Assert.Empty(await rig.RowsAsync());
        var sends = rig.Channel.Sends.Count;
        await rig.RoundsUntilAsync(request.CommittedAt + TimeSpan.FromHours(30));
        Assert.Equal(sends, rig.Channel.Sends.Count);
        Assert.Single(rig.Channel.Delivered);
    }

    [Fact]
    public async Task ES29w1b_a_request_that_never_reached_the_channel_gets_its_row_at_any_age()
    {
        // [SCENARIO] ES29w1b (review of #971, written with the code): without the pin of its attempt no try came as far as the
        // channel, so it is sent however old it is.
        var rig = Rig(posted: 1, requested: 1);
        rig.Clock.Advance(TimeSpan.FromHours(30));

        Assert.Equal(EInvoiceOutcomeKind.Waiting, Assert.Single(await rig.Deliveries.RecoverAsync(Ct)).Kind);
        Assert.Equal(rig.Clock.Now, Assert.Single(await rig.RowsAsync()).FirstFailureAt);

        Assert.Equal(EInvoiceOutcomeKind.Sent, Assert.Single(await rig.RoundAsync()).Kind);
        Assert.Single(rig.Channel.Sends);
        Assert.Empty(Logged<EInvoiceSendFailed>(rig.Kernel));
    }

    [Fact]
    public async Task ES29w2_after_a_rollback_only_what_is_pending_without_a_row_gets_one()
    {
        // [SCENARIO] ES29w2: an older version ran for a while and its subscriber passed SI-1 and SI-6. SI-2 waits, SI-3 is
        // sent, SI-4 failed, SI-5 was never asked for, and SI-6 is pending in its second attempt.
        var rig = Rig(posted: 6, requested: 4);
        RunOk(rig.Kernel, SetupAndSendTests.Sent(1) with { DocumentNo = "SI-3" });
        RunOk(rig.Kernel, SetupAndSendTests.Failed(1) with { DocumentNo = "SI-4" });
        RunOk(rig.Kernel, Send("SI-6"));
        RunOk(rig.Kernel, SetupAndSendTests.Failed(1) with { DocumentNo = "SI-6" });
        RunOk(rig.Kernel, Send("SI-6", reason: "Try again"));
        var waits = await rig.GivenRowAsync(Request(rig.Kernel, "SI-2"), T - TimeSpan.FromHours(3), T + TimeSpan.FromMinutes(10), failures: 12);
        var logged = rig.Kernel.Log.Count;

        var recovered = await rig.Deliveries.RecoverAsync(Ct);

        Assert.Equal(["SI-1", "SI-6"], recovered.Select(o => o.DocumentNo).Order(StringComparer.Ordinal));
        Assert.Equal(logged, rig.Kernel.Log.Count);
        Assert.Equal(3, (await rig.RowsAsync()).Count);
        Assert.Equal(waits, await rig.RowAsync(Request(rig.Kernel, "SI-2")));

        await rig.RoundAsync();

        Assert.Equal(["SI-1", "SI-6"], rig.Channel.SentNumbers.Order(StringComparer.Ordinal));
        Assert.Equal(
            EInvoiceOutboundWorker.RecordCommandId(Tenant, Request(rig.Kernel, "SI-6")),
            Assert.Single(rig.Channel.Sends, s => s.Message.DocumentNo == "SI-6").Message.MessageKey);
        Assert.Equal(2, Assert.Single(Logged<EInvoiceSent>(rig.Kernel), s => s.DocumentNo == "SI-6").Attempt);
    }

    [Fact]
    public async Task ES29w3_starting_again_does_not_start_the_24_hours_again()
    {
        // [SCENARIO] ES29w3: a server that restarts every few hours would otherwise never give up.
        var rig = Rig(posted: 1, requested: 1);
        rig.Channel.GoDown();
        await rig.Deliveries.RecoverAsync(Ct);
        for (var hours = 6; hours <= 24; hours += 6)
        {
            await rig.RoundsUntilAsync(T + TimeSpan.FromHours(hours) - Minutes(2));
            rig.Restart();
            Assert.Empty(await rig.Deliveries.RecoverAsync(Ct));
            Assert.Equal(T, Assert.Single(await rig.RowsAsync()).FirstFailureAt);
        }

        await rig.RoundsUntilAsync(T + TimeSpan.FromHours(24) + Minutes(16));

        Assert.Equal(ChannelUnavailable, Assert.Single(Logged<EInvoiceSendFailed>(rig.Kernel)).Code);
        Assert.Empty(await rig.RowsAsync());
        Assert.Empty(await rig.Deliveries.RecoverAsync(Ct));
    }

    // ---- Another environment ---------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("test", "live", true)]
    [InlineData("test", "live", false)]
    [InlineData("live", "test", true)]
    [InlineData("local", "live", true)]
    public async Task ES29w4_a_request_of_another_environment_is_not_sent(string asked, string now, bool recovered)
    {
        // [SCENARIO] ES29w4: never tried, so there was no row to say it. The send loop finds it at its start, or the log
        // delivers it for the first time.
        var rig = Rig(posted: 1, requested: 1, asked);
        var channel = new SeamChannel(rig.Clock, now);
        rig.Restart([channel]);

        if (recovered)
        {
            Assert.Equal(EInvoiceOutcomeKind.Waiting, Assert.Single(await rig.Deliveries.RecoverAsync(Ct)).Kind);
            Assert.Equal(asked, Assert.Single(await rig.RowsAsync()).Environment);
        }
        else
        {
            await rig.DeliverAsync(Request(rig.Kernel));
        }

        await rig.RoundsUntilAsync(T + Minutes(20));

        Assert.Empty(channel.Calls);
        Assert.Empty(rig.Channel.Calls);
        Assert.Empty(await rig.RowsAsync());
        var failed = Assert.Single(Logged<EInvoiceSendFailed>(rig.Kernel));
        Assert.Equal(("SI-1", ChannelUnavailable), (failed.DocumentNo, failed.Code));
        Assert.Matches($@"\b{asked}\b", failed.Message);
        Assert.Matches($@"\b{now}\b", failed.Message);
    }

    [Fact]
    public async Task ES29w4a_a_request_goes_by_the_environment_it_was_asked_in_not_by_its_row()
    {
        // [SCENARIO] ES29w4a (review of #1010, written with the code): the row says `live`, and so does the channel now, but the
        // request was asked in `test`. A test invoice must not go to a buyer.
        var rig = Rig(posted: 1, requested: 1, EInvoiceEnvironments.Test);
        var request = Request(rig.Kernel);
        var channel = new SeamChannel(rig.Clock, EInvoiceEnvironments.Live);
        rig.Restart([channel]);
        await rig.Waiting.SaveAsync(
            new EInvoiceWaiting(Tenant, request.Stream, request.Version, T, T + Minutes(1), 1, "connection refused", EInvoiceEnvironments.Live), Ct);

        await rig.RoundsUntilAsync(T + Minutes(20));

        Assert.Empty(channel.Calls);
        Assert.Empty(rig.Channel.Calls);
        Assert.Empty(await rig.RowsAsync());
        var failed = Assert.Single(Logged<EInvoiceSendFailed>(rig.Kernel));
        Assert.Equal(("SI-1", ChannelUnavailable), (failed.DocumentNo, failed.Code));
        Assert.Matches(@"\btest\b", failed.Message);
        Assert.Matches(@"\blive\b", failed.Message);
    }

    // ---- Older requests ----------------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ES29w5_an_older_request_is_not_sent_and_a_person_can_send_it_again(bool recovered)
    {
        // [SCENARIO] ES29w5: found at the start, or delivered by the log for the first time.
        var rig = Rig(posted: 1, requested: 0);
        var request = GivenOlderRequest(rig.Kernel);

        var outcome = recovered ? Assert.Single(await rig.Deliveries.RecoverAsync(Ct)) : await rig.DeliverAsync(request);

        Assert.Equal((EInvoiceOutcomeKind.Failed, "SI-1"), (outcome.Kind, outcome.DocumentNo));
        Assert.Empty(rig.Channel.Calls);
        Assert.Empty(await rig.RowsAsync());
        var failed = Assert.Single(Logged<EInvoiceSendFailed>(rig.Kernel));
        Assert.Equal((1, ChannelUnavailable), (failed.Attempt, failed.Code));
        Assert.Contains("environment", failed.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("not known", failed.Message, StringComparison.OrdinalIgnoreCase); // an earlier version may have sent it
        Assert.Equal("failed", (await ViewAsync(rig.Kernel)).Status);
        Assert.Empty(await rig.Deliveries.RecoverAsync(Ct));

        // The way to ask again is the one for every failed attempt.
        Assert.Equal(EInvoiceErrors.ReasonRequired, Assert.Single(Run(rig.Kernel, Send()).Errors).Code);
        RunOk(rig.Kernel, Send(reason: "The buyer did not get it"));
        Assert.Equal(EInvoiceOutcomeKind.Sent, (await rig.DeliverAsync(Request(rig.Kernel))).Kind);
        Assert.Equal(2, Assert.Single(Logged<EInvoiceSent>(rig.Kernel)).Attempt);
        Assert.Single(rig.Channel.Sends);
    }

    [Fact]
    public async Task ES29w5_an_older_request_whose_row_is_there_goes_by_the_row()
    {
        // [SCENARIO] ES29w5, the other half: the row says which environment it waits for, so it is sent.
        var rig = Rig(posted: 1, requested: 0);
        await rig.GivenRowAsync(GivenOlderRequest(rig.Kernel), T - Minutes(60), T - Minutes(1));

        Assert.Empty(await rig.Deliveries.RecoverAsync(Ct));
        Assert.Equal(EInvoiceOutcomeKind.Sent, Assert.Single(await rig.RoundAsync()).Kind);

        Assert.Empty(Logged<EInvoiceSendFailed>(rig.Kernel));
    }

    // ---- Several servers, many requests, a log that fails -----------------------------------------------------------------------

    [Fact]
    public async Task ES29w6_two_servers_that_start_at_once_give_every_request_one_row_and_the_buyer_one_document()
    {
        // [SCENARIO] ES29w6: one database, one operator. On PostgreSQL with the lease it is in EInvoiceChannelSeamHostTests.
        var first = Rig(posted: 20, requested: 20);
        var second = new SendRig(first.Kernel, first.Clock, first.Channel, waiting: first.Waiting);

        await Task.WhenAll(Task.Run(() => first.Deliveries.RecoverAsync(Ct), Ct), Task.Run(() => second.Deliveries.RecoverAsync(Ct), Ct));

        var rows = await first.RowsAsync();
        Assert.Equal(20, rows.Count);
        Assert.Equal(20, rows.Select(r => r.Stream).Distinct().Count());

        await first.RoundAsync();
        Assert.Equal(20, first.Channel.Sends.Count);

        // The second server looked before the first one sent, and writes its row only now.
        await second.Waiting.AddAsync(rows[0], Ct);
        Assert.Equal(EInvoiceOutcomeKind.AlreadyRecorded, Assert.Single(await second.RoundAsync()).Kind);
        Assert.Equal(20, first.Channel.Sends.Count);
        Assert.Empty(await first.RowsAsync());
    }

    [Fact]
    public async Task ES29w7_every_pending_request_is_found_however_many_there_are()
    {
        // [SCENARIO] ES29w7: more than any page of a list.
        const int Many = 1_200;
        var rig = Rig(posted: 0, requested: 0);
        for (var i = 1; i <= Many; i++)
        {
            rig.Kernel.Seed(
                Outbound(Number(i)),
                new EInvoiceSendRequested(Si, Number(i), 1, FakeChannel.ChannelCode, TestJsonFormat.FormatCode, null, Si1Model(), "Europe/Tallinn", EInvoiceEnvironments.Local));
        }

        Assert.Equal(Many, (await rig.Deliveries.RecoverAsync(Ct)).Count);

        Assert.Equal(Many, (await rig.RowsAsync()).Count);
    }

    /// <summary>An event log in which one stream cannot be read.</summary>
    private sealed class OneBrokenStream(IStreamLog inner, StreamId broken) : IStreamLog
    {
        public bool Broken { get; set; } = true;

        public Task<IReadOnlyList<RecordedEvent>> ReadStreamAsync(TenantId tenant, StreamId stream, CancellationToken cancellationToken = default) =>
            Broken && stream == broken
                ? Task.FromException<IReadOnlyList<RecordedEvent>>(new IOException("The log could not be read."))
                : inner.ReadStreamAsync(tenant, stream, cancellationToken);
    }

    [Fact]
    public async Task ES29w8_a_request_that_cannot_be_read_does_not_keep_the_others_from_their_rows()
    {
        // [SCENARIO] ES29w8: it is found at the next start.
        var made = Rig(posted: 3, requested: 3);
        var log = new OneBrokenStream(made.Kernel, Outbound("SI-2"));
        var rig = new SendRig(made.Kernel, made.Clock, made.Channel, log: log);

        Assert.Equal(["SI-1", "SI-3"], (await rig.Deliveries.RecoverAsync(Ct)).Select(o => o.DocumentNo).Order(StringComparer.Ordinal));

        log.Broken = false;
        Assert.Equal("SI-2", Assert.Single(await rig.Deliveries.RecoverAsync(Ct)).DocumentNo);
        Assert.Empty(Logged<EInvoiceSendFailed>(made.Kernel));
    }
}
