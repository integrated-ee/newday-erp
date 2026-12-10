using NewDay.Modules.Finance;

namespace NewDay.Host.Tests.Identity;

/// <summary>
/// The identity of slice 1 has signing keys, dev users and dev sign-in for local runs only. A host started
/// as Production or Staging must refuse to start rather than run with dev keys and a sign-in page that lets
/// anyone in as admin@dev. No Docker.
/// </summary>
public sealed class HostGuardTests
{
    // Identity installs only with its store; the host does not connect while building, so any connection string will do.
    private const string WithStore = "--ConnectionStrings:newday=Host=127.0.0.1;Port=1;Database=none;Username=x;Password=y";

    [Theory]
    [InlineData("--environment=Production", WithStore)]
    [InlineData("--environment=Staging", WithStore)]
    [InlineData("--environment=Staging", "--Identity:DevSignIn=true")]
    [InlineData("--environment=Production", "--Identity:DevSignIn=true")]
    public void A_host_outside_development_and_testing_refuses_to_start(params string[] args) =>
        // [SCENARIO] Identity has keys only for Development and Testing; switching dev sign-in on by configuration
        // must not get around that.
        Assert.ThrowsAny<InvalidOperationException>(() => NewDayHost.CreateBuilder(args, [new FinanceModule()]));
}
