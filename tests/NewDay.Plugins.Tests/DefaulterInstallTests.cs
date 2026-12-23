using NewDay.Kernel;
using NewDay.Kernel.Testing;

namespace NewDay.Plugins.Tests;

/// <summary>
/// Spec docs/specs/wasm-plugin-host.md WPH37 (#921), WPH39 and WPH40 (#854) at install: an extension fills in values only on commands
/// extensions may change, and says which members it fills. The person who installs it is told, before the server would refuse to start
/// with it. Every install is simulated and executed.
/// </summary>
public sealed class DefaulterInstallTests
{
    private static (ExecutionResult Result, InMemoryKernel Kernel) Install(string command, params string[] fields)
    {
        var (key, trust) = PluginTestFixtures.CreateTrust();
        var bundle = PluginTestFixtures.CreateSignedBundle(
            "acme.filler", PluginTestFixtures.TestHooksWasm, key, [new ExtensionHookDeclaration(ExtensionHookKind.Defaulter, command, "default_open_account") { Fields = fields }]);
        var kernel = new InMemoryKernel(new PluginTestDomainModule(), new PolicyModule(), new InviteToys(), new ExtensionsModule(trust));
        var install = CommandPlan.Of(new InstallExtension(Guid.NewGuid(), bundle.ManifestJson, Convert.ToBase64String(bundle.WasmBytes), bundle.Signature.Value, bundle.Signature.KeyId));

        var simulated = kernel.Simulate(TestContexts.Default, install);
        var executed = kernel.Execute(TestContexts.Default, install);

        Assert.Equal(KernelJson.Canonical(simulated.Errors), KernelJson.Canonical(executed.Errors));
        return (executed, kernel);
    }

    private static TypedError Refused(string command, params string[] fields)
    {
        var (result, kernel) = Install(command, fields);
        Assert.False(result.Committed);
        Assert.Null(kernel.State<ExtensionRegistryState>(ExtensionStreams.Registry(TestContexts.Default.Tenant)));
        return Assert.Single(result.Errors);
    }

    /// <summary>The governance commands, one of each other family no extension changes, and a name nothing has.</summary>
    public static TheoryData<string> NoExtensionChanges() =>
        [
            .. Policies.ExemptCommands, "company.archive", "extensions.uninstall", "feature.enable", "identity.invite-person", "person-data.erase", "release-ring.set",
            "rule-binding.set", "schedule.create", "schedule.no-such", "schema.add-field",
        ];

    [Theory]
    [MemberData(nameof(NoExtensionChanges))]
    public void WPH37_WPH39_an_extension_with_a_defaulter_on_a_command_no_extension_changes_is_not_installed(string command)
    {
        // [SCENARIO] WPH37, WPH39
        var error = Refused(command, "note");

        Assert.Equal((PluginErrorCodes.DefaulterNotAllowed, "hooks", "reserved-command", command), (error.Code, error.Field, error.Rule, error.Args?["command"]));
        Assert.Equal($"Extension 'acme.filler' registers a defaulter on '{command}', which no extension may change.", error.Message);
    }

    [Fact]
    public void WPH39_an_extensions_own_name_is_not_one_of_these_families()
    {
        // [SCENARIO] WPH39
        var (key, trust) = PluginTestFixtures.CreateTrust();
        IReadOnlyList<TypedError> Errors(string id) =>
            ExtensionPackageVerifier.Verify(PluginTestFixtures.CreateSignedBundle(id, PluginTestFixtures.TestHooksWasm, key, []), trust).Errors;

        var error = Assert.Single(Errors("schedule.helper"));
        Assert.Equal((PluginErrorCodes.InvalidManifest, "Extension id 'schedule.helper' uses a reserved platform namespace."), (error.Code, error.Message));
        Assert.Empty(Errors("acme.schedule"));
    }

    [Fact]
    public void WPH40_an_extension_says_which_members_its_defaulter_fills_and_claims_none_the_server_fills()
    {
        // [SCENARIO] WPH40
        var none = Refused("toy-invite.send");
        var serverFilled = Refused("toy-invite.send", "note", " KeyHash ");

        Assert.Equal((PluginErrorCodes.InvalidManifest, "hooks", "defaulter-fields-required"), (none.Code, none.Field, none.Rule));
        Assert.Equal((PluginErrorCodes.InvalidManifest, "hooks", "server-filled"), (serverFilled.Code, serverFilled.Field, serverFilled.Rule));
        Assert.Equal(("toy-invite.send", "keyHash"), (serverFilled.Args?["command"], serverFilled.Args?["field"]));
        Assert.True(Install("toy-invite.send", "note").Result.Committed);
    }
}
