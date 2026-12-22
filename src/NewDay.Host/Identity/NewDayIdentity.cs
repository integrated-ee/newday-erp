using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Net.Http.Headers;
using NewDay.Contracts;
using NewDay.Kernel;
using Npgsql;
using OpenIddict.Validation.AspNetCore;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace NewDay.Host.Identity;

/// <summary>Settings of the token service, bound from the <c>Identity</c> configuration section.</summary>
public sealed class NewDayIdentityOptions
{
    /// <summary>
    /// The token issuer. Hosted environments set <c>https://auth.newdayerp.com/</c>, which must never
    /// change once tokens are issued. Locally unset: the issuer is the server's own base address.
    /// </summary>
    public Uri? Issuer { get; set; }

    /// <summary>Password-less dev sign-in page for seeded dev users. Default: on in Development and Testing only; refused in Production.</summary>
    public bool? DevSignIn { get; set; }

    /// <summary>
    /// Sign-in page for the seeded dev users with a per-user password from the secret store
    /// (<see cref="DevTenant.PasswordSecretName"/>); a user without a configured password cannot sign in.
    /// Off by default; allowed only in Development, Testing and Staging, and never together with <see cref="DevSignIn"/>. Used by the dev
    /// environment in Azure, which runs as Staging.
    /// </summary>
    public bool DevPasswordSignIn { get; set; }

    /// <summary>Seed the dev tenant, users and clients at startup. Default: on in Development and Testing, or when <see cref="DevPasswordSignIn"/> is on; allowed only in Development, Testing and Staging.</summary>
    public bool? SeedDevTenant { get; set; }

    /// <summary>Extra redirect URIs for the web app client.</summary>
    public IList<string> WebRedirectUris { get; } = [];

    /// <summary>Extra redirect URIs for the MCP client.</summary>
    public IList<string> McpRedirectUris { get; } = [];

    /// <summary>Resource indicators (RFC 8707) accepted besides the server's own origin.</summary>
    public IList<string> Resources { get; } = [];

    /// <summary>Entra ID as the upstream identity provider (<c>Identity:Entra</c>); off while <see cref="EntraOptions.ClientId"/> is unset.</summary>
    public EntraOptions Entra { get; } = new();
}

/// <summary>
/// Entra ID as the token service's upstream provider: a multi-tenant app registration. People sign in at
/// Entra, and the token service then issues its own tokens. The client secret or certificate is a secret
/// (<see cref="NewDayIdentity.EntraClientSecretName"/>, <see cref="NewDayIdentity.EntraClientCertificateSecretName"/>):
/// Key Vault on Azure, user secrets locally. Backchannel calls use the named HTTP client
/// <see cref="NewDayIdentity.EntraHttpClientName"/>.
/// </summary>
public sealed class EntraOptions
{
    /// <summary>The default authority: every work or school account (multi-tenant, "organizations").</summary>
    public static readonly Uri DefaultAuthority = new("https://login.microsoftonline.com/organizations/v2.0");

    /// <summary>The app registration's client (application) id. Entra sign-in is on when set.</summary>
    public string? ClientId { get; set; }

    /// <summary>The authority whose discovery document the token service reads; default <see cref="DefaultAuthority"/>.</summary>
    public Uri? Authority { get; set; }

    /// <summary>
    /// The Entra tenant (directory) ids whose users may sign in at all (<c>Identity:Entra:AllowedTenants</c>). Required
    /// while Entra is on; no wildcard. A user from any other directory is refused with <c>identity.unknown-tenant</c>
    /// before any invitation is looked at. With <see cref="Fake"/> on and the list empty, the fake's directories.
    /// </summary>
    public IList<Guid> AllowedTenants { get; } = [];

    /// <summary>The local fake Entra ID (<c>Identity:Entra:Fake</c>), for laptops and tests; Development and Testing only.</summary>
    public FakeEntraOptions Fake { get; } = new();
}

/// <summary>
/// A local stand-in for Entra ID served by the host itself under <see cref="IdentityPaths.FakeEntra"/>: per-directory
/// discovery (issuer <c>{origin}/_fake-entra/{tid}/v2.0</c>), signing keys, an authorization page that lists the
/// configured users, and a token endpoint issuing ID tokens with Entra's claims (<c>iss</c>, <c>tid</c>, <c>oid</c>,
/// <c>email</c>, <c>xms_edov</c>, <c>amr</c>, <c>nonce</c>). When on and <see cref="EntraOptions.ClientId"/> is unset,
/// the host points Entra at it with a per-start client secret, and its backchannel is served in-process.
/// Allowed only in Development and Testing; anywhere else the host refuses to start.
/// </summary>
public sealed class FakeEntraOptions
{
    /// <summary>Serve the fake and sign in through it.</summary>
    public bool Enabled { get; set; }

    /// <summary>The fake's directories and their users.</summary>
    public IList<FakeEntraTenant> Tenants { get; } = [];
}

/// <summary>A directory (Entra tenant) of the local fake.</summary>
public sealed class FakeEntraTenant
{
    /// <summary>The directory id: the <c>tid</c> claim and part of the issuer.</summary>
    public Guid Id { get; set; }

    /// <summary>A display name for the fake's pages.</summary>
    public string Name { get; set; } = "";

    /// <summary>The directory's users.</summary>
    public IList<FakeEntraUser> Users { get; } = [];
}

/// <summary>A user of the local fake: what the fake's ID token says about them.</summary>
public sealed class FakeEntraUser
{
    /// <summary>The immutable object id: the <c>oid</c> claim.</summary>
    public Guid ObjectId { get; set; }

    /// <summary>The <c>email</c> claim; null for none.</summary>
    public string? Email { get; set; }

    /// <summary>The <c>name</c> claim.</summary>
    public string Name { get; set; } = "";

    /// <summary>Whether the token says the email is verified (<c>xms_edov</c> = true). Default true.</summary>
    public bool EmailVerified { get; set; } = true;

    /// <summary>The <c>amr</c> claim; empty leaves it out.</summary>
    public IList<string> Amr { get; } = [];

    /// <summary>A disabled account: the fake refuses it as Entra does (<c>error=access_denied</c>, AADSTS50057).</summary>
    public bool Disabled { get; set; }
}

/// <summary>The resolved identity settings of this process.</summary>
internal sealed record IdentityRuntime(
    Uri? Issuer,
    bool HasDatabase,
    bool DevSignIn,
    bool DevPasswordSignIn,
    bool SeedDevTenant,
    IReadOnlyList<string> WebRedirectUris,
    IReadOnlyList<string> McpRedirectUris,
    IReadOnlyList<string> Resources,
    bool CreateSchema = true,
    EntraRuntime? Entra = null)
{
    /// <summary>Whether the sign-in page has any way in.</summary>
    public bool CanSignIn => DevSignIn || DevPasswordSignIn || Entra is not null;
}

/// <summary>Registers and maps the token service (OpenIddict) and API authentication.</summary>
public static class NewDayIdentity
{
    /// <summary>The audience every New Day access token carries; the API accepts only tokens for it.</summary>
    public const string ApiAudience = "newday-api";

    /// <summary>The cookie scheme of the token service's own sign-in session (never accepted by the API).</summary>
    public const string SignInScheme = "NewDay.SignIn";

    /// <summary>The authorization policy of API endpoints: a valid bearer access token.</summary>
    public const string ApiPolicy = "newday-api";

    /// <summary>The CORS policy that lets the web app's origins reach the token service from the browser.</summary>
    internal const string WebCorsPolicy = "newday-web";

    /// <summary>
    /// The web app's redirect URIs: the local ones (Vite and the AppHost) only in Development and Testing or where the dev
    /// tenant is seeded, so in production a process on a laptop cannot receive a person's code (security review of
    /// PR #261, M1); then <c>Identity:WebRedirectUris</c>, each https, or http on a loopback host in Development and
    /// Testing only: the link endpoint trusts the web app's client id, so elsewhere a local process must not be able to
    /// run the code flow as the web app (spec <c>docs/specs/platform-hooks-invites.md</c> Q33, open question 28).
    /// </summary>
    /// <param name="options">The identity options.</param>
    /// <param name="local">Whether the local default URIs are registered (Development, Testing, or the dev tenant seeded).</param>
    /// <param name="loopbackAllowed">Whether a configured http loopback URI is allowed (Development and Testing).</param>
    /// <exception cref="InvalidOperationException">A configured URI is not absolute, is http on a host that is not loopback, or is http loopback outside Development and Testing.</exception>
    internal static string[] WebRedirectUrisOf(NewDayIdentityOptions options, bool local, bool loopbackAllowed)
    {
        foreach (var configured in options.WebRedirectUris)
        {
            if (!Uri.TryCreate(configured, UriKind.Absolute, out var uri)
                || !(uri.Scheme == Uri.UriSchemeHttps || (uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback)))
            {
                throw new InvalidOperationException(
                    $"Identity:WebRedirectUris has '{configured}': a web redirect URI must be absolute and https (http only on a loopback host).");
            }

            if (uri.Scheme == Uri.UriSchemeHttp && !loopbackAllowed)
            {
                throw new InvalidOperationException(
                    $"Identity:WebRedirectUris has '{configured}': an http loopback redirect URI is allowed only in Development; "
                    + "elsewhere a local process could sign in as the web app. Use an https URI.");
            }
        }

        string[] defaults = local ? [DevTenant.WebRedirectUri.ToString(), "http://localhost:5173/signin-callback"] : [];
        return [.. defaults.Concat(options.WebRedirectUris).Distinct(StringComparer.Ordinal)];
    }

    /// <summary>The origins (scheme, host, port) of absolute http(s) redirect URIs, distinct.</summary>
    internal static string[] WebOrigins(IEnumerable<string> redirectUris) =>
        redirectUris
            .Select(u => Uri.TryCreate(u, UriKind.Absolute, out var uri) && (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) ? uri.GetLeftPart(UriPartial.Authority) : null)
            .OfType<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

    /// <summary>
    /// Secret name (<c>Secrets:identity-signing-certificate</c>) of the token signing certificate: a base64
    /// PKCS#12 without a password, as Key Vault stores a certificate's secret. Required outside Development and
    /// Testing; there, when unset, keys are generated at startup.
    /// </summary>
    public const string SigningCertificateSecretName = "identity-signing-certificate";

    /// <summary>Secret name of the token encryption certificate; same format and rules as <see cref="SigningCertificateSecretName"/>.</summary>
    public const string EncryptionCertificateSecretName = "identity-encryption-certificate";

    /// <summary>The authentication scheme of the Entra ID upstream sign-in.</summary>
    public const string EntraScheme = "Entra";

    /// <summary>
    /// Name of the HTTP client (<c>IHttpClientFactory</c>) every backchannel call to Entra goes through:
    /// discovery, signing keys and the token endpoint. Tests replace its primary handler with an in-process
    /// fake OpenID Connect provider; nothing else may reach Entra.
    /// </summary>
    public const string EntraHttpClientName = "newday-entra";

    /// <summary>Secret name (<c>Secrets:identity-entra-client-secret</c>) of the Entra app's client secret.</summary>
    public const string EntraClientSecretName = "identity-entra-client-secret";

    /// <summary>
    /// Secret name of the Entra app's client certificate: base64 PKCS#12 without a password, with the private key,
    /// as Key Vault stores a certificate's secret. Preferred over <see cref="EntraClientSecretName"/>; the token
    /// service then authenticates with a <c>private_key_jwt</c> client assertion.
    /// </summary>
    public const string EntraClientCertificateSecretName = "identity-entra-client-certificate";

    /// <summary>
    /// Whether this process seeds the dev tenant (<c>Identity:SeedDevTenant</c>, defaulting to on in Development and
    /// Testing or when <c>Identity:DevPasswordSignIn</c> is on). (The demo company seed has its own rule: DemoCompanySeed.Enabled.)
    /// </summary>
    /// <param name="configuration">The configuration.</param>
    /// <param name="environment">The host environment.</param>
    public static bool SeedsDevTenant(IConfiguration configuration, IHostEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(environment);
        return configuration.GetValue<bool?>("Identity:SeedDevTenant")
            ?? (IsDevelopment(environment) || configuration.GetValue<bool>("Identity:DevPasswordSignIn"));
    }

    /// <summary>Development and Testing: the environments with password-less dev sign-in and generated keys.</summary>
    private static bool IsDevelopment(IHostEnvironment environment) =>
        environment.IsDevelopment() || environment.IsEnvironment("Testing");

    /// <summary>
    /// Adds the token service, its PostgreSQL store, bearer-token validation, <see cref="ICommandAccess"/>,
    /// and the caller and access policy of the generated REST and MCP surfaces. Identity needs its store:
    /// without a database nothing is added, and the contract surfaces keep their development stand-ins
    /// (which answer only in Development and Testing and refuse everything elsewhere).
    /// </summary>
    /// <param name="builder">The host builder.</param>
    /// <exception cref="InvalidOperationException">
    /// Dev sign-in is switched on outside Development and Testing; dev password sign-in or dev seeding is switched on
    /// outside Development, Testing and Staging; both dev sign-ins are on; or an environment other than Development and Testing with an identity store
    /// has no valid signing and encryption certificates.
    /// </exception>
    public static WebApplicationBuilder AddNewDayIdentity(this WebApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var environment = builder.Environment;
        var isDevelopment = IsDevelopment(environment);
        var options = new NewDayIdentityOptions();
        builder.Configuration.GetSection("Identity").Bind(options);

        if (options.DevPasswordSignIn && options.DevSignIn == true)
        {
            throw new InvalidOperationException("Identity:DevSignIn (no password) and Identity:DevPasswordSignIn cannot both be on.");
        }

        var devSignIn = options.DevSignIn ?? (isDevelopment && !options.DevPasswordSignIn);
        if (devSignIn && !isDevelopment)
        {
            throw new InvalidOperationException("Identity:DevSignIn signs anyone in without a password and is allowed only in Development and Testing.");
        }

        // An allow-list, not a deny-list: a new environment name (a real sandbox, production under another name)
        // never gets dev users by one configuration flag.
        if ((options.DevPasswordSignIn || options.SeedDevTenant == true) && !isDevelopment && !environment.IsStaging())
        {
            throw new InvalidOperationException(
                $"Dev users (Identity:DevPasswordSignIn, Identity:SeedDevTenant) are allowed only in Development, Testing and Staging, not in '{environment.EnvironmentName}'.");
        }

        // The local fake Entra ID signs anyone in as any configured user: never outside a laptop or a test.
        if (options.Entra.Fake.Enabled && !isDevelopment)
        {
            throw new InvalidOperationException(
                $"Identity:Entra:Fake (the local fake Entra ID) is allowed only in Development and Testing, not in '{environment.EnvironmentName}'.");
        }

        var hasDatabase = builder.Configuration.GetConnectionString(NewDayHost.DatabaseName) is { Length: > 0 };
        if (!hasDatabase)
        {
            return builder;
        }

        // Outside development the keys come from configuration (Key Vault), so tokens outlive a restart and
        // every replica signs alike. Upstream sign-in (Entra) comes with #46.
        var keys = IdentityKeys.Load(builder.Configuration);
        if (keys is null && !isDevelopment)
        {
            throw new InvalidOperationException(
                $"Environment '{environment.EnvironmentName}' needs the token service's certificates: set the secrets "
                + $"'{SigningCertificateSecretName}' and '{EncryptionCertificateSecretName}' (base64 PKCS#12 with the private key).");
        }

        var catalog = ScopeCatalog.Default;
        builder.Services.AddSingleton(catalog);
        builder.Services.AddSingleton<CommandAccess>();
        builder.Services.AddSingleton<ICommandAccess>(services => services.GetRequiredService<CommandAccess>());
        builder.Services.AddSingleton<ISchedulePrincipals, IdentitySchedulePrincipals>();

        // Identity records are the source of truth (#196); the kernel projects them into these tables as it commits.
        // Every kernel on this database needs the sink: ProjectionModes, which has no host, passes it itself.
        builder.Services.AddSingleton<NewDay.Kernel.Postgres.IRecordCommitSink, IdentityRecordProjection>();

        // Replace the contract surfaces' development stand-ins (registered with TryAdd before this).
        builder.Services.AddSingleton<IdentityCallerContext>();
        builder.Services.AddSingleton<ICallerContext>(services => services.GetRequiredService<IdentityCallerContext>());
        builder.Services.AddSingleton<ICommandAccessPolicy, IdentityCommandAccessPolicy>();
        builder.Services.AddSingleton<IReadAccessPolicy, IdentityReadAccessPolicy>();
        builder.Services.AddSingleton<ICompanyAccess, IdentityCompanyAccess>();
        builder.Services.AddScoped<IdentityDirectory>();
        builder.Services.AddScoped<IPrincipalDirectory, IdentityPrincipalDirectory>();
        builder.Services.AddDbContext<IdentityDbContext>((services, db) =>
        {
            if (services.GetService<NpgsqlDataSource>() is { } dataSource)
            {
                db.UseNpgsql(dataSource);
            }
        });
        builder.Services.AddHostedService<IdentityStartup>();

        // One tenant per kernel database outside Development and Testing (#449, spec tenancy): checked at startup, on
        // every request (503), by readiness and by the background loops over tenants.
        builder.Services.AddSingleton<TenancyGuard>();
        builder.Services.AddHealthChecks().AddCheck<TenancyHealthCheck>("one-tenant-per-database");
        builder.Services.AddAntiforgery(o => o.Cookie.Name = "__newday_af");

        // The web app runs on its own origin (Vite on 5173) and talks to the token service from the
        // browser: discovery (GET) and the code and refresh exchanges (POST /connect/token). Allow exactly
        // the origins of its registered redirect URIs; no cookies, so no credentials (ADR 0008 item 11).
        var seedsDevTenant = hasDatabase && (options.SeedDevTenant ?? (isDevelopment || options.DevPasswordSignIn));
        string[] webRedirectUris = WebRedirectUrisOf(options, isDevelopment || seedsDevTenant, loopbackAllowed: isDevelopment);
        var webOrigins = WebOrigins(webRedirectUris);
        builder.Services.AddCors(o => o.AddPolicy(WebCorsPolicy, p => p.WithOrigins(webOrigins).WithMethods(HttpMethods.Get, HttpMethods.Post).AllowAnyHeader()));

        builder.Services.AddOpenIddict()
            .AddCore(o => o.UseEntityFrameworkCore().UseDbContext<IdentityDbContext>())
            .AddServer(o =>
            {
                o.SetAuthorizationEndpointUris(IdentityPaths.Authorize.TrimStart('/'))
                    .SetTokenEndpointUris(IdentityPaths.Token.TrimStart('/'))
                    .SetEndSessionEndpointUris(IdentityPaths.EndSession.TrimStart('/'))
                    .SetRevocationEndpointUris(IdentityPaths.Revocation.TrimStart('/'));
                o.AllowAuthorizationCodeFlow()
                    .AllowClientCredentialsFlow()
                    .AllowRefreshTokenFlow()
                    .RequireProofKeyForCodeExchange();
                o.Configure(server =>
                {
                    // MCP requires S256; "plain" PKCE gives no protection against an intercepted code.
                    server.CodeChallengeMethods.Clear();
                    server.CodeChallengeMethods.Add(CodeChallengeMethods.Sha256);
                });
                o.RegisterScopes([Scopes.OpenId, Scopes.OfflineAccess, Scopes.Profile, .. catalog.Scopes.Select(s => s.Name)]);
                o.SetAccessTokenLifetime(TimeSpan.FromMinutes(10))
                    .SetAuthorizationCodeLifetime(TimeSpan.FromMinutes(2))
                    .SetIdentityTokenLifetime(TimeSpan.FromMinutes(10))
                    .SetRefreshTokenLifetime(TimeSpan.FromDays(30));

                // Resource indicators are checked by the authorization endpoint itself: only this server's
                // own origin or a configured resource (see AuthorizationEndpoints.IsOwnResource).
                o.DisableResourceValidation().IgnoreResourcePermissions();

                if (options.Issuer is { } issuer)
                {
                    o.SetIssuer(issuer);
                }

                if (keys is not null)
                {
                    o.AddSigningCertificate(keys.Signing).AddEncryptionCertificate(keys.Encryption);
                }
                else
                {
                    // Development without configured keys: generated at startup, in memory only; tokens die with the process.
                    o.AddEphemeralEncryptionKey().AddEphemeralSigningKey();
                }

                o.AddEventHandler(AttachGrantedScopes.Descriptor);

                o.UseAspNetCore()
                    .EnableAuthorizationEndpointPassthrough()
                    .EnableTokenEndpointPassthrough()
                    .EnableEndSessionEndpointPassthrough()
                    .DisableTransportSecurityRequirement();
            })
            .AddValidation(o =>
            {
                o.UseLocalServer();
                o.UseAspNetCore();
                o.AddAudiences(ApiAudience);
            });

        var authentication = builder.Services.AddAuthentication(o => o.DefaultScheme = OpenIddictValidationAspNetCoreDefaults.AuthenticationScheme)
            .AddCookie(SignInScheme, o =>
            {
                o.LoginPath = IdentityPaths.SignIn;
                o.Cookie.Name = "__newday_signin";
                o.Cookie.HttpOnly = true;
                o.Cookie.SameSite = Microsoft.AspNetCore.Http.SameSiteMode.Lax;
                o.ExpireTimeSpan = TimeSpan.FromHours(2);
                o.SlidingExpiration = true;
            });

        // Entra ID as the upstream provider (#46), or the local fake in Development and Testing.
        var entra = EntraSignIn.Add(builder, options, authentication, isDevelopment);

        // Request logs would carry query strings, among them invite link keys: only warnings from the hosting layer.
        builder.Logging.AddFilter("Microsoft.AspNetCore.Hosting.Diagnostics", LogLevel.Warning);
        builder.Services.AddSingleton(new IdentityRuntime(
            options.Issuer,
            hasDatabase,
            devSignIn,
            options.DevPasswordSignIn,
            seedsDevTenant,
            webRedirectUris,
            ["http://127.0.0.1/callback", "http://localhost/callback", "https://claude.ai/api/mcp/auth_callback", .. options.McpRedirectUris],
            [.. options.Resources],
            NewDayHost.MigratesOnStartup(builder.Configuration),
            entra));

        builder.Services.AddAuthorizationBuilder()
            .AddPolicy(ApiPolicy, p => p.AddAuthenticationSchemes(OpenIddictValidationAspNetCoreDefaults.AuthenticationScheme).RequireAuthenticatedUser());
        return builder;
    }

    /// <summary>Adds authentication, authorization and antiforgery to the pipeline and maps the token service endpoints.</summary>
    /// <param name="app">The application.</param>
    public static WebApplication UseNewDayIdentity(this WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(app);
        if (app.Services.GetService<IdentityRuntime>() is not { } runtime)
        {
            return app;
        }

        // Production-like environments sign people in only through Entra ID: without it nobody could get in.
        var environment = app.Environment;
        if (runtime.Entra is null && !environment.IsDevelopment() && !environment.IsEnvironment("Testing") && !environment.IsStaging())
        {
            throw new InvalidOperationException(
                $"Environment '{environment.EnvironmentName}' has no way to sign in: configure Entra ID (Identity:Entra:ClientId, Identity:Entra:AllowedTenants and the secret '{EntraClientSecretName}' or '{EntraClientCertificateSecretName}').");
        }

        app.Use(AddResourceMetadataToChallenges);
        app.UseCors(WebCorsPolicy);
        if (runtime.HasDatabase)
        {
            // Before authentication, so the token service (an authentication handler) is refused too (#449).
            app.Use(app.Services.GetRequiredService<TenancyGuard>().RefuseRequestsAsync);
        }

        app.UseAuthentication();
        app.UseAuthorization();
        app.UseAntiforgery();
        IdentityEndpoints.Map(app, runtime);
        if (runtime.Entra is { } entra)
        {
            entra.Fake?.Map(app);
            EntraSignIn.Map(app);
        }
        return app;
    }

    /// <summary>
    /// Requires a valid bearer token on the generated REST and MCP endpoints, so an unauthenticated call
    /// gets HTTP 401 with a <c>WWW-Authenticate</c> challenge that points MCP clients at this token service.
    /// Does nothing when identity is not installed.
    /// </summary>
    /// <param name="group">The contract endpoints.</param>
    /// <param name="app">The application.</param>
    public static RouteGroupBuilder RequireNewDayAuthentication(this RouteGroupBuilder group, WebApplication app)
    {
        ArgumentNullException.ThrowIfNull(group);
        ArgumentNullException.ThrowIfNull(app);
        return app.Services.GetService<IdentityRuntime>() is null ? group : group.RequireAuthorization(ApiPolicy);
    }

    /// <summary>
    /// Adds <c>resource_metadata</c> (RFC 9728) to bearer challenges of the API and MCP, so an MCP client
    /// that gets a 401 can discover this token service.
    /// </summary>
    private static Task AddResourceMetadataToChallenges(HttpContext context, RequestDelegate next)
    {
        context.Response.OnStarting(() =>
        {
            var response = context.Response;
            if (response.StatusCode == StatusCodes.Status401Unauthorized
                && response.Headers.WWWAuthenticate.ToString() is { } challenge
                && challenge.StartsWith(Schemes.Bearer, StringComparison.Ordinal)
                && !challenge.Contains("resource_metadata", StringComparison.Ordinal))
            {
                var segment = context.Request.Path.Value?.Split('/', StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
                var metadata = $"{context.Request.Scheme}://{context.Request.Host}{context.Request.PathBase}{IdentityPaths.ProtectedResourceMetadata}"
                    + (segment is null ? "" : "/" + Uri.EscapeDataString(segment));
                response.Headers[HeaderNames.WWWAuthenticate] = challenge == Schemes.Bearer
                    ? $"{Schemes.Bearer} resource_metadata=\"{metadata}\""
                    : $"{challenge}, resource_metadata=\"{metadata}\"";
            }

            return Task.CompletedTask;
        });
        return next(context);
    }
}
