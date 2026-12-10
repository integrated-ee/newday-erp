using System.Net;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NewDay.Host;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;
using static NewDay.Contracts.Tests.JsonRead;
using static NewDay.Contracts.Tests.ToyHost;

namespace NewDay.Contracts.Tests;

/// <summary>
/// Spec company-time-zone on the wire (Z13, Z15, Z16, Z18–Z20): the shipped modules on the real host under TestServer
/// with the in-memory kernel and a fixed host clock, the development caller in its company set up with the Estonian
/// pack. "Today" on the read side is the date in the company's zone at the host clock's instant; the companies list and
/// History show the zone. No Docker.
/// </summary>
public sealed class CompanyTimeZoneWireTests
{
    /// <summary>The issue's instant: 23:30 UTC on 9 Nov 2026, already 01:30 on 10 Nov in Tallinn.</summary>
    private static readonly DateTimeOffset LateEvening = new(2026, 11, 9, 23, 30, 0, TimeSpan.Zero);

    private static readonly Guid CustomerC = new("00000000-0000-4000-8000-0000000000c1");

    private static readonly Guid CompanyId = DevelopmentCallerContext.Company.Value;

    // --- §4 today on the read side --------------------------------------------------------------------------------

    [Fact]
    public async Task Z18_at_23_30_UTC_a_Tallinn_company_balance_as_of_today_includes_the_10_November_posting()
    {
        // [SCENARIO] Z18 (the issue's done-when on the server): 434.00 posted on 10 Nov; at 23:30 UTC on 9 Nov the
        // Tallinn company's today is 10 Nov, so the balance as of today includes it. The UTC date (9 Nov) would give 0.
        await using var books = await Books.StartAsync(withZone: true);
        await books.PostInvoiceAsync("2026-11-10");

        Assert.Equal(434.00m, await books.BalanceAsync("1200"));
    }

    [Fact]
    public async Task Z19_a_company_without_a_zone_uses_the_UTC_date()
    {
        // [SCENARIO] Z19, open question 4: no zone -> the UTC date (9 Nov), never the host's local zone.
        await using var books = await Books.StartAsync(withZone: false);
        await books.PostInvoiceAsync("2026-11-10");

        Assert.Equal(0.00m, await books.BalanceAsync("1200"));

        books.Clock.Now = new DateTimeOffset(2026, 11, 10, 0, 30, 0, TimeSpan.Zero);
        Assert.Equal(434.00m, await books.BalanceAsync("1200"));
    }

    [Fact]
    public async Task Z20_the_read_uses_the_zone_the_company_has_at_the_time_of_the_read()
    {
        // [SCENARIO] Z20: after company.set-time-zone America/New_York (18:30 on 9 Nov there) the same read at the same
        // instant no longer includes 10 Nov; the zone is not cached from before the change.
        await using var books = await Books.StartAsync(withZone: true);
        await books.PostInvoiceAsync("2026-11-10");
        Assert.Equal(434.00m, await books.BalanceAsync("1200"));

        await books.CommandAsync("company.set-time-zone", new JsonObject { ["commandId"] = Guid.NewGuid(), ["timeZone"] = "America/New_York" });

        Assert.Equal(0.00m, await books.BalanceAsync("1200"));
    }

    [Fact]
    public async Task Z39_a_zone_cache_never_serves_a_stale_zone_after_changes_back_and_forth()
    {
        // [SCENARIO] Z39 (#316, the per-request zone cache from the #317 review): Tallinn -> New York -> Tallinn, reads
        // after each change at the same instant. A cache keyed by company only, or kept across requests without the
        // company's version, answers a stale zone in one of the reads.
        await using var books = await Books.StartAsync(withZone: true);
        await books.PostInvoiceAsync("2026-11-10");
        Assert.Equal(434.00m, await books.BalanceAsync("1200"));
        Assert.Equal(434.00m, await books.BalanceAsync("1200"));

        await books.CommandAsync("company.set-time-zone", new JsonObject { ["commandId"] = Guid.NewGuid(), ["timeZone"] = "America/New_York" });
        Assert.Equal(0.00m, await books.BalanceAsync("1200"));
        Assert.Equal(0.00m, await books.BalanceAsync("1200"));

        await books.CommandAsync("company.set-time-zone", new JsonObject { ["commandId"] = Guid.NewGuid(), ["timeZone"] = "Europe/Tallinn" });
        Assert.Equal(434.00m, await books.BalanceAsync("1200"));
    }

    [Fact]
    public async Task Z18_the_day_boundary_in_Tallinn_is_22_00_UTC_in_winter()
    {
        // At 21:59 UTC it is still 9 Nov in Tallinn; at 22:00 UTC it is 10 Nov.
        await using var books = await Books.StartAsync(withZone: true);
        await books.PostInvoiceAsync("2026-11-10");

        books.Clock.Now = new DateTimeOffset(2026, 11, 9, 21, 59, 0, TimeSpan.Zero);
        Assert.Equal(0.00m, await books.BalanceAsync("1200"));
        books.Clock.Now = new DateTimeOffset(2026, 11, 9, 22, 0, 0, TimeSpan.Zero);
        Assert.Equal(434.00m, await books.BalanceAsync("1200"));
    }

    [Fact]
    public async Task Z26_a_failing_zone_provider_never_fails_a_read_it_falls_back_to_UTC_and_warns()
    {
        // [SCENARIO] Z26 (coordinator decision 2 after review): a provider of company.time-zone that throws (a broken
        // module or pack) must not turn a record read into a 500. The read answers 200 with today = the UTC date (9 Nov at
        // 23:30 UTC, so the 10 Nov posting is not in the balance) and a warning is logged.
        var logs = new CapturingLoggerProvider();
        await using var books = await Books.StartAsync(withZone: true, extra: new ThrowingZoneModule(), logs: logs);
        await books.PostInvoiceAsync("2026-11-10");
        logs.Clear();

        Assert.Equal(0.00m, await books.BalanceAsync("1200"));
        Assert.Contains(logs.Entries, e => e.Level == LogLevel.Warning && e.Message.Contains("zone", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Z26_the_companies_list_still_answers_with_a_failing_zone_provider()
    {
        await using var books = await Books.StartAsync(withZone: true, extra: new ThrowingZoneModule());

        var company = Obj(Arr(await books.GetAsync("/companies")).Single(c => Str(Obj(c)["id"]) == CompanyId.ToString("D")));

        Assert.Equal("Europe/Tallinn", Str(company["timeZone"]));
    }

    // --- §3 metadata --------------------------------------------------------------------------------------------

    [Fact]
    public async Task Z15_the_companies_list_carries_the_company_zone()
    {
        // [SCENARIO] Z15: the session's company metadata says Europe/Tallinn, so the web app's today can use it.
        await using var books = await Books.StartAsync(withZone: true);

        var company = Obj(Arr(await books.GetAsync("/companies")).Single(c => Str(Obj(c)["id"]) == CompanyId.ToString("D")));

        Assert.Equal("Europe/Tallinn", Str(company["timeZone"]));
    }

    [Fact]
    public async Task Z15_a_company_without_a_zone_lists_it_as_null()
    {
        // [SCENARIO] Z15: present and null, so the web app knows to fall back (and to say so).
        await using var books = await Books.StartAsync(withZone: false);

        var company = Obj(Arr(await books.GetAsync("/companies")).Single(c => Str(Obj(c)["id"]) == CompanyId.ToString("D")));

        Assert.True(company.ContainsKey("timeZone"), "GET /companies must list timeZone, null when the company has none: " + company.ToJsonString());
        Assert.Null(company["timeZone"]);
    }

    [Fact]
    public async Task Z16_after_a_change_the_companies_list_shows_the_new_zone()
    {
        // [SCENARIO] Z16.
        await using var books = await Books.StartAsync(withZone: true);
        await books.CommandAsync("company.set-time-zone", new JsonObject { ["commandId"] = Guid.NewGuid(), ["timeZone"] = "Europe/Helsinki" });

        var company = Obj(Arr(await books.GetAsync("/companies")).Single(c => Str(Obj(c)["id"]) == CompanyId.ToString("D")));

        Assert.Equal("Europe/Helsinki", Str(company["timeZone"]));
    }

    // --- §2 History and typed errors over REST -----------------------------------------------------------------------

    [Fact]
    public async Task Z13_the_change_of_zone_is_a_version_in_the_company_history()
    {
        // [SCENARIO] Z13 (the issue's "versioned and in History"): version 0->1 by company.create, 1->2 by
        // company.set-time-zone with its event and the field timeZone from Europe/Tallinn to Europe/Helsinki.
        await using var books = await Books.StartAsync(withZone: true);
        var commandId = Guid.NewGuid();
        await books.CommandAsync("company.set-time-zone", new JsonObject { ["commandId"] = commandId, ["timeZone"] = "Europe/Helsinki" });

        var history = Obj(await books.GetAsync($"/history/{FinanceStreams.CompanyCategory}/{CompanyId:D}"));

        Assert.Equal(2m, Num(history["version"]));
        var changes = Arr(history["changes"]).Select(Obj).ToArray();
        Assert.Equal(2, changes.Length);
        Assert.Equal(("company.create", 0m, 1m), (Str(changes[0]["command"]), Num(changes[0]["fromVersion"]), Num(changes[0]["toVersion"])));
        Assert.Equal("Europe/Tallinn", Str(Obj(changes[0]["after"])["timeZone"]));

        var change = changes[1];
        Assert.Equal(("company.set-time-zone", 1m, 2m), (Str(change["command"]), Num(change["fromVersion"]), Num(change["toVersion"])));
        Assert.Equal(commandId, Guid.Parse(Str(change["commandId"])));
        Assert.Equal(new[] { "company.time-zone-changed" }, Strings(change["events"]));
        var field = Obj(Assert.Single(Arr(change["fields"]).Select(Obj), f => Str(f["field"]) == "timeZone"));
        Assert.Equal(("Europe/Tallinn", "Europe/Helsinki"), (Str(field["before"]), Str(field["after"])));
    }

    [Fact]
    public async Task Z10_an_invalid_zone_over_REST_is_a_422_with_the_typed_error()
    {
        // [SCENARIO] Z10 on the wire (the issue's "an invalid zone is a typed error"): code, field and rule; nothing
        // committed; the companies list still says Europe/Tallinn.
        await using var books = await Books.StartAsync(withZone: true);

        var (status, body) = await books.PostAsync("/commands/company.set-time-zone", new JsonObject { ["commandId"] = Guid.NewGuid(), ["timeZone"] = "Mars/Olympus" });

        Assert.Equal(HttpStatusCode.UnprocessableEntity, status);
        var error = Obj(Assert.Single(Arr(body["errors"])));
        Assert.Equal(("company.time-zone-invalid", "timeZone", "iana-time-zone"), (Str(error["code"]), Str(error["field"]), Str(error["rule"])));
        Assert.False(Bool(body["committed"]));
        var company = Obj(Arr(await books.GetAsync("/companies")).Single(c => Str(Obj(c)["id"]) == CompanyId.ToString("D")));
        Assert.Equal("Europe/Tallinn", Str(company["timeZone"]));
    }

    [Fact]
    public async Task Z7_simulating_a_zone_change_shows_the_event_and_changes_nothing()
    {
        // Design rule 3: the simulation returns the event and writes nothing.
        await using var books = await Books.StartAsync(withZone: true);

        var simulated = await books.CommandAsync("company.set-time-zone", new JsonObject { ["commandId"] = Guid.NewGuid(), ["timeZone"] = "Europe/Helsinki" }, simulate: true);

        var events = Arr(simulated["steps"]).Select(Obj).SelectMany(s => Arr(s["events"]).Select(Obj)).ToArray();
        var changed = Assert.Single(events, e => Str(e["type"]) == "company.time-zone-changed");
        Assert.Equal(("Europe/Helsinki", "Europe/Tallinn"), (Str(Obj(changed["data"])["timeZone"]), Str(Obj(changed["data"])["previousTimeZone"])));
        var company = Obj(Arr(await books.GetAsync("/companies")).Single(c => Str(Obj(c)["id"]) == CompanyId.ToString("D")));
        Assert.Equal("Europe/Tallinn", Str(company["timeZone"]));
    }

    // --- one contract --------------------------------------------------------------------------------------------

    private static ContractSet Shipped() => ContractSet.Generate(ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules()));

    [Fact]
    public void The_zone_is_optional_on_company_create_and_required_on_company_set_time_zone()
    {
        var create = Shipped().FindCommand("company.create")!.ToolInputSchema();
        var set = Shipped().FindCommand("company.set-time-zone")!.ToolInputSchema();

        Assert.Contains("timeZone", Keys(create["properties"]));
        Assert.DoesNotContain("timeZone", Strings(create["required"]));
        Assert.Contains("timeZone", Strings(set["required"]));
        Assert.DoesNotContain("expectedVersion", Strings(set["required"]));
    }

    [Fact]
    public void The_zone_of_a_schedule_recurrence_is_optional()
    {
        // Z21: an omitted zone is the company's, so the contract must not require it.
        var recurrence = Obj(Obj(Shipped().FindCommand("schedule.create")!.ToolInputSchema()["properties"])["recurrence"]);

        Assert.Contains("timeZone", Keys(recurrence["properties"]));
        Assert.DoesNotContain("timeZone", recurrence["required"] is null ? [] : Strings(recurrence["required"]));
        Assert.Contains("cron", Strings(recurrence["required"]));
    }

    /// <summary>The shipped modules on the real host with the in-memory kernel and a fixed clock.</summary>
    private sealed class Books : IAsyncDisposable
    {
        private readonly WebApplication _app;
        private readonly HttpClient _client;

        private Books(WebApplication app, FixedClock clock)
        {
            _app = app;
            _client = app.GetTestClient();
            Clock = clock;
        }

        public FixedClock Clock { get; }

        /// <summary>
        /// The Estonian demo company (created by its plan, so in Europe/Tallinn) when <paramref name="withZone"/>; otherwise
        /// the same company as stored before #225: its company.created has no zone, then the fiscal year and the pack.
        /// </summary>
        public static async Task<Books> StartAsync(bool withZone, IModule? extra = null, ILoggerProvider? logs = null)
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

            Given(kernel, seed, CommandPlan.Of(new CreateCustomer(Guid.NewGuid(), CustomerC, "Põhja Puit OÜ", EstonianPostingGroups.Domestic, 14, VatTreatment: PartyVatTreatment.Domestic)));

            var clock = new FixedClock(LateEvening);
            var builder = NewDayHost.CreateBuilder(["--environment=Testing"], modules);
            builder.WebHost.UseTestServer();
            builder.Services.AddSingleton<IKernel>(kernel);
            builder.Services.AddSingleton<TimeProvider>(clock);
            if (logs is not null)
            {
                builder.Logging.AddProvider(logs);
            }

            var app = builder.Build();
            app.MapNewDay();
            await app.StartAsync(Ct);
            return new Books(app, clock);
        }

        private static void Given(InMemoryKernel kernel, CommandContext context, CommandPlan plan)
        {
            var result = kernel.Execute(context, plan);
            Assert.True(result.Committed && result.Succeeded, "Test setup must commit; got " + KernelJson.Canonical(result.Errors));
        }

        /// <summary>An invoice of 3 x 100.00 + 1 x 50.00 net, 24 % VAT: 434.00 on receivables 1200.</summary>
        public Task<JsonObject> PostInvoiceAsync(string postingDate)
        {
            JsonArray lines = [Line(3, 100.00m), Line(1, 50.00m)];
            return CommandAsync("sales.post-invoice", new JsonObject { ["commandId"] = Guid.NewGuid(), ["customerId"] = CustomerC, ["postingDate"] = postingDate, ["lines"] = lines });

            static JsonObject Line(int quantity, decimal price) => new()
            {
                ["description"] = "Consulting",
                ["quantity"] = quantity,
                ["unitPrice"] = price,
                ["productGroup"] = EstonianPostingGroups.Services,
                ["taxCategory"] = EstonianTaxCategories.Standard,
            };
        }

        /// <summary>The account's balance as of today (<c>GET /records/account/{no}</c>).</summary>
        public async Task<decimal> BalanceAsync(string account) =>
            Num(Obj(Obj(await GetAsync("/records/" + FinanceReadNames.Account + "/" + account))["values"])["balance"]);

        /// <summary>Runs or simulates one command over REST; fails unless it is accepted.</summary>
        public async Task<JsonObject> CommandAsync(string name, JsonObject body, bool simulate = false)
        {
            var path = simulate ? $"/commands/{name}/simulate" : $"/commands/{name}";
            var (status, result) = await PostAsync(path, body);
            Assert.True(status == HttpStatusCode.OK && result["succeeded"]?.GetValue<bool>() == true, $"POST {path} must be accepted; got {(int)status}: {result.ToJsonString()}");
            return result;
        }

        public async Task<(HttpStatusCode Status, JsonObject Body)> PostAsync(string path, JsonObject body)
        {
            // company.set-time-zone is a settings change and needs a reason (#368); every command the books post gives one.
            if (path.StartsWith("/commands/", StringComparison.Ordinal) && !body.ContainsKey("provenance"))
            {
                Payloads.Because(body);
            }

            using var response = await ToyHost.PostAsync(_client, path, body);
            var text = await response.Content.ReadAsStringAsync(Ct);
            return (response.StatusCode, Obj(JsonNode.Parse(text)));
        }

        public async Task<JsonNode> GetAsync(string path)
        {
            using var response = await _client.GetAsync(path, Ct);
            var text = await response.Content.ReadAsStringAsync(Ct);
            Assert.True(response.StatusCode == HttpStatusCode.OK, $"GET {path} must answer 200; got {(int)response.StatusCode}: {text}");
            return JsonNode.Parse(text) ?? throw new InvalidOperationException($"GET {path} answered JSON null.");
        }

        public async ValueTask DisposeAsync()
        {
            _client.Dispose();
            await _app.DisposeAsync();
        }
    }
}

/// <summary>A module whose company.time-zone provider always throws (spec company-time-zone Z26).</summary>
public sealed class ThrowingZoneModule : IModule
{
    public string Name => "throwingzone";

    public void Register(IModuleBuilder builder) => builder.Provide(CompanyTime.Zone, new Thrower());

    private sealed class Thrower : IChainedProvider<CompanyTimeZoneRequest, string?>
    {
        public string? Provide(CompanyTimeZoneRequest request, string? previous, IReadContext reads) =>
            throw new InvalidOperationException("The zone provider failed (test).");
    }
}

/// <summary>Captures log entries of the host under test.</summary>
public sealed class CapturingLoggerProvider : ILoggerProvider
{
    private readonly System.Collections.Concurrent.ConcurrentQueue<(LogLevel Level, string Category, string Message)> _entries = new();

    public IReadOnlyList<(LogLevel Level, string Category, string Message)> Entries => [.. _entries];

    public void Clear() => _entries.Clear();

    public ILogger CreateLogger(string categoryName) => new Logger(this, categoryName);

    public void Dispose()
    {
    }

    private sealed class Logger(CapturingLoggerProvider owner, string category) : ILogger
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            owner._entries.Enqueue((logLevel, category, formatter(state, exception)));
    }
}
