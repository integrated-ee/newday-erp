using System.Text.Json;
using NewDay.Kernel;

namespace NewDay.Plugins.Tests;

/// <summary>
/// Spec docs/specs/wasm-plugin-host.md erratum #854, beside its scenarios (<see cref="WasmFollowUpReadingTests"/>): a command a plugin
/// sends is read as strictly as one from outside, so a member is known by its exact name only, and its id is its own.
/// </summary>
public sealed class PluginCommandReaderTests
{
    private const string Id = "5a1d6a3e-54c1-5d0e-9b0f-0d6c1b7a8541";

    private static readonly ModuleCatalog Catalog = ModuleCatalog.Build([new Commands()]);

    private static (Command? Command, PluginCommandProblem? Problem) Read(string command, string input) =>
        PluginCommandReader.Read(Catalog, command, JsonElement.Parse(input.Replace("ID", Id, StringComparison.Ordinal)));

    [Theory]
    [InlineData("""{"commandId":"ID","text":"a","amount":"25.00","size":"large"}""")]
    [InlineData("""{"size":"large","amount":25.00,"text":"a","commandId":"ID","note":null}""")]
    public void WPH36_an_ordinary_command_is_read_in_any_order_and_with_a_decimal_as_text_or_number(string input)
    {
        // [SCENARIO] WPH36: plugins get decimals as text and send them so.
        var (command, problem) = Read("reader.send", input);

        Assert.Null(problem);
        Assert.Equal(new Send(new Guid(Id), "a", 25.00m, Size.Large), command);
    }

    [Theory]
    [InlineData("""{"commandId":"ID","text":"a","amount":"1","secret":"x"}""")]
    [InlineData("""{"commandId":"ID","text":"a","amount":"1","secret":null}""")]
    public void WPH34_a_server_filled_member_is_refused_when_named_at_all(string input)
    {
        // [SCENARIO] WPH34
        var (command, problem) = Read("reader.send", input);

        Assert.Null(command);
        Assert.Equal((ServerFilledAttribute.Rule, "secret"), (problem?.Rule, problem?.Member));
    }

    [Theory]
    [InlineData("""{"commandId":"ID","text":"a","amount":"1","Secret":"x"}""")]
    [InlineData("""{"commandId":"ID","text":"a","Amount":"1"}""")]
    [InlineData("""{"commandId":"ID","text":"a","amount":"1","other":1}""")]
    [InlineData("""{"commandId":"ID","text":"a","amount":"1","amount":"2"}""")]
    [InlineData("""{"commandId":"ID","text":"a"}""")]
    [InlineData("""{"text":"a","amount":"1"}""")]
    [InlineData("""{"commandId":"ID","text":null,"amount":"1"}""")]
    [InlineData("""{"commandId":"ID","text":"a","amount":"1","size":1}""")]
    [InlineData("""{"commandId":"ID","text":"a","amount":"1,5"}""")]
    [InlineData("\"ID\"")]
    [InlineData("[]")]
    public void WPH35_what_is_not_in_the_commands_schema_is_refused(string input)
    {
        // [SCENARIO] WPH35: a name in another case, an unknown or repeated member, a missing or null one, an enum's number, no object.
        var (command, problem) = Read("reader.send", input);

        Assert.Null(command);
        Assert.Equal("schema", problem?.Rule);
    }

    [Theory]
    [InlineData("reader.send", """{"commandId":"IT","text":"a","amount":"1"}""")]
    [InlineData("acme.send", """{"commandId":"IT","note":"a"}""")]
    public void A_command_needs_an_id_of_its_own(string command, string input)
    {
        // [SCENARIO] Erratum #854: no caller may leave the id empty or claim one the server derives (version 8).
        var given = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            [Id] = null,
            ["00000000-0000-0000-0000-000000000000"] = "command-id-required",
            ["5a1d6a3e-54c1-8d0e-9b0f-0d6c1b7a8541"] = "client-ids-not-version-8",
        };
        foreach (var (id, rule) in given)
        {
            var (read, problem) = Read(command, input.Replace("IT", id, StringComparison.Ordinal));

            Assert.Equal(rule, problem?.Rule);
            Assert.Equal(rule is null, read is not null);
        }
    }

    [Fact]
    public void WPH35_a_partner_command_has_the_members_its_manifest_names()
    {
        // [SCENARIO] WPH35: also for a command another extension declares.
        var (command, none) = Read("acme.send", """{"note":"a","commandId":"ID"}""");
        var (_, unknown) = Read("acme.send", """{"commandId":"ID","note":"a","other":1}""");
        var (_, cased) = Read("acme.send", """{"commandId":"ID","Note":"a"}""");
        var (_, noId) = Read("acme.send", """{"note":"a"}""");
        var (_, noObject) = Read("acme.send", "[]");

        Assert.Null(none);
        Assert.Equal((new Guid(Id), "acme.send"), (command?.CommandId, (command as PartnerCommand)?.ContractName));
        Assert.Equal(("schema", "other"), (unknown?.Rule, unknown?.Member));
        Assert.Equal(("schema", "Note"), (cased?.Rule, cased?.Member));
        Assert.Equal("command-id-required", noId?.Rule);
        Assert.Equal("schema", noObject?.Rule);
    }

    [Fact]
    public void WPH33_an_internal_command_and_one_nobody_registered_are_not_read()
    {
        // [SCENARIO] WPH33
        Assert.Equal("internal-command", Read("reader.internal", """{"commandId":"ID"}""").Problem?.Rule);
        Assert.Equal("plugin-output-valid", Read("reader.unknown", """{"commandId":"ID"}""").Problem?.Rule);
        Assert.Equal("plugin-output-valid", PluginCommandReader.Read(null, "reader.send", JsonElement.Parse("{}")).Problem?.Rule);
    }

    public enum Size
    {
        Small,
        Large,
    }

    [ContractName("reader.send")]
    public sealed record Send(Guid CommandId, string Text, decimal Amount, Size Size = Size.Small, string? Note = null, [ServerFilled] string? Secret = null) : Command(CommandId);

    [ContractName("reader.internal")]
    [InternalCommand]
    public sealed record Internal(Guid CommandId) : Command(CommandId);

    private sealed class Commands : IModule
    {
        public string Name => "acme";

        public void Register(IModuleBuilder builder)
        {
            var label = new Dictionary<string, string>(StringComparer.Ordinal) { ["en"] = "Send" };
            builder
                .Handle<Send>((_, _) => Decision.None)
                .Handle<Internal>((_, _) => Decision.None)
                .PartnerCommand(new PartnerCommandDefinition("acme", "acme.send", label, label, [new PartnerFieldDefinition("note", "text") { Labels = label }]), (_, _) => Decision.None);
        }
    }
}
