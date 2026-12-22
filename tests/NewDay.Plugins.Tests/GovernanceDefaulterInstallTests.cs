using NewDay.Kernel;
using NewDay.Kernel.Testing;

namespace NewDay.Plugins.Tests;

/// <summary>
/// Spec docs/specs/wasm-plugin-host.md WPH37 (#921): a governance command runs exactly as it was sent, so an extension with a defaulter on
/// one is refused to the person who installs it, before the server would refuse to start with it.
/// </summary>
public sealed class GovernanceDefaulterInstallTests
{
    public static TheoryData<string> Governance() => [.. Policies.ExemptCommands];

    [Theory]
    [MemberData(nameof(Governance))]
    public void WPH37_an_extension_with_a_defaulter_on_a_governance_command_is_not_installed(string command)
    {
        // [SCENARIO] WPH37, simulated and executed.
        var (key, trust) = PluginTestFixtures.CreateTrust();
        var bundle = PluginTestFixtures.CreateSignedBundle(
            "acme.approver", PluginTestFixtures.TestHooksWasm, key, [new ExtensionHookDeclaration(ExtensionHookKind.Defaulter, command, "default_open_account") { Fields = ["note"] }]);
        var kernel = new InMemoryKernel(new PluginTestDomainModule(), new PolicyModule(), new ExtensionsModule(trust));
        var install = CommandPlan.Of(new InstallExtension(Guid.NewGuid(), bundle.ManifestJson, Convert.ToBase64String(bundle.WasmBytes), bundle.Signature.Value, bundle.Signature.KeyId));

        var simulated = kernel.Simulate(TestContexts.Default, install);
        var executed = kernel.Execute(TestContexts.Default, install);

        Assert.Equal(KernelJson.Canonical(simulated.Errors), KernelJson.Canonical(executed.Errors));
        Assert.False(executed.Committed);
        var error = Assert.Single(executed.Errors);
        Assert.Equal((PluginErrorCodes.DefaulterNotAllowed, "hooks", "command-runs-as-sent", command), (error.Code, error.Field, error.Rule, error.Args?["command"]));
        Assert.Equal($"Extension 'acme.approver' registers a defaulter on '{command}', which runs exactly as it was sent.", error.Message);
        Assert.Null(kernel.State<ExtensionRegistryState>(ExtensionStreams.Registry(TestContexts.Default.Tenant)));
    }
}
