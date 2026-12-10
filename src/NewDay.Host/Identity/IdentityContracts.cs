using System.Text.Json.Serialization;
using NewDay.Kernel;

namespace NewDay.Host.Identity;

/// <summary>
/// The seeded local development tenant. Ids are fixed so other seeds (the demo company, its customers)
/// can refer to them. Seeded only when <c>Identity:SeedDevTenant</c> is on (by default in the
/// Development and Testing environments).
/// </summary>
public static class DevTenant
{
    /// <summary>The tenant's id.</summary>
    public static readonly Guid TenantId = new("0d000000-0000-4000-8000-000000000001");

    /// <summary>The tenant's slug.</summary>
    public const string Slug = "dev";

    /// <summary>The demo company <see cref="Accountant"/> is assigned to. The demo company seed must create the company with this id.</summary>
    public static readonly Guid DemoCompanyId = new("0d000000-0000-4000-8000-0000000000c1");

    /// <summary>Sign-in name of the administrator: Admin role on every company of the tenant.</summary>
    public const string Admin = "admin@dev";

    /// <summary>Sign-in name of the accountant: Accountant role on the demo company only.</summary>
    public const string Accountant = "accountant@dev";

    /// <summary>The administrator's person id.</summary>
    public static readonly Guid AdminPersonId = new("0d000000-0000-4000-8000-0000000000a1");

    /// <summary>The accountant's person id.</summary>
    public static readonly Guid AccountantPersonId = new("0d000000-0000-4000-8000-0000000000a2");

    /// <summary>The agent principal of <see cref="McpClientId"/> owned by the accountant.</summary>
    public static readonly Guid McpAgentId = new("0d000000-0000-4000-8000-0000000000b1");

    /// <summary>
    /// The agent principal of <see cref="DemoDataClientId"/> owned by the accountant (docs/specs/demo-data.md 1.5): the demo
    /// data generator's bookkeeping agent. Seeded in Development and Testing only.
    /// </summary>
    public static readonly Guid DemoDataAgentId = new("0d000000-0000-4000-8000-0000000000b2");

    /// <summary>The principal of <see cref="ServiceClientId"/>.</summary>
    public static readonly Guid ServicePrincipalId = new("0d000000-0000-4000-8000-0000000000d1");

    /// <summary>The web app: public client, authorization code with PKCE, first party (no consent page).</summary>
    public const string WebClientId = "newday-web";

    /// <summary>MCP clients (Claude, Copilot): public native client, authorization code with PKCE; each user who consents gets an agent principal.</summary>
    public const string McpClientId = "newday-mcp";

    /// <summary>
    /// The demo data generator's agent (docs/specs/demo-data.md 1.5): a public native client signed in like
    /// <see cref="McpClientId"/>, registered in Development and Testing only; its principal is <see cref="DemoDataAgentId"/>.
    /// </summary>
    public const string DemoDataClientId = "newday-demo-data";

    /// <summary>An integration: confidential client, client credentials. Seeded only when its secret is set.</summary>
    public const string ServiceClientId = "newday-dev-service";

    /// <summary>
    /// Secret name (read through <see cref="NewDay.Platform.ISecretStore"/>, i.e. the setting
    /// <c>Secrets:identity-dev-service-client-secret</c>) of the service client's secret. Never in the repo.
    /// </summary>
    public const string ServiceClientSecretName = "identity-dev-service-client-secret";

    /// <summary>The web app's default redirect URI.</summary>
    public static readonly Uri WebRedirectUri = new("http://localhost:5180/signin-callback");

    /// <summary>The issuer of dev persons: they sign in on the dev sign-in page, not through a provider.</summary>
    public const string DevIssuer = "urn:newday:dev";

    /// <summary>
    /// Prefix of the secret names (read through <see cref="NewDay.Platform.ISecretStore"/>) that hold the dev users'
    /// passwords when <see cref="NewDayIdentityOptions.DevPasswordSignIn"/> is on: the prefix and the part of the
    /// sign-in name before <c>@</c>, e.g. <c>identity-dev-password-admin</c> for <see cref="Admin"/>.
    /// </summary>
    public const string PasswordSecretPrefix = "identity-dev-password-";

    /// <summary>The secret name of a dev user's password, e.g. <c>identity-dev-password-accountant</c> for <c>accountant@dev</c>.</summary>
    /// <param name="user">The sign-in name, e.g. <see cref="Accountant"/>.</param>
    /// <exception cref="ArgumentException">The sign-in name is empty or has nothing before <c>@</c>.</exception>
    public static string PasswordSecretName(string user)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(user);
        var at = user.IndexOf('@', StringComparison.Ordinal);
        var name = at < 0 ? user : user[..at];
        if (name.Length == 0)
        {
            throw new ArgumentException("The sign-in name has nothing before '@'.", nameof(user));
        }

        return PasswordSecretPrefix + name;
    }
}

/// <summary>Claim types New Day adds to its tokens.</summary>
public static class NewDayClaims
{
    /// <summary>The tenant id (one token, one tenant).</summary>
    public const string Tenant = "nd_tenant";

    /// <summary>The tenant's slug.</summary>
    public const string TenantSlug = "nd_tenant_slug";

    /// <summary>The kind of principal: <c>person</c>, <c>agent</c> or <c>service</c>.</summary>
    public const string Kind = "nd_kind";

    /// <summary>For an agent: the id of the person it acts for.</summary>
    public const string OnBehalfOf = "nd_obo";

    /// <summary>How the person proved who they are at sign-in, one claim per method (RFC 8176 <c>amr</c>, e.g. <c>pwd</c>, <c>mfa</c>), as the provider reported it.</summary>
    public const string AuthenticationMethods = "amr";

    /// <summary>
    /// When the person last signed in interactively (OpenID Connect <c>auth_time</c>, seconds since 1970 UTC): carried from the
    /// sign-in into a person's tokens (never an agent's or a service client's) and into the command context as
    /// <c>SignedInAt</c>, which the kernel's step-up check compares with its clock (spec docs/specs/slice-3/bank.md B98).
    /// </summary>
    public const string AuthenticationTime = "auth_time";
}

/// <summary>Paths and headers of the token service and the API.</summary>
public static class IdentityPaths
{
    /// <summary>OAuth authorization endpoint.</summary>
    public const string Authorize = "/connect/authorize";

    /// <summary>OAuth token endpoint.</summary>
    public const string Token = "/connect/token";

    /// <summary>OIDC end-session (sign-out) endpoint (#235, spec form-usability F3–F5).</summary>
    public const string EndSession = "/connect/endsession";

    /// <summary>OAuth token revocation endpoint (RFC 7009): the web app revokes its refresh token at sign-out (#235).</summary>
    public const string Revocation = "/connect/revocation";

    /// <summary>The sign-in page: dev sign-in, dev password sign-in and "Sign in with Microsoft", as configured.</summary>
    public const string SignIn = "/account/sign-in";

    /// <summary>Starts the sign-in with Entra ID ("Sign in with Microsoft"); query <c>returnUrl</c>, a local path.</summary>
    public const string ExternalSignIn = "/account/sign-in/microsoft";

    /// <summary>Where Entra ID sends the browser back (the redirect URI of the Entra app registration, under the issuer).</summary>
    public const string EntraCallback = "/signin-entra";

    /// <summary>An invite link: query <c>tenant</c> (slug), <c>id</c> (invitation id) and <c>key</c> (the link key).</summary>
    public const string Invitation = "/account/invitation";

    /// <summary>Base path of the local fake Entra ID (<see cref="FakeEntraOptions"/>), served only when it is on.</summary>
    public const string FakeEntra = "/_fake-entra";

    /// <summary>Who the caller is.</summary>
    public const string Me = "/api/identity/me";

    /// <summary>
    /// Creates (or replaces) the invite link of a pending invitation and shows its key once (#264):
    /// <c>POST</c> with <see cref="InvitationLinkRequest"/>, answered with <see cref="InvitationLink"/>.
    /// </summary>
    public const string InvitationLink = "/api/identity/invitations/{invitationId}/link";

    /// <summary>OAuth protected resource metadata (RFC 9728); append the resource path, e.g. <c>/mcp</c>.</summary>
    public const string ProtectedResourceMetadata = "/.well-known/oauth-protected-resource";

    /// <summary>Header naming the target company when the route has no <c>companyId</c>.</summary>
    public const string CompanyHeader = "X-Company-Id";

    /// <summary>Header carrying an optional correlation id (a GUID).</summary>
    public const string CorrelationHeader = "X-Correlation-Id";
}

/// <summary>What <c>GET /api/identity/me</c> returns.</summary>
/// <param name="Subject">The principal's id: a person, agent or service principal id. Never an email.</param>
/// <param name="Kind">The kind of principal.</param>
/// <param name="Tenant">The token's tenant.</param>
/// <param name="TenantSlug">The tenant's slug.</param>
/// <param name="OnBehalfOf">For an agent, the person it acts for; otherwise null.</param>
/// <param name="Name">Display name.</param>
/// <param name="Scopes">Scopes the token carries.</param>
/// <param name="AllCompanies">True when the principal's roles cover every company of the tenant.</param>
/// <param name="Companies">The companies the principal may work in when not all of them.</param>
/// <param name="ClientId">The OAuth client the token was issued to.</param>
/// <param name="AuthenticationMethods">How the person proved who they are at sign-in (the provider's <c>amr</c>, e.g. <c>pwd</c>, <c>mfa</c>); null or empty when nothing was proved.</param>
/// <param name="SignedInAt">When the person last signed in interactively (the token's <c>auth_time</c>, what step-up checks); null for an agent, a service client or a sign-in that did not report it.</param>
public sealed record IdentityMe(
    string Subject,
    [property: JsonConverter(typeof(JsonStringEnumConverter<ActorKind>))] ActorKind Kind,
    Guid Tenant,
    string TenantSlug,
    string? OnBehalfOf,
    string? Name,
    IReadOnlyList<string> Scopes,
    bool AllCompanies,
    IReadOnlyList<Guid> Companies,
    string? ClientId,
    IReadOnlyList<string>? AuthenticationMethods = null,
    DateTimeOffset? SignedInAt = null);
