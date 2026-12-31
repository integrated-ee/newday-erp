using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.EInvoicing;

namespace NewDay.Localization.EE.Tests;

/// <summary>
/// docs/specs/e-invoice-channel-seams.md, decision 1: the local stand-in of the operator implements onboarding only, so a
/// developer can connect a company without a network.
/// </summary>
public sealed class LocalOperatorConnectionTests
{
    private static readonly EInvoiceChannelAccount Demo = new(TestContexts.Default.Tenant, TestContexts.Default.Company, "12345678", "EE123456780");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void The_operator_says_that_it_needs_a_connection() => Assert.True(EstonianOperator.Info.Onboards);

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task The_local_operator_connects_and_disconnects(bool sendOnly)
    {
        // [SCENARIO] Decision 1. It has neither a mailbox nor a register: local development behaves as before.
        var op = new LocalOperatorChannel();
        var onboarding = Assert.IsAssignableFrom<IEInvoiceOnboarding>(op);

        var connected = await onboarding.ConnectAsync(Demo, sendOnly, Ct);
        var again = await onboarding.ConnectAsync(Demo, sendOnly, Ct);
        var ended = await onboarding.DisconnectAsync(Demo, Ct);

        Assert.All([connected, again, ended], r => Assert.Equal((true, null), (r.Accepted, r.Error)));
        Assert.IsNotAssignableFrom<IEInvoiceReceiverRegister>(op);
        Assert.Empty(op.Accepted);
    }

    [Fact]
    public async Task An_unavailable_local_operator_is_unreachable_for_a_connection_too()
    {
        var onboarding = Assert.IsAssignableFrom<IEInvoiceOnboarding>(new LocalOperatorChannel { Unavailable = true });

        await Assert.ThrowsAsync<EInvoiceChannelUnavailableException>(() => onboarding.ConnectAsync(Demo, true, Ct));
        await Assert.ThrowsAsync<EInvoiceChannelUnavailableException>(() => onboarding.DisconnectAsync(Demo, Ct));
    }
}
