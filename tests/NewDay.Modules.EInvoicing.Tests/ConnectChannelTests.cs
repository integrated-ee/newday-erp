using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.EInvoicing.Tests.EInvoicingTestData;

namespace NewDay.Modules.EInvoicing.Tests;

/// <summary>
/// docs/specs/e-invoice-channel-seams.md, decision 24: connecting and disconnecting a company at an e-invoice operator. ES50 to
/// ES55a, ES57 and ES58. Error codes are literals: the contract is the text.
/// </summary>
public sealed class ConnectChannelTests
{
    private const string Fake = FakeChannel.ChannelCode;

    private static readonly DateTimeOffset ConfirmBy = new(2026, 11, 12, 10, 0, 0, TimeSpan.Zero);

    // ---- The commands --------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(false, "local")]
    [InlineData(true, "local")]
    [InlineData(true, "test")]
    [InlineData(false, "live")]
    public void ES50_a_person_connects_and_the_request_is_pending(bool sendOnly, string environment)
    {
        // [SCENARIO] ES50, simulated and executed: the same event, nothing written by the dry run, the operator not called.
        // The event names the environment the channel is described in, as a send request does.
        var rig = new ConnectRig(environment, more: [SetUp()]);
        var command = new ConnectEInvoiceChannel(Id(), sendOnly, environment, CompanyRegNo);
        var log = rig.Kernel.Log.Count;

        var simulated = rig.Kernel.Simulate(SignIn(rig.Kernel, Person), CommandPlan.Of(command));

        Assert.True(simulated.Succeeded && !simulated.Committed, Json(simulated.Errors));
        Assert.Equal(log, rig.Kernel.Log.Count);
        Assert.Null(rig.State());

        var executed = RunOk(rig.Kernel, command);

        Assert.Equal(Json(simulated.Events.Select(e => e.Event)), Json(executed.Events.Select(e => e.Event)));
        Assert.Equal([new EInvoiceChannelConnectRequested(Fake, sendOnly, environment, CompanyRegNo)], rig.Events());
        Assert.Single(executed.Events);
        var state = rig.State();
        Assert.Equal((Fake, false, EInvoiceConnectionOperation.Connect), (state?.Channel, state!.Connected, state.Pending));
        Assert.Empty(rig.Channel.Asked);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ES54_an_agent_is_refused(bool disconnect)
    {
        // [SCENARIO] ES54: it makes or ends an agreement in the company's name.
        var rig = ConnectRig.Create();

        AssertRefused(rig, Ask(disconnect), "e-invoice.needs-person", context: Agent);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ES54_a_company_without_a_setup_is_refused(bool disconnect) =>
        AssertRefused(new ConnectRig(), Ask(disconnect), "e-invoice.not-set-up");

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ES54_a_channel_without_onboarding_needs_no_connection(bool disconnect)
    {
        var rig = new ConnectRig(more: [SetUpOn(OnboardingDescriptions.Plain)]);

        AssertRefused(rig, Ask(disconnect), "e-invoice.connection-not-needed", "channel");
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void ES54_one_request_at_a_time(bool pendingDisconnect, bool disconnect)
    {
        // [INVARIANT] At most one request is pending, whichever two they are.
        var rig = ConnectRig.Create();
        rig.Ask(Ask(pendingDisconnect));

        AssertRefused(rig, Ask(disconnect), "e-invoice.connection-pending", "channel");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ES54_a_reason_is_needed(bool disconnect)
    {
        // [SCENARIO] ES54: the kernel's own rule; a simulation only warns.
        var rig = ConnectRig.Create();
        var log = rig.Kernel.Log.Count;

        var result = rig.Kernel.Execute(TestContexts.WithoutReason(SignIn(rig.Kernel, Person)), CommandPlan.Of(Ask(disconnect)));

        Assert.False(result.Committed);
        Assert.Equal("kernel.reason-required", Assert.Single(result.Errors).Code);
        Assert.Equal(log, rig.Kernel.Log.Count);
    }

    [Theory]
    [InlineData("local")]
    [InlineData("test")]
    [InlineData("live")]
    public void ES55_a_company_never_connected_may_disconnect(string environment)
    {
        // [SCENARIO] ES55: an agreement may exist from before New Day.
        var rig = new ConnectRig(environment, more: [SetUp()]);

        rig.AskDisconnect(environment, CompanyRegNo);

        Assert.Equal([new EInvoiceChannelDisconnectRequested(Fake, environment, CompanyRegNo)], rig.Events());
        Assert.Equal((false, EInvoiceConnectionOperation.Disconnect), (rig.State()!.Connected, rig.State()!.Pending));
    }

    [Fact]
    public void The_same_command_again_asks_once()
    {
        // [INVARIANT] A retry with the same command id is the same request.
        var rig = ConnectRig.Create();
        var command = new ConnectEInvoiceChannel(Id());

        RunOk(rig.Kernel, command);
        var again = Run(rig.Kernel, command);

        Assert.True(again.Succeeded, Json(again.Errors));
        Assert.Single(rig.Events());
    }

    // ---- The worker ----------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(false, "local")]
    [InlineData(true, "local")]
    [InlineData(true, "test")]
    public async Task ES51_the_worker_connects_and_records_the_answer(bool sendOnly, string environment)
    {
        // [SCENARIO] ES51
        var rig = new ConnectRig(environment, more: [SetUp()]);
        rig.Channel.Accept("Confirm it at the register", ConfirmBy);
        var request = rig.AskConnect(sendOnly);

        await rig.Send.DeliverAsync(request);

        Assert.Equal([new OnboardingCall(Start, EInvoiceConnectionOperation.Connect, new EInvoiceChannelAccount(Tenant, Company, CompanyRegNo, CompanyVatNo), sendOnly)], rig.Channel.Asked);
        Assert.Equal([new EInvoiceChannelConnectRequested(Fake, sendOnly, environment, CompanyRegNo), new EInvoiceChannelConnected(Fake, environment, sendOnly, "Confirm it at the register", ConfirmBy)], rig.Events());
        Assert.Equal(new EInvoiceConnectionState(Fake, true, sendOnly, environment, null, "Confirm it at the register", ConfirmBy, null, RegistrationNumber: CompanyRegNo), rig.State());
        var audit = Assert.Single(rig.Kernel.Audit, a => a.CommandName == "e-invoice.record-connection-result");
        Assert.Equal(EInvoiceOutboundWorker.Actor, audit.Actor);
        ReplayAssert.RebuildsIdenticalState(rig.Kernel);
    }

    [Fact]
    public async Task ES52_a_refusal_is_shown_and_a_later_success_clears_it()
    {
        // [SCENARIO] ES52
        var rig = ConnectRig.Create();
        rig.Channel.Refuse("fake.other-operator", "Another operator is active");

        await rig.Send.DeliverAsync(rig.AskConnect());

        Assert.Equal(new EInvoiceChannelConnectionFailed(Fake, EInvoiceConnectionOperation.Connect, "fake.other-operator", "Another operator is active"), rig.Events()[^1]);
        var failed = rig.State()!;
        Assert.Equal((false, null, "fake.other-operator", "Another operator is active"), (failed.Connected, failed.Pending, failed.Error?.Code, failed.Error?.Message));
        Assert.Empty(await rig.Send.RowsAsync()); // the operator answered: nothing to try again
        await rig.Send.RoundsUntilAsync(Start.AddMinutes(20));
        Assert.Single(rig.Channel.Asked);

        rig.Channel.Accept();
        await rig.Send.DeliverAsync(rig.AskConnect());

        Assert.Equal((true, null, null), (rig.State()!.Connected, rig.State()!.Pending, rig.State()!.Error));
        ReplayAssert.RebuildsIdenticalState(rig.Kernel);
    }

    [Fact]
    public async Task ES53_the_operator_ends_the_connection()
    {
        // [SCENARIO] ES53, accepted. The first agreement's text and day are over with it.
        var rig = ConnectRig.Create();
        await rig.ConnectedAsync(detail: "Confirm it at the register", confirmBy: ConfirmBy);
        rig.Channel.Accept("Ends tomorrow");

        var request = rig.AskDisconnect();
        Assert.Equal((true, EInvoiceConnectionOperation.Disconnect), (rig.State()!.Connected, rig.State()!.Pending)); // not before the answer
        await rig.Send.DeliverAsync(request);

        Assert.Equal(EInvoiceConnectionOperation.Disconnect, rig.Channel.Asked[^1].Operation);
        Assert.Equal(new EInvoiceChannelDisconnected(Fake, "local", "Ends tomorrow"), rig.Events()[^1]);
        var state = rig.State()!;
        Assert.Equal((false, null, "Ends tomorrow", null, null), (state.Connected, state.Pending, state.Detail, state.ConfirmBy, state.Error));
    }

    [Fact]
    public async Task ES53_a_refused_disconnect_leaves_the_company_connected()
    {
        // [SCENARIO] ES53, refused: "a failure keeps the state as it was and stores the error".
        var rig = ConnectRig.Create();
        await rig.ConnectedAsync(sendOnly: true, "Confirm it at the register", ConfirmBy);
        rig.Channel.Refuse("fake.busy", "Documents are on their way");

        await rig.Send.DeliverAsync(rig.AskDisconnect());

        Assert.Equal(new EInvoiceChannelConnectionFailed(Fake, EInvoiceConnectionOperation.Disconnect, "fake.busy", "Documents are on their way"), rig.Events()[^1]);
        var state = rig.State()!;
        Assert.Equal((true, true, null, "Confirm it at the register", ConfirmBy), (state.Connected, state.SendOnly, state.Pending, state.Detail, state.ConfirmBy));
        Assert.Equal("Documents are on their way", state.Error?.Message);
    }

    [Fact]
    public async Task ES55a_connecting_again_takes_the_new_answer()
    {
        // [SCENARIO] ES55a, accepted: from send-only to receiving as well.
        var rig = ConnectRig.Create();
        await rig.ConnectedAsync(sendOnly: true, "First", ConfirmBy);
        rig.Channel.Accept("Second");

        await rig.Send.DeliverAsync(rig.AskConnect(sendOnly: false));

        Assert.Equal([true, false], rig.Channel.Asked.Select(a => a.SendOnly));
        Assert.Equal(new EInvoiceConnectionState(Fake, true, false, "local", null, "Second", null, null, RegistrationNumber: CompanyRegNo), rig.State());
    }

    [Fact]
    public async Task ES55a_connecting_again_that_is_refused_changes_nothing_but_the_error()
    {
        // [SCENARIO] ES55a, refused: the company still only sends, whatever was asked for.
        var rig = ConnectRig.Create();
        await rig.ConnectedAsync(sendOnly: true, "First", ConfirmBy);
        rig.Channel.Refuse("fake.exists", "The agreement exists");

        await rig.Send.DeliverAsync(rig.AskConnect(sendOnly: false));

        var state = rig.State()!;
        Assert.Equal((true, true, null, "First", ConfirmBy), (state.Connected, state.SendOnly, state.Pending, state.Detail, state.ConfirmBy));
        Assert.Equal("The agreement exists", state.Error?.Message);
    }

    [Fact]
    public async Task ES57_a_request_delivered_again_is_not_asked_again()
    {
        // [SCENARIO] ES57
        var rig = ConnectRig.Create();
        var request = rig.AskConnect();
        await rig.Send.DeliverAsync(request);
        var events = rig.Events().Count;

        rig.Send.Restart();
        var again = await rig.Send.DeliverAsync(request);

        Assert.Equal(EInvoiceOutcomeKind.AlreadyRecorded, again.Kind);
        Assert.Single(rig.Channel.Asked);
        Assert.Equal(events, rig.Events().Count);
    }

    [Fact]
    public async Task ES57_an_old_request_does_not_answer_a_newer_one()
    {
        // [SCENARIO] ES57 while another request is pending: the old connect must not be asked again, nor end the disconnect.
        var rig = ConnectRig.Create();
        var connect = rig.AskConnect();
        await rig.Send.DeliverAsync(connect);
        rig.AskDisconnect();

        var again = await rig.Send.DeliverAsync(connect);

        Assert.Equal(EInvoiceOutcomeKind.AlreadyRecorded, again.Kind);
        Assert.Single(rig.Channel.Asked);
        Assert.Equal(EInvoiceConnectionOperation.Disconnect, rig.State()!.Pending);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ES57_an_answer_nobody_waits_for_is_refused(bool connected)
    {
        // [SCENARIO] ES57: before any request, and after the answer.
        var rig = ConnectRig.Create();
        if (connected)
        {
            await rig.ConnectedAsync();
        }

        var system = Person with { Actor = EInvoiceOutboundWorker.Actor };
        AssertRefused(rig, new RecordEInvoiceConnectionResult(Id(), Fake, "local", true, "Late", null, null, null), "e-invoice.connection-not-pending", context: system);
    }

    [Fact]
    public async Task The_request_goes_to_the_channel_it_was_made_for()
    {
        // [SCENARIO] Decision 24 with a setup changed in between: the event names the channel, and each has a connection of its own.
        var rig = ConnectRig.Create();
        var second = new OnboardingChannel(rig.Clock, code: OnboardingDescriptions.Second);
        rig.Send.Restart([rig.Channel, second]);
        var first = rig.AskConnect();
        Given(rig.Kernel, Person, SetUpOn(OnboardingDescriptions.Second));
        var other = rig.AskConnect(sendOnly: true); // the first channel's pending request is not in its way

        await rig.Send.DeliverAsync(first);

        Assert.Single(rig.Channel.Asked);
        Assert.Empty(second.Asked);
        Assert.Equal((true, null), (rig.State()!.Connected, rig.State()!.Pending));
        Assert.Equal((false, EInvoiceConnectionOperation.Connect), (rig.State(OnboardingDescriptions.Second)!.Connected, rig.State(OnboardingDescriptions.Second)!.Pending));

        await rig.Send.DeliverAsync(other);

        Assert.True(Assert.Single(second.Asked).SendOnly);
        Assert.True(rig.State(OnboardingDescriptions.Second)!.Connected);
    }

    // ---- Not a gate ----------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("never")]
    [InlineData("pending")]
    [InlineData("refused")]
    public async Task ES58_sending_and_receiving_do_not_ask_for_a_connection(string connection)
    {
        // [SCENARIO] ES58, and that neither of them ever connects by itself.
        var rig = new ConnectRig(more: [SetUp(), Si1()]);
        if (connection != "never")
        {
            var request = rig.AskConnect();
            if (connection == "refused")
            {
                rig.Channel.Refuse("fake.exists", "The agreement exists");
                await rig.Send.DeliverAsync(request);
            }
        }

        var asked = rig.Channel.Asked.Count;
        rig.Channel.Inbox.Add(new EInvoiceInboundMessage("in-1", Bytes(D1()), null));

        RunOk(rig.Kernel, Send());
        await rig.Send.DeliverAsync(SeamKit.Request(rig.Kernel));
        await rig.Send.Worker.RefreshStatusesAsync(Company, Ct);
        var inbound = new EInvoiceInboundWorker(rig.Kernel, rig.Kernel, rig.Send.Content, EInvoiceProviders.Of(rig.Modules), [rig.Channel], Tenant, rig.Clock);
        await inbound.PollAsync(Company, Ct);

        Assert.Equal(OutboundEInvoiceStatus.Sent, OutboundState(rig.Kernel)?.Status);
        Assert.Equal("A-1001", Assert.Single(Logged<EInvoiceReceived>(rig.Kernel)).Invoice?.Number);
        Assert.Equal(asked, rig.Channel.Asked.Count);
    }

    // ---- Shared --------------------------------------------------------------------------------------------------------------

    private static Command Ask(bool disconnect) => disconnect ? new DisconnectEInvoiceChannel(Id()) : new ConnectEInvoiceChannel(Id());

    private static SetUpEInvoicing SetUpOn(string channel) => new(Id(), channel, TestJsonFormat.FormatCode, false, true);

    /// <summary>Refused with this error, the same when simulated; nothing written and the operator not called.</summary>
    private static void AssertRefused(ConnectRig rig, Command command, string code, string? field = null, CommandContext? context = null)
    {
        var (log, asked) = (rig.Kernel.Log.Count, rig.Channel.Asked.Count);
        var who = SignIn(rig.Kernel, context ?? Person);

        var simulated = rig.Kernel.Simulate(who, CommandPlan.Of(command));
        var executed = rig.Kernel.Execute(who, CommandPlan.Of(command));

        Assert.False(executed.Committed);
        var error = Assert.Single(executed.Errors);
        Assert.Equal(code, error.Code);
        if (field is not null)
        {
            Assert.Equal(field, error.Field);
        }

        Assert.Equal(Json(executed.Errors), Json(simulated.Errors));
        Assert.Equal((log, asked), (rig.Kernel.Log.Count, rig.Channel.Asked.Count));
    }
}
