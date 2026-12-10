using NewDay.Host.Identity;

namespace NewDay.Host.Tests.Identity;

/// <summary>
/// Spec docs/specs/slice-4/contracts.md C38: the dev tenant's accountant manages recurring contracts. The "Bookkeeping"
/// permission set adds <c>contract.*</c>, so a token asking for <c>contract.write</c> gets it, while the accountant still
/// cannot get setup.admin. Needs Docker.
/// </summary>
public sealed class ContractDevAccessTests(Postgres postgres) : IClassFixture<Postgres>
{
    [Fact]
    public async Task C38_the_accountant_gets_the_contract_scope_on_the_web()
    {
        await using var host = await IdentityTestHost.StartAsync(postgres);

        var token = await host.SignInWebAsync(DevTenant.Accountant, "openid sales.post contract.write setup.admin");

        Assert.Contains("contract.write", token.Scopes);
        Assert.Contains(NewDayScopes.SalesPost, token.Scopes);
        Assert.DoesNotContain(NewDayScopes.SetupAdmin, token.Scopes);
    }
}
