using System.Data;
using Npgsql;
using NpgsqlTypes;

namespace NewDay.Kernel.Postgres;

/// <summary>
/// The balance projection on the PostgreSQL kernel (spec docs/specs/balance-projection.md, #303, ADR 0029): table
/// <c>account_period_balance</c>, kept in the commit of every posting (<see cref="JournalStore.AddToBalances"/>), the
/// balance reads that total whole months from it and read journal lines only for the partial months at the ends of a
/// range, each in one statement (one snapshot), and the G/L detail page along <c>journal_line_by_account</c>.
/// </summary>
public sealed partial class PostgresKernel
{
    /// <summary>The columns of a G/L detail line, from <c>journal_entry e</c> and <c>journal_line m</c> (see <see cref="ReadLineRowsAsync"/>).</summary>
    private const string LineColumns = """
        e.id, m.line_no, e.posting_date, e.document_no, e.description, e.committed_at, m.account, m.amount, e.currency, e.currency_decimals,
        m.global_dim_1, m.global_dim_2, m.global_dim_3, m.global_dim_4, m.dimension_set_id, m.ledger, m.vat_date,
        m.source_amount, m.source_currency, m.source_decimals, m.description, m.party_kind, m.party_id, m.stock_item, m.stock_location,
        m.cost_object_kind, m.cost_object_id, m.earlier_sale, e.closing
        """;

    /// <summary>Rows of <c>journal_line_by_account x</c> that no primary-ledger journal line has.</summary>
    private const string StrayIndexRow = """
        NOT EXISTS (
            SELECT 1 FROM journal_line l JOIN journal_entry e ON e.id = l.entry_id
            WHERE l.entry_id = x.entry_id AND l.line_no = x.line_no AND l.ledger IS NULL
              AND e.company = x.company AND l.account = x.account AND e.posting_date = x.posting_date)
        """;

    /// <summary>
    /// Rebuilds what the kernel derives from the journal lines for balances and the G/L detail (ADR 0029 item 8): the
    /// balance projection (table <c>account_period_balance</c>), where every row becomes the sum of the primary-ledger
    /// lines with its key and rows no line has go; and the G/L detail's keyset index (<c>journal_line_by_account</c>), which
    /// gets a row for every primary-ledger line that lacks one and loses the rows no such line has. Locks the projection
    /// against writers while it runs, so commits wait; run it as a deployment step, like <see cref="RebuildProjectionsAsync"/>,
    /// and after migrating a database that kernels of the release before wrote to while it migrated. Removing index rows
    /// needs the role that owns the kernel's tables (the index is append-only for every other role).
    /// </summary>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <returns>The number of projection rows written.</returns>
    /// <exception cref="PostgresException">
    /// The index has rows no line has and the role may not lift its append-only trigger (SQLSTATE 42501): run the rebuild
    /// as the owner of the kernel's tables.
    /// </exception>
    public async Task<int> RebuildAccountBalancesAsync(CancellationToken cancellationToken = default)
    {
        await EnsureMigratedAsync(cancellationToken).ConfigureAwait(false);
        await using var connection = await _db.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken).ConfigureAwait(false);

        // Rows no line has (only a hand change makes them) go with the append-only trigger lifted inside this transaction
        // only (other sessions never see it off). The index table is locked before the projection, so a commit that has
        // written index rows finishes first instead of waiting on the projection behind this rebuild (no deadlock).
        if ((long)(await Sql.ScalarAsync(connection, transaction, "SELECT count(*) FROM journal_line_by_account x WHERE " + StrayIndexRow, cancellationToken).ConfigureAwait(false))! > 0)
        {
            await Sql.ExecuteAsync(connection, transaction, "ALTER TABLE journal_line_by_account DISABLE TRIGGER journal_line_by_account_append_only", cancellationToken).ConfigureAwait(false);
            await Sql.ExecuteAsync(connection, transaction, "DELETE FROM journal_line_by_account x WHERE " + StrayIndexRow, cancellationToken).ConfigureAwait(false);
            await Sql.ExecuteAsync(connection, transaction, "ALTER TABLE journal_line_by_account ENABLE TRIGGER journal_line_by_account_append_only", cancellationToken).ConfigureAwait(false);
        }

        // EXCLUSIVE waits for every commit that has written rows (each holds ROW EXCLUSIVE until it ends) and makes later
        // ones wait at their projection write, which follows their journal writes: the lines read below are then exactly
        // those whose rows were written, and a commit still in flight adds its own lines to the rebuilt rows after this
        // commits. Index rows are written with their lines, so the lines a statement sees have theirs (or lack them for good).
        // Lock account_cost_object_balance before account_period_balance (same order as commits) so rebuild never deadlocks.
        await Sql.ExecuteAsync(connection, transaction, "LOCK TABLE account_cost_object_balance IN EXCLUSIVE MODE", cancellationToken).ConfigureAwait(false);
        await Sql.ExecuteAsync(connection, transaction, "LOCK TABLE account_period_balance IN EXCLUSIVE MODE", cancellationToken).ConfigureAwait(false);
        await Sql.ExecuteAsync(
            connection,
            transaction,
            """
            INSERT INTO journal_line_by_account (company, account, posting_date, entry_id, line_no)
            SELECT e.company, l.account, e.posting_date, l.entry_id, l.line_no
            FROM journal_line l JOIN journal_entry e ON e.id = l.entry_id
            WHERE l.ledger IS NULL
            ORDER BY e.company, l.account COLLATE "C", e.posting_date, l.entry_id, l.line_no
            ON CONFLICT DO NOTHING
            """,
            cancellationToken).ConfigureAwait(false);
        await Sql.ExecuteAsync(connection, transaction, "DELETE FROM account_cost_object_balance", cancellationToken).ConfigureAwait(false);
        await Sql.ExecuteAsync(
            connection,
            transaction,
            """
            INSERT INTO account_cost_object_balance (company, account, referenced, unreferenced)
            SELECT e.company, l.account,
                   coalesce(sum(l.amount) FILTER (WHERE l.cost_object_kind IS NOT NULL), 0),
                   coalesce(sum(l.amount) FILTER (WHERE l.cost_object_kind IS NULL), 0)
            FROM journal_line l JOIN journal_entry e ON e.id = l.entry_id
            WHERE l.ledger IS NULL
            GROUP BY e.company, l.account
            """,
            cancellationToken).ConfigureAwait(false);
        await Sql.ExecuteAsync(connection, transaction, "DELETE FROM account_period_balance", cancellationToken).ConfigureAwait(false);
        await using var insert = Sql.Statement(
            connection,
            transaction,
            """
            INSERT INTO account_period_balance (company, account, period, global_dim_1, global_dim_2, global_dim_3, global_dim_4, closing, debit, credit)
            SELECT e.company, l.account, date_trunc('month', e.posting_date)::date, l.global_dim_1, l.global_dim_2, l.global_dim_3, l.global_dim_4, e.closing,
                   coalesce(sum(l.amount) FILTER (WHERE l.amount > 0), 0), coalesce(-sum(l.amount) FILTER (WHERE l.amount < 0), 0)
            FROM journal_line l JOIN journal_entry e ON e.id = l.entry_id
            WHERE l.ledger IS NULL
            GROUP BY e.company, l.account, date_trunc('month', e.posting_date)::date, l.global_dim_1, l.global_dim_2, l.global_dim_3, l.global_dim_4, e.closing
            """);
        var written = await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return written;
    }

    /// <inheritdoc />
    /// <remarks>One indexed range of <c>account_period_balance</c>. A database holds one tenant, so <paramref name="tenant"/> does not filter.</remarks>
    public async Task<IReadOnlyList<PeriodBalance>> ReadPeriodBalancesAsync(TenantId tenant, CompanyId company, PeriodBalanceQuery query, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (new JournalLineQuery(Dimensions: query.Dimensions).SlotValues() is not { } slots || query.Accounts is { Count: 0 })
        {
            return [];
        }

        await EnsureMigratedAsync(cancellationToken).ConfigureAwait(false);
        var args = new SqlArgs();
        var conditions = new List<string> { "b.company = " + args.Add(company.Value, NpgsqlDbType.Uuid) };
        if (query.Accounts is { } accounts)
        {
            conditions.Add($"b.account = ANY({args.Add(accounts.ToArray(), NpgsqlDbType.Array | NpgsqlDbType.Text)})");
        }

        conditions.AddRange(Filters(args, "b", slots));
        if (query.FromPeriod is { } from)
        {
            conditions.Add("b.period >= " + args.Add(from, NpgsqlDbType.Date));
        }

        if (query.ToPeriod is { } to)
        {
            conditions.Add("b.period <= " + args.Add(to, NpgsqlDbType.Date));
        }

        conditions.Add(Closing("b", query.ClosingEntries));
        await using var connection = await _db.OpenConnectionAsync(cancellationToken).ConfigureAwait(false);
        await using var command = args.Statement(
            connection,
            null,
            $"""
            SELECT b.account, b.period, b.global_dim_1, b.global_dim_2, b.global_dim_3, b.global_dim_4, b.debit, b.credit, b.closing
            FROM account_period_balance b
            WHERE {string.Join(" AND ", conditions)}
            ORDER BY b.account, b.period, b.global_dim_1 NULLS FIRST, b.global_dim_2 NULLS FIRST, b.global_dim_3 NULLS FIRST, b.global_dim_4 NULLS FIRST, b.closing
            """);
        var rows = new List<PeriodBalance>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            rows.Add(new PeriodBalance(
                reader.GetString(0),
                reader.GetFieldValue<DateOnly>(1),
                TextOrNull(reader, 2),
                TextOrNull(reader, 3),
                TextOrNull(reader, 4),
                TextOrNull(reader, 5),
                reader.GetDecimal(6),
                reader.GetDecimal(7),
                reader.GetBoolean(8)));
        }

        return rows;
    }

    /// <summary>
    /// The totals per account of the lines that match <paramref name="query"/>, in one statement (one snapshot): the
    /// projection's rows of the whole months, less the lines of those months committed after
    /// <see cref="JournalLineQuery.KnownAt"/>, plus the lines of the partial months at the ends of the range. Lines are
    /// found by their entries (posting date, or commit time) and then by the entry's primary key, so a partial month costs
    /// the lines of its own entries however long the history is.
    /// </summary>
    private static async Task<IReadOnlyList<JournalAccountTotals>> SummarizeJournalAsync(
        NpgsqlConnection connection, NpgsqlTransaction? transaction, CompanyId company, JournalLineQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (query.SlotValues() is not { } slots || query.Accounts is { Count: 0 } || MonthSplit.Of(query.From, query.To) is not { } split)
        {
            return [];
        }

        var args = new SqlArgs();
        var companyIs = args.Add(company.Value, NpgsqlDbType.Uuid);
        var knownAt = query.KnownAt is { } at ? args.Add(at.ToUniversalTime(), NpgsqlDbType.TimestampTz) : null;
        var accounts = query.Accounts is { } wanted ? args.Add(wanted.ToArray(), NpgsqlDbType.Array | NpgsqlDbType.Text) : null;
        var lineFilter = string.Join(" AND ", ["m.ledger IS NULL", .. accounts is null ? [] : new[] { $"m.account = ANY({accounts})" }, .. Filters(args, "m", slots), Side(query.Side)]);

        // The lines of the entries that pass the entry conditions. OFFSET 0 keeps the line filters out of the line scan, so
        // an entry's lines are read by its primary key, never through journal_line (account), which spans the account's
        // whole history.
        string Lines(bool takeOut, IEnumerable<string> entryConditions) => $"""
            SELECT m.account, {Sides(takeOut)}, {(takeOut ? 0 : 1)} AS lines, false AS zero
            FROM journal_entry e
            CROSS JOIN LATERAL (SELECT l.account, l.amount, l.ledger, l.global_dim_1, l.global_dim_2, l.global_dim_3, l.global_dim_4
                                FROM journal_line l WHERE l.entry_id = e.id OFFSET 0) m
            WHERE {string.Join(" AND ", ["e.company = " + companyIs, .. entryConditions, Closing("e", query.ClosingEntries), lineFilter])}
            """;

        // A line's debit and credit, added (partial months) or taken out (committed after "known at").
        static string Sides(bool takeOut) => takeOut
            ? "CASE WHEN m.amount > 0 THEN -m.amount ELSE 0 END AS debit, CASE WHEN m.amount < 0 THEN m.amount ELSE 0 END AS credit"
            : "CASE WHEN m.amount > 0 THEN m.amount ELSE 0 END AS debit, CASE WHEN m.amount < 0 THEN -m.amount ELSE 0 END AS credit";

        var parts = new List<string>();
        if (split.HasWhole)
        {
            var rowConditions = new List<string> { "b.company = " + companyIs };
            var dates = new List<string>();
            if (accounts is not null)
            {
                rowConditions.Add($"b.account = ANY({accounts})");
            }

            rowConditions.AddRange(Filters(args, "b", slots));
            rowConditions.Add(Closing("b", query.ClosingEntries));
            if (split.WholeFrom is { } wholeFrom)
            {
                var from = args.Add(wholeFrom, NpgsqlDbType.Date);
                rowConditions.Add("b.period >= " + from);
                dates.Add("e.posting_date >= " + from);
            }

            if (split.WholeEndExclusive is { } wholeEnd)
            {
                var end = args.Add(wholeEnd, NpgsqlDbType.Date);
                rowConditions.Add("b.period < " + end);
                dates.Add("e.posting_date < " + end);
            }

            parts.Add($"""
                SELECT b.account, b.debit AS debit, b.credit AS credit, 0 AS lines, (b.debit = 0 AND b.credit = 0) AS zero
                FROM account_period_balance b
                WHERE {string.Join(" AND ", rowConditions)}
                """);
            if (knownAt is not null)
            {
                // The projection has no commit-time axis: what committed after the instant is taken out again (spec open
                // question 4); the newest commits are found by journal_entry (company, committed_at).
                parts.Add(Lines(takeOut: true, ["e.committed_at > " + knownAt, .. dates]));
            }
        }

        foreach (var (from, to) in split.Partials)
        {
            var dates = new List<string> { "e.posting_date >= " + args.Add(from, NpgsqlDbType.Date), "e.posting_date <= " + args.Add(to, NpgsqlDbType.Date) };
            if (knownAt is not null)
            {
                dates.Add("e.committed_at <= " + knownAt);
            }

            parts.Add(Lines(takeOut: false, dates));
        }

        var sql = "SELECT u.account, sum(u.debit), sum(u.credit), sum(u.lines)::int, bool_or(u.zero) FROM ("
            + string.Join(" UNION ALL ", parts.Select(part => "(" + part + ")"))
            + ") u GROUP BY u.account";
        var rows = (await Sql.QueryAsync(connection, transaction, [args.Command(sql)], cancellationToken).ConfigureAwait(false))[0];
        return [.. rows
            .Select(r => BalanceReads.Total((string)r[0]!, (decimal)r[1]!, (decimal)r[2]!, (int)r[3]!, (bool)r[4]!, query.Side))
            .OfType<JournalAccountTotals>()
            .OrderBy(t => t.Account, StringComparer.Ordinal)];
    }

    /// <summary>
    /// A page of lines in account, posting date, sequence, index order, read along <c>journal_line_by_account</c> (spec
    /// BP31). Each account is one range of the index: an equality on the account and the cursor as a row comparison on the
    /// columns after it, so the scan starts at the cursor and a page costs about its own lines wherever the cursor is. One
    /// statement first finds which of the given accounts, from the cursor's on, have lines in the range (one index probe
    /// each); those are read in turn until the page is full, all in one snapshot. So a page takes at most one round trip
    /// plus one per account with lines in the range that it reaches, however many accounts were asked for.
    /// </summary>
    private static async Task<IReadOnlyList<JournalLineRow>> FindAccountDateLinesAsync(
        NpgsqlConnection connection, NpgsqlTransaction? transaction, CompanyId company, JournalLinePage page, CancellationToken cancellationToken)
    {
        var query = page.Query;
        if (query.SlotValues() is not { } slots || query.Accounts is { Count: 0 })
        {
            return [];
        }

        if (query.Accounts is null)
        {
            return await ReadLinePageAsync(connection, transaction, company, page, null, slots, cancellationToken).ConfigureAwait(false);
        }

        var accounts = query.Accounts.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)
            .Where(a => page.After is null || string.CompareOrdinal(a, page.After.Account) >= 0)
            .ToArray();
        if (accounts.Length == 1)
        {
            return await ReadLinePageAsync(connection, transaction, company, page, accounts[0], slots, cancellationToken).ConfigureAwait(false);
        }

        NpgsqlTransaction? own = null;
        if (transaction is null && accounts.Length > 1)
        {
            own = await connection.BeginTransactionAsync(IsolationLevel.RepeatableRead, cancellationToken).ConfigureAwait(false);
        }

        try
        {
            var rows = new List<JournalLineRow>();
            foreach (var account in await AccountsWithLinesAsync(connection, transaction ?? own, company, query, accounts, cancellationToken).ConfigureAwait(false))
            {
                var remaining = page with { Limit = page.Limit - rows.Count };
                rows.AddRange(await ReadLinePageAsync(connection, transaction ?? own, company, remaining, account, slots, cancellationToken).ConfigureAwait(false));
                if (rows.Count >= page.Limit)
                {
                    break;
                }
            }

            if (own is not null)
            {
                await own.CommitAsync(cancellationToken).ConfigureAwait(false);
            }

            return rows;
        }
        finally
        {
            if (own is not null)
            {
                await own.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    /// <summary>The accounts of <paramref name="accounts"/> (in their order) with at least one primary-ledger line in the query's dates.</summary>
    private static async Task<IReadOnlyList<string>> AccountsWithLinesAsync(
        NpgsqlConnection connection, NpgsqlTransaction? transaction, CompanyId company, JournalLineQuery query, string[] accounts, CancellationToken cancellationToken)
    {
        if (accounts.Length == 0)
        {
            return [];
        }

        var args = new SqlArgs();
        var conditions = new List<string>
        {
            "x.company = " + args.Add(company.Value, NpgsqlDbType.Uuid),
            "x.account = a.account",
        };
        if (query.From is { } from)
        {
            conditions.Add("x.posting_date >= " + args.Add(from, NpgsqlDbType.Date));
        }

        if (query.To is { } to)
        {
            conditions.Add("x.posting_date <= " + args.Add(to, NpgsqlDbType.Date));
        }

        var list = args.Add(accounts, NpgsqlDbType.Array | NpgsqlDbType.Text);
        var rows = (await Sql.QueryAsync(
            connection,
            transaction,
            [args.Command($"""
                SELECT a.account FROM unnest({list}) WITH ORDINALITY AS a(account, o)
                WHERE EXISTS (SELECT 1 FROM journal_line_by_account x WHERE {string.Join(" AND ", conditions)})
                ORDER BY a.o
                """)],
            cancellationToken).ConfigureAwait(false))[0];
        return [.. rows.Select(r => (string)r[0]!)];
    }

    /// <summary>
    /// Up to <see cref="JournalLinePage.Limit"/> lines of one account (or, when <paramref name="account"/> is null, of every
    /// account) after the page's cursor, in account, posting date, sequence, index order.
    /// </summary>
    private static async Task<IReadOnlyList<JournalLineRow>> ReadLinePageAsync(
        NpgsqlConnection connection, NpgsqlTransaction? transaction, CompanyId company, JournalLinePage page, string? account, string?[] slots, CancellationToken cancellationToken)
    {
        var query = page.Query;
        var args = new SqlArgs();
        var conditions = new List<string> { "x.company = " + args.Add(company.Value, NpgsqlDbType.Uuid) };
        var after = page.After;
        if (account is not null)
        {
            conditions.Add("x.account = " + args.Add(account, NpgsqlDbType.Text));

            // The cursor is in this account only when it names it; a later account starts at its first line.
            after = after is not null && string.Equals(after.Account, account, StringComparison.Ordinal) ? after : null;
        }

        // One lower bound on the date of an account: the cursor where it lies within the range (the from date is then
        // implied), else the from date (every line from it is after the cursor). With two bounds on one column PostgreSQL may
        // start at either. Across every account the cursor bounds the account first, so the from date filters the later ones.
        if (after is not null && (query.From is null || after.PostingDate >= query.From))
        {
            var cursor = $"{args.Add(after.PostingDate, NpgsqlDbType.Date)}, {args.Add(after.Sequence, NpgsqlDbType.Bigint)}, {args.Add(after.Index + 1, NpgsqlDbType.Integer)}";
            conditions.Add(account is null
                ? $"(x.account, x.posting_date, x.entry_id, x.line_no) > ({args.Add(after.Account, NpgsqlDbType.Text)}, {cursor})"
                : $"(x.posting_date, x.entry_id, x.line_no) > ({cursor})");
            if (account is null && query.From is { } from)
            {
                conditions.Add("x.posting_date >= " + args.Add(from, NpgsqlDbType.Date));
            }
        }
        else
        {
            if (after is not null)
            {
                conditions.Add("x.account >= " + args.Add(after.Account, NpgsqlDbType.Text));
            }

            if (query.From is { } from)
            {
                conditions.Add("x.posting_date >= " + args.Add(from, NpgsqlDbType.Date));
            }
        }

        if (query.To is { } to)
        {
            conditions.Add("x.posting_date <= " + args.Add(to, NpgsqlDbType.Date));
        }

        if (query.KnownAt is { } at)
        {
            conditions.Add("e.committed_at <= " + args.Add(at.ToUniversalTime(), NpgsqlDbType.TimestampTz));
        }

        conditions.Add("m.ledger IS NULL");
        conditions.AddRange(Filters(args, "m", slots));
        conditions.Add(Side(query.Side));
        conditions.Add(Closing("e", query.ClosingEntries));
        var limit = args.Add(page.Limit, NpgsqlDbType.Integer);
        await using var command = args.Statement(
            connection,
            transaction,
            $"""
            SELECT {LineColumns}
            FROM journal_line_by_account x
            JOIN journal_entry e ON e.id = x.entry_id
            JOIN journal_line m ON m.entry_id = x.entry_id AND m.line_no = x.line_no
            WHERE {string.Join(" AND ", conditions)}
            ORDER BY x.account, x.posting_date, x.entry_id, x.line_no
            LIMIT {limit}
            """);
        return await ReadLineRowsAsync(command, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>The highest entry id of the company committed by <paramref name="knownAt"/> (every entry when null): the newest first, until one.</summary>
    private static async Task<long> JournalPositionAsync(
        NpgsqlConnection connection, NpgsqlTransaction? transaction, CompanyId company, DateTimeOffset? knownAt, CancellationToken cancellationToken) =>
        (long)(await Sql.ScalarAsync(
            connection,
            transaction,
            """
            SELECT coalesce((SELECT e.id FROM journal_entry e WHERE e.company = $1 AND ($2::timestamptz IS NULL OR e.committed_at <= $2::timestamptz)
                             ORDER BY e.id DESC LIMIT 1), 0)::bigint
            """,
            cancellationToken,
            company.Value,
            knownAt?.ToUniversalTime()).ConfigureAwait(false) ?? 0L);

    /// <summary>The global dimension conditions on table alias <paramref name="alias"/>; only the slots given.</summary>
    private static IEnumerable<string> Filters(SqlArgs args, string alias, string?[] slots)
    {
        for (var i = 0; i < slots.Length; i++)
        {
            if (slots[i] is { } value)
            {
                yield return $"{alias}.global_dim_{i + 1} = {args.Add(value, NpgsqlDbType.Text)}";
            }
        }
    }

    /// <summary>
    /// The closing mode condition on <c>{alias}.closing</c> (an entry's mark or a projection row's key, docs/specs/year-end-close.md
    /// decision 18): every row, none marked, or only marked ones.
    /// </summary>
    private static string Closing(string alias, ClosingEntries mode) => mode switch
    {
        ClosingEntries.Exclude => $"NOT {alias}.closing",
        ClosingEntries.Only => $"{alias}.closing",
        _ => "true",
    };

    /// <summary>The side condition on <c>journal_line m</c>.</summary>
    private static string Side(JournalSide? side) => side switch
    {
        JournalSide.Debit => "m.amount > 0",
        JournalSide.Credit => "m.amount < 0",
        _ => "true",
    };

    /// <summary>Reads G/L detail lines selected with <see cref="LineColumns"/>.</summary>
    private static async Task<IReadOnlyList<JournalLineRow>> ReadLineRowsAsync(NpgsqlCommand command, CancellationToken cancellationToken)
    {
        var rows = new List<JournalLineRow>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var currency = new Currency(reader.GetString(8), reader.GetInt32(9));
            Money? source = reader.IsDBNull(17)
                ? null
                : new Money(reader.GetDecimal(17), new Currency(reader.GetString(18), reader.GetInt32(19)));
            var line = new JournalLine(
                reader.GetString(6),
                new Money(reader.GetDecimal(7), currency),
                new Dimensions(TextOrNull(reader, 10), TextOrNull(reader, 11), TextOrNull(reader, 12), TextOrNull(reader, 13), reader.GetInt64(14)),
                reader.IsDBNull(16) ? null : reader.GetFieldValue<DateOnly>(16),
                source,
                TextOrNull(reader, 15),
                TextOrNull(reader, 20),
                reader.IsDBNull(21) ? null : new PartyRef(reader.GetString(21), reader.GetString(22)),
                reader.IsDBNull(23) ? null : new StockRef(reader.GetString(23), reader.GetString(24)),
                reader.IsDBNull(25) ? null : new CostObjectRef(reader.GetString(25), reader.GetString(26)),
                reader.GetBoolean(27));
            rows.Add(new JournalLineRow(
                reader.GetInt64(0),
                reader.GetInt32(1) - 1,
                reader.GetFieldValue<DateOnly>(2),
                TextOrNull(reader, 3),
                TextOrNull(reader, 4),
                reader.GetFieldValue<DateTimeOffset>(5),
                line,
                reader.GetBoolean(28)));
        }

        return rows;
    }

    /// <summary>
    /// The positional parameters of a statement built from constant fragments, each typed, so a statement references only
    /// the filters it has. Values are always parameters, never text.
    /// </summary>
    private sealed class SqlArgs
    {
        private readonly List<(object? Value, NpgsqlDbType Type)> _values = [];

        /// <summary>Adds a parameter and returns its placeholder.</summary>
        public string Add(object? value, NpgsqlDbType type)
        {
            _values.Add((value, type));
            return "$" + _values.Count.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        public NpgsqlBatchCommand Command(string sql)
        {
            var command = new NpgsqlBatchCommand(sql);
            foreach (var (value, type) in _values)
            {
                command.Parameters.Add(new NpgsqlParameter { Value = value ?? DBNull.Value, NpgsqlDbType = type });
            }

            return command;
        }

        public NpgsqlCommand Statement(NpgsqlConnection connection, NpgsqlTransaction? transaction, string sql)
        {
#pragma warning disable CA2100 // The statement is built from constant fragments of the kernel; values are always parameters.
            var command = new NpgsqlCommand(sql, connection, transaction);
#pragma warning restore CA2100
            foreach (var (value, type) in _values)
            {
                command.Parameters.Add(new NpgsqlParameter { Value = value ?? DBNull.Value, NpgsqlDbType = type });
            }

            return command;
        }
    }
}
