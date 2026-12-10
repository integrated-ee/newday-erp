using NewDay.Kernel.Testing;
using NewDay.Kernel.Tests.Toy;
using Npgsql;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;
using static NewDay.Kernel.Tests.Toy.ToyModule;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// docs/specs/migration-off.md (#643), MO3-MO6: the kernel makes the subscriber (<see cref="PostgresKernel.Subscriber"/>)
/// and it follows the kernel's <see cref="PostgresKernelOptions.MigrateOnFirstUse"/>; a subscriber built on its own
/// states it in its constructor. With migration off and the schema missing or old a poll throws, delivers nothing and
/// creates nothing; once the schema exists the same subscriber delivers. Each test has its own database.
/// </summary>
/// <remarks>
/// PUBLIC_SURFACE assumed (#643): <c>PostgresKernel.Subscriber(string name)</c> returning <see cref="EventSubscriber"/>,
/// and <c>EventSubscriber(NpgsqlDataSource, ModuleCatalog, string, IPersonalDataKeyStore? = null, bool migrateOnFirstUse = true)</c>.
/// </remarks>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class MigrationOffSubscriberTests(PostgresServer server)
{
    private const string MigrateHint = "NewDay.Server migrate";

    private static Guid Id() => Guid.NewGuid();

    private static ModuleCatalog Toy() => ModuleCatalog.Build([new ToyModule()]);

    private static PostgresKernelOptions MigrationOff => new() { MigrateOnFirstUse = false };

    /// <summary>A handler that records what it gets.</summary>
    private static Func<RecordedEvent, CancellationToken, Task> Into(List<RecordedEvent> sink) => (e, _) =>
    {
        lock (sink)
        {
            sink.Add(e);
        }

        return Task.CompletedTask;
    };

    /// <summary>Every table in the database outside the system schemas, as schema.table.</summary>
    private static async Task<List<string>> TablesAsync(string connectionString)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(
            "SELECT schemaname || '.' || tablename FROM pg_tables WHERE schemaname NOT IN ('pg_catalog', 'information_schema') ORDER BY 1",
            connection);
        var tables = new List<string>();
        await using var reader = await command.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct))
        {
            tables.Add(reader.GetString(0));
        }

        return tables;
    }

    private static async Task<object?> ScalarAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        var value = await command.ExecuteScalarAsync(Ct);
        return value is DBNull ? null : value;
    }

    /// <summary>The version one behind this kernel: the migration job has not run since a kernel upgrade.</summary>
    private static int OldVersion => KernelSchema.CurrentVersion - 1;

    private static async Task<int> SchemaVersionAsync(string connectionString) =>
        Convert.ToInt32(await ScalarAsync(connectionString, "SELECT max(version) FROM kernel_schema_version"), System.Globalization.CultureInfo.InvariantCulture);

    // ---- MO3 / MO4: the kernel's subscriber with migration off ----------------------------------------------------

    [Fact]
    public async Task MO3_a_kernel_subscriber_with_migration_off_on_an_empty_database_throws_names_the_migration_and_creates_nothing()
    {
        // [SCENARIO] MO3: the subscriber follows the kernel's setting. Today's subscriber migrates on its first poll
        // whatever the setting, so the app role would own the kernel's tables wherever the job had not run.
        var connectionString = await server.CreateDatabaseAsync();
        await using var dataSource = NpgsqlDataSource.Create(connectionString);
        await using var kernel = new PostgresKernel(dataSource, Toy(), MigrationOff);
        var subscriber = kernel.Subscriber("x");
        Assert.Equal("x", subscriber.Name);
        var seen = new List<RecordedEvent>();

        // Twice: a second poll (the worker's retry) must not migrate either, nor succeed on a cached state.
        foreach (var attempt in new[] { 1, 2 })
        {
            var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => subscriber.PollAsync(Into(seen), 500, Ct));
            Assert.Contains(MigrateHint, refused.Message, StringComparison.Ordinal);
        }

        Assert.Empty(seen);
        Assert.Empty(await TablesAsync(connectionString));
    }

    [Fact]
    public async Task MO4_the_same_kernel_subscriber_delivers_once_the_schema_has_been_migrated_without_a_new_subscriber()
    {
        // [SCENARIO] MO4: waiting is retrying. The failed start check must not be cached for good: after the
        // migration job runs (as the owner) and a command commits, the very same subscriber delivers the event.
        var connectionString = await server.CreateDatabaseAsync();
        await using var dataSource = NpgsqlDataSource.Create(connectionString);
        await using var kernel = new PostgresKernel(dataSource, Toy(), MigrationOff);
        var subscriber = kernel.Subscriber("x");
        var seen = new List<RecordedEvent>();
        await Assert.ThrowsAsync<InvalidOperationException>(() => subscriber.PollAsync(Into(seen), 500, Ct));
        Assert.Empty(await TablesAsync(connectionString));

        await KernelSchema.MigrateAsync(dataSource, Ct);
        var opened = await kernel.ExecuteAsync(Ctx, CommandPlan.Of(new OpenAccount(Id(), "A", "Alice")), Ct);
        Assert.True(opened.Committed, Canon.Json(opened.Errors));

        await subscriber.WaitUntilDeliverableAsync(cancellationToken: Ct); // #208: the commit may still hold the mark briefly.
        Assert.Equal(1, await subscriber.PollAsync(Into(seen), 500, Ct));
        Assert.Equal(Canon.Log(await kernel.ReadLogAsync(Ct)), Canon.Log(seen));
        Assert.Equal(0, await subscriber.PollAsync(Into(seen), 500, Ct));

        // It stored its position under its own name, like any subscriber.
        Assert.NotNull(await ScalarAsync(connectionString, "SELECT name FROM subscriber_position WHERE name = 'x'"));
    }

    [Fact]
    public async Task MO3_on_an_old_schema_a_kernel_subscriber_with_migration_off_throws_upgrades_nothing_and_delivers_once_migrated()
    {
        // [SCENARIO] MO3 and MO4 for "old", not only "missing": a subscriber that skipped the start check would read a
        // schema older than its kernel; one that migrated would upgrade it as the app role. Neither may happen.
        var connectionString = await server.CreateDatabaseAsync();
        await using var dataSource = NpgsqlDataSource.Create(connectionString);
        await KernelSchema.MigrateToAsync(dataSource, OldVersion, Ct);
        await using var kernel = new PostgresKernel(dataSource, Toy(), MigrationOff);
        var subscriber = kernel.Subscriber("x");
        var seen = new List<RecordedEvent>();

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => subscriber.PollAsync(Into(seen), 500, Ct));

        Assert.Contains($"version {OldVersion}", refused.Message, StringComparison.Ordinal);
        Assert.Contains(MigrateHint, refused.Message, StringComparison.Ordinal);
        Assert.Empty(seen);
        Assert.Equal(OldVersion, await SchemaVersionAsync(connectionString));

        await KernelSchema.MigrateAsync(dataSource, Ct);
        var opened = await kernel.ExecuteAsync(Ctx, CommandPlan.Of(new OpenAccount(Id(), "A", "Alice")), Ct);
        Assert.True(opened.Committed, Canon.Json(opened.Errors));
        await subscriber.WaitUntilDeliverableAsync(cancellationToken: Ct);
        Assert.Equal(1, await subscriber.PollAsync(Into(seen), 500, Ct));
        Assert.Equal(Canon.Log(await kernel.ReadLogAsync(Ct)), Canon.Log(seen));
    }

    // ---- MO5: the kernel's subscriber with migration on -----------------------------------------------------------

    [Fact]
    public async Task MO5_a_kernel_subscriber_with_migration_on_creates_the_schema_on_an_empty_database_and_returns_0()
    {
        // [SCENARIO] MO5: no change for a host with migration on; the subscriber migrates on first use as
        // `new EventSubscriber(...)` did before. A subscriber that ignored the kernel's setting the other way (always
        // off) would throw here.
        var connectionString = await server.CreateDatabaseAsync();
        await using var dataSource = NpgsqlDataSource.Create(connectionString);
        await using var kernel = new PostgresKernel(dataSource, Toy(), new PostgresKernelOptions { MigrateOnFirstUse = true });
        var subscriber = kernel.Subscriber("x");
        var seen = new List<RecordedEvent>();

        Assert.Equal(0, await subscriber.PollAsync(Into(seen), 500, Ct));

        Assert.Empty(seen);
        Assert.Equal(KernelSchema.CurrentVersion, await SchemaVersionAsync(connectionString));
        Assert.NotNull(await ScalarAsync(connectionString, "SELECT to_regclass('subscriber_position')::text"));

        // And it goes on delivering what the kernel commits.
        await kernel.GivenAsync(new OpenAccount(Id(), "A", "Alice"), new Deposit(Id(), "A", 5m));
        await subscriber.WaitUntilDeliverableAsync(cancellationToken: Ct);
        Assert.Equal(2, await subscriber.PollAsync(Into(seen), 500, Ct));
        Assert.Equal(Canon.Log(await kernel.ReadLogAsync(Ct)), Canon.Log(seen));
    }

    [Fact]
    public async Task MO5_the_default_kernel_options_migrate_so_a_kernel_subscriber_on_an_empty_database_creates_the_schema()
    {
        // [SCENARIO] MO5 with options left out: "migration on" is the default.
        var connectionString = await server.CreateDatabaseAsync();
        await using var dataSource = NpgsqlDataSource.Create(connectionString);
        await using var kernel = new PostgresKernel(dataSource, Toy());

        Assert.Equal(0, await kernel.Subscriber("x").PollAsync((_, _) => Task.CompletedTask, 500, Ct));

        Assert.NotNull(await ScalarAsync(connectionString, "SELECT to_regclass('kernel_schema_version')::text"));
    }

    [Fact]
    public async Task Decision_1_the_kernel_subscriber_uses_the_kernels_personal_data_keys()
    {
        // [SCENARIO] Decision 1: the subscriber is made for the kernel's database, catalog AND personal-data keys. A
        // subscriber without the kernel's key store could not open the sealed name in the sale event, so what it
        // delivers would differ from the kernel's own log.
        var connectionString = await server.CreateDatabaseAsync();
        var options = new PostgresKernelOptions { Time = new PdClock { Now = PdData.Nov5 }, PersonalDataKeys = new InMemoryPersonalDataKeyStore() };
        await using var kernel = await PostgresKernel.CreateAsync(connectionString, [new PdModule()], options, Ct);
        await kernel.GivenAsync(PdData.RegisterP(), PdData.SaleS1());
        var subscriber = kernel.Subscriber("pd-x");
        var seen = new List<RecordedEvent>();

        await subscriber.WaitUntilDeliverableAsync(cancellationToken: Ct);
        Assert.True(await subscriber.PollAsync(Into(seen), 500, Ct) > 0);

        var sale = Assert.Single(seen.Select(e => e.Event).OfType<PersonSalePosted>());
        Assert.Equal(PdData.PName, sale.PersonName);
        Assert.Equal(Canon.Log(await kernel.ReadLogAsync(Ct)), Canon.Log(seen));
    }

    // ---- MO6: a subscriber built on its own states the setting ----------------------------------------------------

    [Fact]
    public async Task MO6_a_subscriber_constructed_with_migrateOnFirstUse_false_on_an_empty_database_throws_and_creates_nothing()
    {
        // [SCENARIO] MO6: with false it never calls KernelSchema.MigrateAsync.
        var connectionString = await server.CreateDatabaseAsync();
        await using var dataSource = NpgsqlDataSource.Create(connectionString);
        var subscriber = new EventSubscriber(dataSource, Toy(), "x", migrateOnFirstUse: false);
        var seen = new List<RecordedEvent>();

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => subscriber.PollAsync(Into(seen), 500, Ct));

        Assert.Contains(MigrateHint, refused.Message, StringComparison.Ordinal);
        Assert.Empty(seen);
        Assert.Empty(await TablesAsync(connectionString));
    }

    [Fact]
    public async Task MO6_a_subscriber_constructed_with_migrateOnFirstUse_false_on_an_old_schema_throws_upgrades_nothing_then_delivers_after_the_migration()
    {
        // [SCENARIO] MO6 for an old schema: the constructed subscriber checks the version too, upgrades nothing, and
        // the same instance delivers once the migration has run.
        var connectionString = await server.CreateDatabaseAsync();
        await using var dataSource = NpgsqlDataSource.Create(connectionString);
        await KernelSchema.MigrateToAsync(dataSource, OldVersion, Ct);
        var subscriber = new EventSubscriber(dataSource, Toy(), "x", migrateOnFirstUse: false);
        var seen = new List<RecordedEvent>();

        var refused = await Assert.ThrowsAsync<InvalidOperationException>(() => subscriber.PollAsync(Into(seen), 500, Ct));

        Assert.Contains(MigrateHint, refused.Message, StringComparison.Ordinal);
        Assert.Empty(seen);
        Assert.Equal(OldVersion, await SchemaVersionAsync(connectionString));

        await KernelSchema.MigrateAsync(dataSource, Ct);
        await using var kernel = new PostgresKernel(dataSource, Toy(), MigrationOff);
        var opened = await kernel.ExecuteAsync(Ctx, CommandPlan.Of(new OpenAccount(Id(), "A", "Alice")), Ct);
        Assert.True(opened.Committed, Canon.Json(opened.Errors));
        await subscriber.WaitUntilDeliverableAsync(cancellationToken: Ct);
        Assert.Equal(1, await subscriber.PollAsync(Into(seen), 500, Ct));
        Assert.Equal(Canon.Log(await kernel.ReadLogAsync(Ct)), Canon.Log(seen));
    }

    [Fact]
    public async Task Decision_2_a_subscriber_constructed_without_the_flag_still_migrates_on_first_use()
    {
        // [SCENARIO] Decision 2: the default (true) keeps tests and tools that build a subscriber on their own
        // database working: the first poll on an empty database creates the schema and returns 0.
        var connectionString = await server.CreateDatabaseAsync();
        await using var dataSource = NpgsqlDataSource.Create(connectionString);

        Assert.Equal(0, await new EventSubscriber(dataSource, Toy(), "x").PollAsync((_, _) => Task.CompletedTask, 500, Ct));

        Assert.Equal(KernelSchema.CurrentVersion, await SchemaVersionAsync(connectionString));
    }
}
