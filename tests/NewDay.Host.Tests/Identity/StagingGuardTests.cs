using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using NewDay.Host.Identity;
using NewDay.Modules.Finance;

namespace NewDay.Host.Tests.Identity;

/// <summary>
/// Issue #42: the dev environment in Azure runs as Staging with real token keys from Key Vault and an optional
/// password sign-in for the dev users. What the host refuses to start with, decided while building (no database
/// connection is made, so a fake connection string stands in for the store). No Docker.
/// </summary>
public sealed class StagingGuardTests
{
    // Identity installs only with its store; the host does not connect while building, so any connection string will do.
    private const string WithStore = "--ConnectionStrings:newday=Host=127.0.0.1;Port=1;Database=none;Username=x;Password=y";

    private static void Builds(params string[] args) => _ = NewDayHost.CreateBuilder(args, [new FinanceModule()]);

    private static void Refuses(params string[] args) =>
        Assert.ThrowsAny<InvalidOperationException>(() => NewDayHost.CreateBuilder(args, [new FinanceModule()]));

    [Theory]
    [InlineData("Staging")]
    [InlineData("Production")]
    public void With_both_certificates_a_host_outside_development_and_testing_builds(string environment) =>
        // [SCENARIO] Key Vault holds the signing and encryption certificates; with both, Staging (the Azure dev
        // environment) and Production may start. Without this the deployment cannot run at all.
        Builds([$"--environment={environment}", WithStore, .. TestKeys.A.ToArgs()]);

    [Theory]
    [InlineData("signing", "missing")]
    [InlineData("encryption", "missing")]
    [InlineData("signing", "not-base64")]
    [InlineData("encryption", "not-base64")]
    [InlineData("signing", "not-pkcs12")]
    [InlineData("encryption", "not-pkcs12")]
    [InlineData("signing", "no-private-key")]
    [InlineData("encryption", "no-private-key")]
    public void Staging_refuses_to_start_unless_both_certificates_are_usable(string which, string problem)
    {
        // [SCENARIO] Outside Development and Testing there are no generated keys: a host that cannot sign or
        // cannot encrypt tokens with a stable key would issue tokens that die with the process (or none at
        // all), so a missing or broken certificate must stop the deployment at startup, not at first sign-in.
        var bad = problem switch
        {
            "missing" => null,
            "not-base64" => "this is not base64!",
            "not-pkcs12" => Convert.ToBase64String(RandomNumberGenerator.GetBytes(256)),
            "no-private-key" => TestKeys.Pkcs12(
                "CN=New Day test-only public only",
                which == "signing" ? X509KeyUsageFlags.DigitalSignature : X509KeyUsageFlags.KeyEncipherment,
                withPrivateKey: false),
            _ => throw new ArgumentOutOfRangeException(nameof(problem)),
        };
        var signing = which == "signing" ? bad : TestKeys.A.Signing;
        var encryption = which == "encryption" ? bad : TestKeys.A.Encryption;
        string[] args = ["--environment=Staging", WithStore];
        if (signing is not null)
        {
            args = [.. args, $"--Secrets:{NewDayIdentity.SigningCertificateSecretName}={signing}"];
        }

        if (encryption is not null)
        {
            args = [.. args, $"--Secrets:{NewDayIdentity.EncryptionCertificateSecretName}={encryption}"];
        }

        Refuses(args);
    }

    [Fact]
    public void Staging_with_certificates_and_password_sign_in_builds() =>
        // [SCENARIO] This is exactly the Azure dev environment's configuration: Staging, Key Vault keys, dev
        // users signing in with their Key Vault passwords.
        Builds(["--environment=Staging", WithStore, .. TestKeys.A.ToArgs(), "--Identity:DevPasswordSignIn=true"]);

    [Fact]
    public void Production_refuses_dev_password_sign_in_even_with_store_and_certificates() =>
        // [SCENARIO] Dev users with shared passwords are for the dev environment only; in Production they would
        // be a back door into a real tenant, so the setting must stop the host however well it is configured.
        Refuses(["--environment=Production", WithStore, .. TestKeys.A.ToArgs(), "--Identity:DevPasswordSignIn=true"]);

    [Fact]
    public void Production_refuses_to_seed_the_dev_tenant() =>
        // [SCENARIO] The dev tenant has well-known users (admin@dev); seeding it into Production creates
        // accounts nobody owns.
        Refuses(["--environment=Production", WithStore, .. TestKeys.A.ToArgs(), "--Identity:SeedDevTenant=true"]);

    [Theory]
    [InlineData("Production", "DevPasswordSignIn")]
    [InlineData("Prod", "DevPasswordSignIn")]
    [InlineData("Sandbox", "DevPasswordSignIn")]
    [InlineData("Demo", "DevPasswordSignIn")]
    [InlineData("Production", "SeedDevTenant")]
    [InlineData("Prod", "SeedDevTenant")]
    [InlineData("Sandbox", "SeedDevTenant")]
    [InlineData("Demo", "SeedDevTenant")]
    public void Dev_users_are_refused_in_every_environment_outside_the_allow_list(string environment, string setting) =>
        // [SCENARIO] Security review of #42: a deny-list of "Production" let a host named "Prod" or "Demo" (a
        // real customer's data under another name) start with admin@dev and shared passwords. Dev users are
        // allowed only in Development, Testing and Staging; any other name is treated as production.
        Refuses([$"--environment={environment}", WithStore, .. TestKeys.A.ToArgs(), $"--Identity:{setting}=true"]);

    [Fact]
    public void Staging_with_certificates_may_seed_the_dev_tenant() =>
        // [SCENARIO] Staging is on the allow-list: the Azure dev environment needs its dev tenant seeded so the
        // dev users have somewhere to sign in to.
        Builds(["--environment=Staging", WithStore, .. TestKeys.A.ToArgs(), "--Identity:SeedDevTenant=true"]);

    [Theory]
    [InlineData("Development")]
    [InlineData("Testing")]
    [InlineData("Staging")]
    public void Password_and_password_less_dev_sign_in_cannot_both_be_on(string environment) =>
        // [SCENARIO] Password-less dev sign-in lets anyone in as admin@dev; turning on the password page next to
        // it would look protected while it is not, so the combination is refused in every environment.
        Refuses([$"--environment={environment}", WithStore, .. TestKeys.A.ToArgs(), "--Identity:DevPasswordSignIn=true", "--Identity:DevSignIn=true"]);

    [Fact]
    public void Certificates_do_not_unlock_password_less_dev_sign_in_in_staging() =>
        // [SCENARIO] The existing rule stays: password-less sign-in only in Development and Testing. Having real
        // keys in Staging must not make it acceptable, because the Azure dev environment is reachable from the internet.
        Refuses(["--environment=Staging", WithStore, .. TestKeys.A.ToArgs(), "--Identity:DevSignIn=true"]);
}
