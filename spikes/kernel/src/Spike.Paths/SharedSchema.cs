using Npgsql;
using Spike.Harness;
using Spike.Model;

namespace Spike.Paths;

/// <summary>
/// Master data, ledger and stock tables shared by the table-based paths (baseline and own tables).
/// Event and outbox tables are added by the paths that need them.
/// </summary>
public static class SharedSchema
{
    public const string OpeningAccount = "2900";
    public static readonly Guid OpeningCommandId = new("00000000-0000-0000-0000-000000000001");

    public const string Ddl = """
        CREATE TABLE party (
            id uuid PRIMARY KEY, name text NOT NULL, is_customer boolean NOT NULL, version int NOT NULL DEFAULT 1);
        CREATE TABLE item (id uuid PRIMARY KEY, code text NOT NULL, unit_cost numeric(18,6) NOT NULL);
        CREATE TABLE location (id uuid PRIMARY KEY, code text NOT NULL);
        CREATE TABLE stock (
            item_id uuid NOT NULL REFERENCES item, location_id uuid NOT NULL REFERENCES location,
            quantity numeric(18,6) NOT NULL CHECK (quantity >= 0), value numeric(18,2) NOT NULL,
            PRIMARY KEY (item_id, location_id));
        CREATE TABLE exchange_rate (
            currency text NOT NULL, rate_date date NOT NULL, rate numeric(18,6) NOT NULL, PRIMARY KEY (currency, rate_date));
        CREATE TABLE number_series (code text PRIMARY KEY, next_no bigint NOT NULL);
        CREATE TABLE command_log (
            command_id uuid PRIMARY KEY, kind text NOT NULL, committed_at timestamptz NOT NULL DEFAULT clock_timestamp());
        CREATE TABLE journal_entry (
            id bigserial PRIMARY KEY, command_id uuid NOT NULL REFERENCES command_log,
            series text, series_no bigint, posting_date date NOT NULL, UNIQUE (series, series_no));
        CREATE TABLE journal_line (
            entry_id bigint NOT NULL REFERENCES journal_entry, line_no int NOT NULL, account text NOT NULL,
            amount numeric(18,2) NOT NULL, dim1 text, dim2 text, PRIMARY KEY (entry_id, line_no));
        """;

    public static async Task CreateAsync(NpgsqlConnection conn, SeedData seed, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(conn);
        ArgumentNullException.ThrowIfNull(seed);
        await Exec(conn, Ddl + ";" + FaultActions.ProbeTableDdl, ct).ConfigureAwait(false);

        await using var tx = await conn.BeginTransactionAsync(ct).ConfigureAwait(false);
        var batch = new NpgsqlBatch(conn, tx);
        void Add(string sql, params object[] args)
        {
            var c = new NpgsqlBatchCommand(sql);
            foreach (var a in args) c.Parameters.Add(new NpgsqlParameter { Value = a });
            batch.BatchCommands.Add(c);
        }
        foreach (var p in seed.Customers.Concat(seed.Vendors)) Add("INSERT INTO party (id, name, is_customer) VALUES ($1, $2, $3)", p.Id, p.Name, p.IsCustomer);
        foreach (var i in seed.Items) Add("INSERT INTO item (id, code, unit_cost) VALUES ($1, $2, $3)", i.Id, i.Code, i.UnitCost);
        foreach (var l in seed.Locations) Add("INSERT INTO location (id, code) VALUES ($1, $2)", l.Id, l.Code);
        decimal openingValue = 0;
        foreach (var i in seed.Items)
            foreach (var l in seed.Locations)
            {
                var quantity = seed.OpeningQuantity(i.Id);
                var value = Posting.Round(quantity * i.UnitCost);
                openingValue += value;
                Add("INSERT INTO stock (item_id, location_id, quantity, value) VALUES ($1, $2, $3, $4)", i.Id, l.Id, quantity, value);
            }
        foreach (var (cur, rate) in seed.Rates) Add("INSERT INTO exchange_rate VALUES ($1, $2, $3)", cur, seed.PostingDate, rate);
        Add("INSERT INTO number_series VALUES ($1, 1), ($2, 1)", SeedData.SalesSeries, SeedData.PurchaseSeries);
        Add("INSERT INTO command_log (command_id, kind) VALUES ($1, 'seed.opening')", OpeningCommandId);
        Add("INSERT INTO journal_entry (id, command_id, posting_date) VALUES (0, $1, $2)", OpeningCommandId, seed.PostingDate);
        Add("INSERT INTO journal_line VALUES (0, 1, $1, $2), (0, 2, $3, $4)", Accounts.Inventory, openingValue, OpeningAccount, -openingValue);
        await batch.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        await tx.CommitAsync(ct).ConfigureAwait(false);
    }

    internal static async Task Exec(NpgsqlConnection conn, string sql, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(sql, conn);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }
}

