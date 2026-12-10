using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Testing;

namespace NewDay.Host.Tests;

/// <summary>
/// Issue #157: the local topology is PostgreSQL 17, Gotenberg and the server, with no Azure
/// resource. Builds the Aspire model without starting containers, so it needs no Docker.
/// </summary>
public sealed class AppHostTests
{
    [Fact]
    public async Task The_local_topology_has_postgres_17_gotenberg_and_the_server_and_nothing_from_Azure()
    {
        var builder = await DistributedApplicationTestingBuilder.CreateAsync<Projects.NewDay_AppHost>(TestContext.Current.CancellationToken);
        await using var app = await builder.BuildAsync(TestContext.Current.CancellationToken);
        var resources = builder.Resources.ToDictionary(r => r.Name, StringComparer.Ordinal);

        var postgres = Assert.IsType<PostgresServerResource>(resources["postgres"]);
        Assert.Equal("17", postgres.Annotations.OfType<ContainerImageAnnotation>().Single().Tag);
        Assert.IsType<PostgresDatabaseResource>(resources["newday"]);
        Assert.Equal("gotenberg/gotenberg", resources["gotenberg"].Annotations.OfType<ContainerImageAnnotation>().Single().Image);
        Assert.IsType<ProjectResource>(resources["server"]);
        Assert.DoesNotContain(builder.Resources, r => r.GetType().FullName!.Contains("Azure", StringComparison.OrdinalIgnoreCase));
    }
}
