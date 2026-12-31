using static NewDay.Modules.EInvoicing.Tests.EInvoicingTestData;

namespace NewDay.Modules.EInvoicing.Tests;

/// <summary>
/// The implementer's tests of what decision 24 of docs/specs/e-invoice-channel-seams.md leaves open (#84): that a connection
/// request made just before a restart is carried out after it, and a connection that cannot do
/// what its module says.
/// </summary>
public sealed class ConnectChannelEnvironmentTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_request_from_before_the_server_started_without_a_row_is_carried_out(bool recovered)
    {
        var rig = ConnectRig.Create();
        var request = rig.AskConnect();
        rig.Clock.Now = Start.AddMinutes(1);
        rig.Send.Restart();

        if (recovered)
        {
            await rig.Send.Deliveries.RecoverAsync(Ct);
        }
        else
        {
            await rig.Send.DeliverAsync(request);
        }

        await rig.Send.RoundsUntilAsync(rig.Clock.Now.AddMinutes(5));

        Assert.Single(rig.Channel.Asked);
        Assert.Equal((true, null, null), (rig.State()!.Connected, rig.State()!.Pending, rig.State()!.Error?.Code));
        Assert.Empty(await rig.Send.Waiting.ListAsync(Tenant, Ct));
    }

    [Fact]
    public async Task The_row_says_the_environment_before_the_operator_is_asked()
    {
        var rig = ConnectRig.Create();
        IReadOnlyList<EInvoiceWaiting> during = [];
        rig.Channel.Slow = async token => during = await rig.Send.Waiting.ListAsync(Tenant, token);

        await rig.Send.DeliverAsync(rig.AskConnect());

        Assert.Equal(EInvoiceEnvironments.Local, Assert.Single(during).Environment);
        Assert.Empty(await rig.Send.Waiting.ListAsync(Tenant, Ct));
        Assert.True(rig.State()!.Connected);
    }

    [Fact]
    public async Task A_connection_that_cannot_connect_companies_ends_the_request_at_once()
    {
        var rig = ConnectRig.Create();
        var request = rig.AskConnect();
        rig.Send.Restart(channels: [new SeamChannel(rig.Clock)]);

        await rig.Send.DeliverAsync(request);

        Assert.Null(rig.State()!.Pending);
        Assert.Contains("cannot connect", rig.State()!.Error!.Message, StringComparison.Ordinal);
        Assert.Empty(await rig.Send.Waiting.ListAsync(Tenant, Ct));
    }
}
