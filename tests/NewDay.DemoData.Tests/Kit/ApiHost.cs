using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Host.Identity;
using NewDay.Host.Tests.Identity;
using NewDay.Kernel;
using NewDay.Kernel.Testing;

namespace NewDay.Host.Tests
{
    /// <summary>The name the linked host-test helpers know their PostgreSQL fixture by.</summary>
    public sealed class Postgres : PostgresFixture, IAsyncLifetime;
}

namespace NewDay.DemoData.Tests
{
    /// <summary>
    /// The host the <c>api</c> target talks to (docs/specs/demo-data.md 1.2, DD15): the shipped modules on a TestServer in
    /// the Testing environment with its own PostgreSQL database, identity seeded (admin@dev, accountant@dev and the demo
    /// agent client <c>newday-demo-data</c>). Tokens come from the real token service, never from the command line.
    /// </summary>
    internal sealed class ApiHost : IAsyncDisposable
    {
        private ApiHost(IdentityTestHost host) => Host = host;

        public IdentityTestHost Host { get; }

        /// <summary>
        /// The production period-end variance pass off (docs/specs/manufacturing.md, A1, #597): it runs on the server's real
        /// clock, so it would settle demo months during an api run. Until the demo engine drives it (#602) a demo server runs
        /// without it.
        /// </summary>
        public const string PeriodEndPassOff = "ProductionCosting:PeriodEndPassInterval=00:00:00";

        /// <summary>Every API scope the token service knows, so a token is limited only by its principal.</summary>
        public static string AllScopes => "openid offline_access " + string.Join(' ', ScopeCatalog.Default.Scopes.Select(s => s.Name));

        public IKernelHistory History => Assert.IsAssignableFrom<IKernelHistory>(Host.App.Services.GetRequiredService<IKernel>());

        public static async Task<ApiHost> StartAsync(DemoPostgres postgres, Action<IServiceCollection>? services = null) =>
            new(await IdentityTestHost.StartOnDatabaseAsync(
                await postgres.CreateDatabaseAsync(),
                modules: [.. global::NewDay.Server.Distribution.Modules()],
                settings: ["ExchangeRates:UseFixed=true", PeriodEndPassOff],
                services: services));

        public async Task<string> OwnerTokenAsync(string? scope = null) => (await OwnerSignInAsync(scope)).RequireAccessToken();

        public async Task<string> AccountantTokenAsync(string? scope = null) => (await AccountantSignInAsync(scope)).RequireAccessToken();

        /// <summary>
        /// A token of the demo agent client, by the normal agent sign-in (spec 1.5): accountant@dev signs in on
        /// <c>newday-demo-data</c> with code + PKCE on a loopback redirect and accepts the consent page.
        /// </summary>
        public async Task<string> AgentTokenAsync(string? scope = null) => (await AgentSignInAsync(scope)).RequireAccessToken();

        /// <summary>The owner's sign-in on the web app: its access token and, with <c>offline_access</c>, its refresh token (spec 1.4, E17).</summary>
        public Task<TokenResult> OwnerSignInAsync(string? scope = null) => Host.SignInWebAsync(DevTenant.Admin, scope ?? AllScopes);

        /// <summary>The accountant's sign-in on the web app, with its refresh token when <c>offline_access</c> is asked.</summary>
        public Task<TokenResult> AccountantSignInAsync(string? scope = null) => Host.SignInWebAsync(DevTenant.Accountant, scope ?? AllScopes);

        /// <summary>The demo agent's sign-in (spec 1.5), with its refresh token when <c>offline_access</c> is asked.</summary>
        public async Task<TokenResult> AgentSignInAsync(string? scope = null)
        {
            var request = new AuthorizeRequest(DevTenant.DemoDataClientId, IdentityTestHost.NewMcpRedirect(), scope ?? AllScopes);
            var outcome = await OAuthFlow.AuthorizeAsync(new TestBrowser(Host.Client), request, DevTenant.Accountant, consent: "accept");
            var code = outcome.Code ?? throw new InvalidOperationException($"The demo agent client must get a code after consent; got {outcome}");
            var token = await OAuthFlow.RedeemCodeAsync(Host.Client, request, code);
            _ = token.RequireAccessToken();
            return token;
        }

        /// <summary>
        /// The three tokens as the generator reads them (spec 8: environment variables only), each with its refresh token
        /// (spec 1.4, E17: an operator who signs in with <c>offline_access</c> has one) unless <paramref name="refresh"/> is false.
        /// </summary>
        public async Task<Dictionary<string, string>> TokensAsync(bool accountant = true, bool agent = true, bool refresh = true)
        {
            var env = new Dictionary<string, string>();
            Put(env, "NEWDAY_TOKEN", "NEWDAY_REFRESH_TOKEN", await OwnerSignInAsync(), refresh);
            if (accountant)
            {
                Put(env, "NEWDAY_ACCOUNTANT_TOKEN", "NEWDAY_ACCOUNTANT_REFRESH_TOKEN", await AccountantSignInAsync(), refresh);
            }

            if (agent)
            {
                Put(env, "NEWDAY_AGENT_TOKEN", "NEWDAY_AGENT_REFRESH_TOKEN", await AgentSignInAsync(), refresh);
            }

            return env;
        }

        private static void Put(Dictionary<string, string> env, string accessName, string refreshName, TokenResult token, bool refresh)
        {
            env[accessName] = token.RequireAccessToken();
            if (refresh)
            {
                env[refreshName] = token.RefreshToken
                    ?? throw new InvalidOperationException($"The sign-in asked for offline_access and must issue a refresh token; got {token.Status} (error {token.Error ?? "none"})");
            }
        }

        /// <summary>A proxy in front of this host's TestServer, recording every request.</summary>
        public Proxy Proxy(Proxy.Fault? fault = null) => new(Host.App.GetTestServer().CreateHandler(), fault);

        /// <summary>An <c>api</c> target at <paramref name="url"/> (loopback by default) through <paramref name="proxy"/>.</summary>
        public static ApiTarget Target(Proxy proxy, string url = "http://localhost/") => new(new Uri(url), proxy);

        public static DemoOptions SmallRun(string url = "http://localhost/") => Demo.SmallRun() with { Target = DemoTargetKind.Api, Url = new Uri(url) };

        public ValueTask DisposeAsync() => Host.DisposeAsync();
    }

    /// <summary>One request the proxy saw: method, path, the plan id of a <c>POST /plans</c>, and what came back.</summary>
    internal sealed record ProxiedRequest(int Index, string Method, string Path, Guid? PlanId, HttpStatusCode? Status, bool? Committed, bool? Duplicate, bool Forwarded);

    /// <summary>
    /// A reverse proxy for the api tests: forwards to the TestServer (rewriting the host to localhost, as a proxy in front
    /// of a server does), records every request, and can inject faults (DD24): drop the connection after the server
    /// answered, or answer 503 without forwarding.
    /// </summary>
    internal sealed class Proxy : DelegatingHandler
    {
        private readonly Lock _gate = new();
        private readonly List<ProxiedRequest> _requests = [];
        private readonly Fault? _fault;

        private readonly Uri _upstream;

        /// <param name="inner">The TestServer's handler.</param>
        /// <param name="fault">What to do with each plan request; null forwards everything.</param>
        /// <param name="upstream">The address the host sees (scheme and host); null is http://localhost/. A host behind
        /// TLS (ConfiguredHost.Https) issues tokens for https://localhost/ and must be called on it.</param>
        public Proxy(HttpMessageHandler inner, Fault? fault = null, Uri? upstream = null)
            : base(inner)
        {
            _fault = fault;
            _upstream = upstream ?? new Uri("http://localhost/");
        }

        /// <summary>What to do with a request: forward, answer 503 without forwarding, or forward and then drop the answer.</summary>
        public enum Action
        {
            Forward,
            Answer503,
            ForwardThenDrop,
        }

        /// <summary>Decides the action from the request and the POST /plans requests seen so far (committed plans counted).</summary>
        public delegate Action Fault(string method, string path, Guid? planId, int committedPlans);

        public IReadOnlyList<ProxiedRequest> Requests
        {
            get
            {
                lock (_gate)
                {
                    return [.. _requests];
                }
            }
        }

        public IReadOnlyList<ProxiedRequest> Plans => Requests.Where(r => r.Method == "POST" && r.Path == "/plans").ToArray();

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            Guid? planId = null;
            if (request.Content is not null && request.Method == HttpMethod.Post && path == "/plans")
            {
                var body = await request.Content.ReadAsStringAsync(cancellationToken);
                planId = JsonNode.Parse(body)?["planId"]?.GetValue<Guid>();
                var copy = new StringContent(body, Encoding.UTF8, "application/json");
                request.Content = copy;
            }

            var committedSoFar = Plans.Count(r => r.Committed == true && r.Duplicate == false);
            var action = _fault?.Invoke(request.Method.Method, path, planId, committedSoFar) ?? Action.Forward;
            if (action == Action.Answer503)
            {
                Add(request.Method.Method, path, planId, HttpStatusCode.ServiceUnavailable, null, null, forwarded: false);
                return new HttpResponseMessage(HttpStatusCode.ServiceUnavailable) { RequestMessage = request };
            }

            request.RequestUri = new UriBuilder(request.RequestUri) { Scheme = _upstream.Scheme, Host = _upstream.Host, Port = _upstream.Port }.Uri;
            var response = await base.SendAsync(request, cancellationToken);
            bool? committed = null;
            bool? duplicate = null;
            if (planId is not null && response.Content is not null)
            {
                var text = await response.Content.ReadAsStringAsync(cancellationToken);
                try
                {
                    var json = JsonNode.Parse(text);
                    committed = json?["committed"]?.GetValue<bool>();
                    duplicate = json?["duplicate"]?.GetValue<bool>();
                }
                catch (JsonException)
                {
                }

                var copy = new StringContent(text, Encoding.UTF8, "application/json");
                response.Content = copy;
            }

            Add(request.Method.Method, path, planId, response.StatusCode, committed, duplicate, forwarded: true);
            if (action == Action.ForwardThenDrop)
            {
                response.Dispose();
                throw new HttpRequestException("The proxy dropped the connection (test fault).", new IOException("Connection reset by peer"));
            }

            return response;
        }

        private void Add(string method, string path, Guid? planId, HttpStatusCode? status, bool? committed, bool? duplicate, bool forwarded)
        {
            lock (_gate)
            {
                _requests.Add(new ProxiedRequest(_requests.Count, method, path, planId, status, committed, duplicate, forwarded));
            }
        }
    }

    /// <summary>
    /// A handler in front of the TestServer that answers <paramref name="status"/> to every request <paramref name="match"/>
    /// selects, without forwarding it (a read route that fails), and counts them. Put it inside a <see cref="Proxy"/>: the
    /// proxy has already rewritten the address, so <paramref name="match"/> sees the server's path and query.
    /// </summary>
    internal sealed class FailingRoute(HttpMessageHandler inner, Func<HttpRequestMessage, bool> match, HttpStatusCode status) : DelegatingHandler(inner)
    {
        private int _hits;

        public int Hits => Volatile.Read(ref _hits);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (!match(request))
            {
                return base.SendAsync(request, cancellationToken);
            }

            Interlocked.Increment(ref _hits);
            var body = $$"""{"errors":[{"code":"test.route-failed","message":"The test made this route fail.","field":null,"rule":"test","suggestion":null,"args":null}]}""";
            return Task.FromResult(new HttpResponseMessage(status) { RequestMessage = request, Content = new StringContent(body, Encoding.UTF8, "application/json") });
        }
    }

    /// <summary>A handler that answers nothing: any request to it fails the test (DD4: refused before any request).</summary>
    internal sealed class NoNetwork : HttpMessageHandler
    {
        public int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.BadGateway) { RequestMessage = request });
        }
    }
}
