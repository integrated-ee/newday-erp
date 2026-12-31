using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.EInvoicing.Tests.EInvoicingTestData;

namespace NewDay.Modules.EInvoicing.Tests;

/// <summary>
/// docs/specs/e-invoice-channel-seams.md, amendment of 31 Dec 2026: what <see cref="ConnectChannelServiceTests"/> leaves open of
/// ES54a, ES54b, 24f and ES59a.
/// </summary>
public sealed class ConnectChannelNamedEnvironmentTests
{
    [Theory]
    [InlineData("live", "test", false)]
    [InlineData("live", "test", true)]
    [InlineData("live", null, false)]
    [InlineData("live", null, true)]
    [InlineData("live", "Live", false)]
    [InlineData("live", "", true)]
    [InlineData("test", "", false)]
    [InlineData("local", "live", true)]
    public void ES54a_what_is_not_exactly_the_described_environment_is_refused_the_same_when_simulated(string described, string? named, bool disconnect)
    {
        // [SCENARIO] ES54a with its rule. A name that is nearly right confirms nothing.
        var rig = new ConnectRig(described, more: [SetUp()]);
        var log = rig.Kernel.Log.Count;
        Command command = disconnect ? new DisconnectEInvoiceChannel(Id(), named) : new ConnectEInvoiceChannel(Id(), true, named);

        var simulated = rig.Kernel.Simulate(SignIn(rig.Kernel, Person), CommandPlan.Of(command));
        var executed = Run(rig.Kernel, command);

        var error = Assert.Single(executed.Errors);
        Assert.Equal(("e-invoice.environment-not-confirmed", "environment", "environment-as-described"), (error.Code, error.Field, error.Rule));
        Assert.Equal(Json(executed.Errors), Json(simulated.Errors));
        Assert.Equal(log, rig.Kernel.Log.Count);
        Assert.Null(rig.State());
    }

    [Theory]
    [InlineData("test", false)]
    [InlineData("test", true)]
    [InlineData(null, false)]
    [InlineData(null, true)]
    public void ES54a_a_command_stored_at_the_test_service_does_nothing_at_the_live_one(string? named, bool disconnect)
    {
        // [SCENARIO] ES54a, as an approval runs it later: also a disconnect, and one that named nothing because it need not then.
        var rig = new ConnectRig("test", more: [SetUp()]);
        Command stored = disconnect ? new DisconnectEInvoiceChannel(Id(), named) : new ConnectEInvoiceChannel(Id(), true, named);
        Assert.True(rig.Kernel.Simulate(SignIn(rig.Kernel, Person), CommandPlan.Of(stored)).Succeeded);

        rig.MoveTo("live");

        Assert.Equal("e-invoice.environment-not-confirmed", Assert.Single(Run(rig.Kernel, stored).Errors).Code);
        Assert.Empty(rig.Events());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ES54b_only_a_channel_that_cannot_receive_refuses_to_and_the_query_says_so(bool receives)
    {
        // [SCENARIO] ES54b and `receives` of 24f.
        var rig = new ConnectRig(receives: receives, more: [SetUp()]);

        Assert.Equal(receives, (await rig.StatusAsync())?.Receives);
        var both = Run(rig.Kernel, new ConnectEInvoiceChannel(Id()));

        Assert.Equal(receives, both.Committed);
        if (!receives)
        {
            var error = Assert.Single(both.Errors);
            Assert.Equal(("e-invoice.receiving-not-supported", "sendOnly", "channel-receives"), (error.Code, error.Field, error.Rule));
            Assert.Empty(rig.Events());
            rig.AskConnect(sendOnly: true);
        }

        Assert.Equal([new EInvoiceChannelConnectRequested(FakeChannel.ChannelCode, !receives, "local", CompanyRegNo)], rig.Events());
    }

    [Fact]
    public async Task ES59a_a_connection_at_the_live_service_is_none_at_the_test_one_and_is_there_again_after_the_way_back()
    {
        // [SCENARIO] ES59a "nor the other way round". Looking from the other service changes nothing that is stored.
        var rig = new ConnectRig("live", more: [SetUp()]);
        var confirmBy = Start.AddDays(7);
        rig.Channel.Accept("Confirm it", confirmBy);
        await rig.Send.DeliverAsync(rig.AskConnect(sendOnly: true, environment: "live", number: CompanyRegNo));
        var connected = new EInvoiceConnectionView(true, true, null, "Confirm it", confirmBy, null, RegistrationNumber: CompanyRegNo);
        Assert.Equal(connected, (await rig.StatusAsync())?.Connection);

        rig.MoveTo("test");
        var elsewhere = await rig.StatusAsync();
        rig.MoveTo("live");
        var back = await rig.StatusAsync();

        Assert.Equal(("test", new EInvoiceConnectionView(false, false, null, null, null, null, ConnectedElsewhere: true)), (elsewhere?.Environment, elsewhere?.Connection));
        Assert.Equal(("live", connected), (back?.Environment, back?.Connection));
        ReplayAssert.RebuildsIdenticalState(rig.Kernel);
    }
}
