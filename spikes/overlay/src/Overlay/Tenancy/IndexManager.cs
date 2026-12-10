using Npgsql;
using Overlay.Contracts;
using Overlay.Fields;

namespace Overlay.Tenancy;

/// <summary>
/// Indexes for filterable custom fields. Each filterable field gets a B-tree expression index on
/// exactly the expression <see cref="CustomFilter"/> generates, so filters in views, reports and
/// REST queries hit it. The entity table also gets one GIN (jsonb_path_ops) index on
/// <c>custom</c> for containment filters (<c>custom @&gt; '{"region":"north"}'</c>).
/// Field names match ^[a-z][a-z0-9_]{0,39}\z and tables come from a fixed list; identifiers and
/// literals are quoted anyway, so the DDL does not depend on that check being right.
/// </summary>
public static class IndexManager
{
    /// <summary>Statement timeout for one index build; a build waits for older transactions on the table.</summary>
    public static TimeSpan BuildTimeout { get; set; } = TimeSpan.FromMinutes(10);

    public static string IndexName(FieldDefinition field)
    {
        ArgumentNullException.ThrowIfNull(field);
        return $"ix_{Table(field)}_cf_{field.Name}";
    }

    public static string GinIndexName(string table) => $"ix_{table}_custom_gin";

    /// <summary>
    /// Builds the field's index (and the table's GIN index) concurrently, outside any transaction.
    /// Idempotent, so a reconcile pass can call it for every filterable field. Returns the field index name.
    /// </summary>
    public static async Task<string> EnsureIndexesAsync(NpgsqlDataSource db, FieldDefinition field, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(db);
        var table = Table(field);
        var name = IndexName(field);
        await BuildAsync(db, name,
            $"create index concurrently if not exists {Sql.Ident(name)} on {Sql.Ident(table)} ({CustomFilter.Expression(field)})", ct).ConfigureAwait(false);
        var gin = GinIndexName(table);
        await BuildAsync(db, gin,
            $"create index concurrently if not exists {Sql.Ident(gin)} on {Sql.Ident(table)} using gin (custom jsonb_path_ops)", ct).ConfigureAwait(false);
        return name;
    }

    // A failed concurrent build leaves an INVALID index that "if not exists" would skip: drop and rebuild it.
    private static async Task BuildAsync(NpgsqlDataSource db, string name, string ddl, CancellationToken ct)
    {
        await using (var check = db.CreateCommand("""
            select i.indisvalid from pg_index i join pg_class c on c.oid = i.indexrelid where c.relname = @name
            """))
        {
            check.Parameters.AddWithValue("name", name);
            if (await check.ExecuteScalarAsync(ct).ConfigureAwait(false) is false)
            {
                await using var drop = db.CreateCommand($"drop index concurrently if exists {Sql.Ident(name)}");
                await drop.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
            }
        }
        await using var create = db.CreateCommand(ddl);
        create.CommandTimeout = (int)BuildTimeout.TotalSeconds;
        await create.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static string Table(FieldDefinition field) =>
        Entities.TableOf(field.Entity) ?? throw new InvalidOperationException($"{field.Entity} has no table in this spike");
}

/// <summary>Filter SQL for a custom field, using the same expression as its index.</summary>
public static class CustomFilter
{
    /// <summary>
    /// The indexed expression. Numbers and money cast to numeric (validation guarantees the value
    /// is a JSON number, and the type of a field can never change). Dates stay text: ISO dates
    /// sort correctly as text (byte order, hence collate "C"), and a text-to-date cast is not
    /// immutable, so it cannot be indexed.
    /// </summary>
    public static string Expression(FieldDefinition field)
    {
        ArgumentNullException.ThrowIfNull(field);
        var key = Sql.Literal(field.Name);
        return field.Type switch
        {
            FieldType.Number or FieldType.Money => $"((custom->>{key})::numeric)",
            FieldType.Date => $"((custom->>{key}) collate \"C\")",
            _ => $"(custom->>{key})",
        };
    }

    public static string Compare(FieldDefinition field, string op, string parameter)
    {
        ArgumentNullException.ThrowIfNull(field);
        if (op is not ("=" or "<" or "<=" or ">" or ">=")) throw new ArgumentException($"Unsupported operator {op}", nameof(op));
        var cast = field.Type is FieldType.Number or FieldType.Money ? "::numeric" : "";
        return $"{Expression(field)} {op} @{parameter}{cast}";
    }
}

internal static class Sql
{
    public static string Ident(string name) => "\"" + name.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";

    public static string Literal(string value) => "'" + value.Replace("'", "''", StringComparison.Ordinal) + "'";
}
