using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.EInvoicing.Tests.EInvoicingTestData;

namespace NewDay.Modules.EInvoicing.Tests;

/// <summary>
/// docs/specs/e-invoice-channel-seams.md, decision 24 when something fails: an operator that is out, hangs or misbehaves, a
/// server that dies (ES56, ES57a), and an operator's text, which comes from outside (decision 12).
/// </summary>
public sealed class ConnectChannelOutageTests
{
    private const string Fake = FakeChannel.ChannelCode;

    private const string Key = "k3y-1234";

    private static readonly TimeSpan Minute = TimeSpan.FromMinutes(1);

    [Fact]
    public async Task ES56_an_unreachable_operator_is_asked_for_a_day_and_then_the_request_fails()
    {
        // [SCENARIO] ES56
        var rig = ConnectRig.Create();
        rig.Channel.Fault = () => new EInvoiceChannelUnavailableException("connection refused");
        var request = rig.AskConnect();

        Assert.Equal(EInvoiceOutcomeKind.Waiting, (await rig.Send.DeliverAsync(request)).Kind);
        Assert.NotNull(await rig.Send.RowAsync(request));

        await rig.Send.RoundsUntilAsync(Start.AddHours(23));
        Assert.Equal((false, EInvoiceConnectionOperation.Connect, null), (rig.State()!.Connected, rig.State()!.Pending, rig.State()!.Error));
        Assert.Single(rig.Events());
        Assert.InRange(rig.Channel.Asked.Count, 5, 23 * 60);

        await rig.Send.RoundsUntilAsync(Start.AddHours(24.5));

        var failed = Assert.IsType<EInvoiceChannelConnectionFailed>(rig.Events()[^1]);
        Assert.Equal((Fake, EInvoiceConnectionOperation.Connect, "e-invoice.channel-unavailable"), (failed.Channel, failed.Operation, failed.Code));
        Assert.True(rig.Recorded()[^1].CommittedAt >= Start.AddHours(24), "It was given up before a day was over.");
        Assert.Equal((false, null, "e-invoice.channel-unavailable"), (rig.State()!.Connected, rig.State()!.Pending, rig.State()!.Error?.Code));
        Assert.Empty(await rig.Send.RowsAsync());
        var asked = rig.Channel.Asked.Count;
        await rig.Send.RoundsUntilAsync(rig.Clock.Now.AddHours(1));
        Assert.Equal(asked, rig.Channel.Asked.Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ES56_a_request_whose_answer_was_not_stored_ends_after_a_day_too(bool accepted)
    {
        // [SCENARIO] ES56 and ES57a together: the operator answered, the answer was not stored, and then the operator is out for
        // good. A pending request blocks every other one, so it must end, also when the operator may have said yes.
        var rig = ConnectRig.Create();
        if (!accepted)
        {
            rig.Channel.Refuse("fake.no", "Another operator is active");
        }

        var request = rig.AskConnect();
        rig.Dead = true;
        await Record.ExceptionAsync(() => rig.Send.DeliverAsync(request));
        rig.Dead = false;
        rig.Channel.Fault = () => new EInvoiceChannelUnavailableException("connection refused");
        rig.Send.Restart();
        await rig.Send.DeliverAsync(request);

        await rig.Send.RoundsUntilAsync(Start.AddHours(25));

        Assert.Equal((false, null, "e-invoice.channel-unavailable"), (rig.State()!.Connected, rig.State()!.Pending, rig.State()!.Error?.Code));
        Assert.Empty(await rig.Send.RowsAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ES56_an_operator_that_comes_back_answers_the_waiting_request(bool restarted)
    {
        // [SCENARIO] ES56, ending well: the row survives a restart.
        var rig = ConnectRig.Create();
        rig.Channel.Fault = () => new EInvoiceChannelUnavailableException("connection refused");
        await rig.Send.DeliverAsync(rig.AskConnect(sendOnly: true));
        rig.Channel.Fault = null;
        if (restarted)
        {
            rig.Send.Restart();
        }

        await rig.Send.RoundsUntilAsync(Start.AddMinutes(5));

        Assert.Equal([true, true], rig.Channel.Asked.Select(a => a.SendOnly));
        Assert.True(rig.Channel.Asked[1].At - rig.Channel.Asked[0].At >= EInvoiceDeliveries.CallPause);
        Assert.Equal((true, true, null, null), (rig.State()!.Connected, rig.State()!.SendOnly, rig.State()!.Pending, rig.State()!.Error));
        Assert.Empty(await rig.Send.RowsAsync());
    }

    [Fact]
    public async Task A_request_whose_waiting_row_was_lost_is_found_again()
    {
        // [SCENARIO] Decision 11a: "a request gets its row back" when the send loop starts.
        var rig = ConnectRig.Create();
        rig.Channel.Fault = () => new EInvoiceChannelUnavailableException("connection refused");
        var request = rig.AskConnect();
        await rig.Send.DeliverAsync(request);
        await rig.Send.Waiting.RemoveAsync(Tenant, request.Stream, request.Version, Ct);
        rig.Channel.Fault = null;
        rig.Send.Restart();

        await rig.Send.Deliveries.RecoverAsync(Ct);
        await rig.Send.RoundsUntilAsync(Start.AddMinutes(20));

        Assert.Equal((true, null), (rig.State()!.Connected, rig.State()!.Pending));
    }

    [Fact]
    public async Task ES57a_a_repeat_after_a_crash_that_the_operator_refuses_shows_its_text()
    {
        // [SCENARIO] ES57a: the operator said yes, the server died before that was stored, and the repeat is refused.
        var rig = new ConnectRig(more: [SetUp(), Si1()]);
        var request = rig.AskConnect();
        rig.Dead = true;
        await Record.ExceptionAsync(() => rig.Send.DeliverAsync(request));
        Assert.Single(rig.Channel.Asked);
        Assert.Equal(EInvoiceConnectionOperation.Connect, rig.State()!.Pending);

        rig.Dead = false;
        rig.Channel.Refuse("fake.exists", "The agreement exists");
        rig.Send.Restart();
        await rig.Send.DeliverAsync(request);
        await rig.Send.RoundsUntilAsync(Start.AddMinutes(20));

        Assert.Equal(2, rig.Channel.Asked.Count);
        Assert.Equal(new EInvoiceChannelConnectionFailed(Fake, EInvoiceConnectionOperation.Connect, "fake.exists", "The agreement exists"), rig.Events()[^1]);
        Assert.Equal((false, null), (rig.State()!.Connected, rig.State()!.Pending));
        RunOk(rig.Kernel, Send());
        await rig.Send.DeliverAsync(SeamKit.Request(rig.Kernel));
        Assert.Equal(OutboundEInvoiceStatus.Sent, OutboundState(rig.Kernel)?.Status);
    }

    [Fact]
    public async Task Two_workers_with_one_request_record_one_answer()
    {
        // [INVARIANT] An instance that lost its lease may still be in the call when the next one asks.
        var rig = ConnectRig.Create();
        var request = rig.AskConnect();
        var both = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        rig.Channel.Slow = async cancellation =>
        {
            if (rig.Channel.Asked.Count >= 2)
            {
                both.TrySetResult();
            }

            await both.Task.WaitAsync(TimeSpan.FromSeconds(10), cancellation);
        };
        var first = rig.Send.Deliveries;
        rig.Send.Restart();

        await Task.WhenAll(Task.Run(() => first.HandleAsync(request, Ct), Ct), Task.Run(() => rig.Send.Deliveries.HandleAsync(request, Ct), Ct));

        Assert.Single(rig.Events().OfType<EInvoiceChannelConnected>());
        Assert.Equal(2, rig.Events().Count);
        Assert.Null(rig.State()!.Pending);
    }

    [Theory]
    [InlineData("test", "live")]
    [InlineData("live", "test")]
    public async Task A_waiting_request_of_another_environment_ends_without_a_call(string before, string after)
    {
        // [SCENARIO] Decision 2 and ES29k for a connection: an agreement asked for at the test service is not made at the live one.
        var rig = new ConnectRig(before, more: [SetUp()]);
        rig.Channel.Fault = () => new EInvoiceChannelUnavailableException("connection refused");
        await rig.Send.DeliverAsync(rig.AskConnect(environment: before, number: CompanyRegNo));
        var now = new OnboardingChannel(rig.Clock, after);
        rig.Send.Restart([now]);

        await rig.Send.RoundsUntilAsync(Start.AddMinutes(20));

        Assert.Empty(now.Asked);
        Assert.Equal((false, null, "e-invoice.channel-unavailable"), (rig.State()!.Connected, rig.State()!.Pending, rig.State()!.Error?.Code));
        Assert.Empty(await rig.Send.RowsAsync());
    }

    public static MatrixTheoryData<bool, bool, bool> Rowless => new([false, true], [false, true], [false, true]);

    [Theory]
    [MemberData(nameof(Rowless))]
    public async Task A_request_without_a_row_is_carried_out_in_its_own_environment(bool disconnect, bool beforeTheRestart, bool recovered)
    {
        // [SCENARIO] Decision 24 as clarified for #84: the event names the environment, so neither a missing row nor a restart
        // in between keeps it from being carried out.
        var rig = new ConnectRig("test", more: [SetUp()]);
        var channel = await RowlessAsync(rig, new OnboardingChannel(rig.Clock, "test"), disconnect, beforeTheRestart, recovered);

        Assert.Equal(disconnect ? EInvoiceConnectionOperation.Disconnect : EInvoiceConnectionOperation.Connect, Assert.Single(channel.Asked).Operation);
        Assert.Equal((!disconnect, null, null), (rig.State()!.Connected, rig.State()!.Pending, rig.State()!.Error));
        Assert.Equal("test", rig.State()!.Environment);
        Assert.Empty(await rig.Send.RowsAsync());
    }

    [Theory]
    [MemberData(nameof(Rowless))]
    public async Task A_request_without_a_row_is_not_carried_out_in_another_environment(bool disconnect, bool beforeTheRestart, bool recovered)
    {
        // [SCENARIO] The same clarification. Not before the restart: an instance that still describes the test service took the
        // request while one that talks to the live service runs already, so the time of the request says nothing.
        var rig = new ConnectRig("test", more: [SetUp()]);
        var live = await RowlessAsync(rig, new OnboardingChannel(rig.Clock, "live"), disconnect, beforeTheRestart, recovered);

        Assert.Empty(live.Asked);
        Assert.Empty(rig.Channel.Asked);
        var failed = Assert.IsType<EInvoiceChannelConnectionFailed>(rig.Events()[^1]);
        Assert.Equal((disconnect ? EInvoiceConnectionOperation.Disconnect : EInvoiceConnectionOperation.Connect, "e-invoice.channel-unavailable"), (failed.Operation, failed.Code));
        Assert.Equal((false, null), (rig.State()!.Connected, rig.State()!.Pending));
        Assert.Empty(await rig.Send.RowsAsync());
    }

    /// <summary>A request that never had a row reaches a server that talks to <paramref name="channel"/>: from the log, or found when the send loop starts.</summary>
    private static async Task<OnboardingChannel> RowlessAsync(ConnectRig rig, OnboardingChannel channel, bool disconnect, bool beforeTheRestart, bool recovered)
    {
        RecordedEvent Ask() => disconnect ? rig.AskDisconnect() : rig.AskConnect();
        var request = beforeTheRestart ? Ask() : null;
        rig.Clock.Advance(Minute);
        rig.Send.Restart([channel]);
        rig.Clock.Advance(Minute);
        request ??= Ask();
        Assert.Empty(await rig.Send.RowsAsync()); // Test setup: no row says where it belongs.

        if (recovered)
        {
            await rig.Send.Deliveries.RecoverAsync(Ct);
        }
        else
        {
            await rig.Send.DeliverAsync(request);
        }

        await rig.Send.RoundsUntilAsync(rig.Clock.Now.AddMinutes(20));
        return channel;
    }

    [Fact]
    public async Task A_server_without_the_channel_ends_the_request()
    {
        // [SCENARIO] As for a send: never left pending, because a pending request blocks the next one.
        var rig = ConnectRig.Create();
        rig.Send.Restart([]);

        await rig.Send.DeliverAsync(rig.AskConnect());

        Assert.Equal((null, "e-invoice.channel-unavailable"), (rig.State()!.Pending, rig.State()!.Error?.Code));
    }

    [Fact]
    public async Task An_operator_that_never_answers_counts_as_unreachable()
    {
        // [SCENARIO] Decision 11: the call has a time limit, and an unreachable operator is left alone for a minute.
        var rig = new ConnectRig(options: SeamKit.NoPdf with { CallTimeout = TimeSpan.FromSeconds(2) }, more: [SetUp()]);
        rig.Channel.Slow = cancellation => Task.Delay(Timeout.Infinite, cancellation);

        var outcome = await rig.Send.DeliverAsync(rig.AskConnect()).WaitAsync(TimeSpan.FromSeconds(30), Ct);

        Assert.Equal(EInvoiceOutcomeKind.Waiting, outcome.Kind);
        Assert.Equal(EInvoiceConnectionOperation.Connect, rig.State()!.Pending);
    }

    [Fact]
    public async Task A_request_during_the_pause_waits_without_a_call()
    {
        // [SCENARIO] Decision 11: the pause is the channel's, whatever could not reach it.
        var rig = new ConnectRig(more: [SetUp(), Si1(), Send()]);
        rig.Channel.GoDown();
        await rig.Send.DeliverAsync(SeamKit.Request(rig.Kernel));
        var request = rig.AskConnect();

        Assert.Equal(EInvoiceOutcomeKind.Waiting, (await rig.Send.DeliverAsync(request)).Kind);
        Assert.Empty(rig.Channel.Asked);

        rig.Channel.ComeUp();
        await rig.Send.RoundsUntilAsync(Start.AddMinutes(5));
        Assert.Single(rig.Channel.Asked);
        Assert.True(rig.State()!.Connected);
    }

    [Fact]
    public async Task A_defect_in_the_connector_ends_the_request_after_five_tries()
    {
        // [SCENARIO] A poison event neither blocks the log nor leaves the company pending for ever.
        var rig = ConnectRig.Create();
        rig.Channel.Fault = () => new InvalidOperationException($"defect at https://operator.example/api?key={Key}");
        var request = rig.AskConnect();

        for (var i = 0; i < 5 && rig.State()!.Pending is not null; i++)
        {
            await Record.ExceptionAsync(() => rig.Send.DeliverAsync(request));
            rig.Clock.Advance(Minute);
        }

        await rig.Send.RoundsUntilAsync(rig.Clock.Now.AddMinutes(20));

        Assert.Equal(5, rig.Channel.Asked.Count);
        var failed = Assert.Single(rig.Events().OfType<EInvoiceChannelConnectionFailed>());
        Assert.Equal((EInvoiceConnectionOperation.Connect, "e-invoice.channel-rejected"), (failed.Operation, failed.Code));
        Assert.DoesNotContain(Key, failed.Message, StringComparison.Ordinal);
        Assert.Null(rig.State()!.Pending);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task An_operators_text_is_cleaned_before_it_is_stored(bool accepted)
    {
        // [SCENARIO] Decision 12 and ES29o for a connection: one line, at most 200 characters, no address with a key.
        var rig = ConnectRig.Create();
        var dirty = $"Confirm it https://operator.example/api?key={Key}\0 now\r\nsecond line {new string('x', 100_000)}";
        if (accepted)
        {
            rig.Channel.Accept(dirty);
        }
        else
        {
            rig.Channel.Refuse("fake.closed", dirty);
        }

        await rig.Send.DeliverAsync(rig.AskConnect());

        var stored = accepted ? rig.State()!.Detail : rig.State()!.Error?.Message;
        Assert.NotNull(stored);
        Assert.StartsWith("Confirm it", stored, StringComparison.Ordinal);
        Assert.InRange(stored.Length, 1, 200);
        Assert.DoesNotContain(stored, char.IsControl);
        Assert.DoesNotContain(Key, stored, StringComparison.Ordinal);
        Assert.DoesNotContain("second line", stored, StringComparison.Ordinal);
        Assert.DoesNotContain(Key, Json(rig.Kernel.Log.Select(e => e.Event)), StringComparison.Ordinal);
        ReplayAssert.RebuildsIdenticalState(rig.Kernel);
    }
}
