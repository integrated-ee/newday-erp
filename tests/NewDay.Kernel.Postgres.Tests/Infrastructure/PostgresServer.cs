using NewDay.Kernel.Testing;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// A fixture on the test process's shared PostgreSQL 17 container (Testcontainers, needs Docker). Every test creates
/// its own database with <see cref="PostgresFixture.CreateDatabaseAsync"/>, so tests never share data; the fixture drops
/// them when it is disposed.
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

/// <summary>
/// The PostgreSQL test classes, run one at a time. Each class gets a <see cref="PostgresServer"/> of its own (a class
/// fixture declared on the collection) on the process's shared server, so the databases a class created are dropped
/// when the class ends (#782). One fixture for the whole collection kept every database until the last class: about
/// 1,200 of them, whose statistics filled the container's shared memory (#780).
/// </summary>
[CollectionDefinition(Name)]
public sealed class PostgresCollectionDefinition : IClassFixture<PostgresServer>
{
    /// <summary>The collection name to put on PostgreSQL test classes.</summary>
    public const string Name = "PostgreSQL";
}
