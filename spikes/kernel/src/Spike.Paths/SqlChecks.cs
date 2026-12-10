using System.Globalization;
using Npgsql;
using Spike.Harness;
using Spike.Model;

namespace Spike.Paths;

/// <summary>
/// Invariant checks over <see cref="SharedSchema"/>, reused by every table-based path. They
/// compare the store with what the harness knows it sent and how each command ended
/// (<see cref="RunLedger"/>), so a path cannot pass by agreeing with itself.
/// </summary>
public static class SqlChecks
{
    /// <param name="stockValuedAtItemCost">
    /// False for a path that values stock by its own method (e.g. FIFO cost layers) and checks that
    /// itself; the check that stock is valued at the item's unit cost is then left out.
    /// </param>
    /// <param name="valueOnHandSql">A query for the value of stock on hand, when it is more than the sum of the stock rows' values.</param>
    public static async Task<IReadOnlyList<Check>> RunAsync(NpgsqlConnection conn, RunLedger ledger, SeedData seed, CancellationToken ct,
        bool stockValuedAtItemCost = true, string valueOnHandSql = "SELECT coalesce(sum(value), 0) FROM stock")
    {
        ArgumentNullException.ThrowIfNull(ledger);
        ArgumentNullException.ThrowIfNull(seed);
        var checks = new List<Check>();

        var unbalanced = await Scalar<long>(conn, "SELECT count(*) FROM (SELECT entry_id FROM journal_line GROUP BY entry_id HAVING sum(amount) <> 0) x", ct).ConfigureAwait(false);
        checks.Add(new("Every journal entry sums to zero", unbalanced == 0, $"{unbalanced} unbalanced entries"));

        var empty = await Scalar<long>(conn, "SELECT count(*) FROM journal_entry e WHERE NOT EXISTS (SELECT 1 FROM journal_line l WHERE l.entry_id = e.id)", ct).ConfigureAwait(false);
        checks.Add(new("No journal entry without lines", empty == 0, $"{empty} empty entries"));

        await foreach (var r in Rows(conn, """
            SELECT s.code, s.next_no, count(e.series_no), coalesce(min(e.series_no), 0), coalesce(max(e.series_no), 0), count(DISTINCT e.series_no)
            FROM number_series s LEFT JOIN journal_entry e ON e.series = s.code
            GROUP BY s.code, s.next_no ORDER BY s.code
            """, ct).ConfigureAwait(false))
        {
            var (code, next, count, min, max, distinct) = (r.GetString(0), r.GetInt64(1), r.GetInt64(2), r.GetInt64(3), r.GetInt64(4), r.GetInt64(5));
            var ok = distinct == count && (count == 0 || (min == 1 && max == count)) && next == count + 1;
            checks.Add(new($"Series {code} gapless (uniqueness is also a UNIQUE constraint)", ok, $"{count} numbers, range {min}..{max}, {distinct} distinct, next {next}"));
        }

        // What the store holds, per command.
        var logged = new HashSet<Guid>();
        // Commands the system issues itself (seed, background workers) are not the harness's to check.
        await foreach (var r in Rows(conn, "SELECT command_id FROM command_log WHERE kind NOT LIKE 'seed.%' AND kind NOT LIKE 'worker.%'", ct).ConfigureAwait(false))
            logged.Add(r.GetGuid(0));
        var entries = new Dictionary<Guid, List<(string? Series, long? Number)>>();
        await foreach (var r in Rows(conn, $"SELECT command_id, series, series_no FROM journal_entry WHERE command_id <> '{SharedSchema.OpeningCommandId}'", ct).ConfigureAwait(false))
        {
            var id = r.GetGuid(0);
            if (!entries.TryGetValue(id, out var list)) entries[id] = list = [];
            list.Add((r.IsDBNull(1) ? null : r.GetString(1), r.IsDBNull(2) ? null : r.GetInt64(2)));
        }
        IReadOnlyList<(string? Series, long? Number)> EntriesOf(Guid id) => entries.TryGetValue(id, out var l) ? l : [];

        // An unknown outcome counts as committed iff the store logged the command.
        bool Committed(CommandRecord r) => r.Status == CommandStatus.Committed || (r.Status == CommandStatus.Unknown && logged.Contains(r.Command.CommandId));
        var committed = ledger.Commands.Values.Where(Committed).ToList();
        var notCommitted = ledger.Commands.Values.Where(r => !Committed(r)).ToList();
        var committedIds = committed.Select(r => r.Command.CommandId).ToHashSet();
        var unknown = ledger.With(CommandStatus.Unknown).ToList();

        var missing = committed.Count(r => !logged.Contains(r.Command.CommandId));
        var phantom = logged.Count(id => !committedIds.Contains(id));
        checks.Add(new("Committed commands stored exactly once", missing == 0 && phantom == 0,
            $"{logged.Count} stored, {committed.Count} committed ({unknown.Count(Committed)} of {unknown.Count} unknown outcomes found in the store), {missing} missing, {phantom} not reported committed"));

        // Exactly the expected journal entries per committed command: catches lost and doubled postings,
        // which keep every entry balanced and every series gapless.
        int tooFew = 0, tooMany = 0, wrongSeries = 0;
        var examples = new List<string>();
        foreach (var r in committed)
        {
            var e = EntriesOf(r.Command.CommandId);
            var (min, max) = Expectations.JournalEntries(r.Command);
            var series = Expectations.Series(r.Command);
            if (e.Count < min) tooFew++;
            if (e.Count > max) tooMany++;
            var badSeries = e.Count(x => x.Series != series || (series is null ? x.Number is not null : x.Number is null));
            wrongSeries += badSeries;
            if ((e.Count < min || e.Count > max || badSeries > 0) && examples.Count < 3)
                examples.Add($"{r.Command.Kind} {r.Command.CommandId}: {e.Count} entries");
        }
        checks.Add(new("Each committed command posted exactly its journal entries", tooFew + tooMany + wrongSeries == 0,
            $"{committed.Count} committed: {tooFew} with entries missing, {tooMany} with extra entries, {wrongSeries} entries with a wrong or missing series number"
            + (examples.Count > 0 ? " — e.g. " + string.Join("; ", examples) : "")));

        // Failed commands, and first attempts that hit an injected pre-commit fault, must leave no trace:
        // a failed command has nothing in the store; a command that failed once and committed on
        // resubmit has exactly one commit's entries.
        var failedLogged = notCommitted.Count(r => logged.Contains(r.Command.CommandId));
        var failedWithEntries = notCommitted.Count(r => EntriesOf(r.Command.CommandId).Count > 0);
        var injected = ledger.Commands.Values.Where(r => r.PreCommitFaultInjected).ToList();
        var injectedTrace = injected.Count(r => Committed(r)
            ? EntriesOf(r.Command.CommandId).Count != Expectations.JournalEntries(r.Command).Max
            : EntriesOf(r.Command.CommandId).Count > 0);
        checks.Add(new("Failed commands and injected failures left no trace", failedLogged + failedWithEntries + injectedTrace == 0,
            $"{notCommitted.Count} not committed: {failedLogged} logged anyway, {failedWithEntries} with entries; "
            + $"{injected.Count} hit an injected pre-commit fault: {injectedTrace} with other than one commit's entries"));

        // Stock: quantities must equal opening minus committed shipments plus committed receipts, and a
        // shipment may only be refused when stock was short. Where nothing was received, the final
        // quantity is a lower bound on the quantity at the time of any refusal; where something was,
        // a refusal cannot be judged from the final stock and is not.
        var stock = new Dictionary<(Guid Item, Guid Location), (decimal Quantity, decimal Value)>();
        await foreach (var r in Rows(conn, "SELECT item_id, location_id, quantity, value FROM stock", ct).ConfigureAwait(false))
            stock[(r.GetGuid(0), r.GetGuid(1))] = (r.GetDecimal(2), r.GetDecimal(3));
        var shipments = committed.Select(r => r.Command).OfType<PostShipment>().GroupBy(s => (s.ItemId, s.LocationId))
            .ToDictionary(g => g.Key, g => (Quantity: g.Sum(s => s.Quantity), Count: g.Count()));
        var receipts = committed.Select(r => r.Command).OfType<PostReceipt>().GroupBy(s => (s.ItemId, s.LocationId))
            .ToDictionary(g => g.Key, g => g.Sum(s => s.Quantity));
        var quantityMismatches = stock.Count(s => s.Value.Quantity
            != seed.OpeningQuantity(s.Key.Item) - shipments.GetValueOrDefault(s.Key).Quantity + receipts.GetValueOrDefault(s.Key));
        checks.Add(new("Stock quantity = opening − committed shipments + committed receipts", quantityMismatches == 0,
            string.Create(CultureInfo.InvariantCulture,
                $"{stock.Count} item/location rows, {shipments.Values.Sum(s => s.Quantity):0} units shipped, {receipts.Values.Sum():0} received, {quantityMismatches} rows differ")));

        var refused = notCommitted.Where(r => r.Command is PostShipment && r.Attempts[^1].ErrorCode == "stock.insufficient")
            .Select(r => (PostShipment)r.Command).ToList();
        var judged = refused.Where(s => !receipts.ContainsKey((s.ItemId, s.LocationId))).ToList();
        var wrongful = judged.Count(s => stock.GetValueOrDefault((s.ItemId, s.LocationId)).Quantity >= s.Quantity);
        checks.Add(new("Shipments refused only when stock was short", wrongful == 0,
            $"{refused.Count} refused for insufficient stock, {judged.Count} where nothing was received, {wrongful} of them while enough was left "
            + "(sees only refusals the final stock would still have covered)"));

        // Costing: each item's unit cost is the last committed cost adjustment's (adjustments of one
        // item come from one writer, so their sequence is their commit order), and stock is valued
        // at that cost — exact after a revaluation, then off by at most half a cent per shipment
        // rounding. A shipment valued at a cost replaced while it ran breaks this; the inventory
        // account check cannot see it, because posting and stock move by the same wrong amount.
        var unitCost = new Dictionary<Guid, decimal>();
        await foreach (var r in Rows(conn, "SELECT id, unit_cost FROM item", ct).ConfigureAwait(false))
            unitCost[r.GetGuid(0)] = r.GetDecimal(1);
        var expectedCost = seed.Items.ToDictionary(i => i.Id, i => i.UnitCost);
        foreach (var last in committed.Where(r => r.Command is RunCostAdjustment)
                     .GroupBy(r => ((RunCostAdjustment)r.Command).ItemId).Select(g => g.MaxBy(r => r.Sequence)!))
            expectedCost[((RunCostAdjustment)last.Command).ItemId] = ((RunCostAdjustment)last.Command).NewUnitCost;
        var costMismatches = unitCost.Count(c => c.Value != expectedCost.GetValueOrDefault(c.Key));
        checks.Add(new("Item unit cost = last committed cost adjustment", costMismatches == 0,
            $"{unitCost.Count} items, {expectedCost.Count(c => seed.Items.Single(i => i.Id == c.Key).UnitCost != c.Value)} adjusted, {costMismatches} differ"));

        if (stockValuedAtItemCost)
        {
            var misvalued = stock.Count(s => Math.Abs(s.Value.Value - s.Value.Quantity * unitCost.GetValueOrDefault(s.Key.Item))
                                             > 0.005m * (shipments.GetValueOrDefault(s.Key).Count + 1));
            checks.Add(new("Stock valued at the item's current unit cost (within rounding)", misvalued == 0,
                $"{stock.Count} item/location rows, {misvalued} off by more than half a cent per shipment"));
        }

        // Master data: every committed rename bumps the party's version exactly once.
        var renames = committed.Select(r => r.Command).OfType<UpdatePartyName>().GroupBy(u => u.PartyId).ToDictionary(g => g.Key, g => g.Count());
        var versionMismatches = 0;
        await foreach (var r in Rows(conn, "SELECT id, version FROM party", ct).ConfigureAwait(false))
            if (r.GetInt32(1) != 1 + renames.GetValueOrDefault(r.GetGuid(0))) versionMismatches++;
        checks.Add(new("Party versions = 1 + committed renames", versionMismatches == 0,
            $"{renames.Values.Sum()} renames committed, {versionMismatches} parties differ"));

        var negative = await Scalar<long>(conn, "SELECT count(*) FROM stock WHERE quantity < 0", ct).ConfigureAwait(false);
        checks.Add(new("Stock never negative (also a CHECK constraint)", negative == 0, $"{negative} negative rows"));

        var inventoryAccount = await Scalar<decimal>(conn, $"SELECT coalesce(sum(amount), 0) FROM journal_line WHERE account = '{Accounts.Inventory}'", ct).ConfigureAwait(false);
        var stockValue = await Scalar<decimal>(conn, valueOnHandSql, ct).ConfigureAwait(false);
        var adjustments = committed.Count(r => r.Command is RunCostAdjustment && EntriesOf(r.Command.CommandId).Count > 0);
        checks.Add(new("Inventory account = stock value", inventoryAccount == stockValue,
            string.Create(CultureInfo.InvariantCulture, $"account {inventoryAccount:0.00}, stock {stockValue:0.00}; {adjustments} cost adjustments posted a revaluation")));

        // Receipts: the goods-received-not-invoiced account holds exactly the committed receipts at their purchase cost.
        var grni = await Scalar<decimal>(conn, $"SELECT coalesce(sum(amount), 0) FROM journal_line WHERE account = '{Accounts.GoodsReceivedNotInvoiced}'", ct).ConfigureAwait(false);
        var receivedValue = committed.Select(r => r.Command).OfType<PostReceipt>().Sum(r => Posting.Round(r.Quantity * r.UnitCost));
        checks.Add(new("Goods received not invoiced = committed receipts at purchase cost", grni == -receivedValue,
            string.Create(CultureInfo.InvariantCulture, $"account {grni:0.00}, {committed.Count(r => r.Command is PostReceipt)} receipts worth {receivedValue:0.00}")));

        return checks;
    }

    private static async IAsyncEnumerable<NpgsqlDataReader> Rows(NpgsqlConnection conn, string sql,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(sql, conn);
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false)) yield return r;
    }

    private static async Task<T> Scalar<T>(NpgsqlConnection conn, string sql, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(sql, conn);
        return (T)(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false))!;
    }
}
