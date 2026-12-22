using System.Text.Json;
using NewDay.Contracts;
using NewDay.Kernel;

namespace NewDay.Plugins.Tests;

/// <summary>
/// Spec docs/specs/wasm-plugin-host.md erratum #854, beside its scenarios (<see cref="WasmFollowUpReadingTests"/>,
/// <see cref="PluginFollowUpCommandTests"/>): a command a plugin sends is read as strictly as one from outside, so a member is known by its
/// exact name only, its values are the ones it takes, and its id is its own.
/// </summary>
public sealed class PluginCommandReaderTests
{
    private const string Id = "5a1d6a3e-54c1-5d0e-9b0f-0d6c1b7a8541";

    private static readonly ModuleCatalog Catalog = ModuleCatalog.Build([new Commands(), new QualityToys()]);

    // As the API reads it. From a catalog without Price, whose lines contain lines: such a command can have no contract.
    private static readonly CommandContract Inspect = ContractSet.Generate(ModuleCatalog.Build([new QualityToys()])).FindCommand("acme-quality.inspect")!;

    private static JsonElement Json(string input) => JsonElement.Parse(input.Replace("ID", Id, StringComparison.Ordinal));

    private static (Command? Command, PluginCommandProblem? Problem) Read(string command, string input) =>
        PluginCommandReader.Read(Catalog, command, Json(input));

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
        var (_, twice) = Read("acme.send", """{"commandId":"ID","note":"a","note":"b"}""");
        var (_, twoIds) = Read("acme.send", """{"commandId":"ID","note":"a","commandId":"ID"}""");

        Assert.Null(none);
        Assert.Equal((new Guid(Id), "acme.send"), (command?.CommandId, (command as PartnerCommand)?.ContractName));
        Assert.Equal(("schema", "other"), (unknown?.Rule, unknown?.Member));
        Assert.Equal(("schema", "Note"), (cased?.Rule, cased?.Member));
        Assert.Equal("command-id-required", noId?.Rule);
        Assert.Equal("schema", noObject?.Rule);
        Assert.Equal(("schema", "note"), (twice?.Rule, twice?.Member));
        Assert.Equal(("schema", "commandId"), (twoIds?.Rule, twoIds?.Member));
    }

    [Fact]
    public void WPH33_an_internal_command_and_one_nobody_registered_are_not_read()
    {
        // [SCENARIO] WPH33
        Assert.Equal("internal-command", Read("reader.internal", """{"commandId":"ID"}""").Problem?.Rule);
        Assert.Equal("plugin-output-valid", Read("reader.unknown", """{"commandId":"ID"}""").Problem?.Rule);
        Assert.Equal("plugin-output-valid", PluginCommandReader.Read(null, "reader.send", JsonElement.Parse("{}")).Problem?.Rule);

        // [SCENARIO] WPH39: a family is refused by its name, whoever has the command.
        Assert.Equal("reserved-command", Read("schedule.unknown", """{"commandId":"ID"}""").Problem?.Rule);
    }

    [Theory]
    [InlineData("""{"commandId":"ID","amount":"12.345"}""", "amount")]
    [InlineData("""{"commandId":"ID","amount":12.345}""", "amount")]
    [InlineData("""{"commandId":"ID","amount":1e-3}""", "amount")]
    [InlineData("""{"commandId":"ID","amount":"1","limit":"0.001"}""", "limit")]
    [InlineData("""{"commandId":"ID","amount":"1","lines":[{"unit":"1"},{"unit":"1.005"}]}""", "lines[1].unit")]
    [InlineData("""{"commandId":"ID","amount":"1","lines":[{"unit":"1","parts":[{"unit":"1","discount":0.001}]}]}""", "lines[0].parts[0].discount")]
    [InlineData("""{"commandId":"ID","amount":"1","byCode":{"a":{"unit":"1"},"b":{"unit":"1.005"}}}""", "byCode.b.unit")]
    public void WPH41_a_decimal_has_no_more_decimals_than_its_member_takes(string input, string member)
    {
        // [SCENARIO] WPH41: written as text and as a number, in the command and in what is inside it.
        var (command, problem) = Read("reader.price", input);

        Assert.Null(command);
        Assert.Equal(("scale", member), (problem?.Rule, problem?.Member));
    }

    [Theory]
    [InlineData("\"12.340\"")]
    [InlineData("12.340")]
    [InlineData("1234e-2")]
    public void WPH41_trailing_zeros_are_no_decimals(string amount)
    {
        // [SCENARIO] WPH41
        var (command, problem) = Read("reader.price", $$"""{"commandId":"ID","amount":{{amount}},"limit":null,"lines":[{"unit":{{amount}}}]}""");

        Assert.Null(problem);
        Assert.Equal((12.34m, 12.34m), ((command as Price)?.Amount, (command as Price)?.Lines?[0].Unit));
    }

    [Theory]
    [InlineData("""{"commandId":"ID","count":1}""", "required", "note")]
    [InlineData("""{"commandId":"ID","note":null,"count":1}""", "required", "note")]
    [InlineData("""{"commandId":"ID","note":"a","count":1,"size":null}""", "required", "size")]
    [InlineData("""{"commandId":"ID","note":5,"count":1}""", "schema", "note")]
    [InlineData("""{"commandId":"ID","note":"a","count":1.5}""", "schema", "count")]
    [InlineData("""{"commandId":"ID","note":"a","count":"x"}""", "schema", "count")]
    [InlineData("""{"commandId":"ID","note":"a","count":1,"price":true}""", "schema", "price")]
    [InlineData("""{"commandId":"ID","note":"a","count":1,"price":"1,5"}""", "schema", "price")]
    [InlineData("""{"commandId":"ID","note":"a","count":1,"price":1.005}""", "scale", "price")]
    [InlineData("""{"commandId":"ID","note":"a","count":1,"size":"huge"}""", "schema", "size")]
    [InlineData("""{"commandId":"ID","note":"a","count":1,"on":"2026-13-01"}""", "schema", "on")]
    [InlineData("""{"commandId":"ID","note":"a","count":1,"urgent":"true"}""", "schema", "urgent")]
    [InlineData("""{"commandId":"ID","note":"a","count":1,"item":"x"}""", "schema", "item")]
    [InlineData("""{"commandId":"ID","note":"a","count":1,"other":1}""", "schema", "other")]
    public void WPH41_a_partner_commands_values_are_checked_as_over_rest(string input, string rule, string member)
    {
        // [SCENARIO] WPH41: the reader of the API gives the same rule for the same member.
        var (command, problem) = Read("acme-quality.inspect", input);
        var error = Assert.Single(CommandReader.Read(Inspect, Json(input)).Errors);

        Assert.Null(command);
        Assert.Equal((rule, member), (problem?.Rule, problem?.Member));
        Assert.Equal((rule, member), (error.Rule, error.Field));
    }

    [Theory]
    [InlineData("""{"commandId":"ID","note":"a","count":"1.5"}""", "schema", "count")]
    [InlineData("""{"commandId":"ID","note":"a","count":" 1"}""", "schema", "count")]
    [InlineData("""{"commandId":"ID","note":"a","count":"1","price":"1.005"}""", "scale", "price")]
    [InlineData("""{"commandId":"ID","note":"a","count":"1","price":""}""", "schema", "price")]
    public void WPH41_a_partner_commands_number_may_be_text_but_must_be_a_number(string input, string rule, string member)
    {
        // [SCENARIO] WPH41: what is stored then is the number, see PluginFollowUpCommandTests.
        var (command, problem) = Read("acme-quality.inspect", input);

        Assert.Null(command);
        Assert.Equal((rule, member), (problem?.Rule, problem?.Member));
    }

    [Fact]
    public void WPH41_a_partner_command_takes_every_kind_of_value()
    {
        // [SCENARIO] WPH41, the control: read as sent, numbers as numbers.
        const string input = """{"commandId":"ID","note":"5","count":3,"price":null,"size":"large","on":"2026-12-01","urgent":true,"item":"ID"}""";

        var (command, problem) = Read("acme-quality.inspect", input);

        Assert.Null(problem);
        Assert.Equal(Json(input).GetRawText(), JsonSerializer.Serialize((command as PartnerCommand)?.Payload));
    }

    public enum Size
    {
        Small,
        Large,
    }

    [ContractName("reader.send")]
    public sealed record Send(Guid CommandId, string Text, decimal Amount, Size Size = Size.Small, string? Note = null, [ServerFilled] string? Secret = null) : Command(CommandId);

    [ContractName("reader.price")]
    public sealed record Price(
        Guid CommandId,
        [Scale(2)] decimal Amount,
        [Scale(2)] Optional<decimal?>? Limit = null,
        IReadOnlyList<PriceLine>? Lines = null,
        IReadOnlyDictionary<string, PriceLine>? ByCode = null) : Command(CommandId);

    public sealed record PriceLine([Scale(2)] decimal Unit, [Scale(2)] decimal? Discount = null, IReadOnlyList<PriceLine>? Parts = null);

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
                .Handle<Price>((_, _) => Decision.None)
                .Handle<Internal>((_, _) => Decision.None)
                .PartnerCommand(new PartnerCommandDefinition("acme", "acme.send", label, label, [new PartnerFieldDefinition("note", "text") { Labels = label }]), (_, _) => Decision.None);
        }
    }
}
