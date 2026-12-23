using Npgsql;

namespace NewDay.Host.Tests;

/// <summary>
/// Test setup for docs/specs/e-invoice-channel-seams.md, WL28 (#998): stored commands of types that this version does not know, and
/// commands that are not in the database.
/// </summary>
internal static class UnreadableCommands
{
    /// <summary>Every command that is stored from now on, the workers' own too, is one that an upgrade has dropped.</summary>
    public static async Task FromNowOnAsync(NpgsqlDataSource source)
    {
        await using var command = source.CreateCommand(
            """
            CREATE FUNCTION test_dropped_command() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                NEW.command_name := 'dropped.' || NEW.command_name;
                RETURN NEW;
            END $$;
            CREATE TRIGGER test_dropped_command BEFORE INSERT ON audit_record FOR EACH ROW EXECUTE FUNCTION test_dropped_command();
            """);
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// No command is found by its id from now on, as if it were not in the database. Its record is there under another id, because the
    /// kernel does not commit a command without one.
    /// </summary>
    public static async Task MissingFromNowOnAsync(NpgsqlDataSource source)
    {
        await using var command = source.CreateCommand(
            """
            CREATE FUNCTION test_missing_command() RETURNS trigger LANGUAGE plpgsql AS $$
            BEGIN
                NEW.command_id := gen_random_uuid();
                RETURN NEW;
            END $$;
            CREATE TRIGGER test_missing_command BEFORE INSERT ON audit_record FOR EACH ROW EXECUTE FUNCTION test_missing_command();
            """);
        await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
    }
}
