using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using NewDay.Host.Identity;

namespace NewDay.Host.Tests.Identity;

/// <summary>
/// Issue #42: when the dev tenant is seeded, and where each dev user's password is looked up in Key Vault.
/// Pure functions of configuration; no Docker.
/// </summary>
public sealed class DevTenantRulesTests
{
    private static IConfiguration Config(params (string Key, string Value)[] values) =>
        new ConfigurationBuilder()
            .AddInMemoryCollection(values.Select(v => new KeyValuePair<string, string?>(v.Key, v.Value)))
            .Build();

    [Theory]
    [InlineData("Development", true)]
    [InlineData("Testing", true)]
    [InlineData("Staging", false)]
    [InlineData("Production", false)]
    public void By_default_only_development_and_testing_seed_the_dev_tenant(string environment, bool seeds) =>
        // [SCENARIO] Local runs and tests need admin@dev without any setup; a deployed environment must not get
        // well-known users unless someone asked for them.
        Assert.Equal(seeds, NewDayIdentity.SeedsDevTenant(Config(), new HostEnvironment(environment)));

    [Fact]
    public void Password_sign_in_seeds_the_dev_tenant_in_staging() =>
        // [SCENARIO] The Azure dev environment (Staging) turns on password sign-in to let people try the dev
        // tenant; the users they sign in as must exist, so the flag implies seeding.
        Assert.True(
            NewDayIdentity.SeedsDevTenant(Config(("Identity:DevPasswordSignIn", "true")), new HostEnvironment("Staging")),
            "Identity:DevPasswordSignIn=true must seed the dev tenant when Identity:SeedDevTenant is not set");

    [Theory]
    [InlineData("Staging", "true", null, true)]
    [InlineData("Testing", "false", null, false)]
    [InlineData("Development", "false", null, false)]
    [InlineData("Staging", "false", "true", false)]
    public void An_explicit_seed_setting_wins_over_the_default(string environment, string seedDevTenant, string? devPasswordSignIn, bool seeds)
    {
        // [SCENARIO] Identity:SeedDevTenant is the operator's explicit choice, e.g. a test that wants an empty
        // identity store, or password sign-in against users created by hand; defaults apply only when it is unset.
        var values = new List<(string, string)> { ("Identity:SeedDevTenant", seedDevTenant) };
        if (devPasswordSignIn is not null)
        {
            values.Add(("Identity:DevPasswordSignIn", devPasswordSignIn));
        }

        Assert.Equal(seeds, NewDayIdentity.SeedsDevTenant(Config([.. values]), new HostEnvironment(environment)));
    }

    [Theory]
    [InlineData(DevTenant.Admin, "identity-dev-password-admin")]
    [InlineData(DevTenant.Accountant, "identity-dev-password-accountant")]
    public void A_dev_users_password_lives_under_a_secret_named_after_the_user(string user, string secretName) =>
        // [SCENARIO] Key Vault secret names allow only letters, digits and dashes, so the name is the prefix plus
        // the part before '@'; the deployment scripts create exactly these names.
        Assert.Equal(secretName, DevTenant.PasswordSecretName(user));

    [Fact]
    public void The_secret_name_starts_with_the_published_prefix() =>
        // [SCENARIO] Operators find every dev password in Key Vault by this prefix.
        Assert.StartsWith(DevTenant.PasswordSecretPrefix, DevTenant.PasswordSecretName(DevTenant.Admin), StringComparison.Ordinal);

    [Theory]
    [InlineData("")]
    [InlineData("@dev")]
    public void A_sign_in_name_with_nothing_before_the_at_has_no_secret_name(string user) =>
        // [SCENARIO] "identity-dev-password-" alone would be one secret shared by every malformed name, so a blank
        // user part is a caller error, not a lookup.
        Assert.ThrowsAny<ArgumentException>(() => DevTenant.PasswordSecretName(user));

    private sealed class HostEnvironment(string name) : IHostEnvironment
    {
        public string EnvironmentName { get; set; } = name;

        public string ApplicationName { get; set; } = "NewDay.Host.Tests";

        public string ContentRootPath { get; set; } = AppContext.BaseDirectory;

        public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
    }
}
