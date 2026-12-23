using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.EInvoicing.Tests.EInvoicingTestData;
using static NewDay.Modules.EInvoicing.Tests.SeamKit;

namespace NewDay.Modules.EInvoicing.Tests;

/// <summary>
/// docs/specs/e-invoice-channel-seams.md, decisions 11 and 12, the open points of the review of #899 (ES29p2, ES29q1, ES29s1,
/// ES29s2). Written with the code, not before it: an operator's answer that could not be recorded outlives an outage of more
/// than a day, a question about a delivery has a time limit, and a clock that was set back holds nothing up.
/// </summary>
public sealed class SendOpenPointTests
{
    private static readonly DateTimeOffset T = Start;

    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(10);

    private static TimeSpan Minutes(double minutes) => TimeSpan.FromMinutes(minutes);

    /// <summary>SI-1, SI-2, … posted without auto-send and requested by a person.</summary>
    private static Command[] Requested(int count) =>
    [
        SetUp(), Customer(Buyer1, "Acme", "10000001", country: Home),
        .. Enumerable.Range(1, count).SelectMany(i => new Command[] { InvoiceTo(Buyer1), Send("SI-" + i.ToString(System.Globalization.CultureInfo.InvariantCulture)) }),
    ];

    // ---- ES29p2: answered, and not recorded ----------------------------------------------------------------------------------

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task ES29p2_an_answer_that_was_not_recorded_is_never_given_up_whatever_fails_afterwards(bool accepts, bool unreachable)
    {
        // [SCENARIO] ES29p2: the operator answers at T and the database takes nothing. A minute later the database is back, but
        // now the operator cannot be reached, or its connector breaks in a way nobody expected, for 30 hours. Neither the 24
        // hours nor the five tries end the row, also not after a restart, which forgets everything that is only in memory.
        var clock = new TestClock(T);
        var kernel = NewCompanyKernel(clock, Requested(1));
        var stores = false;
        var channel = new SeamChannel(clock) { Reject = accepts ? null : _ => new EInvoiceProblem("operator.no-such-buyer", "The buyer is not known.") };
        var rig = new SendRig(kernel, clock, channel, workerKernel: new UnstorableKernel(kernel, _ => !stores));
        var request = Request(kernel);
        Assert.Equal(EInvoiceOutcomeKind.Waiting, (await rig.DeliverAsync(request)).Kind);
        Assert.True((await rig.RowAsync(request))!.Answered);

        stores = true;
        channel.SendFault = _ => unreachable ? new EInvoiceChannelUnavailableException("connection refused") : new InvalidOperationException("a defect");
        await rig.RoundsUntilAsync(T + Minutes(60));
        rig.Restart();

        // The log hands it over again, more often than an unexpected error may happen: that must neither call anybody nor throw,
        // for what throws holds up the log, and this row has no limit after which it would end.
        var calls = channel.Calls.Count;
        for (var delivery = 0; delivery < 6; delivery++)
        {
            Assert.Equal(EInvoiceOutcomeKind.Waiting, (await rig.DeliverAsync(request)).Kind);
        }

        Assert.Equal(calls, channel.Calls.Count);
        await rig.RoundsUntilAsync(T + TimeSpan.FromHours(30));

        Assert.Empty(Logged<EInvoiceSendFailed>(kernel));
        Assert.Equal(OutboundEInvoiceStatus.Requested, OutboundState(kernel)!.Status);
        Assert.True((await rig.RowAsync(request))!.Answered);
        Assert.True(channel.Calls.Count > calls + 24, "Test setup: the rounds must have gone on trying.");

        channel.ComeUp();
        await rig.RoundsUntilAsync(T + TimeSpan.FromHours(30) + Minutes(16));

        Assert.Empty(await rig.RowsAsync());
        Assert.Single(channel.Sends.Select(s => s.Message.MessageKey).Distinct());
        if (accepts)
        {
            Assert.True(Assert.Single(Logged<EInvoiceSent>(kernel)).AlreadySent);
            Assert.Empty(Logged<EInvoiceSendFailed>(kernel));
            Assert.Single(channel.Delivered);
        }
        else
        {
            var failed = Assert.Single(Logged<EInvoiceSendFailed>(kernel));
            Assert.Equal(("operator.no-such-buyer", "The buyer is not known."), (failed.Code, failed.Message));
            Assert.Empty(Logged<EInvoiceSent>(kernel));
        }
    }

    // ---- ES29q1: a question about a delivery ------------------------------------------------------------------------------------

    [Fact]
    public async Task ES29q1_a_question_about_a_delivery_that_is_not_answered_ends_the_refresh()
    {
        // [SCENARIO] ES29q1: the connector blocks before it awaits anything, so no cancellation reaches it. The refresh ends as
        // if the channel could not be reached, and gives its lease back: two minutes later the company is asked about again, not
        // only when the lease of five minutes has run out.
        var clock = new TestClock(T);
        var kernel = NewCompanyKernel(clock, [.. Requested(1), SetupAndSendTests.Sent(1)]);
        using var never = new ManualResetEventSlim();
        var channel = new SeamChannel(clock)
        {
            Report = _ =>
            {
                never.Wait(Patience);
                return null;
            },
        };
        var rig = new SendRig(kernel, clock, channel);
        // The limit is real time. 3 s, as in ES29q (the review of #1010): 200 ms could run out on a loaded machine before the
        // call was even started; the question still has to wait the whole limit out.
        var worker = new EInvoiceOutboundWorker(
            kernel, kernel, rig.Content, EInvoiceProviders.Of(AllModules()), [channel], Tenant,
            NoPdf with { Time = clock, CallTimeout = TimeSpan.FromSeconds(3) }, new InMemoryEInvoicePollLeases(), "instance-a");

        var ended = await Assert.ThrowsAsync<EInvoiceChannelUnavailableException>(() => worker.RefreshStatusesAsync(Company, Ct).WaitAsync(Patience, Ct));
        never.Set();

        Assert.Equal("no answer within 3 s", ended.Message);
        Assert.Empty(Logged<EInvoiceDeliveryStatusRecorded>(kernel));

        channel.Report = _ => new EInvoiceDeliveryReport(EInvoiceDeliveryState.Delivered, null);
        clock.Advance(EInvoiceWorkerOptions.DefaultStatusRefreshInterval);
        Assert.Equal(EInvoiceOutcomeKind.StatusRecorded, Assert.Single(await worker.RefreshStatusesAsync(Company, Ct)).Kind);
        Assert.Equal(EInvoiceDeliveryState.Delivered, Assert.Single(Logged<EInvoiceDeliveryStatusRecorded>(kernel)).Status);
    }

    [Fact]
    public void ES29q1_a_call_may_take_three_minutes_when_nobody_says_otherwise() =>
        Assert.Equal(TimeSpan.FromMinutes(3), EInvoiceWorkerOptions.DefaultCallTimeout);

    // ---- ES29s1, ES29s2: a clock that was set back ----------------------------------------------------------------------------------

    [Fact]
    public async Task ES29s1_a_pause_that_began_in_the_future_lasts_a_minute_from_now()
    {
        // [SCENARIO] ES29s1: the operator could not be reached at T, then the clock is set back a day. Without the rule nothing
        // would be sent for a day and a minute.
        var rig = SendRig.Create(new TestClock(T), Requested(2));
        rig.Channel.GoDown();
        await rig.DeliverAsync(Request(rig.Kernel, "SI-1"));
        rig.Channel.ComeUp();

        rig.Clock.Now = T - TimeSpan.FromDays(1);
        Assert.Equal(EInvoiceOutcomeKind.Waiting, (await rig.DeliverAsync(Request(rig.Kernel, "SI-2"))).Kind);
        Assert.Single(rig.Channel.Calls);
        rig.Clock.Advance(TimeSpan.FromSeconds(59));
        Assert.True(rig.Pause.IsOn(rig.Channel.Code));

        rig.Clock.Advance(TimeSpan.FromSeconds(1));
        await rig.RoundAsync();

        Assert.Equal(["SI-1", "SI-1", "SI-2"], rig.Channel.SentNumbers.Order(StringComparer.Ordinal));
        Assert.Equal(2, Logged<EInvoiceSent>(rig.Kernel).Count);
        Assert.Empty(await rig.RowsAsync());
    }

    [Fact]
    public async Task ES29s2_a_first_failure_that_lies_in_the_future_counts_from_now()
    {
        // [SCENARIO] ES29s2: SI-1 and SI-2 wait since T, then the clock is set back two days. Both get their 24 hours from the
        // first round after that, also SI-2, which that round does not reach because the channel is out for SI-1 already; and
        // also after a restart. Without the rule they would wait for three days.
        var rig = SendRig.Create(new TestClock(T), Requested(2));
        rig.Channel.GoDown();
        await rig.DeliverAsync(Request(rig.Kernel, "SI-1"));
        await rig.DeliverAsync(Request(rig.Kernel, "SI-2"));
        await rig.RoundsUntilAsync(T + Minutes(60));

        var back = T - TimeSpan.FromDays(2);
        rig.Clock.Now = back;
        await rig.RoundsUntilAsync(back + Minutes(1));
        Assert.Equal([back + Minutes(1), back + Minutes(1)], (await rig.RowsAsync()).Select(r => r.FirstFailureAt));

        rig.Restart();
        await rig.RoundsUntilAsync(back + TimeSpan.FromHours(24));
        Assert.Empty(Logged<EInvoiceSendFailed>(rig.Kernel));
        Assert.Equal(2, (await rig.RowsAsync()).Count);
        await rig.RoundsUntilAsync(back + TimeSpan.FromHours(24) + Minutes(17));

        Assert.Equal([EInvoiceErrors.ChannelUnavailable, EInvoiceErrors.ChannelUnavailable], Logged<EInvoiceSendFailed>(rig.Kernel).Select(f => f.Code));
        Assert.Empty(await rig.RowsAsync());
    }
}
