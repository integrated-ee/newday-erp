using System.Buffers.Text;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Primitives;
using NewDay.Host.Identity;
using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Host.Tests.Identity;

/// <summary>
/// A host with the token service on a TestServer and its own PostgreSQL database (Testcontainers),
/// plus test-only command endpoints guarded by <c>RequireCommand</c>. One per test: nothing is shared.
/// </summary>
internal sealed class IdentityTestHost : IAsyncDisposable
{
    /// <summary>Secret of the dev service client in these tests. Test-only, never a real secret.</summary>
    public const string ServiceSecret = "test-only-service-client-secret-7c41e2";

    /// <summary>The MCP resource indicator (RFC 8707) of this server.</summary>
    public const string McpResource = "http://localhost/mcp";

    /// <summary>The tools the test tool list filters with <see cref="ICommandAccess.IsVisible"/>, in this order.</summary>
    public static readonly string[] AllTools =
        ["company.create", "customer.create", "customer.update", "sales.post-invoice", "identity.revoke-membership", MetaTools.Simulate, MetaTools.Explain];

    /// <summary>Web defaults; enums read as strings or numbers.</summary>
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private IdentityTestHost(WebApplication app)
    {
        App = app;
        Client = app.GetTestClient();
    }

    public WebApplication App { get; }

    /// <summary>Client of the TestServer: base address http://localhost/, follows no redirects, keeps no cookies.</summary>
    public HttpClient Client { get; }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Starts the host in the Testing environment (dev sign-in and dev seeding on) on a fresh database.</summary>
    /// <param name="postgres">The class's PostgreSQL container.</param>
    /// <param name="withServiceSecret">Configure the dev service client's secret, so the client is seeded.</param>
    public static async Task<IdentityTestHost> StartAsync(Postgres postgres, bool withServiceSecret = true) =>
        await StartOnDatabaseAsync(await postgres.CreateDatabaseAsync(), withServiceSecret);

    /// <summary>Starts the host on an existing database, e.g. to restart with different configuration.</summary>
    /// <param name="database">Connection string of the database.</param>
    /// <param name="withServiceSecret">Configure the dev service client's secret.</param>
    /// <param name="modules">The modules to install; null installs Finance only.</param>
    /// <param name="kernel">A kernel to register as <see cref="IKernel"/>; null registers none.</param>
    /// <param name="settings">More configuration as <c>key=value</c>, e.g. <c>Scheduler:TickSeconds=1</c>.</param>
    /// <param name="services">Replaces or adds services after the host's own, e.g. a clock.</param>
    public static async Task<IdentityTestHost> StartOnDatabaseAsync(
        string database,
        bool withServiceSecret = true,
        IReadOnlyList<IModule>? modules = null,
        IKernel? kernel = null,
        IReadOnlyList<string>? settings = null,
        Action<IServiceCollection>? services = null)
    {
        string[] args = ["--environment=Testing", $"--ConnectionStrings:{NewDayHost.DatabaseName}={database}"];
        if (withServiceSecret)
        {
            args = [.. args, $"--Secrets:{DevTenant.ServiceClientSecretName}={ServiceSecret}"];
        }

        args = [.. args, .. (settings ?? []).Select(setting => "--" + setting)];

        var builder = NewDayHost.CreateBuilder(args, modules ?? [new FinanceModule()]);
        builder.WebHost.UseTestServer();
        if (kernel is not null)
        {
            builder.Services.AddSingleton(kernel);
        }

        services?.Invoke(builder.Services);
        var app = builder.Build();
        app.MapNewDay();
        MapTestEndpoints(app);
        await app.StartAsync(Ct);
        return new IdentityTestHost(app);
    }

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        await App.DisposeAsync();
    }

    /// <summary>The test endpoint of a company-level command with the company in the route.</summary>
    public static string CommandPath(Guid company, string contractName) => $"/test/{company:D}/{contractName}";

    /// <summary>An MCP-style loopback redirect URI on a random port.</summary>
    public static Uri NewMcpRedirect() =>
        new("http://127.0.0.1:" + RandomNumberGenerator.GetInt32(40_000, 60_000).ToString(CultureInfo.InvariantCulture) + "/callback");

    /// <summary>An authorization request of the web app.</summary>
    public static AuthorizeRequest WebRequest(string scope) => new(DevTenant.WebClientId, DevTenant.WebRedirectUri, scope);

    /// <summary>An authorization request of the MCP client, as Claude sends it: loopback redirect, PKCE S256, resource indicator.</summary>
    public static AuthorizeRequest McpRequest(string scope) => new(DevTenant.McpClientId, NewMcpRedirect(), scope) { Resource = McpResource };

    /// <summary>Signs in on the web app through the full code + PKCE flow. The web app is first-party: no consent page.</summary>
    /// <param name="user">The dev user to sign in as.</param>
    /// <param name="scope">The requested scopes.</param>
    /// <param name="tenant">The tenant slug to send as the <c>tenant</c> parameter; null sends none.</param>
    public async Task<TokenResult> SignInWebAsync(string user, string scope, string? tenant = null)
    {
        var browser = new TestBrowser(Client);
        var request = WebRequest(scope) with { Tenant = tenant };
        var outcome = await OAuthFlow.AuthorizeAsync(browser, request, user, consent: null);
        var code = outcome.Code
            ?? throw new InvalidOperationException($"The web app must get an authorization code for {user} without a consent page; got {outcome}");
        var token = await OAuthFlow.RedeemCodeAsync(Client, request, code);
        _ = token.RequireAccessToken();
        return token;
    }

    /// <summary>Connects the MCP client: signs in, accepts the consent page, redeems the code.</summary>
    public async Task<TokenResult> SignInMcpAsync(string user, string scope)
    {
        var browser = new TestBrowser(Client);
        var request = McpRequest(scope);
        var outcome = await OAuthFlow.AuthorizeAsync(browser, request, user, consent: "accept");
        var code = outcome.Code
            ?? throw new InvalidOperationException($"The MCP client must get an authorization code for {user} after consent; got {outcome}");
        var token = await OAuthFlow.RedeemCodeAsync(Client, request, code);
        _ = token.RequireAccessToken();
        return token;
    }

    /// <summary>GET with an optional bearer token.</summary>
    public async Task<HttpResponseMessage> GetAsync(string path, string? accessToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        if (accessToken is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        }

        return await Client.SendAsync(request, Ct);
    }

    /// <summary>POSTs to a test command endpoint.</summary>
    /// <param name="path">The endpoint, e.g. <see cref="CommandPath"/>.</param>
    /// <param name="accessToken">Bearer token; null sends none.</param>
    /// <param name="companyHeader">Value of the <c>X-Company-Id</c> header; null sends none.</param>
    /// <param name="body">JSON body.</param>
    /// <param name="extraHeaders">More request headers.</param>
    public async Task<HttpResponseMessage> PostCommandAsync(
        string path,
        string? accessToken,
        string? companyHeader = null,
        string body = "{}",
        IReadOnlyList<KeyValuePair<string, string>>? extraHeaders = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        if (accessToken is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        }

        if (companyHeader is not null)
        {
            request.Headers.TryAddWithoutValidation(IdentityPaths.CompanyHeader, companyHeader);
        }

        foreach (var header in extraHeaders ?? [])
        {
            request.Headers.TryAddWithoutValidation(header.Key, header.Value);
        }

        return await Client.SendAsync(request, Ct);
    }

    /// <summary>GET /api/identity/me with the token; fails unless 200.</summary>
    public async Task<IdentityMe> MeAsync(string accessToken)
    {
        using var response = await GetAsync(IdentityPaths.Me, accessToken);
        var body = await response.Content.ReadAsStringAsync(Ct);
        ExpectStatus(response.StatusCode, HttpStatusCode.OK, $"{IdentityPaths.Me} must answer 200 for a valid token; got {response.StatusCode}: {body}");
        return JsonSerializer.Deserialize<IdentityMe>(body, Json) ?? throw new InvalidOperationException("Empty /me body.");
    }

    /// <summary>The tools of <see cref="AllTools"/> the token's caller can see.</summary>
    public async Task<List<string>> VisibleToolsAsync(string accessToken)
    {
        using var response = await GetAsync("/test/tools", accessToken);
        var body = await response.Content.ReadAsStringAsync(Ct);
        ExpectStatus(response.StatusCode, HttpStatusCode.OK, $"The tool list must answer 200 for a valid token; got {response.StatusCode}: {body}");
        return JsonSerializer.Deserialize<List<string>>(body, Json) ?? [];
    }

    /// <summary>Changes identity data directly, as test setup only (the product changes it through commands).</summary>
    public async Task UpdateIdentityAsync(Func<IdentityDbContext, Task> change)
    {
        ArgumentNullException.ThrowIfNull(change);
        await using var scope = App.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        await change(db);
        await db.SaveChangesAsync(Ct);
    }

    /// <summary>Reads the command context a test endpoint echoed; fails unless 200.</summary>
    public static async Task<ContextView> ReadContextAsync(HttpResponseMessage response)
    {
        ArgumentNullException.ThrowIfNull(response);
        var body = await response.Content.ReadAsStringAsync(Ct);
        ExpectStatus(response.StatusCode, HttpStatusCode.OK, $"The command must be allowed (200); got {response.StatusCode}: {body}");
        return JsonSerializer.Deserialize<ContextView>(body, Json) ?? throw new InvalidOperationException("Empty context body.");
    }

    /// <summary>Reads the typed error of a refusal; fails unless the status is <paramref name="expected"/>.</summary>
    public static async Task<TypedError> ReadErrorAsync(HttpResponseMessage response, HttpStatusCode expected)
    {
        ArgumentNullException.ThrowIfNull(response);
        var body = await response.Content.ReadAsStringAsync(Ct);
        ExpectStatus(response.StatusCode, expected, $"The refusal must be {expected}; got {response.StatusCode}: {body}");
        try
        {
            return JsonSerializer.Deserialize<TypedError>(body, Json) ?? throw new InvalidOperationException("Empty error body.");
        }
        catch (JsonException e)
        {
            throw new InvalidOperationException($"The refusal body must be a TypedError; got: {body}", e);
        }
    }

    /// <summary>Fails with <paramref name="message"/> (which should include the body) unless the status is as expected.</summary>
    internal static void ExpectStatus(HttpStatusCode actual, HttpStatusCode expected, string message)
    {
        if (actual != expected)
        {
            Assert.Fail(message);
        }
    }

    private static void MapTestEndpoints(WebApplication app)
    {
        app.MapPost("/test/{companyId}/customer.create", EchoContext).RequireCommand("customer.create");
        app.MapPost("/test/customer.create", EchoContext).RequireCommand("customer.create");
        app.MapPost("/test/company.create", EchoContext).RequireCommand("company.create");
        app.MapPost("/test/{companyId}/nosuchmodule.do-thing", EchoContext).RequireCommand("nosuchmodule.do-thing");
        app.MapGet("/test/tools", (HttpContext context, ICommandAccess access) => AllTools.Where(t => access.IsVisible(context.User, t)).ToArray())
            .RequireAuthorization();
    }

    private static IResult EchoContext(HttpContext context) => Results.Ok(ContextView.Of(context.GetCommandContext()));
}

/// <summary>The <see cref="CommandContext"/> a test endpoint echoes, flattened so it round-trips through JSON.</summary>
internal sealed record ContextView(Guid Tenant, Guid Company, string ActorId, ActorKind ActorKind, string? OnBehalfOfId, ActorKind? OnBehalfOfKind)
{
    public static ContextView Of(CommandContext context) => new(
        context.Tenant.Value,
        context.Company.Value,
        context.Actor.Id,
        context.Actor.Kind,
        context.OnBehalfOf?.Id,
        context.OnBehalfOf?.Kind);
}

/// <summary>A browser for the TestServer: keeps cookies itself, never follows redirects.</summary>
internal sealed class TestBrowser(HttpClient client)
{
    private readonly Dictionary<string, string> _cookies = new(StringComparer.Ordinal);

    public bool HasCookies => _cookies.Count > 0;

    /// <summary>The names of the cookies the browser holds.</summary>
    public IReadOnlyCollection<string> CookieNames => [.. _cookies.Keys];

    /// <summary>Drops a cookie, as a server's sign-out would (e.g. the end-session endpoint of #235).</summary>
    public void Forget(string name) => _cookies.Remove(name);

    /// <summary>A copy with the same cookies (a second tab, or a stolen cookie jar).</summary>
    public TestBrowser Clone()
    {
        var copy = new TestBrowser(client);
        foreach (var (name, value) in _cookies)
        {
            copy._cookies[name] = value;
        }

        return copy;
    }

    public async Task<HttpResponseMessage> GetAsync(string url)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        return await SendAsync(request);
    }

    public async Task<HttpResponseMessage> PostFormAsync(string url, IEnumerable<KeyValuePair<string, string>> fields)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = OAuthFlow.Form(fields) };
        return await SendAsync(request);
    }

    public async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (_cookies.Count > 0)
        {
            request.Headers.TryAddWithoutValidation("Cookie", string.Join("; ", _cookies.Select(c => c.Key + "=" + c.Value)));
        }

        var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        if (response.Headers.TryGetValues("Set-Cookie", out var setCookies))
        {
            foreach (var setCookie in setCookies)
            {
                Store(setCookie);
            }
        }

        return response;
    }

    private void Store(string setCookie)
    {
        var pair = setCookie.Split(';', 2)[0];
        var equals = pair.IndexOf('=', StringComparison.Ordinal);
        if (equals <= 0)
        {
            return;
        }

        var name = pair[..equals].Trim();
        var value = pair[(equals + 1)..].Trim();
        var deleted = value.Length == 0
            || setCookie.Contains("expires=Thu, 01 Jan 1970", StringComparison.OrdinalIgnoreCase)
            || setCookie.Contains("max-age=0", StringComparison.OrdinalIgnoreCase);
        if (deleted)
        {
            _cookies.Remove(name);
        }
        else
        {
            _cookies[name] = value;
        }
    }
}

/// <summary>A PKCE pair (RFC 7636): the verifier and its S256 challenge.</summary>
internal sealed record Pkce(string Verifier, string Challenge)
{
    public static Pkce Create()
    {
        var verifier = Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));
        return new(verifier, Base64Url.EncodeToString(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))));
    }
}

/// <summary>An OAuth authorization request (code flow).</summary>
internal sealed record AuthorizeRequest(string ClientId, Uri RedirectUri, string Scope)
{
    public string State { get; init; } = "state-" + Guid.NewGuid().ToString("N");

    /// <summary>The PKCE pair; null sends no <c>code_challenge</c>.</summary>
    public Pkce? Proof { get; init; } = Pkce.Create();

    public string ChallengeMethod { get; init; } = "S256";

    /// <summary>The RFC 8707 resource indicator; null sends none.</summary>
    public string? Resource { get; init; }

    /// <summary>The tenant slug to sign in to (<c>tenant</c> parameter); null sends none.</summary>
    public string? Tenant { get; init; }

    /// <summary>The OIDC <c>prompt</c> parameter, e.g. "none"; null sends none.</summary>
    public string? Prompt { get; init; }

    /// <summary>The authorize URL, relative to the server.</summary>
    public string Url()
    {
        var query = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["client_id"] = ClientId,
            ["redirect_uri"] = RedirectUri.AbsoluteUri,
            ["response_type"] = "code",
            ["scope"] = Scope,
            ["state"] = State,
        };
        if (Proof is not null)
        {
            query["code_challenge"] = Proof.Challenge;
            query["code_challenge_method"] = ChallengeMethod;
        }

        if (Resource is not null)
        {
            query["resource"] = Resource;
        }

        if (Tenant is not null)
        {
            query["tenant"] = Tenant;
        }

        if (Prompt is not null)
        {
            query["prompt"] = Prompt;
        }

        return QueryHelpers.AddQueryString(IdentityPaths.Authorize, query);
    }
}

/// <summary>Where an authorization request ended: at the client's redirect URI (code or error), or somewhere else.</summary>
/// <param name="Status">Status of the last response.</param>
/// <param name="Location">The resolved redirect target of the last response, if any.</param>
/// <param name="Code">The authorization code, when the client's redirect URI got one.</param>
/// <param name="State">The state echoed to the client's redirect URI.</param>
/// <param name="Error">The OAuth error sent to the client's redirect URI.</param>
/// <param name="Body">Body of the last response.</param>
internal sealed record AuthorizationOutcome(HttpStatusCode Status, Uri? Location, string? Code, string? State, string? Error, string Body)
{
    public override string ToString() =>
        $"status {Status}, location {Location}, code {(Code is null ? "none" : "issued")}, error {Error ?? "none"}, body {(Body.Length > 400 ? string.Concat(Body.AsSpan(0, 400), "...") : Body)}";
}

/// <summary>A token endpoint response.</summary>
internal sealed record TokenResult(
    HttpStatusCode Status,
    string Body,
    string? AccessToken,
    string? TokenType,
    long? ExpiresIn,
    string? Scope,
    string? RefreshToken,
    string? Error,
    string? IdToken = null)
{
    /// <summary>The granted scopes from the <c>scope</c> parameter.</summary>
    public string[] Scopes => Scope is null ? [] : Scope.Split(' ', StringSplitOptions.RemoveEmptyEntries);

    public string RequireAccessToken() =>
        AccessToken ?? throw new InvalidOperationException($"The token endpoint must issue an access token; got {Status}: {Body}");
}

/// <summary>A form to post: its action and fields.</summary>
internal sealed record FormPost(string Action, IReadOnlyList<KeyValuePair<string, string>> Fields)
{
    public FormPost With(string name, string value) =>
        this with { Fields = [.. Fields.Where(f => !string.Equals(f.Key, name, StringComparison.OrdinalIgnoreCase)), new KeyValuePair<string, string>(name, value)] };

    public FormPost Without(string name) =>
        this with { Fields = [.. Fields.Where(f => !string.Equals(f.Key, name, StringComparison.OrdinalIgnoreCase))] };
}

/// <summary>The OAuth flows a browser and a client run against the token service.</summary>
internal static class OAuthFlow
{
    public const string AntiforgeryField = "__RequestVerificationToken";

    private static readonly Uri ServerBase = new("http://localhost/");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>
    /// Runs an authorization request in the browser: signs in as <paramref name="signInAs"/> when sent to the
    /// sign-in page, answers a consent page with <paramref name="consent"/> (null leaves it unanswered), and
    /// stops at the first response that is not one of those.
    /// </summary>
    public static async Task<AuthorizationOutcome> AuthorizeAsync(TestBrowser browser, AuthorizeRequest request, string? signInAs, string? consent = null)
    {
        ArgumentNullException.ThrowIfNull(browser);
        ArgumentNullException.ThrowIfNull(request);
        var response = await browser.GetAsync(request.Url());
        try
        {
            var location = LocationOf(response);
            if (signInAs is not null && location is not null && IsServerPath(location, IdentityPaths.SignIn))
            {
                var returnTo = await SignInAsync(browser, location.PathAndQuery, signInAs);
                response.Dispose();
                response = await browser.GetAsync(returnTo);
            }

            if (consent is not null && response.StatusCode == HttpStatusCode.OK)
            {
                var html = await response.Content.ReadAsStringAsync(Ct);
                if (Html.IsConsentPage(html))
                {
                    response.Dispose();
                    return await SubmitConsentAsync(browser, request, html, consent);
                }
            }

            return await OutcomeAsync(response, request);
        }
        finally
        {
            response.Dispose();
        }
    }

    /// <summary>Sends an authorization request with no session; asserts it is sent to the sign-in page and returns that URL.</summary>
    public static async Task<string> ChallengeAsync(TestBrowser browser, AuthorizeRequest request)
    {
        ArgumentNullException.ThrowIfNull(browser);
        ArgumentNullException.ThrowIfNull(request);
        using var response = await browser.GetAsync(request.Url());
        var location = LocationOf(response);
        Assert.True(
            location is not null && IsServerPath(location, IdentityPaths.SignIn),
            $"An authorization request without a session must redirect to {IdentityPaths.SignIn}; got {response.StatusCode} to {location}");
        return location!.PathAndQuery;
    }

    /// <summary>Loads the sign-in page and returns its form (hidden fields include the antiforgery token and the return URL).</summary>
    public static async Task<FormPost> SignInFormAsync(TestBrowser browser, string signInUrl)
    {
        ArgumentNullException.ThrowIfNull(browser);
        using var page = await browser.GetAsync(signInUrl);
        var html = await page.Content.ReadAsStringAsync(Ct);
        IdentityTestHost.ExpectStatus(page.StatusCode, HttpStatusCode.OK, $"The sign-in page must load; got {page.StatusCode}: {html}");
        var action = Html.FormAction(html);
        return new FormPost(action is { Length: > 0 } ? action : signInUrl, Html.HiddenInputs(html));
    }

    /// <summary>Signs in on the sign-in page; asserts the redirect back and returns its target.</summary>
    public static async Task<string> SignInAsync(TestBrowser browser, string signInUrl, string user)
    {
        ArgumentNullException.ThrowIfNull(browser);
        var form = await SignInFormAsync(browser, signInUrl);
        using var response = await browser.PostFormAsync(form.Action, form.With("user", user).Fields);
        var location = LocationOf(response);
        Assert.True(
            location is not null,
            $"Signing in as {user} must redirect back to the return URL; got {response.StatusCode}: {await response.Content.ReadAsStringAsync(Ct)}");
        return location!.PathAndQuery;
    }

    /// <summary>Posts the consent page's form with the decision.</summary>
    /// <param name="withAntiforgery">False drops the antiforgery token from the post.</param>
    public static async Task<AuthorizationOutcome> SubmitConsentAsync(TestBrowser browser, AuthorizeRequest request, string consentPage, string decision, bool withAntiforgery = true)
    {
        ArgumentNullException.ThrowIfNull(browser);
        var action = Html.FormAction(consentPage);
        var form = new FormPost(action is { Length: > 0 } ? action : IdentityPaths.Authorize, Html.HiddenInputs(consentPage)).With("decision", decision);
        if (!withAntiforgery)
        {
            form = form.Without(AntiforgeryField);
        }

        using var response = await browser.PostFormAsync(form.Action, form.Fields);
        return await OutcomeAsync(response, request);
    }

    /// <summary>Redeems an authorization code.</summary>
    /// <param name="verifier">The code_verifier; null sends the request's own, empty sends none.</param>
    /// <param name="clientId">The client redeeming it; null uses the request's.</param>
    /// <param name="resource">The RFC 8707 resource indicator; null sends none.</param>
    public static Task<TokenResult> RedeemCodeAsync(HttpClient client, AuthorizeRequest request, string code, string? verifier = null, string? clientId = null, string? resource = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        var form = new List<KeyValuePair<string, string>>
        {
            new("grant_type", "authorization_code"),
            new("client_id", clientId ?? request.ClientId),
            new("code", code),
            new("redirect_uri", request.RedirectUri.AbsoluteUri),
        };
        var codeVerifier = verifier ?? request.Proof?.Verifier;
        if (!string.IsNullOrEmpty(codeVerifier))
        {
            form.Add(new("code_verifier", codeVerifier));
        }

        if (resource is not null)
        {
            form.Add(new("resource", resource));
        }

        return TokenAsync(client, form);
    }

    /// <summary>A client credentials grant.</summary>
    public static Task<TokenResult> ClientCredentialsAsync(HttpClient client, string scope, string secret = IdentityTestHost.ServiceSecret, string clientId = DevTenant.ServiceClientId) =>
        TokenAsync(client, [new("grant_type", "client_credentials"), new("client_id", clientId), new("client_secret", secret), new("scope", scope)]);

    /// <summary>A refresh token grant.</summary>
    /// <param name="scope">A narrower scope to ask for; null asks for the original grant.</param>
    public static Task<TokenResult> RefreshAsync(HttpClient client, string clientId, string refreshToken, string? scope = null)
    {
        var form = new List<KeyValuePair<string, string>> { new("grant_type", "refresh_token"), new("client_id", clientId), new("refresh_token", refreshToken) };
        if (scope is not null)
        {
            form.Add(new("scope", scope));
        }

        return TokenAsync(client, form);
    }

    /// <summary>POSTs a form to the token endpoint and reads the standard response parameters.</summary>
    public static async Task<TokenResult> TokenAsync(HttpClient client, IEnumerable<KeyValuePair<string, string>> form)
    {
        ArgumentNullException.ThrowIfNull(client);
        using var content = Form(form);
        using var response = await client.PostAsync(IdentityPaths.Token, content, Ct);
        var body = await response.Content.ReadAsStringAsync(Ct);
        try
        {
            using var document = JsonDocument.Parse(body);
            var root = document.RootElement;
            long? expiresIn = root.TryGetProperty("expires_in", out var e) && e.ValueKind == JsonValueKind.Number ? e.GetInt64() : null;
            return new TokenResult(
                response.StatusCode,
                body,
                Text(root, "access_token"),
                Text(root, "token_type"),
                expiresIn,
                Text(root, "scope"),
                Text(root, "refresh_token"),
                Text(root, "error"),
                Text(root, "id_token"));
        }
        catch (JsonException)
        {
            return new TokenResult(response.StatusCode, body, null, null, null, null, null, null);
        }
    }

    /// <summary>Where the response redirects to, resolved against the server; null when it does not redirect.</summary>
    public static Uri? LocationOf(HttpResponseMessage response)
    {
        ArgumentNullException.ThrowIfNull(response);
        var status = (int)response.StatusCode;
        return status is >= 300 and < 400 && response.Headers.Location is { } location ? new Uri(ServerBase, location) : null;
    }

    /// <summary>Reads where an authorization request ended.</summary>
    public static async Task<AuthorizationOutcome> OutcomeAsync(HttpResponseMessage response, AuthorizeRequest request)
    {
        ArgumentNullException.ThrowIfNull(response);
        ArgumentNullException.ThrowIfNull(request);
        var body = await response.Content.ReadAsStringAsync(Ct);
        var location = LocationOf(response);
        if (location is not null
            && string.Equals(location.GetLeftPart(UriPartial.Path), request.RedirectUri.GetLeftPart(UriPartial.Path), StringComparison.OrdinalIgnoreCase))
        {
            var query = QueryHelpers.ParseQuery(location.Query);
            return new AuthorizationOutcome(response.StatusCode, location, Param(query, "code"), Param(query, "state"), Param(query, "error"), body);
        }

        return new AuthorizationOutcome(response.StatusCode, location, null, null, null, body);
    }

    internal static FormUrlEncodedContent Form(IEnumerable<KeyValuePair<string, string>> fields) =>
        new(fields.Select(f => new KeyValuePair<string?, string?>(f.Key, f.Value)));

    private static bool IsServerPath(Uri location, string path) =>
        string.Equals(location.Host, "localhost", StringComparison.OrdinalIgnoreCase)
        && location.IsDefaultPort
        && location.AbsolutePath.StartsWith(path, StringComparison.OrdinalIgnoreCase);

    private static string? Param(Dictionary<string, StringValues> query, string name) =>
        query.TryGetValue(name, out var value) ? value.ToString() : null;

    private static string? Text(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;
}

/// <summary>Just enough HTML reading for the sign-in and consent forms.</summary>
internal static partial class Html
{
    public static bool IsConsentPage(string html) => html.Contains("name=\"decision\"", StringComparison.OrdinalIgnoreCase);

    /// <summary>All <c>&lt;input type="hidden"&gt;</c> fields of the page, decoded.</summary>
    public static List<KeyValuePair<string, string>> HiddenInputs(string html)
    {
        var fields = new List<KeyValuePair<string, string>>();
        foreach (Match input in InputTag().Matches(html))
        {
            var attributes = Attributes(input.Value);
            if (attributes.TryGetValue("type", out var type)
                && string.Equals(type, "hidden", StringComparison.OrdinalIgnoreCase)
                && attributes.TryGetValue("name", out var name))
            {
                fields.Add(new KeyValuePair<string, string>(name, attributes.GetValueOrDefault("value") ?? ""));
            }
        }

        return fields;
    }

    /// <summary>The action of the page's first form; null when it has none.</summary>
    public static string? FormAction(string html)
    {
        var form = FormTag().Match(html);
        return form.Success ? Attributes(form.Value).GetValueOrDefault("action") : null;
    }

    /// <summary>The value of a field, or null.</summary>
    public static string? Value(IEnumerable<KeyValuePair<string, string>> fields, string name) =>
        fields.Where(f => string.Equals(f.Key, name, StringComparison.OrdinalIgnoreCase)).Select(f => f.Value).FirstOrDefault();

    private static Dictionary<string, string> Attributes(string tag)
    {
        var attributes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match attribute in Attribute().Matches(tag))
        {
            attributes.TryAdd(attribute.Groups["name"].Value, WebUtility.HtmlDecode(attribute.Groups["value"].Value));
        }

        return attributes;
    }

    [GeneratedRegex(@"<input\b[^>]*>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex InputTag();

    [GeneratedRegex(@"<form\b[^>]*>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FormTag();

    [GeneratedRegex(@"(?<name>[A-Za-z_:][-A-Za-z0-9_:.]*)\s*=\s*(?:""(?<value>[^""]*)""|'(?<value>[^']*)')", RegexOptions.CultureInvariant)]
    private static partial Regex Attribute();
}

/// <summary>
/// A class fixture's sign-in that stays valid however long the class runs (#568): access tokens live 10 minutes, and under
/// a loaded full run a class's later tests start well after its fixture signed in, so they got 401. The token is signed in
/// again once it is older than <see cref="MaxAge"/>.
/// </summary>
internal sealed class FixtureToken
{
    /// <summary>Half the access token lifetime: a token handed out is always valid for minutes more.</summary>
    internal static readonly TimeSpan MaxAge = TimeSpan.FromMinutes(5);

    private readonly IdentityTestHost _host;
    private readonly string _user;
    private readonly string _scope;
    private readonly TimeProvider _clock;
    private readonly TimeSpan _maxAge;
    private readonly Lock _gate = new();
    private string _token;
    private DateTimeOffset _signedInAt;

    private FixtureToken(IdentityTestHost host, string user, string scope, TimeProvider clock, TimeSpan maxAge, string token)
    {
        _host = host;
        _user = user;
        _scope = scope;
        _clock = clock;
        _maxAge = maxAge;
        _token = token;
        _signedInAt = clock.GetUtcNow();
        SignIns = 1;
    }

    /// <summary>How many times this fixture signed in (the first sign-in included); for the test of the refresh itself.</summary>
    internal int SignIns { get; private set; }

    /// <summary>Signs <paramref name="user"/> in on the web app with <paramref name="scope"/>.</summary>
    public static Task<FixtureToken> SignInAsync(IdentityTestHost host, string user, string scope) =>
        SignInAsync(host, user, scope, TimeProvider.System, MaxAge);

    /// <summary>The seam of <see cref="FixtureTokenTests"/>: a clock it moves and the age at which it signs in again.</summary>
    internal static async Task<FixtureToken> SignInAsync(IdentityTestHost host, string user, string scope, TimeProvider clock, TimeSpan maxAge) =>
        new(host, user, scope, clock, maxAge, (await host.SignInWebAsync(user, scope)).RequireAccessToken());

    /// <summary>The access token, signed in again first when it is older than the max age.</summary>
    public string Value
    {
        get
        {
            lock (_gate)
            {
                // Wall clock, not a Stopwatch: the server checks expiry on the wall clock, which also runs while the machine sleeps.
                if (_clock.GetUtcNow() - _signedInAt > _maxAge)
                {
                    // Off the caller's context: a property cannot await.
                    _token = Task.Run(async () => (await _host.SignInWebAsync(_user, _scope)).RequireAccessToken()).GetAwaiter().GetResult();
                    _signedInAt = _clock.GetUtcNow();
                    SignIns++;
                }

                return _token;
            }
        }
    }
}
