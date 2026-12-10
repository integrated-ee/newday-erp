using NewDay.Host.Identity;

namespace NewDay.Host.Tests.Identity;

/// <summary>
/// Spec "Where it lives": the dev tenant's accountant works the CRM. The "Bookkeeping" permission set adds
/// <c>contact.*</c> and <c>crm.*</c>, so a token asking for <c>crm.write</c> gets it, while the accountant
/// still cannot get setup.admin. Needs Docker.
/// </summary>
public sealed class CrmDevAccessTests(Postgres postgres) : IClassFixture<Postgres>
{
    [Fact]
    public async Task The_accountant_gets_the_crm_scope_on_the_web()
    {
        await using var host = await IdentityTestHost.StartAsync(postgres);

        var token = await host.SignInWebAsync(DevTenant.Accountant, "openid customer.write sales.post crm.write setup.admin");

        Assert.Contains("crm.write", token.Scopes);
        Assert.Contains(NewDayScopes.SalesPost, token.Scopes);
        Assert.DoesNotContain(NewDayScopes.SetupAdmin, token.Scopes);
    }

    [Fact]
    public async Task The_admin_gets_the_crm_scope_too()
    {
        await using var host = await IdentityTestHost.StartAsync(postgres);

        var token = await host.SignInWebAsync(DevTenant.Admin, "openid crm.write");

        Assert.Contains("crm.write", token.Scopes);
    }
}
