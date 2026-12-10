using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.Tokens;
using NewDay.Kernel;
using NewDay.Platform;
using OpenIddict.Abstractions;
using OpenIddict.Server.AspNetCore;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace NewDay.Host.Identity;

/// <summary>The token service's endpoints: authorize (with dev sign-in and agent consent), token, end session, me, and protected resource metadata.</summary>
internal static class IdentityEndpoints
{
    private const string DecisionField = "decision";
    private const string AntiforgeryField = "__RequestVerificationToken";
    private const string TenantParameter = "tenant";
    private static readonly string[] BearerMethods = ["header"];

    public static void Map(WebApplication app, IdentityRuntime runtime)
    {
        app.MapMethods(IdentityPaths.Authorize, [HttpMethods.Get, HttpMethods.Post], AuthorizeAsync);
        app.MapPost(IdentityPaths.Token, TokenAsync);
        app.MapMethods(IdentityPaths.EndSession, [HttpMethods.Get, HttpMethods.Post], (Delegate)EndSessionAsync);
        app.MapGet(IdentityPaths.Me, MeAsync).RequireAuthorization(NewDayIdentity.ApiPolicy);
        InvitationLinkEndpoint.Map(app);
        app.MapGet(IdentityPaths.ProtectedResourceMetadata, ProtectedResource);
        app.MapGet(IdentityPaths.ProtectedResourceMetadata + "/{**resource}", ProtectedResource);
        if (runtime.CanSignIn)
        {
            app.MapGet(IdentityPaths.SignIn, SignInPageAsync);
        }

        if (runtime.DevSignIn || runtime.DevPasswordSignIn)
        {
            app.MapPost(IdentityPaths.SignIn, DevSignInAsync);
        }
    }

    private static async Task<IResult> AuthorizeAsync(
        HttpContext http,
        IdentityRuntime runtime,
        IdentityDirectory directory,
        ScopeCatalog catalog,
        IOpenIddictApplicationManager applications,
        IOpenIddictAuthorizationManager authorizations,
        IAntiforgery antiforgery)
    {
        var request = http.GetOpenIddictServerRequest() ?? throw new InvalidOperationException("The OpenID Connect request cannot be retrieved.");
        var cancellationToken = http.RequestAborted;

        var session = await http.AuthenticateAsync(NewDayIdentity.SignInScheme).ConfigureAwait(false);
        if (StepUpRequested(http, request, session))
        {
            return StepUp(http, request, runtime);
        }

        if (!session.Succeeded || !Guid.TryParse(session.Principal.GetClaim(Claims.Subject), out var personId))
        {
            var canSignIn = runtime.CanSignIn;
            if (request.HasPromptValue(PromptValues.None) || !canSignIn)
            {
                return Forbid(Errors.LoginRequired, canSignIn ? "The user is not signed in." : "No sign-in method is configured.");
            }

            var parameters = request.GetParameters()
                .Where(p => p.Key is not (AntiforgeryField or DecisionField))
                .SelectMany(p => Values(p.Value).Select(v => KeyValuePair.Create(p.Key, (string?)v)));
            return Results.Challenge(
                new AuthenticationProperties { RedirectUri = http.Request.PathBase + http.Request.Path + QueryString.Create(parameters) },
                [NewDayIdentity.SignInScheme]);
        }

        var person = await directory.PersonAsync(personId, cancellationToken).ConfigureAwait(false);
        var client = await directory.ClientAsync(request.ClientId ?? "", cancellationToken).ConfigureAwait(false);
        if (person is null)
        {
            return Forbid(Errors.AccessDenied, "The signed-in person no longer exists.");
        }

        if (client is not { Active: true } || client.Kind == ClientKind.Service)
        {
            return Forbid(Errors.UnauthorizedClient, "The client may not sign users in.");
        }

        var tenants = await directory.TenantsOfAsync(person.Id, cancellationToken).ConfigureAwait(false);
        var slug = (string?)request[TenantParameter];
        var tenant = slug is null
            ? tenants.Count == 1 ? tenants[0] : null
            : tenants.FirstOrDefault(t => string.Equals(t.Slug, slug, StringComparison.Ordinal));
        if (tenant is null)
        {
            return Forbid(Errors.AccessDenied, slug is null && tenants.Count > 1
                ? "The person belongs to several tenants: name one with the 'tenant' parameter."
                : "The person has no active membership in the tenant.");
        }

        var resources = request.GetResources().ToArray();
        if (resources.FirstOrDefault(r => !IsOwnResource(http, runtime, r)) is { } foreign)
        {
            return Forbid(Errors.InvalidTarget, $"The resource '{foreign}' is not served by this server.");
        }

        var owner = await directory.ResolvePersonAsync(tenant.Id, person.Id, cancellationToken).ConfigureAwait(false);
        if (owner is null)
        {
            return Forbid(Errors.AccessDenied, "The person has no active membership in the tenant.");
        }

        var identity = NewIdentity();
        ResolvedPrincipal principal;
        string[]? consentedScopes = null;
        if (client.Kind == ClientKind.Agent)
        {
            // An agent acts for the person, bounded by the agent's own ceiling. Before the first consent
            // the agent does not exist yet; it will start with the owner's permissions.
            var existing = await directory.FindAgentAsync(tenant.Id, client.ClientId, person.Id, cancellationToken).ConfigureAwait(false);
            if (existing is { Active: false })
            {
                return Forbid(Errors.AccessDenied, "The agent is paused.");
            }

            var preview = owner with { Kind = PrincipalKinds.Agent, AgentCommands = existing?.Commands ?? [CommandPattern.All], OwnerPersonId = person.Id };
            var scopes = GrantedScopes(http, request.GetScopes(), preview, catalog, client.ClientId);

            var application = await applications.FindByClientIdAsync(client.ClientId, cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidOperationException($"Client '{client.ClientId}' is registered in New Day but not in OpenIddict.");
            var applicationId = await applications.GetIdAsync(application, cancellationToken).ConfigureAwait(false)
                ?? throw new InvalidOperationException($"Client '{client.ClientId}' has no id.");
            // A consent holds for one tenant: the page names it, and the agent it creates lives there.
            var consentSubject = $"{person.Id:D}/{tenant.Id:D}";
            var consent = await FindConsentAsync(authorizations, consentSubject, applicationId, scopes, cancellationToken).ConfigureAwait(false);

            if (consent is null || request.HasPromptValue(PromptValues.Consent))
            {
                if (request.HasPromptValue(PromptValues.None))
                {
                    return Forbid(Errors.ConsentRequired, "The user has not consented to this client.");
                }

                var decision = HttpMethods.IsPost(http.Request.Method) && http.Request.HasFormContentType
                    ? (await http.Request.ReadFormAsync(cancellationToken).ConfigureAwait(false))[DecisionField].ToString()
                    : "";
                if (decision.Length == 0)
                {
                    return ConsentPage(http, antiforgery, request, client, person, tenant, scopes, catalog);
                }

                try
                {
                    await antiforgery.ValidateRequestAsync(http).ConfigureAwait(false);
                }
                catch (AntiforgeryValidationException)
                {
                    return Results.BadRequest("The consent form expired or did not come from this server. Start the sign-in again.");
                }

                if (!string.Equals(decision, "accept", StringComparison.Ordinal))
                {
                    return Forbid(Errors.AccessDenied, "The user denied access.");
                }

                // The consent is recorded for the person (the owner), for exactly the scopes shown.
                var consented = NewIdentity();
                consented.SetClaim(Claims.Subject, consentSubject);
                consented.SetScopes(scopes);
                consent = await authorizations.CreateAsync(
                    new ClaimsPrincipal(consented),
                    consentSubject,
                    applicationId,
                    AuthorizationTypes.Permanent,
                    consented.GetScopes(),
                    cancellationToken).ConfigureAwait(false);
            }

            var agent = await directory.EnsureAgentAsync(tenant.Id, client, person, cancellationToken).ConfigureAwait(false);
            if (await directory.ResolveAgentAsync(tenant.Id, agent.Id, cancellationToken).ConfigureAwait(false) is not { } live)
            {
                return Forbid(Errors.AccessDenied, "The agent is paused, or the person it acts for has lost access.");
            }

            principal = live;
            consentedScopes = scopes;
            identity.SetAuthorizationId(await authorizations.GetIdAsync(consent, cancellationToken).ConfigureAwait(false));
        }
        else
        {
            principal = owner;
        }

        // An agent never gets more than the person approved on the consent page.
        var granted = GrantedScopes(http, request.GetScopes(), principal, catalog);
        Describe(identity, principal);

        // What the person proved at sign-in travels in their tokens (an agent's carry its owner's, from consent).
        foreach (var method in session.Principal.GetClaims(NewDayClaims.AuthenticationMethods))
        {
            identity.AddClaim(new Claim(NewDayClaims.AuthenticationMethods, method));
        }

        // When the person signed in, for step-up (B98): only a person's own tokens carry it; an agent never steps up.
        if (principal.Kind == PrincipalKinds.Person && session.Principal.GetClaim(NewDayClaims.AuthenticationTime) is { Length: > 0 } signedInAt)
        {
            identity.AddClaim(new Claim(NewDayClaims.AuthenticationTime, signedInAt, ClaimValueTypes.Integer64));
        }

        identity.SetScopes(consentedScopes is null ? granted : granted.Intersect(consentedScopes, StringComparer.Ordinal));
        identity.SetResources(resources.Prepend(NewDayIdentity.ApiAudience));
        identity.SetDestinations(DestinationsOf);
        return Results.SignIn(new ClaimsPrincipal(identity), properties: null, OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
    }

    /// <summary>
    /// Sign-out (#235, spec form-usability F3–F5): ends the token service's sign-in session, so the next
    /// authorization request asks for the password again, and returns to the client. OpenIddict has already
    /// checked <c>post_logout_redirect_uri</c> against the client's registered ones (an unknown one is refused,
    /// never followed) and adds the <c>state</c>. A request without <c>id_token_hint</c> may come from any page
    /// (a link or an image on another site: logout CSRF), so it asks first and signs out only on the person's
    /// own confirmation, posted with an antiforgery token.
    /// </summary>
    private static async Task<IResult> EndSessionAsync(HttpContext http, IAntiforgery antiforgery)
    {
        var request = http.GetOpenIddictServerRequest() ?? throw new InvalidOperationException("The OpenID Connect request cannot be retrieved.");

        // A hint signs out without asking only when it names the person signed in here (re-review of PR #261):
        // someone else's id token, or no session, gets the confirmation page.
        var hinted = false;
        if (!string.IsNullOrEmpty(request.IdTokenHint))
        {
            var hint = await http.AuthenticateAsync(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme).ConfigureAwait(false);
            var session = await http.AuthenticateAsync(NewDayIdentity.SignInScheme).ConfigureAwait(false);
            hinted = hint.Principal?.GetClaim(Claims.Subject) is { Length: > 0 } subject
                && session.Succeeded
                && string.Equals(session.Principal.GetClaim(Claims.Subject), subject, StringComparison.Ordinal);
        }

        if (!hinted)
        {
            var decision = HttpMethods.IsPost(http.Request.Method) && http.Request.HasFormContentType
                ? (await http.Request.ReadFormAsync(http.RequestAborted).ConfigureAwait(false))[DecisionField].ToString()
                : "";
            if (decision.Length == 0)
            {
                var tokens = antiforgery.GetAndStoreTokens(http);
                var fields = request.GetParameters()
                    .Where(p => p.Key is not (AntiforgeryField or DecisionField))
                    .SelectMany(p => Values(p.Value).Select(v => (p.Key, v)))
                    .Append((AntiforgeryField, tokens.RequestToken!))
                    .ToArray();
                return Results.Content(IdentityPages.ConfirmSignOut(fields), "text/html; charset=utf-8");
            }

            try
            {
                await antiforgery.ValidateRequestAsync(http).ConfigureAwait(false);
            }
            catch (AntiforgeryValidationException)
            {
                return Results.BadRequest("The sign-out form expired or did not come from this server.");
            }

            if (!string.Equals(decision, "signout", StringComparison.Ordinal))
            {
                return Results.Content(IdentityPages.StillSignedIn(), "text/html; charset=utf-8");
            }
        }

        await http.SignOutAsync(NewDayIdentity.SignInScheme).ConfigureAwait(false);
        return Results.SignOut(new AuthenticationProperties { RedirectUri = "/" }, [OpenIddictServerAspNetCoreDefaults.AuthenticationScheme]);
    }

    private static async Task<IResult> TokenAsync(HttpContext http, IdentityDirectory directory, ScopeCatalog catalog)
    {
        var request = http.GetOpenIddictServerRequest() ?? throw new InvalidOperationException("The OpenID Connect request cannot be retrieved.");
        var cancellationToken = http.RequestAborted;

        if (request.IsAuthorizationCodeGrantType() || request.IsRefreshTokenGrantType())
        {
            var result = await http.AuthenticateAsync(OpenIddictServerAspNetCoreDefaults.AuthenticationScheme).ConfigureAwait(false);
            if (result.Principal is not { } previous || TokenIdentity.From(previous) is not { } token)
            {
                return Forbid(Errors.InvalidGrant, "The code or refresh token is no longer valid.");
            }

            // Re-check against the store: access lost since the code or the last refresh ends here.
            var principal = await directory.ResolveAsync(token.Kind, token.Tenant, token.Subject, cancellationToken).ConfigureAwait(false);
            if (principal is null)
            {
                return Forbid(Errors.InvalidGrant, "The principal no longer has access to the tenant.");
            }

            var identity = new ClaimsIdentity(previous.Claims, TokenValidationParameters.DefaultAuthenticationType, Claims.Name, Claims.Role);
            Describe(identity, principal);
            identity.SetScopes(GrantedScopes(http, previous.GetScopes(), principal, catalog));
            identity.SetDestinations(DestinationsOf);
            return Results.SignIn(new ClaimsPrincipal(identity), properties: null, OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
        }

        if (request.IsClientCredentialsGrantType())
        {
            var client = await directory.ClientAsync(request.ClientId ?? "", cancellationToken).ConfigureAwait(false);
            if (client is not { Active: true, Kind: ClientKind.Service, TenantId: { } tenantId, PrincipalId: { } principalId }
                || await directory.ResolveServiceAsync(tenantId, principalId, cancellationToken).ConfigureAwait(false) is not { } principal)
            {
                return Forbid(Errors.UnauthorizedClient, "The client is not an active service client.");
            }

            var identity = NewIdentity();
            Describe(identity, principal);
            identity.SetScopes(GrantedScopes(http, request.GetScopes(), principal, catalog));
            identity.SetResources(NewDayIdentity.ApiAudience);
            identity.SetDestinations(DestinationsOf);
            return Results.SignIn(new ClaimsPrincipal(identity), properties: null, OpenIddictServerAspNetCoreDefaults.AuthenticationScheme);
        }

        return Forbid(Errors.UnsupportedGrantType, "The grant type is not supported.");
    }

    private static async Task<IResult> MeAsync(HttpContext http, IdentityDirectory directory)
    {
        var user = http.User;
        if (TokenIdentity.From(user) is not { } token)
        {
            return Results.Unauthorized();
        }

        var principal = await directory.ResolveAsync(token.Kind, token.Tenant, token.Subject, http.RequestAborted).ConfigureAwait(false);
        if (principal is null)
        {
            return Results.Json(
                new TypedError(AccessErrorCodes.NoMembership, "The caller has no active membership in this tenant."),
                statusCode: StatusCodes.Status403Forbidden);
        }

        return Results.Ok(new IdentityMe(
            principal.Id.ToString("D"),
            PrincipalKinds.ToActorKind(principal.Kind)!.Value,
            principal.Tenant.Id,
            principal.Tenant.Slug,
            principal.OwnerPersonId?.ToString("D"),
            principal.DisplayName,
            [.. user.GetScopes()],
            principal.AllCompanies,
            principal.Companies,
            user.GetClaim(Claims.ClientId) ?? user.GetPresenters().FirstOrDefault(),
            [.. user.GetClaims(NewDayClaims.AuthenticationMethods)],
            CommandAccess.SignedInAtOf(user)));
    }

    private static IResult ProtectedResource(HttpContext http, IdentityRuntime runtime, ScopeCatalog catalog, string? resource = null)
    {
        var origin = $"{http.Request.Scheme}://{http.Request.Host}{http.Request.PathBase}";
        var issuer = runtime.Issuer?.AbsoluteUri ?? origin + "/";
        return Results.Json(new Dictionary<string, object>
        {
            ["resource"] = origin + "/" + (resource ?? ""),
            ["authorization_servers"] = new[] { issuer },
            ["scopes_supported"] = catalog.Scopes.Select(s => s.Name).ToArray(),
            ["bearer_methods_supported"] = BearerMethods,
        });
    }

    private static async Task<IResult> SignInPageAsync(HttpContext http, IdentityRuntime runtime, IdentityDirectory directory, IAntiforgery antiforgery)
    {
        var returnUrl = http.Request.Query["ReturnUrl"].ToString();
        if (!IsLocalUrl(returnUrl))
        {
            returnUrl = "/";
        }

        var microsoft = runtime.Entra is null ? null : IdentityPaths.ExternalSignIn + QueryString.Create("returnUrl", returnUrl);
        if (!runtime.DevSignIn && !runtime.DevPasswordSignIn)
        {
            return Results.Content(IdentityPages.MicrosoftOnly(microsoft!), "text/html; charset=utf-8");
        }

        var tokens = antiforgery.GetAndStoreTokens(http);
        if (runtime.DevPasswordSignIn)
        {
            // No list of users: the page is reachable from the internet.
            return Results.Content(IdentityPages.PasswordSignIn(tokens.RequestToken!, returnUrl, microsoft), "text/html; charset=utf-8");
        }

        var users = await directory.DevPersonsAsync(http.RequestAborted).ConfigureAwait(false);
        return Results.Content(IdentityPages.SignIn(tokens.RequestToken!, returnUrl, users, microsoft), "text/html; charset=utf-8");
    }

    private static async Task<IResult> DevSignInAsync(HttpContext http, IdentityRuntime runtime, IdentityDirectory directory, ISecretStore secrets, IAntiforgery antiforgery)
    {
        try
        {
            await antiforgery.ValidateRequestAsync(http).ConfigureAwait(false);
        }
        catch (AntiforgeryValidationException)
        {
            return Results.BadRequest("The sign-in form expired or did not come from this server.");
        }

        var form = await http.Request.ReadFormAsync(http.RequestAborted).ConfigureAwait(false);
        var returnUrl = form["returnUrl"].ToString();
        if (!IsLocalUrl(returnUrl))
        {
            return Results.BadRequest("The return address must be on this server.");
        }

        PersonRecord? person;
        if (runtime.DevPasswordSignIn)
        {
            person = await CheckDevPasswordAsync(directory, secrets, form["user"].ToString(), form["password"].ToString(), http.RequestAborted).ConfigureAwait(false);
            if (person is null)
            {
                // One fixed answer for every failure (unknown user, no password configured, wrong password): no user enumeration.
                return Results.Content(IdentityPages.SignInFailed(), "text/html; charset=utf-8", statusCode: StatusCodes.Status400BadRequest);
            }
        }
        else if ((person = await directory.DevPersonAsync(form["user"].ToString(), http.RequestAborted).ConfigureAwait(false)) is null)
        {
            return Results.BadRequest("Unknown dev user.");
        }

        var identity = new ClaimsIdentity(NewDayIdentity.SignInScheme, Claims.Name, Claims.Role);
        identity.AddClaim(new Claim(Claims.Subject, person.Id.ToString("D")));
        identity.AddClaim(new Claim(Claims.Name, person.DisplayName));
        if (runtime.DevPasswordSignIn)
        {
            // The password is the one thing proved; the password-less dev sign-in proves nothing (spec I46).
            identity.AddClaim(new Claim(NewDayClaims.AuthenticationMethods, "pwd"));
        }

        identity.AddClaim(SignedInNow(http));
        await http.SignInAsync(NewDayIdentity.SignInScheme, new ClaimsPrincipal(identity)).ConfigureAwait(false);
        return Results.LocalRedirect(returnUrl);
    }

    /// <summary>
    /// The dev person with this sign-in name, if the password matches the one in their secret
    /// (<see cref="DevTenant.PasswordSecretName"/>); null for an unknown user, an unset secret or a wrong password.
    /// </summary>
    private static async Task<PersonRecord?> CheckDevPasswordAsync(IdentityDirectory directory, ISecretStore secrets, string user, string password, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(user) || string.IsNullOrEmpty(password) || user.IndexOf('@', StringComparison.Ordinal) <= 0)
        {
            return null;
        }

        var person = await directory.DevPersonAsync(user, cancellationToken).ConfigureAwait(false);
        if (person is null)
        {
            return null;
        }

        var expected = await secrets.GetSecretAsync(DevTenant.PasswordSecretName(person.Subject), cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrEmpty(expected))
        {
            return null;
        }

        // Compare fixed-length hashes in constant time, so neither length nor content leaks through timing.
        var matches = CryptographicOperations.FixedTimeEquals(
            SHA256.HashData(Encoding.UTF8.GetBytes(password)),
            SHA256.HashData(Encoding.UTF8.GetBytes(expected)));
        return matches ? person : null;
    }

    private static IResult ConsentPage(
        HttpContext http, IAntiforgery antiforgery, OpenIddictRequest request, ClientRecord client, PersonRecord person, TenantRecord tenant,
        IReadOnlyList<string> scopes, ScopeCatalog catalog)
    {
        var tokens = antiforgery.GetAndStoreTokens(http);
        var fields = request.GetParameters()
            .Where(p => p.Key is not (AntiforgeryField or DecisionField))
            .SelectMany(p => Values(p.Value).Select(v => (p.Key, v)))
            .Append((AntiforgeryField, tokens.RequestToken!))
            .ToArray();
        var described = scopes
            .Select(s => catalog.Scopes.FirstOrDefault(d => string.Equals(d.Name, s, StringComparison.Ordinal)) is { } d ? $"{d.Name}: {d.Description}" : s)
            .ToArray();
        return Results.Content(IdentityPages.Consent(client.DisplayName, person.DisplayName, tenant.Name, described, fields), "text/html; charset=utf-8");
    }

    private static async Task<object?> FindConsentAsync(IOpenIddictAuthorizationManager authorizations, string subject, string applicationId, IReadOnlyList<string> scopes, CancellationToken cancellationToken)
    {
        await foreach (var authorization in authorizations.FindAsync(
            subject, applicationId, Statuses.Valid, AuthorizationTypes.Permanent, [.. scopes], cancellationToken).ConfigureAwait(false))
        {
            return authorization;
        }

        return null;
    }

    /// <summary>
    /// The requested scopes the principal may hold; protocol scopes pass through. The demo data agent
    /// (<see cref="DevTenant.DemoDataClientId"/>), on a Development or Testing host only, is judged by its owner's reach
    /// rather than its own command ceiling: its scopes cover what the owner's roles cover, and the ceiling, checked per
    /// command, refuses the rest (docs/specs/demo-data.md 1.5, DD73). Elsewhere it is an agent like any other.
    /// </summary>
    private static string[] GrantedScopes(HttpContext http, IEnumerable<string> requested, ResolvedPrincipal principal, ScopeCatalog catalog, string? clientId = null)
    {
        var reach = IsDemoDataAgent(http, principal, clientId) ? principal with { AgentCommands = null } : principal;
        return requested
            .Distinct(StringComparer.Ordinal)
            .Where(s => s is Scopes.OpenId or Scopes.OfflineAccess or Scopes.Profile
                || (catalog.Scopes.FirstOrDefault(d => string.Equals(d.Name, s, StringComparison.Ordinal)) is { } definition
                    && reach.CanHold(definition, catalog)))
            .ToArray();
    }

    /// <summary>True for the demo data agent (its client or its principal) on a Development or Testing host.</summary>
    private static bool IsDemoDataAgent(HttpContext http, ResolvedPrincipal principal, string? clientId)
    {
        if (clientId != DevTenant.DemoDataClientId && principal.Id != DevTenant.DemoDataAgentId)
        {
            return false;
        }

        var environment = http.RequestServices.GetRequiredService<IHostEnvironment>();
        return environment.IsDevelopment() || environment.IsEnvironment("Testing");
    }

    /// <summary>
    /// True when the client asks for a fresh sign-in (step-up, bank spec B98): <c>prompt=login</c>, or a <c>max_age</c> the
    /// session's sign-in is older than (or does not know its time). <c>prompt=none</c> never steps up.
    /// </summary>
    private static bool StepUpRequested(HttpContext http, OpenIddictRequest request, AuthenticateResult session)
    {
        if (request.HasPromptValue(PromptValues.None))
        {
            return false;
        }

        if (request.HasPromptValue(PromptValues.Login))
        {
            return true;
        }

        if (request.MaxAge is not { } maxAge)
        {
            return false;
        }

        var signedInAt = session.Succeeded ? CommandAccess.SignedInAtOf(session.Principal) : null;
        var now = Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<TimeProvider>(http.RequestServices).GetUtcNow();
        return signedInAt is not { } at || now - at > TimeSpan.FromSeconds(maxAge);
    }

    /// <summary>
    /// Signs the person in again, then returns to this authorization request without <c>prompt=login</c> and
    /// <c>max_age</c> (so it does not loop). With Entra the person goes straight to Microsoft with <c>prompt=login</c> and
    /// <c>max_age=0</c>, and the token's <c>auth_time</c> is Entra's; otherwise the sign-in page asks again (the dev and
    /// password sign-ins stamp the host clock). The session is not ended here: a link with <c>prompt=login</c> must not sign
    /// anyone out (logout CSRF); the new sign-in replaces the session when it succeeds, an abandoned one leaves it as it was.
    /// </summary>
    private static IResult StepUp(HttpContext http, OpenIddictRequest request, IdentityRuntime runtime)
    {
        if (!runtime.CanSignIn)
        {
            return Forbid(Errors.LoginRequired, "No sign-in method is configured.");
        }

        var parameters = request.GetParameters()
            .Where(p => p.Key is not (AntiforgeryField or DecisionField or Parameters.MaxAge))
            .SelectMany(p => p.Key == Parameters.Prompt
                ? Values(p.Value).SelectMany(v => v.Split(' ', StringSplitOptions.RemoveEmptyEntries)).Where(v => v != PromptValues.Login).Select(v => KeyValuePair.Create(p.Key, (string?)v))
                : Values(p.Value).Select(v => KeyValuePair.Create(p.Key, (string?)v)));
        var properties = new AuthenticationProperties { RedirectUri = http.Request.PathBase + http.Request.Path + QueryString.Create(parameters) };
        if (Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetService<EntraRuntime>(http.RequestServices) is not null)
        {
            properties.Items[EntraSignIn.StepUpItem] = "1";
            return Results.Challenge(properties, [NewDayIdentity.EntraScheme]);
        }

        return Results.Challenge(properties, [NewDayIdentity.SignInScheme]);
    }

    /// <summary>The <c>auth_time</c> claim of a sign-in happening now, by the host's clock (B98).</summary>
    internal static Claim SignedInNow(HttpContext http) => new(
        NewDayClaims.AuthenticationTime,
        Microsoft.Extensions.DependencyInjection.ServiceProviderServiceExtensions.GetRequiredService<TimeProvider>(http.RequestServices).GetUtcNow().ToUnixTimeSeconds().ToString(System.Globalization.CultureInfo.InvariantCulture),
        ClaimValueTypes.Integer64);

    private static ClaimsIdentity NewIdentity() =>
        new(TokenValidationParameters.DefaultAuthenticationType, Claims.Name, Claims.Role);

    private static void Describe(ClaimsIdentity identity, ResolvedPrincipal principal)
    {
        identity.SetClaim(Claims.Subject, principal.Id.ToString("D"))
            .SetClaim(Claims.Name, principal.DisplayName)
            .SetClaim(NewDayClaims.Tenant, principal.Tenant.Id.ToString("D"))
            .SetClaim(NewDayClaims.TenantSlug, principal.Tenant.Slug)
            .SetClaim(NewDayClaims.Kind, principal.Kind)
            .SetClaim(NewDayClaims.OnBehalfOf, principal.OwnerPersonId?.ToString("D"));
    }

    private static IEnumerable<string> DestinationsOf(Claim claim) => claim.Type switch
    {
        Claims.Name or NewDayClaims.Tenant or NewDayClaims.TenantSlug or NewDayClaims.Kind or NewDayClaims.OnBehalfOf or NewDayClaims.AuthenticationMethods or NewDayClaims.AuthenticationTime
            => [Destinations.AccessToken, Destinations.IdentityToken],
        _ => [Destinations.AccessToken],
    };

    private static IEnumerable<string> Values(OpenIddictParameter value) =>
        ((Microsoft.Extensions.Primitives.StringValues)value).OfType<string>();

    private static bool IsOwnResource(HttpContext http, IdentityRuntime runtime, string resource)
    {
        if (runtime.Resources.Contains(resource, StringComparer.Ordinal))
        {
            return true;
        }

        return Uri.TryCreate(resource, UriKind.Absolute, out var uri)
            && string.IsNullOrEmpty(uri.Fragment)
            && string.Equals(uri.Scheme, http.Request.Scheme, StringComparison.OrdinalIgnoreCase)
            && string.Equals(uri.Authority, http.Request.Host.Value, StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsLocalUrl(string? url) =>
        !string.IsNullOrEmpty(url)
        && url[0] == '/'
        && (url.Length == 1 || (url[1] != '/' && url[1] != '\\'))
        && !url.Any(char.IsControl);

    private static IResult Forbid(string error, string description) => Results.Forbid(
        new AuthenticationProperties(new Dictionary<string, string?>
        {
            [OpenIddictServerAspNetCoreConstants.Properties.Error] = error,
            [OpenIddictServerAspNetCoreConstants.Properties.ErrorDescription] = description,
        }),
        [OpenIddictServerAspNetCoreDefaults.AuthenticationScheme]);
}
