using System.Text.Json;
using NewDay.Kernel;
using NewDay.Kernel.Testing;

namespace NewDay.Plugins.Tests;

/// <summary>
/// Spec docs/specs/wasm-plugin-host.md erratum #1012, WPH43 and WPH45: an extension's contributor adds events its own package declares, to
/// the package's own stream of the command's company, and nothing else. What it may add is WPH25 (<see cref="WasmExtensionHooksTests"/>).
/// <see cref="Scenario"/> simulates and executes every plan and compares the two.
/// </summary>
public sealed class PluginContributorTests
{
    private const string Noted = "acme.answers.noted";

    private static readonly string Company = TestContexts.Default.Company.Value.ToString("D");

    /// <summary>What a contributor returns that adds one event; COMPANY and OTHER stand for the command's company and another one.</summary>
    private static string Event(string name, string category, string key)
    {
        var id = key.Replace("COMPANY", Company, StringComparison.Ordinal).Replace("OTHER", Guid.Empty.ToString("D"), StringComparison.Ordinal);
        return $$$"""{"stream":{"category":"{{{category}}}","key":"{{{id}}}"},"eventType":"{{{name}}}","payload":{"accountNo":"A1","amount":"10"}}""";
    }

    /// <summary>A deposit of 10 to account A1, on which the extension answers so; it declares the events given.</summary>
    private static ScenarioResult Deposit(string answer, params string[] declared)
    {
        using var plugin = AnsweringPlugin.Module(declared, (new ExtensionHookDeclaration(ExtensionHookKind.Contributor, "toy.deposit", "contribute"), answer));
        return Scenario.For(new PluginTestDomainModule(), new OtherPackage(), plugin)
            .Given(PluginTestDomainModule.Account("A1"), new AccountOpened("A1", "Alice"))
            .When(new Deposit(Guid.NewGuid(), "A1", 10m));
    }

    /// <summary>The rule of the refusal, which names the extension, its function and the event; nothing of the command is stored.</summary>
    private static string? Refused(ScenarioResult result, string name)
    {
        result.ThenRefused(PluginErrorCodes.InvalidOutput);
        Assert.False(result.Executed.Committed);
        var error = Assert.Single(result.Executed.Errors);
        Assert.Equal((AnsweringPlugin.Id, "contribute", name), (error.Args?["plugin"], error.Args?["function"], error.Args?.GetValueOrDefault("event")));
        Assert.Contains($"'{AnsweringPlugin.Id}'", error.Message, StringComparison.Ordinal);
        Assert.Equal(0m, result.Kernel.State<ToyAccount>(PluginTestDomainModule.Account("A1"))!.Balance);
        Assert.Null(result.Kernel.State<FlagLog>(PluginTestDomainModule.Flags()));
        return error.Rule;
    }

    [Theory]
    [InlineData("toy-policy.large-deposit-flagged", "toy-policy.flags", "all")]
    [InlineData("toy.deposited", "toy.account", "A1")]
    [InlineData("toy.deposited", "acme.answers.log", "COMPANY:A1")]
    [InlineData("acme.other.noted", "acme.other.log", "COMPANY:A1")]
    [InlineData("acme.answers.unknown", "acme.answers.log", "COMPANY:A1")]
    public void WPH43_a_contributor_adds_no_event_its_package_does_not_declare(string name, string category, string key)
    {
        // [SCENARIO] WPH43: one of ours, another package's or one nobody declares; the package declares events or brings hooks only.
        var answer = $$"""{"events":[{{Event(name, category, key)}}]}""";

        Assert.Equal("partner-owns-event", Refused(Deposit(answer), name));
        Assert.Equal("partner-owns-event", Refused(Deposit(answer, Noted), name));
    }

    [Theory]
    [InlineData("toy-policy.flags", "all")]
    [InlineData("toy.account", "A1")]
    [InlineData("toy.settings", "default")]
    [InlineData("period", "COMPANY")]
    [InlineData("acme.other.log", "COMPANY:A1")]
    [InlineData("acme.answers.unknown", "COMPANY:A1")]
    public void WPH43_it_adds_its_event_to_no_other_stream(string category, string key)
    {
        // [SCENARIO] WPH43
        Assert.Equal("partner-owns-category", Refused(Deposit($$"""{"events":[{{Event(Noted, category, key)}}]}""", Noted), Noted));
    }

    [Theory]
    [InlineData("OTHER:A1")]
    [InlineData("A1")]
    [InlineData("COMPANY")]
    [InlineData("COMPANY:")]
    [InlineData("00000000-0000-0000-0000-0000000000C1:A1")]
    public void WPH43_the_stream_is_one_of_the_commands_company(string key)
    {
        // [SCENARIO] WPH43
        Assert.Equal("partner-company-isolation", Refused(Deposit($$"""{"events":[{{Event(Noted, AnsweringPlugin.Log, key)}}]}""", Noted), Noted));
    }

    [Theory]
    [InlineData(Noted, 1)]
    [InlineData(Noted + "@3", 3)]
    public void WPH43_its_event_is_stored_with_the_version_it_is_declared_in(string declared, int version)
    {
        // [SCENARIO] WPH43
        var log = StreamId.For(AnsweringPlugin.Log, $"{Company}:A1");
        var payload = JsonElement.Parse("""{"accountNo":"A1","amount":"10"}""");

        Deposit($$"""{"events":[{{Event(Noted, AnsweringPlugin.Log, "COMPANY:A1")}}]}""", declared)
            .ThenEventsIn(log, new PartnerEvent(Noted, version, payload))
            .ThenState(log, new PartnerRecordState(AnsweringPlugin.Log, version, payload));
    }

    [Fact]
    public void WPH43_one_event_that_is_not_its_own_refuses_all_it_adds()
    {
        // [SCENARIO] WPH43
        var result = Deposit($$"""{"events":[{{Event(Noted, AnsweringPlugin.Log, "COMPANY:A1")}},{{Event("toy.deposited", "toy.account", "A1")}}]}""", Noted);

        Assert.Equal("partner-owns-event", Refused(result, "toy.deposited"));
        Assert.Null(result.Kernel.State<PartnerRecordState>(StreamId.For(AnsweringPlugin.Log, $"{Company}:A1")));
    }

    [Fact]
    public void WPH43_an_extension_compiled_with_the_kit_is_held_to_the_same()
    {
        // [SCENARIO] WPH43: this one adds an event of the toy module to a deposit of 10,000 or more.
        var (key, trust) = PluginTestFixtures.CreateTrust();
        using var plugin = new WasmPluginModule(
            PluginTestFixtures.CreateSignedBundle("acme.contributor", PluginTestFixtures.TestHooksWasm, key, [new ExtensionHookDeclaration(ExtensionHookKind.Contributor, "toy.deposit", "contribute_large_deposit")]), trust);

        ScenarioResult Deposit(decimal amount) => Scenario.For(new PluginTestDomainModule(), plugin)
            .Given(PluginTestDomainModule.Account("A1"), new AccountOpened("A1", "Alice"))
            .When(new Deposit(Guid.NewGuid(), "A1", amount));

        Deposit(9_999m).ThenEvents(new Deposited("A1", 9_999m));
        var error = Assert.Single(Deposit(10_000m).ThenRefused(PluginErrorCodes.InvalidOutput).Executed.Errors);
        Assert.Equal(("partner-owns-event", "acme.contributor", "toy-policy.large-deposit-flagged"), (error.Rule, error.Args?["plugin"], error.Args?.GetValueOrDefault("event")));
    }

    [Fact]
    public void WPH45_a_contributor_adds_no_ledger_line_and_no_record()
    {
        // [SCENARIO] WPH45: both are ignored in what an extension returns.
        Deposit("""{"events":[],"journalEntries":[{"date":"2026-11-01","lines":[{"account":"1000","amount":"10"},{"account":"3000","amount":"-10"}]}],"records":[{"record":"toy.settings/default","state":{"fee":"1"}}]}""")
            .ThenEvents(new Deposited("A1", 10m))
            .ThenJournal()
            .ThenState<ToySettings>(PluginTestDomainModule.Settings(), null);
    }

    [Fact]
    public void WPH43_an_extension_that_declares_another_modules_event_as_its_own_is_refused_when_it_is_checked()
    {
        // [SCENARIO] WPH43: what the manifest shows is refused before the package is installed or mounted.
        var (bundle, trust) = AnsweringPlugin.Package(["toy.deposited"], (new ExtensionHookDeclaration(ExtensionHookKind.Contributor, "toy.deposit", "contribute"), "{}"));

        var error = Assert.Single(ExtensionPackageVerifier.Verify(bundle, trust).Errors);

        Assert.Equal((PluginErrorCodes.InvalidManifest, "Partner event 'toy.deposited' must be a contract name starting with 'acme.answers.'."), (error.Code, error.Message));
    }

    /// <summary>Another package, with an event of its own.</summary>
    private sealed class OtherPackage : IPartnerModule
    {
        private static readonly Dictionary<string, string> Label = new(StringComparer.Ordinal) { ["en"] = "Noted" };

        public string Name => "acme.other";

        public void Register(IModuleBuilder builder) => builder
            .Projection<PartnerRecordState>("acme.other.log", (state, _) => state)
            .PartnerEvent(new PartnerEventDefinition(Name, "acme.other.noted", 1, Label, Label, []));
    }
}
