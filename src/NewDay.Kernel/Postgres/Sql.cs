using Npgsql;

namespace NewDay.Kernel.Postgres;

/// <summary>Small helpers over Npgsql with positional parameters ($1, $2, …). Null becomes SQL NULL.</summary>
internal static class Sql
{
    public static NpgsqlBatchCommand Command(string sql, params object?[] args)
    {
        var command = new NpgsqlBatchCommand(sql);
        foreach (var arg in args)
        {
            command.Parameters.Add(new NpgsqlParameter { Value = arg ?? DBNull.Value });
        }

        return command;
    }

    public static NpgsqlCommand Statement(NpgsqlConnection connection, NpgsqlTransaction? transaction, string sql, params object?[] args)
    {
#pragma warning disable CA2100 // Every statement is a constant of the kernel; values are always parameters.
        var command = new NpgsqlCommand(sql, connection, transaction);
#pragma warning restore CA2100
        foreach (var arg in args)
        {
            command.Parameters.Add(new NpgsqlParameter { Value = arg ?? DBNull.Value });
        }

        return command;
    }

    public static async Task ExecuteAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string sql, CancellationToken cancellationToken, params object?[] args)
    {
        await using var command = Statement(connection, transaction, sql, args);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public static async Task<object?> ScalarAsync(NpgsqlConnection connection, NpgsqlTransaction? transaction, string sql, CancellationToken cancellationToken, params object?[] args)
    {
        await using var command = Statement(connection, transaction, sql, args);
        var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return value is DBNull ? null : value;
    }

    /// <summary>
    /// Runs a batch of row-returning statements (SELECT, or writes with RETURNING) and returns every
    /// statement's rows, in order (each row as its column values; DBNull as null). Statements that
    /// return no result set would shift the indexes, so never mix them in.
    /// </summary>
    public static async Task<IReadOnlyList<IReadOnlyList<object?[]>>> QueryAsync(
        NpgsqlConnection connection, NpgsqlTransaction? transaction, IReadOnlyList<NpgsqlBatchCommand> commands, CancellationToken cancellationToken)
    {
        var results = new List<IReadOnlyList<object?[]>>(commands.Count);
        if (commands.Count == 0)
        {
            return results;
        }

        await using var batch = new NpgsqlBatch(connection, transaction);
        foreach (var command in commands)
        {
            batch.BatchCommands.Add(command);
        }

        await using var reader = await batch.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        do
        {
            var rows = new List<object?[]>();
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                var values = new object[reader.FieldCount];
                reader.GetValues(values);
                rows.Add(values.Select(v => v is DBNull ? null : v).ToArray());
            }

            results.Add(rows);
        }
        while (await reader.NextResultAsync(cancellationToken).ConfigureAwait(false));

        return results;
    }
}
