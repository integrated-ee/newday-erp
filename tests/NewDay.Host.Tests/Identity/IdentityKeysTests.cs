using System.Net;
using NewDay.Host.Identity;

namespace NewDay.Host.Tests.Identity;

/// <summary>
/// Issue #42: token signing and encryption keys come from Key Vault (<c>Secrets:identity-signing-certificate</c>,
/// <c>Secrets:identity-encryption-certificate</c>), so tokens outlive a restart and every replica accepts them.
/// Needs Docker.
/// </summary>
public sealed class IdentityKeysTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const string AdminPassword = "Test-Only-Admin-Pw-7f3a";
    private const string Scope = "openid customer.write";

    private static Task<ConfiguredHost> StartStagingAsync(string database, TestKeys keys) =>
        ConfiguredHost.StartAsync(
            [
                "--environment=Staging",
                $"--ConnectionStrings:{NewDayHost.DatabaseName}={database}",
                .. keys.ToArgs(),
                "--Identity:DevPasswordSignIn=true",
                $"--Secrets:identity-dev-password-admin={AdminPassword}",
            ],
            ConfiguredHost.Https);

    private static Task<ConfiguredHost> StartTestingAsync(string database, TestKeys keys) =>
        ConfiguredHost.StartAsync(["--environment=Testing", $"--ConnectionStrings:{NewDayHost.DatabaseName}={database}", .. keys.ToArgs()]);

    private static async Task<string> StagingTokenAsync(string database, TestKeys keys)
    {
        await using var host = await StartStagingAsync(database, keys);
        var token = await PasswordFlow.SignInWebAsync(host, DevTenant.Admin, AdminPassword, Scope);
        return token.RequireAccessToken();
    }

    [Fact]
    public async Task A_token_issued_before_a_restart_is_accepted_after_it()
    {
        // [SCENARIO] A deployment restarts the container (new revision, scale-out, crash). With keys generated at
        // startup every signed-in person and connected MCP client would be thrown out; with the Key Vault keys
        // the new process accepts what the old one issued.
        var database = await postgres.CreateDatabaseAsync();
        var accessToken = await StagingTokenAsync(database, TestKeys.A);

        await using var restarted = await StartStagingAsync(database, TestKeys.A);
        var me = await restarted.MeAsync(accessToken);

        Assert.Equal(DevTenant.AdminPersonId.ToString("D"), me.Subject);
    }

    [Fact]
    public async Task A_host_with_other_certificates_rejects_the_token()
    {
        // [SCENARIO] The certificates are what makes a token ours: a host with different keys (another
        // environment, a rotated or wrong secret) must not accept it, even on the same database.
        var database = await postgres.CreateDatabaseAsync();
        var accessToken = await StagingTokenAsync(database, TestKeys.A);

        await using var other = await StartStagingAsync(database, TestKeys.B);

        Assert.Equal(HttpStatusCode.Unauthorized, await other.MeStatusAsync(accessToken));
    }

    [Fact]
    public async Task In_testing_configured_certificates_are_used_instead_of_generated_keys()
    {
        // [SCENARIO] Development and Testing generate keys only when none are configured; a developer who sets the
        // certificates locally (e.g. to reproduce the Azure setup) gets them used, so tokens survive a restart.
        var database = await postgres.CreateDatabaseAsync();
        string accessToken;
        await using (var first = await StartTestingAsync(database, TestKeys.A))
        {
            accessToken = (await first.SignInWebWithoutPasswordAsync(DevTenant.Admin, Scope)).RequireAccessToken();
        }

        await using (var sameKeys = await StartTestingAsync(database, TestKeys.A))
        {
            Assert.Equal(DevTenant.AdminPersonId.ToString("D"), (await sameKeys.MeAsync(accessToken)).Subject);
        }

        await using var otherKeys = await StartTestingAsync(database, TestKeys.B);
        Assert.Equal(HttpStatusCode.Unauthorized, await otherKeys.MeStatusAsync(accessToken));
    }
}
