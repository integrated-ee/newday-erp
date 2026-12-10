namespace Spike.Paths.MartenStore;

/// <summary>
/// What the Marten path adds to <see cref="SharedSchema"/> after Marten has created its own tables.
/// <para>The ledger (journal_entry, journal_line), number series, command log and outbox stay plain
/// tables written in the posting transaction, with the same <see cref="LedgerGuards"/> as own tables
/// plus append-only on <c>mt_events</c>.</para>
/// <para>Stock, items, parties and rates are Marten documents, so the shared tables for them are
/// replaced by views over those documents (version = the stream version in <c>mt_streams</c>), and
/// <c>event</c> is a view over <c>mt_events</c> without the seed. The views exist only so the checks
/// shared with the other paths (<see cref="SqlChecks"/>, the own-tables checks and replay comparison)
/// run unchanged; the path itself never reads them.</para>
/// </summary>
internal static class MartenSchema
{
    public const string StockAlias = "stock_level";
    public const string ItemAlias = "item_cost";
    public const string PartyAlias = "party_state";
    public const string RatesAlias = "currency_rates";

    public static string Ddl => $"""
        DROP TABLE stock, item, party, exchange_rate;
        -- The shared stock table's CHECK, on the document that replaces it.
        ALTER TABLE mt_doc_{StockAlias} ADD CONSTRAINT stock_quantity_not_negative CHECK ((data->>'quantity')::numeric >= 0);

        CREATE VIEW stock AS
            SELECT (d.data->>'itemId')::uuid AS item_id, (d.data->>'locationId')::uuid AS location_id,
                   (d.data->>'quantity')::numeric(18,6) AS quantity, (d.data->>'value')::numeric(18,2) AS value, s.version
            FROM mt_doc_{StockAlias} d JOIN mt_streams s ON s.id = d.id;
        CREATE VIEW item AS
            SELECT (d.data->>'itemId')::uuid AS id, d.data->>'code' AS code, (d.data->>'unitCost')::numeric(18,6) AS unit_cost, s.version
            FROM mt_doc_{ItemAlias} d JOIN mt_streams s ON s.id = d.id;
        CREATE VIEW party AS
            SELECT (d.data->>'partyId')::uuid AS id, d.data->>'name' AS name, (d.data->>'isCustomer')::boolean AS is_customer, s.version::int AS version
            FROM mt_doc_{PartyAlias} d JOIN mt_streams s ON s.id = d.id;
        CREATE VIEW exchange_rate AS
            SELECT d.data->>'currency' AS currency, r.key::date AS rate_date, r.value::numeric(18,6) AS rate
            FROM mt_doc_{RatesAlias} d CROSS JOIN LATERAL jsonb_each_text(d.data->'rates') r;
        CREATE VIEW event AS
            SELECT e.seq_id AS seq, e.stream_id, e.version AS stream_version, e.type, e.data, e.correlation_id::uuid AS command_id
            FROM mt_events e
            WHERE e.type <> 'tombstone' AND e.correlation_id <> '{SharedSchema.OpeningCommandId}';

        CREATE TABLE outbox (
            id bigserial PRIMARY KEY,
            command_id uuid NOT NULL REFERENCES command_log,
            topic text NOT NULL,
            payload jsonb NOT NULL,
            created_at timestamptz NOT NULL DEFAULT clock_timestamp());

        {LedgerGuards.Ddl}
        {LedgerGuards.AppendOnly("mt_events")}
        """;

    /// <summary>Tables the append-only probe must find refusing UPDATE, DELETE and TRUNCATE.</summary>
    public static readonly (string Table, string Column)[] LedgerTables = [("journal_entry", "posting_date"), ("journal_line", "amount"), ("mt_events", "type")];
}
