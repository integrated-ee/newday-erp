using Npgsql;

namespace NewDay.Host.Tests;

/// <summary>Test setup for docs/specs/e-invoice-channel-seams.md, WL28 (#998): stored commands of types that this version does not know.</summary>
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
}
