using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using NewDay.Host;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests.M2;

/// <summary>
/// MF373 (docs/specs/manufacturing.md, A1, "The host"; #951): which values the wait between the period-end passes may have. The
/// service finds no kernel here and ends at once, so nothing but the setting can keep the host from starting.
/// </summary>
public sealed class PeriodEndPassIntervalTests
{
    [Theory]
    [InlineData("60")]
    [InlineData("1.00:00:00.0000001")]
    [InlineData("00:00:00.0999999")]
    [InlineData("-00:15:00")]
    [InlineData("soon")]
    public async Task MF373_the_server_does_not_start_with_a_wait_out_of_bounds_and_says_which_setting_it_is(string value)
    {
        using var host = HostWith(value);

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => host.StartAsync(Ct));

        Assert.Contains("ProductionCosting:PeriodEndPassInterval", refused.Message, StringComparison.Ordinal);
        Assert.Contains($"'{value}'", refused.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("00:00:00.100")]
    [InlineData("1.00:00:00")]
    [InlineData(null)]
    public async Task MF373_the_server_starts_with_no_pass_with_a_wait_from_100_ms_to_a_day_and_without_the_setting(string? value)
    {
        using var host = HostWith(value);

        await host.StartAsync(Ct);

        // It ends by itself, without an error. Stopped sooner, it might not even have begun.
        var costing = Assert.IsType<BackgroundService>(Assert.Single(host.Services.GetServices<IHostedService>()), exactMatch: false);
        await costing.ExecuteTask!.WaitAsync(Ct);
        await host.StopAsync(Ct);
    }

    private static IHost HostWith(string? value)
    {
        var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { EnvironmentName = "Testing", DisableDefaults = true });
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?> { [ManufacturingServer.PeriodEndPassIntervalKey] = value });
        new ManufacturingModule().AddServices(builder.Services, new HostedModuleContext(builder.Configuration, builder.Environment, TestModules(), HasDatabase: true));
        return builder.Build();
    }
}
