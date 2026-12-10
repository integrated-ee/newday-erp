using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Contracts;
using NewDay.Host.Identity;
using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Host.Tests.Identity;

/// <summary>
/// A host with the token service on a TestServer, its own PostgreSQL database, and Entra ID configured against
/// <see cref="FakeEntra"/> through the named backchannel client <see cref="NewDayIdentity.EntraHttpClientName"/>.
/// One per test. The identity module comes with the host (<see cref="NewDayHost.CreateBuilder"/>).
/// </summary>
internal sealed class EntraHost : IAsyncDisposable
{
    private EntraHost(WebApplication app, string database)
    {
        App = app;
        Database = database;
        Client = app.GetTestClient();
    }

    public WebApplication App { get; }

    /// <summary>The database's connection string (to restart on it).</summary>
    public string Database { get; }

    /// <summary>Client of the TestServer: http://localhost/, follows no redirects, keeps no cookies.</summary>
    public HttpClient Client { get; }

    public IKernel Kernel => App.Services.GetRequiredService<IKernel>();

    public static TenantId DevTenantId { get; } = new(DevTenant.TenantId);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>The configuration that switches Entra on against the fake.</summary>
    public static string[] EntraArgs(FakeEntra fake, bool withSecret = true)
    {
        ArgumentNullException.ThrowIfNull(fake);
        string[] args =
        [
            $"--Identity:Entra:ClientId={FakeEntra.ClientId}",
            $"--Identity:Entra:Authority={FakeEntra.Authority}",
            $"--Identity:Entra:AllowedTenants:0={FakeEntra.ContosoTenant:D}",
            $"--Identity:Entra:AllowedTenants:1={FakeEntra.FabrikamTenant:D}",
        ];
        if (fake.ClientCertificate is { } certificate)
        {
            var pkcs12 = Convert.ToBase64String(certificate.Export(System.Security.Cryptography.X509Certificates.X509ContentType.Pkcs12));
            args = [.. args, $"--Secrets:{NewDayIdentity.EntraClientCertificateSecretName}={pkcs12}"];
        }
        else if (withSecret)
        {
            args = [.. args, $"--Secrets:{NewDayIdentity.EntraClientSecretName}={FakeEntra.ClientSecret}"];
        }

        return args;
    }

    /// <summary>Starts the host in Testing (dev sign-in and the dev seed on) with Entra against <paramref name="fake"/>.</summary>
    /// <param name="postgres">The class's PostgreSQL container.</param>
    /// <param name="fake">The upstream; null starts without Entra.</param>
    /// <param name="database">An existing database; null creates one.</param>
    /// <param name="extraArgs">More configuration.</param>
    /// <param name="environment">The environment name.</param>
    public static async Task<EntraHost> StartAsync(Postgres postgres, FakeEntra? fake, string? database = null, IEnumerable<string>? extraArgs = null, string environment = "Testing")
    {
        ArgumentNullException.ThrowIfNull(postgres);
        database ??= await postgres.CreateDatabaseAsync();
        string[] args = [$"--environment={environment}", $"--ConnectionStrings:{NewDayHost.DatabaseName}={database}", .. extraArgs ?? []];
        if (fake is not null)
        {
            args = [.. args, .. EntraArgs(fake)];
        }

        var builder = NewDayHost.CreateBuilder(args, [new FinanceModule()]);
        builder.WebHost.UseTestServer();
        if (fake is not null)
        {
            builder.Services.AddHttpClient(NewDayIdentity.EntraHttpClientName).ConfigurePrimaryHttpMessageHandler(fake.CreateHandler);
        }

        var app = builder.Build();
        app.MapNewDay();
        await app.StartAsync(Ct);
        return new EntraHost(app, database);
    }

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        await App.DisposeAsync();
    }

    /// <summary>Runs commands on the kernel as test setup: the system actor in the dev tenant, tenant-level; each must commit.</summary>
    public async Task GivenAsync(params Command[] commands)
    {
        var context = new CommandContext(DevTenantId, new CompanyId(Guid.Empty), new Actor("test-setup", ActorKind.System));
        foreach (var command in commands)
        {
            var result = await Kernel.ExecuteAsync(context, command, Ct);
            Assert.True(result.Committed && result.Succeeded, $"Test setup {command.GetType().Name} must commit; got {KernelJson.Canonical(result.Errors)}");
        }
    }

    /// <summary>An invitation into the dev tenant, as an admin would send it.</summary>
    public static InvitePerson Invite(string email, IReadOnlyList<RoleGrant> roles, Guid? invitationId = null, DateOnly? expiresOn = null, string? linkKeyHash = null, string? displayName = null) =>
        new(Guid.NewGuid(), invitationId ?? Guid.NewGuid(), email, expiresOn ?? Today.AddDays(7), roles, displayName, linkKeyHash);

    /// <summary>Today (UTC), as the token service's clock sees it.</summary>
    public static DateOnly Today => DateOnly.FromDateTime(DateTime.UtcNow);

    /// <summary>Signs in on the web app with Entra and redeems the code; fails unless a code comes back.</summary>
    public async Task<TokenResult> SignInWebWithEntraAsync(FakeEntra fake, EntraUser user, string scope, TestBrowser? browser = null)
    {
        var request = IdentityTestHost.WebRequest(scope);
        var outcome = await EntraFlow.AuthorizeAsync(browser ?? new TestBrowser(Client), fake, request, user);
        var code = outcome.Code ?? throw new InvalidOperationException($"The web app must get an authorization code after Entra sign-in; got {outcome}");
        var token = await OAuthFlow.RedeemCodeAsync(Client, request, code);
        _ = token.RequireAccessToken();
        return token;
    }

    /// <summary>GET /api/identity/me; fails unless 200.</summary>
    public async Task<IdentityMe> MeAsync(string accessToken)
    {
        using var response = await GetAsync(IdentityPaths.Me, accessToken);
        var body = await response.Content.ReadAsStringAsync(Ct);
        IdentityTestHost.ExpectStatus(response.StatusCode, HttpStatusCode.OK, $"{IdentityPaths.Me} must answer 200; got {response.StatusCode}: {body}");
        return JsonSerializer.Deserialize<IdentityMe>(body, IdentityTestHost.Json) ?? throw new InvalidOperationException("Empty /me body.");
    }

    /// <summary>GET with an optional bearer token and company header.</summary>
    public async Task<HttpResponseMessage> GetAsync(string path, string? accessToken, string? company = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        if (accessToken is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        }

        if (company is not null)
        {
            request.Headers.TryAddWithoutValidation(IdentityPaths.CompanyHeader, company);
        }

        return await Client.SendAsync(request, Ct);
    }

    /// <summary>POSTs a command over REST (<c>POST /commands/{name}</c>, or <c>/simulate</c>) and returns the response.</summary>
    public async Task<HttpResponseMessage> PostCommandAsync(string accessToken, string contractName, JsonObject body, string? company = null, bool simulate = false)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/commands/" + contractName + (simulate ? "/simulate" : ""))
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        if (company is not null)
        {
            request.Headers.TryAddWithoutValidation(IdentityPaths.CompanyHeader, company);
        }

        return await Client.SendAsync(request, Ct);
    }

    /// <summary>
    /// POSTs a command over REST and fails unless it commits. A body without <c>provenance</c> gets the shared test reason
    /// (#368: agents and marked commands need one).
    /// </summary>
    public async Task<CommandResult> ExecuteOverRestAsync(string accessToken, string contractName, JsonObject body)
    {
        if (!body.ContainsKey("provenance"))
        {
            ReadSurface.Because(body);
        }

        using var response = await PostCommandAsync(accessToken, contractName, body);
        var text = await response.Content.ReadAsStringAsync(Ct);
        IdentityTestHost.ExpectStatus(response.StatusCode, HttpStatusCode.OK, $"POST /commands/{contractName} must execute (200); got {response.StatusCode}: {text}");
        var result = JsonSerializer.Deserialize<CommandResult>(text, ContractJson.Options) ?? throw new InvalidOperationException("JSON null body.");
        Assert.True(result.Committed && result.Succeeded, $"{contractName} must commit; got {text}");
        return result;
    }

    /// <summary>The single typed error of a REST refusal (<c>{ errors: [...] }</c> or a bare TypedError); fails unless the status is <paramref name="expected"/>.</summary>
    public static async Task<TypedError> ErrorAsync(HttpResponseMessage response, HttpStatusCode expected)
    {
        ArgumentNullException.ThrowIfNull(response);
        var body = await response.Content.ReadAsStringAsync(Ct);
        IdentityTestHost.ExpectStatus(response.StatusCode, expected, $"Expected {(int)expected} {expected}; got {(int)response.StatusCode} {response.StatusCode}: {body}");
        var node = JsonNode.Parse(body);
        var error = node?["errors"] is JsonArray errors ? Assert.Single(errors) : node;
        return error.Deserialize<TypedError>(IdentityTestHost.Json) ?? throw new InvalidOperationException($"No typed error in: {body}");
    }

    /// <summary>The identity store, read only.</summary>
    public async Task<T> ReadStoreAsync<T>(Func<IdentityDbContext, Task<T>> read)
    {
        ArgumentNullException.ThrowIfNull(read);
        await using var scope = App.Services.CreateAsyncScope();
        return await read(scope.ServiceProvider.GetRequiredService<IdentityDbContext>());
    }

    /// <summary>The persons with this identity.</summary>
    public Task<List<PersonRecord>> PersonsAsync(string issuer, string subject) =>
        ReadStoreAsync(db => db.Persons.AsNoTracking().Where(p => p.Issuer == issuer && p.Subject == subject).ToListAsync(Ct));

    /// <summary>A record's committed state in the dev tenant, or null.</summary>
    public async Task<T?> StateAsync<T>(StreamId record)
        where T : class
    {
        var store = Assert.IsAssignableFrom<IStateStore>(Kernel);
        return (await store.GetStateAsync(DevTenantId, record, Ct))?.State as T;
    }

    /// <summary>Every version of a record in the dev tenant.</summary>
    public async Task<IReadOnlyList<StoredRecordVersion>> VersionsAsync(StreamId record) =>
        await Assert.IsAssignableFrom<IKernelHistory>(Kernel).ReadRecordVersionsAsync(DevTenantId, record, Ct);

    /// <summary>The audit records of these commands in the dev tenant.</summary>
    public async Task<IReadOnlyList<AuditRecord>> AuditAsync(params Guid[] commandIds) =>
        await Assert.IsAssignableFrom<IKernelHistory>(Kernel).FindAuditAsync(DevTenantId, commandIds, Ct);
}

/// <summary>Where a walk through the token service and the fake Entra ended.</summary>
/// <param name="Status">Status of the last response.</param>
/// <param name="Location">Where the last response redirected to, off this server (e.g. the client's redirect URI); null for a page.</param>
/// <param name="Body">Body of the last response.</param>
/// <param name="EntraVisits">How many times the browser went to Entra.</param>
internal sealed record EntraWalk(HttpStatusCode Status, Uri? Location, string Body, int EntraVisits)
{
    public override string ToString() =>
        $"status {Status}, location {Location}, Entra visits {EntraVisits}, body {(Body.Length > 600 ? string.Concat(Body.AsSpan(0, 600), "...") : Body)}";
}

/// <summary>
/// The browser's side of signing in with Entra: follows this server's redirects, clicks "Sign in with
/// Microsoft" where a page offers it, lets the fake sign the user in when sent to Entra, and sends the
/// callback back (GET or form post). It stops at a page, or at a redirect that leaves this server.
/// </summary>
internal static partial class EntraFlow
{
    public const string MicrosoftButton = "Sign in with Microsoft";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Runs an authorization request and signs in with Entra as <paramref name="user"/>.</summary>
    public static async Task<AuthorizationOutcome> AuthorizeAsync(TestBrowser browser, FakeEntra fake, AuthorizeRequest request, EntraUser user)
    {
        ArgumentNullException.ThrowIfNull(request);
        var walk = await WalkAsync(browser, fake, request.Url(), user);
        if (walk.Location is { } location
            && string.Equals(location.GetLeftPart(UriPartial.Path), request.RedirectUri.GetLeftPart(UriPartial.Path), StringComparison.OrdinalIgnoreCase))
        {
            var query = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(location.Query);
            string? Param(string name) => query.TryGetValue(name, out var v) ? v.ToString() : null;
            return new AuthorizationOutcome(walk.Status, location, Param("code"), Param("state"), Param("error"), walk.Body);
        }

        return new AuthorizationOutcome(walk.Status, walk.Location, null, null, null, walk.Body);
    }

    /// <summary>Opens <paramref name="url"/> on this server and walks on until a page or a redirect off this server.</summary>
    public static async Task<EntraWalk> WalkAsync(TestBrowser browser, FakeEntra fake, string url, EntraUser user)
    {
        ArgumentNullException.ThrowIfNull(browser);
        ArgumentNullException.ThrowIfNull(fake);
        var response = await browser.GetAsync(url);
        var visits = 0;
        var clicked = false;
        for (var step = 0; step < 25; step++)
        {
            var current = response;
            try
            {
                var location = OAuthFlow.LocationOf(current);
                if (location is not null)
                {
                    if (location.Host == FakeEntra.Host)
                    {
                        Assert.True(++visits <= 2, "The browser must not be sent to Entra again and again.");
                        var callback = fake.Authorize(location, user);
                        response = callback.FormPost
                            ? await browser.PostFormAsync(callback.RedirectUri.PathAndQuery, callback.Fields)
                            : await browser.GetAsync(callback.Url);
                        continue;
                    }

                    if (IsThisServer(location))
                    {
                        response = await browser.GetAsync(location.PathAndQuery);
                        continue;
                    }

                    return new EntraWalk(current.StatusCode, location, await current.Content.ReadAsStringAsync(Ct), visits);
                }

                var html = await current.Content.ReadAsStringAsync(Ct);
                if (current.StatusCode == HttpStatusCode.OK && !clicked && MicrosoftSignIn(html) is { } start)
                {
                    clicked = true;
                    response = start.Fields is null
                        ? await browser.GetAsync(start.Url)
                        : await browser.PostFormAsync(start.Url, start.Fields);
                    continue;
                }

                return new EntraWalk(current.StatusCode, null, html, visits);
            }
            finally
            {
                current.Dispose();
            }
        }

        throw new InvalidOperationException("The sign-in did not end within 25 steps.");
    }

    /// <summary>
    /// Opens <paramref name="url"/> and walks (following this server's redirects, clicking "Sign in with Microsoft"
    /// once) until the browser is sent to Entra; returns that authorization URL. Fails if it never gets there.
    /// </summary>
    public static async Task<Uri> ReachEntraAsync(TestBrowser browser, string url)
    {
        ArgumentNullException.ThrowIfNull(browser);
        var next = url;
        var clicked = false;
        for (var step = 0; step < 15; step++)
        {
            using var response = await browser.GetAsync(next);
            var location = OAuthFlow.LocationOf(response);
            if (location is not null && location.Host == FakeEntra.Host)
            {
                return location;
            }

            if (location is not null && IsThisServer(location))
            {
                next = location.PathAndQuery;
                continue;
            }

            var html = await response.Content.ReadAsStringAsync(Ct);
            if (response.StatusCode == HttpStatusCode.OK && !clicked && MicrosoftSignIn(html) is { } start)
            {
                clicked = true;
                if (start.Fields is null)
                {
                    next = start.Url;
                    continue;
                }

                using var posted = await browser.PostFormAsync(start.Url, start.Fields);
                var postedLocation = OAuthFlow.LocationOf(posted);
                if (postedLocation is not null && postedLocation.Host == FakeEntra.Host)
                {
                    return postedLocation;
                }

                Assert.Fail($"'Sign in with Microsoft' must send the browser to Entra; got {posted.StatusCode} to {postedLocation}");
            }

            Assert.Fail($"The browser must reach Entra; stopped at {response.StatusCode} {location}: {html[..Math.Min(html.Length, 400)]}");
        }

        throw new InvalidOperationException("Entra was not reached within 15 steps.");
    }

    /// <summary>Sends Entra's answer back to this server in <paramref name="browser"/> and follows this server's redirects.</summary>
    public static async Task<EntraWalk> DeliverAsync(TestBrowser browser, EntraCallback callback)
    {
        ArgumentNullException.ThrowIfNull(browser);
        ArgumentNullException.ThrowIfNull(callback);
        var response = callback.FormPost
            ? await browser.PostFormAsync(callback.RedirectUri.PathAndQuery, callback.Fields)
            : await browser.GetAsync(callback.Url);
        for (var step = 0; step < 15; step++)
        {
            using var current = response;
            var location = OAuthFlow.LocationOf(current);
            if (location is not null && IsThisServer(location))
            {
                response = await browser.GetAsync(location.PathAndQuery);
                continue;
            }

            return new EntraWalk(current.StatusCode, location, await current.Content.ReadAsStringAsync(Ct), 0);
        }

        throw new InvalidOperationException("The callback did not settle within 15 steps.");
    }

    /// <summary>The authorization code in a walk that ended at the web app's redirect URI; null otherwise.</summary>
    public static string? CodeOf(EntraWalk walk)
    {
        ArgumentNullException.ThrowIfNull(walk);
        if (walk.Location is not { } location
            || !string.Equals(location.GetLeftPart(UriPartial.Path), DevTenant.WebRedirectUri.GetLeftPart(UriPartial.Path), StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var query = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(location.Query);
        return query.TryGetValue("code", out var code) ? code.ToString() : null;
    }

    /// <summary>The "Sign in with Microsoft" link (GET) or button (form post) of a page; null when it has none.</summary>
    public static (string Url, IReadOnlyList<KeyValuePair<string, string>>? Fields)? MicrosoftSignIn(string html)
    {
        ArgumentNullException.ThrowIfNull(html);
        if (MicrosoftLink().Match(html) is { Success: true } link)
        {
            return (System.Net.WebUtility.HtmlDecode(link.Groups["href"].Value), null);
        }

        foreach (Match form in FormBlock().Matches(html))
        {
            if (form.Value.Contains(MicrosoftButton, StringComparison.Ordinal))
            {
                var action = Html.FormAction(form.Value) ?? "";
                return (System.Net.WebUtility.HtmlDecode(action), Html.HiddenInputs(form.Value));
            }
        }

        return null;
    }

    /// <summary>Whether the page offers "Sign in with Microsoft".</summary>
    public static bool OffersMicrosoft(string html) => MicrosoftSignIn(html) is not null;

    /// <summary>The cookies a response sets, by name.</summary>
    public static IReadOnlyList<string> SetCookieNames(HttpResponseMessage response) =>
        response.Headers.TryGetValues("Set-Cookie", out var values) ? [.. values.Select(v => v.Split('=', 2)[0].Trim())] : [];

    private static bool IsThisServer(Uri location) =>
        string.Equals(location.Host, "localhost", StringComparison.OrdinalIgnoreCase) && location.IsDefaultPort;

    [GeneratedRegex(@"<a\b[^>]*\bhref\s*=\s*""(?<href>[^""]*)""[^>]*>\s*Sign in with Microsoft\s*</a>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex MicrosoftLink();

    [GeneratedRegex(@"<form\b.*?</form>", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant)]
    private static partial Regex FormBlock();
}
