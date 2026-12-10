using System.Diagnostics;
using System.Net;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Modules.Finance;

namespace NewDay.Host.Tests;

/// <summary>
/// #502: a host that stops must not dispose the ASP.NET Core activity source. A disposed source can still be on the
/// runtime's list of active sources while another host's tracer provider registers its listener, and
/// <see cref="ActivitySource.AddActivityListener"/> then throws a NullReferenceException (parallel test hosts).
/// </summary>
public sealed class HostActivitySourceTests
{
    [Fact]
    public async Task Hosts_share_one_ASP_NET_Core_activity_source_that_outlives_each_host()
    {
        ActivitySource first;
        await using (var app = await HostStartsWithoutAzureTests.StartAsync([new FinanceModule()]))
        {
            first = app.Services.GetRequiredService<ActivitySource>();
        }

        await using var second = await HostStartsWithoutAzureTests.StartAsync([new FinanceModule()]);
        Assert.Same(first, second.Services.GetRequiredService<ActivitySource>());
        Assert.Equal("Microsoft.AspNetCore", first.Name);

        // A disposed source has left the active sources, so a new listener would never reach it; the shared one is still
        // the source the second host's requests start their activities from.
        var seen = new System.Collections.Concurrent.ConcurrentQueue<string>();
        using var listener = new ActivityListener
        {
            ShouldListenTo = source => ReferenceEquals(source, first),
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            ActivityStarted = activity => seen.Enqueue(activity.OperationName),
        };
        ActivitySource.AddActivityListener(listener);
        Assert.True(first.HasListeners(), "The first host's activity source was disposed when the host stopped.");

        using var client = second.GetTestClient();
        var health = await client.GetAsync("/health", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);
        Assert.Contains("Microsoft.AspNetCore.Hosting.HttpRequestIn", seen);
    }
}
