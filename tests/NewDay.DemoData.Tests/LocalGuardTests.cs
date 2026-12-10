using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Host.Identity;

namespace NewDay.DemoData.Tests;

/// <summary>
/// The production guard of the <c>local</c> target (docs/specs/demo-data.md 1.3, 9.1): DD1, DD2, DD6 (local), DD18
/// (local) and DD78. Every refusal comes before the first plan: no send, and no row added to the database.
/// </summary>
public sealed class LocalGuardTests(DemoPostgres postgres) : IClassFixture<DemoPostgres>
{
    [Theory]
    [InlineData("Host=db.example.com;Port=5432;Database=newday;Username=postgres;Password=x")]
    [InlineData("Host=localhost,db.example.com;Port=5432;Database=newday;Username=postgres;Password=x")]
    [InlineData("Host=10.0.0.5;Database=newday;Username=postgres;Password=x")]
    [InlineData("Server=db.example.com;Database=newday;User ID=postgres;Password=x")]
    public async Task DD1_a_connection_string_with_any_host_that_is_not_loopback_is_refused_without_connecting(string connectionString)
    {
        // [SCENARIO] DD1. db.example.com is reserved (RFC 2606): a connection would fail with a network error, not this.
        await using var target = new LocalTarget(connectionString);
        var watch = Stopwatch.StartNew();

        var run = await TargetRun.RunAsync(Demo.SmallRun() with { Target = DemoTargetKind.Local, ConnectionString = connectionString }, target, Demo.Settings());

        var error = run.AssertRefusedBeforeAnyPlan("demo.target-not-local");
        Assert.Equal("--connection-string", error.Field);
        Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), $"The refusal took {watch.Elapsed.TotalSeconds:0.0} s: it looks like a connection was tried first.");
    }

    [Theory]
    [InlineData("Host=localhost;Port=1;Database=none;Username=x;Password=y;Timeout=2")]
    [InlineData("Host=127.0.0.1,localhost;Port=1;Database=none;Username=x;Password=y;Timeout=2")]
    [InlineData("Host=::1;Port=1;Database=none;Username=x;Password=y;Timeout=2")]
    [InlineData("Host=/var/run/postgresql;Port=1;Database=none;Username=x;Password=y;Timeout=2")]
    public async Task Loopback_hosts_and_a_unix_socket_pass_the_host_check(string connectionString)
    {
        // The other half of DD1: these name this machine, so the refusal (if any) is not target-not-local.
        await using var target = new LocalTarget(connectionString);

        var run = await TargetRun.RunAsync(Demo.SmallRun() with { Target = DemoTargetKind.Local, ConnectionString = connectionString }, target, Demo.Settings());

        Assert.NotEqual("demo.target-not-local", run.Report.Error?.Code);
        Assert.Empty(run.Sends);
    }

    [Fact]
    public async Task DD1_the_command_line_exits_non_zero_for_a_remote_database()
    {
        var code = await DemoCommandLine.MainAsync(["generate", "--target", "local", "--connection-string", "Host=db.example.com;Database=newday;Username=x;Password=y", "--scale", "small", "--months", "3"]);
        Assert.NotEqual(0, code);
    }

    [Fact]
    public async Task DD2_a_database_whose_identity_store_holds_another_tenant_is_refused()
    {
        // [SCENARIO] DD2, first case: tenants dev and acme.
        var db = await DevDatabase.CreateAsync(postgres, services => DevDatabase.AddTenantAsync(services, "acme"));
        var events = await db.EventCountAsync();
        await using var target = db.Target();

        var run = await TargetRun.RunAsync(db.SmallRun(), target, Demo.Settings());

        var error = run.AssertRefusedBeforeAnyPlan("demo.production-refused");
        Assert.Equal("dev-tenant-only", error.Rule);
        Assert.Equal("acme, dev", error.Args?["tenants"]);
        Assert.Equal(events, await db.EventCountAsync());
    }

    [Theory]
    [InlineData("DOTNET_ENVIRONMENT", "Production")]
    [InlineData("ASPNETCORE_ENVIRONMENT", "production")]
    [InlineData("DOTNET_ENVIRONMENT", "PRODUCTION")]
    public async Task DD2_a_caller_in_the_Production_environment_is_refused(string variable, string value)
    {
        // [SCENARIO] DD2, second case: the caller's environment, case-insensitive. A clean dev database, so only the
        // environment can be the reason.
        var db = await DevDatabase.CreateAsync(postgres);
        var events = await db.EventCountAsync();
        await using var target = db.Target();

        var run = await TargetRun.RunAsync(db.SmallRun(), target, Demo.Settings(environment: new Dictionary<string, string> { [variable] = value }));

        var error = run.AssertRefusedBeforeAnyPlan("demo.production-refused");
        Assert.Equal("environment", error.Rule);
        Assert.Equal(events, await db.EventCountAsync());
    }

    [Fact]
    public async Task DD6_a_tenant_with_a_company_outside_the_fake_range_is_refused_naming_it()
    {
        // [SCENARIO] DD6 on local: a company with registration number 10000000 besides Demo OÜ.
        var real = Guid.NewGuid();
        var db = await DevDatabase.CreateAsync(postgres, services => DevDatabase.AddCompanyAsync(services, real, "Päris Firma AS", "10000000"));
        var events = await db.EventCountAsync();
        await using var target = db.Target();

        var run = await TargetRun.RunAsync(db.SmallRun(), target, Demo.Settings());

        var error = run.AssertRefusedBeforeAnyPlan("demo.real-company-present");
        var named = error.Args?["company"] ?? "";
        Assert.True(named.Contains(real.ToString("D"), StringComparison.OrdinalIgnoreCase) || named.Contains("Päris Firma AS", StringComparison.Ordinal), $"The error names '{named}', not the real company.");
        Assert.DoesNotContain(DevTenant.DemoCompanyId.ToString("D"), named, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(events, await db.EventCountAsync());
    }

    [Fact]
    public async Task DD6_a_company_in_the_fake_range_is_not_a_real_company()
    {
        // 5.2: 199 + 4 digits + a wrong check digit is the fake range. 1990001 has check digit 9 (weights 1–7:
        // 1 + 18 + 27 + 0 + 0 + 0 + 7 = 53, 53 mod 11 = 9), so 19900010 is fake; the run passes the guard (cancelled after its first plan).
        var db = await DevDatabase.CreateAsync(postgres, services => DevDatabase.AddCompanyAsync(services, Guid.NewGuid(), "Vana Demo OÜ", "19900010"));
        await using var target = db.Target();

        var run = await TargetRun.RunAsync(db.SmallRun(), target, Demo.Settings(), TodayTests.CancelAfterFirstPlan(out var cancel), cancel.Token);

        Assert.NotEqual("demo.real-company-present", run.Report.Error?.Code);
        Assert.NotEmpty(run.Committed);
    }

    [Fact]
    public async Task DD7_on_local_an_agent_whose_ceiling_lacks_bank_statement_import_is_refused_before_the_first_plan()
    {
        // [SCENARIO] DD7, local half of the first case: the seeded permission sets changed to match the api case (the
        // demo agent's ceiling without bank-statement.import). Same error, same point: before the first plan.
        var db = await DevDatabase.CreateAsync(postgres, async services =>
        {
            await using var scope = services.CreateAsyncScope();
            var identity = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
            var agent = await identity.AgentPrincipals.SingleAsync(a => a.Id == DevTenant.DemoDataAgentId, Demo.Ct);
            Assert.True(agent.Commands.Remove("bank-statement.import"), "The demo agent's ceiling has no bank-statement.import to remove.");
            agent.Commands = [.. agent.Commands];
            await identity.SaveChangesAsync(Demo.Ct);
        });
        var events = await db.EventCountAsync();
        await using var target = db.Target();

        var run = await TargetRun.RunAsync(db.SmallRun(), target, Demo.Settings());

        var error = run.AssertRefusedBeforeAnyPlan("demo.not-permitted");
        Assert.Contains("bank-statement.import", error.Args?["commands"] ?? "", StringComparison.Ordinal);
        Assert.Equal(events, await db.EventCountAsync());
    }

    [Fact]
    public async Task DD18_on_local_a_Today_after_the_system_date_is_refused_and_nothing_is_sent()
    {
        var db = await DevDatabase.CreateAsync(postgres);
        var events = await db.EventCountAsync();
        await using var target = db.Target();

        var run = await TargetRun.RunAsync(db.SmallRun(), target, Demo.Settings(systemDate: Demo.Today.AddDays(-1)));

        var error = run.AssertRefusedBeforeAnyPlan("demo.today-in-future");
        Assert.Equal("--today", error.Field);
        Assert.Equal(events, await db.EventCountAsync());
    }

    [Fact]
    public async Task DD78_a_running_server_on_the_database_is_detected_by_its_leases_and_refused()
    {
        // [SCENARIO] DD78: the server is running (its subscribers hold their leases).
        var db = await DevDatabase.CreateAsync(postgres);
        var server = await db.StartServerAsync();
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(3), Demo.Ct);
            var events = await db.EventCountAsync();
            await using var target = db.Target();

            var run = await TargetRun.RunAsync(db.SmallRun(), target, Demo.Settings());

            var error = run.AssertRefusedBeforeAnyPlan("demo.server-running");
            Assert.False(string.IsNullOrWhiteSpace(error.Args?["leases"]), "The error does not name the leases.");
            Assert.Contains("e-invoicing.send", error.Args!["leases"], StringComparison.Ordinal);
            Assert.Equal(events, await db.EventCountAsync());
        }
        finally
        {
            await server.StopAsync(CancellationToken.None);
            await server.DisposeAsync();
        }

        // Stopped, the same database passes the check (the leases were the reason).
        await using var again = db.Target();
        var after = await TargetRun.RunAsync(db.SmallRun(), again, Demo.Settings(), TodayTests.CancelAfterFirstPlan(out var cancel), cancel.Token);
        Assert.NotEqual("demo.server-running", after.Report.Error?.Code);
        Assert.NotEmpty(after.Committed);
    }
}
