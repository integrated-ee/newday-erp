using Npgsql;
using Overlay.Tenancy;
using Testcontainers.PostgreSql;

namespace Overlay.Tests;

/// <summary>One PostgreSQL 17 container for all database tests; every tenant gets its own database (as in the design).</summary>
public sealed class PostgresFixture : IAsyncLifetime
{
    private PostgreSqlContainer _container = null!;
    private readonly List<NpgsqlDataSource> _sources = [];

    public async Task InitializeAsync()
    {
        _container = new PostgreSqlBuilder("postgres:17").Build();
        await _container.StartAsync();
    }

    public async Task DisposeAsync()
    {
        foreach (var s in _sources) await s.DisposeAsync();
        await _container.DisposeAsync();
    }

    /// <summary>Creates a fresh tenant database with the overlay tables.</summary>
    public async Task<TenantStore> NewTenantAsync(string prefix = "t")
    {
        var name = $"{prefix}_{Guid.NewGuid():N}";
        await using (var admin = new NpgsqlConnection(_container.GetConnectionString()))
        {
            await admin.OpenAsync();
            await using var create = new NpgsqlCommand($"create database \"{name}\"", admin);
            await create.ExecuteNonQueryAsync();
        }
        var cs = new NpgsqlConnectionStringBuilder(_container.GetConnectionString()) { Database = name, MaxPoolSize = 50 }.ConnectionString;
        var source = NpgsqlDataSource.Create(cs);
        lock (_sources) _sources.Add(source);
        var store = new TenantStore(name, source);
        await store.MigrateAsync();
        return store;
    }
}

[CollectionDefinition("postgres")]
public sealed class PostgresTests : ICollectionFixture<PostgresFixture>;
