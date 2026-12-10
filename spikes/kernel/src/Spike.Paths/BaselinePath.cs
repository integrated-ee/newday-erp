using System.Diagnostics;
using Npgsql;
using Spike.Harness;
using Spike.Model;

namespace Spike.Paths;

/// <summary>
/// Reference path: one READ COMMITTED transaction per command with row locks, no events.
/// It proves the harness and gives the numbers the real paths are compared with.
/// </summary>
public sealed class BaselinePath : IPostingPath
{
    private const int MaxRetries = 10;
    private NpgsqlDataSource? _db;
    private string _connectionString = "";
    private SeedData? _seed;
    private RunContext _context = new(NoFaults.Instance, new PathMetrics());

    public string Name => "baseline";

    public async Task InitializeAsync(string connectionString, SeedData seed, RunContext context, CancellationToken ct)
    {
        _connectionString = connectionString;
        _seed = seed;
        _context = context;
        _db = NpgsqlDataSource.Create(connectionString);
        await using var conn = await _db.OpenConnectionAsync(ct).ConfigureAwait(false);
        await SharedSchema.CreateAsync(conn, seed, ct).ConfigureAwait(false);
    }

    public async Task<CommandOutcome> ExecuteAsync(Command command, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(command);
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return await ExecuteOnce(command, attempt, ct).ConfigureAwait(false);
            }
            catch (InjectedFaultException f)
            {
                return CommandOutcome.Failed(CommandOutcome.InjectedPrefix + f.Kind, attempt);
            }
            catch (PostgresException e) when (e.SqlState is PostgresErrorCodes.SerializationFailure or PostgresErrorCodes.DeadlockDetected && attempt < MaxRetries)
            {
                _context.Metrics.RecordRetry();
            }
            catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.CheckViolation)
            {
                return CommandOutcome.Failed("stock.insufficient", attempt);
            }
        }
    }

    private async Task<CommandOutcome> ExecuteOnce(Command command, int attempt, CancellationToken ct)
    {
        await using var conn = await _db!.OpenConnectionAsync(ct).ConfigureAwait(false);
        await using var tx = await conn.BeginTransactionAsync(ct).ConfigureAwait(false);

        var claimed = await Scalar(conn, tx, "INSERT INTO command_log (command_id, kind) VALUES ($1, $2) ON CONFLICT DO NOTHING RETURNING 1", ct,
            command.CommandId, command.Kind).ConfigureAwait(false);
        if (claimed is null) return CommandOutcome.Dup();

        var outcome = command switch
        {
            PostSalesInvoice c => await PostDocument(conn, tx, c.CommandId, c.Series, c.PostingDate, c.Currency,
                rate => Posting.SalesInvoice(c, rate), ct).ConfigureAwait(false),
            PostPurchaseInvoice c => await PostDocument(conn, tx, c.CommandId, c.Series, c.PostingDate, c.Currency,
                rate => Posting.PurchaseInvoice(c, rate), ct).ConfigureAwait(false),
            PostPayment c => await PostDocument(conn, tx, c.CommandId, null, c.PostingDate, c.Currency,
                rate => Posting.Payment(c, rate), ct).ConfigureAwait(false),
            UpdatePartyName c => await UpdateParty(conn, tx, c, ct).ConfigureAwait(false),
            PostShipment c => await Ship(conn, tx, c, ct).ConfigureAwait(false),
            RunCostAdjustment c => await AdjustCost(conn, tx, c, ct).ConfigureAwait(false),
            ImportExchangeRates c => await ImportRates(conn, tx, c, ct).ConfigureAwait(false),
            _ => throw new NotSupportedException(command.Kind),
        };
        if (outcome is not null) return outcome with { Retries = attempt };

        var replyLost = _context.Faults.Decide(FaultPoint.AtCommit, command.CommandId) == FaultKind.CommitReplyLost;
        if (replyLost) FaultActions.ArmCommitReplyLost(conn, _context);
        try
        {
            await tx.CommitAsync(ct).ConfigureAwait(false);
        }
        catch (NpgsqlException e) when (IsAmbiguousCommitFailure(e))
        {
            // The connection broke while COMMIT was in flight: it may or may not have committed.
            return CommandOutcome.Unknown(replyLost ? CommandOutcome.InjectedPrefix + FaultKind.CommitReplyLost : CommandOutcome.CommitOutcomeUnknown, attempt);
        }
        return CommandOutcome.Ok(attempt);
    }

    /// <summary>
    /// A COMMIT failure whose outcome the client cannot know: the connection was lost (I/O error),
    /// or the server ended the session (FATAL/PANIC, e.g. 57P01 on failover or
    /// pg_terminate_backend, possibly after "already committed locally"), or a connection-class
    /// error (08xxx). Other server errors at COMMIT are definite rollbacks.
    /// </summary>
    internal static bool IsAmbiguousCommitFailure(NpgsqlException e) => e is not PostgresException pg
        || pg.Severity is "FATAL" or "PANIC"
        || pg.SqlState.StartsWith("08", StringComparison.Ordinal)
        || pg.SqlState.StartsWith("57P", StringComparison.Ordinal);

    private async Task<CommandOutcome?> PostDocument(NpgsqlConnection conn, NpgsqlTransaction tx, Guid commandId, string? series,
        DateOnly postingDate, string currency, Func<decimal, IReadOnlyList<JournalLine>> post, CancellationToken ct)
    {
        var rate = await Rate(conn, tx, currency, postingDate, ct).ConfigureAwait(false);
        var lines = post(rate);
        long? number = null;
        if (series is not null)
        {
            number = (long)(await Scalar(conn, tx, "UPDATE number_series SET next_no = next_no + 1 WHERE code = $1 RETURNING next_no - 1", ct, series).ConfigureAwait(false))!;
            if (_context.Faults.Decide(FaultPoint.AfterNumberDrawn, commandId) is { } fault)
                await FaultActions.ApplyAsync(fault, conn, tx, _context, _connectionString, ct).ConfigureAwait(false);
        }
        await WriteEntry(conn, tx, commandId, series, number, postingDate, lines, ct).ConfigureAwait(false);
        return null;
    }

    private static async Task<CommandOutcome?> UpdateParty(NpgsqlConnection conn, NpgsqlTransaction tx, UpdatePartyName c, CancellationToken ct)
    {
        var updated = await Scalar(conn, tx, "UPDATE party SET name = $2, version = version + 1 WHERE id = $1 RETURNING 1", ct, c.PartyId, c.NewName).ConfigureAwait(false);
        return updated is null ? CommandOutcome.Failed("party.not-found") : null;
    }

    private async Task<CommandOutcome?> Ship(NpgsqlConnection conn, NpgsqlTransaction tx, PostShipment c, CancellationToken ct)
    {
        // FOR SHARE: a concurrent cost adjustment cannot revalue the stock between reading the cost
        // and shipping at it. Both lock the item first, then stock rows, so they cannot deadlock.
        var unitCost = (decimal)(await Scalar(conn, tx, "SELECT unit_cost FROM item WHERE id = $1 FOR SHARE", ct, c.ItemId).ConfigureAwait(false))!;
        var lines = Posting.Shipment(c, unitCost);
        var value = lines[0].Amount;
        var sw = Stopwatch.StartNew();
        var shipped = await Scalar(conn, tx,
            "UPDATE stock SET quantity = quantity - $3, value = value - $4 WHERE item_id = $1 AND location_id = $2 AND quantity >= $3 RETURNING 1",
            ct, c.ItemId, c.LocationId, c.Quantity, value).ConfigureAwait(false);
        _context.Metrics.HotRowStatementMs.Add(sw.Elapsed.TotalMilliseconds);
        if (shipped is null) return CommandOutcome.Failed("stock.insufficient");
        await WriteEntry(conn, tx, c.CommandId, null, null, c.PostingDate, lines, ct).ConfigureAwait(false);
        return null;
    }

    private async Task<CommandOutcome?> AdjustCost(NpgsqlConnection conn, NpgsqlTransaction tx, RunCostAdjustment c, CancellationToken ct)
    {
        await Scalar(conn, tx, "UPDATE item SET unit_cost = $2 WHERE id = $1 RETURNING 1", ct, c.ItemId, c.NewUnitCost).ConfigureAwait(false);

        // Lock the item's stock rows first (in a fixed order), so the values read are the ones revalued.
        var sw = Stopwatch.StartNew();
        var rows = new List<(Guid Location, decimal Quantity, decimal Value)>();
        await using (var cmd = new NpgsqlCommand("SELECT location_id, quantity, value FROM stock WHERE item_id = $1 ORDER BY location_id FOR UPDATE", conn, tx))
        {
            cmd.Parameters.Add(new NpgsqlParameter { Value = c.ItemId });
            await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await r.ReadAsync(ct).ConfigureAwait(false)) rows.Add((r.GetGuid(0), r.GetDecimal(1), r.GetDecimal(2)));
        }
        _context.Metrics.HotRowStatementMs.Add(sw.Elapsed.TotalMilliseconds);

        var (newValues, lines) = Posting.CostAdjustment(rows.Select(x => (x.Quantity, x.Value)).ToList(), c.NewUnitCost);
        await using (var batch = new NpgsqlBatch(conn, tx))
        {
            for (var i = 0; i < rows.Count; i++)
            {
                var b = new NpgsqlBatchCommand("UPDATE stock SET value = $3 WHERE item_id = $1 AND location_id = $2");
                foreach (var v in new object[] { c.ItemId, rows[i].Location, newValues[i] }) b.Parameters.Add(new NpgsqlParameter { Value = v });
                batch.BatchCommands.Add(b);
            }
            await batch.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }
        if (lines.Count > 0)
            await WriteEntry(conn, tx, c.CommandId, null, null, c.PostingDate, lines, ct).ConfigureAwait(false);
        return null;
    }

    private static async Task<CommandOutcome?> ImportRates(NpgsqlConnection conn, NpgsqlTransaction tx, ImportExchangeRates c, CancellationToken ct)
    {
        foreach (var (currency, rate) in c.Rates)
            await Scalar(conn, tx, "INSERT INTO exchange_rate VALUES ($1, $2, $3) ON CONFLICT (currency, rate_date) DO UPDATE SET rate = excluded.rate RETURNING 1",
                ct, currency, c.RateDate, rate).ConfigureAwait(false);
        return null;
    }

    private static async Task<decimal> Rate(NpgsqlConnection conn, NpgsqlTransaction tx, string currency, DateOnly date, CancellationToken ct)
    {
        if (currency == "EUR") return 1m;
        var rate = await Scalar(conn, tx, "SELECT rate FROM exchange_rate WHERE currency = $1 AND rate_date <= $2 ORDER BY rate_date DESC LIMIT 1", ct, currency, date).ConfigureAwait(false);
        return rate is decimal d ? d : throw new InvalidOperationException($"No rate for {currency}");
    }

    internal static async Task WriteEntry(NpgsqlConnection conn, NpgsqlTransaction tx, Guid commandId, string? series, long? number,
        DateOnly postingDate, IReadOnlyList<JournalLine> lines, CancellationToken ct)
    {
        var entryId = (long)(await Scalar(conn, tx, "INSERT INTO journal_entry (command_id, series, series_no, posting_date) VALUES ($1, $2, $3, $4) RETURNING id",
            ct, commandId, (object?)series ?? DBNull.Value, (object?)number ?? DBNull.Value, postingDate).ConfigureAwait(false))!;
        await using var batch = new NpgsqlBatch(conn, tx);
        for (var i = 0; i < lines.Count; i++)
        {
            var b = new NpgsqlBatchCommand("INSERT INTO journal_line VALUES ($1, $2, $3, $4, $5, $6)");
            foreach (var v in new object[] { entryId, i + 1, lines[i].Account, lines[i].Amount,
                         (object?)lines[i].Dimensions.Department ?? DBNull.Value, (object?)lines[i].Dimensions.Project ?? DBNull.Value })
                b.Parameters.Add(new NpgsqlParameter { Value = v });
            batch.BatchCommands.Add(b);
        }
        await batch.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    internal static async Task<object?> Scalar(NpgsqlConnection conn, NpgsqlTransaction tx, string sql, CancellationToken ct, params object[] args)
    {
        await using var cmd = new NpgsqlCommand(sql, conn, tx);
        foreach (var a in args) cmd.Parameters.Add(new NpgsqlParameter { Value = a });
        var result = await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false);
        return result is DBNull ? null : result;
    }

    public async Task<VerificationReport> VerifyAsync(RunLedger ledger, CancellationToken ct)
    {
        await using var conn = await _db!.OpenConnectionAsync(ct).ConfigureAwait(false);
        return new VerificationReport(await SqlChecks.RunAsync(conn, ledger, _seed!, ct).ConfigureAwait(false));
    }

    public async ValueTask DisposeAsync()
    {
        if (_db is not null) await _db.DisposeAsync().ConfigureAwait(false);
    }
}
