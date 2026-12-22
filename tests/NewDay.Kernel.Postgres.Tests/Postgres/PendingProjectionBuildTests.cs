using CsCheck;
using NewDay.Kernel.Tests.Toy;
using Npgsql;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;

namespace NewDay.Kernel.Postgres.Tests;

[ContractName("release-note.add")]
public sealed record AddReleaseNote(Guid CommandId, string Key, string Text) : Command(CommandId);

[ContractName("release-note.added")]
public sealed record ReleaseNoteAdded(string Key, string Text) : Event;

/// <summary>A note stream's state: how many notes and the last text.</summary>
public sealed record ReleaseNote(int Count, string Text);

/// <summary>
/// A module with an event stream category of its own and no synchronous projection, record projection, record directory
/// or list index: a version that adds only such a module builds nothing at its first start (#826).
/// </summary>
public sealed class ReleaseNoteModule : IModule
{
    public const string Category = "release-note";

    public string Name => "release-note";

    public static StreamId Note(string key) => StreamId.For(Category, key);

    public void Register(IModuleBuilder builder) => builder
        .Event<ReleaseNoteAdded>()
        .Projection<ReleaseNote>(Category, (state, e) => e is ReleaseNoteAdded n ? new ReleaseNote((state?.Count ?? 0) + 1, n.Text) : state)
        .Handle<AddReleaseNote>((c, _) => Decision.Emit(Note(c.Key), new ReleaseNoteAdded(c.Key, c.Text)));
}

/// <summary>
/// #826: <see cref="PostgresKernel.PendingProjectionBuildsAsync"/> says, before a kernel starts, what its first start would
/// build on the database: the synchronous projection categories (folded from events, record projections, record
/// directories) it registers that the database has not folded or that a migration marked for a refold, and the list
/// indexes it registers that are not built at their definition. The release asks it (through
/// <c>NewDay.Server check-new-projections</c>) and stops the old server first when it names anything, because what an old
/// server commits after the build is missing from the rows (OldServerGapTests). It only reads: no migration, no build, no
/// bookkeeping, no lock a commit waits for. Each test has its own database.
/// </summary>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class PendingProjectionBuildTests(PostgresServer server)
{
    private static readonly string[] CreditCategories = [ToyCreditModule.LargeCategory, ToyCreditModule.Category];

    private static Guid Id() => Guid.NewGuid();

    private static async Task GivenAsync(PostgresKernel kernel, params Command[] commands)
    {
        foreach (var command in commands)
        {
            var result = await kernel.ExecuteAsync(Ctx, CommandPlan.Of(command), Ct);
            Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())} must commit; got {Canon.Json(result.Errors)}");
        }
    }

    /// <summary>A database whose kernel ran with <paramref name="modules"/> and committed <paramref name="history"/>; the kernel is stopped.</summary>
    private async Task<string> DatabaseStartedWithAsync(IModule[] modules, params Command[] history)
    {
        var connectionString = await server.CreateDatabaseAsync();
        await using var kernel = await PostgresKernel.CreateAsync(connectionString, modules, cancellationToken: Ct);
        await GivenAsync(kernel, history);
        return connectionString;
    }

    /// <summary>
    /// What a kernel with these modules reports for the database, asked as the release asks: a kernel that is built but
    /// never used, with the default options (migration on first use on), so a report that started it would show.
    /// </summary>
    private static async Task<IReadOnlyList<string>> PendingAsync(string connectionString, params IModule[] modules)
    {
        await using var dataSource = NpgsqlDataSource.Create(connectionString);
        await using var kernel = new PostgresKernel(dataSource, ModuleCatalog.Build(modules));
        return await kernel.PendingProjectionBuildsAsync(Ct);
    }

    private static async Task ExecuteSqlAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(Ct);
    }

    private static async Task<List<string>> ColumnAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var values = new List<string>();
        while (await reader.ReadAsync(Ct))
        {
            values.Add(reader.GetString(0));
        }

        return values;
    }

    // ---- scenarios -----------------------------------------------------------------------------------------------------

    [Fact]
    public async Task A_category_the_new_modules_add_on_a_database_with_history_is_reported_nothing_is_written_and_the_start_still_builds_it()
    {
        // [SCENARIO] #826: the old version (ToyModule) issued invoices; the new one adds ToyCreditModule, whose two
        // synchronous projections fold the invoices. Asked before it starts, it names both, writes nothing, and says the
        // same when asked again. Its real start then folds both from the log (so the report recorded nothing as built),
        // and afterwards nothing is pending.
        var connectionString = await DatabaseStartedWithAsync(
            [new ToyModule()],
            ToyInvoiceSeries(),
            new OpenAccount(Id(), "A", "Ann"),
            new OpenAccount(Id(), "B", "Bob"),
            new IssueInvoice(Id(), "A", 50m),
            new IssueInvoice(Id(), "B", 400m));
        var before = await DatabaseFingerprint.OfAsync(connectionString);

        var pending = await PendingAsync(connectionString, new ToyModule(), new ToyCreditModule());

        Assert.Equal(CreditCategories, pending);
        Assert.Equal(before, await DatabaseFingerprint.OfAsync(connectionString));
        Assert.Equal(CreditCategories, await PendingAsync(connectionString, new ToyModule(), new ToyCreditModule()));
        Assert.Equal(before, await DatabaseFingerprint.OfAsync(connectionString));

        await using var current = await PostgresKernel.CreateAsync(connectionString, [new ToyModule(), new ToyCreditModule()], cancellationToken: Ct);
        Assert.Equal(new ToyCreditUsed("A", 50m, 1), (await current.LoadAsync(ToyCreditModule.Used("A"), Ct)).State);
        Assert.Equal(new ToyCreditUsed("B", 400m, 1), (await current.LoadAsync(ToyCreditModule.Used("B"), Ct)).State);
        Assert.Equal(new ToyLargeInvoices(1, 400m), (await current.LoadAsync(ToyCreditModule.Large, Ct)).State);
        Assert.Empty(await PendingAsync(connectionString, new ToyModule(), new ToyCreditModule()));
    }

    [Fact]
    public async Task Categories_the_database_has_built_are_not_reported_also_while_the_server_that_built_them_runs()
    {
        // [SCENARIO] #826: a release of the same projections keeps running side by side; the categories the running
        // server built are not reported, neither with it stopped nor while it runs.
        var connectionString = await server.CreateDatabaseAsync();
        await using (var running = await PostgresKernel.CreateAsync(connectionString, [new ToyModule(), new ToyCreditModule()], cancellationToken: Ct))
        {
            await GivenAsync(running, ToyInvoiceSeries(), new OpenAccount(Id(), "A", "Ann"), new IssueInvoice(Id(), "A", 500m));
            Assert.Empty(await PendingAsync(connectionString, new ToyModule(), new ToyCreditModule()));
        }

        var before = await DatabaseFingerprint.OfAsync(connectionString);
        Assert.Empty(await PendingAsync(connectionString, new ToyModule(), new ToyCreditModule()));
        Assert.Equal(before, await DatabaseFingerprint.OfAsync(connectionString));
    }

    [Fact]
    public async Task A_version_that_adds_only_event_streams_builds_nothing()
    {
        // [SCENARIO] #826 "A release without new categories keeps running without interruption": a module that brings a
        // command, an event and an event stream category but no derived rows is not a build.
        var connectionString = await DatabaseStartedWithAsync([new ToyModule()], new OpenAccount(Id(), "A", "Ann"), new Deposit(Id(), "A", 10m));

        Assert.Empty(await PendingAsync(connectionString, new ToyModule(), new ReleaseNoteModule()));
    }

    [Fact]
    public async Task A_category_a_migration_marked_for_a_refold_is_reported_and_only_that_one()
    {
        // [SCENARIO] #826 with ADR 0015 item 4: a migration marks a folded category for a refold (built_at '-infinity', as
        // kernel schema 16 and 17 do); the next start refolds it from the log, so it is a build like a new category.
        var connectionString = await DatabaseStartedWithAsync(
            [new ToyModule(), new ToyCreditModule()],
            ToyInvoiceSeries(),
            new OpenAccount(Id(), "A", "Ann"),
            new IssueInvoice(Id(), "A", 70m));
        await ExecuteSqlAsync(connectionString, $"UPDATE sync_projection SET built_at = '-infinity' WHERE category = '{ToyCreditModule.Category}'");
        var before = await DatabaseFingerprint.OfAsync(connectionString);

        Assert.Equal([ToyCreditModule.Category], await PendingAsync(connectionString, new ToyModule(), new ToyCreditModule()));
        Assert.Equal(before, await DatabaseFingerprint.OfAsync(connectionString));

        await using var current = await PostgresKernel.CreateAsync(connectionString, [new ToyModule(), new ToyCreditModule()], cancellationToken: Ct);
        Assert.Equal(new ToyCreditUsed("A", 70m, 1), (await current.LoadAsync(ToyCreditModule.Used("A"), Ct)).State);
        Assert.Empty(await PendingAsync(connectionString, new ToyModule(), new ToyCreditModule()));
    }

    [Fact]
    public async Task A_record_directory_and_a_record_projection_a_version_adds_are_reported()
    {
        // [SCENARIO] #826 with ADR 0022 item 4 and ADR 0023 item 6: rows folded from records are built at the first start
        // like rows folded from events (the directory of #809, the number index of #248).
        var connectionString = await DatabaseStartedWithAsync(
            [new ToyCustomerModule()],
            new CreateToyCustomer(Id(), "D1", "Customer D1", null, 14),
            new CreateToyCustomer(Id(), "C1", "Customer C1", null, 14),
            new UpdateToyCustomer(Id(), "D1", "Renamed", null, 30));
        var before = await DatabaseFingerprint.OfAsync(connectionString);

        var pending = await PendingAsync(connectionString, new ToyCustomerModule(), new ToyCustomerDirectoryModule(), new ToyCustomerLogModule());

        Assert.Equal([ToyCustomerDirectoryModule.Category, ToyCustomerLogModule.Category], pending);
        Assert.Equal(before, await DatabaseFingerprint.OfAsync(connectionString));
        Assert.Equal([ToyCustomerDirectoryModule.Category], await PendingAsync(connectionString, new ToyCustomerModule(), new ToyCustomerDirectoryModule()));
    }

    [Fact]
    public async Task A_list_index_a_version_adds_or_changes_is_reported()
    {
        // [SCENARIO] #826 with ADR 0015 item 4 ("adding, changing or removing an index or a synchronous projection needs a
        // deploy without mixed versions"): a new index and an index at another definition version are built at the next
        // start, so an old server committing beside it would leave entries missing or stale.
        var connectionString = await DatabaseStartedWithAsync(
            [new VersionedItemsModule()],
            new SaveVersionedItem(Id(), "k1", "Beta"),
            new SaveVersionedItem(Id(), "k2", "alpha"));

        Assert.Equal([VersionedIndexModule.ByName], await PendingAsync(connectionString, new VersionedItemsModule(), new VersionedIndexModule(1)));

        await using (var v1 = await PostgresKernel.CreateAsync(connectionString, [new VersionedItemsModule(), new VersionedIndexModule(1)], cancellationToken: Ct))
        {
            await GivenAsync(v1, new SaveVersionedItem(Id(), "k3", "Gamma"));
        }

        Assert.Empty(await PendingAsync(connectionString, new VersionedItemsModule(), new VersionedIndexModule(1)));
        var before = await DatabaseFingerprint.OfAsync(connectionString);
        Assert.Equal([VersionedIndexModule.ByName], await PendingAsync(connectionString, new VersionedItemsModule(), new VersionedIndexModule(2)));
        Assert.Equal(before, await DatabaseFingerprint.OfAsync(connectionString));
    }

    [Fact]
    public async Task On_a_database_the_migration_made_but_no_kernel_started_it_names_what_the_first_start_then_records()
    {
        // [SCENARIO] #826: the migration job ran with the new image and nothing has started on the database yet. The first
        // start records every synchronous projection category the catalog registers (the kernel's own, as queue-item, and
        // the modules'), so the report names each of them beforehand, and nothing that start did not build (only those
        // categories and the list indexes it built); afterwards nothing is pending.
        var connectionString = await server.CreateDatabaseAsync();
        await using (var owner = NpgsqlDataSource.Create(connectionString))
        {
            await KernelSchema.MigrateAsync(owner, Ct);
        }

        var before = await DatabaseFingerprint.OfAsync(connectionString);

        var pending = await PendingAsync(connectionString, new ToyModule(), new ToyCreditModule());

        Assert.Equal(before, await DatabaseFingerprint.OfAsync(connectionString));
        await using (var started = await PostgresKernel.CreateAsync(connectionString, [new ToyModule(), new ToyCreditModule()], cancellationToken: Ct))
        {
            await GivenAsync(started, new OpenAccount(Id(), "A", "Ann"));
        }

        var folded = await ColumnAsync(connectionString, "SELECT category FROM sync_projection ORDER BY 1");
        var indexes = await ColumnAsync(connectionString, "SELECT name FROM list_index ORDER BY 1");
        Assert.Subset(pending.ToHashSet(StringComparer.Ordinal), CreditCategories.ToHashSet(StringComparer.Ordinal));
        Assert.All(folded, category => Assert.Contains(category, pending));
        Assert.All(pending, name => Assert.True(folded.Contains(name) || indexes.Contains(name), $"{name} is named, but the first start built no category or list index of that name."));
        Assert.Equal([.. pending.Distinct().Order(StringComparer.Ordinal)], pending);
        Assert.Empty(await PendingAsync(connectionString, new ToyModule(), new ToyCreditModule()));
    }

    [Fact]
    public async Task On_a_database_that_is_not_migrated_it_refuses_and_creates_nothing()
    {
        // [SCENARIO] #826: the report never migrates, not even with migration on first use on (the release asks after the
        // migration job; an empty database means something is wrong). Nothing is created: no kernel tables, no key database.
        var connectionString = await server.CreateDatabaseAsync();
        var before = await DatabaseFingerprint.OfAsync(connectionString);

        await Assert.ThrowsAnyAsync<InvalidOperationException>(() => PendingAsync(connectionString, new ToyModule(), new ToyCreditModule()));

        Assert.Equal(before, await DatabaseFingerprint.OfAsync(connectionString));
    }

    [Fact]
    public async Task It_answers_while_a_commit_of_the_running_server_holds_its_tables()
    {
        // [SCENARIO] #826: the release asks while the old server still works. A commit in flight holds ROW EXCLUSIVE on the
        // tables it writes (streams, events, record versions, list index entries); the report must not wait for it (the
        // first-use build's SHARE and ACCESS EXCLUSIVE locks would), or the running server's commits would queue behind it.
        var connectionString = await DatabaseStartedWithAsync([new ToyModule()], ToyInvoiceSeries(), new OpenAccount(Id(), "A", "Ann"), new IssueInvoice(Id(), "A", 50m));
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var inFlight = await connection.BeginTransactionAsync(Ct);
        await using (var hold = new NpgsqlCommand("LOCK TABLE stream, event, record_version, list_index_entry IN ROW EXCLUSIVE MODE", connection, inFlight))
        {
            await hold.ExecuteNonQueryAsync(Ct);
        }

        try
        {
            var pending = await PendingAsync(connectionString, new ToyModule(), new ToyCreditModule()).WaitAsync(TimeSpan.FromSeconds(60), Ct);

            Assert.Equal(CreditCategories, pending);
        }
        finally
        {
            await inFlight.RollbackAsync(Ct);
        }
    }

    // ---- property ------------------------------------------------------------------------------------------------------

    /// <summary>The optional modules of the property, and what each one's first start builds on a database without it.</summary>
    private static readonly (Func<IModule> Create, string[] Builds)[] Optional =
    [
        (() => new ToyCreditModule(), CreditCategories),
        (() => new ReleaseNoteModule(), []),
        (() => new ToyCustomerDirectoryModule(), [ToyCustomerDirectoryModule.Category]),
        (() => new ToyCustomerLogModule(), [ToyCustomerLogModule.Category]),
    ];

    private static IModule[] Modules(int mask) =>
        [new ToyModule(), new ToyCustomerModule(), .. Enumerable.Range(0, Optional.Length).Where(i => (mask & (1 << i)) != 0).Select(i => Optional[i].Create())];

    private static bool HasNotes(int mask) => (mask & (1 << 1)) != 0;

    /// <summary>One random command: 0 deposit, 1 invoice, 2 customer, 3 note (a deposit where the kernel has no notes); on the old kernel or the new one.</summary>
    private static readonly Gen<(int Kind, bool First, int Amount, bool OnOld)> Operation =
        Gen.Select(Gen.Int[0, 3], Gen.Bool, Gen.Int[1, 40], Gen.Bool);

    /// <summary>The command of <paramref name="op"/> for a kernel with the optional modules of <paramref name="mask"/>; <paramref name="customer"/> numbers a new customer.</summary>
    private static Command CommandFor((int Kind, bool First, int Amount, bool OnOld) op, int mask, int customer)
    {
        var account = op.First ? "A" : "B";
        return op.Kind switch
        {
            1 => new IssueInvoice(Id(), account, op.Amount),
            2 => new CreateToyCustomer(Id(), (op.First ? "C" : "D") + customer.ToString(System.Globalization.CultureInfo.InvariantCulture), "Customer", null, 14),
            3 when HasNotes(mask) => new AddReleaseNote(Id(), account, "note " + op.Amount.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            _ => new Deposit(Id(), account, op.Amount),
        };
    }

    [Fact]
    public Task Releasing_by_the_report_keeps_the_stored_rows_equal_to_a_replay_across_module_versions() =>
        Check.SampleAsync(
            Gen.Select(Gen.Int[0, 15], Gen.Int[0, 15], Operation.Array[0, 6], Operation.Array[1, 6]),
            async sample =>
            {
                // Invariant "replaying events rebuilds identical state" across a release (#826). A database written by an old
                // version (base modules plus a random subset of the optional ones); a new version with a superset. The
                // report names exactly the categories the added modules fold, and writes nothing. The release then follows
                // it: nothing named, the old kernel keeps committing beside the started new one (random interleaving);
                // something named, the old kernel stops before the new one starts. Either way the stored rows equal a replay
                // and nothing is pending afterwards. A report that missed a category would let the old kernel commit past
                // the build, and the stored rows would differ from the replay.
                var (newMask, oldBits, before, after) = sample;
                var oldMask = newMask & oldBits;
                var customers = 0;
                var connectionString = await server.CreateDatabaseAsync();
                var old = await PostgresKernel.CreateAsync(connectionString, Modules(oldMask), cancellationToken: Ct);
                try
                {
                    await GivenAsync(old, ToyInvoiceSeries(), new OpenAccount(Id(), "A", "Ann"), new OpenAccount(Id(), "B", "Bob"));
                    foreach (var op in before)
                    {
                        await GivenAsync(old, CommandFor(op, oldMask, ++customers));
                    }

                    var expected = Enumerable.Range(0, Optional.Length)
                        .Where(i => (newMask & (1 << i)) != 0 && (oldMask & (1 << i)) == 0)
                        .SelectMany(i => Optional[i].Builds)
                        .Order(StringComparer.Ordinal)
                        .ToArray();
                    var untouched = await DatabaseFingerprint.OfAsync(connectionString);

                    var pending = await PendingAsync(connectionString, Modules(newMask));

                    Assert.Equal(expected, pending);
                    Assert.Equal(untouched, await DatabaseFingerprint.OfAsync(connectionString));

                    if (pending.Count > 0)
                    {
                        await old.DisposeAsync();
                        old = null;
                    }

                    await using var current = await PostgresKernel.CreateAsync(connectionString, Modules(newMask), cancellationToken: Ct);
                    foreach (var op in after)
                    {
                        var onOld = old is not null && op.OnOld;
                        await GivenAsync(onOld ? old! : current, CommandFor(op, onOld ? oldMask : newMask, ++customers));
                    }

                    Assert.Equal(Canon.Streams(await current.ReplayAsync(Ct)), Canon.Streams(await current.StreamsAsync(Ct)));
                    Assert.Empty(await PendingAsync(connectionString, Modules(newMask)));
                }
                finally
                {
                    if (old is not null)
                    {
                        await old.DisposeAsync();
                    }
                }
            },
            iter: 6,
            threads: 1);
}

/// <summary>
/// Everything a database holds, to show that something wrote nothing: each table of every schema with its rows (count and
/// an MD5 of the rows as text, in text order), each sequence's position, and the databases on the server whose names
/// start with this one's (its personal-data key database). Equal before and after means nothing was written, migrated or
/// created.
/// </summary>
internal static class DatabaseFingerprint
{
    public static async Task<string> OfAsync(string connectionString)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        var lines = new List<string>();
        var tables = await NamesAsync(connection, "SELECT table_schema, table_name FROM information_schema.tables WHERE table_type = 'BASE TABLE' AND table_schema NOT IN ('pg_catalog', 'information_schema') ORDER BY 1, 2");
        foreach (var (schema, table) in tables)
        {
            await using var rows = new NpgsqlCommand($"SELECT count(*), coalesce(md5(string_agg(t::text, E'\\n' ORDER BY t::text)), '') FROM \"{schema}\".\"{table}\" t", connection);
            await using var reader = await rows.ExecuteReaderAsync(Ct);
            await reader.ReadAsync(Ct);
            lines.Add($"table {schema}.{table}: {reader.GetInt64(0)} {reader.GetString(1)}");
        }

        foreach (var (schema, sequence) in await NamesAsync(connection, "SELECT sequence_schema, sequence_name FROM information_schema.sequences ORDER BY 1, 2"))
        {
            await using var position = new NpgsqlCommand($"SELECT last_value::text || ' ' || is_called::text FROM \"{schema}\".\"{sequence}\"", connection);
            lines.Add($"sequence {schema}.{sequence}: {await position.ExecuteScalarAsync(Ct)}");
        }

        await using (var databases = new NpgsqlCommand("SELECT datname FROM pg_database WHERE starts_with(datname, $1) ORDER BY 1", connection) { Parameters = { new NpgsqlParameter { Value = connection.Database } } })
        await using (var reader = await databases.ExecuteReaderAsync(Ct))
        {
            while (await reader.ReadAsync(Ct))
            {
                lines.Add("database " + reader.GetString(0));
            }
        }

        return string.Join("\n", lines);
    }

    private static async Task<List<(string Schema, string Name)>> NamesAsync(NpgsqlConnection connection, string sql)
    {
        var names = new List<(string, string)>();
        await using var command = new NpgsqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct))
        {
            names.Add((reader.GetString(0), reader.GetString(1)));
        }

        return names;
    }
}
