using System.Net;
using System.Text.Json;
using NewDay.Host.Identity;

namespace NewDay.Host.Tests.Identity;

/// <summary>
/// Spec form-usability, open question 8 (decided: yes): the web app revokes its refresh token when the person
/// signs out. Ending the server session leaves a 30-day refresh token working; a copy of it (a shared computer)
/// would keep getting access tokens. Needs Docker.
/// </summary>
public sealed class RevocationTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const string Scope = "openid offline_access customer.write";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Discovery_names_the_revocation_endpoint()
    {
        await using var host = await IdentityTestHost.StartAsync(postgres);

        using var response = await host.GetAsync("/.well-known/openid-configuration", accessToken: null);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));

        Assert.True(document.RootElement.TryGetProperty("revocation_endpoint", out var endpoint), "oidc-client-ts finds the revocation endpoint through discovery.");
        Assert.Equal("http://localhost" + IdentityPaths.Revocation, endpoint.GetString());
    }

    [Fact]
    public async Task A_revoked_web_refresh_token_no_longer_refreshes()
    {
        await using var host = await IdentityTestHost.StartAsync(postgres);
        var token = await host.SignInWebAsync(DevTenant.Accountant, Scope);
        var refreshToken = token.RefreshToken ?? throw new InvalidOperationException($"offline_access must yield a refresh token: {token.Body}");

        // What oidc-client-ts sends at sign-out: the public client names itself, no secret.
        using var revoked = await host.Client.PostAsync(
            IdentityPaths.Revocation,
            OAuthFlow.Form(
            [
                KeyValuePair.Create("token", refreshToken),
                KeyValuePair.Create("token_type_hint", "refresh_token"),
                KeyValuePair.Create("client_id", DevTenant.WebClientId),
            ]),
            Ct);
        Assert.True(revoked.StatusCode == HttpStatusCode.OK, $"Revocation must succeed; got {revoked.StatusCode}: {await revoked.Content.ReadAsStringAsync(Ct)}");

        var refreshed = await OAuthFlow.RefreshAsync(host.Client, DevTenant.WebClientId, refreshToken);

        Assert.Equal(HttpStatusCode.BadRequest, refreshed.Status);
        Assert.Equal("invalid_grant", refreshed.Error);
        Assert.Null(refreshed.AccessToken);
    }
}
