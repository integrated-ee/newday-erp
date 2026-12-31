using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.EInvoicing.Tests.EInvoicingTestData;

namespace NewDay.Modules.EInvoicing.Tests;

/// <summary>
/// docs/specs/e-invoice-channel-seams.md, 24i: a connection request holds for one registration number, the one the person saw.
/// The company card has <see cref="EInvoicingTestData.CompanyRegNo"/> until it is corrected to <see cref="New"/>.
/// </summary>
public sealed class ConnectChannelNumberTests
{
    private const string Fake = FakeChannel.ChannelCode;

    private const string Old = CompanyRegNo;

    private const string New = "87654321";

    private const string NotConfirmed = "e-invoice.registration-number-not-confirmed";

    private const string Missing = "e-invoice.registration-number-missing";

    private static readonly TimeSpan Minute = TimeSpan.FromMinutes(1);

    private static ConnectRig At(string environment, bool receives = true) => new(environment, receives: receives, more: [SetUp()]);

    private static Command Ask(bool disconnect, string? environment, string? number, bool sendOnly = true) =>
        disconnect ? new DisconnectEInvoiceChannel(Id(), environment, number) : new ConnectEInvoiceChannel(Id(), sendOnly, environment, number);

    /// <summary>Refused with this error, the same when simulated; nothing written, and no number in the text.</summary>
    private static TypedError AssertRefused(ConnectRig rig, Command command, string code)
    {
        var log = rig.Kernel.Log.Count;
        var simulated = rig.Kernel.Simulate(SignIn(rig.Kernel, Person), CommandPlan.Of(command));
        var executed = Run(rig.Kernel, command);

        var error = Assert.Single(executed.Errors);
        Assert.Equal(code, error.Code);
        Assert.Equal(Json(executed.Errors), Json(simulated.Errors));
        Assert.Equal(log, rig.Kernel.Log.Count);
        AssertNoNumber(Json(executed.Errors));
        return error;
    }

    private static void AssertNoNumber(string? text)
    {
        Assert.NotNull(text);
        Assert.DoesNotContain(Old, text, StringComparison.Ordinal);
        Assert.DoesNotContain(New, text, StringComparison.Ordinal);
    }

    private static string? NumberOf(Event request) => request switch
    {
        EInvoiceChannelConnectRequested connect => connect.RegistrationNumber,
        EInvoiceChannelDisconnectRequested disconnect => disconnect.RegistrationNumber,
        _ => throw new InvalidOperationException("Not a request: " + Json(request)),
    };

    // ---- The commands --------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("test", New, false)]
    [InlineData("test", New, true)]
    [InlineData("live", New, false)]
    [InlineData("live", New, true)]
    [InlineData("live", null, false)]
    [InlineData("live", null, true)]
    [InlineData("local", "", false)]
    [InlineData("live", "", true)]
    public void A_number_that_is_not_the_cards_or_none_on_live_is_refused(string environment, string? named, bool disconnect)
    {
        // [SCENARIO] 24i
        var rig = At(environment);

        var error = AssertRefused(rig, Ask(disconnect, environment, named), NotConfirmed);

        Assert.Equal(("registrationNumber", "registration-number-as-on-card"), (error.Field, error.Rule));
        Assert.Null(rig.State());
    }

    [Theory]
    [InlineData("local", null)]
    [InlineData("test", null)]
    [InlineData("test", Old)]
    [InlineData("live", Old)]
    public void The_request_records_the_number_on_the_card_also_when_none_was_named(string environment, string? named)
    {
        // [SCENARIO] 24i: "always filled".
        foreach (var disconnect in new[] { false, true })
        {
            var rig = At(environment);
            var command = Ask(disconnect, environment, named);
            var simulated = rig.Kernel.Simulate(SignIn(rig.Kernel, Person), CommandPlan.Of(command));

            var request = rig.Ask(command);

            Assert.Equal(Old, NumberOf(request.Event));
            Assert.Equal(Json(simulated.Events.Select(e => e.Event)), Json(rig.Events()));
            Assert.Equal((Old, null), (rig.State()!.PendingRegistrationNumber, rig.State()!.RegistrationNumber));
        }
    }

    [Fact]
    public async Task A_company_without_details_is_asked_for_with_the_number_it_was_created_with()
    {
        // [SCENARIO] 24i: the number is the channel account's, which has another source when nobody entered company details.
        var rig = new ConnectRig("live", details: false, more: [SetUp()]);

        await rig.Send.DeliverAsync(rig.AskConnect(environment: "live", number: Old));

        Assert.Equal(Old, Assert.Single(rig.Channel.Asked).Account.RegistrationNumber);
        Assert.Equal((true, Old), (rig.State()!.Connected, rig.State()!.RegistrationNumber));
    }

    [Theory]
    [InlineData(false, null)]
    [InlineData(false, Old)]
    [InlineData(true, null)]
    public void A_company_without_a_number_is_sent_to_its_details(bool disconnect, string? named)
    {
        // [SCENARIO] 24i
        var rig = At("test");
        rig.Card(null);

        var error = AssertRefused(rig, Ask(disconnect, "test", named), Missing);

        Assert.Equal(("registrationNumber", "company.set-details"), (error.Field, error.Suggestion?.Command));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_command_stored_before_the_card_was_corrected_is_refused(bool disconnect)
    {
        // [SCENARIO] 24i, as an approval runs it: the person saw the old number.
        var rig = At("test");
        var stored = Ask(disconnect, "test", Old);
        Assert.True(rig.Kernel.Simulate(SignIn(rig.Kernel, Person), CommandPlan.Of(stored)).Succeeded);

        rig.Card(New);

        AssertRefused(rig, stored, NotConfirmed);
    }

    [Fact]
    public void The_checks_come_in_the_order_environment_number_receiving_pending()
    {
        // [SCENARIO] 24i. Each command is wrong in everything from its check on.
        var rig = At("test", receives: false);
        rig.AskConnect(sendOnly: true);

        AssertRefused(rig, Ask(false, "live", New, sendOnly: false), "e-invoice.environment-not-confirmed");
        AssertRefused(rig, Ask(false, "test", New, sendOnly: false), NotConfirmed);
        AssertRefused(rig, Ask(false, "test", Old, sendOnly: false), "e-invoice.receiving-not-supported");
        AssertRefused(rig, Ask(false, "test", Old, sendOnly: true), "e-invoice.connection-pending");
        AssertRefused(rig, Ask(true, "test", New), NotConfirmed);
        rig.Card(null);
        AssertRefused(rig, Ask(false, "live", null, sendOnly: false), "e-invoice.environment-not-confirmed");
        AssertRefused(rig, Ask(false, "test", null, sendOnly: false), Missing);
    }

    // ---- Ending the old agreement --------------------------------------------------------------------------------------------

    [Theory]
    [InlineData("live", New)]
    [InlineData("live", null)]
    [InlineData("test", New)]
    [InlineData("test", null)]
    public async Task The_connected_number_can_be_ended_after_the_card_was_corrected(string environment, string? card)
    {
        // [SCENARIO] 24i: also when the card has no number now. Connecting has no such exception.
        var rig = At(environment);
        await rig.Send.DeliverAsync(rig.AskConnect(environment: environment, number: Old));
        rig.Card(card);
        AssertRefused(rig, Ask(false, environment, Old), card is null ? Missing : NotConfirmed);

        var request = rig.AskDisconnect(environment, Old);
        await rig.Send.DeliverAsync(request);

        Assert.Equal(Old, NumberOf(request.Event));
        Assert.Equal((EInvoiceConnectionOperation.Disconnect, Old), (rig.Channel.Asked[^1].Operation, rig.Channel.Asked[^1].Account.RegistrationNumber));
        Assert.Equal((false, null, null, null), (rig.State()!.Connected, rig.State()!.Pending, rig.State()!.Error, rig.State()!.PendingRegistrationNumber));
        Assert.False((await rig.StatusAsync())!.Connection!.ConnectedForAnotherNumber);
    }

    [Fact]
    public async Task Only_a_number_that_is_connected_at_this_service_is_an_exception()
    {
        // [SCENARIO] 24i "connected in the current environment": not a third number, not one connected at the other service, and
        // not one whose agreement has ended.
        var rig = At("test");
        await rig.Send.DeliverAsync(rig.AskConnect());
        rig.Card(New);
        AssertRefused(rig, Ask(true, "test", "11111111"), NotConfirmed);

        rig.MoveTo("live");
        AssertRefused(rig, Ask(true, "live", Old), NotConfirmed);

        rig.MoveTo("test");
        await rig.Send.DeliverAsync(rig.AskDisconnect("test", Old));
        AssertRefused(rig, Ask(true, "test", Old), NotConfirmed);
    }

    // ---- The worker ----------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(New, false)]
    [InlineData(New, true)]
    [InlineData(null, false)]
    [InlineData(null, true)]
    public async Task A_connect_whose_number_the_card_no_longer_has_fails_without_a_call(string? card, bool waiting)
    {
        // [SCENARIO] 24i: before the first call, and between two tries.
        var rig = At("test");
        var request = rig.AskConnect();
        if (waiting)
        {
            rig.Channel.Fault = () => new EInvoiceChannelUnavailableException("connection refused");
            await rig.Send.DeliverAsync(request);
            rig.Channel.Fault = null;
        }

        var asked = rig.Channel.Asked.Count;
        Assert.Equal(waiting ? 1 : 0, asked);
        rig.Card(card);
        if (!waiting)
        {
            await rig.Send.DeliverAsync(request);
        }

        await rig.Send.RoundsUntilAsync(rig.Clock.Now + (20 * Minute));

        Assert.Equal(asked, rig.Channel.Asked.Count);
        var failed = Assert.IsType<EInvoiceChannelConnectionFailed>(rig.Events()[^1]);
        Assert.Equal((EInvoiceConnectionOperation.Connect, "e-invoice.channel-unavailable"), (failed.Operation, failed.Code));
        Assert.Contains("registration number", failed.Message, StringComparison.OrdinalIgnoreCase);
        AssertNoNumber(failed.Message);
        Assert.Equal((false, null, null), (rig.State()!.Connected, rig.State()!.Pending, rig.State()!.PendingRegistrationNumber));
        Assert.Empty(await rig.Send.RowsAsync());
    }

    [Theory]
    [InlineData(New)]
    [InlineData(null)]
    public async Task A_disconnect_is_carried_out_with_its_own_number_whatever_the_card_says_by_then(string? card)
    {
        // [SCENARIO] 24i
        var rig = At("test");
        await rig.Send.DeliverAsync(rig.AskConnect());
        rig.Channel.Fault = () => new EInvoiceChannelUnavailableException("connection refused");
        await rig.Send.DeliverAsync(rig.AskDisconnect());
        rig.Card(card);
        rig.Channel.Fault = null;

        await rig.Send.RoundsUntilAsync(rig.Clock.Now + (20 * Minute));

        Assert.Equal([Old, Old, Old], rig.Channel.Asked.Select(a => a.Account.RegistrationNumber)); // connect, two tries to disconnect
        Assert.Equal((false, null, null), (rig.State()!.Connected, rig.State()!.Pending, rig.State()!.Error));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_request_that_does_not_say_its_number_fails_without_a_call(bool disconnect)
    {
        // [SCENARIO] 24i
        var rig = ConnectRig.Create();
        var request = disconnect ? rig.AskDisconnect() : rig.AskConnect();
        Event without = disconnect ? new EInvoiceChannelDisconnectRequested(Fake, "local") : new EInvoiceChannelConnectRequested(Fake, false, "local");

        await rig.Send.DeliverAsync(request with { Event = without });

        Assert.Empty(rig.Channel.Asked);
        Assert.Equal((false, null, "e-invoice.channel-unavailable"), (rig.State()!.Connected, rig.State()!.Pending, rig.State()!.Error?.Code));
        Assert.Empty(await rig.Send.RowsAsync());
    }

    // ---- What is shown -------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_connection_for_another_number_is_not_the_companys_and_the_new_number_can_be_connected()
    {
        // [SCENARIO] 24i, from the correction to the new agreement, with a refusal on the way.
        var rig = At("live");
        var confirmBy = Start.AddDays(7);
        rig.Channel.Accept("Confirm it", confirmBy);
        await rig.Send.DeliverAsync(rig.AskConnect(environment: "live", number: Old));
        rig.Card(New);
        rig.Clock.Now = confirmBy.AddDays(1);
        await rig.Send.GivenRegisterAsync("10000001");

        var row = (await rig.StatusAsync())!;
        var another = new EInvoiceConnectionView(false, false, null, null, null, null, RegistrationNumber: Old, ConnectedForAnotherNumber: true);
        Assert.Equal((New, another, false), (row.RegistrationNumber, row.Connection, row.ConfirmationMissing));
        Assert.Equal((true, Old), (rig.State()!.Connected, rig.State()!.RegistrationNumber)); // only what is shown differs

        rig.Channel.Refuse("fake.no", "Another operator is active");
        await rig.Send.DeliverAsync(rig.AskConnect(true, "live", New));
        Assert.Equal(another with { Error = "Another operator is active" }, (await rig.StatusAsync())!.Connection);
        Assert.Equal(Old, rig.State()!.RegistrationNumber); // a failure keeps the state as it was

        rig.Channel.Accept("Welcome");
        await rig.Send.DeliverAsync(rig.AskConnect(true, "live", New));
        Assert.Equal(New, rig.Channel.Asked[^1].Account.RegistrationNumber);
        Assert.Equal(new EInvoiceConnectionView(true, true, null, "Welcome", null, null, RegistrationNumber: New), (await rig.StatusAsync())!.Connection);
        ReplayAssert.RebuildsIdenticalState(rig.Kernel);
    }

    [Fact]
    public async Task The_card_set_back_shows_the_connection_again()
    {
        var rig = ConnectRig.Create();
        await rig.ConnectedAsync(detail: "Confirm it");
        var before = (await rig.StatusAsync())!.Connection;

        rig.Card(null);
        var without = (await rig.StatusAsync())!;
        rig.Card(Old);

        Assert.Null(without.RegistrationNumber);
        Assert.Equal((false, true, Old), (without.Connection!.Connected, without.Connection.ConnectedForAnotherNumber, without.Connection.RegistrationNumber));
        Assert.Equal(before, (await rig.StatusAsync())!.Connection);
    }

    [Fact]
    public async Task A_connection_at_the_other_service_is_not_offered_to_be_ended_here()
    {
        // [SCENARIO] 24f and 24i together: another number, and at the other service. It cannot be ended from here.
        var rig = At("test");
        await rig.Send.DeliverAsync(rig.AskConnect());
        rig.Card(New);
        rig.MoveTo("live");

        var connection = (await rig.StatusAsync())!.Connection!;

        Assert.Equal((false, true, false, null), (connection.Connected, connection.ConnectedElsewhere, connection.ConnectedForAnotherNumber, connection.RegistrationNumber));
    }
}
