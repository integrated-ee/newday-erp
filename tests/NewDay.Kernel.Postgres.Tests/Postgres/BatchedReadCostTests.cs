using Npgsql;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// #786: the existing rows a plan folds are loaded together, so the number of single-stream reads (one round trip each) a
/// plan makes does not grow with the rows its event keys, neither when simulating nor when executing. Counted in
/// pg_stat_statements on a server of its own.
/// </summary>
public sealed class BatchedReadCostTests(StatementStatsPostgres postgres) : IClassFixture<StatementStatsPostgres>
{
    private const int Few = 2;
    private const int Many = 20;

    private static readonly string[] Keys = [.. Enumerable.Range(0, Many).Select(i => FormattableString.Invariant($"row-{i:D2}"))];

    private static Allocate AllocateTo(int rows) => new(Guid.NewGuid(), [.. Keys.Take(rows).Select(k => new ToyShare(k, 1m))]);

    private static async Task<T> QueryAsync<T>(string connectionString, string sql, Func<NpgsqlDataReader, Task<T>> read)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        return await read(reader);
    }

    /// <summary>How often the single-stream read ran in the database since the last reset, whatever its line breaks.</summary>
    private static Task<long> SingleStreamReadsAsync(string connectionString) => QueryAsync(
        connectionString,
        """
        SELECT coalesce(sum(calls), 0)::bigint
        FROM pg_stat_statements
        WHERE dbid = (SELECT oid FROM pg_database WHERE datname = current_database())
          AND btrim(regexp_replace(query, '\s+', ' ', 'g')) LIKE 'SELECT version, state::text FROM stream WHERE category = $1 AND key = $2%'
        """,
        async reader =>
        {
            Assert.True(await reader.ReadAsync(Ct));
            return reader.GetInt64(0);
        });

    /// <summary>Every statement on the stream table since the last reset with its calls, for the failure message.</summary>
    private static Task<string> StreamStatementsAsync(string connectionString) => QueryAsync(
        connectionString,
        """
        SELECT calls, btrim(regexp_replace(query, '\s+', ' ', 'g'))
        FROM pg_stat_statements
        WHERE dbid = (SELECT oid FROM pg_database WHERE datname = current_database())
          AND query ILIKE '%stream%' AND query NOT ILIKE '%pg_stat_statements%'
        ORDER BY calls DESC, query
        """,
        async reader =>
        {
            var lines = new List<string>();
            while (await reader.ReadAsync(Ct))
            {
                lines.Add(FormattableString.Invariant($"  {reader.GetInt64(0)} x {reader.GetString(1)}"));
            }

            return string.Join("\n", lines);
        });

    /// <summary>The single-stream reads of <paramref name="run"/> alone, and every statement on the stream table it ran.</summary>
    private static async Task<(long Reads, string Statements)> MeasureAsync(string connectionString, Func<Task> run)
    {
        _ = await QueryAsync(connectionString, "SELECT pg_stat_statements_reset()", _ => Task.FromResult(true));
        await run();
        return (await SingleStreamReadsAsync(connectionString), await StreamStatementsAsync(connectionString));
    }

    [Theory]
    [InlineData(ExecutionMode.Simulate)]
    [InlineData(ExecutionMode.Execute)]
    public async Task B1_the_single_stream_reads_of_a_plan_do_not_grow_with_the_existing_rows_its_event_keys(ExecutionMode mode)
    {
        // [SCENARIO] #786 B1: one event keys 2, then 20 existing rows (keys from the event alone). One read per row would
        // make at least 18 more single-stream reads for the larger plan.
        var db = await postgres.CreateDatabaseAsync();
        await using var kernel = await PostgresKernel.CreateAsync(db, [new ToySplitModule()], null, Ct);

        // The rows exist, and the kernel's first-use work and both paths have run once before anything is counted.
        await kernel.GivenAsync(AllocateTo(Many));
        Assert.True((await kernel.SimulateAsync(Ctx, CommandPlan.Of(AllocateTo(Many)), Ct)).Succeeded);

        async Task RunAsync(int rows)
        {
            var plan = CommandPlan.Of(AllocateTo(rows));
            var result = mode == ExecutionMode.Execute ? await kernel.ExecuteAsync(Ctx, plan, Ct) : await kernel.SimulateAsync(Ctx, plan, Ct);
            Assert.True(result.Succeeded, Canon.Json(result.Errors));
            Assert.Equal(mode == ExecutionMode.Execute, result.Committed);
            Assert.Equal(rows, Assert.IsType<Allocated>(Assert.Single(result.Events).Event).Shares.Count);
        }

        var few = await MeasureAsync(db, () => RunAsync(Few));
        var many = await MeasureAsync(db, () => RunAsync(Many));

        // Control, so a changed query text cannot make the count silently zero: a handler's own read of one row is a
        // single-stream read, and it is counted.
        var control = await MeasureAsync(db, async () =>
        {
            var check = await kernel.SimulateAsync(Ctx, CommandPlan.Of(new CheckTotal(Guid.NewGuid(), Keys[0])), Ct);
            Assert.True(Assert.IsType<TotalChecked>(Assert.Single(check.Events).Event).Total > 0m, "The control must read an existing row.");
        });
        Assert.True(control.Reads >= 1, "The count finds no single-stream read in a plan whose handler reads one row; its statements on stream were:\n" + control.Statements);

        Assert.True(
            many.Reads <= few.Reads,
            $"{mode}: {few.Reads} single-stream reads for {Few} existing rows but {many.Reads} for {Many}.\nWith {Few} rows:\n{few.Statements}\nWith {Many} rows:\n{many.Statements}");

        // Loaded together, still folded one by one: every row holds its own total.
        var executed = mode == ExecutionMode.Execute;
        foreach (var (key, index) in Keys.Select((k, i) => (k, i)))
        {
            var allocations = 1 + (executed ? 1 : 0) + (executed && index < Few ? 1 : 0);
            Assert.Equal(new StreamSnapshot(new ToySplitTotal(allocations, allocations), allocations), await kernel.LoadAsync(ToySplitModule.Total(key), Ct));
        }
    }
}
