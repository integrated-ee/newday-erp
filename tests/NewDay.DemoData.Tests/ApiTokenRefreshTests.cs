using System.Net;
using Microsoft.AspNetCore.TestHost;
using NewDay.Host.Identity;
using NewDay.Kernel;

namespace NewDay.DemoData.Tests;

/// <summary>
/// Expired tokens on <c>api</c> (docs/specs/demo-data.md 1.4, erratum E17, DD125, DD126): an access token lives 10 minutes
/// and an <c>api</c> run takes longer. <see cref="ExpiringTokens"/> stands in for the clock: it answers 401, as the server
/// answers an expired token, to a request whose token has already been used <see cref="Uses"/> times, and forwards the
/// token service. The runs are <c>--parallel 1</c>, so each 401, its token request and the resent request follow each other
/// in the log (with more lanes, two requests of one token may be refused together and share one refresh). Each test has
/// its own host and database. Needs Docker.
/// </summary>
public sealed class ApiTokenRefreshTests(DemoPostgres postgres) : IClassFixture<DemoPostgres>
{
    /// <summary>
    /// Forwarded requests per access token. The small run at <c>--parallel 1</c> uses the accountant's token about 15
    /// times, the owner's about 50 and the agent's about 420, so at 4 each actor's token expires at least twice (asserted).
    /// </summary>
    private const int Uses = 4;

    private static readonly string[] Actors = ["owner", "accountant", "agent"];

    private static DemoOptions Run => ApiHost.SmallRun() with { Parallel = 1 };

    [Fact]
    public async Task DD125_expired_tokens_are_refreshed_once_each_and_the_run_equals_the_run_without_expiry()
    {
        // [SCENARIO] DD125, the run without expiry to compare with (DD15): its own host and database, the same options.
        DemoRunReport expected;
        IReadOnlyDictionary<Guid, string> expectedOutcomes;
        await using (var plain = await ApiHost.StartAsync(postgres))
        {
            using var plainProxy = plain.Proxy();
            using var plainTarget = ApiHost.Target(plainProxy);
            var baseline = (await TargetRun.RunAsync(Run, plainTarget, Demo.Settings(environment: await plain.TokensAsync()))).AssertComplete();
            expected = baseline.Report;
            expectedOutcomes = baseline.Outcomes;
        }

        // [SCENARIO] DD125: every actor's token with its refresh token; each token expires after Uses requests.
        await using var api = await ApiHost.StartAsync(postgres);
        var tokens = await api.TokensAsync();
        var expiring = new ExpiringTokens(api.Host.App.GetTestServer().CreateHandler(), Uses);
        using var proxy = new Proxy(expiring);
        using var target = ApiHost.Target(proxy);

        var run = await TargetRun.RunAsync(Run, target, Demo.Settings(environment: tokens));

        var log = expiring.Log;
        Assert.True(run.Report.Status == DemoRunStatus.Complete, $"The run ended {run.Report.Status}: {Demo.Canonical(run.Report.Error)}\n{Around(log, FirstRefused(expiring))}");

        // Completes with the plan and ledger fingerprints, and every plan's outcome, of the same run without expiry.
        Assert.Equal(expected.Fingerprints!.Plan, run.Report.Fingerprints?.Plan);
        Assert.Equal(expected.Fingerprints!.Ledger, run.Report.Fingerprints?.Ledger);
        var outcomes = run.Outcomes;
        Assert.Equal(expectedOutcomes.Keys.Order(), outcomes.Keys.Order());
        Assert.All(expectedOutcomes, o => Assert.Equal(o.Value, outcomes[o.Key]));

        // Each 401 is followed by one token request with that actor's current refresh token and client id, then the same
        // request with the new access token; the second refresh of an actor sends the refresh token the first one returned.
        var chains = new Dictionary<string, Credential>
        {
            ["owner"] = new(tokens["NEWDAY_TOKEN"], tokens["NEWDAY_REFRESH_TOKEN"], DevTenant.WebClientId),
            ["accountant"] = new(tokens["NEWDAY_ACCOUNTANT_TOKEN"], tokens["NEWDAY_ACCOUNTANT_REFRESH_TOKEN"], DevTenant.WebClientId),
            ["agent"] = new(tokens["NEWDAY_AGENT_TOKEN"], tokens["NEWDAY_AGENT_REFRESH_TOKEN"], DevTenant.DemoDataClientId),
        };
        var refreshes = AssertRefreshChains(log, chains);

        Assert.All(Actors, actor => Assert.True(refreshes[actor] >= 2, $"The {actor}'s token was refreshed {refreshes[actor]} times; the test needs at least 2 (lower Uses)."));
        Assert.Equal(expiring.Refused.Count, expiring.TokenRequests.Count);

        // A refused POST /plans is sent again with the same plan id and is never committed twice.
        var refusedPlans = expiring.Refused.Where(r => r.Path == "/plans").Select(r => r.PlanId).ToArray();
        Assert.NotEmpty(refusedPlans);
        Assert.All(refusedPlans, id => Assert.NotNull(id));
        var commits = proxy.Plans.Where(r => r.Committed == true && r.Duplicate == false).GroupBy(r => r.PlanId).ToArray();
        Assert.All(commits, g => Assert.True(g.Count() == 1, $"Plan {g.Key} was committed {g.Count()} times."));
        Assert.All(refusedPlans, id => Assert.Single(commits, g => g.Key == id));
        Assert.Equal(run.Plans.Select(p => p.Plan.PlanId).Distinct().Order(), commits.Select(g => g.Key!.Value).Order());
    }

    [Fact]
    public async Task DD125_a_token_standing_in_for_the_accountant_and_the_agent_is_one_credential_refreshed_once_per_expiry()
    {
        // [SCENARIO] DD125 with substitution (spec 1.4: "a token standing in for another actor is refreshed once for both"):
        // the owner's token alone, with its refresh token, acts for all three roles.
        await using var api = await ApiHost.StartAsync(postgres);
        var tokens = await api.TokensAsync(accountant: false, agent: false);
        Assert.Equal(new[] { "NEWDAY_REFRESH_TOKEN", "NEWDAY_TOKEN" }, tokens.Keys.Order());
        var expiring = new ExpiringTokens(api.Host.App.GetTestServer().CreateHandler(), Uses);
        using var proxy = new Proxy(expiring);
        using var target = ApiHost.Target(proxy);

        var run = await TargetRun.RunAsync(Run, target, Demo.Settings(environment: tokens));

        var log = expiring.Log;
        Assert.True(run.Report.Status == DemoRunStatus.Complete, $"The run ended {run.Report.Status}: {Demo.Canonical(run.Report.Error)}\n{Around(log, FirstRefused(expiring))}");

        // One chain: every refresh sends the refresh token the previous one returned, so no copy per role is refreshed apart.
        var chains = new Dictionary<string, Credential> { ["owner"] = new(tokens["NEWDAY_TOKEN"], tokens["NEWDAY_REFRESH_TOKEN"], DevTenant.WebClientId) };
        var refreshes = AssertRefreshChains(log, chains);
        Assert.True(refreshes["owner"] >= 2, $"The token was refreshed {refreshes["owner"]} times; the test needs at least 2.");
        Assert.Equal(expiring.Refused.Count, expiring.TokenRequests.Count);
        var sentRefreshTokens = expiring.TokenRequests.Select(t => t.Field("refresh_token")).ToArray();
        Assert.Equal(sentRefreshTokens.Length, sentRefreshTokens.Distinct().Count());
        Assert.Equal(expiring.Refused.Count, expiring.Refused.Select(r => r.Bearer).Distinct().Count());

        // The refused requests include plans of the roles the owner stands in for, so the shared credential was refreshed
        // while acting for them.
        var roleOf = run.Executions.GroupBy(s => s.Plan.Plan.PlanId).ToDictionary(g => g.Key, g => g.First().Plan.Actor);
        var refusedRoles = expiring.Refused.Where(r => r.PlanId is not null && roleOf.ContainsKey(r.PlanId.Value)).Select(r => roleOf[r.PlanId!.Value]).ToHashSet();
        Assert.Contains(DemoActorRole.Agent, refusedRoles);
        Assert.Contains(DemoActorRole.Owner, refusedRoles);
    }

    [Fact]
    public async Task DD126_without_a_refresh_token_a_plan_refused_401_after_setup_stops_the_run_and_nothing_reaches_the_token_service()
    {
        // [SCENARIO] DD126, a plan: the owner's token alone, without its refresh token; it expires when setup is done, so
        // the first plan after setup is the first request refused.
        await using var api = await ApiHost.StartAsync(postgres);
        var tokens = await api.TokensAsync(accountant: false, agent: false, refresh: false);
        Assert.Equal(new[] { "NEWDAY_TOKEN" }, tokens.Keys);
        var expiring = new ExpiringTokens(api.Host.App.GetTestServer().CreateHandler(), uses: null);
        using var proxy = new Proxy(expiring);
        using var target = ApiHost.Target(proxy);
        Guid? firstAfterSetup = null;
        var gate = new Lock();
        DemoPlanInterceptor expireAfterSetup = async (plan, mode, next, ct) =>
        {
            if (plan.Stage != DemoStage.Setup)
            {
                lock (gate)
                {
                    if (firstAfterSetup is null)
                    {
                        firstAfterSetup = plan.Plan.PlanId;
                        expiring.ExpireAll();
                    }
                }
            }

            return await next(plan, mode, ct);
        };

        var run = await TargetRun.RunAsync(Run, target, Demo.Settings(environment: tokens), expireAfterSetup);

        Assert.NotNull(firstAfterSetup);
        var refused = AssertStoppedAtTheFirst401(run, expiring);
        Assert.Equal(("POST", "/plans", firstAfterSetup), (refused.Method, refused.Path, refused.PlanId));
        Assert.DoesNotContain(run.Committed, s => s.Plan.Plan.PlanId == firstAfterSetup);
        Assert.All(run.Committed, s => Assert.Equal(DemoStage.Setup, s.Plan.Stage));
        Assert.Single(proxy.Plans, r => r.PlanId == firstAfterSetup);
        Assert.Contains(run.Committed, s => s.Plan.Plan.Commands.Any(c => Demo.ContractName(c) == "company.create"));

        // The plan's error, as before this rule: the plan was refused, naming the server's 401.
        var error = run.Report.Error!;
        Assert.True(error.Code == "demo.command-refused", $"Expected the plan's demo.command-refused, got {Demo.Canonical(error)}");
        Assert.Contains("401", error.Args?["errors"] ?? "", StringComparison.Ordinal);
    }

    [Fact]
    public async Task DD126_without_a_refresh_token_a_read_refused_401_after_setup_stops_the_run_with_target_unavailable()
    {
        // [SCENARIO] DD126, a read: the same, but the token expires at the first read after setup began (in the small run,
        // the ledger fingerprint's G/L detail read at the end), as in main's failure of DD124 (GET answered 401).
        await using var api = await ApiHost.StartAsync(postgres);
        var tokens = await api.TokensAsync(accountant: false, agent: false, refresh: false);
        var expiring = new ExpiringTokens(api.Host.App.GetTestServer().CreateHandler(), uses: null);
        using var proxy = new Proxy(expiring);
        using var target = ApiHost.Target(proxy);
        var afterSetup = 0;
        expiring.ExpireWhen((method, _) => method == "GET" && Volatile.Read(ref afterSetup) == 1);
        DemoPlanInterceptor markSetupDone = (plan, mode, next, ct) =>
        {
            if (plan.Stage != DemoStage.Setup)
            {
                Volatile.Write(ref afterSetup, 1);
            }

            return next(plan, mode, ct);
        };

        var run = await TargetRun.RunAsync(Run, target, Demo.Settings(environment: tokens), markSetupDone);

        Assert.True(expiring.Triggered, "No read was sent after setup, so the token never expired.");
        var refused = AssertStoppedAtTheFirst401(run, expiring);
        Assert.Equal("GET", refused.Method);
        var error = run.Report.Error!;
        Assert.True(error.Code == "demo.target-unavailable", $"Expected demo.target-unavailable, got {Demo.Canonical(error)}");
    }

    [Fact]
    public async Task The_expiring_proxy_refuses_a_used_up_token_as_expired_and_forwards_refresh_grants_whose_tokens_rotate()
    {
        // The harness of DD125 and DD126 itself, so that their failures are the generator's: a token is refused 401 with
        // Bearer error="invalid_token" after Uses requests, the token service is reached through the proxy, the refreshed
        // token is accepted, and the server rotates refresh tokens (each grant returns a new one).
        await using var api = await ApiHost.StartAsync(postgres);
        var signIn = await api.OwnerSignInAsync();
        var expiring = new ExpiringTokens(api.Host.App.GetTestServer().CreateHandler(), Uses);
        using var proxy = new Proxy(expiring);
        using var client = new HttpClient(proxy, disposeHandler: false) { BaseAddress = new Uri("http://localhost/") };

        async Task<HttpResponseMessage> MeAsync(string token)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, IdentityPaths.Me);
            request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", token);
            return await client.SendAsync(request, Demo.Ct);
        }

        for (var i = 0; i < Uses; i++)
        {
            using var ok = await MeAsync(signIn.RequireAccessToken());
            Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        }

        using var expired = await MeAsync(signIn.RequireAccessToken());
        Assert.Equal(HttpStatusCode.Unauthorized, expired.StatusCode);
        var challenge = Assert.Single(expired.Headers.WwwAuthenticate);
        Assert.Equal("Bearer", challenge.Scheme);
        Assert.Contains("error=\"invalid_token\"", challenge.Parameter, StringComparison.Ordinal);

        var first = await NewDay.Host.Tests.Identity.OAuthFlow.RefreshAsync(client, DevTenant.WebClientId, signIn.RefreshToken!);
        Assert.Equal(HttpStatusCode.OK, first.Status);
        Assert.NotEqual(signIn.RefreshToken, first.RefreshToken);
        using (var fresh = await MeAsync(first.RequireAccessToken()))
        {
            Assert.Equal(HttpStatusCode.OK, fresh.StatusCode);
        }

        var second = await NewDay.Host.Tests.Identity.OAuthFlow.RefreshAsync(client, DevTenant.WebClientId, first.RefreshToken!);
        Assert.Equal(HttpStatusCode.OK, second.Status);
        Assert.NotEqual(first.RefreshToken, second.RefreshToken);

        // The token service tolerates the reuse of a redeemed refresh token for a short leeway, so the server would not
        // catch a generator that sends the first refresh token twice; DD125 checks the chain in the proxy's log instead.
        var grants = expiring.TokenRequests;
        Assert.Equal(2, grants.Count);
        Assert.Equal(("refresh_token", DevTenant.WebClientId, signIn.RefreshToken), (grants[0].Field("grant_type"), grants[0].Field("client_id"), grants[0].Field("refresh_token")));
        Assert.Equal((first.AccessToken, first.RefreshToken), (grants[0].IssuedAccessToken, grants[0].IssuedRefreshToken));
        Assert.Equal(first.RefreshToken, grants[1].Field("refresh_token"));
        Assert.Single(expiring.Refused);
    }

    /// <summary>
    /// DD126's common half: failed; after the first 401 no plan is sent and nothing with the token reaches the server (the
    /// report's own reads may still be tried and refused); no token request; no ledger fingerprint.
    /// </summary>
    private static TokenLogEntry AssertStoppedAtTheFirst401(TargetRun run, ExpiringTokens expiring)
    {
        var log = expiring.Log;
        Assert.Equal(DemoRunStatus.Failed, run.Report.Status);
        var error = Assert.IsType<TypedError>(run.Report.Error);
        Assert.False(string.IsNullOrWhiteSpace(error.Code), "The run stopped without an error code.");
        Assert.True(string.IsNullOrEmpty(run.Report.Fingerprints?.Ledger), "A stopped run has no ledger fingerprint.");
        Assert.DoesNotContain(log, e => e.Path == IdentityPaths.Token);
        var refused = Assert.IsType<TokenLogEntry>(FirstRefused(expiring));
        Assert.Equal(HttpStatusCode.Unauthorized, refused.Status);
        var after = log.Where(e => e.Index > refused.Index).ToArray();
        Assert.True(
            !after.Any(e => e.Method == "POST" && e.Path == "/plans") && !after.Any(e => e.Bearer is not null && e.Forwarded),
            $"The run went on after the first 401:\n{string.Join('\n', log.Skip(Math.Max(0, refused.Index - 2)))}");
        return refused;
    }

    /// <summary>
    /// Walks the log in order with each actor's current access and refresh token, and fails unless every 401 is followed
    /// directly by one successful refresh-token grant with that actor's current refresh token and client id, and that by the
    /// refused request sent again (same method, path and plan id) with the access token the grant issued. Returns the
    /// refreshes per actor.
    /// </summary>
    private static Dictionary<string, int> AssertRefreshChains(IReadOnlyList<TokenLogEntry> log, Dictionary<string, Credential> chains)
    {
        var actorOf = chains.ToDictionary(c => c.Value.Access, c => c.Key, StringComparer.Ordinal);
        var refreshes = chains.Keys.ToDictionary(k => k, _ => 0);
        foreach (var entry in log)
        {
            if (entry.IsTokenRequest)
            {
                var previous = entry.Index > 0 ? log[entry.Index - 1] : null;
                Assert.True(previous is { Forwarded: false }, $"Token request {entry} does not follow a 401.\n{Around(log, entry)}");
                continue;
            }

            if (entry.Bearer is not null)
            {
                Assert.True(actorOf.ContainsKey(entry.Bearer), $"{entry} carries a token that is neither an actor's nor issued by a refresh.\n{Around(log, entry)}");
            }

            if (entry.Forwarded)
            {
                continue;
            }

            var actor = actorOf[entry.Bearer!];
            var current = chains[actor];
            Assert.True(entry.Bearer == current.Access, $"{entry}: the {actor}'s token was refused again after it was refreshed.\n{Around(log, entry)}");
            Assert.True(entry.Index + 2 < log.Count, $"{entry}: the log ends before the refresh and the resend.\n{Around(log, entry)}");
            var grant = log[entry.Index + 1];
            Assert.True(grant.IsTokenRequest, $"{entry}: the next request is not a token request but {grant}.\n{Around(log, entry)}");
            Assert.Equal("POST", grant.Method);
            Assert.Equal("refresh_token", grant.Field("grant_type"));
            Assert.Equal(current.ClientId, grant.Field("client_id"));
            Assert.True(grant.Field("refresh_token") == current.Refresh, $"{grant}: the {actor}'s refresh no. {refreshes[actor] + 1} does not send the {actor}'s current refresh token{(refreshes[actor] > 0 ? " (the one the previous refresh returned)" : "")}.");
            Assert.True(grant.Status == HttpStatusCode.OK, $"{grant}: the token service refused the refresh.");
            Assert.False(string.IsNullOrEmpty(grant.IssuedAccessToken));
            Assert.False(string.IsNullOrEmpty(grant.IssuedRefreshToken));
            Assert.NotEqual(current.Refresh, grant.IssuedRefreshToken);

            var resent = log[entry.Index + 2];
            Assert.True(
                (resent.Method, resent.Path, resent.PlanId) == (entry.Method, entry.Path, entry.PlanId),
                $"{entry}: after the refresh the next request is {resent}, not the refused request again.\n{Around(log, entry)}");
            Assert.True(resent.Bearer == grant.IssuedAccessToken, $"{resent}: the refused request is not sent again with the new access token.");
            Assert.True(resent.Forwarded && resent.Status != HttpStatusCode.Unauthorized, $"{resent}: the resent request was refused.");

            chains[actor] = current with { Access = grant.IssuedAccessToken!, Refresh = grant.IssuedRefreshToken! };
            actorOf[grant.IssuedAccessToken!] = actor;
            refreshes[actor]++;
        }

        return refreshes;
    }

    private static TokenLogEntry? FirstRefused(ExpiringTokens expiring) => expiring.Refused is [var first, ..] ? first : null;

    private static string Around(IReadOnlyList<TokenLogEntry> log, TokenLogEntry? entry) =>
        entry is null ? "" : string.Join('\n', log.Skip(Math.Max(0, entry.Index - 3)).Take(7));

    private sealed record Credential(string Access, string Refresh, string ClientId);
}
