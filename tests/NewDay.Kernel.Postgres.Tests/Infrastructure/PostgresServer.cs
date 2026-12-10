using NewDay.Kernel.Testing;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// The test process's shared PostgreSQL 17 container (Testcontainers, needs Docker). Every test creates
/// its own database with <see cref="PostgresFixture.CreateDatabaseAsync"/>, so tests never share data.
/// </summary>
public sealed class PostgresServer : PostgresFixture, IAsyncLifetime;

/// <summary>
/// A PostgreSQL 17 container of its own, for tests that read the server log (spec personal-data PD8, PD32): the shared
/// server's log holds every other test's statements too (#462).
/// </summary>
public sealed class OwnPostgresServer : PostgresFixture, IAsyncLifetime
{
    protected override bool OwnServer => true;
}

/// <summary>Shares one <see cref="PostgresServer"/> between every PostgreSQL test class.</summary>
[CollectionDefinition(Name)]
public sealed class PostgresCollectionDefinition : ICollectionFixture<PostgresServer>
{
    /// <summary>The collection name to put on PostgreSQL test classes.</summary>
    public const string Name = "PostgreSQL";
}
