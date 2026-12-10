using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Logging;
using NewDay.Host.Identity;
using NewDay.Modules.Finance;

namespace NewDay.Host.Tests.Identity;

/// <summary>
/// A token signing and a token encryption certificate as Key Vault stores a certificate's secret: base64 of a
/// PKCS#12 without a password, with the private key. Generated in-process; test only, never a real key.
/// </summary>
/// <param name="Signing">The signing certificate (KeyUsage DigitalSignature).</param>
/// <param name="Encryption">The encryption certificate (KeyUsage KeyEncipherment).</param>
internal sealed record TestKeys(string Signing, string Encryption)
{
    /// <summary>One key pair, shared by the tests that need "the same certificates".</summary>
    public static readonly TestKeys A = Create("a");

    /// <summary>Another key pair, for "a host with different certificates".</summary>
    public static readonly TestKeys B = Create("b");

    /// <summary>The configuration that hands both certificates to the host, as Key Vault does.</summary>
    public string[] ToArgs() =>
    [
        $"--Secrets:{NewDayIdentity.SigningCertificateSecretName}={Signing}",
        $"--Secrets:{NewDayIdentity.EncryptionCertificateSecretName}={Encryption}",
    ];

    public static TestKeys Create(string label) => new(
        Pkcs12($"CN=New Day test-only signing {label}", X509KeyUsageFlags.DigitalSignature),
        Pkcs12($"CN=New Day test-only encryption {label}", X509KeyUsageFlags.KeyEncipherment));

    /// <summary>A self-signed RSA 2048 certificate as base64 PKCS#12 without a password.</summary>
    /// <param name="subject">The subject name.</param>
    /// <param name="usage">The key usage.</param>
    /// <param name="withPrivateKey">False exports the certificate alone, without its private key.</param>
    public static string Pkcs12(string subject, X509KeyUsageFlags usage, bool withPrivateKey = true)
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest(subject, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509KeyUsageExtension(usage, critical: true));
        using var certificate = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(1));
        if (withPrivateKey)
        {
            return Convert.ToBase64String(certificate.Export(X509ContentType.Pkcs12));
        }

        using var publicOnly = X509CertificateLoader.LoadCertificate(certificate.RawData);
        return Convert.ToBase64String(publicOnly.Export(X509ContentType.Pkcs12));
    }
}

/// <summary>
/// A host built from arbitrary command-line configuration on a TestServer (no test endpoints), for environments
/// and settings <see cref="IdentityTestHost"/> does not cover: Staging, password sign-in, CORS, migration off.
/// </summary>
internal sealed class ConfiguredHost : IAsyncDisposable
{
    /// <summary>The address a deployed host is reached at: behind TLS, as the browser sees it.</summary>
    public static readonly Uri Https = new("https://localhost/");

    private ConfiguredHost(WebApplication app, HttpClient client)
    {
        App = app;
        Client = client;
    }

    public WebApplication App { get; }

    /// <summary>Client of the TestServer: follows no redirects, keeps no cookies.</summary>
    public HttpClient Client { get; }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Builds, maps and starts the host with exactly these arguments and the Finance module (or the modules given).</summary>
    /// <param name="args">The command-line configuration, including <c>--environment</c>.</param>
    /// <param name="baseAddress">The address the client calls; null keeps the TestServer's http://localhost/.</param>
    /// <param name="modules">The modules to install; null installs the Finance module only.</param>
    /// <param name="logs">A log provider added to the host's logging (e.g. to capture what its workers log); null adds none.</param>
    public static async Task<ConfiguredHost> StartAsync(IEnumerable<string> args, Uri? baseAddress = null, IReadOnlyList<NewDay.Kernel.IModule>? modules = null, ILoggerProvider? logs = null)
    {
        var builder = NewDayHost.CreateBuilder([.. args], modules ?? [new FinanceModule()]);
        builder.WebHost.UseTestServer();
        if (logs is not null)
        {
            builder.Logging.AddProvider(logs);
        }

        var app = builder.Build();
        app.MapNewDay();
        await app.StartAsync(Ct);
        var client = app.GetTestClient();
        if (baseAddress is not null)
        {
            client.BaseAddress = baseAddress;
        }

        return new ConfiguredHost(app, client);
    }

    /// <summary>GET with an optional bearer token.</summary>
    public async Task<HttpResponseMessage> GetAsync(string path, string? accessToken = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        if (accessToken is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        }

        return await Client.SendAsync(request, Ct);
    }

    /// <summary>GET /api/identity/me with the token; fails unless 200.</summary>
    public async Task<IdentityMe> MeAsync(string accessToken)
    {
        using var response = await GetAsync(IdentityPaths.Me, accessToken);
        var body = await response.Content.ReadAsStringAsync(Ct);
        IdentityTestHost.ExpectStatus(response.StatusCode, HttpStatusCode.OK, $"{IdentityPaths.Me} must answer 200 for a valid token; got {response.StatusCode}: {body}");
        return JsonSerializer.Deserialize<IdentityMe>(body, IdentityTestHost.Json) ?? throw new InvalidOperationException("Empty /me body.");
    }

    /// <summary>The status of GET /api/identity/me with the token.</summary>
    public async Task<HttpStatusCode> MeStatusAsync(string accessToken)
    {
        using var response = await GetAsync(IdentityPaths.Me, accessToken);
        return response.StatusCode;
    }

    /// <summary>Signs in on the web app with the password-less dev sign-in (Development and Testing) and redeems the code.</summary>
    public async Task<TokenResult> SignInWebWithoutPasswordAsync(string user, string scope)
    {
        var request = IdentityTestHost.WebRequest(scope);
        var outcome = await OAuthFlow.AuthorizeAsync(new TestBrowser(Client), request, user, consent: null);
        var code = outcome.Code
            ?? throw new InvalidOperationException($"The web app must get an authorization code for {user}; got {outcome}");
        var token = await OAuthFlow.RedeemCodeAsync(Client, request, code);
        _ = token.RequireAccessToken();
        return token;
    }

    public async ValueTask DisposeAsync()
    {
        Client.Dispose();
        await App.DisposeAsync();
    }
}

/// <summary>An <c>&lt;input&gt;</c> of a page: its name, type (lower-case; "text" when absent) and value.</summary>
internal sealed record PageInput(string Name, string Type, string Value);

/// <summary>The password sign-in flow: the same OAuth flows as <see cref="OAuthFlow"/>, but the sign-in page wants a password.</summary>
internal static partial class PasswordFlow
{
    /// <summary>The cookie that holds the sign-in session.</summary>
    public const string SignInCookie = "__newday_signin";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Every input of the page, with its type.</summary>
    public static List<PageInput> Inputs(string html)
    {
        var inputs = new List<PageInput>();
        foreach (Match input in InputTag().Matches(html))
        {
            var attributes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (Match attribute in Attribute().Matches(input.Value))
            {
                attributes.TryAdd(attribute.Groups["name"].Value, WebUtility.HtmlDecode(attribute.Groups["value"].Value));
            }

            if (attributes.TryGetValue("name", out var name))
            {
                var type = attributes.TryGetValue("type", out var t) ? t.Trim() : "text";
                inputs.Add(new PageInput(name, type.Equals("text", StringComparison.OrdinalIgnoreCase) ? "text" : type, attributes.GetValueOrDefault("value") ?? ""));
            }
        }

        return inputs;
    }

    /// <summary>True when the response sets the sign-in cookie to a value (not a deletion).</summary>
    public static bool SetsSignInCookie(HttpResponseMessage response)
    {
        ArgumentNullException.ThrowIfNull(response);
        if (!response.Headers.TryGetValues("Set-Cookie", out var setCookies))
        {
            return false;
        }

        foreach (var setCookie in setCookies)
        {
            var pair = setCookie.Split(';', 2)[0];
            var equals = pair.IndexOf('=', StringComparison.Ordinal);
            if (equals <= 0 || !string.Equals(pair[..equals].Trim(), SignInCookie, StringComparison.Ordinal))
            {
                continue;
            }

            var deleted = pair[(equals + 1)..].Trim().Length == 0
                || setCookie.Contains("expires=Thu, 01 Jan 1970", StringComparison.OrdinalIgnoreCase)
                || setCookie.Contains("max-age=0", StringComparison.OrdinalIgnoreCase);
            if (!deleted)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Loads the sign-in page and posts it with the user and password (null leaves the password field out).</summary>
    /// <param name="browser">The browser.</param>
    /// <param name="signInUrl">The sign-in page URL, with its ReturnUrl.</param>
    /// <param name="user">The sign-in name.</param>
    /// <param name="password">The password; null sends no password field.</param>
    /// <param name="returnUrl">Overrides the form's returnUrl; null keeps it.</param>
    public static async Task<HttpResponseMessage> PostSignInAsync(TestBrowser browser, string signInUrl, string user, string? password, string? returnUrl = null)
    {
        var form = (await OAuthFlow.SignInFormAsync(browser, signInUrl)).With("user", user);
        form = password is null ? form.Without("password") : form.With("password", password);
        if (returnUrl is not null)
        {
            form = form.With("returnUrl", returnUrl);
        }

        return await browser.PostFormAsync(form.Action, form.Fields);
    }

    /// <summary>
    /// Runs an authorization request: signs in with the password when sent to the sign-in page, answers a consent
    /// page with <paramref name="consent"/> (null leaves it unanswered), and stops at the first other response.
    /// </summary>
    public static async Task<AuthorizationOutcome> AuthorizeAsync(TestBrowser browser, AuthorizeRequest request, string user, string password, string? consent = null)
    {
        ArgumentNullException.ThrowIfNull(browser);
        ArgumentNullException.ThrowIfNull(request);
        var signInUrl = await OAuthFlow.ChallengeAsync(browser, request);
        string returnTo;
        using (var signedIn = await PostSignInAsync(browser, signInUrl, user, password))
        {
            var location = OAuthFlow.LocationOf(signedIn);
            Assert.True(
                location is not null,
                $"Signing in as {user} with the right password must redirect back; got {signedIn.StatusCode}: {await signedIn.Content.ReadAsStringAsync(Ct)}");
            returnTo = location!.PathAndQuery;
        }

        var response = await browser.GetAsync(returnTo);
        try
        {
            if (consent is not null && response.StatusCode == HttpStatusCode.OK)
            {
                var html = await response.Content.ReadAsStringAsync(Ct);
                if (Html.IsConsentPage(html))
                {
                    return await OAuthFlow.SubmitConsentAsync(browser, request, html, consent);
                }
            }

            return await OAuthFlow.OutcomeAsync(response, request);
        }
        finally
        {
            response.Dispose();
        }
    }

    /// <summary>Signs in on the web app with a password through code + PKCE and redeems the code.</summary>
    public static async Task<TokenResult> SignInWebAsync(ConfiguredHost host, string user, string password, string scope)
    {
        ArgumentNullException.ThrowIfNull(host);
        var request = IdentityTestHost.WebRequest(scope);
        var outcome = await AuthorizeAsync(new TestBrowser(host.Client), request, user, password);
        var code = outcome.Code
            ?? throw new InvalidOperationException($"The web app must get an authorization code for {user} after password sign-in; got {outcome}");
        var token = await OAuthFlow.RedeemCodeAsync(host.Client, request, code);
        _ = token.RequireAccessToken();
        return token;
    }

    [GeneratedRegex(@"<input\b[^>]*>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex InputTag();

    [GeneratedRegex(@"(?<name>[A-Za-z_:][-A-Za-z0-9_:.]*)\s*=\s*(?:""(?<value>[^""]*)""|'(?<value>[^']*)')", RegexOptions.CultureInvariant)]
    private static partial Regex Attribute();
}
