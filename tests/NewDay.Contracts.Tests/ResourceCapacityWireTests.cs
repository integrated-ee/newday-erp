using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using NewDay.Host;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Projects;
using static NewDay.Contracts.Tests.JsonRead;

namespace NewDay.Contracts.Tests;

/// <summary>
/// Spec services §12 (#297) on the real host under TestServer with the in-memory kernel, every shipped module and a fixed
/// host clock (no Docker): the resource record's capacity over REST (<c>GET /records/resource/{id}</c>) and MCP
/// <c>get_record</c> (J91), "this month" in the company's time zone at the time of the read (J90, as company-time-zone
/// Z18–Z20), a failing holiday provider that answers 200 and logs one warning (J93, as Z26), and the generated UI
/// metadata (J91). The scenario values of J81–J89 and J92 are proved in-process in NewDay.Modules.Projects.Tests.
/// </summary>
public sealed class ResourceCapacityWireTests
{
    private static CancellationToken Ct => ToyHost.Ct;

    private static readonly Guid CompanyId = DevelopmentCallerContext.Company.Value;

    private static readonly Guid R1 = new("00000000-0000-4000-8000-0000002970a1");

    /// <summary>J81's today: 13 Dec 2026 (10:00 UTC, the same day in Tallinn).</summary>
    private static readonly DateTimeOffset Dec13 = new(2026, 12, 13, 10, 0, 0, TimeSpan.Zero);

    /// <summary>J90's instant: 22:30 UTC on 31 Dec 2026, already 00:30 on 1 Jan 2027 in Tallinn.</summary>
    private static readonly DateTimeOffset NewYearsEveLate = new(2026, 12, 31, 22, 30, 0, TimeSpan.Zero);

    private static (string From, string To, decimal Days, decimal Holidays, decimal DaysOff, decimal Hours) Row(string from, string to, int days, int holidays, int daysOff, decimal hours) =>
        (from, to, days, holidays, daysOff, hours);

    private static (string From, string To, decimal Days, decimal Holidays, decimal DaysOff, decimal Hours)[] Rows(JsonObject values) =>
        [.. Arr(values["capacity"]).Select(Obj).Select(r => (Str(r["from"]), Str(r["to"]), Num(r["workingDays"]), Num(r["publicHolidays"]), Num(r["companyDaysOff"]), Num(r["hours"])))];

    private static readonly (string, string, decimal, decimal, decimal, decimal)[] DecemberJanuary =
    [
        Row("2026-12-01", "2026-12-31", 21, 2, 0, 168.00m),
        Row("2027-01-01", "2027-01-31", 20, 1, 0, 160.00m),
    ];

    private static readonly (string, string, decimal, decimal, decimal, decimal)[] JanuaryFebruary =
    [
        Row("2027-01-01", "2027-01-31", 20, 1, 0, 160.00m),
        Row("2027-02-01", "2027-02-28", 19, 1, 0, 152.00m),
    ];

    // ==== J90: this month in the company's zone ==========================================================================

    [Fact]
    public async Task J90_at_22_30_UTC_on_31_December_a_Tallinn_company_shows_January_and_February()
    {
        // [SCENARIO] J90: the host clock says 31 Dec 22:30 UTC; in Tallinn it is already 1 Jan 2027, so this month is
        // January and next month February. The UTC date would give December and January.
        await using var books = await CapacityBooks.StartAsync(withZone: true, NewYearsEveLate);

        var values = await books.ResourceAsync(R1);

        Assert.Equal(JanuaryFebruary, Rows(values));
        Assert.Equal(EstonianHolidays.SetCode, Str(values["holidaySet"]));
    }

    [Fact]
    public async Task J90_a_company_without_a_zone_uses_the_UTC_date_until_it_sets_its_zone()
    {
        // [SCENARIO] J90: the second company has no zone (as Z19): the UTC date is 31 Dec, so December and January. After
        // company.set-time-zone Europe/Tallinn the same instant reads January and February: the read uses the zone at the
        // time of the read (Z20).
        await using var books = await CapacityBooks.StartAsync(withZone: false, NewYearsEveLate);

        Assert.Equal(DecemberJanuary, Rows(await books.ResourceAsync(R1)));

        await books.CommandAsync("company.set-time-zone", new JsonObject { ["commandId"] = Guid.NewGuid(), ["timeZone"] = "Europe/Tallinn" });

        Assert.Equal(JanuaryFebruary, Rows(await books.ResourceAsync(R1)));
    }

    // ==== J81 / J91: the same values over REST and MCP ====================================================================

    [Fact]
    public async Task J81_the_record_over_REST_shows_the_capacity_the_set_and_no_problem()
    {
        // [SCENARIO] J81 on the wire: capacity [{2026-12-01, 2026-12-31, 21, 2, 0, 168.00}, {2027-01-01, 2027-01-31, 20,
        // 1, 0, 160.00}]; holidaySet EE; capacityProblem null; the record version is 1 and the rest as J66.
        await using var books = await CapacityBooks.StartAsync(withZone: true, Dec13);

        var record = await books.RecordAsync(R1);
        var values = Obj(record["values"]);

        Assert.Equal(DecemberJanuary, Rows(values));
        Assert.Equal(EstonianHolidays.SetCode, Str(values["holidaySet"]));
        Assert.Null(values["capacityProblem"]);
        Assert.Equal(1m, Num(record["version"]));
        Assert.Equal("STANDARD", Str(values["calendarCode"]));
        Assert.Equal((30.00m, 80.00m), (Num(values["unitCost"]), Num(values["unitPrice"])));
    }

    [Fact]
    public async Task J91_MCP_get_record_answers_the_same_capacity_as_REST_with_nothing_redacted()
    {
        // [SCENARIO] J91: an agent with a token that reads resources calls get_record resource R1: the same values as
        // REST (capacity, holidaySet, capacityProblem), none redacted. January 2027 is 160 h.
        await using var books = await CapacityBooks.StartAsync(withZone: true, Dec13);
        var rest = await books.RecordAsync(R1);
        await using var mcp = await books.McpAsync();

        var result = await mcp.CallToolAsync(
            "get_record",
            new Dictionary<string, object?>(StringComparer.Ordinal) { ["entity"] = "resource", ["id"] = JsonSerializer.SerializeToElement(R1.ToString("D")) },
            null,
            null,
            Ct);

        var text = string.Concat(result.Content.OfType<TextContentBlock>().Select(b => b.Text));
        Assert.False(result.IsError == true, "get_record resource R1 must answer; got " + text);
        var structured = Obj(JsonSerializer.SerializeToNode(result.StructuredContent));
        var values = Obj(structured["values"]);
        Assert.Equal(DecemberJanuary, Rows(values));
        Assert.Equal(160.00m, Num(Obj(Arr(values["capacity"])[1])["hours"]));
        Assert.Equal(EstonianHolidays.SetCode, Str(values["holidaySet"]));
        Assert.Null(values["capacityProblem"]);
        Assert.True(JsonNode.DeepEquals(rest, structured), $"MCP get_record must answer what REST answers.\nREST {rest.ToJsonString()}\nMCP  {structured.ToJsonString()}");

        var redacted = structured["redacted"] is JsonArray list ? Strings(list) : [];
        Assert.DoesNotContain(redacted, f => f.StartsWith("capacity", StringComparison.Ordinal) || f == "holidaySet");
    }

    [Fact]
    public async Task J93_a_failing_holiday_provider_answers_200_with_holidays_unavailable_and_logs_one_warning()
    {
        // [SCENARIO] J93 on the wire (as Z26): a provider of finance.public-holidays that throws for set EE never fails the
        // read: 200 with capacity [], capacityProblem "holidays-unavailable", holidaySet "EE", and exactly one warning that
        // names the calendar STANDARD and the set EE.
        var logs = new CapturingLoggerProvider();
        var thrower = new ThrowingEeHolidaysModule();
        await using var books = await CapacityBooks.StartAsync(withZone: true, Dec13, thrower, logs);
        thrower.Armed = true;
        logs.Clear();

        var values = await books.ResourceAsync(R1);

        Assert.Empty(Arr(values["capacity"]));
        Assert.Equal("holidays-unavailable", Str(values["capacityProblem"]));
        Assert.Equal(EstonianHolidays.SetCode, Str(values["holidaySet"]));
        Assert.Equal((30.00m, 80.00m), (Num(values["unitCost"]), Num(values["unitPrice"])));
        // Exactly one warning from the capacity read's logger (review of #744), and it names the calendar and the set.
        var warning = Assert.Single(logs.Entries, e => e.Level == LogLevel.Warning && e.Category == "NewDay.Modules.Projects.ResourceCapacity");
        Assert.Contains("STANDARD", warning.Message, StringComparison.Ordinal);
        Assert.Contains(EstonianHolidays.SetCode, warning.Message, StringComparison.Ordinal);
    }

    // ==== J91: the generated contracts ====================================================================================

    private static ContractSet Shipped() => ContractSet.Generate(ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules()));

    private static Dictionary<string, JsonObject> ByName(JsonNode? fields) =>
        Arr(fields).Select(Obj).ToDictionary(f => Str(f["name"]), StringComparer.Ordinal);

    private static (string En, string Et) Label(JsonNode? node) => (Str(Obj(Obj(node)["label"])["en"]), Str(Obj(Obj(node)["label"])["et"]));

    [Fact]
    public void J91_the_UI_metadata_lists_the_three_fields_after_the_posting_group_with_en_and_et_labels()
    {
        // [SCENARIO] J91: the generated UI metadata lists capacity, holidaySet and capacityProblem (in that order, after
        // postingGroup) and the row's members with en and et labels; hours at scale 2; the problem's two values labelled.
        var record = Arr(Shipped().ToUiMetadata()["records"]).Select(Obj).Single(r => Str(r["entity"]) == ProjectReadNames.Resource);
        var names = Arr(record["fields"]).Select(f => Str(Obj(f)["name"])).ToArray();
        var fields = ByName(record["fields"]);

        Assert.Equal(["postingGroup", "capacity", "holidaySet", "capacityProblem"], names[^4..]);
        Assert.Equal(("Capacity", "Tööaja maht"), Label(fields["capacity"]));
        Assert.Equal("lines", Str(fields["capacity"]["type"]));
        Assert.Equal(("Holiday set", "Pühade komplekt"), Label(fields["holidaySet"]));
        Assert.Equal(("Capacity not shown", "Tööaja maht puudub"), Label(fields["capacityProblem"]));

        var row = ByName(fields["capacity"]["fields"]);
        Assert.Equal(["from", "to", "workingDays", "publicHolidays", "companyDaysOff", "hours"], Arr(fields["capacity"]["fields"]).Select(f => Str(Obj(f)["name"])).ToArray());
        Assert.Equal(("From", "Alates"), Label(row["from"]));
        Assert.Equal(("To", "Kuni"), Label(row["to"]));
        Assert.Equal(("Working days", "Tööpäevad"), Label(row["workingDays"]));
        Assert.Equal(("Public holidays", "Riigipühad"), Label(row["publicHolidays"]));
        Assert.Equal(("Company days off", "Ettevõtte vabad päevad"), Label(row["companyDaysOff"]));
        Assert.Equal(("Hours", "Tunnid"), Label(row["hours"]));
        Assert.Equal(("date", "date"), (Str(row["from"]["type"]), Str(row["to"]["type"])));
        Assert.Equal(2m, Num(row["hours"]["scale"]));

        var options = Arr(fields["capacityProblem"]["options"]).Select(Obj).ToDictionary(o => Str(o["value"]), o => Label(o), StringComparer.Ordinal);
        Assert.Equal(["calendar-not-found", "holidays-unavailable"], options.Keys.Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(("Calendar not found", "Kalendrit ei leitud"), options["calendar-not-found"]);
        Assert.Equal(("Public holidays not available", "Riigipühad pole saadaval"), options["holidays-unavailable"]);
    }

    [Fact]
    public void J91_capacity_adds_no_command_query_or_MCP_tool()
    {
        // [SCENARIO] J91, decisions 26 and 27: no new command, query or MCP tool; the agent reads the record.
        var shipped = Shipped();
        var metadata = shipped.ToUiMetadata();
        var tools = Arr(shipped.ToMcpTools()["tools"]).Select(t => Str(Obj(t)["name"])).ToArray();

        Assert.DoesNotContain(tools, t => t.Contains("capacity", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(Arr(metadata["commands"]).Select(c => Str(Obj(c)["name"])), n => n.Contains("capacity", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(Arr(metadata["queries"]).Select(q => Str(Obj(q)["name"])), n => n.Contains("capacity", StringComparison.OrdinalIgnoreCase));
    }

    // ---- the host -----------------------------------------------------------------------------------------------------

    /// <summary>
    /// The shipped modules on the real host with the in-memory kernel and a fixed clock; the development caller's company
    /// with calendar STANDARD (Mon–Fri, 8 h, set EE) and R1 "Mari Maasikas" (30.00 / 80.00) on it.
    /// </summary>
    private sealed class CapacityBooks : IAsyncDisposable
    {
        private readonly WebApplication _app;
        private readonly HttpClient _client;

        private CapacityBooks(WebApplication app)
        {
            _app = app;
            _client = app.GetTestClient();
        }

        /// <summary>
        /// The Estonian demo company (in Europe/Tallinn) when <paramref name="withZone"/>; otherwise the same company as
        /// stored before company time zones (no zone, as Z19), then its fiscal year and the pack.
        /// </summary>
        public static async Task<CapacityBooks> StartAsync(bool withZone, DateTimeOffset now, IModule? extra = null, ILoggerProvider? logs = null)
        {
            IModule[] modules = [.. global::NewDay.Server.Distribution.Modules(), .. extra is null ? Array.Empty<IModule>() : [extra]];
            var kernel = new InMemoryKernel(modules);
            var seed = new CommandContext(DevelopmentCallerContext.Tenant, DevelopmentCallerContext.Company, new Actor("seed", ActorKind.System));
            if (withZone)
            {
                Given(kernel, seed, EstonianDemoCompany.Plan(CompanyId, 2026));
            }
            else
            {
                kernel.Seed(FinanceStreams.Company(DevelopmentCallerContext.Company), new CompanyCreated(CompanyId, EstonianDemoCompany.Name, "12345678", "EUR", 2, EstonianLocalizationModule.PackCode, new DateOnly(2026, 1, 1)));
                Given(kernel, seed, CommandPlan.Of(new OpenFiscalYear(Guid.NewGuid(), new DateOnly(2026, 1, 1))));
                Given(kernel, seed, CommandPlan.Of(new ApplyCountryPack(Guid.NewGuid(), EstonianLocalizationModule.PackCode)));
            }

            DayOfWeek[] week = [DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday];
            Given(kernel, seed, CommandPlan.Of(new CreateCalendar(Guid.NewGuid(), "STANDARD", "Standard week", week, 8m, EstonianHolidays.SetCode)));
            Given(kernel, seed, CommandPlan.Of(new CreateResource(Guid.NewGuid(), R1, "Mari Maasikas", 30.00m, 80.00m, "STANDARD")));

            var builder = NewDayHost.CreateBuilder(["--environment=Testing"], modules);
            builder.WebHost.UseTestServer();
            builder.Services.AddSingleton<IKernel>(kernel);
            builder.Services.AddSingleton<TimeProvider>(new FixedClock(now));
            if (logs is not null)
            {
                builder.Logging.AddProvider(logs);
            }

            var app = builder.Build();
            app.MapNewDay();
            await app.StartAsync(Ct);
            return new CapacityBooks(app);
        }

        private static void Given(InMemoryKernel kernel, CommandContext context, CommandPlan plan)
        {
            var result = kernel.Execute(context, plan);
            Assert.True(result.Committed && result.Succeeded, "Test setup must commit; got " + KernelJson.Canonical(result.Errors));
        }

        /// <summary>The resource record (<c>GET /records/resource/{id}</c>); fails unless it answers 200.</summary>
        public async Task<JsonObject> RecordAsync(Guid resource)
        {
            var path = $"/records/{ProjectReadNames.Resource}/{resource:D}";
            using var response = await _client.GetAsync(path, Ct);
            var text = await response.Content.ReadAsStringAsync(Ct);
            Assert.True(response.StatusCode == HttpStatusCode.OK, $"GET {path} must answer 200; got {(int)response.StatusCode}: {text}");
            if (response.Headers.TryGetValues("X-Redacted-Fields", out var redacted))
            {
                Assert.DoesNotContain(string.Join(",", redacted).Split(','), f => f.Trim().StartsWith("capacity", StringComparison.Ordinal) || f.Trim() == "holidaySet");
            }

            return Obj(JsonNode.Parse(text));
        }

        /// <summary>The record's values.</summary>
        public async Task<JsonObject> ResourceAsync(Guid resource) => Obj((await RecordAsync(resource))["values"]);

        /// <summary>Runs one command over REST with a reason; fails unless it is accepted.</summary>
        public async Task CommandAsync(string name, JsonObject body)
        {
            Payloads.Because(body);
            using var response = await ToyHost.PostAsync(_client, "/commands/" + name, body);
            var text = await response.Content.ReadAsStringAsync(Ct);
            Assert.True(response.StatusCode == HttpStatusCode.OK, $"POST /commands/{name} must be accepted; got {(int)response.StatusCode}: {text}");
        }

        /// <summary>An MCP client as the development caller's agent (acting for the person).</summary>
        public async Task<McpClient> McpAsync()
        {
            var http = _app.GetTestClient();
            var transport = new HttpClientTransport(
                new HttpClientTransportOptions { Endpoint = new Uri(http.BaseAddress!, ContractEndpoints.McpPath), TransportMode = HttpTransportMode.StreamableHttp },
                http,
                NullLoggerFactory.Instance,
                ownsHttpClient: true);
            return await McpClient.CreateAsync(transport, McpTestClient.Options(), null, Ct);
        }

        public async ValueTask DisposeAsync()
        {
            _client.Dispose();
            await _app.DisposeAsync();
        }
    }
}

/// <summary>A module whose finance.public-holidays provider throws for set EE once <see cref="Armed"/> (spec services J93).</summary>
public sealed class ThrowingEeHolidaysModule : IModule
{
    public bool Armed { get; set; }

    public string Name => "throwingholidays";

    public void Register(IModuleBuilder builder) => builder.Provide(WorkingCalendars.PublicHolidays, new Thrower(this));

    private sealed class Thrower(ThrowingEeHolidaysModule owner) : IChainedProvider<PublicHolidayRequest, IReadOnlyList<PublicHoliday>?>
    {
        public IReadOnlyList<PublicHoliday>? Provide(PublicHolidayRequest request, IReadOnlyList<PublicHoliday>? previous, IReadContext reads) =>
            owner.Armed && request.HolidaySet == EstonianHolidays.SetCode
                ? throw new InvalidOperationException("The holiday provider failed (test).")
                : previous;
    }
}
