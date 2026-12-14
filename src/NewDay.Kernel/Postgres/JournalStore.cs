using Npgsql;

namespace NewDay.Kernel.Postgres;

/// <summary>Writes and reads the universal journal (<c>journal_entry</c>, <c>journal_line</c>).</summary>
internal static class JournalStore
{
    // The entry, its lines, and the G/L detail's keyset index rows of its primary-ledger lines (#303, ADR 0029).
    private const string Insert = """
        WITH e AS (
            INSERT INTO journal_entry (command_id, company, entry_no, posting_date, document_no, description, currency, currency_decimals, committed_at, closing, kind)
            VALUES ($1, $2, $3, $4, $5::text, $6::text, $7, $8, $9, $30, $31::text)
            RETURNING id),
        n AS (
            INSERT INTO journal_line (entry_id, line_no, account, amount, global_dim_1, global_dim_2, global_dim_3, global_dim_4,
                                      dimension_set_id, ledger, vat_date, source_amount, source_currency, source_decimals, description, party_kind, party_id,
                                      stock_item, stock_location, cost_object_kind, cost_object_id, earlier_sale)
            SELECT e.id, l.o, l.account, l.amount, l.d1, l.d2, l.d3, l.d4, l.dset, l.ledger, l.vat_date, l.source_amount, l.source_currency, l.source_decimals,
                   l.description, l.party_kind, l.party_id, l.stock_item, l.stock_location, l.cost_object_kind, l.cost_object_id, l.earlier_sale
            FROM e, unnest($10::text[], $11::numeric[], $12::text[], $13::text[], $14::text[], $15::text[], $16::bigint[], $17::text[],
                           $18::date[], $19::numeric[], $20::text[], $21::int[], $22::text[], $23::text[], $24::text[], $25::text[], $26::text[],
                           $27::text[], $28::text[], $29::boolean[])
                 WITH ORDINALITY AS l(account, amount, d1, d2, d3, d4, dset, ledger, vat_date, source_amount, source_currency, source_decimals, description,
                                      party_kind, party_id, stock_item, stock_location, cost_object_kind, cost_object_id, earlier_sale, o)
            RETURNING entry_id, line_no, account, ledger)
        INSERT INTO journal_line_by_account (company, account, posting_date, entry_id, line_no)
        SELECT $2, n.account, $4, n.entry_id, n.line_no FROM n WHERE n.ledger IS NULL
        """;

    // Adds a commit's primary-ledger movements to account_cost_object_balance (#538), ordered by account for deadlock freedom.
    private const string AddCostObjectBalances = """
        INSERT INTO account_cost_object_balance (company, account, referenced, unreferenced)
        SELECT $1, r.a, r.ref, r.unref
        FROM unnest($2::text[], $3::numeric[], $4::numeric[]) WITH ORDINALITY AS r(a, ref, unref, o)
        ORDER BY r.o
        ON CONFLICT (company, account)
        DO UPDATE SET
            referenced = account_cost_object_balance.referenced + excluded.referenced,
            unreferenced = account_cost_object_balance.unreferenced + excluded.unreferenced
        """;

    /// <summary>
    /// The statement that adds the primary-ledger lines of a commit's entries to <c>account_cost_object_balance</c> (#538),
    /// or null when they have none. Ordered by account and placed directly before <see cref="AddToBalances"/> so lock
    /// ordering stays strictly acyclic.
    /// </summary>
    public static NpgsqlBatchCommand? AddToCostObjectBalances(CompanyId company, IEnumerable<JournalEntry> entries)
    {
        var rows = new Dictionary<string, (decimal Referenced, decimal Unreferenced)>(StringComparer.Ordinal);
        foreach (var entry in entries)
        {
            foreach (var line in entry.Lines.Where(l => l.Ledger is null))
            {
                var current = rows.GetValueOrDefault(line.Account);
                rows[line.Account] = line.CostObject is not null
                    ? (current.Referenced + line.Amount.Amount, current.Unreferenced)
                    : (current.Referenced, current.Unreferenced + line.Amount.Amount);
            }
        }

        if (rows.Count == 0)
        {
            return null;
        }

        var ordered = rows.OrderBy(r => r.Key, StringComparer.Ordinal).ToArray();
        return Sql.Command(
            AddCostObjectBalances,
            company.Value,
            ordered.Select(r => r.Key).ToArray(),
            ordered.Select(r => r.Value.Referenced).ToArray(),
            ordered.Select(r => r.Value.Unreferenced).ToArray());
    }

    // Adds a commit's movements to the balance projection (#303): one row per key, in key order, so two commits that touch
    // the same rows lock them in the same order (no deadlock); ON CONFLICT adds to the row under its lock (no lost update).
    private const string AddBalances = """
        INSERT INTO account_period_balance (company, account, period, global_dim_1, global_dim_2, global_dim_3, global_dim_4, closing, debit, credit)
        SELECT $1, r.a, r.p, r.g1, r.g2, r.g3, r.g4, r.x, r.d, r.c
        FROM unnest($2::text[], $3::date[], $4::text[], $5::text[], $6::text[], $7::text[], $10::boolean[], $8::numeric[], $9::numeric[]) WITH ORDINALITY AS r(a, p, g1, g2, g3, g4, x, d, c, o)
        ORDER BY r.o
        ON CONFLICT ON CONSTRAINT account_period_balance_key
        DO UPDATE SET debit = account_period_balance.debit + excluded.debit, credit = account_period_balance.credit + excluded.credit
        """;

    /// <summary>
    /// The statement that adds the primary-ledger lines of a commit's entries to the balance projection, or null when
    /// they have none. It is the last statement of the commit's write batch, after the journal and every other write of the
    /// batch. The only writes after it are the record sinks' (<see cref="PostgresKernelOptions.RecordSinks"/>), to rows of
    /// records the commit holds exclusive advisory locks on, which no other commit can be waiting to write. So a commit that
    /// waits on a projection row holds no row another commit waits on except projection rows, and those every commit locks
    /// in the same key order: no deadlock.
    /// </summary>
    public static NpgsqlBatchCommand? AddToBalances(CompanyId company, IEnumerable<JournalEntry> entries)
    {
        var rows = new Dictionary<BalanceKey, (decimal Debit, decimal Credit)>();
        foreach (var entry in entries)
        {
            foreach (var line in entry.Lines.Where(l => l.Ledger is null))
            {
                var key = BalanceKey.Of(entry, line);
                rows[key] = BalanceReads.Add(rows.GetValueOrDefault(key), line.Amount.Amount);
            }
        }

        if (rows.Count == 0)
        {
            return null;
        }

        var ordered = rows.OrderBy(r => r.Key, BalanceKey.Order).ToArray();
        return Sql.Command(
            AddBalances,
            company.Value,
            ordered.Select(r => r.Key.Account).ToArray(),
            ordered.Select(r => r.Key.Period).ToArray(),
            ordered.Select(r => r.Key.Global1).ToArray(),
            ordered.Select(r => r.Key.Global2).ToArray(),
            ordered.Select(r => r.Key.Global3).ToArray(),
            ordered.Select(r => r.Key.Global4).ToArray(),
            ordered.Select(r => r.Value.Debit).ToArray(),
            ordered.Select(r => r.Value.Credit).ToArray(),
            ordered.Select(r => r.Key.Closing).ToArray());
    }

    /// <summary>The statement that posts one entry with its lines, for the commit batch.</summary>
    public static NpgsqlBatchCommand Post(Guid commandId, CompanyId company, int entryNo, JournalEntry entry, DateTimeOffset committedAt)
    {
        var lines = entry.Lines;
        return Sql.Command(
            Insert,
            commandId,
            company.Value,
            entryNo,
            entry.PostingDate,
            entry.DocumentNo,
            entry.Description,
            entry.Currency.Code,
            entry.Currency.Decimals,
            committedAt,
            lines.Select(l => l.Account).ToArray(),
            lines.Select(l => l.Amount.Amount).ToArray(),
            lines.Select(l => l.Dimensions.Global1).ToArray(),
            lines.Select(l => l.Dimensions.Global2).ToArray(),
            lines.Select(l => l.Dimensions.Global3).ToArray(),
            lines.Select(l => l.Dimensions.Global4).ToArray(),
            lines.Select(l => l.Dimensions.DimensionSetId).ToArray(),
            lines.Select(l => l.Ledger).ToArray(),
            lines.Select(l => l.TaxDate).ToArray(),
            lines.Select(l => l.SourceAmount?.Amount).ToArray(),
            lines.Select(l => l.SourceAmount?.Currency.Code).ToArray(),
            lines.Select(l => l.SourceAmount?.Currency.Decimals).ToArray(),
            lines.Select(l => l.Description).ToArray(),
            lines.Select(l => l.Party?.Kind).ToArray(),
            lines.Select(l => l.Party?.Id).ToArray(),
            lines.Select(l => l.Stock?.Item).ToArray(),
            lines.Select(l => l.Stock?.Location).ToArray(),
            lines.Select(l => l.CostObject?.Kind).ToArray(),
            lines.Select(l => l.CostObject?.Id).ToArray(),
            lines.Select(l => l.EarlierSale).ToArray(),
            entry.Closing,
            entry.Kind);
    }

    /// <summary>Committed entries, all or those of some commands, in entry id order.</summary>
    public static Task<IReadOnlyList<PostedJournalEntry>> ReadAsync(NpgsqlConnection connection, IReadOnlyList<Guid>? commandIds, CancellationToken cancellationToken) =>
        ReadAsync(connection, "$1::uuid[] IS NULL OR e.command_id = ANY($1)", [commandIds?.ToArray()], cancellationToken);

    /// <summary>
    /// Committed entries whose id is selected by <paramref name="entryFilter"/> (a condition on
    /// <c>journal_entry e</c> with positional parameters), whole, in entry id order. The filter must
    /// be built from constants only; every value goes in <paramref name="args"/>.
    /// </summary>
    public static async Task<IReadOnlyList<PostedJournalEntry>> ReadAsync(
        NpgsqlConnection connection, string entryFilter, object?[] args, CancellationToken cancellationToken)
    {
        await using var command = Sql.Statement(
            connection,
            null,
            $"""
            SELECT e.id, e.command_id, e.company, e.posting_date, e.document_no, e.description, e.currency, e.currency_decimals,
                   l.account, l.amount, l.global_dim_1, l.global_dim_2, l.global_dim_3, l.global_dim_4, l.dimension_set_id, l.ledger,
                   l.vat_date, l.source_amount, l.source_currency, l.source_decimals, l.description, l.party_kind, l.party_id, l.stock_item, l.stock_location,
                   l.cost_object_kind, l.cost_object_id, l.earlier_sale, e.closing, e.kind
            FROM journal_entry e JOIN journal_line l ON l.entry_id = e.id
            WHERE {entryFilter}
            ORDER BY e.id, l.line_no
            """,
            args);
        var entries = new List<PostedJournalEntry>();
        var lines = new List<JournalLine>();
        (long Id, Guid CommandId, CompanyId Company, DateOnly Date, string? DocumentNo, string? Description, bool Closing, string? Kind)? current = null;

        void Flush()
        {
            if (current is { } c)
            {
                entries.Add(new PostedJournalEntry(c.Id, c.CommandId, c.Company, new JournalEntry(c.Date, lines, c.DocumentNo, c.Description, c.Closing, c.Kind)));
            }

            lines = [];
        }

        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var id = reader.GetInt64(0);
            if (current?.Id != id)
            {
                Flush();
                current = (id, reader.GetGuid(1), new CompanyId(reader.GetGuid(2)), reader.GetFieldValue<DateOnly>(3), Text(reader, 4), Text(reader, 5), reader.GetBoolean(28), Text(reader, 29));
            }

            var currency = new Currency(reader.GetString(6), reader.GetInt32(7));
            Money? source = reader.IsDBNull(17)
                ? null
                : new Money(reader.GetDecimal(17), new Currency(reader.GetString(18), reader.GetInt32(19)));
            lines.Add(new JournalLine(
                reader.GetString(8),
                new Money(reader.GetDecimal(9), currency),
                new Dimensions(Text(reader, 10), Text(reader, 11), Text(reader, 12), Text(reader, 13), reader.GetInt64(14)),
                reader.IsDBNull(16) ? null : reader.GetFieldValue<DateOnly>(16),
                source,
                Text(reader, 15),
                Text(reader, 20),
                reader.IsDBNull(21) ? null : new PartyRef(reader.GetString(21), reader.GetString(22)),
                reader.IsDBNull(23) ? null : new StockRef(reader.GetString(23), reader.GetString(24)),
                reader.IsDBNull(25) ? null : new CostObjectRef(reader.GetString(25), reader.GetString(26)),
                reader.GetBoolean(27)));
        }

        Flush();
        return entries;
    }

    private static string? Text(NpgsqlDataReader reader, int ordinal) => reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);
}
