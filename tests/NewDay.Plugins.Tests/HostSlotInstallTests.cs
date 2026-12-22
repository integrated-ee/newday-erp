using NewDay.Kernel;
using NewDay.Kernel.Testing;

namespace NewDay.Plugins.Tests;

/// <summary>
/// Spec docs/specs/inventory.md erratum #945 at install: an extension that names a slot only the host fills is refused, whatever kind
/// of answer it declares, and nothing of it is saved. Every install is simulated and executed.
/// </summary>
public sealed class HostSlotInstallTests
{
    private static ExtensionHookDeclaration Hook(ExtensionHookKind kind, string slot) => kind == ExtensionHookKind.Provider
        ? new ExtensionHookDeclaration(kind, slot, "provide_chained_label") { SlotMode = SlotMode.Chained }
        : new ExtensionHookDeclaration(kind, slot, "provide_decision_rule")
        {
            ProviderName = "acme.members",
            Title = new Dictionary<string, string>(StringComparer.Ordinal) { ["en"] = "Members", ["et"] = "Liikmed" },
        };

    private static (ExecutionResult Result, InMemoryKernel Kernel) Install(ExtensionHookDeclaration hook)
    {
        var (key, trust) = PluginTestFixtures.CreateTrust();
        var bundle = PluginTestFixtures.CreateSignedBundle("acme.members", PluginTestFixtures.TestHooksWasm, key, [hook]);
        var kernel = new InMemoryKernel(new PluginTestDomainModule(), new ExtensionsModule(trust));
        var install = CommandPlan.Of(new InstallExtension(Guid.NewGuid(), bundle.ManifestJson, Convert.ToBase64String(bundle.WasmBytes), bundle.Signature.Value, bundle.Signature.KeyId));

        var simulated = kernel.Simulate(TestContexts.Default, install);
        var executed = kernel.Execute(TestContexts.Default, install);

        Assert.Equal(KernelJson.Canonical(simulated.Errors), KernelJson.Canonical(executed.Errors));
        return (executed, kernel);
    }

    [Theory]
    [InlineData(ExtensionHookKind.Provider)]
    [InlineData(ExtensionHookKind.RuleProvider)]
    public void An_extension_that_answers_a_slot_of_the_host_is_not_installed(ExtensionHookKind kind)
    {
        Assert.NotEmpty(HostSlots.Names);
        foreach (var slot in HostSlots.Names)
        {
            var (result, kernel) = Install(Hook(kind, slot));

            Assert.False(result.Committed);
            Assert.Null(kernel.State<ExtensionRegistryState>(ExtensionStreams.Registry(TestContexts.Default.Tenant)));
            var error = Assert.Single(result.Errors);
            Assert.Equal((PluginErrorCodes.InvalidManifest, "hooks", "slot-host-only", slot), (error.Code, error.Field, error.Rule, error.Args?["slot"]));
            Assert.Equal($"Extension 'acme.members' answers slot '{slot}', which only the host fills.", error.Message);
        }
    }

    [Theory]
    [InlineData(ExtensionHookKind.Provider, "quote.label")]
    [InlineData(ExtensionHookKind.RuleProvider, "rule-test.pricing")]
    public void The_same_extension_on_an_open_slot_is_installed(ExtensionHookKind kind, string slot) =>
        Assert.True(Install(Hook(kind, slot)).Result.Committed);
}
