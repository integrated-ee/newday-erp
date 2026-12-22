using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NewDay.Host;
using static NewDay.Modules.Inventory.Tests.B.CostingTestData;

namespace NewDay.Modules.Inventory.Tests.B;

/// <summary>
/// docs/specs/costing.md, "Pending items are tried again", point 2: which values the waits between the costing service's passes may
/// have. The service finds no kernel here and ends at once, so nothing but the setting can keep the host from starting.
/// </summary>
public sealed class PassIntervalTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>60 is 60 days and 2 two days: a number alone counts days.</summary>
    public static TheoryData<string, string> Refused => ForBothPasses("60", "2", "1.00:00:00.0000001", "00:00:00.0999999", "00:00:00.0000001", "-00:15:00", "soon");

    public static TheoryData<string, string> Allowed => ForBothPasses("0", "00:00:00", "00:00:00.100", "00:15:00", "1", "1.00:00:00");

    [Theory]
    [MemberData(nameof(Refused))]
    public async Task The_server_does_not_start_with_a_wait_out_of_bounds_and_says_which_setting_it_is(string key, string value)
    {
        using var host = HostWith(key, value);

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => host.StartAsync(Ct));

        Assert.Contains(key, refused.Message, StringComparison.Ordinal);
        Assert.Contains($"'{value}'", refused.Message, StringComparison.Ordinal);
    }

    [Theory]
    [MemberData(nameof(Allowed))]
    public async Task The_server_starts_with_no_pass_and_with_a_wait_from_100_ms_to_a_day(string key, string value)
    {
        using var host = HostWith(key, value);

        await host.StartAsync(Ct);

        // It ends by itself, without an error. Stopped sooner, it might not even have begun.
        var costing = Assert.IsType<BackgroundService>(Assert.Single(host.Services.GetServices<IHostedService>()), exactMatch: false);
        await costing.ExecuteTask!.WaitAsync(Ct);
        await host.StopAsync(Ct);
    }

    private static TheoryData<string, string> ForBothPasses(params string[] values)
    {
        var data = new TheoryData<string, string>();
        foreach (var value in values)
        {
            data.Add(InventoryServer.CyclePassIntervalKey, value);
            data.Add(InventoryServer.PendingPassIntervalKey, value);
        }

        return data;
    }

    private static IHost HostWith(string key, string value)
    {
        var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = "Testing", DisableDefaults = true });
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?> { [key] = value });
        new InventoryModule().AddServices(builder.Services, new HostedModuleContext(builder.Configuration, builder.Environment, CostingModules(), HasDatabase: true));
        return builder.Build();
    }
}
