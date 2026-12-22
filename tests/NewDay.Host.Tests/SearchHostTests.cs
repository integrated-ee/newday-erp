using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NewDay.Contracts;
using NewDay.Host.Identity;
using NewDay.Host.Tests.Identity;
using NewDay.Host.Tests.Identity.InviteLinks;
using NewDay.Kernel;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using Npgsql;
using static NewDay.Host.Tests.Identity.ReadSurface;
using static NewDay.Host.Tests.McpAgentSession;
using static NewDay.Host.Tests.SearchHostTests;
using ActivitySource = System.Diagnostics.ActivitySource;
using NewCustomer = NewDay.Modules.Sales.CreateCustomer;

namespace NewDay.Host.Tests;

/// <summary>
/// docs/specs/global-search.md (#122), increment A, on the real host with identity and the PostgreSQL kernel (needs Docker;
/// each test its own database): companies and refusals (GS30, GS31), the agent beside the person (GS37), an archived
/// company (GS38), a paused agent and a revoked membership (GS39), and the search text in logs and tables (GS46; the trace is in
/// <see cref="SearchTraceTests"/>).
/// Company A is the dev tenant's demo company, where the accountant has a role; B is another company of the tenant, which
/// only the administrator may read.
/// </summary>
public sealed class SearchHostTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const string AgentScopes = "openid customer.write sales.post";

    private const string Pohja = "/search?q=pohja";

    /// <summary>The registration number of the natural person C3, typed in the search box (GS46).</summary>
    internal const string PersonalNumber = "48001010007";

    private static readonly Guid A = Demo;

    private static readonly Guid B = new("0d000000-0000-4000-8000-0000000122b1");

    private static readonly string BId = B.ToString("D");

    private static readonly Guid C1 = new("00000000-0000-4000-8000-000000122001");
    private static readonly Guid C2 = new("00000000-0000-4000-8000-000000122002");
    internal static readonly Guid C3 = new("00000000-0000-4000-8000-000000122003");
    private static readonly Guid CustomerOfB = new("00000000-0000-4000-8000-000000122201");

    /// <summary>The answer in A: both start with the text, "Pohja" before "Põhja" in the company's collation (GS12).</summary>
    private static readonly JsonNode PohjaInA = JsonNode.Parse(
        $$"""
        {"groups":[{"entity":"customer","hits":[
          {"id":"{{C2:D}}","title":"Pohja Kala AS","detail":"C-0002","match":"prefix"},
          {"id":"{{C1:D}}","title":"Põhja Puit OÜ","detail":"C-0001 · 10000001","match":"prefix"}],"more":false}]}
        """)!;

    private static NewCustomer Party(Guid id, string name, string? registration = null, string? email = null, bool natural = false) => new(
        Guid.NewGuid(), id, name, EstonianPostingGroups.Domestic, 14, registration, null, null, PartyVatTreatment.Domestic, email, NaturalPerson: natural);

    private async Task<IdentityTestHost> StartAsync(string? database = null, IReadOnlyList<string>? settings = null, Action<IServiceCollection>? services = null) =>
        await StartOnAsync(database ?? await postgres.CreateDatabaseAsync(), settings, services);

    internal static async Task<IdentityTestHost> StartOnAsync(string database, IReadOnlyList<string>? settings = null, Action<IServiceCollection>? services = null)
    {
        var host = await IdentityTestHost.StartOnDatabaseAsync(database, modules: [.. SalesModules(), new CompanyArchiveModule()], settings: settings, services: services);
        try
        {
            var kernel = KernelOf(host);
            await GivenAsync(kernel, A, CompanyPlan(A, "Alfa OÜ", "11111111"));
            await GivenAsync(kernel, B, CompanyPlan(B, "Beta AS", "22222222"));
            await GivenAsync(
                kernel,
                A,
                Party(C1, "Põhja Puit OÜ", "10000001", "info@pohjapuit.ee"),
                Party(C2, "Pohja Kala AS"),
                Party(C3, "Mari Maasikas", PersonalNumber, "mari@example.com", natural: true));
            await GivenAsync(kernel, B, Party(CustomerOfB, "Põhja Puit OÜ"));
            return host;
        }
        catch
        {
            await host.DisposeAsync();
            throw;
        }
    }

    internal static async Task<string> WebAsync(IdentityTestHost host, string user, string scopes) =>
        (await host.SignInWebAsync(user, scopes)).RequireAccessToken();

    private static void AssertAnswer(JsonNode expected, JsonNode actual) =>
        Assert.True(JsonNode.DeepEquals(expected, actual), $"Expected {expected.ToJsonString()}\nGot      {actual.ToJsonString()}");

    internal static string[] HitIds(JsonNode answer) =>
        [.. Arr(answer["groups"]).SelectMany(g => Arr(Obj(g)["hits"])).Select(h => Str(Obj(h)["id"])!)];

    // ---- GS30, GS31 -----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task GS30_a_search_finds_only_the_named_company_s_records_and_each_hit_opens_there()
    {
        // [SCENARIO] GS30: pohja in A finds C2 and C1, in B only B's customer of the same name; every hit's id opens with
        // GET /records/customer/{id} in its own company and is no record of the other.
        await using var host = await StartAsync();
        var admin = await WebAsync(host, DevTenant.Admin, AdminScopes);

        var inA = await OkAsync(host, Pohja, admin, DemoId);
        var inB = await OkAsync(host, Pohja, admin, BId);

        AssertAnswer(PohjaInA, inA);
        AssertAnswer(
            JsonNode.Parse($$"""{"groups":[{"entity":"customer","hits":[{"id":"{{CustomerOfB:D}}","title":"Põhja Puit OÜ","detail":"C-0001","match":"prefix"}],"more":false}]}""")!,
            inB);
        foreach (var (answer, own, other) in new[] { (inA, DemoId, BId), (inB, BId, DemoId) })
        {
            foreach (var id in HitIds(answer))
            {
                _ = await OkAsync(host, $"/records/customer/{id}", admin, own);
                using var elsewhere = await GetAsync(host, $"/records/customer/{id}", admin, other);
                Assert.Equal(HttpStatusCode.NotFound, elsewhere.StatusCode);
            }
        }
    }

    [Fact]
    public async Task GS31_a_company_without_a_role_and_no_company_are_refused_as_every_read_is()
    {
        // [SCENARIO] GS31. "Naming no company" is asked by the administrator, whose role is tenant-wide: a caller limited to
        // one company needs no X-Company-Id on any read (ExplainReadAccessTests), so for the accountant it means A.
        await using var host = await StartAsync();
        var accountant = await WebAsync(host, DevTenant.Accountant, AccountantScopes);
        var admin = await WebAsync(host, DevTenant.Admin, AdminScopes);

        var notPermitted = await RefusedAsync(host, Pohja, accountant, BId, HttpStatusCode.Forbidden);
        var required = await RefusedAsync(host, Pohja, admin, company: null, HttpStatusCode.BadRequest);

        Assert.Equal(AccessErrorCodes.NotPermitted, notPermitted.Code);
        Assert.Equal((AccessErrorCodes.CompanyRequired, "companyId"), (required.Code, required.Field));

        // The refusals of every read: the queue answers the same callers the same way.
        var queueB = await RefusedAsync(host, ReadPaths.Queue, accountant, BId, HttpStatusCode.Forbidden);
        var queueNone = await RefusedAsync(host, ReadPaths.Queue, admin, company: null, HttpStatusCode.BadRequest);
        Assert.Equal((queueB.Code, queueB.Field, queueB.Rule), (notPermitted.Code, notPermitted.Field, notPermitted.Rule));
        Assert.Equal((queueNone.Code, queueNone.Field, queueNone.Rule), (required.Code, required.Field, required.Rule));
        AssertAnswer(PohjaInA, await OkAsync(host, Pohja, accountant));
    }

    [Fact]
    public async Task GS31_the_access_check_comes_before_the_search_text_is_looked_at()
    {
        // A refused reader learns nothing about the query: a text that is too short in B is 403, not 400.
        await using var host = await StartAsync();
        var accountant = await WebAsync(host, DevTenant.Accountant, AccountantScopes);

        var error = await RefusedAsync(host, "/search?q=p", accountant, BId, HttpStatusCode.Forbidden);

        Assert.Equal(AccessErrorCodes.NotPermitted, error.Code);
        using var anonymous = await GetAsync(host, Pohja, token: null, DemoId);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
    }

    // ---- GS37 -----------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task GS37_the_agent_over_MCP_finds_what_the_accountant_finds_over_REST_titles_included()
    {
        // [SCENARIO] GS37: customer names are master data agents see; nothing is redacted and no header says so.
        await using var host = await StartAsync();
        var accountant = await WebAsync(host, DevTenant.Accountant, AccountantScopes);
        var agent = (await host.SignInMcpAsync(DevTenant.Accountant, AgentScopes)).RequireAccessToken();
        await using var mcp = await ConnectAsync(host, agent, DemoId);

        var tool = await CallAsync(mcp, "search", new JsonObject { ["q"] = "pohja" });
        using var person = await GetAsync(host, Pohja, accountant, DemoId);
        using var agentOverRest = await GetAsync(host, Pohja, agent, DemoId);

        await AssertSameAsRestAsync(person, tool, "search pohja");
        AssertAnswer(PohjaInA, Structured(tool));
        AssertAnswer(PohjaInA, await OkBodyAsync(agentOverRest, Pohja));
        Assert.False(person.Headers.Contains(ContractEndpoints.RedactedFieldsHeader));
        Assert.False(agentOverRest.Headers.Contains(ContractEndpoints.RedactedFieldsHeader));
    }

    // ---- GS38, GS39 -----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task GS38_an_archived_company_answers_a_search_as_before()
    {
        // [SCENARIO] GS38.
        await using var host = await StartAsync();
        var admin = await WebAsync(host, DevTenant.Admin, AdminScopes);
        var before = await OkAsync(host, Pohja, admin, DemoId);

        var archived = await PostCommandAsync(host, admin, "company.archive", Because(new JsonObject { ["commandId"] = Guid.NewGuid() }), DemoId);

        Assert.True(archived.Committed);
        var companies = await OkAsync(host, ReadPaths.Companies + "?includeArchived=true", admin);
        Assert.True((bool?)Find(companies, "id", DemoId)["archived"]);
        AssertAnswer(PohjaInA, before);
        AssertAnswer(PohjaInA, await OkAsync(host, Pohja, admin, DemoId));
    }

    [Fact]
    public async Task GS39_a_paused_agent_is_refused_with_the_token_it_holds()
    {
        // [SCENARIO] GS39, the agent.
        await using var host = await StartAsync();
        var agent = (await host.SignInMcpAsync(DevTenant.Accountant, AgentScopes)).RequireAccessToken();
        AssertAnswer(PohjaInA, await OkAsync(host, Pohja, agent, DemoId));

        await host.UpdateIdentityAsync(async db =>
        {
            IQueryable<AgentPrincipalRecord> agents = db.AgentPrincipals;
            (await agents.SingleAsync(a => a.Id == DevTenant.McpAgentId, Ct)).Active = false;
        });

        Assert.Equal(AccessErrorCodes.NoMembership, (await RefusedAsync(host, Pohja, agent, DemoId, HttpStatusCode.Forbidden)).Code);
    }

    [Fact]
    public async Task GS39_a_person_whose_membership_is_revoked_is_refused_with_the_token_they_hold()
    {
        // [SCENARIO] GS39, the accountant.
        await using var host = await StartAsync();
        var accountant = await WebAsync(host, DevTenant.Accountant, AccountantScopes);
        AssertAnswer(PohjaInA, await OkAsync(host, Pohja, accountant, DemoId));

        await host.UpdateIdentityAsync(async db =>
        {
            IQueryable<MembershipRecord> all = db.Memberships;
            foreach (var membership in await all.Where(m => m.TenantId == DevTenant.TenantId && m.PersonId == DevTenant.AccountantPersonId).ToListAsync(Ct))
            {
                membership.Status = MembershipStatus.Suspended;
            }
        });

        Assert.Equal(AccessErrorCodes.NoMembership, (await RefusedAsync(host, Pohja, accountant, DemoId, HttpStatusCode.Forbidden)).Code);
    }

    // ---- GS46 -----------------------------------------------------------------------------------------------------------

    [Fact]
    public async Task GS46_no_log_message_at_any_level_holds_the_search_text()
    {
        // [SCENARIO] GS46, the log: every category at Trace, messages, structured values and scopes. The request's own log
        // line must be among them, or the test would prove nothing.
        using var logs = new CapturedLogs();
        await using var host = await StartAsync(services: s => s.AddLogging(b =>
        {
            b.AddProvider(logs);
            b.AddFilter<CapturedLogs>(null, LogLevel.Trace);
        }));
        var accountant = await WebAsync(host, DevTenant.Accountant, AccountantScopes);
        logs.Messages.Clear();

        var found = await OkAsync(host, "/search?q=" + PersonalNumber, accountant, DemoId);
        var refused = await RefusedAsync(host, "/search?q=" + PersonalNumber + "&types=no-such-type", accountant, DemoId, HttpStatusCode.BadRequest);

        Assert.Equal([C3.ToString("D")], HitIds(found));
        Assert.Equal("search.unknown-type", refused.Code);
        var messages = logs.Messages.ToArray();
        Assert.Contains(messages, m => m.Contains("Microsoft.AspNetCore.Hosting.Diagnostics", StringComparison.Ordinal) && m.Contains("/search", StringComparison.Ordinal));
        var leaks = messages.Where(m => m.Contains(PersonalNumber, StringComparison.Ordinal)).ToArray();
        Assert.True(leaks.Length == 0, "Log messages with the search text:\n" + string.Join("\n", leaks));
    }

    [Fact]
    public async Task GS46_a_search_stores_nothing()
    {
        // [SCENARIO] GS46: no history and no audit record. The searched text is no record's, so any row that holds it after
        // the searches was written by them; and the activity log, the audit record of the kernel, is unchanged.
        const string Marker = "qzxjvkwq";
        const string ActivityList = "/queries/activity.list?limit=100";
        var database = await postgres.CreateDatabaseAsync();
        await using var host = await StartAsync(database, [FinanceServer.CheckIntervalKey + "=00:00:00"]);
        var accountant = await WebAsync(host, DevTenant.Accountant, AccountantScopes);

        // The number series index writes in A after StartAsync created it, on a slow runner seconds later (#956). It has run
        // before the first reading, so a row that the second reading adds can only come from the searches.
        await NumberSeriesIndexWait.IndexedAsync(KernelOf(host), new TenantId(DevTenant.TenantId), A, B);
        var before = await OkAsync(host, ActivityList, accountant, DemoId);

        Assert.Empty(HitIds(await OkAsync(host, "/search?q=" + Marker, accountant, DemoId)));
        _ = await RefusedAsync(host, "/search?types=no-such-type&q=" + Marker, accountant, DemoId, HttpStatusCode.BadRequest);

        Assert.NotEmpty(Arr(before));
        AssertAnswer(before, await OkAsync(host, ActivityList, accountant, DemoId));
        Assert.Empty(await TablesHoldingAsync(database, Marker));

        // The control: a text that is stored is found, so the sweep over the tables reads them.
        Assert.NotEmpty(await TablesHoldingAsync(database, "Alfa O"));
    }

    /// <summary>The tables with a row that holds a text, as text or as the bytes of its UTF-8, case ignored.</summary>
    private static async Task<List<string>> TablesHoldingAsync(string database, string text)
    {
        await using var connection = new NpgsqlConnection(database);
        await connection.OpenAsync(Ct);
        var tables = new List<string>();
        await using (var list = new NpgsqlCommand(
            "select format('%I.%I', schemaname, tablename) from pg_tables where schemaname not in ('pg_catalog', 'information_schema') order by 1", connection))
        await using (var reader = await list.ExecuteReaderAsync(Ct))
        {
            while (await reader.ReadAsync(Ct))
            {
                tables.Add(reader.GetString(0));
            }
        }

        var holding = new List<string>();
        foreach (var table in tables)
        {
#pragma warning disable CA2100 // The table name comes from the catalog, quoted by format('%I').
            await using var command = new NpgsqlCommand($"select exists (select 1 from {table} t where t::text ilike @text or t::text ilike @bytes)", connection);
#pragma warning restore CA2100
            command.Parameters.AddWithValue("text", $"%{text}%");
            command.Parameters.AddWithValue("bytes", $"%{Convert.ToHexString(Encoding.UTF8.GetBytes(text))}%");
            if ((bool)(await command.ExecuteScalarAsync(Ct))!)
            {
                holding.Add(table);
            }
        }

        return holding;
    }
}

/// <summary>
/// The tests that listen to the process's request traces: they run alone, after the parallel tests, because every host of
/// this process shares ASP.NET Core's activity source and its instrumentation, and another host's requests would be seen too.
/// </summary>
[CollectionDefinition(nameof(RequestTraceGroup), DisableParallelization = true)]
public sealed class RequestTraceGroup;

/// <summary>docs/specs/global-search.md (#122) GS46, the search text in the trace of the request; on the host of <see cref="SearchHostTests"/> (needs Docker).</summary>
[Collection(nameof(RequestTraceGroup))]
public sealed class SearchTraceTests(Postgres postgres) : IClassFixture<Postgres>
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GS46_the_trace_s_url_query_holds_no_search_text_whatever_the_instrumentation_s_own_default(bool instrumentationRedactionOff)
    {
        // [SCENARIO] GS46, the trace. The second case switches the instrumentation's own redaction of query values off, so
        // only the redaction of NewDay.ServiceDefaults is left. q comes first in the URL: the tag may hold the query without
        // its question mark, and then nothing stands before q.
        await using var host = await StartOnAsync(
            await postgres.CreateDatabaseAsync(),
            settings: instrumentationRedactionOff ? ["OTEL_DOTNET_EXPERIMENTAL_ASPNETCORE_DISABLE_URL_QUERY_REDACTION=true"] : null);
        var accountant = await WebAsync(host, DevTenant.Accountant, AccountantScopes);
        var source = host.App.Services.GetRequiredService<ActivitySource>();
        var stopped = new ConcurrentQueue<Activity>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = s => ReferenceEquals(s, source),
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            ActivityStopped = stopped.Enqueue,
        };
        ActivitySource.AddActivityListener(listener);

        var found = await OkAsync(host, "/search?q=" + PersonalNumber + "&limit=7", accountant, DemoId);

        Assert.Equal([C3.ToString("D")], HitIds(found));

        // The activity stops after the response is sent, so wait for it; other hosts of this process share the source.
        var deadline = DateTime.UtcNow.AddSeconds(10);
        Activity? search;
        while ((search = stopped.FirstOrDefault(a => Equals(a.GetTagItem("url.path"), "/search"))) is null && DateTime.UtcNow < deadline)
        {
            await Task.Delay(20, Ct);
        }

        Assert.True(search is not null, "The request to /search left no trace.");
        var texts = search.TagObjects.Select(t => $"{t.Key}={t.Value}")
            .Concat(search.Events.SelectMany(e => e.Tags.Select(t => $"{e.Name} {t.Key}={t.Value}")))
            .Append(search.DisplayName);

        Assert.DoesNotContain(texts, t => t.Contains(PersonalNumber, StringComparison.Ordinal));

        // With the instrumentation's redaction off the tag must be there and hold our mask, or the line above proves nothing.
        if (instrumentationRedactionOff)
        {
            var query = Assert.IsType<string>(search.GetTagItem("url.query"));
            Assert.Contains("q=***", query, StringComparison.Ordinal);
            Assert.Contains("limit=7", query, StringComparison.Ordinal);
        }
    }
}
