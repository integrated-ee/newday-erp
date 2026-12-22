using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol.Client;
using NewDay.Contracts;
using NewDay.Host.Identity;
using NewDay.Host.Tests.Identity;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Localization.EE;
using NewDay.Localization.EE.Tests;
using NewDay.Localization.EU;
using NewDay.Modules.Finance;
using NewDay.Modules.Inventory;
using static NewDay.Host.Tests.Identity.ReadSurface;
using CreateCompany = NewDay.Modules.Finance.CreateCompany;

namespace NewDay.Host.Tests;

/// <summary>
/// docs/specs/auto-pack-updates.md on the shipped distribution with identity and the PostgreSQL kernel (#505; needs Docker,
/// each test its own database): the example company of section 8 AP50–AP52 and AP56, the demo and pack-less companies
/// AP54–AP55, the worker across hosts AP45 and racing a person AP46, the switch AP48, the home item AP69 and the
/// surfaces AP28, AP32 and AP34.
/// The company on an older pack is made with <see cref="EstonianPackHistoryModule"/> (section 10), installed after the
/// shipped modules. Unless a test is about the background worker, the hosts run with <c>CountryPacks:CheckInterval=0</c>
/// and the test drives <see cref="PackUpdateRunner"/> itself.
/// </summary>
public sealed class PackUpdateHostTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const string AdminScopes = "openid customer.write sales.post setup.admin identity.admin";

    private const string AccountantScopes = "openid customer.write sales.post";

    private const string Ee = EstonianLocalizationModule.PackCode;

    private const string Update1500 = "account-update:1500:no-direct-posting";

    private const string GoodsSetup = "inventory-setup:GOODS";

    private static readonly string Off = FinanceServer.CheckIntervalKey + "=00:00:00";

    private static TenantId Tenant => new(DevTenant.TenantId);

    private static CompanyId Company => new(Demo);

    // ---- hosts and givens ------------------------------------------------------------------------------------------------

    private static IModule[] Modules(EstonianPackHistoryModule history) => [.. global::NewDay.Server.Distribution.Modules(), history];

    private static Task<IdentityTestHost> StartAsync(string database, EstonianPackHistoryModule history, params string[] settings) =>
        IdentityTestHost.StartOnDatabaseAsync(database, modules: Modules(history), settings: settings);

    /// <summary>A host with the worker off and the demo company id created in Estonia on pack EE <paramref name="version"/>.</summary>
    private async Task<(IdentityTestHost Host, PostgresKernel Kernel, string Database)> OnVersionAsync(int version, bool rename1500 = false)
    {
        var database = await postgres.CreateDatabaseAsync();
        var history = new EstonianPackHistoryModule();
        var host = await StartAsync(database, history, Off);
        try
        {
            var kernel = KernelOf(host);
            await ApplyAtAsync(kernel, history, version);
            if (rename1500)
            {
                await GivenAsync(kernel, Demo, new UpdateAccount(Guid.NewGuid(), EstonianAccounts.Inventory, Name: "Our stock"));
            }

            return (host, kernel, database);
        }
        catch
        {
            await host.DisposeAsync();
            throw;
        }
    }

    private static async Task ApplyAtAsync(PostgresKernel kernel, EstonianPackHistoryModule history, int version)
    {
        history.Version = version;
        await GivenAsync(kernel, Demo,
            new CreateCompany(Guid.NewGuid(), Demo, "Demo OÜ", "12345678", "EUR", "EE", new DateOnly(2026, 1, 1)),
            new ApplyCountryPack(Guid.NewGuid(), Ee));
        history.Version = null;
        Assert.Equal(version, (await AppliedAsync(kernel))?.Version);
    }

    private static PackUpdateRunner Runner(PostgresKernel kernel, PackUpdateFailures? failures = null) =>
        new(kernel, kernel, kernel.Catalog, TimeProvider.System, failures ?? new PackUpdateFailures());

    private static async Task<AppliedSetupPackState?> AppliedAsync(PostgresKernel kernel, string pack = Ee) =>
        (await kernel.GetStateAsync(Tenant, FinanceStreams.SetupPack(Company, pack), Ct))?.State as AppliedSetupPackState;

    private static async Task<T?> StateAsync<T>(PostgresKernel kernel, StreamId stream)
        where T : class =>
        (await kernel.GetStateAsync(Tenant, stream, Ct))?.State as T;

    private static async Task<RecordedEvent[]> LogAsync(PostgresKernel kernel) => [.. await kernel.ReadLogAsync(Ct)];

    private static Guid Derived(string what, int version = 22, string pack = Ee) =>
        DerivedIds.For(Tenant, "pack-additions", Demo.ToString("D"), pack, version.ToString(System.Globalization.CultureInfo.InvariantCulture), what);

    private static async Task<JsonObject> ModulesAsync(IdentityTestHost host, string token) => Obj(await OkAsync(host, "/system/modules", token, DemoId));

    private static JsonObject Pack(JsonObject answer, string code) => Find(Obj(answer["company"])["packs"], "code", code);

    /// <summary>EE v18's modifying steps (manufacturing M2): a person confirms them, so they wait below 18 (manufacturing erratum E16).</summary>
    private static readonly string[] Version18Modifying = ["inventory-setup-adjustment:PRODUCTS", "inventory-setup-consumption:GOODS", "manufacturing-settings-capitalisation"];

    /// <summary>The v18 modifying steps that wait when the GOODS setup is skipped (1500 renamed): the GOODS consumption step is moot.</summary>
    private static readonly string[] Version18ModifyingWithoutGoods = ["inventory-setup-adjustment:PRODUCTS", "manufacturing-settings-capitalisation"];

    /// <summary>
    /// EE v19's modifying step (year-end close YE4, erratum YEE20, #71): the year-end result account 2990 on a ledger setup
    /// that names none, which every company on 8–18 has. It waits for a person, independent of 1500 and GOODS.
    /// </summary>
    private const string Version19Modifying = "ledger-setup:year-end-result-account";

    /// <summary>
    /// EE v20's modifying steps (the press 5 % rate from 2022-08-01, #499; spec vat-returns-history "EE pack v20", E6): the
    /// PRESS rate row from 2022-08-01 and the correction of the row from 2022-01-01 to 9 %. Every company below 20 has PRESS
    /// with 5 % from 2022-01-01, so both wait for a person, independent of 1500, GOODS and the ledger setup.
    /// </summary>
    private static readonly string[] Version20Modifying = ["tax-rate:PRESS:2022-08-01", "tax-rate-correction:PRESS:2022-01-01"];

    /// <summary>
    /// EE v22's modifying steps (products VAT, spec ee-products-vat-mapping, #599): the PRODUCTS rows of the eu and non-eu
    /// mappings, which a company with inventory and version 7's mappings gets only when a person accepts them.
    /// </summary>
    private static readonly string[] Version22Modifying = ["tax-treatment-mapping-products:eu", "tax-treatment-mapping-products:non-eu"];

    private static int? Int(JsonNode? node) => node is JsonValue v && v.TryGetValue<int>(out var i) ? i : null;

    private static bool? Bool(JsonNode? node) => node is JsonValue v && v.TryGetValue<bool>(out var b) ? b : null;

    private static async Task<(HttpStatusCode Status, string Body)> PostAsync(IdentityTestHost host, string path, JsonNode body, string token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Headers.TryAddWithoutValidation(IdentityPaths.CompanyHeader, DemoId);
        using var response = await host.Client.SendAsync(request, Ct);
        return (response.StatusCode, await response.Content.ReadAsStringAsync(Ct));
    }

    private static async Task<JsonObject[]> SetupWarningsAsync(IdentityTestHost host, string token) =>
        [.. Arr(await OkAsync(host, "/queries/" + InventoryReadNames.SetupWarnings, token, DemoId)).Select(Obj)];

    private static async Task<int?> PackUpdatesAsync(IdentityTestHost host, string token)
    {
        var work = Arr((await OkAsync(host, "/home/key-figures", token, DemoId))["work"]);
        var item = work.Select(Obj).SingleOrDefault(w => Str(w["code"]) == "pack-updates");
        return item is null ? null : Int(item["count"]);
    }

    /// <summary>Polls until <paramref name="done"/> holds or a minute passes.</summary>
    private static async Task<bool> EventuallyAsync(Func<Task<bool>> done)
    {
        var until = DateTimeOffset.UtcNow.AddMinutes(1);
        while (DateTimeOffset.UtcNow < until)
        {
            if (await done())
            {
                return true;
            }

            await Task.Delay(250, Ct);
        }

        return await done();
    }

    // ---- AP50–AP52, AP56: the example company of section 8 --------------------------------------------------------------

    [Fact]
    public async Task AP50_the_worker_adds_what_12_to_20_brought_holds_the_two_steps_and_v18s_v19s_and_v20s_modifying_ones_and_the_page_needs_confirmation()
    {
        var (host, kernel, _) = await OnVersionAsync(11);
        await using var _host = host;
        var admin = (await host.SignInWebAsync(DevTenant.Admin, AdminScopes)).RequireAccessToken();
        var before = (await LogAsync(kernel)).Length;

        await Runner(kernel).RunAsync(Tenant, Ct);

        var written = (await LogAsync(kernel)).Skip(before).ToArray();
        Assert.Single(written.Select(e => e.CommandId).Where(id => id == Derived("command")).Distinct());
        var applied = Assert.Single(written.Select(e => e.Event).OfType<CountryPackAdditionsApplied>());
        Assert.Equal((Ee, 22, 11), (applied.PackCode, applied.Version, applied.FromVersion));
        Assert.Equal(new[] { Update1500, GoodsSetup, Version19Modifying }.Concat(Version18Modifying).Concat(Version20Modifying).Concat(Version22Modifying).Order(StringComparer.Ordinal).ToArray(), applied.Held.Order(StringComparer.Ordinal).ToArray());
        Assert.Empty(written.Select(e => e.Event).OfType<CountryPackAdditionsRefused>());

        foreach (var account in new[] { "1510", "2110", "1520", "1530", "4030", "4040", "4050", "4060", "4070", "4080", "4400" })
        {
            Assert.NotNull(await StateAsync<AccountState>(kernel, FinanceStreams.Account(Company, account)));
        }

        foreach (var series in new[] { "ST", "PO", "GR", "SO", "SH", "CA", "PRT", "SRT", "SV", "MO", "MP", "PLN" })
        {
            Assert.NotNull(await StateAsync<NumberSeriesState>(kernel, NumberSeries.Definition(Company, series)));
        }

        Assert.NotNull(await StateAsync<InventoryPostingSetupState>(kernel, InventoryStreams.PostingSetup(Company, EstonianPostingGroups.Products)));
        Assert.True((await StateAsync<AccountState>(kernel, FinanceStreams.Account(Company, EstonianAccounts.Inventory)))!.DirectPosting);
        Assert.Null(await StateAsync<InventoryPostingSetupState>(kernel, InventoryStreams.PostingSetup(Company, "GOODS")));
        Assert.Null(await AppliedAsync(kernel, EuLocalizationModule.PackCode));
        Assert.Null(await kernel.GetStateAsync(Tenant, Schedules.Record(Company, EuLocalizationModule.EcbScheduleCode), Ct));
        Assert.Equal(11, (await AppliedAsync(kernel))!.Version);

        // The audit: the system actor, the reason and the vouched source.
        var audit = Assert.Single(await kernel.FindAuditAsync(Tenant, [Derived("command")], Ct));
        Assert.Equal((Derived("plan"), "country-packs", ActorKind.System, (Actor?)null), (audit.PlanId, audit.Actor.Id, audit.Actor.Kind, audit.OnBehalfOf));
        Assert.Equal("Country pack EE 11 → 22: automatic additions.", audit.Provenance.Reason);
        var source = Assert.Single(audit.Provenance.Sources);
        Assert.Equal(("country-pack", "EE@22"), (source.Kind, source.Id));

        var answer = await ModulesAsync(host, admin);
        var ee = Pack(answer, Ee);
        Assert.Equal(("needs-confirmation", (int?)11, (int?)22, (bool?)true), (Str(ee["status"]), Int(ee["appliedVersion"]), Int(ee["latestVersion"]), Bool(ee["updateAvailable"])));
        var auto = Obj(ee["autoUpdate"]);
        Assert.Equal(((int?)11, (int?)22, (int?)10, (bool?)false), (Int(auto["fromVersion"]), Int(auto["version"]), Int(auto["heldCount"]), Bool(auto["acknowledged"])));
        Assert.Empty(Arr(auto["refused"]));
        var added = Arr(auto["added"]).Select(Obj).ToArray();
        // Section 8: the ten accounts and eleven series an EE 11 chart lacks, and v18's 4080 (manufacturing erratum E16);
        // v21's series PLN (planning P3, #492; the host has the planning module) makes twelve series.
        Assert.Equal(11, Int(Assert.Single(added, a => Str(a["command"]) == "account.create")["count"]));
        Assert.Equal(12, Int(Assert.Single(added, a => Str(a["command"]) == "number-series.define")["count"]));
        Assert.Equal("Create G/L account", Str(Obj(Assert.Single(added, a => Str(a["command"]) == "account.create")["label"])["en"]));
        Assert.All(added, a => Assert.False(string.IsNullOrEmpty(Str(Obj(a["label"])["en"]))));
        Assert.Equal("not-applied", Str(Pack(answer, EuLocalizationModule.PackCode)["status"]));
        Assert.Null(Pack(answer, EuLocalizationModule.PackCode)["autoUpdate"]);
    }

    [Fact]
    public async Task AP51_the_admins_update_previews_exactly_the_held_steps_and_executing_it_is_up_to_date()
    {
        var (host, kernel, _) = await OnVersionAsync(11);
        await using var _host = host;
        var admin = (await host.SignInWebAsync(DevTenant.Admin, AdminScopes)).RequireAccessToken();
        await Runner(kernel).RunAsync(Tenant, Ct);
        var payload = new JsonObject { ["commandId"] = Guid.NewGuid(), ["packCode"] = Ee };

        var (status, body) = await PostAsync(host, "/commands/countrypack.apply/simulate", payload.DeepClone(), admin);

        Assert.True(status == HttpStatusCode.OK, $"{(int)status}: {body}");
        var preview = JsonSerializer.Deserialize<CommandResult>(body, ContractJson.Options)!;
        Assert.True(preview.Succeeded, body);
        Assert.Equal("countrypack.applied", preview.Steps[0].Events[0].Type);
        Assert.Equal(22, preview.Steps[0].Events[0].Data.GetProperty("version").GetInt32());
        // The two held steps of v12, v18's three modifying steps, v19's year-end result account, v20's two press steps and
        // v22's two products mapping steps.
        var rest = preview.Steps.Skip(1).Select(s => s.Command).ToArray();
        Assert.Equal(10, rest.Length);
        Assert.Equal(2, rest.Count(c => c == "tax.set-rate"));
        Assert.Equal(2, rest.Count(c => c == "tax.set-treatment-mapping"));
        Assert.Contains("account.update", rest);
        Assert.Contains("inventory.set-posting-setup", rest);
        Assert.Single(rest, c => c == "ledger-setup.set");

        _ = await PostCommandAsync(host, admin, "countrypack.apply", payload.DeepClone().AsObject(), DemoId);

        var ee = Pack(await ModulesAsync(host, admin), Ee);
        Assert.Equal(("up-to-date", (int?)22, (int?)22, (bool?)false), (Str(ee["status"]), Int(ee["appliedVersion"]), Int(ee["latestVersion"]), Bool(ee["updateAvailable"])));
        Assert.False((await StateAsync<AccountState>(kernel, FinanceStreams.Account(Company, EstonianAccounts.Inventory)))!.DirectPosting);
        Assert.NotNull(await StateAsync<InventoryPostingSetupState>(kernel, InventoryStreams.PostingSetup(Company, "GOODS")));
    }

    [Fact]
    public async Task AP52_with_1500_renamed_only_v18s_v19s_and_v20s_modifying_steps_wait_and_EE_needs_confirmation()
    {
        var (host, kernel, _) = await OnVersionAsync(11, rename1500: true);
        await using var _host = host;
        var admin = (await host.SignInWebAsync(DevTenant.Admin, AdminScopes)).RequireAccessToken();

        await Runner(kernel).RunAsync(Tenant, Ct);

        var applied = Assert.Single((await LogAsync(kernel)).Select(e => e.Event).OfType<CountryPackAdditionsApplied>());
        // Nothing of v12 waits; v18's modifying steps (but the moot GOODS one), v19's and v20's wait for a person
        // (manufacturing erratum E16, year-end erratum YEE20, vat-returns-history E6).
        Assert.Equal(Version18ModifyingWithoutGoods.Append(Version19Modifying).Concat(Version20Modifying).Concat(Version22Modifying).Order(StringComparer.Ordinal).ToArray(), applied.Held.Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(11, (await AppliedAsync(kernel))!.Version);
        Assert.Null(await StateAsync<InventoryPostingSetupState>(kernel, InventoryStreams.PostingSetup(Company, "GOODS")));
        Assert.Equal(("needs-confirmation", (bool?)true), (Str(Pack(await ModulesAsync(host, admin), Ee)["status"]), Bool(Pack(await ModulesAsync(host, admin), Ee)["updateAvailable"])));

        // EffectiveVersion stays 11 while v18's steps wait, so INV19a does not show yet (manufacturing erratum E16).
        Assert.DoesNotContain(await SetupWarningsAsync(host, admin), w => Str(w["code"]) == "inventory.setup-not-applied");
    }

    [Fact]
    public async Task AP56_renaming_1500_after_the_run_leaves_v18s_v19s_and_v20s_modifying_steps_waiting_at_applied_11_and_the_worker_submits_nothing()
    {
        var (host, kernel, _) = await OnVersionAsync(11);
        await using var _host = host;
        var admin = (await host.SignInWebAsync(DevTenant.Admin, AdminScopes)).RequireAccessToken();
        await Runner(kernel).RunAsync(Tenant, Ct);
        Assert.Empty(await SetupWarningsAsync(host, admin)); // While the update waits for confirmation, INV19a does not show.

        await GivenAsync(kernel, Demo, new UpdateAccount(Guid.NewGuid(), EstonianAccounts.Inventory, Name: "Our stock"));

        var ee = Pack(await ModulesAsync(host, admin), Ee);
        // v12's held steps are moot; v18's two other modifying steps, v19's, v20's two and v22's two still wait (E16, YEE20, E6, #599).
        Assert.Equal(("needs-confirmation", (bool?)true, (int?)11), (Str(ee["status"]), Bool(ee["updateAvailable"]), Int(ee["appliedVersion"])));
        Assert.Equal(7, Int(Obj(ee["autoUpdate"])["heldCount"]));

        var before = (await LogAsync(kernel)).Length;
        await Runner(kernel).RunAsync(Tenant, Ct);
        Assert.Equal(before, (await LogAsync(kernel)).Length);

        Assert.Equal(11, await kernel.ReadCommittedAsync(Seed(Demo), reads => SetupPacks.EffectiveVersion(Company, Ee, reads), Ct));
        // While v18's steps wait, INV19a does not show (manufacturing erratum E16).
        Assert.DoesNotContain(await SetupWarningsAsync(host, admin), w => Str(w["code"]) == "inventory.setup-not-applied");
    }

    // ---- AP54, AP55: nothing to do ---------------------------------------------------------------------------------------

    [Fact]
    public async Task AP54_the_demo_company_seeded_at_the_current_version_gets_nothing()
    {
        var database = await postgres.CreateDatabaseAsync();
        await using var host = await StartAsync(database, new EstonianPackHistoryModule(), Off);
        var kernel = KernelOf(host);
        await GivenAsync(kernel, Demo, EstonianDemoCompany.Plan(Tenant, Demo, 2026));
        Assert.Equal(22, (await AppliedAsync(kernel))!.Version);
        var before = (await LogAsync(kernel)).Length;

        await Runner(kernel).RunAsync(Tenant, Ct);

        Assert.Equal(before, (await LogAsync(kernel)).Length);
    }

    [Fact]
    public async Task AP55_a_German_company_and_an_Estonian_company_without_its_pack_get_nothing()
    {
        var database = await postgres.CreateDatabaseAsync();
        await using var host = await StartAsync(database, new EstonianPackHistoryModule(), Off);
        var kernel = KernelOf(host);
        var german = Guid.NewGuid();
        await GivenAsync(kernel, german, new CreateCompany(Guid.NewGuid(), german, "Muster GmbH", "HRB 1", "EUR", "DE", new DateOnly(2026, 1, 1)));
        await GivenAsync(kernel, Demo, new CreateCompany(Guid.NewGuid(), Demo, "Uus OÜ", "12345678", "EUR", "EE", new DateOnly(2026, 1, 1)));
        var before = (await LogAsync(kernel)).Length;

        await Runner(kernel).RunAsync(Tenant, Ct);

        Assert.Equal(before, (await LogAsync(kernel)).Length);
        Assert.Null(await AppliedAsync(kernel));
    }

    // ---- AP45, AP48: the background worker -------------------------------------------------------------------------------

    [Fact]
    public async Task AP48_an_interval_of_0_turns_the_worker_off_including_the_startup_run_and_the_default_runs_at_startup()
    {
        var (seeding, _, database) = await OnVersionAsync(11);
        await seeding.DisposeAsync();

        await using (var off = await StartAsync(database, new EstonianPackHistoryModule(), Off))
        {
            await Task.Delay(TimeSpan.FromSeconds(10), Ct);
            Assert.Empty((await LogAsync(KernelOf(off))).Select(e => e.Event).OfType<CountryPackAdditionsApplied>());
        }

        // The control: the same database with the default interval is updated shortly after startup.
        await using var on = await StartAsync(database, new EstonianPackHistoryModule());
        Assert.True(
            await EventuallyAsync(async () => (await LogAsync(KernelOf(on))).Any(e => e.Event is CountryPackAdditionsApplied)),
            "With the default interval the worker must run shortly after startup.");
    }

    [Fact]
    public async Task M6_an_unparseable_interval_does_not_stop_the_host_the_worker_logs_it_and_runs_on_the_default()
    {
        // Review of PR #511 (m6).
        var (seeding, _, database) = await OnVersionAsync(11);
        await seeding.DisposeAsync();
        var logs = new CapturingLoggerProvider();

        await using var host = await IdentityTestHost.StartOnDatabaseAsync(
            database,
            modules: Modules(new EstonianPackHistoryModule()),
            settings: [FinanceServer.CheckIntervalKey + "=every-hour"],
            services: s => s.AddSingleton<ILoggerProvider>(logs));

        Assert.True(
            await EventuallyAsync(async () => (await LogAsync(KernelOf(host))).Any(e => e.Event is CountryPackAdditionsApplied)),
            "With an unparseable interval the worker must still run on the default, starting shortly after startup.");
        Assert.Contains(logs.Entries, e => e.Level >= LogLevel.Warning && e.Message.Contains("CheckInterval", StringComparison.Ordinal));
        var admin = (await host.SignInWebAsync(DevTenant.Admin, AdminScopes)).RequireAccessToken();
        Assert.Equal("needs-confirmation", Str(Pack(await ModulesAsync(host, admin), Ee)["status"]));
    }

    private sealed class CapturingLoggerProvider : ILoggerProvider
    {
        private readonly System.Collections.Concurrent.ConcurrentQueue<(LogLevel Level, string Message)> _entries = new();

        public IReadOnlyCollection<(LogLevel Level, string Message)> Entries => [.. _entries];

        public ILogger CreateLogger(string categoryName) => new Logger(_entries);

        public void Dispose()
        {
        }

        private sealed class Logger(System.Collections.Concurrent.ConcurrentQueue<(LogLevel Level, string Message)> entries) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
                entries.Enqueue((logLevel, formatter(state, exception) + (exception is null ? string.Empty : " " + exception.Message)));
        }
    }

    [Fact]
    public async Task AP45_two_hosts_on_one_database_commit_the_additions_once_and_record_no_refusal()
    {
        var (seeding, _, database) = await OnVersionAsync(11);
        await seeding.DisposeAsync();

        var starting = new[] { StartAsync(database, new EstonianPackHistoryModule()), StartAsync(database, new EstonianPackHistoryModule()) };
        var hosts = await Task.WhenAll(starting);
        try
        {
            var kernel = KernelOf(hosts[0]);
            Assert.True(await EventuallyAsync(async () => (await LogAsync(kernel)).Any(e => e.Event is CountryPackAdditionsApplied)), "The additions must commit.");
            await Task.Delay(TimeSpan.FromSeconds(5), Ct); // Let the other host's attempt finish.

            var log = await LogAsync(kernel);
            Assert.Single(log.Select(e => e.Event).OfType<CountryPackAdditionsApplied>());
            Assert.Empty(log.Select(e => e.Event).OfType<CountryPackAdditionsRefused>());
            var audit = await kernel.FindAuditAsync(Tenant, [Derived("command")], Ct);
            Assert.Single(audit);
            var stepIds = EstonianSetup.Pack.Steps.Select(s => SetupPacks.AutoStepCommandId(Tenant, Company, Ee, 22, s.Key)).ToArray();
            var steps = await kernel.FindAuditAsync(Tenant, stepIds, Ct);
            Assert.NotEmpty(steps);
            Assert.Equal(steps.Count, steps.Select(s => s.CommandId).Distinct().Count());
            Assert.All(steps, s => Assert.Equal(Derived("plan"), s.PlanId));
        }
        finally
        {
            foreach (var host in hosts)
            {
                await host.DisposeAsync();
            }
        }
    }

    // ---- AP46: racing a person -------------------------------------------------------------------------------------------

    [Fact]
    public async Task AP46_a_person_applying_while_the_worker_runs_ends_at_22_with_each_step_committed_once()
    {
        for (var round = 0; round < 3; round++)
        {
            var (host, kernel, _) = await OnVersionAsync(11);
            await using var _host = host;
            var person = Seed(Demo) with
            {
                Actor = new Actor(DevTenant.AdminPersonId.ToString("D"), ActorKind.Person),
                Provenance = new Provenance("Update pack."),
                Scopes = [NewDayScopes.SetupAdmin],
            };
            var personApply = new ApplyCountryPack(Guid.NewGuid(), Ee);

            var worker = Runner(kernel).RunAsync(Tenant, Ct);
            var manual = kernel.ExecuteAsync(person, CommandPlan.Of(personApply), Ct);
            await worker;
            var applied = await manual;

            Assert.True(applied.Committed, KernelJson.Canonical(applied.Errors));
            Assert.Equal(22, (await AppliedAsync(kernel))!.Version);
            Assert.False((await StateAsync<AccountState>(kernel, FinanceStreams.Account(Company, EstonianAccounts.Inventory)))!.DirectPosting);
            Assert.NotNull(await StateAsync<InventoryPostingSetupState>(kernel, InventoryStreams.PostingSetup(Company, "GOODS")));
            Assert.Empty((await LogAsync(kernel)).Select(e => e.Event).OfType<CountryPackAdditionsRefused>());

            // Each step ran on one path only: never under both the worker's id and the person's.
            foreach (var step in EstonianSetup.Pack.Steps)
            {
                var ids = new[] { SetupPacks.AutoStepCommandId(Tenant, Company, Ee, 22, step.Key), SetupPacks.StepCommandId(Tenant, Company, Ee, 22, step.Key) };
                Assert.True((await kernel.FindAuditAsync(Tenant, ids, Ct)).Count <= 1, step.Key + " was committed on both paths.");
            }
        }
    }

    // ---- AP69: the home item ---------------------------------------------------------------------------------------------

    [Fact]
    public async Task AP69_the_home_item_counts_EE_only_until_applied_and_read_and_the_accountant_has_no_item()
    {
        var (host, kernel, _) = await OnVersionAsync(11);
        await using var _host = host;
        var admin = (await host.SignInWebAsync(DevTenant.Admin, AdminScopes)).RequireAccessToken();
        var accountant = (await host.SignInWebAsync(DevTenant.Accountant, AccountantScopes)).RequireAccessToken();
        Assert.Equal(0, await PackUpdatesAsync(host, admin));
        await Runner(kernel).RunAsync(Tenant, Ct);

        Assert.Equal(1, await PackUpdatesAsync(host, admin));
        Assert.Null(await PackUpdatesAsync(host, accountant));

        _ = await PostCommandAsync(host, admin, "countrypack.apply", new JsonObject { ["commandId"] = Guid.NewGuid(), ["packCode"] = Ee }, DemoId);
        Assert.Equal(1, await PackUpdatesAsync(host, admin)); // The notice is still unread.
        _ = await PostCommandAsync(host, admin, "countrypack.acknowledge-update", new JsonObject { ["commandId"] = Guid.NewGuid(), ["packCode"] = Ee, ["version"] = 22 }, DemoId);

        Assert.Equal(0, await PackUpdatesAsync(host, admin));
        Assert.Equal("not-applied", Str(Pack(await ModulesAsync(host, admin), EuLocalizationModule.PackCode)["status"]));
    }

    // ---- AP28, AP32, AP34: the surfaces ----------------------------------------------------------------------------------

    [Fact]
    public async Task AP28_a_plan_request_cannot_ask_for_an_add_only_plan()
    {
        Assert.Null(typeof(PlanRequest).GetProperty("AddOnly"));
        var (host, kernel, _) = await OnVersionAsync(20);
        await using var _host = host;
        var admin = (await host.SignInWebAsync(DevTenant.Admin, AdminScopes)).RequireAccessToken();
        var commandId = Guid.NewGuid();
        var plan = new JsonObject
        {
            ["addOnly"] = true,
            ["steps"] = new JsonArray(new JsonObject
            {
                ["command"] = "account.create",
                ["input"] = new JsonObject { ["commandId"] = commandId, ["no"] = "9990", ["name"] = "Test", ["category"] = "expense" },
            }),
            ["provenance"] = new JsonObject { ["reason"] = Reason },
        };

        var (status, body) = await PostAsync(host, "/plans", plan, admin);

        // Whatever the gateway does with an unknown member, the kernel never sees an add-only plan.
        Assert.DoesNotContain(KernelErrorCodes.AddOnlyPlanInvalid, body, StringComparison.Ordinal);
        if (status == HttpStatusCode.OK)
        {
            var result = JsonSerializer.Deserialize<CommandResult>(body, ContractJson.Options)!;
            Assert.True(result.Committed, body);
            Assert.Single(await kernel.FindAuditAsync(Tenant, [commandId], Ct));
        }
        else
        {
            Assert.Empty(await kernel.FindAuditAsync(Tenant, [commandId], Ct));
        }
    }

    [Fact]
    public async Task AP32_the_accountant_without_setup_admin_may_not_mark_the_update_read()
    {
        var (host, kernel, _) = await OnVersionAsync(11);
        await using var _host = host;
        await Runner(kernel).RunAsync(Tenant, Ct);
        var accountant = (await host.SignInWebAsync(DevTenant.Accountant, AccountantScopes)).RequireAccessToken();
        var commandId = Guid.NewGuid();

        var (status, body) = await PostAsync(host, "/commands/countrypack.acknowledge-update",
            new JsonObject { ["commandId"] = commandId, ["packCode"] = Ee, ["version"] = 22, ["provenance"] = new JsonObject { ["reason"] = Reason } }, accountant);

        Assert.True(status == HttpStatusCode.Forbidden, $"{(int)status}: {body}");
        Assert.Contains("auth.missing-scope", body, StringComparison.Ordinal);
        Assert.Empty(await kernel.FindAuditAsync(Tenant, [commandId], Ct));
        Assert.False((await AppliedAsync(kernel))!.Auto!.Acknowledged);
    }

    [Fact]
    public async Task AP34_the_two_worker_commands_are_internal_on_REST_and_absent_from_MCP_even_for_the_admin()
    {
        var (host, kernel, _) = await OnVersionAsync(11);
        await using var _host = host;
        var admin = (await host.SignInWebAsync(DevTenant.Admin, AdminScopes)).RequireAccessToken();
        var forged = new (string Name, JsonObject Body)[]
        {
            ("countrypack.apply-additions", new JsonObject { ["commandId"] = Guid.NewGuid(), ["packCode"] = Ee }),
            ("countrypack.record-additions-refusal", new JsonObject
            {
                ["commandId"] = Guid.NewGuid(),
                ["packCode"] = Ee,
                ["version"] = 22,
                ["reasons"] = new JsonArray(new JsonObject { ["code"] = "forged", ["field"] = null, ["rule"] = null, ["stepKey"] = null }),
            }),
        };

        foreach (var (name, body) in forged)
        {
            foreach (var path in new[] { "/commands/" + name, "/commands/" + name + "/simulate" })
            {
                var (status, text) = await PostAsync(host, path, body.DeepClone(), admin);
                Assert.True(status == HttpStatusCode.Forbidden, $"{path}: {(int)status} {text}");
                Assert.Contains(AccessErrorCodes.InternalCommand, text, StringComparison.Ordinal);
            }
        }

        Assert.Empty(await kernel.FindAuditAsync(Tenant, [.. forged.Select(f => f.Body["commandId"]!.GetValue<Guid>())], Ct));
        Assert.Null((await AppliedAsync(kernel))!.Auto);

        await using var mcp = await ConnectMcpAsync(host, admin);
        var tools = (await mcp.ListToolsAsync(cancellationToken: Ct)).Select(t => t.Name).ToArray();
        Assert.Contains("countrypack_acknowledge_update", tools);
        Assert.DoesNotContain("countrypack_apply_additions", tools);
        Assert.DoesNotContain("countrypack_record_additions_refusal", tools);
    }

    private static async Task<McpClient> ConnectMcpAsync(IdentityTestHost host, string accessToken)
    {
        var http = host.App.GetTestClient();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        http.DefaultRequestHeaders.TryAddWithoutValidation(IdentityPaths.CompanyHeader, DemoId);
        var transport = new HttpClientTransport(
            new HttpClientTransportOptions { Endpoint = new Uri(http.BaseAddress!, ContractEndpoints.McpPath), TransportMode = HttpTransportMode.StreamableHttp },
            http,
            NullLoggerFactory.Instance,
            ownsHttpClient: true);
        try
        {
            return await McpClient.CreateAsync(transport, McpTestOptions.Client(), null, Ct);
        }
        catch
        {
            await transport.DisposeAsync();
            throw;
        }
    }
}
