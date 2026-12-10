using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace NewDay.Host.Tests.Identity;

/// <summary>
/// A user of the fake Entra ID: what its ID token says. Test data only.
/// </summary>
/// <param name="Email">The <c>email</c> claim; null for none.</param>
/// <param name="Name">The <c>name</c> claim.</param>
internal sealed record EntraUser(string? Email, string Name = "Mari Maasikas")
{
    /// <summary>The Entra tenant (directory) the user belongs to: the <c>tid</c> claim.</summary>
    public Guid TenantId { get; init; } = FakeEntra.ContosoTenant;

    /// <summary>The immutable object id: the <c>oid</c> claim, our subject.</summary>
    public Guid ObjectId { get; init; } = Guid.NewGuid();

    /// <summary>Whether the token has the optional claim <c>xms_edov</c> = true (email domain owner verified).</summary>
    public bool EmailDomainVerified { get; init; } = true;

    /// <summary>The <c>email_verified</c> claim; null leaves it out.</summary>
    public bool? EmailVerified { get; init; }

    /// <summary>The <c>amr</c> claim; null leaves it out.</summary>
    public IReadOnlyList<string>? Amr { get; init; }

    /// <summary>The <c>auth_time</c> claim (when the user last signed in at Entra); null leaves it out.</summary>
    public DateTimeOffset? AuthTime { get; init; }

    /// <summary>An <c>iss</c> other than the user's own tenant's, to test issuer validation; null for the right one.</summary>
    public string? IssuerOverride { get; init; }

    /// <summary>The account is disabled: the fake answers the authorization request as Entra does (AADSTS50057).</summary>
    public bool Disabled { get; init; }

    /// <summary>A <c>tid</c> claim other than <see cref="TenantId"/>; null for the right one.</summary>
    public string? TenantClaimOverride { get; init; }

    /// <summary>An <c>aud</c> other than the app's client id; null for the right one.</summary>
    public string? AudienceOverride { get; init; }

    /// <summary>The <c>nonce</c> claim instead of the one the request sent; "" leaves the claim out; null sends the right one.</summary>
    public string? NonceOverride { get; init; }

    /// <summary>Shifts <c>iat</c>, <c>nbf</c> and <c>exp</c> (lifetime one hour): -2 h is expired, +1 h is not yet valid.</summary>
    public TimeSpan TimeShift { get; init; }

    /// <summary>Signs the ID token with a key the discovery document does not publish.</summary>
    public bool SignedByUnknownKey { get; init; }

    /// <summary>An unsigned ID token (<c>alg</c> = <c>none</c>); review of PR #261.</summary>
    public bool Unsigned { get; init; }

    /// <summary>A second audience besides the app's client id, without <c>azp</c>; review of PR #261.</summary>
    public string? ExtraAudience { get; init; }

    /// <summary>The issuer our token service must record for this user.</summary>
    public string Issuer => IssuerOverride ?? FakeEntra.IssuerOf(TenantId);
}

/// <summary>Where the fake sends the browser back after sign-in: a GET with a query, or a form post.</summary>
/// <param name="RedirectUri">The client's redirect URI.</param>
/// <param name="FormPost">True for <c>response_mode=form_post</c>.</param>
/// <param name="Fields">The response parameters (code, state).</param>
internal sealed record EntraCallback(Uri RedirectUri, bool FormPost, IReadOnlyList<KeyValuePair<string, string>> Fields)
{
    /// <summary>The callback as a GET URL (for the query response mode).</summary>
    public string Url => QueryHelpers.AddQueryString(RedirectUri.PathAndQuery, Fields.Select(f => KeyValuePair.Create(f.Key, (string?)f.Value)));
}

/// <summary>A token request the fake received, for assertions on client authentication.</summary>
/// <param name="Form">The form fields.</param>
/// <param name="Authorization">The Authorization header, or null.</param>
internal sealed record EntraTokenRequest(IReadOnlyDictionary<string, string> Form, AuthenticationHeaderValue? Authorization);

/// <summary>
/// An in-process stand-in for Entra ID's multi-tenant ("organizations") v2.0 endpoint, as far as an OpenID
/// Connect relying party sees it: the discovery document (issuer template <c>{tenantid}</c>, as Entra
/// publishes it), signing keys, the authorization endpoint (driven by the test, <see cref="Authorize"/>), the
/// token endpoint (authorization code with optional PKCE; client secret or <c>private_key_jwt</c>) and
/// userinfo. ID tokens are RS256 JWTs with Entra's claims: <c>iss</c> per tenant, <c>tid</c>, <c>oid</c>,
/// <c>email</c>, optional <c>xms_edov</c>, <c>email_verified</c> and <c>amr</c>. Never real Entra.
/// </summary>
internal sealed class FakeEntra : IDisposable
{
    public const string Host = "login.fake-entra.test";

    /// <summary>The authority the host is configured with.</summary>
    public static readonly Uri Authority = new($"https://{Host}/organizations/v2.0");

    /// <summary>The client (application) id of the app registration in these tests.</summary>
    public const string ClientId = "6f4f1c2a-0000-4000-8000-00000000e1d1";

    /// <summary>The client secret in these tests. Test only, never a real secret.</summary>
    public const string ClientSecret = "test-only-entra-client-secret-4c1d";

    /// <summary>The directory most test users come from.</summary>
    public static readonly Guid ContosoTenant = new("c0000000-0000-4000-8000-0000000000c1");

    /// <summary>Another directory.</summary>
    public static readonly Guid FabrikamTenant = new("f0000000-0000-4000-8000-0000000000f1");

    /// <summary>A directory the host does not allow (not in <c>Identity:Entra:AllowedTenants</c> in these tests).</summary>
    public static readonly Guid NorthwindTenant = new("a0000000-0000-4000-8000-0000000000a1");

    public const string TokenEndpoint = $"https://{Host}/organizations/oauth2/v2.0/token";

    private const string KeyId = "fake-entra-signing-key";

    private readonly RSA _key = RSA.Create(2048);
    private readonly RSA _unknownKey = RSA.Create(2048);
    private readonly ConcurrentDictionary<string, IssuedCode> _codes = new(StringComparer.Ordinal);

    /// <summary>When set, the token endpoint accepts only a <c>private_key_jwt</c> client assertion signed with this certificate.</summary>
    public X509Certificate2? ClientCertificate { get; init; }

    /// <summary>Every token request, in order.</summary>
    public ConcurrentQueue<EntraTokenRequest> TokenRequests { get; } = new();

    /// <summary>Every ID token the token endpoint issued, in order.</summary>
    public ConcurrentQueue<string> IssuedIdTokens { get; } = new();

    /// <summary>When set, the token endpoint answers with this ID token instead of a fresh one (a replayed token).</summary>
    public string? ReplayIdToken { get; set; }

    /// <summary>The query parameters of the last authorization request.</summary>
    public IReadOnlyDictionary<string, string> LastAuthorizeQuery { get; private set; } = new Dictionary<string, string>();

    /// <summary>How many times a browser was sent to the authorization endpoint.</summary>
    public int AuthorizeCount => _authorizeCount;

    private int _authorizeCount;

    public void Dispose()
    {
        _key.Dispose();
        _unknownKey.Dispose();
    }

    /// <summary>The issuer of a directory, as in its tokens.</summary>
    public static string IssuerOf(Guid tenant) => $"https://{Host}/{tenant:D}/v2.0";

    /// <summary>A handler for the host's named backchannel client; a new one each time (the factory disposes them).</summary>
    public HttpMessageHandler CreateHandler() => new Handler(this);

    /// <summary>
    /// The browser arrived at the authorization endpoint with <paramref name="authorizeUrl"/>: the user signs in
    /// (and consents) and the browser is sent back to the client with a code.
    /// </summary>
    public EntraCallback Authorize(Uri authorizeUrl, EntraUser user)
    {
        ArgumentNullException.ThrowIfNull(authorizeUrl);
        ArgumentNullException.ThrowIfNull(user);
        Interlocked.Increment(ref _authorizeCount);
        Expect(authorizeUrl.Host == Host && authorizeUrl.AbsolutePath == "/organizations/oauth2/v2.0/authorize",
            $"The browser must be sent to the discovered authorization endpoint; got {authorizeUrl}");
        var query = QueryHelpers.ParseQuery(authorizeUrl.Query);
        LastAuthorizeQuery = query.ToDictionary(p => p.Key, p => p.Value.ToString(), StringComparer.Ordinal);
        string? Param(string name) => query.TryGetValue(name, out var v) ? v.ToString() : null;

        Expect(Param("client_id") == ClientId, $"client_id must be the configured app ({ClientId}); got {Param("client_id")}");
        Expect(Param("response_type") == "code", $"The fake supports the authorization code flow (response_type=code); got {Param("response_type")}");
        Expect((Param("scope") ?? "").Split(' ').Contains("openid"), $"The scope must include openid; got {Param("scope")}");
        var redirect = Param("redirect_uri") is { } r && Uri.TryCreate(r, UriKind.Absolute, out var uri)
            ? uri
            : throw new InvalidOperationException("The authorization request needs an absolute redirect_uri.");
        Expect(redirect.AbsolutePath == NewDay.Host.Identity.IdentityPaths.EntraCallback,
            $"The redirect URI must be the token service's Entra callback {NewDay.Host.Identity.IdentityPaths.EntraCallback}; got {redirect}");
        var method = Param("code_challenge_method");
        Expect(Param("code_challenge") is null || method == "S256", $"PKCE must use S256; got {method}");

        if (user.Disabled)
        {
            var refused = new List<KeyValuePair<string, string>>
            {
                new("error", "access_denied"),
                new("error_description", "AADSTS50057: The user account is disabled."),
            };
            if (Param("state") is { } refusedState)
            {
                refused.Add(new("state", refusedState));
            }

            return new EntraCallback(redirect, Param("response_mode") == "form_post", refused);
        }

        var code = Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(24));
        _codes[code] = new IssuedCode(user, redirect.AbsoluteUri, Param("nonce"), Param("code_challenge"));

        var fields = new List<KeyValuePair<string, string>> { new("code", code) };
        if (Param("state") is { } state)
        {
            fields.Add(new("state", state));
        }

        fields.Add(new("session_state", Guid.NewGuid().ToString("D")));
        return new EntraCallback(redirect, Param("response_mode") == "form_post", fields);
    }

    private async Task<HttpResponseMessage> HandleAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var uri = request.RequestUri!;
        if (uri.Host != Host)
        {
            return Text(HttpStatusCode.NotFound, $"The fake Entra does not serve {uri}");
        }

        return (request.Method.Method, uri.AbsolutePath) switch
        {
            ("GET", "/organizations/v2.0/.well-known/openid-configuration") => Json(Discovery()),
            ("GET", "/organizations/discovery/v2.0/keys") => Json(Keys()),
            ("POST", "/organizations/oauth2/v2.0/token") => await TokenAsync(request, cancellationToken).ConfigureAwait(false),
            ("GET", "/oidc/userinfo") => UserInfo(request),
            _ => Text(HttpStatusCode.NotFound, $"The fake Entra does not serve {request.Method} {uri.AbsolutePath}"),
        };
    }

    private static JsonObject Discovery() => new()
    {
        ["token_endpoint"] = TokenEndpoint,
        ["token_endpoint_auth_methods_supported"] = new JsonArray("client_secret_post", "private_key_jwt", "client_secret_basic"),
        ["jwks_uri"] = $"https://{Host}/organizations/discovery/v2.0/keys",
        ["response_modes_supported"] = new JsonArray("query", "fragment", "form_post"),
        ["subject_types_supported"] = new JsonArray("pairwise"),
        ["id_token_signing_alg_values_supported"] = new JsonArray("RS256"),
        ["response_types_supported"] = new JsonArray("code", "id_token", "code id_token", "id_token token"),
        ["scopes_supported"] = new JsonArray("openid", "profile", "email", "offline_access"),
        // As Entra publishes it for "organizations": a template, so every directory has its own issuer.
        ["issuer"] = $"https://{Host}/{{tenantid}}/v2.0",
        ["request_uri_parameter_supported"] = false,
        ["userinfo_endpoint"] = $"https://{Host}/oidc/userinfo",
        ["authorization_endpoint"] = $"https://{Host}/organizations/oauth2/v2.0/authorize",
        ["end_session_endpoint"] = $"https://{Host}/organizations/oauth2/v2.0/logout",
        ["http_logout_supported"] = true,
        ["frontchannel_logout_supported"] = true,
        ["claims_supported"] = new JsonArray("sub", "iss", "aud", "exp", "iat", "auth_time", "acr", "nonce", "preferred_username", "name", "tid", "ver", "at_hash", "c_hash", "email"),
        ["tenant_region_scope"] = null,
        ["cloud_instance_name"] = "fake-entra.test",
    };

    private JsonObject Keys()
    {
        var parameters = _key.ExportParameters(false);
        return new JsonObject
        {
            ["keys"] = new JsonArray(new JsonObject
            {
                ["kty"] = "RSA",
                ["use"] = "sig",
                ["kid"] = KeyId,
                ["n"] = Base64UrlEncoder.Encode(parameters.Modulus),
                ["e"] = Base64UrlEncoder.Encode(parameters.Exponent),
                ["issuer"] = $"https://{Host}/{{tenantid}}/v2.0",
            }),
        };
    }

    private async Task<HttpResponseMessage> TokenAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        var form = QueryHelpers.ParseQuery(body).ToDictionary(p => p.Key, p => p.Value.ToString(), StringComparer.Ordinal);
        TokenRequests.Enqueue(new EntraTokenRequest(form, request.Headers.Authorization));
        string? Field(string name) => form.TryGetValue(name, out var v) ? v : null;

        if (!await AuthenticatesAsync(form, request.Headers.Authorization).ConfigureAwait(false))
        {
            return Error("invalid_client", "AADSTS7000215: Invalid client secret or assertion provided.");
        }

        if (Field("grant_type") != "authorization_code")
        {
            return Error("unsupported_grant_type", "The fake supports authorization_code only.");
        }

        if (Field("code") is not { } code || !_codes.TryRemove(code, out var issued))
        {
            return Error("invalid_grant", "AADSTS70008: The provided authorization code has expired or was already used.");
        }

        if (Field("redirect_uri") != issued.RedirectUri)
        {
            return Error("invalid_grant", "AADSTS50148: The redirect_uri does not match the one of the authorization request.");
        }

        if (issued.CodeChallenge is { } challenge)
        {
            var verifier = Field("code_verifier") ?? "";
            if (Base64UrlEncoder.Encode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))) != challenge)
            {
                return Error("invalid_grant", "AADSTS501481: The code_verifier does not match the code_challenge.");
            }
        }

        var idToken = ReplayIdToken ?? IdToken(issued.User, issued.Nonce);
        IssuedIdTokens.Enqueue(idToken);
        return Json(new JsonObject
        {
            ["token_type"] = "Bearer",
            ["scope"] = "openid profile email",
            ["expires_in"] = 3599,
            ["ext_expires_in"] = 3599,
            ["access_token"] = "fake-entra-access." + Base64UrlEncoder.Encode(Encoding.UTF8.GetBytes(issued.User.ObjectId.ToString("D"))),
            ["id_token"] = idToken,
        });
    }

    private async Task<bool> AuthenticatesAsync(Dictionary<string, string> form, AuthenticationHeaderValue? authorization)
    {
        if (ClientCertificate is { } certificate)
        {
            if (form.GetValueOrDefault("client_assertion_type") != "urn:ietf:params:oauth:client-assertion-type:jwt-bearer"
                || form.GetValueOrDefault("client_assertion") is not { } assertion)
            {
                return false;
            }

            var result = await new JsonWebTokenHandler().ValidateTokenAsync(assertion, new TokenValidationParameters
            {
                ValidIssuer = ClientId,
                ValidAudiences = [TokenEndpoint, $"https://{Host}/organizations/v2.0", $"https://{Host}/organizations/oauth2/v2.0/token/"],
                IssuerSigningKey = new X509SecurityKey(certificate),
                ValidateLifetime = true,
            }).ConfigureAwait(false);
            return result.IsValid && result.ClaimsIdentity.FindFirst("sub")?.Value == ClientId;
        }

        if (form.TryGetValue("client_secret", out var secret))
        {
            return form.GetValueOrDefault("client_id") == ClientId && secret == ClientSecret;
        }

        if (authorization is { Scheme: "Basic", Parameter: { } parameter })
        {
            var pair = Encoding.UTF8.GetString(Convert.FromBase64String(parameter)).Split(':', 2);
            return pair.Length == 2 && Uri.UnescapeDataString(pair[0]) == ClientId && Uri.UnescapeDataString(pair[1]) == ClientSecret;
        }

        return false;
    }

    private string IdToken(EntraUser user, string? nonce)
    {
        var now = DateTime.UtcNow + user.TimeShift;
        var claims = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["aud"] = user.ExtraAudience is { } extra ? new[] { user.AudienceOverride ?? ClientId, extra } : user.AudienceOverride ?? ClientId,
            ["iss"] = user.Issuer,
            ["tid"] = user.TenantClaimOverride ?? user.TenantId.ToString("D"),
            ["oid"] = user.ObjectId.ToString("D"),
            // Pairwise per app, not the object id (as Entra does).
            ["sub"] = Base64UrlEncoder.Encode(SHA256.HashData(Encoding.UTF8.GetBytes(ClientId + user.ObjectId.ToString("D")))),
            ["name"] = user.Name,
            ["preferred_username"] = user.Email ?? user.ObjectId.ToString("N") + "@" + Host,
            ["ver"] = "2.0",
            ["uti"] = Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(12)),
        };
        if (user.Email is { } email)
        {
            claims["email"] = email;
        }

        if ((user.NonceOverride ?? nonce) is { Length: > 0 } sentNonce)
        {
            claims["nonce"] = sentNonce;
        }

        if (user.EmailDomainVerified)
        {
            claims["xms_edov"] = true;
        }

        if (user.EmailVerified is { } verified)
        {
            claims["email_verified"] = verified;
        }

        if (user.Amr is { } amr)
        {
            claims["amr"] = amr.ToArray();
        }

        if (user.AuthTime is { } authTime)
        {
            claims["auth_time"] = authTime.ToUnixTimeSeconds();
        }

        return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Claims = claims,
            IssuedAt = now,
            NotBefore = now.AddMinutes(-1),
            Expires = now.AddHours(1),
            SigningCredentials = user.Unsigned ? null
                : user.SignedByUnknownKey
                ? new SigningCredentials(new RsaSecurityKey(_unknownKey) { KeyId = KeyId }, SecurityAlgorithms.RsaSha256)
                : new SigningCredentials(new RsaSecurityKey(_key) { KeyId = KeyId }, SecurityAlgorithms.RsaSha256),
        });
    }

    private static HttpResponseMessage UserInfo(HttpRequestMessage request)
    {
        if (request.Headers.Authorization is not { Scheme: "Bearer", Parameter: { } token } || !token.StartsWith("fake-entra-access.", StringComparison.Ordinal))
        {
            return Text(HttpStatusCode.Unauthorized, "A bearer access token from the fake is required.");
        }

        var oid = Encoding.UTF8.GetString(Base64UrlEncoder.DecodeBytes(token["fake-entra-access.".Length..]));
        return Json(new JsonObject { ["sub"] = oid });
    }

    private static HttpResponseMessage Json(JsonNode body) => new(HttpStatusCode.OK)
    {
        Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
    };

    private static HttpResponseMessage Error(string error, string description) => new(HttpStatusCode.BadRequest)
    {
        Content = new StringContent(JsonSerializer.Serialize(new { error, error_description = description }), Encoding.UTF8, "application/json"),
    };

    private static HttpResponseMessage Text(HttpStatusCode status, string text) => new(status) { Content = new StringContent(text) };

    private static void Expect(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException("Fake Entra: " + message);
        }
    }

    private sealed record IssuedCode(EntraUser User, string RedirectUri, string? Nonce, string? CodeChallenge);

    private sealed class Handler(FakeEntra fake) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            fake.HandleAsync(request, cancellationToken);
    }
}
