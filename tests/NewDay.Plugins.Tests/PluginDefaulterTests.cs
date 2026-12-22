using System.Text.Json;
using NewDay.Kernel;
using NewDay.Kernel.Testing;

namespace NewDay.Plugins.Tests;

/// <summary>
/// Spec docs/specs/wasm-plugin-host.md erratum #854, WPH39–WPH41, for a plugin's defaulter: it changes the members it claims and no
/// other, none the server fills, and what it writes is read as strictly as a command it sends. <see cref="Scenario"/> simulates and
/// executes every plan and compares the two.
/// </summary>
public sealed class PluginDefaulterTests
{
    private const string Id = "5a1d6a3e-54c1-5d0e-9b0f-0d6c1b7a8541";

    // As the platform sends it: with the member the server fills, the title left out.
    private static readonly SendInvite Invite = new(new Guid(Id), "Alice", KeyHash: "h");

    private static PartnerCommand Inspect { get; } = new(
        new Guid(Id), "acme-quality.inspect", JsonElement.Parse($$"""{"commandId":"{{Id}}","note":"a","count":1}"""));

    private static ScenarioResult Run(Command command, string answer, string[] fields)
    {
        var target = command is PartnerCommand partner ? partner.ContractName : ContractNameAttribute.Of(command.GetType())!;
        using var plugin = AnsweringPlugin.Module((
            new ExtensionHookDeclaration(ExtensionHookKind.Defaulter, target, "fill") { Fields = fields },
            answer.Replace("ID", Id, StringComparison.Ordinal)));
        return Scenario.For(new InviteToys(), new QualityToys(), plugin).When(command);
    }

    /// <summary>The command as it runs after the defaulter.</summary>
    private static Command Filled(Command command, string answer, params string[] fields)
    {
        var result = Run(command, answer, fields).Executed;
        Assert.True(result.Committed, KernelJson.Canonical(result.Errors));
        return result.Steps[0].Command;
    }

    /// <summary>The rule and the member of the refusal, which names the plugin's function and no field.</summary>
    private static (string? Rule, string? Member) Refused(Command command, string answer, params string[] fields)
    {
        var result = Run(command, answer, fields).ThenRefused(PluginErrorCodes.InvalidOutput);
        Assert.False(result.Executed.Committed);
        var error = Assert.Single(result.Executed.Errors);
        Assert.Equal((null, "fill"), (error.Field, error.Args?["function"]));
        return (error.Rule, error.Args!.GetValueOrDefault("member"));
    }

    [Theory]
    [InlineData("""{"patch":{"keyHash":"x"}}""")]
    [InlineData("""{"patch":{"note":"n","keyHash":null}}""")]
    [InlineData("""{"command":{"commandId":"ID","name":"Alice","keyHash":"x"}}""")]
    [InlineData("""{"command":{"commandId":"ID","name":"Alice","note":"n"}}""")]
    [InlineData("""{"commandId":"ID","name":"Alice","keyHash":"x"}""")]
    public void WPH40_a_defaulter_changes_no_member_the_server_fills(string answer)
    {
        // [SCENARIO] WPH40: in every form it may answer in, also by leaving the member out, and also when it claims the member.
        Assert.Equal(("server-filled", "keyHash"), Refused(Invite, answer, "note"));
        Assert.Equal(("server-filled", "keyHash"), Refused(Invite, answer, "note", "keyHash"));
    }

    [Theory]
    [InlineData("""{"patch":{"name":"Bob"}}""", "name")]
    [InlineData("""{"patch":{"note":"n","fee":"1"}}""", "fee")]
    [InlineData("""{"patch":{"title":null}}""", "title")]
    [InlineData("""{"command":{"commandId":"ID","name":"Bob","keyHash":"h"}}""", "name")]
    [InlineData("""{"commandId":"ID","name":"Alice","title":"t","keyHash":"h"}""", "title")]
    public void WPH40_a_defaulter_changes_no_member_it_does_not_claim(string answer, string member)
    {
        // [SCENARIO] WPH40: a title given as null clears it, which is not the same as one left out.
        Assert.Equal(("defaulter-field-claimed", member), Refused(Invite, answer, "note"));
    }

    [Fact]
    public void WPH40_a_defaulter_that_claims_nothing_changes_nothing()
    {
        // [SCENARIO] WPH40
        Assert.Equal(("defaulter-field-claimed", "note"), Refused(Invite, """{"patch":{"note":"n"}}"""));
        Assert.Equal(Invite, Filled(Invite, """{"patch":{}}"""));
    }

    [Fact]
    public void WPH40_a_defaulter_fills_what_it_claims_and_the_rest_stays_as_it_was()
    {
        // [SCENARIO] WPH40: a claim is compared as at install, without regard to case; a value given back as it was is no change.
        Assert.Equal(Invite with { Note = "n" }, Filled(Invite, """{"patch":{"note":"n"}}""", " Note "));
        Assert.Equal(Invite with { Note = "n" }, Filled(Invite, """{"patch":{"note":"n","name":"Alice","keyHash":"h"}}""", "note"));
        Assert.Equal(Invite with { Note = "n" }, Filled(Invite, """{"command":{"commandId":"ID","name":"Alice","note":"n","keyHash":"h"}}""", "note"));
        Assert.Equal(Invite with { Title = Optional.Clear<string?>() }, Filled(Invite, """{"patch":{"title":null}}""", "title"));
        Assert.Equal(Invite with { Fee = 12.34m }, Filled(Invite, """{"patch":{"fee":"12.340"}}""", "fee"));

        // Only what the plugin writes is its to answer for: this fee was set by a module of ours.
        var exact = Invite with { Fee = 1.005m };
        Assert.Equal(exact with { Note = "n" }, Filled(exact, """{"patch":{"note":"n"}}""", "note"));
    }

    [Fact]
    public void WPH40_a_plugins_defaulter_fills_no_such_member_of_the_plugins_own_follow_up()
    {
        // [SCENARIO] WPH40: the follow-up itself is an ordinary one.
        using var plugin = AnsweringPlugin.Module(
            (new ExtensionHookDeclaration(ExtensionHookKind.SyncReactor, "toy.account-opened", "react"),
                $$$"""{"commands":[{"command":"toy-invite.send","input":{"commandId":"{{{Id}}}","name":"Alice"}}]}"""),
            (new ExtensionHookDeclaration(ExtensionHookKind.Defaulter, "toy-invite.send", "fill") { Fields = ["note"] }, """{"patch":{"keyHash":"x"}}"""));

        var result = Scenario.For(new PluginTestDomainModule(), new InviteToys(), plugin)
            .When(new OpenAccount(Guid.NewGuid(), "A1", "Alice"))
            .ThenRefused(PluginErrorCodes.InvalidOutput);

        var error = Assert.Single(result.Executed.Errors);
        Assert.Equal(("server-filled", "toy-invite.send", "keyHash"), (error.Rule, error.Args?["command"], error.Args?["member"]));
        Assert.Null(result.Kernel.State<ToyAccount>(PluginTestDomainModule.Account("A1")));
    }

    [Theory]
    [InlineData("""{"patch":{"fee":"1.005"}}""", "scale", "fee")]
    [InlineData("""{"patch":{"fee":1.005}}""", "scale", "fee")]
    [InlineData("""{"patch":{"fee":"1,5"}}""", "schema", null)]
    [InlineData("""{"patch":{"note":1}}""", "schema", null)]
    [InlineData("""{"patch":{"name":null}}""", "schema", null)]
    [InlineData("""{"patch":{"other":1}}""", "schema", null)]
    [InlineData("""{"patch":{"Note":"n"}}""", "schema", null)]
    public void WPH41_what_a_defaulter_writes_is_read_as_strictly_as_a_command_it_sends(string answer, string rule, string? member)
    {
        // [SCENARIO] WPH41
        Assert.Equal((rule, member), Refused(Invite, answer, "note", "name", "fee"));
    }

    [Fact]
    public void WPH40_WPH41_a_partner_commands_defaulter_is_held_to_the_same()
    {
        // [SCENARIO] WPH40, WPH41: a number written as text is stored as the number REST would give.
        var filled = Assert.IsType<PartnerCommand>(Filled(Inspect, """{"patch":{"price":"12.340"}}""", "Price"));

        Assert.Equal($$"""{"commandId":"{{Id}}","note":"a","count":1,"price":12.340}""", JsonSerializer.Serialize(filled.Payload));
        Assert.Equal(("defaulter-field-claimed", "note"), Refused(Inspect, """{"patch":{"note":"b"}}""", "price"));
        Assert.Equal(("defaulter-field-claimed", "count"), Refused(Inspect, """{"command":{"commandId":"ID","note":"a","count":2}}""", "price"));
        Assert.Equal(("defaulter-field-claimed", "note"), Refused(Inspect, """{"commandId":"ID","note":"b","count":1}""", "price"));
        Assert.Equal(("scale", "price"), Refused(Inspect, """{"patch":{"price":"1.005"}}""", "price"));
        Assert.Equal(("schema", "size"), Refused(Inspect, """{"patch":{"size":"huge"}}""", "size"));
        Assert.Equal(("schema", "other"), Refused(Inspect, """{"patch":{"other":1}}""", "price"));
        Assert.Equal(("required", "note"), Refused(Inspect, """{"patch":{"note":null}}""", "note"));
    }

    [Theory]
    [InlineData("approval.approve")]
    [InlineData("company.archive")]
    [InlineData("company.unarchive")]
    [InlineData("extensions.uninstall")]
    [InlineData("feature.enable")]
    [InlineData("identity.invite-person")]
    [InlineData("notice.dismiss")]
    [InlineData("person-data.erase")]
    [InlineData("policy.update")]
    [InlineData("release-ring.set")]
    [InlineData("rule-binding.set")]
    [InlineData("schedule.create")]
    [InlineData("schema.add-field")]
    public void WPH39_an_extension_with_a_defaulter_on_a_command_no_extension_sends_is_not_mounted(string command)
    {
        // [SCENARIO] WPH39: whether the command is installed or not; the refusal at install is in DefaulterInstallTests.
        var error = Assert.Throws<InvalidOperationException>(() => AnsweringPlugin.Module((
            new ExtensionHookDeclaration(ExtensionHookKind.Defaulter, command, "fill") { Fields = ["note"] }, "{}")));

        Assert.Contains("extensions.defaulter-not-allowed", error.Message, StringComparison.Ordinal);
        Assert.Contains($"'{command}'", error.Message, StringComparison.Ordinal);
    }
}

[ContractName("toy-invite.send")]
public sealed record SendInvite(
    Guid CommandId, string Name, string? Note = null, Optional<string?>? Title = null, [Scale(2)] decimal Fee = 0m, [ServerFilled] string? KeyHash = null) : Command(CommandId);

/// <summary>A command with a member the server fills, one that tells null from left out, and an amount.</summary>
public sealed class InviteToys : IModule
{
    public string Name => "invite-toys";

    public void Register(IModuleBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.Handle<SendInvite>((_, _) => Decision.None);
    }
}
