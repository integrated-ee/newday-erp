using System.Text.Json;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Plugins.Tests.PluginTestDomainModule;

namespace NewDay.Plugins.Tests;

/// <summary>
/// Spec docs/specs/wasm-plugin-host.md erratum #854, WPH38, WPH39, WPH41 and WPH42: which commands a plugin may send as a follow-up, and
/// that their values are read as strictly as over REST. The plugin (<see cref="AnsweringPlugin"/>) answers an opened account with the
/// command a test gives. <see cref="Scenario"/> simulates and executes every plan and compares the two.
/// </summary>
public sealed class PluginFollowUpCommandTests
{
    private const string Id = "5a1d6a3e-54c1-5d0e-9b0f-0d6c1b7a8541";

    private static IModule[] Modules =>
    [
        new PluginTestDomainModule(), new PolicyModule(), new SchedulerModule(), new ExtensionsModule(), new FeatureFlagsModule(), new CustomFieldsModule(),
        new CompanyArchiveModule(), new Offers<SetRuleBinding>("rules"), new Offers<ErasePersonalData>("people"), new FollowUpToys(inProcess: false), new QualityToys(),
    ];

    private static CreateSchedule Schedule => new(
        Guid.NewGuid(), "s1", "Nightly", [new ScheduledStep("toy-version.save-card", JsonElement.Parse("""{"cardNo":"C1","text":"night"}"""))], new Recurrence("0 17 * * *", "Europe/Berlin"));

    private static WasmPluginModule Sends(string command, string input) => AnsweringPlugin.Module((
        new ExtensionHookDeclaration(ExtensionHookKind.SyncReactor, "toy.account-opened", "react"),
        $$"""{"commands":[{"command":"{{command}}","input":{{input.Replace("ID", Id, StringComparison.Ordinal)}}}]}"""));

    /// <summary>Opens an account; the plugin's follow-up refuses the plan, and nothing of it is kept.</summary>
    private static TypedError Refused(string command, string input)
    {
        using var plugin = Sends(command, input);

        var result = Scenario.For([.. Modules, plugin])
            .GivenExecuted(new SaveVersionCard(Guid.NewGuid(), "C1", "first"), new SaveVersionCard(Guid.NewGuid(), "C1", "second"), Schedule)
            .When(new OpenAccount(Guid.NewGuid(), "A1", "Alice"))
            .ThenRefused(PluginErrorCodes.InvalidOutput);

        Assert.False(result.Executed.Committed);
        Assert.Equal(3, result.Kernel.Audit.Count);
        Assert.Equal(new VersionCard("second"), result.Kernel.State<VersionCard>(Card("C1")));
        Assert.Null(result.Kernel.State<ToyAccount>(Account("A1")));
        var error = Assert.Single(result.Executed.Errors);
        Assert.Null(error.Field);
        Assert.Equal((command, "react"), (error.Args?["command"], error.Args?["function"]));
        return error;
    }

    private static ExecutionResult Runs(string command, string input, params IModule[] more)
    {
        using var plugin = Sends(command, input);
        var result = Scenario.For([.. Modules, .. more, plugin]).When(new OpenAccount(Guid.NewGuid(), "A1", "Alice")).Executed;
        Assert.True(result.Committed, KernelJson.Canonical(result.Errors));
        return result;
    }

    [Theory]
    [InlineData("record.restore-version", """{"commandId":"ID","record":"toy-version.card/C1","version":1}""")]
    [InlineData("period.open", """{"commandId":"ID","start":"2026-12-01","end":"2026-12-31"}""")]
    [InlineData("period.soft-close", """{"commandId":"ID","start":"2026-12-01","allowedCommands":[]}""")]
    public void WPH38_a_plugins_follow_up_is_a_command_the_server_offers(string command, string input)
    {
        // [SCENARIO] WPH38: no module of this server offers these commands of the kernel to anybody outside it.
        Assert.Equal("command-offered", Refused(command, input).Rule);
    }

    [Fact]
    public void WPH38_a_command_of_the_kernel_that_a_module_offers_runs()
    {
        // [SCENARIO] WPH38, the control: the same follow-up, now offered.
        var result = Runs("period.open", """{"commandId":"ID","start":"2026-12-01","end":"2026-12-31"}""", new Offers<OpenPeriod>("periods"));

        Assert.Equal(new OpenPeriod(new Guid(Id), new DateOnly(2026, 12, 1), new DateOnly(2026, 12, 31)), result.Steps[1].Command);
    }

    [Theory]
    [InlineData("approval.approve", """{"commandId":"ID","approvalId":"ID"}""")]
    [InlineData("approval.reject", """{"commandId":"ID","approvalId":"ID","reason":"not-needed"}""")]
    [InlineData("policy.update", """{"commandId":"ID","rules":[]}""")]
    [InlineData("notice.dismiss", """{"commandId":"ID","noticeId":"ID"}""")]
    [InlineData("rule-binding.set", """{"commandId":"ID","slot":"rule-test.pricing","provider":"built-in"}""")]
    [InlineData("schedule.pause", """{"commandId":"ID","code":"s1"}""")]
    [InlineData("schedule.record-run", """{"commandId":"ID","code":"s1","occurrence":"2099-01-01T00:00:00Z","outcome":"missed","planId":null,"errors":[]}""")]
    [InlineData("extensions.uninstall", """{"commandId":"ID","extensionId":"acme.other"}""")]
    [InlineData("identity.toy-grant", """{"commandId":"ID"}""")]
    [InlineData("person-data.erase", """{"commandId":"ID","subjects":[{"kind":"customer","id":"ID"}]}""")]
    [InlineData("feature.enable", """{"commandId":"ID","feature":"toy-preview"}""")]
    [InlineData("release-ring.set", """{"commandId":"ID","ring":"early"}""")]
    [InlineData("schema.remove-field", """{"commandId":"ID","entity":"customer","name":"region"}""")]
    [InlineData("company.archive", """{"commandId":"ID"}""")]
    [InlineData("company.unarchive", """{"commandId":"ID"}""")]
    public void WPH39_a_plugin_sends_no_command_that_people_decide_about(string command, string input)
    {
        // [SCENARIO] WPH39: also one the server offers to a person.
        Assert.Equal("reserved-command", Refused(command, input).Rule);
    }

    [Fact]
    public void WPH41_a_follow_ups_values_are_read_as_strictly_as_over_rest()
    {
        // [SCENARIO] WPH41: that such a follow-up refuses the plan; every kind of value is in PluginCommandReaderTests.
        var decimals = Refused("toy-lines.send", """{"commandId":"ID","total":"1","lines":[{"unitPrice":"1.005"}]}""");
        var partner = Refused("acme-quality.inspect", """{"commandId":"ID","count":1}""");

        Assert.Equal(("scale", "lines[0].unitPrice"), (decimals.Rule, decimals.Args?["member"]));
        Assert.Equal(("required", "note"), (partner.Rule, partner.Args?["member"]));
    }

    [Fact]
    public void WPH41_a_partner_command_a_plugin_sends_is_kept_as_one_sent_over_rest()
    {
        // [SCENARIO] WPH41: a plugin writes numbers as text; the command that runs, is stored and is approved has numbers.
        var result = Runs("acme-quality.inspect", """{"commandId":"ID","note":"5","count":"3","price":"12.340"}""");

        var command = Assert.IsType<PartnerCommand>(result.Steps[1].Command);
        Assert.Equal($$"""{"commandId":"{{Id}}","note":"5","count":3,"price":12.340}""", JsonSerializer.Serialize(command.Payload));
    }

    [Fact]
    public void WPH42_an_approval_whose_run_breaks_the_rule_is_not_approved_and_stays_pending()
    {
        // [SCENARIO] WPH42: asked for before the rule, when this follow-up was still taken, and approved after it.
        IModule[] modules = [new PluginTestDomainModule(), new PolicyModule()];
        var before = new InMemoryKernel([.. modules, new FollowUpToys(inProcess: true)]);
        var rule = new PolicyRule("accounts", ActorKind.Person, "toy.open-account", AutonomyLevel.ApprovalRequired);
        Assert.True(before.Execute(TestContexts.SignedIn(before.UtcNow), CommandPlan.Of(new UpdatePolicy(Guid.NewGuid(), [rule]))).Committed);
        var asked = before.Execute(TestContexts.Default, CommandPlan.Of(new OpenAccount(Guid.NewGuid(), "A1", "Alice")));
        var approval = asked.Policy?.ApprovalId ?? throw new InvalidOperationException(KernelJson.Canonical(asked.Errors));
        var stream = Approvals.Stream(TestContexts.Default.Company, approval);
        Assert.Equal("toy-bonus.record", Assert.Single(before.State<ApprovalState>(stream)!.FollowUps!).Command);

        using var plugin = Sends("toy-bonus.record", """{"commandId":"ID","accountNo":"A1"}""");
        var kernel = before.Replay(ModuleCatalog.Build([.. modules, new FollowUpToys(inProcess: false), plugin]));
        var approver = TestContexts.SignedIn(kernel.UtcNow, TestContexts.Default with { Actor = new Actor("approver", ActorKind.Person) });
        var log = kernel.Log.Count;
        var approve = CommandPlan.Of(new ApproveApproval(Guid.NewGuid(), approval));

        foreach (var result in new[] { kernel.Simulate(approver, approve), kernel.Execute(approver, approve) })
        {
            var error = Assert.Single(result.Errors);
            Assert.False(result.Committed);
            Assert.Equal((PluginErrorCodes.InvalidOutput, "internal-command"), (error.Code, error.Rule));
        }

        Assert.Equal((log, ApprovalStatus.Pending), (kernel.Log.Count, kernel.State<ApprovalState>(stream)?.Status));
        Assert.Null(kernel.State<ToyAccount>(Account("A1")));

        // A person can still reject it.
        Assert.True(kernel.Execute(approver, CommandPlan.Of(new RejectApproval(Guid.NewGuid(), approval, RejectionReason.NotNeeded))).Committed);
        Assert.Equal(ApprovalStatus.Rejected, kernel.State<ApprovalState>(stream)?.Status);
    }

    /// <summary>A module that offers a command of the kernel.</summary>
    private sealed class Offers<TCommand>(string name) : IModule
        where TCommand : Command
    {
        public string Name => name;

        public void Register(IModuleBuilder builder) => builder.Surface<TCommand>();
    }
}

[ContractName("toy-lines.send")]
public sealed record SendLines(Guid CommandId, [Scale(2)] decimal Total, IReadOnlyList<SendLine> Lines) : Command(CommandId);

public sealed record SendLine([Scale(2)] decimal UnitPrice, [Scale(2)] decimal? Discount = null);

[ContractName("toy-bonus.record")]
[InternalCommand]
public sealed record RecordBonus(Guid CommandId, string AccountNo) : Command(CommandId);

[ContractName("identity.toy-grant")]
public sealed record ToyGrant(Guid CommandId) : Command(CommandId);

/// <summary>Commands for a plugin to send. In process, the module itself answers an opened account with its internal command.</summary>
public sealed class FollowUpToys(bool inProcess) : IModule
{
    public string Name => "follow-up-toys";

    public void Register(IModuleBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder
            .Handle<SendLines>((_, _) => Decision.None)
            .Handle<ToyGrant>((_, _) => Decision.None)
            .Handle<RecordBonus>((c, _) => Decision.Save(Card(c.AccountNo), new VersionCard("bonus")));
        if (inProcess)
        {
            builder.ReactByName("toy.account-opened", (e, _) => [new RecordBonus(new Guid("5a1d6a3e-54c1-5d0e-9b0f-0d6c1b7a8541"), ((AccountOpened)e).AccountNo)]);
        }
    }
}

/// <summary>A command another extension declares, with a field of each kind a plugin may get wrong.</summary>
public sealed class QualityToys : IModule
{
    private static readonly Dictionary<string, string> Label = new(StringComparer.Ordinal) { ["en"] = "Inspect" };

    public string Name => "acme-quality";

    public void Register(IModuleBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        PartnerFieldDefinition[] fields =
        [
            new("note", "text") { Labels = Label },
            new("count", "integer") { Labels = Label },
            new("price", "number") { Labels = Label, Scale = 2, Required = false, Nullable = true },
            new("size", "enum") { Labels = Label, Options = ["small", "large"], Required = false },
            new("on", "date") { Labels = Label, Required = false },
            new("urgent", "boolean") { Labels = Label, Required = false },
            new("item", "uuid") { Labels = Label, Required = false },
        ];
        builder.PartnerCommand(new PartnerCommandDefinition(Name, "acme-quality.inspect", Label, Label, fields), (_, _) => Decision.None);
    }
}
