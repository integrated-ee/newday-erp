using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using NewDay.Contracts;
using NewDay.Host.Identity;
using NewDay.Kernel;
using NewDay.Modules.Planning;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Reporting;
using NewDay.Server;

namespace NewDay.DemoData;

/// <summary>
/// The <c>api</c> target (docs/specs/demo-data.md 1.2): <c>POST {url}/plans</c> with a bearer token per actor, through the
/// server's real gateway (token, scopes, access policy, provenance, policy engine).
/// </summary>
/// <remarks>
/// Tokens come only from the environment (<c>NEWDAY_TOKEN</c>, <c>NEWDAY_ACCOUNTANT_TOKEN</c>, <c>NEWDAY_AGENT_TOKEN</c>);
/// a missing accountant or agent token is substituted (1.4) and the report says so. The guard of 1.3 checks the URL
/// before any request, then <c>GET /system/modules</c>, then the companies; the preflight of 2.6 checks every actor's
/// token scopes (read from <c>GET /api/identity/me</c>), and after the access step its <c>GET /me/commands</c> in the new
/// company. Transient failures (a lost connection, 502, 503, 504) are retried with the same plan id, up to 5 times with
/// backoff from 1 s, doubling; a retry of a committed plan is a duplicate.
/// </remarks>
public sealed class ApiTarget : DemoTarget, IDisposable
{
    private const int MaxRetries = 5;

    private static readonly string[] TestTokens = ["dev", "test", "staging", "qa", "demo", "sandbox", "preview"];

    private static readonly Lazy<ModuleCatalog> Catalog = new(() => ModuleCatalog.Build(Distribution.Modules()));

    private readonly HttpClient _http;
    private readonly Dictionary<DemoActorRole, Token> _tokens = [];
    private readonly List<string> _substitutions = [];
    private readonly HashSet<Guid> _pending = [];
    private readonly ConcurrentDictionary<Guid, Command> _sent = new();
    private readonly Lock _gate = new();
    private bool _prepared;

    /// <summary>A target at a server's URL.</summary>
    /// <param name="url">The server's base URL.</param>
    /// <param name="handler">The HTTP stack under the target's client (not disposed by the target); null for a plain one.</param>
    public ApiTarget(Uri url, HttpMessageHandler? handler = null)
    {
        ArgumentNullException.ThrowIfNull(url);
        Url = url;
        _http = handler is null ? new HttpClient() : new HttpClient(handler, disposeHandler: false);
        _http.BaseAddress = url;
        _http.Timeout = TimeSpan.FromMinutes(5);
    }

    /// <inheritdoc />
    public override DemoTargetKind Kind => DemoTargetKind.Api;

    /// <summary>The server's base URL.</summary>
    public Uri Url { get; }

    /// <summary>The wall clock when the run was prepared: the sign-in times are real (the server's), so ages start from it.</summary>
    private DateTimeOffset _preparedAt;

    /// <summary>The run's system clock (<see cref="DemoRunSettings.SystemClock"/>) at the same moment.</summary>
    private DateTimeOffset _systemAtPrepare;

    /// <summary>Whether the owner's token carries the scope of <c>identity.assign-role</c>.</summary>
    private bool OwnerMayGrant => ScopeCatalog.Default.ScopeFor(AssignRoleCommand) is not { } scope || _tokens[DemoActorRole.Owner].Scopes.Contains(scope);

    private const string AssignRoleCommand = "identity.assign-role";

    /// <summary>The substitutions made for missing tokens (1.4).</summary>
    internal IReadOnlyList<string> Substitutions => _substitutions;

    /// <summary>The vendors whose bank account stays pending because the owner acts for the accountant (four eyes, 1.4).</summary>
    internal IReadOnlyList<Guid> PendingVendorBankAccounts
    {
        get
        {
            lock (_gate)
            {
                return [.. _pending.Order()];
            }
        }
    }

    /// <summary>
    /// Whether the URL may be written to (1.3): its host is loopback, or the first DNS label, split on <c>-</c>, has a whole
    /// token among dev, test, staging, qa, demo, sandbox, preview and none equal to prod or production, and the scheme is
    /// https (plain http only to loopback).
    /// </summary>
    /// <param name="url">The server's base URL.</param>
    public static bool IsTestUrl(Uri url)
    {
        ArgumentNullException.ThrowIfNull(url);
        if (!url.IsAbsoluteUri)
        {
            return false;
        }

        if (url.IsLoopback)
        {
            return true;
        }

        // Tokens travel only encrypted: plain http only on this machine (review of #406).
        if (url.Scheme != Uri.UriSchemeHttps)
        {
            return false;
        }

        var tokens = url.Host.Split('.')[0].ToLowerInvariant().Split('-', StringSplitOptions.RemoveEmptyEntries);
        return tokens.Any(t => TestTokens.Contains(t, StringComparer.Ordinal)) && !tokens.Any(t => t is "prod" or "production");
    }

    /// <inheritdoc />
    public void Dispose() => _http.Dispose();

    /// <inheritdoc />
    internal override async Task<TypedError?> PrepareAsync(DemoRun run, DemoRunSettings settings, CancellationToken cancellationToken)
    {
        if (_prepared)
        {
            return null;
        }

        if (Url.IsAbsoluteUri && !Url.IsLoopback && Url.Scheme != Uri.UriSchemeHttps)
        {
            return new TypedError("demo.target-not-test", "Tokens are sent only over https, except to this machine.", "--url", "https-only");
        }

        if (!IsTestUrl(Url))
        {
            return new TypedError("demo.target-not-test", "The address is not a local or test environment.", "--url", "test-environment-only");
        }

        var ownerToken = settings.EnvironmentVariables("NEWDAY_TOKEN");
        if (string.IsNullOrWhiteSpace(ownerToken))
        {
            return new TypedError("demo.option-required", "The api target needs the owner's token in NEWDAY_TOKEN.", "NEWDAY_TOKEN", "required");
        }

        // Each token with its refresh token, when one is given (1.4, erratum E17): a token that expires during the run is
        // refreshed as the web client does.
        var owner = new Credential(ownerToken, RefreshToken(settings, "NEWDAY_REFRESH_TOKEN"));
        try
        {
            // The server's own rule first: the only request before it is answered is this one (DD3). It reads in a company;
            // the run's own (whether or not it exists yet) is one the owner's grant covers.
            using (var modules = await GetAsync("system/modules", owner, run.Company.Value, cancellationToken).ConfigureAwait(false))
            {
                if (!modules.IsSuccessStatusCode)
                {
                    return Unavailable($"GET /system/modules answered {(int)modules.StatusCode}.");
                }

                var json = JsonNode.Parse(await modules.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
                if (json?["demoDataAllowed"]?.GetValueKind() != JsonValueKind.True)
                {
                    return new TypedError(
                        "demo.production-refused",
                        "Demo data is never generated into production or a database with other tenants.",
                        "--url",
                        "server-refuses");
                }

                // The server's date (its Date header, when it sends one), with room for the time zones east of UTC.
                if (modules.Headers.Date is { } serverNow && run.Today > DateOnly.FromDateTime(serverNow.UtcDateTime.AddHours(14)))
                {
                    return new TypedError("demo.today-in-future", "Today cannot be later than the current date.", "--today", "not-after-system-date");
                }
            }

            if (await SignInAsync(DemoActorRole.Owner, owner, cancellationToken).ConfigureAwait(false) is { } ownerRefused)
            {
                return ownerRefused;
            }

            foreach (var (role, variable, refresh) in new[]
            {
                (DemoActorRole.Accountant, "NEWDAY_ACCOUNTANT_TOKEN", "NEWDAY_ACCOUNTANT_REFRESH_TOKEN"),
                (DemoActorRole.Agent, "NEWDAY_AGENT_TOKEN", "NEWDAY_AGENT_REFRESH_TOKEN"),
            })
            {
                if (settings.EnvironmentVariables(variable) is { Length: > 0 } token
                    && await SignInAsync(role, new Credential(token, RefreshToken(settings, refresh)), cancellationToken).ConfigureAwait(false) is { } refused)
                {
                    return refused;
                }
            }

            _preparedAt = TimeProvider.System.GetUtcNow();
            _systemAtPrepare = settings.SystemClock.GetUtcNow();
            Substitute();
            var problem = await RealCompanyAsync(cancellationToken).ConfigureAwait(false) ?? Scopes(run);
            _prepared = problem is null;
            return problem;
        }
        catch (Exception e) when (!cancellationToken.IsCancellationRequested && e is HttpRequestException or IOException or JsonException or TaskCanceledException)
        {
            return Unavailable(e.Message);
        }
    }

    /// <inheritdoc />
    internal override async Task<IReadOnlyList<string>?> FindManifestSourcesAsync(DemoRun run, CancellationToken cancellationToken)
    {
        var owner = _tokens[DemoActorRole.Owner].Credential;
        using (var companies = await GetAsync("companies", owner, null, cancellationToken).ConfigureAwait(false))
        {
            EnsureOk(companies, "/companies");
            var list = JsonSerializer.Deserialize<CompanyResponse[]>(await companies.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false), ContractJson.Options) ?? [];
            if (!list.Any(c => c.Id == run.Company.Value))
            {
                return null;
            }
        }

        using var activity = await GetAsync("queries/activity.list?command=company.create&limit=10", owner, run.Company.Value, cancellationToken).ConfigureAwait(false);
        EnsureOk(activity, "/queries/activity.list");
        var rows = JsonNode.Parse(await activity.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false)) as JsonArray ?? [];
        // activity.list sources are {kind, id, label} objects (#576).
        return
        [
            .. rows.SelectMany(r => r?["sources"] as JsonArray ?? [])
                .Where(s => s?["kind"]?.GetValue<string>() == DemoSources.Kind)
                .Select(s => s?["id"]?.GetValue<string>())
                .OfType<string>(),
        ];
    }

    /// <inheritdoc />
    internal override TypedError? BeforeSend(DemoPlan plan, DemoRunSettings settings)
    {
        if (!plan.Plan.Commands.Any(c => Attribute.IsDefined(c.GetType(), typeof(RequiresRecentSignInAttribute))))
        {
            return null;
        }

        // The token's age: how old the sign-in was when the run was prepared (by the wall clock, as the server's sign-in
        // times are), plus how far the run's system clock (DemoRunSettings.SystemClock) has moved since. Never the demo
        // clock. The system clock alone cannot be compared with a real sign-in time: a test fixes it at a chosen date.
        var token = _tokens[plan.Actor];
        var age = token.SignedInAt is { } signedIn
            ? (_preparedAt - signedIn) + (settings.SystemClock.GetUtcNow() - _systemAtPrepare)
            : TimeSpan.MaxValue;
        if (token.Kind == ActorKind.Person && age <= RequiresRecentSignInAttribute.Window)
        {
            return null;
        }

        return new TypedError(
            "demo.sign-in-required",
            "The next step needs a recent sign-in. Sign in again and run the same command to continue.",
            rule: "recent-sign-in",
            args: new Dictionary<string, string> { ["actor"] = Describe(plan.Actor, token), ["planKey"] = plan.Key });
    }

    /// <inheritdoc />
    internal override DemoPlan? Adjust(DemoPlan plan)
    {
        // 1.4: the access step runs only when the owner may grant it; otherwise the accountant's grant must already cover
        // the company, which the check after the access step reads (GET /me/commands).
        //
        // When a person acts for the agent, the customers and vendors it creates carry their VAT treatment already: there is
        // no proposal for the accountant to accept, so the acceptances are left out.
        //
        // Four eyes (1.4): the person who requested a vendor's bank account may not also put its callback on file, so
        // when one token acts for both the agent and the accountant the callbacks are left out and the account stays
        // pending.
        var personForAgent = _tokens[DemoActorRole.Agent].Kind == ActorKind.Person;
        var sameRequester = _tokens[DemoActorRole.Agent].Subject == _tokens[DemoActorRole.Accountant].Subject;
        bool Omitted(Command c) =>
            (c is AssignRole && !OwnerMayGrant)
            || (personForAgent && c is NewDay.Modules.Sales.AcceptCustomerVatTreatment or AcceptVendorVatTreatment)
            || (sameRequester && c is SetVendorCallbackPhone or RecordVendorBankAccountCallback);
        if (sameRequester)
        {
            Pend(plan.Plan.Commands.OfType<SetVendorCallbackPhone>().Select(c => c.VendorId));
        }

        if (!plan.Plan.Commands.Any(Omitted))
        {
            return plan;
        }

        Command[] kept = [.. plan.Plan.Commands.Where(c => !Omitted(c))];
        return kept.Length == 0 ? null : plan with { Plan = new CommandPlan(plan.Plan.PlanId, kept) };
    }

    /// <inheritdoc />
    internal override bool Skips(DemoPlan plan)
    {
        // Four eyes (1.4): the owner confirms only what another person requested and called back about.
        var confirms = plan.Plan.Commands.OfType<ConfirmVendorBankAccountChange>().ToArray();
        var owner = _tokens[DemoActorRole.Owner].Subject;
        if (confirms.Length == 0 || (owner != _tokens[DemoActorRole.Accountant].Subject && owner != _tokens[DemoActorRole.Agent].Subject))
        {
            return false;
        }

        Pend(confirms.Select(c => c.VendorId));
        return true;
    }

    /// <inheritdoc />
    internal override async Task<TypedError?> AfterAccessStepAsync(DemoRun run, CancellationToken cancellationToken)
    {
        // The accountant first: it is the grant the access step is about.
        foreach (var role in new[] { DemoActorRole.Accountant, DemoActorRole.Agent, DemoActorRole.Owner })
        {
            var token = _tokens[role];
            using var response = await GetAsync("me/commands", token.Credential, run.Company.Value, cancellationToken).ConfigureAwait(false);
            var text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return Unavailable(string.Create(CultureInfo.InvariantCulture, $"GET /me/commands answered {(int)response.StatusCode} for the {role.ToString().ToLowerInvariant()}."));
            }

            var mine = (JsonSerializer.Deserialize<MyCommandsResponse>(text, ContractJson.Options)?.Commands ?? []).ToHashSet(StringComparer.Ordinal);
            var missing = DemoAccess.Needed(role, run)
                .Where(c => c is not ("company.create" or AssignRoleCommand))
                .Where(c => c.EndsWith(".*", StringComparison.Ordinal) ? !mine.Any(m => m.StartsWith(c[..^1], StringComparison.Ordinal)) : !mine.Contains(c))
                .ToArray();
            if (missing.Length > 0)
            {
                return NotPermitted(role, token, missing);
            }
        }

        return null;
    }

    /// <inheritdoc />
    internal override async Task<ExecutionResult> SendAsync(DemoPlan plan, ExecutionMode mode, DateTimeOffset instant, CancellationToken cancellationToken)
    {
        var token = _tokens[plan.Actor];
        foreach (var command in plan.Plan.Commands)
        {
            _sent[command.CommandId] = command;
        }

        var body = PlanBody(plan);
        var path = mode == ExecutionMode.Simulate ? "simulate" : "plans";

        // A plan that creates a company runs in its own context: it is sent without a company.
        Guid? company = plan.Plan.Commands is [ICreatesCompany] ? null : plan.Context?.Company.Value;
        var delay = TimeSpan.FromSeconds(1);
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                using var response = await SendAuthorizedAsync(
                    () => new HttpRequestMessage(HttpMethod.Post, path) { Content = new StringContent(body, Encoding.UTF8, "application/json") },
                    token.Credential,
                    company,
                    cancellationToken).ConfigureAwait(false);
                if (attempt < MaxRetries && response.StatusCode is HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout)
                {
                    await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
                    delay *= 2;
                    continue;
                }

                return Read(plan, mode, response.StatusCode, await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
            }
            catch (Exception e) when (attempt < MaxRetries && !cancellationToken.IsCancellationRequested && e is HttpRequestException or IOException or TaskCanceledException)
            {
                await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
                delay *= 2;
            }
        }
    }

    /// <summary>The cost blockers of <c>period.close</c> (2.5): what the wait for quiescence waits out.</summary>
    private static readonly string[] CostBlockers = ["cost.pending", "production.cost-pending", "production.variance-unsettled", "cost.cycle-unsettled"];

    /// <summary>How often the wait for quiescence polls, and for how long at most (2.5).</summary>
    internal static readonly TimeSpan QuiescencePoll = TimeSpan.FromMilliseconds(500);

    internal static readonly TimeSpan QuiescenceTimeout = TimeSpan.FromSeconds(120);

    /// <inheritdoc />
    /// <remarks>
    /// Over <c>api</c> the generator runs no worker and sends no costing command: the server's own costing services cost,
    /// and this waits for their quiescence (2.5): <c>cost.pending</c> has no row of the company, <c>production.wip</c> no
    /// row with <c>costPending</c>, and simulating <c>period.close</c> of the stage day's month as the owner reports none
    /// of the cost blockers. Polled every 500 ms for at most 120 s; else <c>demo.costing-timeout</c> naming the first ten
    /// pending items and locations (or orders) with their blocker.
    /// </remarks>
    internal override async Task<TypedError?> SettleCostingAsync(DemoRun run, IReadOnlyList<ExecutionResult> results, DateOnly day, DateOnly workingDay, DateTimeOffset instant, CancellationToken cancellationToken)
    {
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        while (true)
        {
            var pending = await CostPendingAsync(run, day, workingDay, cancellationToken).ConfigureAwait(false);
            if (pending.Count == 0)
            {
                return null;
            }

            if (System.Diagnostics.Stopwatch.GetElapsedTime(started) >= QuiescenceTimeout)
            {
                return new TypedError(
                    "demo.costing-timeout",
                    "The server's costing has not caught up; check that its costing workers are running.",
                    rule: "costing-quiescent",
                    args: new Dictionary<string, string>(StringComparer.Ordinal) { ["pending"] = string.Join(", ", pending.Take(10)) });
            }

            await Task.Delay(QuiescencePoll, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>What the server has not costed yet: <c>{item} {location} {blocker}</c> or <c>{order} {blocker}</c>; empty when quiescent.</summary>
    private async Task<IReadOnlyList<string>> CostPendingAsync(DemoRun run, DateOnly day, DateOnly workingDay, CancellationToken cancellationToken)
    {
        var owner = _tokens[DemoActorRole.Owner].Credential;
        using (var response = await GetAsync("queries/cost.pending?limit=500", owner, run.Company.Value, cancellationToken).ConfigureAwait(false))
        {
            EnsureOk(response, "/queries/cost.pending");
            var rows = JsonNode.Parse(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false)) as JsonArray ?? [];
            if (rows.Count > 0)
            {
                return [.. rows.Select(r => $"{r?["itemNo"]?.GetValue<string>()} {r?["locationCode"]?.GetValue<string>()} cost.pending")];
            }
        }

        using (var response = await GetAsync("queries/production.wip?limit=500", owner, run.Company.Value, cancellationToken).ConfigureAwait(false))
        {
            if (response.IsSuccessStatusCode)
            {
                var rows = JsonNode.Parse(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false)) as JsonArray ?? [];
                var orders = rows.Where(r => r?["costPending"]?.GetValueKind() == JsonValueKind.True).Select(r => $"{r?["orderNo"]?.GetValue<string>()} production.cost-pending").ToArray();
                if (orders.Length > 0)
                {
                    return orders;
                }
            }
        }

        // The month's close blockers, simulated as the owner: other blockers of an open month are not costing's. After
        // setup the day is the one before Start, whose month setup closed; a closed month answers period.already-closed and
        // no cost blocker, so Start's month (where the opening stock is dated) is simulated instead.
        var month = new DateOnly(day.Year, day.Month, 1);
        var first = new DateOnly(run.Start.Year, run.Start.Month, 1);
        if (month < first)
        {
            month = first;
        }

        var body = new JsonObject
        {
            ["steps"] = new JsonArray(new JsonObject
            {
                ["command"] = "period.close",
                ["input"] = new JsonObject
                {
                    ["commandId"] = run.Id("engine@1", string.Create(CultureInfo.InvariantCulture, $"costing-wait/{day:yyyy-MM-dd}")).ToString("D", CultureInfo.InvariantCulture),
                    ["start"] = month.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                },
            }),
            ["provenance"] = new JsonObject
            {
                ["reason"] = "Check that the server's costing has caught up before the next stage.",
                ["sources"] = new JsonArray(new JsonObject { ["kind"] = DemoSources.Kind, ["id"] = $"{run.Scenario}/costing" }),
            },
        }.ToJsonString();
        using var simulated = await SendAuthorizedAsync(
            () => new HttpRequestMessage(HttpMethod.Post, "simulate") { Content = new StringContent(body, Encoding.UTF8, "application/json") },
            owner,
            run.Company.Value,
            cancellationToken).ConfigureAwait(false);
        var text = await simulated.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

        // A simulation answers 200, or 422 with the plan's steps when the close is refused (its blockers). Anything else (a
        // refused token or scope, a bad request, a server error) says nothing about costing and must never read as quiescent.
        var answer = simulated.StatusCode is HttpStatusCode.OK or HttpStatusCode.UnprocessableEntity ? JsonNode.Parse(text) as JsonObject : null;
        if (answer is null || !answer.ContainsKey("steps"))
        {
            throw new HttpRequestException(
                string.Create(CultureInfo.InvariantCulture, $"POST /simulate answered {(int)simulated.StatusCode} without a simulation."), null, simulated.StatusCode);
        }

        // Each cost blocker with the order and period it names, if any (production's blockers carry them in args).
        var found = new List<(string Code, string? Order, string? Period)>();
        Blockers(answer, found);
        var current = workingDay.ToString("yyyy-MM", CultureInfo.InvariantCulture);
        if (found.Any(b => b.Code == VarianceUnsettled && b.Period == current))
        {
            // Erratum DME35 (replaces DME25): an order still released with an output in the month of the last working day
            // on or before the stage day is listed until M1 closes it on the next working day, and that month has not ended
            // for the run's work. An earlier month has ended: the server's period-end pass settles it, so it counts.
            var open = await ReleasedOrdersAsync(run, cancellationToken).ConfigureAwait(false);
            found.RemoveAll(b => b.Code == VarianceUnsettled && b.Period == current && b.Order is { } o && open.Contains(o));
        }

        return [.. found.Select(b => b.Order is null ? $"{month:yyyy-MM} {b.Code}" : $"{month:yyyy-MM} {b.Order} {b.Code}").Distinct(StringComparer.Ordinal)];
    }

    private const string VarianceUnsettled = "production.variance-unsettled";

    /// <summary>The numbers of the company's released production orders, every page of <c>production.order-list</c>.</summary>
    private async Task<HashSet<string>> ReleasedOrdersAsync(DemoRun run, CancellationToken cancellationToken)
    {
        var owner = _tokens[DemoActorRole.Owner].Credential;
        var open = new HashSet<string>(StringComparer.Ordinal);
        string? after = null;
        do
        {
            var path = "queries/production.order-list?status=released&limit=500" + (after is null ? string.Empty : "&after=" + Uri.EscapeDataString(after));
            using var response = await GetAsync(path, owner, run.Company.Value, cancellationToken).ConfigureAwait(false);
            EnsureOk(response, "/queries/production.order-list");
            var rows = JsonNode.Parse(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false)) as JsonArray ?? [];
            open.UnionWith(rows.Select(r => r?["orderNo"]?.GetValue<string>()).OfType<string>());
            after = response.Headers.TryGetValues(ReadPaths.NextPageHeader, out var next) ? next.FirstOrDefault() : null;
        }
        while (after is not null);

        return open;
    }

    /// <summary>Every error in an answer whose code is a cost blocker, with its <c>order</c> and <c>period</c> args when it has them, depth first.</summary>
    private static void Blockers(JsonNode? node, List<(string Code, string? Order, string? Period)> found)
    {
        switch (node)
        {
            case JsonObject o:
                if (o["code"] is JsonValue v && v.TryGetValue<string>(out var code) && CostBlockers.Contains(code, StringComparer.Ordinal))
                {
                    found.Add((
                        code,
                        o["args"]?["order"] is JsonValue order && order.TryGetValue<string>(out var no) ? no : null,
                        o["args"]?["period"] is JsonValue period && period.TryGetValue<string>(out var month) ? month : null));
                }

                foreach (var (_, value) in o)
                {
                    Blockers(value, found);
                }

                break;
            case JsonArray a:
                foreach (var item in a)
                {
                    Blockers(item, found);
                }

                break;
            default:
                break;
        }
    }

    /// <inheritdoc />
    /// <remarks>
    /// The query route, every page by <c>X-Next-After</c>, as the owner. A 400 is the read's refusal: its errors are the
    /// body's; any other failure is the server's (<c>demo.target-unavailable</c>).
    /// </remarks>
    internal override async Task<PlanningReadResult> ReadProposalsAsync(DemoRun run, DateOnly day, IReadOnlyDictionary<string, string> filters, CancellationToken cancellationToken)
    {
        var owner = _tokens[DemoActorRole.Owner].Credential;
        var query = string.Join("&", filters.Select(f => Uri.EscapeDataString(f.Key) + "=" + Uri.EscapeDataString(f.Value)));
        var rows = new List<PlannedProposal>();
        string? after = null;
        do
        {
            var path = string.Create(CultureInfo.InvariantCulture, $"queries/planning.proposals?{query}&limit=500") + (after is null ? string.Empty : "&after=" + Uri.EscapeDataString(after));
            using var response = await GetAsync(path, owner, run.Company.Value, cancellationToken).ConfigureAwait(false);
            var text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.BadRequest)
            {
                var refused = JsonSerializer.Deserialize<ErrorResponse>(text, ContractJson.Options);
                return new PlanningReadResult([], refused?.Errors is { Count: > 0 } errors ? errors : [new TypedError("query.refused", text)]);
            }

            EnsureOk(response, "/queries/planning.proposals");
            using var document = JsonDocument.Parse(text);
            rows.AddRange(document.RootElement.EnumerateArray().Select(Proposal));
            after = response.Headers.TryGetValues(ReadPaths.NextPageHeader, out var next) ? next.FirstOrDefault() : null;
        }
        while (after is not null);

        return new PlanningReadResult(rows, []);
    }

    /// <inheritdoc />
    /// <remarks>
    /// <c>GET /queries/activity.list</c> as the owner, newest first, every page until a row whose actor is not a system
    /// actor (the costing workers are).
    /// </remarks>
    internal override async Task<Guid?> LastIssuedCommandAsync(DemoRun run, CancellationToken cancellationToken)
    {
        var owner = _tokens[DemoActorRole.Owner].Credential;
        string? after = null;
        do
        {
            var path = "queries/activity.list?limit=500" + (after is null ? string.Empty : "&after=" + Uri.EscapeDataString(after));
            using var response = await GetAsync(path, owner, run.Company.Value, cancellationToken).ConfigureAwait(false);
            EnsureOk(response, "/queries/activity.list");
            var rows = JsonNode.Parse(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false)) as JsonArray ?? [];
            if (rows.FirstOrDefault(r => r?["actorKind"]?.GetValue<string>() != "system") is { } row
                && Guid.TryParse(row["id"]?.GetValue<string>(), CultureInfo.InvariantCulture, out var id))
            {
                return id;
            }

            after = response.Headers.TryGetValues(ReadPaths.NextPageHeader, out var next) ? next.FirstOrDefault() : null;
        }
        while (after is not null);

        return null;
    }

    /// <inheritdoc />
    /// <remarks><c>GET /records/planning-proposal-set/{setId}</c> as the owner; 404 when the company has no such set.</remarks>
    internal override async Task<StoredProposalSet?> FindProposalSetAsync(DemoRun run, string setId, CancellationToken cancellationToken)
    {
        var owner = _tokens[DemoActorRole.Owner].Credential;
        using var response = await GetAsync("records/planning-proposal-set/" + Uri.EscapeDataString(setId), owner, run.Company.Value, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        var text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        EnsureOk(response, "/records/planning-proposal-set");
        using var document = JsonDocument.Parse(text);
        var values = document.RootElement.GetProperty("values");
        var proposals = values.TryGetProperty("proposals", out var list) && list.ValueKind == JsonValueKind.Array ? list.EnumerateArray().Select(p =>
        {
            var x = Proposal(p);
            return new ProposalInput(x.Id, x.Kind, x.ItemNo, x.DueDate, x.Quantity, Dec(p, "batches"), x.StartDate, x.OrderDate, Str(p, "bomAlternative"), x.VendorId, x.UnitPrice, x.Currency);
        }).ToArray() : [];
        return new StoredProposalSet(Str(values, "basis"), proposals);
    }

    /// <summary>The fields of a proposal as the query row or the set record writes them (camelCase).</summary>
    private static PlannedProposal Proposal(JsonElement p) => new(
        Str(p, "id") ?? string.Empty,
        Str(p, "kind") == "production" ? ProposalKind.Production : ProposalKind.Purchase,
        Str(p, "itemNo") ?? string.Empty,
        Str(p, "alternative"),
        Str(p, "vendorId") is { } vendor ? Guid.Parse(vendor, CultureInfo.InvariantCulture) : null,
        Str(p, "currency"),
        Dec(p, "unitPrice"),
        Dec(p, "quantity") ?? 0m,
        Day(p, "startDate"),
        Day(p, "orderDate"),
        Day(p, "dueDate") ?? default,
        Str(p, "basis") ?? string.Empty);

    private static string? Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static decimal? Dec(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDecimal() : null;

    private static DateOnly? Day(JsonElement e, string name) =>
        Str(e, name) is { Length: >= 10 } d ? DateOnly.ParseExact(d[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture) : null;

    /// <summary>The ledger fingerprint's lines over the G/L detail route (2.6): every primary-ledger line of the company.</summary>
    internal async Task<IReadOnlyList<LedgerLine>> LedgerAsync(DemoRun run, CancellationToken cancellationToken)
    {
        var lines = new List<LedgerLine>();
        var from = new DateOnly(2000, 1, 1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        var to = run.Today.AddYears(1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        string? after = null;
        do
        {
            var query = $"reports/gl-detail?from={from}&to={to}&limit=500" + (after is null ? string.Empty : "&after=" + Uri.EscapeDataString(after));
            using var response = await GetAsync(query, _tokens[DemoActorRole.Owner].Credential, run.Company.Value, cancellationToken).ConfigureAwait(false);
            var text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            EnsureOk(response, "/reports/gl-detail");

            var page = JsonSerializer.Deserialize<GlDetailPage>(text, ContractJson.Options)!;
            lines.AddRange(page.Accounts.SelectMany(a => a.Lines.Select(l => new LedgerLine(l.PostingDate, l.DocumentNo, a.Account, l.Amount, l.Party?.ToString()))));
            after = page.Next;
        }
        while (after is not null);

        return lines;
    }

    private static TypedError Unavailable(string reason) => new(
        "demo.target-unavailable",
        "The server does not answer as a New Day server.",
        "--url",
        "server-answers",
        args: new Dictionary<string, string> { ["reason"] = reason });

    private static string Describe(DemoActorRole role, Token token) =>
        token.Role == role ? $"{role} ({token.Subject})" : $"{role} (the {token.Role.ToString().ToLowerInvariant()}'s token, {token.Subject})";

    private static TypedError NotPermitted(DemoActorRole role, Token token, IEnumerable<string> missing) => new(
        "demo.not-permitted",
        "The actor may not run every command the scenario needs.",
        args: new Dictionary<string, string> { ["actor"] = Describe(role, token), ["commands"] = string.Join(", ", missing) });

    /// <summary>Reads the token's principal, scopes and sign-in time (<c>GET /api/identity/me</c>).</summary>
    private async Task<TypedError?> SignInAsync(DemoActorRole role, Credential token, CancellationToken cancellationToken)
    {
        using var response = await GetAsync(IdentityPaths.Me.TrimStart('/'), token, null, cancellationToken).ConfigureAwait(false);
        var text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            return new TypedError(
                "demo.not-permitted",
                "The actor may not run every command the scenario needs.",
                rule: "token-accepted",
                args: new Dictionary<string, string>
                {
                    ["actor"] = role.ToString(),
                    ["commands"] = "*",
                    ["reason"] = string.Create(CultureInfo.InvariantCulture, $"GET {IdentityPaths.Me} answered {(int)response.StatusCode}"),
                });
        }

        var me = JsonSerializer.Deserialize<IdentityMe>(text, ContractJson.Options)!;
        token.ClientId = me.ClientId;
        _tokens[role] = new Token(role, token, me.Subject, me.Kind, me.Scopes.ToHashSet(StringComparer.Ordinal), me.SignedInAt);
        return null;
    }

    /// <summary>1.4: without the accountant's token the owner acts for the accountant; without the agent's, the accountant's (or else the owner's).</summary>
    private void Substitute()
    {
        var owner = _tokens[DemoActorRole.Owner];
        if (_tokens.TryAdd(DemoActorRole.Accountant, owner))
        {
            _substitutions.Add("No accountant token (NEWDAY_ACCOUNTANT_TOKEN): the owner acts for the accountant.");
        }

        if (!_tokens.ContainsKey(DemoActorRole.Agent))
        {
            var by = _tokens[DemoActorRole.Accountant];
            _tokens[DemoActorRole.Agent] = by;
            _substitutions.Add($"No agent token (NEWDAY_AGENT_TOKEN): the {by.Role.ToString().ToLowerInvariant()} acts for the agent.");
        }
    }

    /// <summary>No company of the tenant has a registration number outside the fake range; Demo OÜ is exempt by id (1.3).</summary>
    private async Task<TypedError?> RealCompanyAsync(CancellationToken cancellationToken)
    {
        using var response = await GetAsync("companies", _tokens[DemoActorRole.Owner].Credential, null, cancellationToken).ConfigureAwait(false);
        var text = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            return Unavailable(string.Create(CultureInfo.InvariantCulture, $"GET /companies answered {(int)response.StatusCode}."));
        }

        foreach (var company in JsonSerializer.Deserialize<CompanyResponse[]>(text, ContractJson.Options) ?? [])
        {
            if (company.Id != DevTenant.DemoCompanyId && !FakeData.IsFakeRegistryCode(company.RegistrationNumber))
            {
                return new TypedError(
                    "demo.real-company-present",
                    "The tenant holds a real company; demo data is not mixed with real books.",
                    "--url",
                    "fake-companies-only",
                    args: new Dictionary<string, string> { ["company"] = company.Id.ToString("D", CultureInfo.InvariantCulture) + " " + company.Name });
            }
        }

        return null;
    }

    /// <summary>The token scopes of 2.6: every command each actor will send is covered by a scope its token carries.</summary>
    private TypedError? Scopes(DemoRun run)
    {
        var scopes = ScopeCatalog.Default;
        foreach (var role in new[] { DemoActorRole.Owner, DemoActorRole.Accountant, DemoActorRole.Agent })
        {
            var token = _tokens[role];
            var missing = DemoAccess.Needed(role, run)
                .Where(c => c != AssignRoleCommand)
                .SelectMany(c => c.EndsWith(".*", StringComparison.Ordinal) ? CommandsStartingWith(c[..^1]) : [c])
                .Where(c => scopes.ScopeFor(c) is { } scope && !token.Scopes.Contains(scope))
                .ToArray();
            if (missing.Length > 0)
            {
                return NotPermitted(role, token, missing);
            }
        }

        return null;
    }

    private static IEnumerable<string> CommandsStartingWith(string prefix) =>
        Catalog.Value.Commands.Values.Where(n => n.StartsWith(prefix, StringComparison.Ordinal)).Order(StringComparer.Ordinal);

    private async Task<HttpResponseMessage> GetAsync(string path, Credential token, Guid? company, CancellationToken cancellationToken)
    {
        var delay = TimeSpan.FromSeconds(1);
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                var response = await SendAuthorizedAsync(() => new HttpRequestMessage(HttpMethod.Get, path), token, company, cancellationToken).ConfigureAwait(false);
                if (attempt < MaxRetries && response.StatusCode is HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout)
                {
                    response.Dispose();
                    await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
                    delay *= 2;
                    continue;
                }

                return response;
            }
            catch (Exception e) when (attempt < MaxRetries && !cancellationToken.IsCancellationRequested && e is HttpRequestException or IOException)
            {
                await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
                delay *= 2;
            }
        }
    }

    private static string? RefreshToken(DemoRunSettings settings, string variable) =>
        settings.EnvironmentVariables(variable) is { Length: > 0 } refresh ? refresh : null;

    /// <summary>
    /// Sends a request with the credential's current access token. A 401 is answered once by refreshing the credential
    /// (<see cref="RefreshAsync"/>) and sending a request built the same way with the new token (1.4, erratum E17);
    /// without a refresh, or when it is refused, the 401 is returned as it came.
    /// </summary>
    private async Task<HttpResponseMessage> SendAuthorizedAsync(Func<HttpRequestMessage> build, Credential token, Guid? company, CancellationToken cancellationToken)
    {
        var used = token.Access;
        HttpResponseMessage response;
        using (var request = build())
        {
            Authorize(request, used, company);
            response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }

        if (response.StatusCode != HttpStatusCode.Unauthorized || !await RefreshAsync(token, used, cancellationToken).ConfigureAwait(false))
        {
            return response;
        }

        response.Dispose();
        using var again = build();
        Authorize(again, token.Access, company);
        return await _http.SendAsync(again, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Redeems the credential's refresh token at <c>POST /connect/token</c> for the client the token was issued to, as the
    /// web client does, and keeps the new access token and the rotated refresh token. One refresh per expired token: a
    /// caller whose token another caller has already replaced uses the new one. False when there is no refresh token or
    /// client, or the token service refuses it.
    /// </summary>
    private async Task<bool> RefreshAsync(Credential token, string expired, CancellationToken cancellationToken)
    {
        await token.Gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (token.Access != expired)
            {
                return true;
            }

            if (token.Refresh is not { } refresh || token.ClientId is not { } clientId)
            {
                return false;
            }

            using var form = new FormUrlEncodedContent(
            [
                new("grant_type", "refresh_token"),
                new("client_id", clientId),
                new("refresh_token", refresh),
            ]);
            using var response = await _http.PostAsync(IdentityPaths.Token.TrimStart('/'), form, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return false;
            }

            JsonNode? answer;
            try
            {
                answer = JsonNode.Parse(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
            }
            catch (JsonException)
            {
                return false;
            }

            if (answer?["access_token"] is not JsonValue access || access.GetValueKind() != JsonValueKind.String)
            {
                return false;
            }

            token.Access = access.GetValue<string>();
            if (answer["refresh_token"] is JsonValue rotated && rotated.GetValueKind() == JsonValueKind.String)
            {
                token.Refresh = rotated.GetValue<string>();
            }

            return true;
        }
        finally
        {
            token.Gate.Release();
        }
    }

    /// <summary>Throws when a read was not answered with success, naming the route and the status (the run reports it).</summary>
    private static void EnsureOk(HttpResponseMessage response, string route)
    {
        if (!response.IsSuccessStatusCode)
        {
            throw new HttpRequestException(
                string.Create(CultureInfo.InvariantCulture, $"GET {route} answered {(int)response.StatusCode}."), null, response.StatusCode);
        }
    }

    private static void Authorize(HttpRequestMessage request, string token, Guid? company)
    {
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        if (company is { } id && id != Guid.Empty)
        {
            request.Headers.TryAddWithoutValidation(IdentityPaths.CompanyHeader, id.ToString("D", CultureInfo.InvariantCulture));
        }
    }

    /// <summary>The plan as <c>POST /plans</c> takes it: steps by contract name, the plan id, the reason and the claimed demo source.</summary>
    private static string PlanBody(DemoPlan plan)
    {
        var steps = new JsonArray();
        foreach (var command in plan.Plan.Commands)
        {
            steps.Add(new JsonObject
            {
                ["command"] = Catalog.Value.CommandName(command.GetType()) ?? ContractNameAttribute.Of(command.GetType()),
                ["input"] = JsonSerializer.SerializeToNode(command, command.GetType(), ContractJson.Options),
            });
        }

        var sources = new JsonArray();
        foreach (var source in plan.Provenance.Sources)
        {
            sources.Add(new JsonObject { ["kind"] = source.Kind, ["id"] = source.Id });
        }

        return new JsonObject
        {
            ["steps"] = steps,
            ["planId"] = plan.Plan.PlanId.ToString("D", CultureInfo.InvariantCulture),
            ["provenance"] = new JsonObject { ["reason"] = plan.Provenance.Reason, ["sources"] = sources },
        }.ToJsonString();
    }

    /// <summary>The server's answer as the kernel's result: events and records typed again from the catalog.</summary>
    private ExecutionResult Read(DemoPlan plan, ExecutionMode mode, HttpStatusCode status, string text)
    {
        JsonNode? json;
        try
        {
            json = JsonNode.Parse(text);
        }
        catch (JsonException)
        {
            json = null;
        }

        if (json is JsonObject o && o.ContainsKey("steps") && o.ContainsKey("committed"))
        {
            var result = JsonSerializer.Deserialize<CommandResult>(text, ContractJson.Options)!;
            var steps = result.Steps.Select(s => new StepResult(
                    _sent.TryGetValue(s.CommandId, out var command) ? command : new ServerStep(s.CommandId, s.Command),
                    [.. s.Events.Select(Event)],
                    [],
                    s.Numbers,
                    s.Errors,
                    [])
                {
                    Records = [.. s.Records.Select(Record)],
                    Warnings = s.Warnings,
                })
                .ToList();
            if (steps.Count == 0 && result.Errors.Count > 0)
            {
                steps.Add(new StepResult(plan.Plan.Commands[0], [], [], [], result.Errors, []));
            }

            return new ExecutionResult(result.PlanId, mode, result.Committed, result.Duplicate, steps)
            {
                Policy = result.Policy is { } p ? new PolicyDecision(p.Level, p.Rule, p.PolicyVersion, p.ConsequenceClass, p.ApprovalId, p.NoticeId) : null,
            };
        }

        IReadOnlyList<TypedError> errors = json?["errors"] is JsonArray array
            ? [.. array.Select(e => e.Deserialize<TypedError>(ContractJson.Options)!)]
            : json?["code"] is not null
                ? [json.Deserialize<TypedError>(ContractJson.Options)!]
                : [new TypedError("demo.server-error", string.Create(CultureInfo.InvariantCulture, $"The server answered {(int)status} {status}."), rule: "server-answers")];
        return new ExecutionResult(plan.Plan.PlanId, mode, false, false, [new StepResult(plan.Plan.Commands[0], [], [], [], errors, [])]);
    }

    private static EmittedEvent Event(EventOutcome outcome)
    {
        var type = Catalog.Value.EventType(outcome.Type) ?? throw new InvalidOperationException($"The server answered an event {outcome.Type} no installed module defines.");
        return new EmittedEvent(StreamId.Parse(outcome.Stream), (Event)outcome.Data.Deserialize(type, ContractJson.Options)!);
    }

    private static SavedRecord Record(RecordOutcome outcome)
    {
        var stream = StreamId.Parse(outcome.Record);
        var type = Catalog.Value.StateType(stream.Category) ?? typeof(JsonElement);
        return new SavedRecord(stream, outcome.Version, outcome.Data.Deserialize(type, ContractJson.Options)!);
    }

    /// <summary>A step the server added to the plan (a follow-up of a reaction): the answer names it, without its input.</summary>
    /// <param name="CommandId">The step's command id.</param>
    /// <param name="Name">The step's contract name.</param>
    internal sealed record ServerStep(Guid CommandId, string Name) : Command(CommandId);

    private void Pend(IEnumerable<Guid> vendors)
    {
        lock (_gate)
        {
            _pending.UnionWith(vendors);
        }
    }

    /// <summary>
    /// A token as the generator holds it: the access token it sends, the refresh token that renews it (null when none was
    /// given) and the client it was issued to (from <c>GET /api/identity/me</c>). One instance per token, shared by every
    /// actor it stands in for, so an expired token is refreshed once for all of them.
    /// </summary>
    private sealed class Credential(string access, string? refresh)
    {
        public string Access { get; set; } = access;

        public string? Refresh { get; set; } = refresh;

        public string? ClientId { get; set; }

        public SemaphoreSlim Gate { get; } = new(1, 1);
    }

    /// <summary>One actor's token as the server sees it.</summary>
    private sealed record Token(DemoActorRole Role, Credential Credential, string Subject, ActorKind Kind, IReadOnlySet<string> Scopes, DateTimeOffset? SignedInAt);
}
