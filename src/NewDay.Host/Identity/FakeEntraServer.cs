using System.Collections.Concurrent;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Primitives;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace NewDay.Host.Identity;

/// <summary>
/// The local fake Entra ID (<see cref="FakeEntraOptions"/>, spec section 7): multi-tenant like Entra's
/// "organizations" endpoint, served by the host itself under <see cref="IdentityPaths.FakeEntra"/> in Development and
/// Testing only. Discovery per directory (issuer <c>{origin}/_fake-entra/{tid}/v2.0</c>) and for <c>organizations</c>
/// (the <c>{tenantid}</c> template), signing keys, an authorization page listing the configured users, and a token
/// endpoint (single-use code, PKCE S256, client secret) issuing RS256 ID tokens with Entra's claims. The signing key and
/// the client secret are made at every start, so nothing it issues is valid in another process. The token service's
/// backchannel reaches it in-process (<see cref="CreateHandler"/>), so it needs no network, not even to itself.
/// </summary>
internal sealed class FakeEntraServer : IDisposable
{
    /// <summary>The client id the token service uses towards the fake when no real app registration is configured.</summary>
    public const string LocalClientId = "newday-local-fake-entra";

    /// <summary>The fake's authorization endpoint, relative to the host.</summary>
    public const string AuthorizePath = IdentityPaths.FakeEntra + "/organizations/oauth2/v2.0/authorize";

    private const string TokenPath = IdentityPaths.FakeEntra + "/organizations/oauth2/v2.0/token";
    private const string KeysPath = IdentityPaths.FakeEntra + "/organizations/discovery/v2.0/keys";
    private const string Organizations = "organizations";
    private static readonly TimeSpan CodeLifetime = TimeSpan.FromMinutes(5);

    private readonly RSA _key = RSA.Create(2048);
    private readonly string _keyId = "local-" + Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(9));
    private readonly ConcurrentDictionary<string, IssuedCode> _codes = new(StringComparer.Ordinal);
    private readonly Directory[] _directories;
    private readonly TimeProvider _time;

    public FakeEntraServer(FakeEntraOptions options, Uri origin, string clientId, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(origin);
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _directories = options.Tenants
            .Select(t => new Directory(t.Id, t.Name, t.Users.Select(u => new User(u.ObjectId, u.Email, u.Name, u.EmailVerified, [.. u.Amr], u.Disabled)).ToArray()))
            .ToArray();
        if (_directories.Length == 0 || _directories.Any(d => d.Id == Guid.Empty) || _directories.GroupBy(d => d.Id).Any(g => g.Count() > 1))
        {
            throw new InvalidOperationException("Identity:Entra:Fake needs at least one tenant, each with its own non-empty Id.");
        }

        Origin = origin.AbsoluteUri.TrimEnd('/');
        ClientId = clientId;
        ClientSecret = Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(32));
    }

    /// <summary>The origin the backchannel uses (and so the one in the issuers of the tokens the token service redeems).</summary>
    public string Origin { get; }

    /// <summary>The client id the fake accepts.</summary>
    public string ClientId { get; }

    /// <summary>The client secret the fake accepts; new at every start.</summary>
    public string ClientSecret { get; }

    /// <summary>The authority the token service reads discovery from: the multi-tenant "organizations" endpoint.</summary>
    public Uri Authority => new($"{Origin}{IdentityPaths.FakeEntra}/{Organizations}/v2.0");

    /// <summary>The fake's directory ids.</summary>
    public IReadOnlyList<Guid> TenantIds => [.. _directories.Select(d => d.Id)];

    public void Dispose() => _key.Dispose();

    /// <summary>A handler for the token service's backchannel client: serves discovery, keys and the token endpoint in-process.</summary>
    public HttpMessageHandler CreateHandler() => new Backchannel(this);

    /// <summary>Maps the fake's endpoints on the host.</summary>
    public void Map(IEndpointRouteBuilder app)
    {
        app.MapGet(IdentityPaths.FakeEntra + "/{directory}/v2.0/.well-known/openid-configuration", (HttpContext http, string directory) =>
            Discovery(OriginOf(http), directory) is { } document ? Results.Content(document.ToJsonString(), "application/json") : Results.NotFound());
        app.MapGet(KeysPath, () => Results.Content(Keys().ToJsonString(), "application/json"));
        app.MapGet(AuthorizePath, (HttpContext http) => AuthorizePage(http, http.Request.Query));
        // Typed as Func<..., Task<IResult>>: a lambda of HttpContext alone returning a Task would bind as a RequestDelegate and drop its result.
        app.MapPost(AuthorizePath, (Func<HttpContext, Task<IResult>>)(async http => Pick(http, await http.Request.ReadFormAsync(http.RequestAborted).ConfigureAwait(false))));
        app.MapPost(TokenPath, (Func<HttpContext, Task<IResult>>)(async http =>
        {
            var form = await http.Request.ReadFormAsync(http.RequestAborted).ConfigureAwait(false);
            var (status, body) = Token(OriginOf(http), form.ToDictionary(f => f.Key, f => f.Value.ToString(), StringComparer.Ordinal), http.Request.Headers.Authorization.ToString());
            return Results.Content(body.ToJsonString(), "application/json", statusCode: (int)status);
        }));
    }

    // ---- discovery and keys ---------------------------------------------------------------------------

    private JsonObject? Discovery(string origin, string directory)
    {
        string issuer;
        if (string.Equals(directory, Organizations, StringComparison.Ordinal))
        {
            issuer = $"{origin}{IdentityPaths.FakeEntra}/{{tenantid}}/v2.0";
        }
        else if (Guid.TryParse(directory, out var id) && _directories.Any(d => d.Id == id))
        {
            issuer = IssuerOf(origin, id);
        }
        else
        {
            return null;
        }

        return new JsonObject
        {
            ["issuer"] = issuer,
            ["authorization_endpoint"] = origin + AuthorizePath,
            ["token_endpoint"] = origin + TokenPath,
            ["jwks_uri"] = origin + KeysPath,
            ["response_types_supported"] = new JsonArray("code"),
            ["response_modes_supported"] = new JsonArray("query", "form_post"),
            ["subject_types_supported"] = new JsonArray("pairwise"),
            ["id_token_signing_alg_values_supported"] = new JsonArray("RS256"),
            ["token_endpoint_auth_methods_supported"] = new JsonArray("client_secret_post", "client_secret_basic"),
            ["code_challenge_methods_supported"] = new JsonArray("S256"),
            ["scopes_supported"] = new JsonArray("openid", "profile", "email"),
            ["claims_supported"] = new JsonArray("sub", "iss", "aud", "exp", "iat", "nbf", "nonce", "name", "tid", "oid", "email", "xms_edov", "amr"),
        };
    }

    private JsonObject Keys()
    {
        var parameters = _key.ExportParameters(false);
        return new JsonObject
        {
            ["keys"] = new JsonArray(new JsonObject
            {
                ["kty"] = "RSA",
                ["use"] = "sig",
                ["alg"] = "RS256",
                ["kid"] = _keyId,
                ["n"] = Base64UrlEncoder.Encode(parameters.Modulus),
                ["e"] = Base64UrlEncoder.Encode(parameters.Exponent),
            }),
        };
    }

    private static string IssuerOf(string origin, Guid tenant) => $"{origin}{IdentityPaths.FakeEntra}/{tenant:D}/v2.0";

    // ---- the authorization endpoint (browser) ---------------------------------------------------------

    private IResult AuthorizePage(HttpContext http, IQueryCollection query)
    {
        var request = Parameters(query.Select(p => KeyValuePair.Create(p.Key, p.Value)));
        if (CheckRequest(http, request) is { } refused)
        {
            return refused;
        }

        var html = new StringBuilder();
        html.Append("<!DOCTYPE html><html lang=\"en\"><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width\">")
            .Append("<title>Fake Entra ID (local)</title><style>body{font-family:system-ui,sans-serif;max-width:32rem;margin:4rem auto;padding:0 1rem}")
            .Append("button{display:block;width:100%;margin:.5rem 0;padding:.6rem;font-size:1rem;cursor:pointer}.note{color:#59636e;font-size:.875rem}</style></head><body>")
            .Append("<h1>Pick an account</h1><p class=\"note\">Local fake Entra ID for development and tests. Not Microsoft.</p>");
        foreach (var directory in _directories)
        {
            html.Append("<h2>").Append(Encode(directory.Name)).Append("</h2>");
            foreach (var user in directory.Users)
            {
                html.Append("<form method=\"post\" action=\"").Append(Encode(AuthorizePath)).Append("\">");
                foreach (var (name, value) in request)
                {
                    Hidden(html, name, value);
                }

                Hidden(html, "user", $"{directory.Id:D}:{user.ObjectId:D}");
                html.Append("<button type=\"submit\">").Append(Encode(user.Email ?? user.Name)).Append(" (").Append(Encode(user.Name)).Append(')')
                    .Append(user.Disabled ? " (disabled)" : "").Append("</button></form>");
            }
        }

        return Results.Content(html.Append("</body></html>").ToString(), "text/html; charset=utf-8");
    }

    private IResult Pick(HttpContext http, IFormCollection form)
    {
        var request = Parameters(form.Where(f => f.Key != "user").Select(f => KeyValuePair.Create(f.Key, f.Value)));
        if (CheckRequest(http, request) is { } refused)
        {
            return refused;
        }

        var picked = form["user"].ToString().Split(':', 2);
        var directory = picked.Length == 2 && Guid.TryParse(picked[0], out var tid) ? _directories.FirstOrDefault(d => d.Id == tid) : null;
        var user = directory is not null && Guid.TryParse(picked[1], out var oid) ? directory.Users.FirstOrDefault(u => u.ObjectId == oid) : null;
        if (directory is null || user is null)
        {
            return Results.BadRequest("Unknown user.");
        }

        var redirect = request.GetValueOrDefault("redirect_uri")!;
        var answer = new List<KeyValuePair<string, string>>();
        if (user.Disabled)
        {
            answer.Add(new("error", "access_denied"));
            answer.Add(new("error_description", "AADSTS50057: The user account is disabled."));
        }
        else
        {
            var code = Base64UrlEncoder.Encode(RandomNumberGenerator.GetBytes(24));
            _codes[code] = new IssuedCode(directory.Id, user, redirect, request.GetValueOrDefault("nonce"), request.GetValueOrDefault("code_challenge"), _time.GetUtcNow() + CodeLifetime);
            answer.Add(new("code", code));
        }

        if (request.GetValueOrDefault("state") is { } state)
        {
            answer.Add(new("state", state));
        }

        if (!string.Equals(request.GetValueOrDefault("response_mode"), "form_post", StringComparison.Ordinal))
        {
            return Results.Redirect(QueryHelpers.AddQueryString(redirect, answer.Select(a => KeyValuePair.Create(a.Key, (string?)a.Value))));
        }

        var html = new StringBuilder("<!DOCTYPE html><html lang=\"en\"><head><meta charset=\"utf-8\"><title>Signing in</title></head><body>");
        html.Append("<form method=\"post\" action=\"").Append(Encode(redirect)).Append("\">");
        foreach (var (name, value) in answer)
        {
            Hidden(html, name, value);
        }

        html.Append("<noscript><button type=\"submit\">Continue</button></noscript></form><script>document.forms[0].submit();</script></body></html>");
        return Results.Content(html.ToString(), "text/html; charset=utf-8");
    }

    /// <summary>Only this app, only the code flow, and only back to this host's Entra callback (no open redirect).</summary>
    private IResult? CheckRequest(HttpContext http, IReadOnlyDictionary<string, string> request)
    {
        if (!string.Equals(request.GetValueOrDefault("client_id"), ClientId, StringComparison.Ordinal)
            || !string.Equals(request.GetValueOrDefault("response_type"), "code", StringComparison.Ordinal))
        {
            return Results.BadRequest("The fake Entra ID serves only the token service's authorization code requests.");
        }

        if (!Uri.TryCreate(request.GetValueOrDefault("redirect_uri"), UriKind.Absolute, out var redirect)
            || !string.Equals(redirect.AbsolutePath, http.Request.PathBase + IdentityPaths.EntraCallback, StringComparison.Ordinal)
            || !string.Equals(redirect.Authority, http.Request.Host.Value, StringComparison.OrdinalIgnoreCase))
        {
            return Results.BadRequest("The redirect URI must be this host's Entra callback.");
        }

        if (request.GetValueOrDefault("code_challenge") is not null && request.GetValueOrDefault("code_challenge_method") != "S256")
        {
            return Results.BadRequest("PKCE must use S256.");
        }

        return null;
    }

    private static Dictionary<string, string> Parameters(IEnumerable<KeyValuePair<string, StringValues>> values) =>
        values.Where(v => v.Key is not "__RequestVerificationToken").ToDictionary(v => v.Key, v => v.Value.ToString(), StringComparer.Ordinal);

    // ---- the token endpoint (backchannel) ---------------------------------------------------------------

    private (HttpStatusCode Status, JsonObject Body) Token(string origin, IReadOnlyDictionary<string, string> form, string? authorization)
    {
        if (!Authenticates(form, authorization))
        {
            return Error("invalid_client", "AADSTS7000215: Invalid client secret provided.");
        }

        if (form.GetValueOrDefault("grant_type") != "authorization_code")
        {
            return Error("unsupported_grant_type", "The fake supports authorization_code only.");
        }

        if (form.GetValueOrDefault("code") is not { } code || !_codes.TryRemove(code, out var issued) || issued.ExpiresAt < _time.GetUtcNow())
        {
            return Error("invalid_grant", "AADSTS70008: The provided authorization code has expired or was already used.");
        }

        if (form.GetValueOrDefault("redirect_uri") != issued.RedirectUri)
        {
            return Error("invalid_grant", "AADSTS50148: The redirect_uri does not match the one of the authorization request.");
        }

        if (issued.CodeChallenge is { } challenge
            && Base64UrlEncoder.Encode(SHA256.HashData(Encoding.ASCII.GetBytes(form.GetValueOrDefault("code_verifier") ?? ""))) != challenge)
        {
            return Error("invalid_grant", "AADSTS501481: The code_verifier does not match the code_challenge.");
        }

        return (HttpStatusCode.OK, new JsonObject
        {
            ["token_type"] = "Bearer",
            ["scope"] = "openid profile email",
            ["expires_in"] = 3599,
            ["id_token"] = IdToken(origin, issued),
        });
    }

    private bool Authenticates(IReadOnlyDictionary<string, string> form, string? authorization)
    {
        string? id = null, secret = null;
        if (form.TryGetValue("client_secret", out var posted))
        {
            (id, secret) = (form.GetValueOrDefault("client_id"), posted);
        }
        else if (authorization is { Length: > 6 } header && header.StartsWith("Basic ", StringComparison.Ordinal))
        {
            try
            {
                var pair = Encoding.UTF8.GetString(Convert.FromBase64String(header[6..])).Split(':', 2);
                (id, secret) = pair.Length == 2 ? (Uri.UnescapeDataString(pair[0]), Uri.UnescapeDataString(pair[1])) : (null, null);
            }
            catch (FormatException)
            {
                return false;
            }
        }

        return id == ClientId
            && secret is not null
            && CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(secret), Encoding.UTF8.GetBytes(ClientSecret));
    }

    private string IdToken(string origin, IssuedCode issued)
    {
        var now = _time.GetUtcNow().UtcDateTime;
        var user = issued.User;
        var claims = new Dictionary<string, object>(StringComparer.Ordinal)
        {
            ["aud"] = ClientId,
            ["iss"] = IssuerOf(origin, issued.Tenant),
            ["tid"] = issued.Tenant.ToString("D"),
            ["oid"] = user.ObjectId.ToString("D"),
            // Pairwise per app, as Entra's sub is: never used as the identity (that is issuer and oid).
            ["sub"] = Base64UrlEncoder.Encode(SHA256.HashData(Encoding.UTF8.GetBytes(ClientId + user.ObjectId.ToString("D")))),
            ["name"] = user.Name,
            ["ver"] = "2.0",
        };
        if (user.Email is { Length: > 0 } email)
        {
            claims["email"] = email;
            claims["preferred_username"] = email;
            if (user.EmailVerified)
            {
                claims["xms_edov"] = true;
            }
        }

        if (issued.Nonce is { Length: > 0 } nonce)
        {
            claims["nonce"] = nonce;
        }

        if (user.Amr.Count > 0)
        {
            claims["amr"] = user.Amr.ToArray();
        }

        return new JsonWebTokenHandler { SetDefaultTimesOnTokenCreation = false }.CreateToken(new SecurityTokenDescriptor
        {
            Claims = claims,
            IssuedAt = now,
            NotBefore = now,
            Expires = now.AddHours(1),
            SigningCredentials = new SigningCredentials(new RsaSecurityKey(_key) { KeyId = _keyId }, SecurityAlgorithms.RsaSha256),
        });
    }

    private static (HttpStatusCode, JsonObject) Error(string error, string description) =>
        (HttpStatusCode.BadRequest, new JsonObject { ["error"] = error, ["error_description"] = description });

    // ---- helpers ------------------------------------------------------------------------------------------

    private static string OriginOf(HttpContext http) => $"{http.Request.Scheme}://{http.Request.Host}{http.Request.PathBase}";

    private static void Hidden(StringBuilder html, string name, string value) =>
        html.Append("<input type=\"hidden\" name=\"").Append(Encode(name)).Append("\" value=\"").Append(Encode(value)).Append("\">");

    private static string Encode(string value) => HtmlEncoder.Default.Encode(value);

    private sealed record Directory(Guid Id, string Name, IReadOnlyList<User> Users);

    private sealed record User(Guid ObjectId, string? Email, string Name, bool EmailVerified, IReadOnlyList<string> Amr, bool Disabled);

    private sealed record IssuedCode(Guid Tenant, User User, string RedirectUri, string? Nonce, string? CodeChallenge, DateTimeOffset ExpiresAt);

    /// <summary>The backchannel in-process: discovery, keys and the token endpoint, at the origin of the request URI.</summary>
    private sealed class Backchannel(FakeEntraServer fake) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var uri = request.RequestUri ?? throw new InvalidOperationException("A request without a URI.");
            var origin = uri.GetLeftPart(UriPartial.Authority);
            var path = uri.AbsolutePath;
            const string discoverySuffix = "/v2.0/.well-known/openid-configuration";
            if (request.Method == HttpMethod.Get && path.StartsWith(IdentityPaths.FakeEntra + "/", StringComparison.Ordinal) && path.EndsWith(discoverySuffix, StringComparison.Ordinal))
            {
                var directory = path[(IdentityPaths.FakeEntra.Length + 1)..^discoverySuffix.Length];
                return fake.Discovery(origin, directory) is { } document ? Json(HttpStatusCode.OK, document) : new HttpResponseMessage(HttpStatusCode.NotFound);
            }

            if (request.Method == HttpMethod.Get && path == KeysPath)
            {
                return Json(HttpStatusCode.OK, fake.Keys());
            }

            if (request.Method == HttpMethod.Post && path == TokenPath)
            {
                var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                var form = QueryHelpers.ParseQuery(body).ToDictionary(p => p.Key, p => p.Value.ToString(), StringComparer.Ordinal);
                var (status, answer) = fake.Token(origin, form, request.Headers.Authorization?.ToString());
                return Json(status, answer);
            }

            return new HttpResponseMessage(HttpStatusCode.NotFound) { Content = new StringContent($"The local fake Entra ID does not serve {request.Method} {path}.") };
        }

        private static HttpResponseMessage Json(HttpStatusCode status, JsonNode body) => new(status)
        {
            Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"),
        };
    }
}
