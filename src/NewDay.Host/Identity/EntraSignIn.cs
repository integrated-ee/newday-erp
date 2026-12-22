using System.Collections.Concurrent;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography.X509Certificates;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using NewDay.Kernel;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace NewDay.Host.Identity;

/// <summary>Entra ID as the token service's upstream provider, as this process runs it.</summary>
/// <param name="ClientId">The app registration's client id (or the local fake's).</param>
/// <param name="Authority">The authority discovery is read from.</param>
/// <param name="AllowedTenants">The Entra directories whose users may sign in at all.</param>
/// <param name="Fake">The local fake Entra ID when the token service signs in through it; otherwise null.</param>
/// <param name="ClientCertificate">The client certificate for <c>private_key_jwt</c>; null when a client secret is used.</param>
internal sealed record EntraRuntime(string ClientId, Uri Authority, IReadOnlySet<Guid> AllowedTenants, FakeEntraServer? Fake, X509Certificate2? ClientCertificate)
{
    /// <summary>
    /// The issuers (directories) whose ID token came without <c>auth_time</c>, each warned about once by this process
    /// (#813): the app registration lacks the optional claim, so nobody who signs in through it has a sign-in time.
    /// </summary>
    public ConcurrentDictionary<string, byte> IssuersWithoutAuthTime { get; } = new(StringComparer.Ordinal);
}

/// <summary>
/// Sign-in with Entra ID (#46, spec section 7): the ASP.NET Core OpenID Connect handler does the protocol (state and
/// nonce bound to the browser by correlation cookies, PKCE S256, the code exchange, signature, audience and lifetime
/// checks); this class adds what is ours. The issuer is checked per directory (<c>iss</c> must be the authority's
/// template with the token's <c>tid</c>); a directory outside <see cref="EntraOptions.AllowedTenants"/> is refused before
/// any invitation is read; the person is found by issuer and <c>oid</c> (never by email); an invited person is accepted
/// through <see cref="AcceptInvitation"/>; and the token service's own session is signed in directly, so no external
/// cookie is ever left behind. Every refusal is a 403 page naming one code, with no session.
/// </summary>
internal static partial class EntraSignIn
{
    private const string ProviderErrorKey = "newday.entra.error";
    private const string LinkTenantItem = "newday.invitation.tenant";
    private const string LinkInvitationItem = "newday.invitation.id";
    private const string LinkKeyItem = "newday.invitation.key";
    private const string TenantParameter = "tenant";
    private const string NonceItem = "newday.entra.nonce";

    /// <summary>Marks a challenge that asks Entra for a fresh sign-in (step-up): <c>prompt=login</c> and <c>max_age=0</c>.</summary>
    internal const string StepUpItem = "newday.entra.step-up";

    /// <summary>
    /// Reads <c>Identity:Entra</c> and registers the Entra handler when Entra (or the local fake) is on; null otherwise.
    /// </summary>
    /// <exception cref="InvalidOperationException">A client id without its secret or certificate, or without <c>AllowedTenants</c>.</exception>
    public static EntraRuntime? Add(WebApplicationBuilder builder, NewDayIdentityOptions options, AuthenticationBuilder authentication, bool isDevelopment)
    {
        var entra = options.Entra;
        EntraRuntime runtime;
        if (!string.IsNullOrWhiteSpace(entra.ClientId))
        {
            var certificateText = builder.Configuration["Secrets:" + NewDayIdentity.EntraClientCertificateSecretName];
            var secret = builder.Configuration["Secrets:" + NewDayIdentity.EntraClientSecretName];
            X509Certificate2? certificate = null;
            if (!string.IsNullOrWhiteSpace(certificateText))
            {
                certificate = IdentityKeys.Certificate(NewDayIdentity.EntraClientCertificateSecretName, certificateText);
            }
            else if (string.IsNullOrWhiteSpace(secret))
            {
                throw new InvalidOperationException(
                    $"Identity:Entra:ClientId is set, but neither the secret '{NewDayIdentity.EntraClientSecretName}' nor the certificate "
                    + $"'{NewDayIdentity.EntraClientCertificateSecretName}' is: the token service could not authenticate to Entra ID.");
            }

            if (entra.AllowedTenants.Count == 0 || entra.AllowedTenants.Contains(Guid.Empty))
            {
                throw new InvalidOperationException(
                    "Identity:Entra:AllowedTenants must list the Entra directory ids whose users may sign in (no wildcard): a multi-tenant app would otherwise accept every directory in the world.");
            }

            var authority = entra.Authority ?? EntraOptions.DefaultAuthority;
            if (authority.Scheme != Uri.UriSchemeHttps && !isDevelopment)
            {
                throw new InvalidOperationException($"Identity:Entra:Authority must be https outside Development and Testing; got '{authority}'.");
            }

            // A directory's own authority has a fixed issuer, so the per-directory issuer check and AllowedTenants would
            // not mean what they say: the multi-tenant authority ("organizations") is the only one supported.
            var segments = authority.AbsolutePath.Trim('/').Split('/');
            if (segments is not [var directory, "v2.0"] || directory is not ("organizations" or "common"))
            {
                throw new InvalidOperationException(
                    $"Identity:Entra:Authority '{authority}' names one directory or no v2.0 endpoint; use the multi-tenant authority ({EntraOptions.DefaultAuthority}, or 'common') and list the directories in Identity:Entra:AllowedTenants.");
            }

            runtime = new EntraRuntime(entra.ClientId.Trim(), authority, entra.AllowedTenants.ToHashSet(), null, certificate);
            Register(builder, authentication, runtime, certificate is null ? secret : null);
            return runtime;
        }

        if (!entra.Fake.Enabled)
        {
            return null;
        }

        // The local fake: a per-start secret and key, reached in-process by the backchannel.
        var origin = options.Issuer ?? new Uri("http://localhost/");
        var fake = new FakeEntraServer(entra.Fake, origin, FakeEntraServer.LocalClientId, TimeProvider.System);
        builder.Services.AddSingleton(fake);
        builder.Services.AddHttpClient(NewDayIdentity.EntraHttpClientName).ConfigurePrimaryHttpMessageHandler(fake.CreateHandler);
        var allowed = entra.AllowedTenants.Count > 0 ? entra.AllowedTenants.ToHashSet() : fake.TenantIds.ToHashSet();
        runtime = new EntraRuntime(fake.ClientId, fake.Authority, allowed, fake, null);
        Register(builder, authentication, runtime, fake.ClientSecret);
        return runtime;
    }

    private static void Register(WebApplicationBuilder builder, AuthenticationBuilder authentication, EntraRuntime runtime, string? secret)
    {
        builder.Services.AddSingleton(runtime);
        builder.Services.AddSingleton<EntraEvents>();
        builder.Services.AddHttpClient(NewDayIdentity.EntraHttpClientName);
        builder.Services.AddOptions<OpenIdConnectOptions>(NewDayIdentity.EntraScheme)
            .Configure<IHttpClientFactory>((o, factory) => o.Backchannel = factory.CreateClient(NewDayIdentity.EntraHttpClientName));
        authentication.AddOpenIdConnect(NewDayIdentity.EntraScheme, "Microsoft", o =>
        {
            o.Authority = runtime.Authority.AbsoluteUri.TrimEnd('/');
            o.RequireHttpsMetadata = runtime.Authority.Scheme == Uri.UriSchemeHttps;
            o.ClientId = runtime.ClientId;
            o.ClientSecret = secret;
            o.ResponseType = OpenIdConnectResponseType.Code;
            o.ResponseMode = OpenIdConnectResponseMode.FormPost;
            o.UsePkce = true;
            o.CallbackPath = IdentityPaths.EntraCallback;
            o.Scope.Clear();
            o.Scope.Add(Scopes.OpenId);
            o.Scope.Add(Scopes.Profile);
            o.Scope.Add(Scopes.Email);

            // A shared computer: the next person always sees which account signs in (we never sign out of Microsoft).
            o.Prompt = "select_account";
            o.MapInboundClaims = false;
            o.SaveTokens = false;
            o.GetClaimsFromUserInfoEndpoint = false;
            o.DisableTelemetry = true;

            // Never used: the token service signs its own session in when the token is validated (no external cookie).
            o.SignInScheme = NewDayIdentity.SignInScheme;
            o.TokenValidationParameters.IssuerValidatorUsingConfiguration = (issuer, token, parameters, configuration) =>
                ValidateIssuer(issuer, token, parameters, configuration?.Issuer);
            o.TokenValidationParameters.IssuerValidator = (issuer, token, parameters) => ValidateIssuer(issuer, token, parameters, null);
            o.EventsType = typeof(EntraEvents);
        });
    }

    /// <summary>Maps "Sign in with Microsoft" and the invite link.</summary>
    public static void Map(WebApplication app)
    {
        app.MapGet(IdentityPaths.ExternalSignIn, (HttpContext http) =>
        {
            var returnUrl = http.Request.Query["returnUrl"].ToString();
            return Results.Challenge(new AuthenticationProperties { RedirectUri = IsLocalUrl(returnUrl) ? returnUrl : "/" }, [NewDayIdentity.EntraScheme]);
        });
        app.MapGet(IdentityPaths.Invitation, async (HttpContext http, IdentityDirectory directory) =>
        {
            var query = http.Request.Query;
            var slug = query[TenantParameter].ToString();
            var key = query["key"].ToString();
            if (slug.Length == 0 || key.Length == 0 || !Guid.TryParse(query["id"].ToString(), out var invitation)
                || await directory.TenantBySlugAsync(slug, http.RequestAborted).ConfigureAwait(false) is null)
            {
                return Page(IdentityPages.Refused(IdentityErrors.InvitationNotFound), StatusCodes.Status404NotFound);
            }

            // Only keys the server makes (#264): a short key a client once chose cannot be redeemed (spec Q22).
            if (!InviteLinkKeys.IsWellFormedKey(key))
            {
                return Page(IdentityPages.Refused(IdentityErrors.InvitationMismatch), StatusCodes.Status403Forbidden);
            }

            // The key travels in the protected state to Entra and back; it reaches the kernel only in the acceptance.
            var properties = new AuthenticationProperties { RedirectUri = "/" };
            properties.Items[LinkTenantItem] = slug;
            properties.Items[LinkInvitationItem] = invitation.ToString("D");
            properties.Items[LinkKeyItem] = key;
            return Results.Challenge(properties, [NewDayIdentity.EntraScheme]);
        });
    }

    /// <summary>
    /// Entra's multi-tenant issuer check (Microsoft's guidance): the token's <c>tid</c> must be a directory id, and its
    /// <c>iss</c> must be the discovered issuer template with that <c>tid</c> in place of <c>{tenantid}</c>.
    /// </summary>
    internal static string ValidateIssuer(string issuer, SecurityToken token, TokenValidationParameters parameters, string? discovered)
    {
        var tid = token switch
        {
            JsonWebToken json => json.TryGetPayloadValue<string>("tid", out var value) ? value : null,
            JwtSecurityToken jwt => jwt.Payload.TryGetValue("tid", out var value) ? value as string : null,
            _ => null,
        };
        if (tid is null || !Guid.TryParse(tid, out var directory) || !string.Equals(directory.ToString("D"), tid, StringComparison.Ordinal))
        {
            throw new SecurityTokenInvalidIssuerException("The ID token's tid is not an Entra directory id.") { InvalidIssuer = issuer };
        }

        var templates = (parameters.ValidIssuers ?? []).Append(parameters.ValidIssuer).Append(discovered).OfType<string>();
        if (templates.Any(t => t.Contains("{tenantid}", StringComparison.Ordinal)
            && string.Equals(t.Replace("{tenantid}", tid, StringComparison.Ordinal), issuer, StringComparison.Ordinal)))
        {
            return issuer;
        }

        throw new SecurityTokenInvalidIssuerException("The ID token's issuer is not the issuer of its own directory (tid).") { InvalidIssuer = issuer };
    }

    /// <summary>
    /// The token is valid: refuse an unknown directory, find or accept the person, sign the token service's session in,
    /// and answer (a redirect back to the authorization request, or the invite link's page). Always handles the response.
    /// </summary>
    private static async Task CompleteAsync(TokenValidatedContext context)
    {
        var http = context.HttpContext;
        var services = http.RequestServices;
        var runtime = services.GetRequiredService<EntraRuntime>();
        var logger = services.GetRequiredService<ILogger<EntraEvents>>();
        var cancellationToken = http.RequestAborted;
        context.HandleResponse();

        var user = context.Principal;
        if (user is null || context.SecurityToken is not { } token || string.IsNullOrEmpty(token.RawSignature))
        {
            // The handler accepts an unsigned ID token from the token endpoint; we do not (spec, open question 14).
            LogRefused(logger, IdentityErrors.SignInFailed, "the ID token is not signed");
            await RefuseAsync(http, IdentityErrors.SignInFailed).ConfigureAwait(false);
            return;
        }

        var expectedNonce = context.Properties?.Items.TryGetValue(NonceItem, out var sent) == true ? sent : null;
        var nonce = Claim(user, "nonce");
        if (expectedNonce is null || nonce is null
            || !System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(System.Text.Encoding.UTF8.GetBytes(nonce), System.Text.Encoding.UTF8.GetBytes(expectedNonce)))
        {
            LogRefused(logger, IdentityErrors.SignInFailed, "the ID token's nonce is not the one this sign-in sent");
            await RefuseAsync(http, IdentityErrors.SignInFailed).ConfigureAwait(false);
            return;
        }

        // Several audiences: the token must have been issued to us (azp), as OpenID Connect Core 3.1.3.7 asks.
        var audiences = user.FindAll("aud").Select(c => c.Value).ToArray();
        if (audiences.Length > 1 && !string.Equals(Claim(user, "azp"), runtime.ClientId, StringComparison.Ordinal))
        {
            LogRefused(logger, IdentityErrors.SignInFailed, "the ID token has several audiences and is not authorized for us (azp)");
            await RefuseAsync(http, IdentityErrors.SignInFailed).ConfigureAwait(false);
            return;
        }

        var issuer = Claim(user, "iss");
        var oid = Claim(user, "oid");
        if (!Guid.TryParse(Claim(user, "tid"), out var directory) || issuer is null || !Guid.TryParse(oid, out _))
        {
            LogRefused(logger, IdentityErrors.SignInFailed, "the ID token has no directory, issuer or object id");
            await RefuseAsync(http, IdentityErrors.SignInFailed).ConfigureAwait(false);
            return;
        }

        // Before anything about invitations: the page is the same whether or not the email is invited (no probing).
        if (!runtime.AllowedTenants.Contains(directory))
        {
            LogRefused(logger, IdentityErrors.UnknownTenant, directory.ToString("D"));
            await RefuseAsync(http, IdentityErrors.UnknownTenant).ConfigureAwait(false);
            return;
        }

        var email = Claim(user, "email") ?? "";
        var verified = IsTrue(Claim(user, "xms_edov")) || IsTrue(Claim(user, "email_verified"));
        var name = Claim(user, "name");
        string[] methods = [.. user.FindAll(NewDayClaims.AuthenticationMethods).Select(c => c.Value).Where(v => v.Length > 0).Distinct(StringComparer.Ordinal)];
        var properties = context.Properties ?? new AuthenticationProperties();
        (string? Tenant, Guid Invitation, string? Key)? link = properties.Items.TryGetValue(LinkInvitationItem, out var linkId) && Guid.TryParse(linkId, out var linked)
            ? (properties.Items.TryGetValue(LinkTenantItem, out var linkTenant) ? linkTenant : null, linked, properties.Items.TryGetValue(LinkKeyItem, out var linkKey) ? linkKey : null)
            : null;
        var returnUrl = IsLocalUrl(properties.RedirectUri) ? properties.RedirectUri! : "/";

        var directoryStore = services.GetRequiredService<IdentityDirectory>();
        var person = await directoryStore.PersonByIdentityAsync(issuer, oid!, cancellationToken).ConfigureAwait(false);
        var memberships = person is null ? [] : await directoryStore.MembershipsOfAsync(person.Id, cancellationToken).ConfigureAwait(false);
        var tenant = await TargetTenantAsync(directoryStore, link?.Tenant ?? TenantOf(returnUrl), memberships, cancellationToken).ConfigureAwait(false);
        if (tenant is null)
        {
            LogRefused(logger, IdentityErrors.NotInvited, "no tenant to sign in to");
            await RefuseAsync(http, IdentityErrors.NotInvited, email).ConfigureAwait(false);
            return;
        }

        var membership = memberships.FirstOrDefault(m => m.TenantId == tenant.Id);
        Guid personId;
        if (link is null && membership is { Status: MembershipStatus.Active })
        {
            personId = person!.Id;
        }
        else
        {
            // Not a member here (or revoked, or arriving through an invite link): an invitation of this tenant decides.
            var kernel = services.GetRequiredService<IKernel>();
            var tenantId = new TenantId(tenant.Id);
            Guid? invitation = link?.Invitation;
            if (invitation is null && verified && IdentityHandlers.NormalizeEmail(email) is { Length: > 0 } normalized && IdentityHandlers.IsValidEmail(normalized)
                && kernel is IStateStore state
                && (await state.GetStateAsync(tenantId, IdentityHandlers.EmailRecord(tenantId, normalized), cancellationToken).ConfigureAwait(false))?.State is EmailIndexState index)
            {
                invitation = index.PendingInvitation;
            }

            if (invitation is null)
            {
                var code = membership is not null ? AccessErrorCodes.NoMembership : IdentityErrors.NotInvited;
                LogRefused(logger, code, tenant.Slug);
                await RefuseAsync(http, code, email).ConfigureAwait(false);
                return;
            }

            personId = person?.Id ?? Guid.CreateVersion7();
            var time = services.GetRequiredService<TimeProvider>();
            var acceptance = new AcceptInvitation(
                Guid.CreateVersion7(),
                invitation.Value,
                personId,
                issuer,
                oid!,
                email,
                verified,
                DateOnly.FromDateTime(time.GetUtcNow().UtcDateTime),
                name,
                link?.Key);
            var actor = new CommandContext(
                tenantId, new CompanyId(Guid.Empty), new Actor(personId.ToString("D"), ActorKind.Person), AuthenticationMethods: methods.Length > 0 ? methods : null);
            var result = await kernel.ExecuteAsync(actor, acceptance, cancellationToken).ConfigureAwait(false);
            if (!result.Succeeded)
            {
                var code = result.Errors.Count > 0 ? result.Errors[0].Code : IdentityErrors.SignInFailed;
                LogRefused(logger, code, tenant.Slug);
                await RefuseAsync(http, code, email).ConfigureAwait(false);
                return;
            }
        }

        var session = new ClaimsIdentity(NewDayIdentity.SignInScheme, Claims.Name, Claims.Role);
        session.AddClaim(new Claim(Claims.Subject, personId.ToString("D")));
        session.AddClaim(new Claim(Claims.Name, name ?? email));
        foreach (var method in methods)
        {
            session.AddClaim(new Claim(NewDayClaims.AuthenticationMethods, method));
        }

        // When the person signed in (step-up): what Entra says in the validated ID token (auth_time), never our clock; the
        // local fake, which has no real sign-in, is stamped with the host clock as the dev sign-in is.
        if (runtime.Fake is not null)
        {
            session.AddClaim(IdentityEndpoints.SignedInNow(http));
        }
        else if (long.TryParse(Claim(user, NewDayClaims.AuthenticationTime), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var authTime) && authTime > 0)
        {
            session.AddClaim(new Claim(NewDayClaims.AuthenticationTime, authTime.ToString(System.Globalization.CultureInfo.InvariantCulture), ClaimValueTypes.Integer64));
        }
        else if (runtime.IssuersWithoutAuthTime.TryAdd(issuer, 0))
        {
            // Without auth_time the person has no sign-in time, so step-up and the commands only a person signed in may
            // run are refused (#813). Told once per process and issuer, naming the directory only, never the person.
            LogNoAuthTime(logger, issuer);
        }

        await http.SignInAsync(NewDayIdentity.SignInScheme, new ClaimsPrincipal(session)).ConfigureAwait(false);
        if (link is not null)
        {
            await WritePageAsync(http, IdentityPages.Joined(tenant.Name), StatusCodes.Status200OK).ConfigureAwait(false);
        }
        else
        {
            http.Response.Redirect(returnUrl);
        }
    }

    /// <summary>
    /// The tenant a sign-in is for: the one the request names, else the only one the person has a membership in, else the
    /// only tenant there is. A sign-in accepts invitations of that tenant only (spec, open question 18).
    /// </summary>
    private static async Task<TenantRecord?> TargetTenantAsync(IdentityDirectory directory, string? slug, IReadOnlyList<MembershipRecord> memberships, CancellationToken cancellationToken)
    {
        if (!string.IsNullOrEmpty(slug))
        {
            return await directory.TenantBySlugAsync(slug, cancellationToken).ConfigureAwait(false);
        }

        if (memberships.Select(m => m.TenantId).Distinct().ToArray() is [var only])
        {
            return await directory.TenantAsync(only, cancellationToken).ConfigureAwait(false);
        }

        return await directory.SomeTenantsAsync(cancellationToken).ConfigureAwait(false) is [var single] ? single : null;
    }

    /// <summary>The <c>tenant</c> parameter of the authorization request the sign-in returns to, if any.</summary>
    private static string? TenantOf(string returnUrl)
    {
        var question = returnUrl.IndexOf('?', StringComparison.Ordinal);
        if (question < 0 || !returnUrl.AsSpan(0, question).Equals(IdentityPaths.Authorize, StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        return QueryHelpers.ParseQuery(returnUrl[question..]).TryGetValue(TenantParameter, out var tenant) ? tenant.ToString() : null;
    }

    private static string? Claim(ClaimsPrincipal user, string type) => user.FindFirst(type)?.Value is { Length: > 0 } value ? value : null;

    private static bool IsTrue(string? value) => string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);

    internal static bool IsLocalUrl(string? url) =>
        !string.IsNullOrEmpty(url)
        && url[0] == '/'
        && (url.Length == 1 || (url[1] != '/' && url[1] != '\\'))
        && !url.Any(char.IsControl);

    private static Task RefuseAsync(HttpContext http, string code, string? email = null) =>
        WritePageAsync(http, IdentityPages.Refused(code, code == IdentityErrors.NotInvited ? email : null), StatusCodes.Status403Forbidden);

    private static async Task WritePageAsync(HttpContext http, string html, int status)
    {
        http.Response.StatusCode = status;
        http.Response.ContentType = "text/html; charset=utf-8";
        http.Response.Headers.CacheControl = "no-store";
        await http.Response.WriteAsync(html, http.RequestAborted).ConfigureAwait(false);
    }

    private static IResult Page(string html, int status) => Results.Content(html, "text/html; charset=utf-8", statusCode: status);

    [LoggerMessage(EventId = 4620, Level = LogLevel.Warning, Message = "Entra sign-in refused with {Code}: {Reason}")]
    private static partial void LogRefused(ILogger logger, string code, string reason);

    [LoggerMessage(EventId = 4621, Level = LogLevel.Warning, Message = "Entra sign-in failed")]
    private static partial void LogFailed(ILogger logger, Exception? exception);

    [LoggerMessage(EventId = 4622, Level = LogLevel.Warning, Message = "Entra ID tokens from {Issuer} carry no auth_time, so people who sign in through it have no sign-in time: step-up and the commands only a person signed in may run (filing, year-end) are refused to them. Give the app registration the optional ID token claim auth_time (infra/live/entra.sh). Logged once per issuer.")]
    private static partial void LogNoAuthTime(ILogger logger, string issuer);

    /// <summary>The Entra handler's events: the fake's browser address, client assertions, and our completion and refusals.</summary>
    internal sealed class EntraEvents(EntraRuntime runtime, ILogger<EntraEvents> logger) : OpenIdConnectEvents
    {
        public override Task RedirectToIdentityProvider(RedirectContext context)
        {
            ArgumentNullException.ThrowIfNull(context);

            // The nonce also travels in the protected state, so the ID token is checked against this very sign-in
            // (a token replayed from an earlier one, or one without a nonce, is refused; spec I53, I54).
            if (context.ProtocolMessage.Nonce is { Length: > 0 } nonce)
            {
                context.Properties.Items[NonceItem] = nonce;
            }

            // Step-up (bank spec B98, orchestrator decision on the #215 review): a fresh sign-in, never a remembered one.
            if (context.Properties.Items.ContainsKey(StepUpItem))
            {
                context.ProtocolMessage.Prompt = "login";
                context.ProtocolMessage.MaxAge = "0";
            }

            if (runtime.Fake is not null)
            {
                // The backchannel reaches the fake in-process; the browser reaches it where it reached us.
                var request = context.HttpContext.Request;
                context.ProtocolMessage.IssuerAddress = $"{request.Scheme}://{request.Host}{request.PathBase}{FakeEntraServer.AuthorizePath}";
            }

            return Task.CompletedTask;
        }

        public override Task MessageReceived(MessageReceivedContext context)
        {
            ArgumentNullException.ThrowIfNull(context);

            // The code flow only: a callback that carries tokens itself (implicit or hybrid) is refused before anything else.
            if (!string.IsNullOrEmpty(context.ProtocolMessage?.IdToken) || !string.IsNullOrEmpty(context.ProtocolMessage?.AccessToken))
            {
                context.Fail("The callback carries tokens; only the authorization code flow is accepted.");
                return Task.CompletedTask;
            }

            if (context.ProtocolMessage?.Error is { Length: > 0 } error)
            {
                context.HttpContext.Items[ProviderErrorKey] = error;
            }

            return Task.CompletedTask;
        }

        public override async Task AuthorizationCodeReceived(AuthorizationCodeReceivedContext context)
        {
            ArgumentNullException.ThrowIfNull(context);
            if (runtime.ClientCertificate is not { } certificate || context.TokenEndpointRequest is not { } request)
            {
                return;
            }

            // private_key_jwt (RFC 7523): a short-lived assertion signed with the certificate, for the token endpoint only.
            var configuration = await context.Options.ConfigurationManager!.GetConfigurationAsync(context.HttpContext.RequestAborted).ConfigureAwait(false);
            var now = DateTime.UtcNow;
            request.ClientSecret = null;
            request.ClientAssertionType = "urn:ietf:params:oauth:client-assertion-type:jwt-bearer";
            request.ClientAssertion = new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
            {
                Issuer = runtime.ClientId,
                Audience = configuration.TokenEndpoint,
                Claims = new Dictionary<string, object>
                {
                    ["sub"] = runtime.ClientId,
                    ["jti"] = Guid.NewGuid().ToString("N"),
                },
                IssuedAt = now,
                NotBefore = now,
                Expires = now.AddMinutes(5),
                SigningCredentials = new X509SigningCredentials(certificate, SecurityAlgorithms.RsaSha256),
            });
        }

        public override Task TokenValidated(TokenValidatedContext context)
        {
            ArgumentNullException.ThrowIfNull(context);
            return CompleteAsync(context);
        }

        public override async Task AccessDenied(AccessDeniedContext context)
        {
            // Entra itself refused (e.g. AADSTS50057, a disabled account), after state and correlation were checked.
            ArgumentNullException.ThrowIfNull(context);
            LogRefused(logger, IdentityErrors.ProviderRefused, "access_denied");
            context.HandleResponse();
            await RefuseAsync(context.HttpContext, IdentityErrors.ProviderRefused).ConfigureAwait(false);
        }

        public override async Task RemoteFailure(RemoteFailureContext context)
        {
            // One generic answer, so the page is no oracle; the reason goes to the log.
            ArgumentNullException.ThrowIfNull(context);
            var providerError = context.HttpContext.Items.ContainsKey(ProviderErrorKey)
                && context.Failure?.GetType() == typeof(OpenIdConnectProtocolException);
            LogFailed(logger, context.Failure);
            context.HandleResponse();
            await RefuseAsync(context.HttpContext, providerError ? IdentityErrors.ProviderRefused : IdentityErrors.SignInFailed).ConfigureAwait(false);
        }
    }
}
