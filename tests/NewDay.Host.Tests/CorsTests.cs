using System.Net;
using Microsoft.AspNetCore.TestHost;
using NewDay.Host.Identity;
using NewDay.Host.Tests.Identity;
using NewDay.Modules.Finance;

namespace NewDay.Host.Tests;

/// <summary>Sends CORS requests and reads the CORS answer.</summary>
internal static class Cors
{
    public const string App = "https://app.example.test";
    public const string Admin = "https://admin.example.test";
    public const string RequestedHeaders = "authorization,content-type,x-company-id";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>The arguments that list <see cref="App"/> and <see cref="Admin"/> as allowed origins.</summary>
    public static readonly string[] AllowedOrigins = [$"--Cors:AllowedOrigins:0={App}", $"--Cors:AllowedOrigins:1={Admin}"];

    /// <summary>A preflight as a browser sends it before a cross-origin call with a bearer token and a JSON body.</summary>
    public static async Task<HttpResponseMessage> PreflightAsync(HttpClient client, string path, string origin, string method)
    {
        using var request = new HttpRequestMessage(HttpMethod.Options, path);
        request.Headers.TryAddWithoutValidation("Origin", origin);
        request.Headers.TryAddWithoutValidation("Access-Control-Request-Method", method);
        request.Headers.TryAddWithoutValidation("Access-Control-Request-Headers", RequestedHeaders);
        return await client.SendAsync(request, Ct);
    }

    /// <summary>A simple cross-origin GET.</summary>
    public static async Task<HttpResponseMessage> GetAsync(HttpClient client, string path, string origin)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.TryAddWithoutValidation("Origin", origin);
        return await client.SendAsync(request, Ct);
    }

    /// <summary>A response header (response or content headers), values joined by commas; null when absent.</summary>
    public static string? Header(HttpResponseMessage response, string name)
    {
        ArgumentNullException.ThrowIfNull(response);
        if (response.Headers.TryGetValues(name, out var values) || response.Content.Headers.TryGetValues(name, out values))
        {
            return string.Join(",", values);
        }

        return null;
    }

    /// <summary>The names of all Access-Control-* response headers.</summary>
    public static List<string> CorsHeaders(HttpResponseMessage response)
    {
        ArgumentNullException.ThrowIfNull(response);
        return [.. response.Headers.Concat(response.Content.Headers)
            .Select(h => h.Key)
            .Where(k => k.StartsWith("Access-Control-", StringComparison.OrdinalIgnoreCase))];
    }

    /// <summary>The origin may call: exactly that origin is allowed, never <c>*</c>, never with credentials.</summary>
    public static void AssertAllowed(HttpResponseMessage response, string origin)
    {
        Assert.Equal(origin, Header(response, "Access-Control-Allow-Origin"));
        AssertNoWildcardOrCredentials(response);
    }

    /// <summary>The preflight allowed the method's call with the bearer token, JSON body and company header.</summary>
    public static void AssertPreflightAllowed(HttpResponseMessage response, string origin)
    {
        ArgumentNullException.ThrowIfNull(response);
        Assert.True(response.IsSuccessStatusCode, $"A preflight from a listed origin must succeed; got {response.StatusCode}");
        AssertAllowed(response, origin);
        var allowed = (Header(response, "Access-Control-Allow-Headers") ?? "")
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        foreach (var header in RequestedHeaders.Split(','))
        {
            Assert.Contains(header, allowed, StringComparer.OrdinalIgnoreCase);
        }
    }

    public static void AssertNoWildcardOrCredentials(HttpResponseMessage response)
    {
        Assert.NotEqual("*", Header(response, "Access-Control-Allow-Origin"));
        Assert.False(
            string.Equals(Header(response, "Access-Control-Allow-Credentials"), "true", StringComparison.OrdinalIgnoreCase),
            "CORS must never allow credentials: the API uses bearer tokens, not cookies");
    }
}

/// <summary>
/// Issue #42: the web app is served from its own origin and calls the API and the token service from the browser,
/// so the host answers CORS for the origins in <c>Cors:AllowedOrigins</c> and nobody else. No Docker.
/// </summary>
public sealed class CorsTests
{
    [Theory]
    [InlineData(Cors.App)]
    [InlineData(Cors.Admin)]
    public async Task A_listed_origin_passes_the_preflight_and_a_simple_get(string origin)
    {
        // [SCENARIO] Every listed origin (not only the first) may call with the bearer token, a JSON body and the
        // company header; without this the browser blocks the web app's first API call.
        await using var app = await HostStartsWithoutAzureTests.StartAsync([new FinanceModule()], Cors.AllowedOrigins);
        using var client = app.GetTestClient();

        using (var preflight = await Cors.PreflightAsync(client, "/", origin, "GET"))
        {
            Cors.AssertPreflightAllowed(preflight, origin);
        }

        using var get = await Cors.GetAsync(client, "/", origin);
        Assert.Equal(HttpStatusCode.OK, get.StatusCode);
        Cors.AssertAllowed(get, origin);
    }

    [Theory]
    [InlineData("https://evil.example.test")]
    [InlineData("http://app.example.test")]
    [InlineData("https://app.example.test.evil.example")]
    [InlineData("https://sub.app.example.test")]
    public async Task An_origin_not_listed_gets_no_allow_origin(string origin)
    {
        // [SCENARIO] An allow-list that matched by prefix, ignored the scheme or allowed subdomains would let
        // another site's script read our API's answers with a stolen token in the victim's browser.
        await using var app = await HostStartsWithoutAzureTests.StartAsync([new FinanceModule()], Cors.AllowedOrigins);
        using var client = app.GetTestClient();

        using var preflight = await Cors.PreflightAsync(client, "/", origin, "GET");
        using var get = await Cors.GetAsync(client, "/", origin);

        Assert.Null(Cors.Header(preflight, "Access-Control-Allow-Origin"));
        Assert.Null(Cors.Header(get, "Access-Control-Allow-Origin"));
        Cors.AssertNoWildcardOrCredentials(preflight);
        Cors.AssertNoWildcardOrCredentials(get);
    }

    [Fact]
    public async Task Without_configured_origins_there_are_no_cors_headers_at_all()
    {
        // [SCENARIO] CORS is off unless an operator lists the web app's origin; a local host or one serving the web
        // app from its own origin needs none.
        await using var app = await HostStartsWithoutAzureTests.StartAsync([new FinanceModule()]);
        using var client = app.GetTestClient();

        using var preflight = await Cors.PreflightAsync(client, "/", Cors.App, "GET");
        using var get = await Cors.GetAsync(client, "/", Cors.App);

        Assert.Empty(Cors.CorsHeaders(preflight));
        Assert.Empty(Cors.CorsHeaders(get));
    }
}

/// <summary>Issue #42: CORS on the token service and the identity API, which only exist with the identity store. Needs Docker.</summary>
public sealed class CorsWithIdentityTests(Postgres postgres) : IClassFixture<Postgres>
{
    private async Task<ConfiguredHost> StartAsync() =>
        await ConfiguredHost.StartAsync(
            ["--environment=Testing", $"--ConnectionStrings:{NewDayHost.DatabaseName}={await postgres.CreateDatabaseAsync()}", .. Cors.AllowedOrigins]);

    [Theory]
    [InlineData(IdentityPaths.Token, "POST")]
    [InlineData(IdentityPaths.Me, "GET")]
    public async Task A_listed_origin_passes_the_preflight_of_the_token_service_and_the_api(string path, string method)
    {
        // [SCENARIO] The web app redeems its code at /connect/token and calls the API with a bearer token from the
        // browser; the preflight must be answered before authentication (a preflight carries no token).
        await using var host = await StartAsync();

        using var preflight = await Cors.PreflightAsync(host.Client, path, Cors.App, method);

        Cors.AssertPreflightAllowed(preflight, Cors.App);
    }

    [Fact]
    public async Task The_token_endpoints_answer_carries_the_allow_origin_for_a_listed_origin()
    {
        // [SCENARIO] Passing the preflight is not enough: the browser hands the token response to the web app only
        // when the actual response names its origin too, including an OAuth error response.
        await using var host = await StartAsync();
        using var request = new HttpRequestMessage(HttpMethod.Post, IdentityPaths.Token)
        {
            Content = OAuthFlow.Form([new("grant_type", "authorization_code"), new("client_id", DevTenant.WebClientId), new("code", "not-a-code")]),
        };
        request.Headers.TryAddWithoutValidation("Origin", Cors.App);

        using var response = await host.Client.SendAsync(request, TestContext.Current.CancellationToken);

        Cors.AssertAllowed(response, Cors.App);
    }
}
