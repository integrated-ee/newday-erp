using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Testing;

namespace NewDay.Host.Tests;

/// <summary>
/// Issue #54 / Slice 1 R1: `aspire run` starts the web app next to the server. Builds the Aspire
/// model only, so it needs neither Node nor Docker.
/// </summary>
public sealed class WebAppTopologyTests
{
    [Fact]
    public async Task The_local_topology_runs_the_web_app_from_the_web_folder_and_waits_for_the_server()
    {
        var builder = await DistributedApplicationTestingBuilder.CreateAsync<Projects.NewDay_AppHost>(TestContext.Current.CancellationToken);
        await using var app = await builder.BuildAsync(TestContext.Current.CancellationToken);
        var resources = builder.Resources.ToDictionary(r => r.Name, StringComparer.Ordinal);

        var web = Assert.IsAssignableFrom<ExecutableResource>(resources["web"]);
        Assert.Equal("web", Path.GetFileName(Path.TrimEndingDirectorySeparator(web.WorkingDirectory)));
        Assert.Contains(web.Annotations.OfType<WaitAnnotation>(), w => w.Resource.Name == "server");
    }
}
