using NewDay.Kernel.Testing;
using Npgsql;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// docs/specs/migration-off.md, amendment "strict migration off" (#666), MO19-MO22 and decision 7: with migration off the
/// personal-data key store is the migration job's. <c>PostgresPersonalDataKeyStore.Open(cs, createOnFirstUse: false)</c>
/// only checks that the key database and its table exist and never creates either; every default store of the kernel
/// (the kernel's own, the subscriber's, the projector's) follows the migration setting of whoever opens it. Each test
/// has its own databases.
/// </summary>
/// <remarks>
/// PUBLIC_SURFACE assumed (#666): <c>PostgresPersonalDataKeyStore.Open(string, bool createOnFirstUse)</c>,
/// <c>PostgresPersonalDataKeyStore.MigrateAsync(string ownerConnectionString, CancellationToken)</c>,
/// <c>PostgresPersonalDataKeyStore.EnsureCurrentAsync(string, CancellationToken)</c> and
/// <c>KernelSchema.InstalledVersionAsync(NpgsqlDataSource, CancellationToken)</c> (null: no kernel schema).
/// </remarks>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class MigrationOffKeyStoreTests(PostgresServer server)
{
    private const string MigrateHint = "NewDay.Server migrate";

    private const PersonalDataKeyKind Master = PersonalDataKeyKind.Master;

    private static readonly TenantId Tenant = new(Guid.NewGuid());

    private static PersonalDataSubject NewSubject() => PdModule.Subject(Guid.NewGuid());

    /// <summary>A key database name that exists nowhere yet (unique per call).</summary>
    private string MissingDatabase(out string name)
    {
        name = "nd_keys_mo_" + Guid.NewGuid().ToString("N")[..16];
        return new NpgsqlConnectionStringBuilder(server.ConnectionString) { Database = name }.ConnectionString;
    }

    private static string DatabaseOf(string connectionString) => new NpgsqlConnectionStringBuilder(connectionString).Database!;

    private async Task<bool> DatabaseExistsAsync(string name)
    {
        await using var connection = new NpgsqlConnection(server.ConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand("SELECT count(*) FROM pg_database WHERE datname = $1", connection);
        command.Parameters.Add(new NpgsqlParameter { Value = name });
        return (long)(await command.ExecuteScalarAsync(Ct))! == 1L;
    }

    private static async Task<bool> KeyTableExistsAsync(string connectionString)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand("SELECT to_regclass('personal_data_key') IS NOT NULL", connection);
        return (bool)(await command.ExecuteScalarAsync(Ct))!;
    }

    /// <summary>Asserts the call throws an <see cref="InvalidOperationException"/> naming the migration job.</summary>
    private static async Task RefusedNamingTheMigrationAsync(string what, Func<Task> call)
    {
        var refused = await Assert.ThrowsAnyAsync<InvalidOperationException>(call);
        Assert.True(
            refused.Message.Contains(MigrateHint, StringComparison.Ordinal),
            $"{what} must be refused naming the migration ('{MigrateHint}'); got: {refused.Message}");
    }

    private static void RefusedNamingTheMigration(string what, Action call)
    {
        var refused = Assert.ThrowsAny<InvalidOperationException>(call);
        Assert.True(
            refused.Message.Contains(MigrateHint, StringComparison.Ordinal),
            $"{what} must be refused naming the migration ('{MigrateHint}'); got: {refused.Message}");
    }

    /// <summary>True when the exception or one it wraps names the migration job.</summary>
    private static bool NamesTheMigration(Exception? exception)
    {
        for (var e = exception; e is not null; e = e.InnerException)
        {
            if (e.Message.Contains(MigrateHint, StringComparison.Ordinal))
            {
                return true;
            }

            if (e is AggregateException aggregate && aggregate.InnerExceptions.Any(NamesTheMigration))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The operation fails naming the migration: it throws (an exception naming it, possibly wrapped) or returns a result
    /// that did not commit and whose errors name it.
    /// </summary>
    private static async Task FailsNamingTheMigrationAsync(string what, Func<Task<ExecutionResult?>> run)
    {
        ExecutionResult? result = null;
        Exception? thrown = null;
        try
        {
            result = await run();
        }
        catch (Exception e)
        {
            thrown = e;
        }

        if (thrown is not null)
        {
            Assert.True(NamesTheMigration(thrown), $"{what} must fail naming the migration ('{MigrateHint}'); got: {thrown}");
            return;
        }

        Assert.NotNull(result);
        Assert.False(result.Committed, $"{what} must not commit while the key store is missing.");
        Assert.Contains(MigrateHint, Canon.Json(result.Errors), StringComparison.Ordinal);
    }

    // ---- MO19: a store that may not create checks instead ------------------------------------------------------------

    [Fact]
    public async Task MO19_a_store_that_may_not_create_on_a_missing_database_refuses_every_call_naming_the_migration_and_creates_nothing()
    {
        // [SCENARIO] MO19 (missing database): today's first use creates the key database (connecting to the server's
        // postgres database) and its table. With createOnFirstUse false each call - asynchronous and the kernel's
        // synchronous last-resort lookup alike - throws naming the job, and the database still does not exist.
        var connectionString = MissingDatabase(out var name);
        var store = PostgresPersonalDataKeyStore.Open(connectionString, createOnFirstUse: false);
        var subject = NewSubject();

        await RefusedNamingTheMigrationAsync("GetOrCreateAsync", () => store.GetOrCreateAsync(Tenant, subject, Master, Ct));
        await RefusedNamingTheMigrationAsync("FindAsync", () => store.FindAsync(Tenant, subject, Master, Ct));
        var sync = (IPersonalDataKeyStoreSync)store;
        RefusedNamingTheMigration("the synchronous Lookup", () => sync.Lookup(Tenant, subject, Master));
        RefusedNamingTheMigration("the synchronous GetOrCreate", () => sync.GetOrCreate(Tenant, subject, Master));

        // A retry is refused again: the failed check is not cached as "done", and the retry creates nothing either.
        await RefusedNamingTheMigrationAsync("GetOrCreateAsync again", () => store.GetOrCreateAsync(Tenant, subject, Master, Ct));

        Assert.False(await DatabaseExistsAsync(name), $"The key database {name} must not be created by a store that may not create.");
    }

    [Fact]
    public async Task MO19_a_store_that_may_not_create_on_a_database_without_the_table_refuses_every_call_and_creates_no_table()
    {
        // [SCENARIO] MO19 (existing database, no table): the database is there (e.g. created by the platform), the table
        // is not. Each call throws naming the job; personal_data_key does not exist afterwards.
        var connectionString = await server.CreateDatabaseAsync();
        var store = PostgresPersonalDataKeyStore.Open(connectionString, createOnFirstUse: false);
        var subject = NewSubject();

        await RefusedNamingTheMigrationAsync("GetOrCreateAsync", () => store.GetOrCreateAsync(Tenant, subject, Master, Ct));
        await RefusedNamingTheMigrationAsync("FindAsync", () => store.FindAsync(Tenant, subject, Master, Ct));
        var sync = (IPersonalDataKeyStoreSync)store;
        RefusedNamingTheMigration("the synchronous Lookup", () => sync.Lookup(Tenant, subject, Master));
        RefusedNamingTheMigration("the synchronous GetOrCreate", () => sync.GetOrCreate(Tenant, subject, Master));

        Assert.False(await KeyTableExistsAsync(connectionString), "personal_data_key must not be created by a store that may not create.");
    }

    [Fact]
    public async Task MO19_EnsureCurrentAsync_refuses_a_missing_database_and_a_missing_table_naming_the_migration_and_creates_nothing()
    {
        // [SCENARIO] MO19 via the check the store runs instead of creating (decision 7): it is a check only.
        var missing = MissingDatabase(out var name);
        await RefusedNamingTheMigrationAsync("EnsureCurrentAsync on a missing database", () => PostgresPersonalDataKeyStore.EnsureCurrentAsync(missing, Ct));
        Assert.False(await DatabaseExistsAsync(name));

        var empty = await server.CreateDatabaseAsync();
        await RefusedNamingTheMigrationAsync("EnsureCurrentAsync on a database without the table", () => PostgresPersonalDataKeyStore.EnsureCurrentAsync(empty, Ct));
        Assert.False(await KeyTableExistsAsync(empty));

        // And it passes once the job has run.
        await PostgresPersonalDataKeyStore.MigrateAsync(empty, Ct);
        await PostgresPersonalDataKeyStore.EnsureCurrentAsync(empty, Ct);
    }

    // ---- MO20: once the job has run, the same instance works ---------------------------------------------------------

    [Fact]
    public async Task MO20_after_the_job_creates_the_missing_key_database_the_same_store_instance_creates_and_finds_a_key()
    {
        // [SCENARIO] MO20 (from a missing database): no restart. The refused first use must not be cached for good: after
        // PostgresPersonalDataKeyStore.MigrateAsync as the owner, the very same instance creates a key and finds it, also
        // through the synchronous lookup.
        var connectionString = MissingDatabase(out var name);
        var store = PostgresPersonalDataKeyStore.Open(connectionString, createOnFirstUse: false);
        var subject = NewSubject();
        await RefusedNamingTheMigrationAsync("GetOrCreateAsync before the job", () => store.GetOrCreateAsync(Tenant, subject, Master, Ct));

        await PostgresPersonalDataKeyStore.MigrateAsync(connectionString, Ct);

        Assert.True(await DatabaseExistsAsync(name), "MigrateAsync must create the missing key database.");
        Assert.True(await KeyTableExistsAsync(connectionString), "MigrateAsync must create personal_data_key.");
        var created = await store.GetOrCreateAsync(Tenant, subject, Master, Ct);
        Assert.NotNull(created);
        var found = await store.FindAsync(Tenant, subject, Master, Ct);
        Assert.NotNull(found);
        Assert.Equal(created.Material.ToArray(), found.Material.ToArray());
        var (status, key) = ((IPersonalDataKeyStoreSync)store).Lookup(Tenant, subject, Master);
        Assert.Equal(PersonalDataKeyStatus.Active, status);
        Assert.Equal(created.Material.ToArray(), key!.Material.ToArray());

        // A store opened fresh on the database (create on first use or not) sees the same key: it is stored, not cached.
        var other = PostgresPersonalDataKeyStore.Open(connectionString, createOnFirstUse: false);
        Assert.Equal(created.Material.ToArray(), (await other.FindAsync(Tenant, subject, Master, Ct))!.Material.ToArray());
    }

    [Fact]
    public async Task MO20_after_the_job_creates_the_missing_table_the_same_store_instance_creates_and_finds_a_key()
    {
        // [SCENARIO] MO20 (from a database without the table).
        var connectionString = await server.CreateDatabaseAsync();
        var store = PostgresPersonalDataKeyStore.Open(connectionString, createOnFirstUse: false);
        var subject = NewSubject();
        await RefusedNamingTheMigrationAsync("FindAsync before the job", () => store.FindAsync(Tenant, subject, Master, Ct));

        await PostgresPersonalDataKeyStore.MigrateAsync(connectionString, Ct);

        Assert.Null(await store.FindAsync(Tenant, subject, Master, Ct));
        var created = await store.GetOrCreateAsync(Tenant, subject, Master, Ct);
        Assert.NotNull(created);
        Assert.Equal(created.Material.ToArray(), (await store.FindAsync(Tenant, subject, Master, Ct))!.Material.ToArray());
    }

    [Fact]
    public async Task Decision_7_the_key_store_migration_is_safe_to_run_repeatedly_and_concurrently_and_keeps_existing_keys()
    {
        // [SCENARIO] Decision 7: PostgresPersonalDataKeyStore.MigrateAsync is "safe to run repeatedly and concurrently";
        // every deployment runs it. Concurrent runs on a missing database must not fail on "database already exists",
        // and a rerun keeps the keys already stored.
        var connectionString = MissingDatabase(out var name);

        await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => PostgresPersonalDataKeyStore.MigrateAsync(connectionString, Ct)));

        Assert.True(await DatabaseExistsAsync(name));
        var store = PostgresPersonalDataKeyStore.Open(connectionString, createOnFirstUse: false);
        var subject = NewSubject();
        var created = await store.GetOrCreateAsync(Tenant, subject, Master, Ct);
        await PostgresPersonalDataKeyStore.MigrateAsync(connectionString, Ct);
        Assert.Equal(created!.Material.ToArray(), (await store.FindAsync(Tenant, subject, Master, Ct))!.Material.ToArray());
    }

    // ---- MO21: the kernel's default stores follow its migration setting ----------------------------------------------

    [Fact]
    public async Task MO21_a_kernel_with_migration_off_sealing_personal_data_without_its_default_key_database_fails_naming_the_migration_and_creates_it_not()
    {
        // [SCENARIO] MO21 (kernel, data-source constructor): the tenant database is migrated, its default key database
        // ({db}_keys) is missing. Before #666 the kernel's default store created it on first use whatever the setting.
        var connectionString = await server.CreateDatabaseAsync();
        var keysName = DatabaseOf(PostgresPersonalDataKeyStore.DefaultConnectionString(connectionString));
        await using var dataSource = NpgsqlDataSource.Create(connectionString);
        await KernelSchema.MigrateAsync(dataSource, Ct);
        await using var kernel = new PostgresKernel(
            dataSource,
            ModuleCatalog.Build([new PdModule()]),
            new PostgresKernelOptions { MigrateOnFirstUse = false, Time = new PdClock { Now = PdData.Nov5 } });

        await FailsNamingTheMigrationAsync("Registering a person (sealed name and e-mail)", async () => await kernel.ExecuteAsync(Ctx, CommandPlan.Of(PdData.RegisterP()), Ct));

        Assert.False(await DatabaseExistsAsync(keysName), $"The default key database {keysName} must not be created with migration off.");
        Assert.Empty(await kernel.ReadLogAsync(Ct));
    }

    [Fact]
    public async Task MO21_a_kernel_created_from_a_connection_string_with_migration_off_creates_no_default_key_database()
    {
        // [SCENARIO] MO21 (kernel from a connection string, "the connection-string constructor included"): the same
        // through PostgresKernel.CreateAsync(connectionString, ...), which builds its own data source.
        var connectionString = await server.CreateDatabaseAsync();
        var keysName = DatabaseOf(PostgresPersonalDataKeyStore.DefaultConnectionString(connectionString));
        await using (var owner = NpgsqlDataSource.Create(connectionString))
        {
            await KernelSchema.MigrateAsync(owner, Ct);
        }

        var options = new PostgresKernelOptions { MigrateOnFirstUse = false, Time = new PdClock { Now = PdData.Nov5 } };
        await FailsNamingTheMigrationAsync("CreateAsync and registering a person", async () =>
        {
            await using var kernel = await PostgresKernel.CreateAsync(connectionString, [new PdModule()], options, Ct);
            return await kernel.ExecuteAsync(Ctx, CommandPlan.Of(PdData.RegisterP()), Ct);
        });

        Assert.False(await DatabaseExistsAsync(keysName), $"The default key database {keysName} must not be created with migration off.");
    }

    [Fact]
    public async Task MO21_a_subscriber_with_migrateOnFirstUse_false_and_no_explicit_keys_fails_naming_the_migration_and_creates_no_key_database()
    {
        // [SCENARIO] MO21 (subscriber): events with sealed data were committed by a kernel with its own key store; a
        // subscriber built with migrateOnFirstUse false and no explicit keys opens them with the default store, which
        // must check, not create, the key database.
        var connectionString = await server.CreateDatabaseAsync();
        var keysName = DatabaseOf(PostgresPersonalDataKeyStore.DefaultConnectionString(connectionString));
        await using var dataSource = NpgsqlDataSource.Create(connectionString);
        await KernelSchema.MigrateAsync(dataSource, Ct);
        var options = new PostgresKernelOptions { MigrateOnFirstUse = false, Time = new PdClock { Now = PdData.Nov5 }, PersonalDataKeys = new InMemoryPersonalDataKeyStore() };
        await using (var writer = new PostgresKernel(dataSource, ModuleCatalog.Build([new PdModule()]), options))
        {
            await writer.GivenAsync(PdData.RegisterP(), PdData.SaleS1());
        }

        Assert.False(await DatabaseExistsAsync(keysName), "Test setup: the writer used its own key store.");
        var subscriber = new EventSubscriber(dataSource, ModuleCatalog.Build([new PdModule()]), "mo21", migrateOnFirstUse: false);
        await subscriber.WaitUntilDeliverableAsync(cancellationToken: Ct);
        var names = new List<string>();

        await FailsNamingTheMigrationAsync("A poll that opens the sealed sale", async () =>
        {
            await subscriber.PollAsync(
                (e, _) =>
                {
                    if (e.Event is PersonSalePosted sale)
                    {
                        names.Add(sale.PersonName);
                    }

                    return Task.CompletedTask;
                },
                500,
                Ct);
            return null;
        });

        Assert.DoesNotContain(PdData.PName, names);
        Assert.False(await DatabaseExistsAsync(keysName), $"The default key database {keysName} must not be created by a subscriber with migration off.");
    }

    [Fact]
    public async Task Decision_7_the_projector_of_a_kernel_with_migration_off_creates_no_default_key_database()
    {
        // [SCENARIO] Decision 7 (ReadModelProjector follows its migrateOnFirstUse): the projector of a kernel with
        // migration off folds events with sealed data through the default store, which must not create the database.
        var connectionString = await server.CreateDatabaseAsync();
        var keysName = DatabaseOf(PostgresPersonalDataKeyStore.DefaultConnectionString(connectionString));
        await using var dataSource = NpgsqlDataSource.Create(connectionString);
        await KernelSchema.MigrateAsync(dataSource, Ct);
        var clock = new PdClock { Now = PdData.Nov5 };
        await using (var writer = new PostgresKernel(dataSource, ModuleCatalog.Build([new PdModule()]), new PostgresKernelOptions { MigrateOnFirstUse = false, Time = clock, PersonalDataKeys = new InMemoryPersonalDataKeyStore() }))
        {
            await writer.GivenAsync(PdData.RegisterP(), PdData.SaleS1());
        }

        await using var reader = new PostgresKernel(dataSource, ModuleCatalog.Build([new PdModule()]), new PostgresKernelOptions { MigrateOnFirstUse = false, Time = clock });

        await FailsNamingTheMigrationAsync("Projecting the sealed events", async () =>
        {
            await reader.ReadModels.CatchUpAsync(Ct);
            return null;
        });

        Assert.False(await DatabaseExistsAsync(keysName), $"The default key database {keysName} must not be created by the projector with migration off.");
    }

    // ---- MO22: create on first use is unchanged ---------------------------------------------------------------------

    [Fact]
    public async Task MO22_a_store_opened_to_create_on_first_use_creates_the_missing_database_and_table_as_today()
    {
        // [SCENARIO] MO22: Open(cs) keeps creating (migration on), and so does Open(cs, createOnFirstUse: true).
        foreach (var open in new Func<string, PostgresPersonalDataKeyStore>[] { PostgresPersonalDataKeyStore.Open, cs => PostgresPersonalDataKeyStore.Open(cs, createOnFirstUse: true) })
        {
            var connectionString = MissingDatabase(out var name);
            var store = open(connectionString);
            var subject = NewSubject();

            var created = await store.GetOrCreateAsync(Tenant, subject, Master, Ct);

            Assert.NotNull(created);
            Assert.True(await DatabaseExistsAsync(name), $"First use must create the key database {name}.");
            Assert.True(await KeyTableExistsAsync(connectionString), "First use must create personal_data_key.");
            Assert.Equal(created.Material.ToArray(), (await store.FindAsync(Tenant, subject, Master, Ct))!.Material.ToArray());
        }
    }

    [Fact]
    public async Task MO22_a_kernel_with_migration_on_creates_its_default_key_database_on_first_use_as_today()
    {
        // [SCENARIO] MO22 for the kernel's default store: with MigrateOnFirstUse on (the default) nothing changes.
        var connectionString = await server.CreateDatabaseAsync();
        var keys = PostgresPersonalDataKeyStore.DefaultConnectionString(connectionString);
        await using var kernel = await PostgresKernel.CreateAsync(connectionString, [new PdModule()], new PostgresKernelOptions { Time = new PdClock { Now = PdData.Nov5 } }, Ct);

        await kernel.GivenAsync(PdData.RegisterP());

        Assert.True(await DatabaseExistsAsync(DatabaseOf(keys)));
        Assert.NotNull(await PostgresPersonalDataKeyStore.Open(keys, createOnFirstUse: false).FindAsync(Ctx.Tenant, PdModule.Subject(PdData.P), Master, Ct));
    }

    // ---- KernelSchema.InstalledVersionAsync (decision 5: the start check reads it) ------------------------------------

    [Fact]
    public async Task Decision_5_InstalledVersionAsync_is_null_without_a_kernel_schema_and_the_version_otherwise_and_creates_nothing()
    {
        // [SCENARIO] Decision 5: the host's start check reads the installed version with KernelSchema.InstalledVersionAsync;
        // it must tell "missing" (null) from "old" and "current", and only read.
        var connectionString = await server.CreateDatabaseAsync();
        await using var dataSource = NpgsqlDataSource.Create(connectionString);

        Assert.Null(await KernelSchema.InstalledVersionAsync(dataSource, Ct));
        await using (var connection = new NpgsqlConnection(connectionString))
        {
            await connection.OpenAsync(Ct);
            await using var command = new NpgsqlCommand("SELECT count(*) FROM pg_tables WHERE schemaname NOT IN ('pg_catalog', 'information_schema')", connection);
            Assert.Equal(0L, (long)(await command.ExecuteScalarAsync(Ct))!);
        }

        await KernelSchema.MigrateToAsync(dataSource, KernelSchema.CurrentVersion - 1, Ct);
        Assert.Equal(KernelSchema.CurrentVersion - 1, await KernelSchema.InstalledVersionAsync(dataSource, Ct));

        await KernelSchema.MigrateAsync(dataSource, Ct);
        Assert.Equal(KernelSchema.CurrentVersion, await KernelSchema.InstalledVersionAsync(dataSource, Ct));
    }
}
