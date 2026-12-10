using System.Net;
using System.Text.Json.Nodes;
using NewDay.Host.Identity;
using NewDay.Kernel;

namespace NewDay.Host.Tests.Identity;

/// <summary>
/// Spec <c>docs/specs/explain-palette-et.md</c> E27 and decision 11 (#244): the missing-scope refusal carries the
/// command and the scope as named arguments, so the web app can say in plain words, in the user's language, which
/// permission is missing (the server message stays English for logs and agents). Needs Docker.
/// </summary>
public sealed class MissingScopeArgsTests(Postgres postgres) : IClassFixture<Postgres>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task E27_the_accountants_refusal_names_the_command_and_the_scope_as_args()
    {
        await using var host = await IdentityTestHost.StartAsync(postgres);
        var token = await host.SignInWebAsync(DevTenant.Accountant, "openid customer.write sales.post");

        using var response = await host.PostCommandAsync("/test/company.create", token.RequireAccessToken());

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        var body = JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct))!.AsObject();
        Assert.Equal(AccessErrorCodes.MissingScope, (string?)body["code"]);
        var args = Assert.IsType<JsonObject>(body["args"]);
        Assert.Equal("company.create", (string?)args["command"]);
        Assert.Equal(NewDayScopes.SetupAdmin, (string?)args["scope"]);
    }

    [Fact]
    public async Task E27_the_scope_arg_is_the_one_the_command_needs()
    {
        // Guards against an implementation that always names setup.admin.
        await using var host = await IdentityTestHost.StartAsync(postgres);
        var token = await host.SignInWebAsync(DevTenant.Accountant, "openid sales.post");

        using var response = await host.PostCommandAsync(IdentityTestHost.CommandPath(DevTenant.DemoCompanyId, "customer.create"), token.RequireAccessToken());

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        var args = JsonNode.Parse(await response.Content.ReadAsStringAsync(Ct))!["args"];
        Assert.Equal(("customer.create", NewDayScopes.CustomerWrite), ((string?)args?["command"], (string?)args?["scope"]));
    }
}
