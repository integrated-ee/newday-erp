using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Architecture.Tests;
using NewDay.Host;
using NewDay.Host.Identity;
using NewDay.Kernel;
using NewDay.Modules.Finance;
using NewDay.Server;

namespace NewDay.DemoData.Tests;

/// <summary>
/// DD27 and the code-only clock of <c>ServerApp.Build</c> (docs/specs/demo-data.md 2.3): <c>Program</c> builds the
/// server with <see cref="TimeProvider.System"/>, no configuration key changes it, and a clock passed in code is the
/// one the kernel commits with.
/// </summary>
public sealed class ServerClockTests(DemoPostgres postgres) : IClassFixture<DemoPostgres>
{
    // Building does not connect, so any connection string will do for the build-only tests.
    private const string NoDatabase = "--ConnectionStrings:newday=Host=127.0.0.1;Port=1;Database=none;Username=x;Password=y";

    [Fact]
    public async Task DD27_the_server_built_as_Program_builds_it_uses_the_system_clock()
    {
        // [SCENARIO] DD27.
        await using var app = ServerApp.Build(["--environment=Testing", NoDatabase, "--ExchangeRates:UseFixed=true"]);
        Assert.Same(TimeProvider.System, app.Services.GetRequiredService<TimeProvider>());
    }

    [Theory]
    [InlineData("--TimeProvider=Fixed")]
    [InlineData("--Clock=2020-01-01T00:00:00Z")]
    [InlineData("--Demo:Clock=2020-01-01")]
    [InlineData("--Kernel:TimeProvider=demo")]
    public async Task DD27_no_configuration_key_changes_the_clock(string setting)
    {
        await using var app = ServerApp.Build(["--environment=Testing", NoDatabase, "--ExchangeRates:UseFixed=true", setting]);
        Assert.Same(TimeProvider.System, app.Services.GetRequiredService<TimeProvider>());
    }

    [Fact]
    public void DD27_Program_only_calls_ServerApp_RunAsync_which_takes_no_clock()
    {
        // docs/specs/e-invoice-channel-seams.md decision 36: Program.cs only calls RunAsync, which has no clock to pass.
        var program = File.ReadAllText(Path.Combine(Repo.Root, "src", "NewDay.Server", "Program.cs"));
        Assert.Contains("ServerApp.RunAsync(args)", program, StringComparison.Ordinal);
        Assert.DoesNotContain("ServerApp.Build(", program, StringComparison.Ordinal);
        Assert.DoesNotContain("TimeProvider", program, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_clock_passed_in_code_is_the_one_the_kernel_commits_with()
    {
        var at = new DateTimeOffset(2025, 3, 14, 9, 0, 0, TimeSpan.Zero);
        var clock = new FixedClock(at);
        var database = await postgres.CreateDatabaseAsync();
        await using var app = ServerApp.Build(
            ["--environment=Testing", "--urls=http://127.0.0.1:0", $"--ConnectionStrings:{NewDayHost.DatabaseName}={database}", "--ExchangeRates:UseFixed=true"],
            clock);
        Assert.Same(clock, app.Services.GetRequiredService<TimeProvider>());
        await app.StartAsync(Demo.Ct);
        try
        {
            var kernel = app.Services.GetRequiredService<IKernel>();
            var company = Guid.NewGuid();
            var command = new CreateCompany(Guid.NewGuid(), company, "Kella Test OÜ", "19900010", "EUR", "EE", new DateOnly(2025, 1, 1));
            var context = new CommandContext(new TenantId(DevTenant.TenantId), new CompanyId(company), new Actor("test-setup", ActorKind.System), Provenance: new Provenance("Clock test"));
            var result = await kernel.ExecuteAsync(context, command, Demo.Ct);
            Assert.True(result.Committed, Demo.Canonical(result.Errors));

            var audit = Assert.Single(await Assert.IsAssignableFrom<IKernelHistory>(kernel).FindAuditAsync(new TenantId(DevTenant.TenantId), [command.CommandId], Demo.Ct));
            Assert.Equal(at, audit.CommittedAt);
        }
        finally
        {
            await app.StopAsync(CancellationToken.None);
        }
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
