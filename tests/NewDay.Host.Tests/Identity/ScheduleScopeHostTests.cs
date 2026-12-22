using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using NewDay.Contracts;
using NewDay.Host.Identity;
using NewDay.Host.Scheduling;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Localization.EE;
using NewDay.Localization.EU;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;

namespace NewDay.Host.Tests.Identity;

/// <summary>
/// Spec currencies X7 and X27 (decision 14: scopes travel with a schedule), X23 end to end and X26 (decision 23: the
/// worker survives exceptions), on the real host with identity and the PostgreSQL kernel. Needs Docker.
/// </summary>
public sealed class ScheduleScopeHostTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const string ScheduleCode = "usd-rate";

    private static readonly TenantId Tenant = new(DevTenant.TenantId);

    private static readonly CompanyId Demo = new(DevTenant.DemoCompanyId);

    private static readonly Actor Admin = new(DevTenant.AdminPersonId.ToString("D"), ActorKind.Person);

    private static readonly CommandContext Seed = new(Tenant, Demo, new Actor("seed", ActorKind.System));

    private static readonly DateOnly RateDate = new(2026, 11, 1);

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static IModule[] Modules => [new FinanceModule(), new SalesModule(), new SchedulerModule(), new EuLocalizationModule(), new EstonianLocalizationModule()];

    private static JsonElement Json(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    /// <summary>A per-minute schedule of admin@dev that sets the USD rate of 1 Nov to 0.95, saved in-process with these stored scopes.</summary>
    private static CreateSchedule UsdRateSchedule() => new(
        Guid.NewGuid(),
        ScheduleCode,
        "USD rate",
        [new ScheduledStep("currency.set-exchange-rate", Json("""{"currency":"USD","validFrom":"2026-11-01","rate":0.95}"""))],
        new Recurrence("* * * * *", "UTC"));

    // --- X7 the gateway refuses a step outside the token's scopes ---------------------------------------------------------

    [Fact]
    public async Task X7_an_mcp_client_granted_only_setup_admin_cannot_schedule_customer_create()
    {
        // [SCENARIO] X7, decision 14: admin@dev's roles allow customer.create, but this token was granted setup.admin
        // only. Scheduling customer.create would let the token do later what it may not do now: refused at save.
        var (host, kernel) = await StartSeededAsync();
        await using (host)
        {
            var token = await host.SignInMcpAsync(DevTenant.Admin, "openid " + NewDayScopes.SetupAdmin);
            Assert.Contains(NewDayScopes.SetupAdmin, token.Scopes);
            Assert.DoesNotContain(NewDayScopes.CustomerWrite, token.Scopes);
            await using var mcp = await ConnectMcpAsync(host, token.RequireAccessToken());

            var result = await CallAsync(mcp, "schedule_create", CustomerSchedule());

            Assert.True(result.IsError == true, $"schedule_create must be refused; got {Text(result)}");
            var error = Assert.Single(Errors(result), e => e.Code == ScheduleErrorCodes.ScopeNotGranted);
            Assert.Equal("steps[0].command", error.Field);
            Assert.Contains(NewDayScopes.CustomerWrite, error.Rule ?? string.Empty, StringComparison.Ordinal);
            Assert.Null((await kernel.GetStateAsync(Tenant, Schedules.Record(Demo, "new-customers"), Ct))?.State);
        }
    }

    [Fact]
    public async Task X7_granted_both_scopes_the_same_call_saves_the_schedule_with_the_scopes_stored()
    {
        var (host, kernel) = await StartSeededAsync();
        await using (host)
        {
            var token = await host.SignInMcpAsync(DevTenant.Admin, $"openid {NewDayScopes.SetupAdmin} {NewDayScopes.CustomerWrite}");
            Assert.Contains(NewDayScopes.CustomerWrite, token.Scopes);
            await using var mcp = await ConnectMcpAsync(host, token.RequireAccessToken());

            var result = await CallAsync(mcp, "schedule_create", CustomerSchedule());

            Assert.False(result.IsError == true, $"schedule_create must save; got {Text(result)}");
            var state = Assert.IsType<ScheduleState>((await kernel.GetStateAsync(Tenant, Schedules.Record(Demo, "new-customers"), Ct))?.State);
            Assert.NotNull(state.Scopes);
            Assert.Contains(NewDayScopes.SetupAdmin, state.Scopes);
            Assert.Contains(NewDayScopes.CustomerWrite, state.Scopes);
            Assert.DoesNotContain(NewDayScopes.SalesPost, state.Scopes);
            Assert.Equal(state.Scopes.Order(StringComparer.Ordinal).ToArray(), state.Scopes.ToArray());
            Assert.Equal(new Actor(DevTenant.AdminPersonId.ToString("D"), ActorKind.Person), state.RunAsOnBehalfOf);
        }
    }

    // --- X27 every run checks the stored scopes ----------------------------------------------------------------------------

    [Fact]
    public async Task X27_a_run_whose_step_needs_a_scope_the_schedule_does_not_store_is_refused_and_does_nothing()
    {
        // [SCENARIO] X27: the schedule (saved in-process, e.g. by a pack inside the kernel) stores customer.write only; its
        // step needs setup.admin. Identity would allow admin@dev, the stored scopes do not: the run is Refused.
        var clock = new JumpClock();
        var (host, kernel) = await StartSeededAsync(clock, tickSeconds: 3600);
        await using (host)
        {
            await GivenAsync(kernel, new CommandContext(Tenant, Demo, Admin, Scopes: [NewDayScopes.CustomerWrite]), UsdRateSchedule());
            clock.Jump(TimeSpan.FromMinutes(3));

            await Worker(host).TickAsync(Ct);

            var run = Assert.Single(await RunsAsync(kernel), r => r.Outcome != ScheduleRunOutcome.Missed);
            Assert.Equal(ScheduleRunOutcome.Refused, run.Outcome);
            var error = Assert.Single(run.Errors, e => e.Code == ScheduleErrorCodes.ScopeNotGranted);
            Assert.Equal("steps[0].command", error.Field);
            Assert.DoesNotContain((await UsdAsync(kernel)).Rates, r => r.ValidFrom == RateDate);
        }
    }

    [Fact]
    public async Task X27_a_run_within_the_stored_scopes_runs_through_identity_as_the_saver()
    {
        var clock = new JumpClock();
        var (host, kernel) = await StartSeededAsync(clock, tickSeconds: 3600);
        await using (host)
        {
            await GivenAsync(kernel, new CommandContext(Tenant, Demo, Admin, Scopes: [NewDayScopes.SetupAdmin]), UsdRateSchedule());
            clock.Jump(TimeSpan.FromMinutes(3));

            await Worker(host).TickAsync(Ct);

            var run = Assert.Single(await RunsAsync(kernel), r => r.Outcome != ScheduleRunOutcome.Missed);
            Assert.True(run.Outcome == ScheduleRunOutcome.Succeeded, "Refused: " + string.Join("; ", run.Errors.Select(e => e.Code)));
            Assert.Contains((await UsdAsync(kernel)).Rates, r => r.ValidFrom == RateDate && r.Rate == 0.95m);
        }
    }

    // --- X23 the hosted worker ticks on its own -------------------------------------------------------------------------------

    [Fact]
    public async Task X23_the_hosted_worker_runs_a_due_schedule_end_to_end_on_its_own_tick()
    {
        // [SCENARIO] X23 extended (decision 23): nobody calls the runner; the hosted ScheduleWorker, ticking every second,
        // finds the due occurrence, authorizes admin@dev against identity, sets the rate and records the run.
        var clock = new JumpClock();
        var (host, kernel) = await StartSeededAsync(clock, tickSeconds: 1);
        await using (host)
        {
            await GivenAsync(kernel, new CommandContext(Tenant, Demo, Admin, Scopes: [NewDayScopes.SetupAdmin]), UsdRateSchedule());
            clock.Jump(TimeSpan.FromMinutes(3));

            var runs = await WaitForAsync(() => RunsAsync(kernel), r => r.Any(x => x.Outcome == ScheduleRunOutcome.Succeeded), TimeSpan.FromSeconds(30));

            Assert.Contains(runs, r => r.Outcome == ScheduleRunOutcome.Succeeded);
            Assert.DoesNotContain(runs, r => r.Outcome == ScheduleRunOutcome.Refused);
            Assert.Contains((await UsdAsync(kernel)).Rates, r => r.ValidFrom == RateDate && r.Rate == 0.95m);
        }
    }

    // --- X26 the worker survives exceptions -----------------------------------------------------------------------------------

    [Fact]
    public async Task X26_a_tick_that_throws_is_logged_and_the_worker_keeps_ticking_without_stopping_the_host()
    {
        // [SCENARIO] X26, decision 23: the principal check throws on every tick. A BackgroundService that lets an exception
        // out stops the host; the worker must keep ticking, leave the occurrence due (no Refused or Succeeded record) and
        // leave the host up.
        var clock = new JumpClock();
        var principals = new ThrowingPrincipals();
        var (host, kernel) = await StartSeededAsync(clock, tickSeconds: 1, services => services.AddSingleton<ISchedulePrincipals>(principals));
        await using (host)
        {
            await GivenAsync(kernel, new CommandContext(Tenant, Demo, Admin, Scopes: [NewDayScopes.SetupAdmin]), UsdRateSchedule());
            clock.Jump(TimeSpan.FromMinutes(3));

            await WaitForAsync(() => Task.FromResult(principals.Calls), calls => calls >= 3, TimeSpan.FromSeconds(30));

            Assert.False(host.App.Services.GetRequiredService<IHostApplicationLifetime>().ApplicationStopping.IsCancellationRequested, "A failing tick must not stop the host.");
            var worker = Worker(host);
            Assert.NotNull(worker.ExecuteTask);
            Assert.False(worker.ExecuteTask.IsCompleted, "The worker must still be running after failing ticks.");
            // Skipped earlier minutes may be recorded Missed; the occurrence whose check threw is neither run nor refused.
            Assert.All(await RunsAsync(kernel), r => Assert.Equal(ScheduleRunOutcome.Missed, r.Outcome));
            Assert.DoesNotContain((await UsdAsync(kernel)).Rates, r => r.ValidFrom == RateDate);
        }
    }

    // --- support -------------------------------------------------------------------------------------------------------------

    private static JsonObject CustomerSchedule() => new()
    {
        ["commandId"] = Guid.NewGuid(),
        ["code"] = "new-customers",
        ["name"] = "New customers",
        ["steps"] = new JsonArray(new JsonObject
        {
            ["command"] = "customer.create",
            ["arguments"] = new JsonObject
            {
                ["customerId"] = Guid.NewGuid(),
                ["name"] = "Acme OÜ",
                ["postingGroup"] = EstonianPostingGroups.Domestic,
                ["vatTreatment"] = "domestic", // required on create (spec vat-from-item decision 5, 30 Nov)
            },
        }),
        ["recurrence"] = new JsonObject { ["cron"] = "0 6 * * 1-5", ["timeZone"] = "Europe/Tallinn" },
    };

    /// <summary>The host on a fresh database with the demo company and its USD currency.</summary>
    private async Task<(IdentityTestHost Host, PostgresKernel Kernel)> StartSeededAsync(JumpClock? clock = null, int? tickSeconds = null, Action<IServiceCollection>? services = null)
    {
        var host = await IdentityTestHost.StartOnDatabaseAsync(
            await postgres.CreateDatabaseAsync(),
            modules: Modules,
            settings: tickSeconds is { } seconds ? [$"{ScheduleWorker.TickSecondsKey}={seconds}"] : null,
            services: s =>
            {
                if (clock is not null)
                {
                    s.AddSingleton<TimeProvider>(clock);
                }

                services?.Invoke(s);
            });
        try
        {
            var kernel = Assert.IsType<PostgresKernel>(host.App.Services.GetRequiredService<IKernel>());
            foreach (var plan in new[] { EstonianDemoCompany.Plan(DevTenant.DemoCompanyId, 2026), EstonianDemoCompany.DemoDataPlan(DevTenant.DemoCompanyId) })
            {
                var result = await kernel.ExecuteAsync(Seed, plan, Ct);
                Assert.True(result.Succeeded, "Test setup: the demo company must be seeded; got " + KernelJson.Canonical(result.Errors));
            }

            return (host, kernel);
        }
        catch
        {
            await host.DisposeAsync();
            throw;
        }
    }

    private static async Task GivenAsync(PostgresKernel kernel, CommandContext context, Command command)
    {
        var result = await kernel.ExecuteAsync(context, CommandPlan.Of(command), Ct);
        Assert.True(result.Succeeded, $"Test setup: {command.GetType().Name} was refused: {KernelJson.Canonical(result.Errors)}");
    }

    private static ScheduleWorker Worker(IdentityTestHost host) =>
        Assert.Single(host.App.Services.GetServices<IHostedService>().OfType<ScheduleWorker>());

    private static async Task<ScheduleRunRecorded[]> RunsAsync(PostgresKernel kernel) =>
        [.. (await kernel.ReadStreamAsync(Tenant, Schedules.Runs(Demo, ScheduleCode), Ct)).Select(e => e.Event).OfType<ScheduleRunRecorded>()];

    private static async Task<CurrencyState> UsdAsync(PostgresKernel kernel) =>
        Assert.IsType<CurrencyState>((await kernel.GetStateAsync(Tenant, FinanceStreams.Currency(Demo, "USD"), Ct))?.State);

    private static async Task<T> WaitForAsync<T>(Func<Task<T>> read, Func<T, bool> done, TimeSpan timeout)
    {
        var until = DateTimeOffset.UtcNow + timeout;
        while (true)
        {
            var value = await read();
            if (done(value) || DateTimeOffset.UtcNow > until)
            {
                return value;
            }

            await Task.Delay(TimeSpan.FromMilliseconds(250), Ct);
        }
    }

    private static async Task<McpClient> ConnectMcpAsync(IdentityTestHost host, string accessToken)
    {
        var http = host.App.GetTestClient();
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        http.DefaultRequestHeaders.Add(IdentityPaths.CompanyHeader, DevTenant.DemoCompanyId.ToString("D"));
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

    private static async Task<CallToolResult> CallAsync(McpClient mcp, string tool, JsonObject arguments)
    {
        // The MCP caller is an agent, and an agent always gives a reason (#368); explain takes none.
        if (tool != "explain" && !arguments.ContainsKey("provenance"))
        {
            arguments = ReadSurface.Because((JsonObject)arguments.DeepClone());
        }

        var args = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (name, value) in arguments)
        {
            args[name] = JsonSerializer.SerializeToElement(value);
        }

        return await mcp.CallToolAsync(tool, args, null, null, Ct);
    }

    private static TypedError[] Errors(CallToolResult result)
    {
        var node = JsonSerializer.SerializeToNode(result.StructuredContent) as JsonObject
            ?? throw new InvalidOperationException($"The tool result has no structured content: {Text(result)}");
        return JsonSerializer.Deserialize<TypedError[]>(node["errors"], ContractJson.Options) ?? [];
    }

    private static string Text(CallToolResult result) =>
        string.Join(Environment.NewLine, result.Content.OfType<TextContentBlock>().Select(b => b.Text));

    /// <summary>The real clock plus an offset the test moves forward, shared by the kernel and the worker.</summary>
    private sealed class JumpClock : TimeProvider
    {
        private long _offsetTicks;

        public void Jump(TimeSpan by) => Interlocked.Add(ref _offsetTicks, by.Ticks);

        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UtcNow.AddTicks(Interlocked.Read(ref _offsetTicks));
    }

    /// <summary>A principal check that always throws (the identity store is down), counting the calls.</summary>
    private sealed class ThrowingPrincipals : ISchedulePrincipals
    {
        private int _calls;

        public int Calls => Volatile.Read(ref _calls);

        public Task<AccessDecision> AuthorizeAsync(TenantId tenant, CompanyId company, Actor runAs, Actor? onBehalfOf, string contractName, CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _calls);
            throw new InvalidOperationException("The identity store did not answer.");
        }
    }
}
