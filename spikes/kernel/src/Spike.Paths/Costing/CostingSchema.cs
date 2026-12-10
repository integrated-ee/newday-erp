using Npgsql;
using Spike.Model;

namespace Spike.Paths.Costing;

/// <summary>
/// What the costing variants add to <see cref="OwnTables.OwnTablesSchema"/>: accounting periods,
/// the costing state per item and location, cost layers, and the append-only record of which
/// layer each outbound movement consumed. Seeded with one opening layer per item and location
/// holding the opening stock at its opening value.
/// </summary>
internal static class CostingSchema
{
    /// <summary>The periods the seed creates. September is closed; the workloads post in October.</summary>
    public static readonly (DateOnly Start, bool Closed)[] SeedPeriods =
    [
        (new DateOnly(2026, 9, 1), true),
        (new DateOnly(2026, 10, 1), false),
        (new DateOnly(2026, 11, 1), false),
        (new DateOnly(2026, 12, 1), false),
    ];

    public const string Ddl = """
        CREATE TABLE period (start_date date PRIMARY KEY, closed boolean NOT NULL DEFAULT false);

        -- Costing state per item and location. applied_version: the last stock stream version the
        -- costing engine has costed; the movements after it are "cost pending". version: the cost
        -- stream's version, bumped by every command that changes the layers below. value_adjustment:
        -- what cost adjustments changed the value on hand by, when they leave the stock row alone;
        -- value on hand = stock.value + value_adjustment.
        CREATE TABLE cost_state (
            item_id uuid NOT NULL, location_id uuid NOT NULL,
            version bigint NOT NULL DEFAULT 0, applied_version bigint NOT NULL, next_layer bigint NOT NULL,
            value_adjustment numeric(18,2) NOT NULL DEFAULT 0,
            PRIMARY KEY (item_id, location_id), FOREIGN KEY (item_id, location_id) REFERENCES stock);

        -- Inbound quantities and their cost. Quantity and value never change; remaining_* is the
        -- validation projection of what is left, derived from cost_consumption.
        CREATE TABLE cost_layer (
            item_id uuid NOT NULL, location_id uuid NOT NULL, layer_no bigint NOT NULL,
            quantity numeric(18,6) NOT NULL CHECK (quantity > 0), value numeric(18,2) NOT NULL,
            remaining_quantity numeric(18,6) NOT NULL CHECK (remaining_quantity >= 0 AND remaining_quantity <= quantity),
            remaining_value numeric(18,2) NOT NULL,
            source_version bigint NOT NULL,
            PRIMARY KEY (item_id, location_id, layer_no), FOREIGN KEY (item_id, location_id) REFERENCES cost_state);
        CREATE INDEX cost_layer_open ON cost_layer (item_id, location_id, layer_no) WHERE remaining_quantity > 0;

        -- What each outbound movement took from each layer: a settlement, append-only.
        CREATE TABLE cost_consumption (
            item_id uuid NOT NULL, location_id uuid NOT NULL, movement_version bigint NOT NULL, layer_no bigint NOT NULL,
            quantity numeric(18,6) NOT NULL CHECK (quantity > 0), value numeric(18,2) NOT NULL,
            command_id uuid NOT NULL REFERENCES command_log,
            PRIMARY KEY (item_id, location_id, movement_version, layer_no),
            FOREIGN KEY (item_id, location_id, layer_no) REFERENCES cost_layer);
        CREATE TRIGGER cost_consumption_append_only BEFORE UPDATE OR DELETE OR TRUNCATE ON cost_consumption
            FOR EACH STATEMENT EXECUTE FUNCTION ledger_append_only();

        -- "Cost pending": items and locations with movements the costing engine has not costed yet.
        CREATE VIEW cost_pending AS
            SELECT s.item_id, s.location_id, s.version - c.applied_version AS movements, c.applied_version
            FROM stock s JOIN cost_state c USING (item_id, location_id)
            WHERE s.version > c.applied_version;

        -- Seed: every stock row is costed up to its opening version, with one opening layer.
        INSERT INTO cost_state (item_id, location_id, applied_version, next_layer)
            SELECT item_id, location_id, version, 1 FROM stock;
        INSERT INTO cost_layer
            SELECT item_id, location_id, 0, quantity, value, quantity, value, version FROM stock WHERE quantity > 0;
        """;

    /// <summary>The value of stock on hand: the stock rows plus what cost adjustments kept in the cost state.</summary>
    public const string ValueOnHandSql =
        "SELECT (SELECT coalesce(sum(value), 0) FROM stock) + (SELECT coalesce(sum(value_adjustment), 0) FROM cost_state)";

    public static async Task CreateAsync(NpgsqlConnection conn, SeedData seed, CancellationToken ct)
    {
        await SharedSchema.Exec(conn, Ddl, ct).ConfigureAwait(false);
        await using var batch = new NpgsqlBatch(conn);
        foreach (var (start, closed) in SeedPeriods)
            batch.BatchCommands.Add(OwnTables.Sql.Command("INSERT INTO period VALUES ($1, $2)", start, closed));
        await batch.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }
}
