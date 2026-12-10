using NewDay.Kernel.Tests.Toy;
using Npgsql;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;
using static NewDay.Kernel.Tests.Toy.ToyModule;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// Reviewer regressions for the PostgreSQL kernel: the period race on a company without a calendar,
/// number series and event guards in the database, migration versions, and subscriber positions.
/// </summary>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class ReviewRegressionTests(PostgresServer server)
{
    private const string RestrictViolation = "23001";
    private static readonly DateOnly Nov5 = new(2026, 11, 5);

    private static Guid Id() => Guid.NewGuid();

    private static async Task ExecAsync(NpgsqlDataSource dataSource, string sql)
    {
        await using var command = dataSource.CreateCommand(sql);
        await command.ExecuteNonQueryAsync(Ct);
    }

    // ---- 1. period race with no calendar -------------------------------------------------------

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_posting_decided_without_periods_is_refused_not_open_when_a_period_not_covering_it_opens_between_the_phases(bool alsoReadsAnotherDate)
    {
        // [SCENARIO] #26 race: the company had no periods, so the posting on 5 November was allowed in
        // phase 1. Before phase 2, period.open commits October only. From then on the company has
        // periods and none covers 5 November, so committing would put an entry outside every period;
        // it must be refused period.not-open and write nothing. In the variant a validator also reads
        // the calendar for 15 December as a value that stays null, which must not mask the change.
        var connectionString = await server.CreateDatabaseAsync();
        var interference = new Interference();
        List<IModule> modules = [new LedgerModule()];
        if (alsoReadsAnotherDate)
        {
            modules.Add(new PeriodPeekModule(new DateOnly(2026, 12, 15)));
        }

        await using var other = await PostgresKernel.CreateAsync(connectionString, modules, null, Ct);
        await using var kernel = await PostgresKernel.CreateAsync(connectionString, modules, new PostgresKernelOptions { Hooks = interference.Hooks }, Ct);
        var posting = new PostDocument(Id(), "D1", Nov5, 10m);
        interference.Target = posting.CommandId;
        interference.Action = _ => other.GivenAsync(new OpenPeriod(Id(), new DateOnly(2026, 10, 1), new DateOnly(2026, 10, 31)));

        var result = await kernel.ExecuteAsync(Ctx, CommandPlan.Of(posting), Ct);

        Assert.False(result.Committed, "A posting outside every period must not commit once the company has periods.");
        Assert.Equal(PeriodErrorCodes.NotOpen, Assert.Single(result.Errors).Code);
        Assert.Empty(await kernel.ReadJournalAsync(Ct));
        Assert.Null(await kernel.StateAsync<LedgerDocument>(LedgerModule.Document("D1"), Ct));
    }

    // ---- 3. database guards on number_series and event ------------------------------------------

    [Fact]
    public async Task The_number_series_counter_only_moves_forward_and_its_format_cannot_change()
    {
        // [SCENARIO] #27: lowering last_sequence would reissue numbers (duplicates); changing prefix or
        // width would change issued numbers' format; deleting the row would restart the series. The
        // database refuses all of these with 23001 even outside the kernel, but raising the counter
        // (skipping numbers on purpose, e.g. after a migration) is allowed.
        var connectionString = await server.CreateDatabaseAsync();
        await using var kernel = await PostgresKernel.CreateAsync(connectionString, [new ToyModule()], null, Ct);
        await kernel.GivenAsync(ToyInvoiceSeries(), new OpenAccount(Id(), "A", "Alice"), new IssueInvoice(Id(), "A", 1m));
        await using var dataSource = NpgsqlDataSource.Create(connectionString);

        string[] refused =
        [
            "UPDATE number_series SET last_sequence = last_sequence - 1",
            "UPDATE number_series SET prefix = 'X-'",
            "UPDATE number_series SET width = width + 1",
            "DELETE FROM number_series",
        ];
        foreach (var sql in refused)
        {
            var error = await Assert.ThrowsAsync<PostgresException>(() => ExecAsync(dataSource, sql));
            Assert.True(error.SqlState == RestrictViolation, $"'{sql}' must fail with 23001, but failed with {error.SqlState}: {error.MessageText}");
        }

        Assert.Equal(1, await kernel.LastSequenceAsync(Ctx.Company, InvoiceSeries, Ct));

        await ExecAsync(dataSource, "UPDATE number_series SET last_sequence = last_sequence + 4");

        Assert.Equal(5, await kernel.LastSequenceAsync(Ctx.Company, InvoiceSeries, Ct));
        var next = await kernel.ExecuteAsync(Ctx, CommandPlan.Of(new IssueInvoice(Id(), "A", 1m)), Ct);
        Assert.Equal("SI-6", Assert.Single(next.Numbers).Value);
    }

    [Fact]
    public async Task An_event_inserted_with_a_forged_tx_id_stores_the_inserting_transactions_id()
    {
        // [SCENARIO] #24: subscribers order and hold back events by tx_id (the high-water mark). A row
        // claiming an old transaction id would be delivered out of order or skipped, so the database
        // replaces any given tx_id with the inserting transaction's own.
        var connectionString = await server.CreateDatabaseAsync();
        await using (var kernel = await PostgresKernel.CreateAsync(connectionString, [new ToyModule()], null, Ct))
        {
            await kernel.GivenAsync(new OpenAccount(Id(), "A", "Alice"));
        }

        await using var dataSource = NpgsqlDataSource.Create(connectionString);
        var columns = new List<string>();
        await using (var query = dataSource.CreateCommand(
            "SELECT column_name FROM information_schema.columns WHERE table_schema = ANY (current_schemas(false)) AND table_name = 'event' " +
            "AND column_name NOT IN ('position', 'tx_id', 'version') AND is_generated = 'NEVER' ORDER BY ordinal_position"))
        await using (var reader = await query.ExecuteReaderAsync(Ct))
        {
            while (await reader.ReadAsync(Ct))
            {
                columns.Add('"' + reader.GetString(0) + '"');
            }
        }

        var list = string.Join(", ", columns);
        await using var connection = await dataSource.OpenConnectionAsync(Ct);
        await using var transaction = await connection.BeginTransactionAsync(Ct);
        await using var insert = new NpgsqlCommand(
            $"INSERT INTO \"event\" (tx_id, version, {list}) SELECT '1'::xid8, version + 1000, {list} FROM \"event\" ORDER BY position LIMIT 1 " +
            "RETURNING tx_id::text, pg_current_xact_id()::text",
            connection,
            transaction);
        await using var row = await insert.ExecuteReaderAsync(Ct);

        Assert.True(await row.ReadAsync(Ct), "The insert must return the stored row.");
        var stored = row.GetString(0);
        Assert.NotEqual("1", stored);
        Assert.Equal(row.GetString(1), stored);
    }

    // ---- 4. migration --------------------------------------------------------------------------

    [Fact]
    public async Task Migrating_a_database_with_a_newer_schema_version_throws()
    {
        // [SCENARIO] An older kernel build must not run against (or "upgrade") a schema written by a
        // newer one; it stops with InvalidOperationException instead.
        await using var dataSource = NpgsqlDataSource.Create(await server.CreateDatabaseAsync());
        await KernelSchema.MigrateAsync(dataSource, Ct);
        await using (var find = dataSource.CreateCommand(
            "SELECT column_name FROM information_schema.columns WHERE table_schema = ANY (current_schemas(false)) " +
            "AND table_name = 'kernel_schema_version' AND data_type IN ('integer', 'bigint', 'smallint') ORDER BY ordinal_position LIMIT 1"))
        {
            var column = (string?)await find.ExecuteScalarAsync(Ct);
            Assert.False(column is null, "kernel_schema_version must have an integer version column.");
            await using var bump = dataSource.CreateCommand($"UPDATE kernel_schema_version SET \"{column}\" = {KernelSchema.CurrentVersion + 1}");
            Assert.True(await bump.ExecuteNonQueryAsync(Ct) > 0, "kernel_schema_version must hold the installed version.");
        }

        await Assert.ThrowsAsync<InvalidOperationException>(() => KernelSchema.MigrateAsync(dataSource, Ct));
    }

    [Fact]
    public async Task A_kernel_with_MigrateOnFirstUse_off_works_on_a_database_migrated_beforehand()
    {
        // [SCENARIO] Production runs the kernel as a role that does not own the tables: the schema is
        // migrated at deployment and the kernel must not need to migrate on first use.
        await using var dataSource = NpgsqlDataSource.Create(await server.CreateDatabaseAsync());
        await KernelSchema.MigrateAsync(dataSource, Ct);
        await using var kernel = new PostgresKernel(dataSource, ModuleCatalog.Build([new ToyModule()]), new PostgresKernelOptions { MigrateOnFirstUse = false });

        var result = await kernel.ExecuteAsync(Ctx, CommandPlan.Of(new OpenAccount(Id(), "A", "Alice")), Ct);

        Assert.True(result.Committed);
        Assert.Equal(new ToyAccount("A", "Alice", 0m), await kernel.StateAsync<ToyAccount>(Account("A"), Ct));
    }

    // ---- 5. subscriber position never moves backwards ------------------------------------------

    [Fact]
    public async Task A_stale_instance_of_a_subscriber_cannot_move_its_stored_position_backwards()
    {
        // [SCENARIO] #24: two instances of one consumer (a rolling deploy) may overlap. Instance A
        // delivers everything; instances created earlier may at worst redeliver, but whatever they store
        // must not move the position back, or every later start would redeliver. A fresh instance
        // afterwards delivers nothing.
        var connectionString = await server.CreateDatabaseAsync();
        await using var kernel = await PostgresKernel.CreateAsync(connectionString, [new ToyModule()], null, Ct);
        await kernel.GivenAsync(new OpenAccount(Id(), "A", "Alice"), new Deposit(Id(), "A", 1m), new Deposit(Id(), "A", 2m));
        await using var dataSource = NpgsqlDataSource.Create(connectionString);
        var failing = new EventSubscriber(dataSource, kernel.Catalog, "shared");
        var partial = new EventSubscriber(dataSource, kernel.Catalog, "shared");
        var current = new EventSubscriber(dataSource, kernel.Catalog, "shared");

        await current.WaitUntilDeliverableAsync(cancellationToken: Ct); // #208: another transaction on the server may hold the mark.
        Assert.Equal(3, await current.PollAsync((_, _) => Task.CompletedTask, 500, Ct));

        try
        {
            await failing.PollAsync((_, _) => throw new HandlerFailureException("Fails on the first event."), 500, Ct);
        }
        catch (HandlerFailureException)
        {
            // A stale instance redelivered and failed; it must have stored nothing that moves back.
        }

        await partial.PollAsync((_, _) => Task.CompletedTask, 1, Ct);

        Assert.Equal(0, await new EventSubscriber(dataSource, kernel.Catalog, "shared").PollAsync((_, _) => Task.CompletedTask, 500, Ct));
    }
}
