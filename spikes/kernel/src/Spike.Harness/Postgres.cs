using Npgsql;
using Testcontainers.PostgreSql;

namespace Spike.Harness;

/// <summary>
/// A PostgreSQL server for spike runs: an existing one (connection string) or a throwaway
/// PostgreSQL 17 container. Every run gets its own fresh database on that server.
/// </summary>
public sealed class PostgresServer : IAsyncDisposable
{
    private readonly PostgreSqlContainer? _container;
    private readonly string _adminConnectionString;

    private PostgresServer(string adminConnectionString, PostgreSqlContainer? container)
    {
        _adminConnectionString = adminConnectionString;
        _container = container;
    }

    public static async Task<PostgresServer> StartAsync(string? connectionString, CancellationToken ct = default)
    {
        if (!string.IsNullOrWhiteSpace(connectionString))
            return new PostgresServer(connectionString, null);

        var container = new PostgreSqlBuilder("postgres:17")
            .WithCommand("-c", "max_connections=300", "-c", "shared_buffers=512MB")
            .Build();
        await container.StartAsync(ct).ConfigureAwait(false);
        return new PostgresServer(container.GetConnectionString(), container);
    }

    /// <summary>Creates an empty database and returns a pooled connection string for it.</summary>
    public async Task<string> CreateDatabaseAsync(string prefix, CancellationToken ct = default)
    {
        // Identifiers stop at 63 bytes: shorten the prefix, never the unique suffix (a long path and
        // workload name used to cut the GUID off, so a second run of it collided with the first).
        ArgumentNullException.ThrowIfNull(prefix);
        var name = $"{prefix[..Math.Min(prefix.Length, 30)]}_{Guid.NewGuid():N}".ToLowerInvariant();
        await using (var conn = new NpgsqlConnection(_adminConnectionString))
        {
            await conn.OpenAsync(ct).ConfigureAwait(false);
            await using var cmd = new NpgsqlCommand($"CREATE DATABASE \"{name}\"", conn);
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        return new NpgsqlConnectionStringBuilder(_adminConnectionString)
        {
            Database = name,
            MaxPoolSize = 100,
            NoResetOnClose = true,
        }.ConnectionString;
    }

    public async ValueTask DisposeAsync()
    {
        NpgsqlConnection.ClearAllPools();
        if (_container is not null) await _container.DisposeAsync().ConfigureAwait(false);
    }
}
