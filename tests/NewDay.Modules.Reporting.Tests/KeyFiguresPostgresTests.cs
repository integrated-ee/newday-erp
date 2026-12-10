using Npgsql;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using Testcontainers.PostgreSql;
using static NewDay.Modules.Reporting.Tests.KeyFiguresTestData;

namespace NewDay.Modules.Reporting.Tests;

/// <summary>
/// docs/specs/home-key-figures.md HK51 (#403), needs Docker: the key figures of HK-data on the PostgreSQL kernel are
/// the in-memory kernel's, as of today, as of 30 November and without <c>reporting.read</c>.
/// </summary>
public sealed class KeyFiguresPostgresTests(ReportingPostgres postgres) : IClassFixture<ReportingPostgres>
{
    private static async Task GivenAsync(IKernel kernel, IEnumerable<Command> commands)
    {
        foreach (var command in commands)
        {
            var result = await kernel.ExecuteAsync(Person(), CommandPlan.Of(command), ReportingTestData.Ct);
            Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())} must commit: {KernelJson.Canonical(result.Errors)}");
        }
    }

    /// <summary>HK-data's commands, the same instances for both kernels.</summary>
    private static Command[] HkCommands() =>
    [
        .. Setup(),
        BankAccount(LhvEur, LhvEurIban, LhvEurGl, name: "LHV EUR arveldus"),
        BankAccount(LhvUsd, LhvUsdIban, LhvUsdGl, Usd, "LHV USD arveldus"),
        .. JournalEntries(),
        .. HkDocuments(),
        S11(),
        SUsd(),
    ];

    [Fact]
    public async Task HK51_on_postgres_the_figures_are_the_in_memory_figures()
    {
        // [SCENARIO] HK51: the same commands on both kernels; the same answer (canonical JSON) today, on 30 Nov and for a
        // caller without reporting.read.
        var commands = HkCommands();
        var memory = new InMemoryKernel(ModuleCatalog.Build(AllModules()));
        await GivenAsync(memory, commands);
        await using var pg = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), AllModules(), new PostgresKernelOptions(), ReportingTestData.Ct);
        await GivenAsync(pg, commands);
        var pgScope = new ReadScope(Tenant, Company, pg, pg.ReadModels, new ExplainService(pg.Catalog, pg)) { Today = Today };

        foreach (var (asOf, permits) in new (DateOnly?, Func<string, bool>?)[] { (null, null), (Nov(30), null), (null, op => op != "reporting.read") })
        {
            var inMemory = await new KeyFiguresService(memory.Catalog, Scope(memory), permits).ReadAsync(new KeyFiguresRequest(asOf), ReportingTestData.Ct);
            var onPostgres = await new KeyFiguresService(pg.Catalog, pgScope, permits).ReadAsync(new KeyFiguresRequest(asOf), ReportingTestData.Ct);

            Assert.Equal(KernelJson.Canonical(inMemory), KernelJson.Canonical(onPostgres));
        }

        var today = await new KeyFiguresService(pg.Catalog, pgScope).ReadAsync(new KeyFiguresRequest(), ReportingTestData.Ct);
        Assert.Equal((8390.50m, 670.08m, 1400.00m, 130.08m), (today.Cash!.Total, today.Receivables!.Open, today.Payables!.Open, today.Vat!.Payable));
    }
}

/// <summary>
/// A PostgreSQL 17 server of its own with <c>pg_stat_statements</c> loaded (as balance-projection BP19), so a test can
/// count the buffers every statement of the key figures read touched.
/// </summary>
public sealed class KeyFiguresStatsPostgres : IAsyncLifetime
{
    private PostgreSqlContainer? _container;

    public string ConnectionString => _container?.GetConnectionString() ?? throw PostgresFixture.Unavailable();

    public async ValueTask InitializeAsync()
    {
        if (PostgresFixture.SkipRequested)
        {
            return; // ConnectionString then skips the test (PostgresFixture.SkipVariable).
        }

        // Started and checked through its host port, as the shared server (#462).
        _container = await PostgresFixture.StartServerAsync(b => b
            .WithCommand("-c", "shared_preload_libraries=pg_stat_statements", "-c", "pg_stat_statements.track=all"));
    }

    public async Task<string> CreateDatabaseAsync()
    {
        var name = "k_" + Guid.NewGuid().ToString("N");
        await using (var connection = new NpgsqlConnection(ConnectionString))
        {
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand($"CREATE DATABASE \"{name}\"", connection);
            await command.ExecuteNonQueryAsync();
        }

        var builder = new NpgsqlConnectionStringBuilder(ConnectionString) { Database = name };
        await using (var connection = new NpgsqlConnection(builder.ConnectionString))
        {
            await connection.OpenAsync();
            await using var command = new NpgsqlCommand("CREATE EXTENSION IF NOT EXISTS pg_stat_statements", connection);
            await command.ExecuteNonQueryAsync();
        }

        return builder.ConnectionString;
    }

    public async ValueTask DisposeAsync()
    {
        if (_container is not null)
        {
            await _container.DisposeAsync();
        }
    }
}

/// <summary>
/// docs/specs/home-key-figures.md HK61 (#403), needs Docker: on PostgreSQL the key figures read over the large company
/// (<see cref="KeyFiguresVolume"/>, ten times the invoices, bank entries and postings) touches at most 1.5 × the
/// buffers of the read over the small one + 32 (balance-projection BP19's measure, <c>pg_stat_statements</c>).
/// Summing every line, scanning every open item or counting every bank entry grows about tenfold.
/// </summary>
public sealed class KeyFiguresReadCostPostgresTests(KeyFiguresStatsPostgres postgres) : IClassFixture<KeyFiguresStatsPostgres>
{
    private static async Task<object?> ScalarAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(ReportingTestData.Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        return await command.ExecuteScalarAsync(ReportingTestData.Ct);
    }

    private async Task<(string Db, PostgresKernel Kernel)> BooksAsync(int factor)
    {
        var db = await postgres.CreateDatabaseAsync();
        var kernel = await PostgresKernel.CreateAsync(db, AllModules(), new PostgresKernelOptions(), ReportingTestData.Ct);
        foreach (var command in KeyFiguresVolume.Commands(factor))
        {
            var result = await kernel.ExecuteAsync(Person(), CommandPlan.Of(command), ReportingTestData.Ct);
            Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())} must commit: {KernelJson.Canonical(result.Errors)}");
        }

        // Fresh statistics, so the planner picks its plans from what the tables hold (as BP19, review m1 of #303).
        await ScalarAsync(db, "VACUUM ANALYZE");
        return (db, kernel);
    }

    /// <summary>The buffers every statement of one key figures read touched, after one warm-up read.</summary>
    private static async Task<long> BuffersAsync(string db, PostgresKernel kernel)
    {
        var scope = new ReadScope(Tenant, Company, kernel, kernel.ReadModels, new ExplainService(kernel.Catalog, kernel)) { Today = KeyFiguresVolume.AsOf };
        Task<KeyFigures> Read() => new KeyFiguresService(kernel.Catalog, scope).ReadAsync(new KeyFiguresRequest(KeyFiguresVolume.AsOf), ReportingTestData.Ct);

        _ = await Read();
        await ScalarAsync(db, "SELECT pg_stat_statements_reset()");
        _ = await Read();
        var buffers = await ScalarAsync(db, """
            SELECT coalesce(sum(shared_blks_hit + shared_blks_read + local_blks_hit + local_blks_read + temp_blks_read + temp_blks_written), 0)::bigint
            FROM pg_stat_statements
            WHERE dbid = (SELECT oid FROM pg_database WHERE datname = current_database()) AND query NOT ILIKE '%pg_stat_statements%'
            """);
        return (long)buffers!;
    }

    [Fact]
    public async Task HK61_on_postgres_the_read_costs_the_same_over_ten_times_the_items_and_lines()
    {
        // [SCENARIO] HK61: buffers(large) ≤ 1.5 × buffers(small) + 32.
        var (smallDb, small) = await BooksAsync(1);
        await using var smallKernel = small;
        var (largeDb, large) = await BooksAsync(10);
        await using var largeKernel = large;

        var smallBuffers = await BuffersAsync(smallDb, small);
        var largeBuffers = await BuffersAsync(largeDb, large);

        Assert.True(
            largeBuffers <= (smallBuffers * 3 / 2) + 32,
            $"Key figures: {smallBuffers} buffers over the small company but {largeBuffers} over ten times the items and lines; a read that does not grow with them stays within 1.5 × + 32.");
    }
}
