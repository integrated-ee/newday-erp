using System.Text.Json;
using Npgsql;

namespace NewDay.Kernel.Postgres;

/// <summary>
/// Committed state as one transaction sees it: a REPEATABLE READ snapshot in phase 1, the locked
/// READ COMMITTED view in phase 2. The plan runner reads synchronously (handlers are synchronous pure
/// functions), so a stream or series not primed by a batch is read with a synchronous query. Every
/// value is cached for the view's lifetime, so a decision sees one consistent value per stream.
/// Number series are those of one company.
/// </summary>
internal sealed class PgStateView : IStateView, INumberSeriesView, ILedgerBalanceView, IPrefetchingView
{
    private readonly NpgsqlConnection _connection;
    private readonly NpgsqlTransaction _transaction;
    private readonly ModuleCatalog _catalog;
    private readonly CompanyId _company;
    private readonly PersonalDataKeyring _keyring;
    private readonly Dictionary<StreamId, StreamSnapshot> _streams = [];

    // Rows held as stored JSON until the next load deserializes them: rows a prefetch brought (ADR 0047), and states read
    // while the keyring deferred a key they need (their texts read as the placeholder), read again once the decision
    // fetched the keys (spec personal-data PD63).
    private readonly Dictionary<StreamId, (long Version, string? Json)> _stored = [];
    private readonly Dictionary<(StreamId Record, long Version), string> _incompleteVersions = [];
    private readonly Dictionary<string, SeriesRow?> _series = new(StringComparer.Ordinal);
    private readonly Dictionary<(StreamId Record, long Version), StreamSnapshot> _versions = [];

    public PgStateView(NpgsqlConnection connection, NpgsqlTransaction transaction, ModuleCatalog catalog, CompanyId company, PersonalDataKeyring keyring)
    {
        _connection = connection;
        _transaction = transaction;
        _catalog = catalog;
        _company = company;
        _keyring = keyring;
    }

    /// <summary>The batch statement that reads <paramref name="streams"/>; feed its rows to <see cref="PrimeStreams"/>.</summary>
    public static NpgsqlBatchCommand StreamsQuery(IReadOnlyCollection<StreamId> streams) => Sql.Command(
        """
        SELECT s.category, s.key, s.version, s.state::text
        FROM stream s JOIN unnest($1::text[], $2::text[]) AS w(category, key) ON s.category = w.category AND s.key = w.key
        """,
        streams.Select(s => s.Category).ToArray(),
        streams.Select(s => s.Key).ToArray());

    /// <summary>The batch statement that reads the company's <paramref name="codes"/>; feed its rows to <see cref="PrimeSeries"/>.</summary>
    public static NpgsqlBatchCommand SeriesQuery(CompanyId company, IReadOnlyCollection<string> codes) => Sql.Command(
        "SELECT code, prefix, width, last_sequence FROM number_series WHERE company = $1 AND code = ANY($2)",
        company.Value,
        codes.ToArray());

    /// <summary>Caches the rows of <see cref="StreamsQuery"/>; streams without a row are empty.</summary>
    public void PrimeStreams(IReadOnlyCollection<StreamId> streams, IReadOnlyList<object?[]> rows)
    {
        foreach (var stream in streams)
        {
            if (stream.Category != PersonalDataLedgers.Category)
            {
                // A subject's books are derived from the journal when read (Load), never stored.
                _streams[stream] = StreamSnapshot.Empty;
            }
        }

        foreach (var row in rows)
        {
            var stream = new StreamId((string)row[0]!, (string)row[1]!);
            _streams[stream] = Snapshot(stream, (long)row[2]!, (string?)row[3]);
        }
    }

    /// <summary>Caches the rows of <see cref="SeriesQuery"/>; codes without a row do not exist.</summary>
    public void PrimeSeries(IReadOnlyCollection<string> codes, IReadOnlyList<object?[]> rows)
    {
        foreach (var code in codes)
        {
            _series[code] = null;
        }

        foreach (var row in rows)
        {
            var code = (string)row[0]!;
            _series[code] = new SeriesRow(new NumberSeriesDefinition(code, (string)row[1]!, (int)row[2]!), (long)row[3]!);
        }
    }

    /// <summary>The stored JSON of <see cref="StreamsQuery"/> rows with their state types, for the keyring to fetch their keys ahead.</summary>
    public static IEnumerable<(string? Json, Type? Type)> Stored(ModuleCatalog catalog, IEnumerable<object?[]> rows) =>
        rows.Select(r => ((string?)r[3], catalog.StateType((string)r[0]!)));

    /// <inheritdoc />
    /// <remarks>
    /// A row stays JSON until it is loaded, so a stream prefetched in vain costs its bytes only: a state that cannot be
    /// read, or whose key is gone, fails the read that needs it and nothing else.
    /// </remarks>
    public void Prefetch(IEnumerable<StreamId> streams)
    {
        var missing = streams
            .Where(s => s.Category != PersonalDataLedgers.Category && !_streams.ContainsKey(s) && !_stored.ContainsKey(s))
            .ToHashSet();
        if (missing.Count < 2)
        {
            return; // One stream is one round trip either way.
        }

        using var batch = new NpgsqlBatch(_connection, _transaction);
        batch.BatchCommands.Add(StreamsQuery(missing));
        using var reader = batch.ExecuteReader();
        while (reader.Read())
        {
            var stream = new StreamId(reader.GetString(0), reader.GetString(1));
            _stored[stream] = (reader.GetInt64(2), reader.IsDBNull(3) ? null : reader.GetString(3));
            missing.Remove(stream);
        }

        foreach (var stream in missing)
        {
            _streams[stream] = StreamSnapshot.Empty;
        }
    }

    public StreamSnapshot Load(StreamId stream)
    {
        if (_stored.Remove(stream, out var stored))
        {
            return _streams[stream] = Snapshot(stream, stored.Version, stored.Json);
        }

        if (_streams.TryGetValue(stream, out var cached))
        {
            return cached;
        }

        if (stream.Category == PersonalDataLedgers.Category)
        {
            return _streams[stream] = Ledger(stream);
        }

        using var command = Sql.Statement(_connection, _transaction, "SELECT version, state::text FROM stream WHERE category = $1 AND key = $2", stream.Category, stream.Key);
        using var reader = command.ExecuteReader();
        var snapshot = reader.Read() ? Snapshot(stream, reader.GetInt64(0), reader.IsDBNull(1) ? null : reader.GetString(1)) : StreamSnapshot.Empty;
        _streams[stream] = snapshot;
        return snapshot;
    }

    public StreamSnapshot LoadVersion(StreamId record, long version)
    {
        if (_incompleteVersions.Remove((record, version), out var json))
        {
            return _versions[(record, version)] = VersionSnapshot(record, version, json);
        }

        if (_versions.TryGetValue((record, version), out var cached))
        {
            return cached;
        }

        using var command = Sql.Statement(
            _connection,
            _transaction,
            """
            SELECT state::text FROM record_version WHERE category = $1 AND key = $2 AND version = $3
            UNION ALL SELECT state::text FROM projection_row_version WHERE category = $1 AND key = $2 AND version = $3
            """,
            record.Category,
            record.Key,
            version);
        using var reader = command.ExecuteReader();
        // A projection row folded to null keeps that version with a null state (ADR 0036).
        var snapshot = !reader.Read() ? StreamSnapshot.Empty
            : reader.IsDBNull(0) ? new StreamSnapshot(null, version)
            : VersionSnapshot(record, version, reader.GetString(0));
        _versions[(record, version)] = snapshot;
        return snapshot;
    }

    public NumberSeriesDefinition? Find(string code) => Series(code)?.Definition;

    public long LastSequence(string code) => Series(code)?.LastSequence ?? 0;

    /// <summary>Deserializes a stored state with the type the catalog registers for its category, its personal data opened.</summary>
    public static object? State(PersonalDataKeyring keyring, ModuleCatalog catalog, StreamId stream, string? json) => State(catalog, stream, json, keyring);

    /// <summary>Deserializes a stored state with the type the catalog registers for its category, its personal data opened.</summary>
    public static object? State(ModuleCatalog catalog, StreamId stream, string? json, PersonalDataKeyring keyring)
    {
        if (json is null)
        {
            return null;
        }

        var type = catalog.StateType(stream.Category)
            ?? throw new InvalidOperationException($"No projection is registered for stream category '{stream.Category}', which has stored state.");
        return keyring.Deserialize(json, type);
    }

    private StreamSnapshot Snapshot(StreamId stream, long version, string? json)
    {
        var misses = _keyring.Misses;
        var snapshot = new StreamSnapshot(State(_catalog, stream, json, _keyring), version);
        if (_keyring.Misses != misses)
        {
            _stored[stream] = (version, json);
        }

        return snapshot;
    }

    private StreamSnapshot VersionSnapshot(StreamId record, long version, string json)
    {
        var misses = _keyring.Misses;
        var snapshot = new StreamSnapshot(State(_catalog, record, json, _keyring), version);
        if (_keyring.Misses != misses)
        {
            _incompleteVersions[(record, version)] = json;
        }

        return snapshot;
    }

    /// <summary>
    /// A subject's books (spec personal-data decision 5), derived from the journal entries of the commands that named it:
    /// per company the primary-ledger balance of its party lines and the latest posting date; the version counts entries.
    /// </summary>
    private StreamSnapshot Ledger(StreamId stream)
    {
        if (PersonalDataLedgers.SubjectOf(stream) is not { } subject)
        {
            return StreamSnapshot.Empty;
        }

        var entries = new Dictionary<long, PersonalDataLedgerEntry>();
        using (var command = Sql.Statement(
            _connection,
            _transaction,
            "SELECT e.id, e.company, e.posting_date, e.currency_decimals, m.amount, m.party_id"
            + " FROM journal_entry e LEFT JOIN journal_line m ON m.entry_id = e.id AND m.ledger IS NULL AND m.party_kind = $2"
            + " WHERE e.command_id IN (SELECT command_id FROM personal_data_reference WHERE subject = $1) ORDER BY e.id",
            subject.ToString(),
            subject.Kind))
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                var id = reader.GetInt64(0);
                if (!entries.TryGetValue(id, out var entry))
                {
                    entries[id] = entry = new PersonalDataLedgerEntry(new CompanyId(reader.GetGuid(1)), reader.GetFieldValue<DateOnly>(2), reader.GetInt32(3), []);
                }

                if (!reader.IsDBNull(4) && Guid.TryParse(reader.GetString(5), out var party) && party == subject.Id)
                {
                    entry.Amounts.Add(reader.GetDecimal(4));
                }
            }
        }

        return PersonalDataLedgers.Snapshot(entries.Values);
    }

    /// <summary>
    /// The committed ledger balances in this view's transaction (docs/specs/year-end-close.md decision 18): the whole months
    /// of the range from <c>account_period_balance</c> (rows filtered by their <c>closing</c> key) and the lines of the
    /// partial months at its ends (filtered by their entry's <c>closing</c>), in one statement; never cached, so phase 2
    /// queries again under its locks.
    /// </summary>
    public LedgerBalanceRows LedgerBalances(CompanyId company, DateOnly from, DateOnly to, ClosingEntries mode)
    {
        if (MonthSplit.Of(from, to) is not { } split)
        {
            return new LedgerBalanceRows([]);
        }

        var partials = split.Partials;
        using var command = Sql.Statement(
            _connection,
            _transaction,
            """
            SELECT u.account, u.g1, u.g2, u.g3, u.g4, sum(u.net)
            FROM (
                SELECT b.account, b.global_dim_1 AS g1, b.global_dim_2 AS g2, b.global_dim_3 AS g3, b.global_dim_4 AS g4, b.debit - b.credit AS net
                FROM account_period_balance b
                WHERE $9::boolean AND b.company = $1 AND b.period >= $2::date AND ($3::date IS NULL OR b.period < $3::date)
                  AND ($4::int = 0 OR ($4::int = 1 AND NOT b.closing) OR ($4::int = 2 AND b.closing))
                UNION ALL
                SELECT m.account, m.global_dim_1, m.global_dim_2, m.global_dim_3, m.global_dim_4, m.amount
                FROM journal_entry e
                CROSS JOIN LATERAL (SELECT l.account, l.amount, l.ledger, l.global_dim_1, l.global_dim_2, l.global_dim_3, l.global_dim_4
                                    FROM journal_line l WHERE l.entry_id = e.id OFFSET 0) m
                WHERE e.company = $1 AND m.ledger IS NULL
                  AND ($4::int = 0 OR ($4::int = 1 AND NOT e.closing) OR ($4::int = 2 AND e.closing))
                  AND ((e.posting_date >= $5::date AND e.posting_date <= $6::date) OR (e.posting_date >= $7::date AND e.posting_date <= $8::date))
            ) u
            GROUP BY u.account, u.g1, u.g2, u.g3, u.g4
            HAVING sum(u.net) <> 0
            """,
            company.Value,
            split.WholeFrom ?? DateOnly.MinValue,
            split.WholeEndExclusive,
            (int)mode,
            partials.Count > 0 ? partials[0].From : null,
            partials.Count > 0 ? partials[0].To : null,
            partials.Count > 1 ? partials[1].From : null,
            partials.Count > 1 ? partials[1].To : null,
            split.HasWhole);
        var rows = new List<LedgerBalanceRow>();
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                rows.Add(new LedgerBalanceRow(
                    reader.GetString(0),
                    reader.IsDBNull(1) ? null : reader.GetString(1),
                    reader.IsDBNull(2) ? null : reader.GetString(2),
                    reader.IsDBNull(3) ? null : reader.GetString(3),
                    reader.IsDBNull(4) ? null : reader.GetString(4),
                    reader.GetDecimal(5)));
            }
        }

        return new LedgerBalanceRows(rows.Order(LedgerBalanceSums.Order));
    }

    private SeriesRow? Series(string code)
    {
        if (_series.TryGetValue(code, out var cached))
        {
            return cached;
        }

        using var command = Sql.Statement(_connection, _transaction, "SELECT prefix, width, last_sequence FROM number_series WHERE company = $1 AND code = $2", _company.Value, code);
        using var reader = command.ExecuteReader();
        var row = reader.Read() ? new SeriesRow(new NumberSeriesDefinition(code, reader.GetString(0), reader.GetInt32(1)), reader.GetInt64(2)) : null;
        _series[code] = row;
        return row;
    }

    private sealed record SeriesRow(NumberSeriesDefinition Definition, long LastSequence);
}
