using System.Diagnostics;
using System.Globalization;
using Npgsql;
using Spike.Harness;
using Spike.Model;
using Spike.Paths;
using Spike.Paths.OwnTables;
using Xunit.Abstractions;

namespace Spike.Tests;

/// <summary>Q5: the deferred balance trigger and the append-only ledger, written to directly, as a buggy kernel would.</summary>
[Collection("postgres")]
public class LedgerGuardTests(PostgresFixture pg, ITestOutputHelper output)
{
    private async Task<NpgsqlConnection> NewLedger(bool guards = true)
    {
        var conn = new NpgsqlConnection(await pg.Server.CreateDatabaseAsync("ledger"));
        await conn.OpenAsync();
        if (guards) await OwnTablesSchema.CreateAsync(conn, SeedData.Create(customers: 1, vendors: 1, items: 1, locations: 1), default);
        else await SharedSchema.CreateAsync(conn, SeedData.Create(customers: 1, vendors: 1, items: 1, locations: 1), default);
        return conn;
    }

    // Property: a transaction commits if and only if every journal entry it touches is new and ends
    // up with lines that sum to zero. Lines added to an entry an earlier transaction posted are
    // refused even when they cancel out. Lines arrive in random order, so an entry may be
    // unbalanced halfway through a transaction that still commits.
    [Theory]
    [InlineData(17)]
    [InlineData(18)]
    [InlineData(19)]
    [InlineData(20)]
    public async Task Random_writes_commit_exactly_when_every_entry_they_touch_balances(int seed)
    {
        await using var conn = await NewLedger();
        var rnd = new Random(seed);
        var committedLines = new Dictionary<long, int>();   // committed entry → its line count
        int committed = 0, refused = 0;
        for (var i = 0; i < 400; i++)
        {
            await using var tx = await conn.BeginTransactionAsync();
            var commandId = NewGuid(rnd);
            await Exec(conn, tx, "INSERT INTO command_log (command_id, kind) VALUES ($1, 'test')", commandId);

            // What the transaction does to each entry: (lines in the entry afterwards, their sum).
            var touched = new Dictionary<long, (int Lines, decimal Sum)>();
            var lines = new List<(long Entry, int LineNo, decimal Amount)>();
            for (var e = rnd.Next(0, 4); e > 0; e--)
            {
                var id = (long)(await Scalar(conn, tx, "INSERT INTO journal_entry (command_id, posting_date) VALUES ($1, '2026-10-31') RETURNING id", commandId))!;
                var amounts = rnd.Next(4) switch
                {
                    0 => [],                                    // no lines
                    1 => RandomAmounts(rnd, rnd.Next(1, 6)),    // almost always unbalanced
                    _ => Balanced(RandomAmounts(rnd, rnd.Next(1, 6))),
                };
                touched[id] = (amounts.Count, amounts.Sum());
                lines.AddRange(amounts.Select((a, n) => (id, n + 1, a)));
            }
            if (committedLines.Count > 0 && rnd.Next(3) == 0)
            {
                // Add lines to an entry an earlier transaction committed: a pair that cancels, or one line.
                var old = committedLines.Keys.ElementAt(rnd.Next(committedLines.Count));
                var amount = RandomAmount(rnd);
                List<decimal> added = rnd.Next(2) == 0 ? [amount, -amount] : [amount];
                touched[old] = (committedLines[old] + added.Count, added.Sum());
                lines.AddRange(added.Select((a, n) => (old, committedLines[old] + n + 1, a)));
            }
            var touchesPosted = touched.Keys.Any(committedLines.ContainsKey);
            var expectCommit = !touchesPosted && touched.Values.All(t => t.Lines > 0 && t.Sum == 0);
            bool didCommit;
            try
            {
                foreach (var (entry, lineNo, amount) in lines.OrderBy(_ => rnd.Next()))
                    await Exec(conn, tx, "INSERT INTO journal_line (entry_id, line_no, account, amount) VALUES ($1, $2, '1020', $3)", entry, lineNo, amount);
                await tx.CommitAsync();
                didCommit = true;
            }
            catch (PostgresException e) when (e is { SqlState: PostgresErrorCodes.CheckViolation, ConstraintName: OwnTablesSchema.BalancedConstraint }
                                                  or { SqlState: PostgresErrorCodes.RestrictViolation, ConstraintName: OwnTablesSchema.ClosedConstraint })
            {
                Assert.True(!touchesPosted || e.ConstraintName == OwnTablesSchema.ClosedConstraint, "lines on a posted entry must be refused as closed");
                didCommit = false;
            }
            Assert.True(expectCommit == didCommit, $"transaction {i}: expected {(expectCommit ? "commit" : "refusal")}, entries {string.Join(", ", touched.Select(t => $"{t.Key}: {t.Value}"))}");
            if (didCommit)
            {
                if (touched.Count > 0) committed++;   // a transaction that touches no entry proves nothing
                foreach (var (entry, t) in touched) committedLines[entry] = t.Lines;
            }
            else refused++;
        }
        output.WriteLine($"{committed} transactions committed, {refused} refused");
        Assert.True(committed > 50 && refused > 50, $"both outcomes must be exercised: {committed} committed, {refused} refused");

        await using var check = new NpgsqlCommand("SELECT count(*) FROM (SELECT entry_id FROM journal_line GROUP BY entry_id HAVING sum(amount) <> 0) x", conn);
        Assert.Equal(0L, (long)(await check.ExecuteScalarAsync())!);
    }

    // SET CONSTRAINTS ... IMMEDIATE runs the balance check early; lines added after it must not
    // slip through unchecked.
    [Theory]
    [InlineData(false, "SET CONSTRAINTS journal_entry_balanced IMMEDIATE", true)]   // check consumed mid-transaction, then one more line
    [InlineData(true, "SET CONSTRAINTS ALL IMMEDIATE", true)]                       // checked at the end of the insert, then one more line
    [InlineData(true, "SET CONSTRAINTS ALL IMMEDIATE", false)]                      // nothing added afterwards: commits
    public async Task Lines_added_after_an_early_balance_check_are_refused(bool immediateFirst, string setConstraints, bool addLineAfter)
    {
        await using var conn = await NewLedger();
        await using var tx = await conn.BeginTransactionAsync();
        var id = Guid.NewGuid();
        if (immediateFirst) await Exec(conn, tx, setConstraints);
        await Exec(conn, tx, "INSERT INTO command_log (command_id, kind) VALUES ($1, 'test')", id);
        var entry = (long)(await Scalar(conn, tx, """
            WITH e AS (INSERT INTO journal_entry (command_id, posting_date) VALUES ($1, '2026-10-31') RETURNING id)
            INSERT INTO journal_line (entry_id, line_no, account, amount) SELECT id, n, '1020', a FROM e, (VALUES (1, 100.00), (2, -100.00)) v(n, a)
            RETURNING entry_id
            """, id))!;
        if (!immediateFirst) await Exec(conn, tx, setConstraints);
        if (!addLineAfter)
        {
            await tx.CommitAsync();
            return;
        }
        var e = await Assert.ThrowsAsync<PostgresException>(() =>
            Exec(conn, tx, "INSERT INTO journal_line (entry_id, line_no, account, amount) VALUES ($1, 3, '1020', 5.00)", entry));
        Assert.Equal(OwnTablesSchema.ClosedConstraint, e.ConstraintName);
    }

    [Fact]
    public async Task An_entry_created_inside_a_savepoint_can_take_its_lines()
    {
        await using var conn = await NewLedger();
        await using var tx = await conn.BeginTransactionAsync();
        var id = Guid.NewGuid();
        await Exec(conn, tx, "INSERT INTO command_log (command_id, kind) VALUES ($1, 'test')", id);
        await tx.SaveAsync("command");
        var entry = (long)(await Scalar(conn, tx, "INSERT INTO journal_entry (command_id, posting_date) VALUES ($1, '2026-10-31') RETURNING id", id))!;
        await Exec(conn, tx, "INSERT INTO journal_line (entry_id, line_no, account, amount) VALUES ($1, 1, '1020', 7.00), ($1, 2, '1200', -7.00)", entry);
        await tx.ReleaseAsync("command");
        await tx.CommitAsync();
    }

    [Theory]
    [InlineData("UPDATE journal_line SET amount = 0")]
    [InlineData("UPDATE journal_entry SET posting_date = '2026-11-01'")]
    [InlineData("UPDATE event SET type = 'Other'")]
    [InlineData("DELETE FROM journal_line")]
    [InlineData("DELETE FROM journal_entry")]
    [InlineData("DELETE FROM event")]
    [InlineData("TRUNCATE journal_line")]
    [InlineData("TRUNCATE journal_entry CASCADE")]
    [InlineData("TRUNCATE event")]
    public async Task Ledger_tables_refuse_updates_and_deletes(string statement)
    {
        await using var conn = await NewLedger();
        await using (var tx = await conn.BeginTransactionAsync())
        {
            var id = Guid.NewGuid();
            await Exec(conn, tx, "INSERT INTO command_log (command_id, kind) VALUES ($1, 'test')", id);
            await Exec(conn, tx, "INSERT INTO event (stream_id, stream_version, type, data, command_id) VALUES ('test', 1, 'Test', '{}', $1)", id);
            await tx.CommitAsync();
        }
        var e = await Assert.ThrowsAsync<PostgresException>(() => Exec(conn, null, statement));
        Assert.Equal(PostgresErrorCodes.RestrictViolation, e.SqlState);
        await using var count = new NpgsqlCommand("SELECT (SELECT count(*) FROM journal_line) + (SELECT count(*) FROM event)", conn);
        Assert.Equal(3L, (long)(await count.ExecuteScalarAsync())!);   // the opening entry's 2 lines and the event
    }

    // Measurement, not a pass/fail target: the cost of the balance trigger on a commit like the
    // path's (one entry, 5 lines, one round trip, then COMMIT). Runs alternate so drift hits both.
    [Theory]
    [Trait("Category", "Load")]
    [InlineData(5, 4_000)]
    [InlineData(1_000, 400)]
    public async Task Balance_trigger_overhead_per_commit(int linesPerEntry, int commits)
    {
        await using var guarded = await NewLedger(guards: true);
        await using var plain = await NewLedger(guards: false);
        var times = new Dictionary<bool, List<double>> { [true] = [], [false] = [] };
        var rnd = new Random(3);
        for (var i = 0; i < commits; i++)
        {
            var useGuards = i % 2 == 0;
            var conn = useGuards ? guarded : plain;
            var amounts = Balanced(RandomAmounts(rnd, linesPerEntry - 1));
            var sw = Stopwatch.StartNew();
            await using (var tx = await conn.BeginTransactionAsync())
            {
                var id = Guid.NewGuid();
                await using var batch = new NpgsqlBatch(conn, tx);
                batch.BatchCommands.Add(Command("INSERT INTO command_log (command_id, kind) VALUES ($1, 'test')", id));
                batch.BatchCommands.Add(Command("""
                    WITH e AS (INSERT INTO journal_entry (command_id, posting_date) VALUES ($1, '2026-10-31') RETURNING id)
                    INSERT INTO journal_line (entry_id, line_no, account, amount)
                    SELECT e.id, l.n, '1020', l.a FROM e, unnest($2::numeric[]) WITH ORDINALITY AS l(a, n)
                    """, id, amounts.ToArray()));
                await batch.ExecuteNonQueryAsync();
                await tx.CommitAsync();
            }
            if (i >= commits / 10) times[useGuards].Add(sw.Elapsed.TotalMilliseconds);   // after warm-up
        }
        string Describe(List<double> t)
        {
            var s = t.Order().ToArray();
            return string.Create(CultureInfo.InvariantCulture, $"mean {s.Average():0.000} ms, p50 {Percentiles.Of(s, 50):0.000}, p95 {Percentiles.Of(s, 95):0.000}");
        }
        output.WriteLine($"{linesPerEntry} lines per entry, {commits} commits");
        output.WriteLine($"with balance and append-only triggers: {Describe(times[true])}");
        output.WriteLine($"without:                               {Describe(times[false])}");
        output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"overhead of the mean: {times[true].Average() - times[false].Average():0.000} ms per commit"));
    }

    private static List<decimal> RandomAmounts(Random rnd, int n) => Enumerable.Range(0, n).Select(_ => RandomAmount(rnd)).ToList();
    private static decimal RandomAmount(Random rnd) => Math.Round((decimal)(rnd.NextDouble() * 20_000 - 10_000), 2);
    private static List<decimal> Balanced(List<decimal> amounts) => [.. amounts, -amounts.Sum()];

    private static Guid NewGuid(Random rnd)
    {
        var b = new byte[16];
        rnd.NextBytes(b);
        return new Guid(b);
    }

    private static NpgsqlBatchCommand Command(string sql, params object[] args)
    {
        var c = new NpgsqlBatchCommand(sql);
        foreach (var a in args) c.Parameters.Add(new NpgsqlParameter { Value = a });
        return c;
    }

    private static async Task Exec(NpgsqlConnection conn, NpgsqlTransaction? tx, string sql, params object[] args)
    {
        await using var cmd = new NpgsqlCommand(sql, conn, tx);
        foreach (var a in args) cmd.Parameters.Add(new NpgsqlParameter { Value = a });
        await cmd.ExecuteNonQueryAsync();
    }

    private static async Task<object?> Scalar(NpgsqlConnection conn, NpgsqlTransaction tx, string sql, params object[] args)
    {
        await using var cmd = new NpgsqlCommand(sql, conn, tx);
        foreach (var a in args) cmd.Parameters.Add(new NpgsqlParameter { Value = a });
        return await cmd.ExecuteScalarAsync();
    }
}
