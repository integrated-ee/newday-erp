using System.Net;
using NewDay.Host.Identity;
using NewDay.Kernel;

namespace NewDay.Host.Tests.Identity;

/// <summary>
/// Integrations use client credentials (Platform tab). The dev service client is a principal of its own with
/// the Accountant role on the demo company; its commands are recorded as a plugin/integration actor, and it
/// never acts on a person's behalf. Needs Docker.
/// </summary>
public sealed class ServiceClientTests(Postgres postgres) : IClassFixture<Postgres>
{
    private static readonly string CustomerCreateInDemo = IdentityTestHost.CommandPath(DevTenant.DemoCompanyId, "customer.create");

    [Fact]
    public async Task The_service_client_gets_a_token_for_its_own_principal_in_tenant_dev()
    {
        await using var host = await IdentityTestHost.StartAsync(postgres);

        var token = await OAuthFlow.ClientCredentialsAsync(host.Client, NewDayScopes.CustomerWrite);

        Assert.Equal(HttpStatusCode.OK, token.Status);
        Assert.InRange(token.ExpiresIn ?? 0L, 1L, 600L);
        Assert.Contains(NewDayScopes.CustomerWrite, token.Scopes);
        var me = await host.MeAsync(token.RequireAccessToken());
        Assert.Equal(ActorKind.Plugin, me.Kind);
        Assert.Equal(DevTenant.ServicePrincipalId.ToString("D"), me.Subject);
        Assert.Null(me.OnBehalfOf);
        Assert.Equal(DevTenant.TenantId, me.Tenant);
        Assert.Equal(DevTenant.ServiceClientId, me.ClientId);
    }

    [Fact]
    public async Task The_service_client_may_create_a_customer_in_the_demo_company_as_itself()
    {
        await using var host = await IdentityTestHost.StartAsync(postgres);
        var token = (await OAuthFlow.ClientCredentialsAsync(host.Client, NewDayScopes.CustomerWrite)).RequireAccessToken();

        using var response = await host.PostCommandAsync(CustomerCreateInDemo, token);

        var context = await IdentityTestHost.ReadContextAsync(response);
        Assert.Equal(DevTenant.TenantId, context.Tenant);
        Assert.Equal(DevTenant.DemoCompanyId, context.Company);
        Assert.Equal(DevTenant.ServicePrincipalId.ToString("D"), context.ActorId);
        Assert.Equal(ActorKind.Plugin, context.ActorKind);
        Assert.Null(context.OnBehalfOfId);
    }

    [Fact]
    public async Task The_service_client_asking_for_setup_admin_does_not_get_it_and_is_refused_company_create()
    {
        // [SCENARIO] Granted = requested ∩ what the principal's roles allow, for integrations as for persons.
        // Its Accountant role does not allow setup, so asking is not enough.
        await using var host = await IdentityTestHost.StartAsync(postgres);
        var token = await OAuthFlow.ClientCredentialsAsync(host.Client, NewDayScopes.CustomerWrite + " " + NewDayScopes.SetupAdmin);

        Assert.DoesNotContain(NewDayScopes.SetupAdmin, token.Scopes);
        using var response = await host.PostCommandAsync("/test/company.create", token.RequireAccessToken());
        var error = await IdentityTestHost.ReadErrorAsync(response, HttpStatusCode.Forbidden);
        Assert.Equal(AccessErrorCodes.MissingScope, error.Code);
        Assert.Equal(NewDayScopes.SetupAdmin, error.Rule);
    }

    [Fact]
    public async Task The_service_client_is_not_permitted_in_another_company()
    {
        await using var host = await IdentityTestHost.StartAsync(postgres);
        var token = (await OAuthFlow.ClientCredentialsAsync(host.Client, NewDayScopes.CustomerWrite)).RequireAccessToken();

        using var response = await host.PostCommandAsync(IdentityTestHost.CommandPath(Guid.NewGuid(), "customer.create"), token);

        var error = await IdentityTestHost.ReadErrorAsync(response, HttpStatusCode.Forbidden);
        Assert.Equal(AccessErrorCodes.NotPermitted, error.Code);
    }

    [Fact]
    public async Task A_wrong_client_secret_is_refused_invalid_client()
    {
        await using var host = await IdentityTestHost.StartAsync(postgres);

        var token = await OAuthFlow.ClientCredentialsAsync(host.Client, NewDayScopes.CustomerWrite, secret: "wrong-" + Guid.NewGuid().ToString("N"));

        Assert.True(
            token.Status is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized,
            $"A wrong client secret must be refused with 400 or 401; got {token.Status}: {token.Body}");
        Assert.Equal("invalid_client", token.Error);
        Assert.Null(token.AccessToken);
    }

    [Fact]
    public async Task Removing_the_secret_from_configuration_disables_the_already_seeded_client()
    {
        // [SCENARIO] Rotating a leaked secret out of configuration must lock the client out. If seeding only ever
        // adds and never removes, the old secret keeps working from the database after the restart.
        var database = await postgres.CreateDatabaseAsync();
        await using (var first = await IdentityTestHost.StartOnDatabaseAsync(database, withServiceSecret: true))
        {
            var before = await OAuthFlow.ClientCredentialsAsync(first.Client, NewDayScopes.CustomerWrite);
            Assert.Equal(HttpStatusCode.OK, before.Status);
        }

        await using var second = await IdentityTestHost.StartOnDatabaseAsync(database, withServiceSecret: false);

        var after = await OAuthFlow.ClientCredentialsAsync(second.Client, NewDayScopes.CustomerWrite);

        Assert.Equal("invalid_client", after.Error);
        Assert.Null(after.AccessToken);
    }

    [Fact]
    public async Task Without_a_configured_secret_the_service_client_does_not_exist()
    {
        // [SCENARIO] Secrets never go in the repo: the service client is seeded only when its secret is configured,
        // so a fresh checkout has no client anyone could authenticate as with a guessable default.
        await using var host = await IdentityTestHost.StartAsync(postgres, withServiceSecret: false);

        var token = await OAuthFlow.ClientCredentialsAsync(host.Client, NewDayScopes.CustomerWrite);

        Assert.Equal("invalid_client", token.Error);
        Assert.Null(token.AccessToken);
    }
}
