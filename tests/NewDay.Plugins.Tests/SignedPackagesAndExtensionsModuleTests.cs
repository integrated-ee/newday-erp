using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Plugins.Tests.PluginTestDomainModule;

namespace NewDay.Plugins.Tests;

/// <summary>
/// Spec <c>docs/specs/wasm-plugin-host.md</c> WPH28–WPH31: Ed25519 signed extension bundles,
/// <c>extensions.install</c> and <c>extensions.uninstall</c>, install-time hook conflict detection,
/// person-only enforcement and <c>record.restore-version</c> refusal.
/// </summary>
public sealed class SignedPackagesAndExtensionsModuleTests
{
    private static Guid Id() => Guid.NewGuid();

    private static InstallExtension ToCommand(ExtensionPackageBundle bundle) =>
        new(Id(), bundle.ManifestJson, Convert.ToBase64String(bundle.WasmBytes), bundle.Signature.Value, bundle.Signature.KeyId);

    [Fact]
    public void WPH28_signed_package_installs_cleanly_with_simulate_equal_to_execute()
    {
        var (key, trust) = PluginTestFixtures.CreateTrust();
        var bundle = PluginTestFixtures.CreateSignedBundle(
            "acme.deposit-guard",
            PluginTestFixtures.TestHooksWasm,
            key,
            [new ExtensionHookDeclaration(ExtensionHookKind.Validator, "toy.deposit", "validate_deposit")],
            readCategories: [AccountCategory]);

        var kernel = new InMemoryKernel(new PluginTestDomainModule(), new ExtensionsModule(trust));
        var cmd = ToCommand(bundle);

        var sim = kernel.Simulate(TestContexts.Default, CommandPlan.Of(cmd));
        Assert.True(sim.Succeeded, string.Join("; ", sim.Errors.Select(e => e.Message)));
        Assert.False(sim.Committed);
        Assert.Null(kernel.State<ExtensionRegistryState>(ExtensionStreams.Registry(TestContexts.Default.Tenant)));

        var exec = kernel.Execute(TestContexts.Default, CommandPlan.Of(cmd));
        Assert.True(exec.Committed, string.Join("; ", exec.Errors.Select(e => e.Message)));

        var pkg = kernel.State<InstalledExtensionState>(ExtensionStreams.Package(TestContexts.Default.Tenant, "acme.deposit-guard"));
        Assert.NotNull(pkg);
        Assert.Equal(ExtensionInstallStatus.Installed, pkg.Status);
        Assert.Equal(key.KeyId, pkg.KeyId);

        var registry = kernel.State<ExtensionRegistryState>(ExtensionStreams.Registry(TestContexts.Default.Tenant));
        Assert.NotNull(registry);
        Assert.Single(registry.Entries, e => e.ExtensionId == "acme.deposit-guard");
    }

    [Fact]
    public void WPH29_unsigned_untrusted_tampered_manifest_and_tampered_wasm_are_refused()
    {
        var (trustedKey, trust) = PluginTestFixtures.CreateTrust("trusted-key");
        var untrustedKey = ExtensionKeyPair.Generate("rogue-key");
        var validBundle = PluginTestFixtures.CreateSignedBundle(
            "acme.guard",
            PluginTestFixtures.TestHooksWasm,
            trustedKey,
            [new ExtensionHookDeclaration(ExtensionHookKind.Validator, "toy.deposit", "validate_deposit")]);

        var kernel = new InMemoryKernel(new PluginTestDomainModule(), new ExtensionsModule(trust));

        // 1. Unsigned
        var unsignedRes = kernel.Execute(TestContexts.Default, CommandPlan.Of(
            new InstallExtension(Id(), validBundle.ManifestJson, Convert.ToBase64String(validBundle.WasmBytes), "", trustedKey.KeyId)));
        Assert.Equal(PluginErrorCodes.UnsignedPackage, Assert.Single(unsignedRes.Errors).Code);

        // 2. Untrusted key
        var untrustedBundle = PluginTestFixtures.CreateSignedBundle(
            "acme.guard",
            PluginTestFixtures.TestHooksWasm,
            untrustedKey,
            [new ExtensionHookDeclaration(ExtensionHookKind.Validator, "toy.deposit", "validate_deposit")]);
        var untrustedRes = kernel.Execute(TestContexts.Default, CommandPlan.Of(ToCommand(untrustedBundle)));
        Assert.Equal(PluginErrorCodes.UntrustedKey, Assert.Single(untrustedRes.Errors).Code);

        // 3. Tampered manifest after signing
        var tamperedManifest = validBundle.ManifestJson.Replace("1.0.0", "1.0.1", StringComparison.Ordinal);
        var tamperedManifestRes = kernel.Execute(TestContexts.Default, CommandPlan.Of(
            new InstallExtension(Id(), tamperedManifest, Convert.ToBase64String(validBundle.WasmBytes), validBundle.Signature.Value, trustedKey.KeyId)));
        Assert.Equal(PluginErrorCodes.InvalidSignature, Assert.Single(tamperedManifestRes.Errors).Code);

        // 4. Tampered Wasm bytes after signing
        var tamperedWasm = (byte[])validBundle.WasmBytes.Clone();
        tamperedWasm[^1] ^= 0xFF;
        var tamperedWasmRes = kernel.Execute(TestContexts.Default, CommandPlan.Of(
            new InstallExtension(Id(), validBundle.ManifestJson, Convert.ToBase64String(tamperedWasm), validBundle.Signature.Value, trustedKey.KeyId)));
        Assert.Equal(PluginErrorCodes.DigestMismatch, Assert.Single(tamperedWasmRes.Errors).Code);
    }

    [Fact]
    public void WPH30_install_time_conflict_and_export_and_category_checks_refuse_cleanly()
    {
        var (key, trust) = PluginTestFixtures.CreateTrust();
        var kernel = new InMemoryKernel(new PluginTestDomainModule(), new ExtensionsModule(trust));

        // Missing export
        var missingExport = PluginTestFixtures.CreateSignedBundle(
            "acme.missing-export",
            PluginTestFixtures.TestHooksWasm,
            key,
            [new ExtensionHookDeclaration(ExtensionHookKind.Validator, "toy.deposit", "does_not_exist")]);
        Assert.Equal(PluginErrorCodes.MissingExport, Assert.Single(kernel.Execute(TestContexts.Default, CommandPlan.Of(ToCommand(missingExport))).Errors).Code);

        // Forbidden real kernel personal-data categories (person-data.subject and person-data.ledger)
        foreach (var forbiddenCategory in new[] { PersonalDataStreams.SubjectCategory, "person-data.ledger" })
        {
            var forbiddenCat = PluginTestFixtures.CreateSignedBundle(
                "acme.forbidden",
                PluginTestFixtures.TestHooksWasm,
                key,
                [new ExtensionHookDeclaration(ExtensionHookKind.Validator, "toy.deposit", "validate_deposit")],
                readCategories: [forbiddenCategory]);
            Assert.Equal(PluginErrorCodes.ForbiddenCategory, Assert.Single(kernel.Execute(TestContexts.Default, CommandPlan.Of(ToCommand(forbiddenCat))).Errors).Code);
        }

        // SlotMode mismatch on an exclusive slot (chained declared on Exclusive quote.fee) is refused at install time
        var modeMismatch = PluginTestFixtures.CreateSignedBundle(
            "acme.mode-mismatch",
            PluginTestFixtures.TestHooksWasm,
            key,
            [new ExtensionHookDeclaration(ExtensionHookKind.Provider, "quote.fee", "provide_exclusive_fee") { SlotMode = SlotMode.Chained }]);
        Assert.Equal(PluginErrorCodes.SlotConflict, Assert.Single(kernel.Execute(TestContexts.Default, CommandPlan.Of(ToCommand(modeMismatch))).Errors).Code);

        // Blank defaulter field name is refused at install time
        var blankField = PluginTestFixtures.CreateSignedBundle(
            "acme.blank-field",
            PluginTestFixtures.TestHooksWasm,
            key,
            [new ExtensionHookDeclaration(ExtensionHookKind.Defaulter, "toy.open-account", "default_open_account") { Fields = ["  "] }]);
        Assert.Equal(PluginErrorCodes.InvalidManifest, Assert.Single(kernel.Execute(TestContexts.Default, CommandPlan.Of(ToCommand(blankField))).Errors).Code);

        // Defaulter field conflict with an in-process module is refused at install time
        var kernelWithInProcess = new InMemoryKernel(new PluginTestDomainModule(), new InProcessClaimsModule(), new ExtensionsModule(trust));
        var conflictWithCore = PluginTestFixtures.CreateSignedBundle(
            "acme.core-field-conflict",
            PluginTestFixtures.TestHooksWasm,
            key,
            [new ExtensionHookDeclaration(ExtensionHookKind.Defaulter, "toy.open-account", "default_open_account") { Fields = ["name"] }]);
        Assert.Equal(PluginErrorCodes.DefaulterFieldConflict, Assert.Single(kernelWithInProcess.Execute(TestContexts.Default, CommandPlan.Of(ToCommand(conflictWithCore))).Errors).Code);

        // Exclusive slot conflict with an in-process provider is refused at install time
        var slotConflictWithCore = PluginTestFixtures.CreateSignedBundle(
            "acme.core-slot-conflict",
            PluginTestFixtures.TestHooksWasm,
            key,
            [new ExtensionHookDeclaration(ExtensionHookKind.Provider, "quote.fee", "provide_exclusive_fee") { SlotMode = SlotMode.Exclusive }]);
        Assert.Equal(PluginErrorCodes.SlotConflict, Assert.Single(kernelWithInProcess.Execute(TestContexts.Default, CommandPlan.Of(ToCommand(slotConflictWithCore))).Errors).Code);

        // Install extension 1 claiming defaulter field (toy.open-account, name) and exclusive slot (quote.fee)
        var ext1 = PluginTestFixtures.CreateSignedBundle(
            "acme.ext-one",
            PluginTestFixtures.TestHooksWasm,
            key,
            [
                new ExtensionHookDeclaration(ExtensionHookKind.Defaulter, "toy.open-account", "default_open_account") { Fields = ["name"] },
                new ExtensionHookDeclaration(ExtensionHookKind.Provider, "quote.fee", "provide_exclusive_fee") { SlotMode = SlotMode.Exclusive },
            ]);
        Assert.True(kernel.Execute(TestContexts.Default, CommandPlan.Of(ToCommand(ext1))).Committed);

        // Duplicate id
        Assert.Equal(PluginErrorCodes.AlreadyInstalled, Assert.Single(kernel.Execute(TestContexts.Default, CommandPlan.Of(ToCommand(ext1))).Errors).Code);

        // Defaulter field conflict from extension 2
        var ext2FieldConflict = PluginTestFixtures.CreateSignedBundle(
            "acme.ext-two",
            PluginTestFixtures.TestHooksWasm,
            key,
            [new ExtensionHookDeclaration(ExtensionHookKind.Defaulter, "toy.open-account", "default_open_account") { Fields = ["name"] }]);
        Assert.Equal(PluginErrorCodes.DefaulterFieldConflict, Assert.Single(kernel.Execute(TestContexts.Default, CommandPlan.Of(ToCommand(ext2FieldConflict))).Errors).Code);

        // Exclusive slot conflict from extension 3
        var ext3SlotConflict = PluginTestFixtures.CreateSignedBundle(
            "acme.ext-three",
            PluginTestFixtures.TestHooksWasm,
            key,
            [new ExtensionHookDeclaration(ExtensionHookKind.Provider, "quote.fee", "provide_exclusive_fee") { SlotMode = SlotMode.Exclusive }]);
        Assert.Equal(PluginErrorCodes.SlotConflict, Assert.Single(kernel.Execute(TestContexts.Default, CommandPlan.Of(ToCommand(ext3SlotConflict))).Errors).Code);
    }

    [Fact]
    public void WPH31_person_only_uninstall_frees_claims_and_restore_version_is_refused()
    {
        var (key, trust) = PluginTestFixtures.CreateTrust();
        var kernel = new InMemoryKernel(new PluginTestDomainModule(), new ExtensionsModule(trust));
        var ext1 = PluginTestFixtures.CreateSignedBundle(
            "acme.ext-one",
            PluginTestFixtures.TestHooksWasm,
            key,
            [new ExtensionHookDeclaration(ExtensionHookKind.Provider, "quote.fee", "provide_exclusive_fee") { SlotMode = SlotMode.Exclusive }]);

        // Agent cannot install
        var agentCtx = TestContexts.Default with
        {
            Actor = new Actor("agent-1", ActorKind.Agent),
            Provenance = new Provenance("Auto-install", []),
        };
        Assert.Equal(PluginErrorCodes.PersonRequired, Assert.Single(kernel.Execute(agentCtx, CommandPlan.Of(ToCommand(ext1))).Errors).Code);

        // Person installs
        Assert.True(kernel.Execute(TestContexts.Default, CommandPlan.Of(ToCommand(ext1))).Committed);

        // Agent cannot uninstall
        Assert.Equal(PluginErrorCodes.PersonRequired, Assert.Single(kernel.Execute(agentCtx, CommandPlan.Of(new UninstallExtension(Id(), "acme.ext-one"))).Errors).Code);

        // record.restore-version on extensions.package and extensions.registry are both refused
        var restorePkg = kernel.Execute(TestContexts.Default, CommandPlan.Of(
            new RestoreRecordVersion(Id(), ExtensionStreams.Package(TestContexts.Default.Tenant, "acme.ext-one").ToString(), 1)));
        Assert.Equal(PluginErrorCodes.RestoreNotSupported, Assert.Single(restorePkg.Errors).Code);

        var restoreReg = kernel.Execute(TestContexts.Default, CommandPlan.Of(
            new RestoreRecordVersion(Id(), ExtensionStreams.Registry(TestContexts.Default.Tenant).ToString(), 1)));
        Assert.Equal(PluginErrorCodes.RestoreNotSupported, Assert.Single(restoreReg.Errors).Code);

        // Person uninstalls -> frees exclusive slot quote.fee
        var uninstallRes = kernel.Execute(TestContexts.Default, CommandPlan.Of(new UninstallExtension(Id(), "acme.ext-one")));
        Assert.True(uninstallRes.Committed);
        var pkg = kernel.State<InstalledExtensionState>(ExtensionStreams.Package(TestContexts.Default.Tenant, "acme.ext-one"));
        Assert.Equal(ExtensionInstallStatus.Uninstalled, pkg!.Status);

        // Uninstalling again -> not-installed
        Assert.Equal(PluginErrorCodes.NotInstalled, Assert.Single(kernel.Execute(TestContexts.Default, CommandPlan.Of(new UninstallExtension(Id(), "acme.ext-one"))).Errors).Code);

        // Another extension can now claim quote.fee
        var ext2 = PluginTestFixtures.CreateSignedBundle(
            "acme.ext-two",
            PluginTestFixtures.TestHooksWasm,
            key,
            [new ExtensionHookDeclaration(ExtensionHookKind.Provider, "quote.fee", "provide_exclusive_fee") { SlotMode = SlotMode.Exclusive }]);
        Assert.True(kernel.Execute(TestContexts.Default, CommandPlan.Of(ToCommand(ext2))).Committed);
    }

    private sealed class InProcessClaimsModule : IModule
    {
        public string Name => "in-process-claims";

        public void Register(IModuleBuilder builder) => builder
            .Default(new NameDefaulter(), ["name"])
            .Provide(FeeSlot, new FixedFeeProvider());

        private sealed class NameDefaulter : ICommandDefaulter<OpenAccount>
        {
            public OpenAccount Default(OpenAccount command, IReadContext reads) => command;
        }

        private sealed class FixedFeeProvider : IProvider<decimal, decimal>
        {
            public decimal Provide(decimal request, IReadContext reads) => 1m;
        }
    }
}
