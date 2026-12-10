using Npgsql;
using Spike.Harness;
using Spike.Model;

namespace Spike.Paths.OwnTables;

/// <summary>Checks of what only the own-tables store has: events, outbox and the ledger guards.</summary>
internal static class OwnTablesChecks
{
    /// <summary>Ledger tables and a column each, for the UPDATE probe.</summary>
    public static readonly (string Table, string Column)[] LedgerTables = [("journal_entry", "posting_date"), ("journal_line", "amount"), ("event", "type")];

    public static Task<IReadOnlyList<Check>> RunAsync(NpgsqlConnection conn, CancellationToken ct) => RunAsync(conn, LedgerTables, ct);

    /// <summary>
    /// The same checks with another set of append-only tables to probe. They read events through a
    /// relation named <c>event</c> (stream_id, stream_version, type, data, command_id), which a path
    /// with its own event storage provides as a view.
    /// </summary>
    public static async Task<IReadOnlyList<Check>> RunAsync(NpgsqlConnection conn, IReadOnlyList<(string Table, string Column)> ledgerTables, CancellationToken ct)
    {
        var checks = new List<Check>();

        var withoutEvents = await Scalar(conn, """
            SELECT count(*) FROM command_log c
            WHERE c.kind NOT LIKE 'seed.%' AND NOT EXISTS (SELECT 1 FROM event e WHERE e.command_id = c.command_id)
            """, ct).ConfigureAwait(false);
        // Per command, the lines its events carry and the lines it posted must be the same multiset
        // (account, amount, dimensions).
        var lineMismatches = await Scalar(conn, """
            WITH carried AS (
                SELECT v.command_id, l->>'account' AS account, (l->>'amount')::numeric AS amount,
                       l->'dimensions'->>'department' AS dim1, l->'dimensions'->>'project' AS dim2
                FROM event v, jsonb_array_elements(coalesce(v.data->'lines', '[]')) l),
            posted AS (
                SELECT e.command_id, j.account, j.amount, j.dim1, j.dim2
                FROM journal_entry e JOIN journal_line j ON j.entry_id = e.id WHERE e.command_id <> $1)
            SELECT count(*) FROM ((SELECT * FROM carried EXCEPT ALL SELECT * FROM posted)
                                  UNION ALL (SELECT * FROM posted EXCEPT ALL SELECT * FROM carried)) x
            """, ct, SharedSchema.OpeningCommandId).ConfigureAwait(false);
        checks.Add(new("Every stored command appended its events, and they carry exactly the lines it posted",
            withoutEvents == 0 && lineMismatches == 0,
            $"{withoutEvents} stored commands without events, {lineMismatches} journal lines not matched by an event line (or the reverse)"));

        var invoices = await Scalar(conn, "SELECT count(*) FROM command_log WHERE kind = 'sales.post-invoice'", ct).ConfigureAwait(false);
        var outbox = await Scalar(conn, "SELECT count(*) FROM outbox", ct).ConfigureAwait(false);
        var outboxMatching = await Scalar(conn, """
            SELECT count(DISTINCT o.command_id) FROM outbox o JOIN command_log c USING (command_id) WHERE c.kind = 'sales.post-invoice'
            """, ct).ConfigureAwait(false);
        checks.Add(new("Outbox holds one message per committed sales invoice", outbox == invoices && outboxMatching == invoices,
            $"{invoices} sales invoices stored, {outbox} outbox rows, {outboxMatching} distinct invoices among them"));

        var refused = 0;
        foreach (var (table, column) in ledgerTables)
            foreach (var statement in new[] { $"UPDATE {table} SET {column} = {column} WHERE false", $"DELETE FROM {table} WHERE false", $"TRUNCATE {table} CASCADE" })
                if (await RefusedAsync(conn, [Sql.Command(statement)], ct).ConfigureAwait(false) is { SqlState: PostgresErrorCodes.RestrictViolation }) refused++;
        var attempted = ledgerTables.Count * 3;
        checks.Add(new("Ledger tables refuse UPDATE, DELETE and TRUNCATE", refused == attempted,
            $"{refused} of {attempted} attempts on {string.Join(", ", ledgerTables.Select(t => t.Table))} refused"));

        // An unbalanced entry and an entry without lines, each committed in its own transaction.
        var probe = Guid.NewGuid();
        var emptyProbe = Guid.NewGuid();
        var unbalanced = await RefusedAsync(conn, [
            Sql.Command("INSERT INTO command_log (command_id, kind) VALUES ($1, 'probe.unbalanced')", probe),
            Sql.Command("""
                WITH e AS (INSERT INTO journal_entry (command_id, posting_date) VALUES ($1, '2026-10-31') RETURNING id)
                INSERT INTO journal_line (entry_id, line_no, account, amount) SELECT id, n, $2, a FROM e, (VALUES (1, 100.00), (2, -99.99)) v(n, a)
                """, probe, Accounts.Bank),
        ], ct).ConfigureAwait(false);
        var empty = await RefusedAsync(conn, [
            Sql.Command("INSERT INTO command_log (command_id, kind) VALUES ($1, 'probe.empty')", emptyProbe),
            Sql.Command("INSERT INTO journal_entry (command_id, posting_date) VALUES ($1, '2026-10-31')", emptyProbe),
        ], ct).ConfigureAwait(false);
        bool ByTrigger(PostgresException? e) => e is { SqlState: PostgresErrorCodes.CheckViolation, ConstraintName: OwnTablesSchema.BalancedConstraint };
        checks.Add(new("Unbalanced and empty journal entries are refused at commit", ByTrigger(unbalanced) && ByTrigger(empty),
            $"unbalanced: {Describe(unbalanced)}; without lines: {Describe(empty)}"));
        return checks;
    }

    private static string Describe(PostgresException? e) => e is null ? "COMMITTED" : $"refused ({e.SqlState} {e.ConstraintName})";

    /// <summary>Runs the statements in a transaction and commits; returns the error, or null if it committed.</summary>
    private static async Task<PostgresException?> RefusedAsync(NpgsqlConnection conn, IReadOnlyList<NpgsqlBatchCommand> statements, CancellationToken ct)
    {
        await using var tx = await conn.BeginTransactionAsync(ct).ConfigureAwait(false);
        try
        {
            foreach (var s in statements)
            {
                await using var batch = new NpgsqlBatch(conn, tx);
                batch.BatchCommands.Add(s);
                await batch.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }
            await tx.CommitAsync(ct).ConfigureAwait(false);
            return null;
        }
        catch (PostgresException e)
        {
            return e;
        }
    }

    private static async Task<long> Scalar(NpgsqlConnection conn, string sql, CancellationToken ct, params object[] args)
    {
        await using var cmd = new NpgsqlCommand(sql, conn);
        foreach (var a in args) cmd.Parameters.Add(new NpgsqlParameter { Value = a });
        return (long)(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false))!;
    }
}
