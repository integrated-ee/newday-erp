using System.Diagnostics;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using NewDay.Contracts;
using NewDay.Host.Identity;
using NewDay.Host.Tests.Identity;
using NewDay.Kernel;
using NewDay.Modules.TaxReturns;
using static NewDay.Host.Tests.Identity.ReadSurface;

namespace NewDay.Host.Tests;

/// <summary>
/// The books of <see cref="VatReconciliationHost"/>, with a second company of the same tenant and a company of another
/// tenant, whose only person is <see cref="Outsider"/>. Needs Docker.
/// </summary>
public sealed class VatReconciliationBusyBooks : IAsyncLifetime
{
    /// <summary>A person of the other tenant, with every role there and none in the dev tenant.</summary>
    internal const string Outsider = "outsider@dev";

    internal static readonly Guid OtherCompany = new("0d000000-0000-4000-8000-0000000095c2");

    internal static readonly Guid OtherTenantsCompany = new("0d000000-0000-4000-8000-0000000095c3");

    private static readonly Guid OtherTenant = new("0d000000-0000-4000-8000-0000000095f2");

    private readonly VatReconciliationHost _books = new();

    internal string Database => _books.Database;

    public async ValueTask InitializeAsync()
    {
        await _books.InitializeAsync();
        var kernel = KernelOf(_books.Host);
        await GivenAsync(kernel, OtherCompany, CompanyPlan(OtherCompany, "Teine OÜ", "12345685"));

        var abroad = Seed(OtherTenantsCompany) with { Tenant = new TenantId(OtherTenant) };
        var created = await kernel.ExecuteAsync(abroad, CompanyPlan(OtherTenantsCompany, "Kolmas OÜ", "12345693"), Ct);
        Assert.True(created.Committed && created.Succeeded, "Test setup must commit; got " + KernelJson.Canonical(created.Errors));
        await _books.Host.UpdateIdentityAsync(db =>
        {
            var person = Guid.NewGuid();
            var since = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-30);
            db.Tenants.Add(new TenantRecord { Id = OtherTenant, Slug = "other", Name = "Other tenant" });
            db.Persons.Add(new PersonRecord { Id = person, Issuer = DevTenant.DevIssuer, Subject = Outsider, Email = Outsider, DisplayName = "Outsider" });
            db.PermissionSets.Add(new PermissionSetRecord { Id = Guid.NewGuid(), TenantId = OtherTenant, Name = "Everything", Commands = ["*"] });
            db.Roles.Add(new RoleRecord { Id = Guid.NewGuid(), TenantId = OtherTenant, Name = "Admin", PermissionSets = ["Everything"] });
            db.RoleAssignments.Add(new RoleAssignmentRecord { Id = Guid.NewGuid(), TenantId = OtherTenant, PrincipalId = person, Role = "Admin", ValidFrom = since });
            db.Memberships.Add(new MembershipRecord { Id = Guid.NewGuid(), TenantId = OtherTenant, PersonId = person, Status = MembershipStatus.Active, ValidFrom = since, GrantedBy = "test" });
            return Task.CompletedTask;
        });
    }

    public ValueTask DisposeAsync() => _books.DisposeAsync();
}

/// <summary>
/// SRE11 of docs/specs/standard-reports.md (#95): how many range reconciliations a server reads at once, on the real host
/// with the PostgreSQL kernel and the token service, by the route and by the tool. A read is kept in progress by locking the
/// journal (<see cref="LockedTables"/>), never by timing. Each test has its own server, on the same books. Needs Docker.
/// </summary>
public sealed class VatReconciliationBusyTests(VatReconciliationBusyBooks books) : IClassFixture<VatReconciliationBusyBooks>
{
    private const string Route = "route";

    private const string Tool = "tool";

    private const string ToolName = "get_vat_reconciliation";

    private static readonly string[] Surfaces = [Route, Tool];

    private static readonly Question TwoMonths = new("KMD", "2026-11-01", "2026-12-31");

    /// <summary>The options of a server that reads one at a time and refuses a further one at once.</summary>
    private static readonly TaxReturnReadOptions OneAndNoWait = new() { MaxConcurrentReconciliations = 1, ReconciliationWait = TimeSpan.Zero };

    /// <summary>The whole error of the refusal: no field, no args and no suggested command.</summary>
    private static readonly JsonNode Busy = JsonSerializer.SerializeToNode(
        new TypedError("vat.reconciliation-busy", "The server is already reading as many VAT reconciliations as it can at once.", rule: "reconciliation-slots"),
        ContractJson.Options)!;

    /// <summary>The options of a server that reads one at a time, and where a further one waits longer than any test does.</summary>
    private static readonly TaxReturnReadOptions OneAndLongWait = new() { MaxConcurrentReconciliations = 1, ReconciliationWait = TimeSpan.FromMinutes(5) };

    /// <summary>What is asked for; a date that is null is left out.</summary>
    private sealed record Question(string ReturnCode, string? From, string To);

    private sealed record Caller(string Token, Guid Company);

    /// <summary>What the route or the tool answered: the report, or the only error of a refusal.</summary>
    private sealed record Answer(HttpStatusCode Status, TimeSpan? RetryAfter, JsonObject? Report, JsonObject? Error)
    {
        public override string ToString() => $"{(int)Status} {(Report ?? Error)?.ToJsonString()}";
    }

    /// <summary>A server on the class's books, with callers of its own.</summary>
    private sealed class ServerUnderTest(IdentityTestHost host, string database, string name) : IAsyncDisposable
    {
        public Task<LockedTables> LockAsync(string[] tables) => LockedTables.LockAsync(database, name, tables);

        /// <summary>The accountant in the company whose books are VAT-data.</summary>
        public async Task<Caller> AccountantAsync() => await SignInAsync(DevTenant.Accountant, VatReconciliationHost.ReaderScopes, Demo);

        /// <summary>Three callers who share nothing but the server: other people, in other companies, one in another tenant.</summary>
        public async Task<Caller[]> EveryoneAsync() =>
        [
            await AccountantAsync(),
            await SignInAsync(DevTenant.Admin, "openid reporting.read", VatReconciliationBusyBooks.OtherCompany),
            await SignInAsync(VatReconciliationBusyBooks.Outsider, "openid reporting.read", VatReconciliationBusyBooks.OtherTenantsCompany),
        ];

        public async Task<Caller> SignInAsync(string user, string scopes, Guid company) =>
            new((await host.SignInWebAsync(user, scopes)).RequireAccessToken(), company);

        /// <summary>Asks for a reconciliation by the route or by the tool; cancelling <paramref name="gone"/> is its client going away.</summary>
        public async Task<Answer> AskAsync(string surface, Caller caller, Question? question = null, CancellationTokenSource? gone = null)
        {
            var (returnCode, from, to) = question ?? TwoMonths;
            using var client = CancellationTokenSource.CreateLinkedTokenSource(Ct, gone?.Token ?? CancellationToken.None);
            if (surface == Route)
            {
                using var get = Get($"/vat/reconciliation/{returnCode}?{(from is null ? "" : $"from={from}&")}to={to}", caller);
                using var response = await host.Client.SendAsync(get, client.Token);
                var body = Obj(JsonNode.Parse(await response.Content.ReadAsStringAsync(client.Token)));
                var refused = response.StatusCode != HttpStatusCode.OK;
                return new Answer(response.StatusCode, response.Headers.RetryAfter?.Delta, refused ? null : body, refused ? OnlyError(body) : null);
            }

            var arguments = new JsonObject { ["returnCode"] = returnCode, ["to"] = to };
            if (from is not null)
            {
                arguments["from"] = from;
            }

            using var call = McpWire.Post(caller.Token, McpWire.Json(McpWire.ToolCall(2, ToolName, arguments)), caller.Company.ToString("D"));
            using var answer = await host.Client.SendAsync(call, client.Token);
            var result = await McpWire.ToolResultAsync(answer, ToolName);
            var content = Obj(result["structuredContent"]);
            var error = result["isError"]?.GetValue<bool>() == true;
            return new Answer(answer.StatusCode, answer.Headers.RetryAfter?.Delta, error ? null : content, error ? OnlyError(content) : null);
        }

        /// <summary>
        /// Asks for November's page, which reads the journal and has no limit. Once it is at the journal, a reconciliation
        /// asked for before it would be there too, had it not to wait for a place.
        /// </summary>
        public async Task<HttpStatusCode> AskForThePageAsync(Caller caller, CancellationTokenSource? gone = null)
        {
            using var client = CancellationTokenSource.CreateLinkedTokenSource(Ct, gone?.Token ?? CancellationToken.None);
            using var get = Get("/vat/periods/KMD/2026-11-01", caller);
            using var response = await host.Client.SendAsync(get, client.Token);
            return response.StatusCode;
        }

        private static HttpRequestMessage Get(string path, Caller caller)
        {
            var get = new HttpRequestMessage(HttpMethod.Get, path);
            get.Headers.Authorization = new("Bearer", caller.Token);
            get.Headers.TryAddWithoutValidation(IdentityPaths.CompanyHeader, caller.Company.ToString("D"));
            return get;
        }

        private static JsonObject OnlyError(JsonObject body) => Obj(Assert.Single(Arr(body["errors"])));

        public ValueTask DisposeAsync() => host.DisposeAsync();
    }

    /// <summary>Starts a server with these options; null is the module as it ships.</summary>
    private async Task<ServerUnderTest> StartAsync(TaxReturnReadOptions? options)
    {
        var name = "busy-" + Guid.NewGuid().ToString("N")[..12];
        var host = await IdentityTestHost.StartOnDatabaseAsync(
            LockedTables.NamedAs(books.Database, name),
            modules: VatReconciliationHost.Modules(options is null ? new TaxReturnsModule() : new TaxReturnsModule(options)),
            services: LockedTables.WithoutBackgroundServices);
        return new ServerUnderTest(host, books.Database, name);
    }

    /// <summary>The answer of a read that must not stay at the locked journal or wait for a place.</summary>
    private static async Task<Answer> NowAsync(Task<Answer> read)
    {
        Assert.True(await Task.WhenAny(read, Task.Delay(LockedTables.Patience, Ct)) == read, "The read must be answered while the journal is locked.");
        return await read;
    }

    /// <summary>
    /// Waits until a request that cannot be answered has ended: its client is gone or its statement failed. How it ended does
    /// not matter here: with a cancellation, the database driver's exception or a server error.
    /// </summary>
    private static async Task EndedAsync(Task request)
    {
        Assert.True(await Task.WhenAny(request, Task.Delay(LockedTables.Patience, Ct)) == request, "The request must have ended.");
        Assert.False(
            request.IsCompletedSuccessfully && request is not Task<Answer> { Result.Report: null },
            "The request must not have been answered for this test to say anything.");
    }

    /// <summary>The refusal of SRE11. The tool's is a tool result, which has no status and no header of its own.</summary>
    private static void AssertBusy(Answer answer, string surface)
    {
        Assert.True(JsonNode.DeepEquals(Busy, answer.Error), $"A further reconciliation must be refused with\n{Busy.ToJsonString()}\nand got\n{answer}");
        Assert.Equal(
            surface == Route ? (HttpStatusCode.ServiceUnavailable, TimeSpan.FromSeconds(10)) : (HttpStatusCode.OK, (TimeSpan?)null),
            (answer.Status, answer.RetryAfter));
    }

    private static void AssertSame(Answer expected, Answer actual) =>
        Assert.True(
            (expected.Status, expected.RetryAfter) == (actual.Status, actual.RetryAfter)
            && JsonNode.DeepEquals(expected.Report, actual.Report) && JsonNode.DeepEquals(expected.Error, actual.Error),
            $"expected {expected}\nactual   {actual}");

    // ---- How many ----------------------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(Route)]
    [InlineData(Tool)]
    public async Task SRE11a_while_one_is_read_any_other_is_refused_by_route_and_by_tool_in_every_company_and_tenant(string first)
    {
        // [SCENARIO] SRE11a.
        await using var server = await StartAsync(OneAndNoWait);
        var everyone = await server.EveryoneAsync();
        var usual = new List<Answer>();
        foreach (var caller in everyone)
        {
            usual.Add(await server.AskAsync(Route, caller));
            Assert.True(usual[^1].Report is not null, $"Each must be answered while the server is free; got {usual[^1]}");
        }

        await using var journal = await server.LockAsync(LockedTables.Journal);
        var reading = server.AskAsync(first, everyone[0]);
        await journal.ReachedByAsync(1, [reading]);

        foreach (var caller in everyone)
        {
            AssertBusy(await NowAsync(server.AskAsync(Route, caller)), Route);
            AssertBusy(await NowAsync(server.AskAsync(Tool, caller)), Tool);
        }

        Assert.Single(await journal.StatementsAsync());
        await journal.ReleaseAsync();
        AssertSame(usual[0], await reading);

        // Each was refused for the place alone. With only one, a place that is not given back at the end refuses the next.
        foreach (var (caller, i) in everyone.Select((c, i) => (c, i)))
        {
            AssertSame(usual[i], await server.AskAsync(Route, caller));
            AssertSame(usual[i], await server.AskAsync(Tool, caller));
        }
    }

    [Fact]
    public async Task SRE11b_with_two_places_two_are_read_at_once_and_a_third_is_refused()
    {
        // [SCENARIO] SRE11b.
        await using var server = await StartAsync(new TaxReturnReadOptions { MaxConcurrentReconciliations = 2, ReconciliationWait = TimeSpan.Zero });
        var everyone = await server.EveryoneAsync();
        await using var journal = await server.LockAsync(LockedTables.Journal);
        var first = server.AskAsync(Route, everyone[0]);
        await journal.ReachedByAsync(1, [first]);
        var second = server.AskAsync(Tool, everyone[1]);
        await journal.ReachedByAsync(2, [first, second]);

        AssertBusy(await NowAsync(server.AskAsync(Route, everyone[2])), Route);
        AssertBusy(await NowAsync(server.AskAsync(Tool, everyone[0])), Tool);

        await journal.ReleaseAsync();
        Assert.All([await first, await second, await server.AskAsync(Route, everyone[2])], a => Assert.True(a.Report is not null, a.ToString()));
    }

    // ---- Waiting -----------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task SRE11c_as_shipped_two_are_read_at_once_and_the_others_wait_without_reading_and_are_answered_in_turn()
    {
        // [SCENARIO] SRE11c.
        await using var server = await StartAsync(options: null);
        var everyone = await server.EveryoneAsync();
        var usual = new[] { await server.AskAsync(Route, everyone[0]), await server.AskAsync(Route, everyone[1]), await server.AskAsync(Route, everyone[2]) };
        await using var journal = await server.LockAsync(LockedTables.Journal);
        Task<Answer>[] reading = [server.AskAsync(Route, everyone[0]), server.AskAsync(Tool, everyone[1])];
        await journal.ReachedByAsync(2, reading);

        Task<Answer>[] waiting = [server.AskAsync(Route, everyone[2]), server.AskAsync(Tool, everyone[0]), server.AskAsync(Route, everyone[1])];
        var page = server.AskForThePageAsync(everyone[0]);
        await journal.ReachedByAsync(3, [.. reading, page]);
        await journal.StaysAtAsync(3);
        Assert.All(waiting, w => Assert.False(w.IsCompleted, "A further reconciliation waits for its place before it is answered."));

        await journal.ReleaseAsync();
        var answers = await Task.WhenAll([.. reading, .. waiting]);
        foreach (var (answer, caller) in answers.Zip([0, 1, 2, 0, 1]))
        {
            AssertSame(usual[caller], answer);
        }

        Assert.Equal(HttpStatusCode.OK, await page);
    }

    [Theory]
    [InlineData(Route)]
    [InlineData(Tool)]
    public async Task SRE11d_one_that_gets_no_place_in_the_time_it_may_wait_is_refused_then_and_not_before(string surface)
    {
        // [SCENARIO] SRE11d. The upper bound is far from the 2 seconds and below the default of 30: it tells the option from
        // the default, not a fast machine from a slow one.
        await using var server = await StartAsync(new TaxReturnReadOptions { MaxConcurrentReconciliations = 1, ReconciliationWait = TimeSpan.FromSeconds(2) });
        var accountant = await server.AccountantAsync();
        await using var journal = await server.LockAsync(LockedTables.Journal);
        var reading = server.AskAsync(Route, accountant);
        await journal.ReachedByAsync(1, [reading]);

        var clock = Stopwatch.StartNew();
        var refused = await NowAsync(server.AskAsync(surface, accountant));
        clock.Stop();

        AssertBusy(refused, surface);
        Assert.InRange(clock.Elapsed, TimeSpan.FromSeconds(1.9), TimeSpan.FromSeconds(28));
        Assert.Single(await journal.StatementsAsync());
        await journal.ReleaseAsync();
        Assert.True((await reading).Report is not null, "The one that was read is answered.");
    }

    // ---- What needs no place -----------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(Route)]
    [InlineData(Tool)]
    public async Task SRE11e_a_refusal_and_a_range_without_a_period_need_no_place_and_a_return_without_checks_does(string surface)
    {
        // [SCENARIO] SRE11e.
        await using var server = await StartAsync(OneAndNoWait);
        var accountant = await server.AccountantAsync();
        var withoutScope = await server.SignInAsync(DevTenant.Accountant, AccountantScopes, Demo);
        var withoutChecks = new Question("VD", "2026-11-01", "2026-12-31");
        (string Code, Caller Caller, Question Question)[] asked =
        [
            ("vat.return-unknown", accountant, new("KMDX", "2026-11-01", "2026-12-31")),
            ("vat.reconciliation-range-invalid", accountant, new("KMD", "2026-12-31", "2026-11-01")),
            ("vat.reconciliation-range-invalid", accountant, new("KMD", "1899-12-31", "2026-12-31")),
            ("vat.reconciliation-range-too-long", accountant, new("KMD", "2026-11-01", "2028-11-30")),
            ("contract.invalid-payload", accountant, new("KMD", null, "2026-12-31")),
            ("auth.missing-scope", withoutScope, TwoMonths),
            ("vat.reconciliation-no-period", accountant, new("KMD", "2026-11-02", "2026-11-30")),
        ];
        var usual = new List<Answer>();
        foreach (var (code, caller, question) in asked)
        {
            var answer = await server.AskAsync(surface, caller, question);
            Assert.Equal(code, Str((answer.Error ?? Obj(Assert.Single(Arr(answer.Report?["warnings"]))))["code"]));
            usual.Add(answer);
        }

        await using var journal = await server.LockAsync(LockedTables.Journal);
        var reading = server.AskAsync(Route, accountant);
        await journal.ReachedByAsync(1, [reading]);

        foreach (var ((_, caller, question), before) in asked.Zip(usual))
        {
            AssertSame(before, await NowAsync(server.AskAsync(surface, caller, question)));
        }

        AssertBusy(await NowAsync(server.AskAsync(surface, accountant, withoutChecks)), surface);
        await journal.ReleaseAsync();

        // None of them kept the only place, free or taken: the return without checks gets it now.
        Assert.True((await reading).Report is not null, "The one that was read is answered.");
        Assert.True((await server.AskAsync(surface, accountant, withoutChecks)).Report is not null, "The place is free again.");
    }

    // ---- When the place is free again --------------------------------------------------------------------------------------

    [Theory]
    [InlineData(Route, false)]
    [InlineData(Tool, false)]
    [InlineData(Route, true)]
    [InlineData(Tool, true)]
    public async Task SRE11f_when_a_read_fails_or_its_client_goes_away_the_one_that_waits_is_read(string surface, bool fails)
    {
        // [SCENARIO] SRE11f. The journal stays locked, so the first read cannot end in any other way.
        await using var server = await StartAsync(OneAndLongWait);
        var everyone = await server.EveryoneAsync();
        var usual = await server.AskAsync(Route, everyone[1]);
        await using var journal = await server.LockAsync(LockedTables.Journal);
        using var gone = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var first = server.AskAsync(surface, everyone[0], gone: gone);
        await journal.ReachedByAsync(1, [first]);
        var statement = Assert.Single(await journal.StatementsAsync());
        var next = server.AskAsync(Route, everyone[1]);
        var page = server.AskForThePageAsync(everyone[0]);
        await journal.ReachedByAsync(2, [first, page]);
        await journal.StaysAtAsync(2);
        Assert.False(next.IsCompleted, "The second one waits for the only place.");

        var moment = await journal.NowAsync();
        await (fails ? journal.FailAsync(statement) : gone.CancelAsync());
        await EndedAsync(first);

        await journal.ReachedByAsync(1, [next], since: moment);
        await journal.ReleaseAsync();
        AssertSame(usual, await next);
        Assert.Equal(HttpStatusCode.OK, await page);
    }

    [Fact]
    public async Task SRE11g_clients_that_go_away_while_they_wait_take_no_place()
    {
        // [SCENARIO] SRE11g. The journal stays locked, so a request whose client is gone would hold the place there, or never give
        // it back, and the next one would not get to the journal.
        await using var server = await StartAsync(OneAndLongWait);
        var everyone = await server.EveryoneAsync();
        var usual = await server.AskAsync(Route, everyone[0]);
        await using var journal = await server.LockAsync(LockedTables.Journal);
        using var firstGone = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var first = server.AskAsync(Route, everyone[0], gone: firstGone);
        await journal.ReachedByAsync(1, [first]);

        using var waitingGone = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        Task<Answer>[] waiting = [.. Surfaces.SelectMany(s => everyone.Select(c => server.AskAsync(s, c, gone: waitingGone)))];
        var page = server.AskForThePageAsync(everyone[0]);
        await journal.ReachedByAsync(2, [first, page]);
        await journal.StaysAtAsync(2);
        await waitingGone.CancelAsync();
        await firstGone.CancelAsync();
        await EndedAsync(first);

        var moment = await journal.NowAsync();
        var next = server.AskAsync(Route, everyone[0]);
        await journal.ReachedByAsync(1, [next], since: moment);
        await journal.StaysAtAsync(2);

        // The statement that came is the next one's, and not that of a client that is gone: the next one ends with it.
        await journal.FailAsync(Assert.Single(await journal.StatementsAsync(since: moment)));
        await EndedAsync(next);
        await journal.ReleaseAsync();
        AssertSame(usual, await server.AskAsync(Route, everyone[0]));
        Assert.Equal(HttpStatusCode.OK, await page);
        foreach (var left in waiting)
        {
            await EndedAsync(left);
        }
    }

    [Fact]
    public async Task SRE11h_a_read_keeps_its_place_while_it_reads_its_documents()
    {
        // [SCENARIO] SRE11h. The filed returns and the documents are read after the journal (SRE5). With their table locked and
        // the journal free, one that had got the place too early would come to that table as well.
        await using var server = await StartAsync(OneAndLongWait);
        var everyone = await server.EveryoneAsync();
        var usual = new[] { await server.AskAsync(Route, everyone[0]), await server.AskAsync(Route, everyone[1]) };
        await using var journal = await server.LockAsync(LockedTables.Journal);
        var first = server.AskAsync(Route, everyone[0]);
        await journal.ReachedByAsync(1, [first]);
        var next = server.AskAsync(Route, everyone[1]);
        using var pageGone = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var page = server.AskForThePageAsync(everyone[0], pageGone);
        await journal.ReachedByAsync(2, [first, page]);
        await pageGone.CancelAsync();
        await EndedAsync(page);
        await journal.ReachedByAsync(1, [first]);

        await using var documents = await server.LockAsync(LockedTables.States);
        await journal.ReleaseAsync();
        await documents.ReachedByAsync(1, [first]);
        await documents.StaysAtAsync(1);
        Assert.False(next.IsCompleted, "The second one waits for the only place.");

        await documents.ReleaseAsync();
        AssertSame(usual[0], await first);
        AssertSame(usual[1], await next);
    }
}
