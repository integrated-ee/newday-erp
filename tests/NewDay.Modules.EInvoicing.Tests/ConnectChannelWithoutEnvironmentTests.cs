using static NewDay.Modules.EInvoicing.Tests.EInvoicingTestData;

namespace NewDay.Modules.EInvoicing.Tests;

/// <summary>A connection request whose event does not name its environment is never carried out (docs/specs/e-invoice-channel-seams.md, decision 24, #84).</summary>
public sealed class ConnectChannelWithoutEnvironmentTests
{
    [Fact]
    public async Task A_request_that_does_not_say_its_environment_fails_without_a_call()
    {
        var rig = ConnectRig.Create();
        var request = rig.AskConnect();

        await rig.Send.DeliverAsync(request with { Event = new EInvoiceChannelConnectRequested(FakeChannel.ChannelCode, false, RegistrationNumber: CompanyRegNo) });

        Assert.Empty(rig.Channel.Asked);
        Assert.Equal((false, null, EInvoiceErrors.ChannelUnavailable), (rig.State()!.Connected, rig.State()!.Pending, rig.State()!.Error?.Code));
        Assert.Empty(await rig.Send.RowsAsync());
    }
}
