using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using NewDay.Host.Identity;

namespace NewDay.DemoData.Tests;

/// <summary>
/// A handler in front of the TestServer that lets bearer tokens expire (docs/specs/demo-data.md 1.4, E17, DD125, DD126):
/// a request carrying a token that has already been forwarded <c>uses</c> times, or that <see cref="ExpireAll"/> or the
/// trigger of <see cref="ExpireWhen"/> marked expired, is answered 401 with <c>WWW-Authenticate: Bearer
/// error="invalid_token"</c> without reaching the server, as the server answers an expired token. Requests without a bearer
/// token (the token service's <c>POST /connect/token</c>) are always forwarded, so a token the server issues on refresh is
/// a new token, accepted until it too reaches the count. Records every request in arrival order, with the bearer token,
/// the plan id of a <c>POST /plans</c>, and the form and answer of a token request. Put it inside a <see cref="Proxy"/>:
/// the proxy has already rewritten the address.
/// </summary>
internal sealed class ExpiringTokens(HttpMessageHandler inner, int? uses) : DelegatingHandler(inner)
{
    private readonly Lock _gate = new();
    private readonly List<TokenLogEntry> _log = [];
    private readonly Dictionary<string, int> _uses = new(StringComparer.Ordinal);
    private readonly HashSet<string> _expired = new(StringComparer.Ordinal);
    private Func<string, string, bool>? _trigger;
    private bool _triggered;

    /// <summary>Every request in the order it arrived.</summary>
    public IReadOnlyList<TokenLogEntry> Log
    {
        get
        {
            lock (_gate)
            {
                return [.. _log];
            }
        }
    }

    /// <summary>The token requests (<c>POST /connect/token</c>) in arrival order.</summary>
    public IReadOnlyList<TokenLogEntry> TokenRequests => Log.Where(e => e.IsTokenRequest).ToArray();

    /// <summary>The requests answered 401 by this handler, in arrival order.</summary>
    public IReadOnlyList<TokenLogEntry> Refused => Log.Where(e => !e.Forwarded).ToArray();

    /// <summary>Whether the trigger of <see cref="ExpireWhen"/> has fired.</summary>
    public bool Triggered
    {
        get
        {
            lock (_gate)
            {
                return _triggered;
            }
        }
    }

    /// <summary>Every token seen so far expires now: its next request is answered 401.</summary>
    public void ExpireAll()
    {
        lock (_gate)
        {
            _expired.UnionWith(_uses.Keys);
        }
    }

    /// <summary>
    /// The first request carrying a token for which <paramref name="trigger"/> (method, path) is true expires every token
    /// seen so far, that request's own included, so that request is the first one refused.
    /// </summary>
    public void ExpireWhen(Func<string, string, bool> trigger)
    {
        lock (_gate)
        {
            _trigger = trigger;
        }
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var method = request.Method.Method;
        var path = request.RequestUri!.AbsolutePath;
        var bearer = request.Headers.Authorization is { Scheme: var scheme, Parameter: { } parameter } && string.Equals(scheme, "Bearer", StringComparison.OrdinalIgnoreCase)
            ? parameter
            : null;
        Guid? planId = null;
        IReadOnlyDictionary<string, string>? form = null;
        if (request.Content is not null && method == "POST" && path == "/plans")
        {
            var body = await request.Content.ReadAsStringAsync(cancellationToken);
            planId = JsonNode.Parse(body)?["planId"]?.GetValue<Guid>();
            request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        }
        else if (request.Content is not null && method == "POST" && path == IdentityPaths.Token)
        {
            var body = await request.Content.ReadAsStringAsync(cancellationToken);
            form = ParseForm(body);
            request.Content = new StringContent(body, Encoding.UTF8, "application/x-www-form-urlencoded");
        }

        TokenLogEntry entry;
        bool refuse;
        lock (_gate)
        {
            if (bearer is not null)
            {
                if (_trigger is not null && !_triggered && _trigger(method, path))
                {
                    _triggered = true;
                    _expired.UnionWith(_uses.Keys);
                    _expired.Add(bearer);
                }

                var used = _uses.GetValueOrDefault(bearer);
                refuse = _expired.Contains(bearer) || (uses is { } limit && used >= limit);
                if (refuse)
                {
                    _expired.Add(bearer);
                }
                else
                {
                    _uses[bearer] = used + 1;
                }
            }
            else
            {
                refuse = false;
            }

            entry = new TokenLogEntry(_log.Count, method, path, bearer, planId, form) { Forwarded = !refuse };
            if (refuse)
            {
                entry.Status = HttpStatusCode.Unauthorized;
            }

            _log.Add(entry);
        }

        if (refuse)
        {
            var refused = new HttpResponseMessage(HttpStatusCode.Unauthorized) { RequestMessage = request, Content = new ByteArrayContent([]) };
            refused.Headers.WwwAuthenticate.Add(new AuthenticationHeaderValue("Bearer", "error=\"invalid_token\", error_description=\"The specified token has expired.\""));
            return refused;
        }

        var response = await base.SendAsync(request, cancellationToken);
        lock (_gate)
        {
            entry.Status = response.StatusCode;
        }

        if (form is not null)
        {
            var text = await response.Content.ReadAsStringAsync(cancellationToken);
            string? access = null;
            string? refresh = null;
            string? error = null;
            try
            {
                var json = JsonNode.Parse(text);
                access = json?["access_token"]?.GetValue<string>();
                refresh = json?["refresh_token"]?.GetValue<string>();
                error = json?["error"]?.GetValue<string>();
            }
            catch (JsonException)
            {
            }

            lock (_gate)
            {
                entry.IssuedAccessToken = access;
                entry.IssuedRefreshToken = refresh;
                entry.Error = error;
            }

            var copy = new StringContent(text, Encoding.UTF8, "application/json");
            foreach (var header in response.Content.Headers.Where(h => !string.Equals(h.Key, "Content-Type", StringComparison.OrdinalIgnoreCase) && !string.Equals(h.Key, "Content-Length", StringComparison.OrdinalIgnoreCase)))
            {
                copy.Headers.TryAddWithoutValidation(header.Key, header.Value);
            }

            response.Content = copy;
        }

        return response;
    }

    private static Dictionary<string, string> ParseForm(string body)
    {
        var fields = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var pair in body.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var at = pair.IndexOf('=', StringComparison.Ordinal);
            var name = Uri.UnescapeDataString((at < 0 ? pair : pair[..at]).Replace('+', ' '));
            var value = at < 0 ? "" : Uri.UnescapeDataString(pair[(at + 1)..].Replace('+', ' '));
            fields[name] = value;
        }

        return fields;
    }
}

/// <summary>One request <see cref="ExpiringTokens"/> saw.</summary>
internal sealed record TokenLogEntry(int Index, string Method, string Path, string? Bearer, Guid? PlanId, IReadOnlyDictionary<string, string>? Form)
{
    /// <summary>False when the handler answered 401 itself (the token had expired).</summary>
    public bool Forwarded { get; init; }

    /// <summary>The answer's status; null while the request is in flight.</summary>
    public HttpStatusCode? Status { get; set; }

    /// <summary>A token request's issued access token.</summary>
    public string? IssuedAccessToken { get; set; }

    /// <summary>A token request's issued refresh token.</summary>
    public string? IssuedRefreshToken { get; set; }

    /// <summary>A token request's OAuth error.</summary>
    public string? Error { get; set; }

    public bool IsTokenRequest => Form is not null;

    public string? Field(string name) => Form is not null && Form.TryGetValue(name, out var value) ? value : null;

    public override string ToString() =>
        IsTokenRequest
            ? $"#{Index} POST {Path} grant_type={Field("grant_type")} client_id={Field("client_id")} -> {Status}{(Error is null ? "" : " " + Error)}"
            : $"#{Index} {Method} {Path}{(PlanId is null ? "" : " plan " + PlanId)} token …{Bearer?[^Math.Min(8, Bearer.Length)..]} -> {Status}{(Forwarded ? "" : " (expired)")}";
}
