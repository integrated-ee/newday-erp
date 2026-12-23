using NewDay.Kernel;

namespace NewDay.Plugins;

/// <summary>Record categories and stream key helpers for installed WebAssembly extensions (#35).</summary>
public static class ExtensionStreams
{
    /// <summary>Versioned record per tenant and extension id: <c>extensions.package/{tenant}:{extensionId}</c>.</summary>
    public const string PackageCategory = "extensions.package";

    /// <summary>Active extension registry per tenant: <c>extensions.registry/{tenant}</c>.</summary>
    public const string RegistryCategory = "extensions.registry";

    /// <summary>Company-level UI layout extensions: <c>extensions.ui/{company}:{targetKind}:{targetId}</c> (#553).</summary>
    public const string UiExtensionCategory = "extensions.ui";

    /// <summary>Stream id for one extension package record in <paramref name="tenant"/>.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="extensionId">The extension id.</param>
    public static StreamId Package(TenantId tenant, string extensionId) =>
        StreamId.For(PackageCategory, $"{tenant.Value:D}:{extensionId}");

    /// <summary>Stream id for <paramref name="tenant"/>'s active extension registry.</summary>
    /// <param name="tenant">The tenant.</param>
    public static StreamId Registry(TenantId tenant) =>
        StreamId.For(RegistryCategory, $"{tenant.Value:D}");

    /// <summary>Stream id for one company-level UI extension (#553).</summary>
    /// <param name="company">The company.</param>
    /// <param name="targetKind">Record or View.</param>
    /// <param name="targetId">Entity name or view id.</param>
    public static StreamId UiExtension(CompanyId company, UiExtensionTargetKind targetKind, string targetId) =>
        StreamId.For(UiExtensionCategory, $"{company.Value:D}:{targetKind.ToString().ToLowerInvariant()}:{targetId}");
}

/// <summary>Lifecycle status of an installed extension package record.</summary>
public enum ExtensionInstallStatus
{
    /// <summary>Installed and active in the tenant.</summary>
    Installed,

    /// <summary>Uninstalled (retained in version history for audit).</summary>
    Uninstalled,
}

/// <summary>Versioned record storing a signed extension package and its verified metadata.</summary>
/// <param name="ExtensionId">Extension contract identifier.</param>
/// <param name="Version">Semantic version.</param>
/// <param name="Status">Installed or uninstalled.</param>
/// <param name="KeyId">Trusted Ed25519 key id that signed the manifest.</param>
/// <param name="WasmDigest">Verified SHA-256 digest of the Wasm binary.</param>
/// <param name="ManifestJson">Exact signed canonical manifest JSON.</param>
/// <param name="SignatureBase64">Verified Ed25519 signature.</param>
/// <param name="WasmBase64">Verified Base64-encoded WebAssembly binary (empty once uninstalled).</param>
/// <param name="Hooks">Declared hooks.</param>
/// <param name="ReadCategories">Declared least-privilege read categories.</param>
/// <param name="MergedWasmDigest">SHA-256 digest of the deterministic-WASI merged binary when merged at install time (#179); null otherwise.</param>
[Label("en", "Extension"), Label("et", "Laiendus")]
public sealed record InstalledExtensionState(
    string ExtensionId,
    string Version,
    ExtensionInstallStatus Status,
    string KeyId,
    string WasmDigest,
    string ManifestJson,
    string SignatureBase64,
    string WasmBase64,
    IReadOnlyList<ExtensionHookDeclaration> Hooks,
    IReadOnlyList<string> ReadCategories,
    string? MergedWasmDigest = null);

/// <summary>Active hook ownership summary for one installed extension inside <see cref="ExtensionRegistryState"/>.</summary>
/// <param name="ExtensionId">Extension identifier.</param>
/// <param name="Version">Installed version.</param>
/// <param name="ExclusiveSlots">Exclusive provider slots filled by this extension.</param>
/// <param name="DefaulterFields">Claimed <c>command:field</c> pairs owned by this extension's defaulters.</param>
/// <param name="RuleProviders">Claimed <c>slot:providerName</c> pairs owned by this extension's rule providers.</param>
public sealed record ExtensionRegistryEntry(
    string ExtensionId,
    string Version,
    IReadOnlyList<string> ExclusiveSlots,
    IReadOnlyList<string> DefaulterFields,
    IReadOnlyList<string> RuleProviders);

/// <summary>Tenant-scoped registry of currently installed extensions, used for O(1) conflict checks at install time.</summary>
/// <param name="Entries">Active extensions ordered by extension id.</param>
[Label("en", "Installed extensions"), Label("et", "Paigaldatud laiendused")]
public sealed record ExtensionRegistryState(IReadOnlyList<ExtensionRegistryEntry> Entries);

/// <summary>Installs a signed WebAssembly extension package into the tenant (person-only, simulatable; #35).</summary>
/// <param name="CommandId">Idempotency key.</param>
/// <param name="ManifestJson">Exact canonical UTF-8 manifest JSON that was signed.</param>
/// <param name="WasmBase64">Base64-encoded WebAssembly binary matching the manifest digest.</param>
/// <param name="SignatureBase64">Base64-encoded Ed25519 signature over <paramref name="ManifestJson"/>.</param>
/// <param name="KeyId">Signing key identifier matching an entry in the host's trust store.</param>
[ContractName("extensions.install")]
[Label("en", "Install extension")]
[Label("et", "Paigalda laiendus")]
[Hint("en", "Verifies a signed WebAssembly extension package, checks hook conflicts and installs it for the tenant.")]
[Hint("et", "Kontrollib allkirjastatud WebAssembly laienduspaketti, kontrollib konksude konflikte ja paigaldab selle rentnikule.")]
public sealed record InstallExtension(
    Guid CommandId,
    [property: Label("en", "Manifest JSON"), Label("et", "Manifesti JSON")] string ManifestJson,
    [property: Label("en", "WebAssembly binary (Base64)"), Label("et", "WebAssembly binaar (Base64)")] string WasmBase64,
    [property: Label("en", "Ed25519 signature (Base64)"), Label("et", "Ed25519 allkiri (Base64)")] string SignatureBase64,
    [property: Label("en", "Signing key id"), Label("et", "Allkirjastamisvõtme ID")] string KeyId) : Command(CommandId);

/// <summary>Uninstalls an installed WebAssembly extension from the tenant (person-only, simulatable; #35).</summary>
/// <param name="CommandId">Idempotency key.</param>
/// <param name="ExtensionId">Identifier of the installed extension to remove.</param>
[ContractName("extensions.uninstall")]
[Label("en", "Uninstall extension")]
[Label("et", "Eemalda laiendus")]
[Hint("en", "Uninstalls a WebAssembly extension from the tenant and frees its slots and defaulter fields.")]
[Hint("et", "Eemaldab WebAssembly laienduse rentnikust ning vabastab selle pesad ja vaikeväärtuse väljad.")]
public sealed record UninstallExtension(
    Guid CommandId,
    [property: Label("en", "Extension id"), Label("et", "Laienduse ID")] string ExtensionId) : Command(CommandId);

/// <summary>
/// Registers <c>extensions.install</c> and <c>extensions.uninstall</c>, their versioned records, install-time
/// signature/conflict checks and the guard against <c>record.restore-version</c> (spec <c>docs/specs/wasm-plugin-host.md</c>, #35).
/// </summary>
/// <param name="trustStore">Trusted publisher Ed25519 keys (defaults to <see cref="ExtensionTrustStore.Empty"/>).</param>
/// <param name="allowWasi">False in Release 1; true only when deterministic WASI verification is enabled (#179).</param>
/// <param name="wasiMerger">Optional install-time deterministic WASI merger (#179) for signed packages declaring <c>wasm.requiresWasi = true</c>.</param>
public sealed class ExtensionsModule(
    ExtensionTrustStore? trustStore = null,
    bool allowWasi = false,
    IDeterministicWasiMerger? wasiMerger = null) : IModule
{
    private readonly ExtensionTrustStore _trustStore = trustStore ?? ExtensionTrustStore.Empty;
    private readonly bool _allowWasi = allowWasi;
    private readonly IDeterministicWasiMerger? _wasiMerger = wasiMerger;
    private ICatalogTypeLookup? _catalog;

    /// <summary>The module's name.</summary>
    public const string ModuleName = "extensions";

    /// <inheritdoc />
    public string Name => ModuleName;

    /// <inheritdoc />
    public void Register(IModuleBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder
            .About(ModuleTexts.About(
                null,
                "Extensions",
                "Laiendused",
                "Signed WebAssembly partner extensions: install, verify and uninstall.",
                "Allkirjastatud WebAssembly partnerilaiendused: paigaldamine, kontroll ja eemaldamine."))
            .Record<InstalledExtensionState>(ExtensionStreams.PackageCategory)
            .Record<ExtensionRegistryState>(ExtensionStreams.RegistryCategory)
            .Record<UiExtensionState>(ExtensionStreams.UiExtensionCategory)
            .Handle<InstallExtension>(HandleInstall)
            .Handle<UninstallExtension>(HandleUninstall)
            .Handle<SetUiExtension>(HandleSetUiExtension)
            .Handle<RemoveUiExtension>(HandleRemoveUiExtension)
            .Validate(new RefuseExtensionRestoreValidator())
            .OnCatalogBuilt(lookup => _catalog = lookup);
    }

    private Decision HandleInstall(InstallExtension c, IReadContext reads)
    {
        if (reads.Context.Actor.Kind != ActorKind.Person)
        {
            return Decision.Refuse(new TypedError(
                PluginErrorCodes.PersonRequired,
                "Only a person can install extensions.",
                rule: "person-required"));
        }

        byte[] wasmBytes;
        try
        {
            wasmBytes = string.IsNullOrWhiteSpace(c.WasmBase64) ? [] : Convert.FromBase64String(c.WasmBase64);
        }
        catch (FormatException)
        {
            return Decision.Refuse(new TypedError(
                PluginErrorCodes.InvalidWasm,
                "WasmBase64 is not valid Base64.",
                "wasmBase64",
                "wasm-valid"));
        }

        var bundle = new ExtensionPackageBundle(
            c.ManifestJson ?? string.Empty,
            wasmBytes,
            new ExtensionSignature(ExtensionSigner.Algorithm, c.KeyId ?? string.Empty, c.SignatureBase64 ?? string.Empty));

        var allowWasiInput = _allowWasi || _wasiMerger is not null;
        var verification = ExtensionPackageVerifier.Verify(bundle, _trustStore, allowWasiInput);
        if (!verification.Succeeded || verification.Package is null)
        {
            return Decision.Refuse([.. verification.Errors]);
        }

        var manifest = verification.Package.Manifest;
        var registryStream = ExtensionStreams.Registry(reads.Context.Tenant);
        var registry = reads.Get<ExtensionRegistryState>(registryStream) ?? new ExtensionRegistryState([]);
        if (registry.Entries.Any(e => string.Equals(e.ExtensionId, manifest.Id, StringComparison.Ordinal)))
        {
            return Decision.Refuse(new TypedError(
                PluginErrorCodes.AlreadyInstalled,
                $"Extension '{manifest.Id}' is already installed in this tenant.",
                "manifestJson",
                "extension-not-installed",
                args: ErrorArgs.Of(("extensionId", manifest.Id))));
        }

        var conflictErrors = CheckTargetsAndConflicts(manifest, registry);
        if (conflictErrors.Count > 0)
        {
            return Decision.Refuse([.. conflictErrors]);
        }

        var effectiveWasmBytes = verification.Package.WasmBytes;
        var effectiveWasmBase64 = c.WasmBase64;
        var needsWasi = verification.Package.WasmInfo.ImportsWasi || manifest.Wasm.RequiresWasi;
        var effectiveWithWasi = _allowWasi && needsWasi;
        string? mergedDigest = null;

        // Install-time deterministic WASI merge (#179): if the verified package uses WASI and a merger is configured,
        // merge the deterministic WASI shim now so the stored binary has ZERO WASI imports and runs with WithWasi = false.
        if (needsWasi)
        {
            if (_wasiMerger is not null)
            {
                try
                {
                    effectiveWasmBytes = _wasiMerger.Merge(effectiveWasmBytes);
                    if (effectiveWasmBytes.Length > ExtensionPackageVerifier.MaxWasmBytes)
                    {
                        return Decision.Refuse(new TypedError(
                            PluginErrorCodes.InvalidWasm,
                            $"Merged WebAssembly binary ({effectiveWasmBytes.Length} bytes) exceeds maximum allowed size ({ExtensionPackageVerifier.MaxWasmBytes} bytes).",
                            "wasmBase64",
                            "wasm-size-limit"));
                    }

                    if (!WasmBinaryInspector.TryInspect(effectiveWasmBytes, out var mergedInfo, out var mergedErr) || mergedInfo is null)
                    {
                        return Decision.Refuse(new TypedError(
                            PluginErrorCodes.InvalidWasm,
                            $"Merged WebAssembly binary is malformed: {mergedErr}",
                            "wasmBase64",
                            "wasm-valid"));
                    }

                    if (mergedInfo.ImportsWasi)
                    {
                        return Decision.Refuse(new TypedError(
                            PluginErrorCodes.WasiNotAllowed,
                            $"Plugin '{manifest.Id}' still contains WASI imports after deterministic WASI merge.",
                            "wasmBase64",
                            "wasi-off"));
                    }

                    foreach (var import in mergedInfo.Imports)
                    {
                        if (!ExtensionPackageVerifier.IsAllowedImport(import, allowWasi: false))
                        {
                            var qualified = $"{import.Module}.{import.Name}";
                            return Decision.Refuse(new TypedError(
                                PluginErrorCodes.UnknownImport,
                                $"Merged plugin imports an unsupported host function '{qualified}'.",
                                "wasmBase64",
                                "imports-allowed",
                                args: ErrorArgs.Of(("import", qualified))));
                        }
                    }

                    foreach (var hook in manifest.Hooks)
                    {
                        if (!mergedInfo.ExportsFunction(hook.Function))
                        {
                            return Decision.Refuse(new TypedError(
                                PluginErrorCodes.MissingExport,
                                $"Merged plugin does not export hook function '{hook.Function}'.",
                                "hooks",
                                "hook-export-exists",
                                args: ErrorArgs.Of(("function", hook.Function))));
                        }
                    }

                    foreach (var cmd in manifest.Commands ?? [])
                    {
                        if (cmd is not null && !string.IsNullOrWhiteSpace(cmd.Function) && !mergedInfo.ExportsFunction(cmd.Function))
                        {
                            return Decision.Refuse(new TypedError(
                                PluginErrorCodes.MissingExport,
                                $"Merged plugin does not export command handler '{cmd.Function}'.",
                                "commands",
                                "hook-export-exists",
                                args: ErrorArgs.Of(("function", cmd.Function))));
                        }
                    }

                    mergedDigest = ExtensionSigner.ComputeDigest(effectiveWasmBytes);
                    effectiveWasmBase64 = Convert.ToBase64String(effectiveWasmBytes);
                    effectiveWithWasi = false;
                }
#pragma warning disable CA1031
                catch (Exception ex)
#pragma warning restore CA1031
                {
                    return Decision.Refuse(new TypedError(
                        PluginErrorCodes.LoadFailed,
                        $"Deterministic WASI merge failed for '{manifest.Id}': {ex.Message}",
                        "wasmBase64",
                        "wasi-merge-succeeded",
                        args: ErrorArgs.Of(("plugin", manifest.Id))));
                }
            }
            else if (!_allowWasi)
            {
                return Decision.Refuse(new TypedError(
                    PluginErrorCodes.WasiNotAllowed,
                    $"Plugin '{manifest.Id}' requires WASI, which is disabled on this host.",
                    "wasmBase64",
                    "wasi-off"));
            }
        }

        // Compile probe ensures Extism/Wasmtime accepts the verified (and merged) bytecode before committing.
        try
        {
            using var probe = new WasmPluginHost(
                manifest.Id,
                effectiveWasmBytes,
                manifest.Permissions?.ReadCategories,
                PluginLimits.Clamp(manifest.Limits),
                effectiveWithWasi);
        }
#pragma warning disable CA1031
        catch (Exception ex)
#pragma warning restore CA1031
        {
            return Decision.Refuse(new TypedError(
                PluginErrorCodes.LoadFailed,
                $"Plugin '{manifest.Id}' failed to compile in the WebAssembly runtime: {ex.Message}",
                "wasmBase64",
                "plugin-loads",
                args: ErrorArgs.Of(("plugin", manifest.Id))));
        }

        var packageStream = ExtensionStreams.Package(reads.Context.Tenant, manifest.Id);
        var state = new InstalledExtensionState(
            manifest.Id,
            manifest.Version,
            ExtensionInstallStatus.Installed,
            bundle.Signature.KeyId,
            manifest.Wasm.Digest,
            verification.Package.ManifestJson,
            bundle.Signature.Value,
            effectiveWasmBase64,
            manifest.Hooks,
            manifest.Permissions?.ReadCategories ?? [],
            mergedDigest);

        var entry = new ExtensionRegistryEntry(
            manifest.Id,
            manifest.Version,
            [.. manifest.Hooks.Where(h => h.Kind == ExtensionHookKind.Provider && h.SlotMode == SlotMode.Exclusive).Select(h => h.Target).Distinct(StringComparer.Ordinal)],
            [.. manifest.Hooks.Where(h => h.Kind == ExtensionHookKind.Defaulter).SelectMany(h => (h.Fields ?? []).Select(f => $"{h.Target}:{f.Trim().ToLowerInvariant()}")).Distinct(StringComparer.Ordinal)],
            [.. manifest.Hooks.Where(h => h.Kind == ExtensionHookKind.RuleProvider && !string.IsNullOrWhiteSpace(h.ProviderName)).Select(h => $"{h.Target}:{h.ProviderName}").Distinct(StringComparer.Ordinal)]);

        var nextRegistry = new ExtensionRegistryState([.. registry.Entries.Append(entry).OrderBy(e => e.ExtensionId, StringComparer.Ordinal)]);
        return Decision.Save(packageStream, state).AndSave(registryStream, nextRegistry);
    }

    private Decision HandleUninstall(UninstallExtension c, IReadContext reads)
    {
        if (reads.Context.Actor.Kind != ActorKind.Person)
        {
            return Decision.Refuse(new TypedError(
                PluginErrorCodes.PersonRequired,
                "Only a person can uninstall extensions.",
                rule: "person-required"));
        }

        var registryStream = ExtensionStreams.Registry(reads.Context.Tenant);
        var registry = reads.Get<ExtensionRegistryState>(registryStream);
        if (registry is null || !registry.Entries.Any(e => string.Equals(e.ExtensionId, c.ExtensionId, StringComparison.Ordinal)))
        {
            return Decision.Refuse(new TypedError(
                PluginErrorCodes.NotInstalled,
                $"Extension '{c.ExtensionId}' is not installed in this tenant.",
                "extensionId",
                "extension-installed",
                args: ErrorArgs.Of(("extensionId", c.ExtensionId ?? string.Empty))));
        }

        var packageStream = ExtensionStreams.Package(reads.Context.Tenant, c.ExtensionId);
        var existing = reads.Get<InstalledExtensionState>(packageStream);
        var updatedPackage = existing is not null
            ? existing with { Status = ExtensionInstallStatus.Uninstalled, WasmBase64 = string.Empty }
            : new InstalledExtensionState(c.ExtensionId, "0.0.0", ExtensionInstallStatus.Uninstalled, string.Empty, string.Empty, "{}", string.Empty, string.Empty, [], []);

        var nextRegistry = new ExtensionRegistryState([.. registry.Entries.Where(e => !string.Equals(e.ExtensionId, c.ExtensionId, StringComparison.Ordinal))]);
        return Decision.Save(packageStream, updatedPackage).AndSave(registryStream, nextRegistry);
    }

    private List<TypedError> CheckTargetsAndConflicts(ExtensionPackageManifest manifest, ExtensionRegistryState registry)
    {
        var errors = new List<TypedError>();
        var claimedSlots = new HashSet<string>(registry.Entries.SelectMany(e => e.ExclusiveSlots), StringComparer.Ordinal);
        var claimedFields = new HashSet<string>(registry.Entries.SelectMany(e => e.DefaulterFields), StringComparer.Ordinal);
        var claimedRules = new HashSet<string>(registry.Entries.SelectMany(e => e.RuleProviders), StringComparer.Ordinal);

        foreach (var category in manifest.Permissions?.ReadCategories ?? [])
        {
            if (_catalog is not null && _catalog.StateType(category) is null)
            {
                errors.Add(new TypedError(
                    PluginErrorCodes.ForbiddenCategory,
                    $"Category '{category}' does not exist in this server's catalog.",
                    "permissions",
                    "read-category-exists",
                    args: ErrorArgs.Of(("category", category))));
            }
        }

        foreach (var hook in manifest.Hooks)
        {
            switch (hook.Kind)
            {
                case ExtensionHookKind.Validator:
                case ExtensionHookKind.Contributor:
                    if (_catalog is not null && _catalog.CommandType(hook.Target) is null && !_catalog.IsPartnerCommand(hook.Target))
                    {
                        errors.Add(UnknownTarget(hook.Target));
                    }

                    break;

                case ExtensionHookKind.Defaulter:
                    if (_catalog is not null && _catalog.CommandType(hook.Target) is null && !_catalog.IsPartnerCommand(hook.Target))
                    {
                        errors.Add(UnknownTarget(hook.Target));
                    }
                    else if (hook.Fields is not { Count: > 0 })
                    {
                        // It may change nothing it does not claim (spec WPH40), so without fields it could only refuse.
                        errors.Add(new TypedError(
                            PluginErrorCodes.InvalidManifest,
                            $"The defaulter on '{hook.Target}' does not say which fields it fills in.",
                            "hooks",
                            "defaulter-fields-required",
                            args: ErrorArgs.Of(("command", hook.Target))));
                    }
                    else
                    {
                        var serverFilled = _catalog?.CommandType(hook.Target) is { } type ? ServerFilledMembers.Of(type) : [];
                        foreach (var field in hook.Fields)
                        {
                            var trimmed = field.Trim();
                            if (serverFilled.FirstOrDefault(m => string.Equals(m.JsonName, trimmed, StringComparison.OrdinalIgnoreCase)) is { } member)
                            {
                                errors.Add(new TypedError(
                                    PluginErrorCodes.InvalidManifest,
                                    $"The defaulter on '{hook.Target}' claims '{member.JsonName}', which the server fills.",
                                    "hooks",
                                    ServerFilledAttribute.Rule,
                                    args: ErrorArgs.Of(("command", hook.Target), ("field", member.JsonName))));
                                continue;
                            }

                            var key = $"{hook.Target}:{trimmed.ToLowerInvariant()}";
                            if ((_catalog is not null && _catalog.HasDefaulterFieldClaim(hook.Target, trimmed)) || !claimedFields.Add(key))
                            {
                                errors.Add(new TypedError(
                                    PluginErrorCodes.DefaulterFieldConflict,
                                    $"Defaulter field '{trimmed}' on '{hook.Target}' is already claimed by another module or extension.",
                                    "hooks",
                                    "defaulter-field-unique",
                                    args: ErrorArgs.Of(("command", hook.Target), ("field", trimmed))));
                            }
                        }
                    }

                    break;

                case ExtensionHookKind.Provider:
                    if (_catalog is not null && _catalog.SlotTypes(hook.Target) is not { } slotInfo)
                    {
                        errors.Add(UnknownTarget(hook.Target));
                    }
                    else if (_catalog is not null && _catalog.SlotTypes(hook.Target) is { } existingSlot && existingSlot.Mode != hook.SlotMode)
                    {
                        errors.Add(new TypedError(
                            PluginErrorCodes.SlotConflict,
                            $"Slot '{hook.Target}' is {existingSlot.Mode}, not {hook.SlotMode}.",
                            "hooks",
                            "slot-mode-matches",
                            args: ErrorArgs.Of(("slot", hook.Target))));
                    }
                    else if (hook.SlotMode == SlotMode.Exclusive)
                    {
                        if ((_catalog is not null && _catalog.HasExclusiveProvider(hook.Target)) || !claimedSlots.Add(hook.Target))
                        {
                            errors.Add(new TypedError(
                                PluginErrorCodes.SlotConflict,
                                $"Exclusive slot '{hook.Target}' is already filled.",
                                "hooks",
                                "exclusive-slot-available",
                                args: ErrorArgs.Of(("slot", hook.Target))));
                        }
                    }

                    break;

                case ExtensionHookKind.RuleProvider:
                    var desc = _catalog?.DescribeSlot(hook.Target);
                    if (_catalog is not null && (desc is null || !desc.IsRule))
                    {
                        errors.Add(UnknownTarget(hook.Target));
                    }
                    else
                    {
                        var ruleKey = $"{hook.Target}:{hook.ProviderName}";
                        if ((desc is not null && desc.RuleProviders.Contains(hook.ProviderName!, StringComparer.Ordinal))
                            || !claimedRules.Add(ruleKey))
                        {
                            errors.Add(new TypedError(
                                PluginErrorCodes.RuleProviderConflict,
                                $"Rule provider '{hook.ProviderName}' is already registered on slot '{hook.Target}'.",
                                "hooks",
                                "rule-provider-unique",
                                args: ErrorArgs.Of(("provider", hook.ProviderName ?? string.Empty), ("slot", hook.Target))));
                        }
                    }

                    break;

                case ExtensionHookKind.SyncReactor:
                    if (_catalog is not null && _catalog.EventType(hook.Target) is null && !_catalog.IsPartnerEvent(hook.Target))
                    {
                        errors.Add(UnknownTarget(hook.Target));
                    }

                    break;
            }
        }

        return errors;
    }

    private static Decision HandleSetUiExtension(SetUiExtension c, IReadContext reads)
    {
        if (reads.Context.Actor.Kind != ActorKind.Person)
        {
            return Decision.Refuse(new TypedError(
                PluginErrorCodes.PersonRequired,
                "Only a person can configure company UI extensions.",
                rule: "person-required"));
        }

        if (reads.Context.Company.Value == Guid.Empty)
        {
            return Decision.Refuse(new TypedError(
                PluginErrorCodes.InvalidManifest,
                "A company context is required to configure company UI extensions.",
                rule: "company-required"));
        }

        if (!Enum.IsDefined(c.TargetKind))
        {
            return Decision.Refuse(new TypedError(
                PluginErrorCodes.InvalidManifest,
                $"Unknown targetKind '{c.TargetKind}'.",
                "targetKind",
                "target-kind-valid"));
        }

        if (string.IsNullOrWhiteSpace(c.TargetId) || c.TargetId.Contains('/', StringComparison.Ordinal))
        {
            return Decision.Refuse(new TypedError(
                PluginErrorCodes.InvalidManifest,
                "TargetId must be non-empty and cannot contain '/'.",
                "targetId",
                "target-id-required"));
        }

        if (c.TargetKind == UiExtensionTargetKind.Record)
        {
            if (c.RecordExtension is null)
            {
                return Decision.Refuse(new TypedError(
                    PluginErrorCodes.InvalidManifest,
                    "RecordExtension is required when targetKind is record.",
                    "recordExtension",
                    "record-extension-required"));
            }

            var seenSectionIds = new HashSet<string>(StringComparer.Ordinal);
            var seenSectionFields = new HashSet<string>(StringComparer.Ordinal);
            foreach (var section in c.RecordExtension.Sections ?? [])
            {
                if (section is null || string.IsNullOrWhiteSpace(section.Id)
                    || section.Labels is null || !section.Labels.TryGetValue("en", out var en) || string.IsNullOrWhiteSpace(en)
                    || section.Fields is null || section.Fields.Count == 0 || section.Fields.Any(string.IsNullOrWhiteSpace))
                {
                    return Decision.Refuse(new TypedError(
                        PluginErrorCodes.InvalidManifest,
                        "Every record section requires a non-empty id, 'en' label and non-blank fields.",
                        "recordExtension",
                        "record-section-valid"));
                }

                if (!seenSectionIds.Add(section.Id))
                {
                    return Decision.Refuse(new TypedError(
                        PluginErrorCodes.InvalidManifest,
                        $"Duplicate record section id '{section.Id}'.",
                        "recordExtension",
                        "record-section-unique"));
                }

                foreach (var f in section.Fields)
                {
                    if (!seenSectionFields.Add(f))
                    {
                        return Decision.Refuse(new TypedError(
                            PluginErrorCodes.InvalidManifest,
                            $"Field '{f}' appears in multiple sections.",
                            "recordExtension",
                            "record-section-field-unique"));
                    }
                }
            }

            foreach (var action in c.RecordExtension.Actions ?? [])
            {
                if (action is null || string.IsNullOrWhiteSpace(action.Command) || !ContractNameAttribute.IsValid(action.Command))
                {
                    return Decision.Refuse(new TypedError(
                        PluginErrorCodes.InvalidManifest,
                        $"Invalid record action command '{action?.Command}'.",
                        "recordExtension",
                        "record-action-valid"));
                }

                if (action.Labels is not null && (!action.Labels.TryGetValue("en", out var en) || string.IsNullOrWhiteSpace(en)))
                {
                    return Decision.Refuse(new TypedError(
                        PluginErrorCodes.InvalidManifest,
                        $"Record action '{action.Command}' requires a non-blank 'en' label when labels are given.",
                        "recordExtension",
                        "record-action-valid"));
                }
            }

            foreach (var rel in c.RecordExtension.Related ?? [])
            {
                if (rel is null || string.IsNullOrWhiteSpace(rel.Id) || string.IsNullOrWhiteSpace(rel.Query) || string.IsNullOrWhiteSpace(rel.Filter)
                    || rel.Labels is null || !rel.Labels.TryGetValue("en", out var en) || string.IsNullOrWhiteSpace(en))
                {
                    return Decision.Refuse(new TypedError(
                        PluginErrorCodes.InvalidManifest,
                        "Every related list requires non-empty id, query, filter and 'en' label.",
                        "recordExtension",
                        "record-related-valid"));
                }
            }
        }
        else
        {
            if (c.ViewExtension is null || string.IsNullOrWhiteSpace(c.ViewExtension.ViewId))
            {
                return Decision.Refuse(new TypedError(
                    PluginErrorCodes.InvalidManifest,
                    "ViewExtension with a non-empty viewId is required when targetKind is view.",
                    "viewExtension",
                    "view-extension-required"));
            }

            foreach (var col in c.ViewExtension.AddColumns ?? [])
            {
                if (col is null || string.IsNullOrWhiteSpace(col.Field)
                    || (col.Labels is not null && (!col.Labels.TryGetValue("en", out var en) || string.IsNullOrWhiteSpace(en))))
                {
                    return Decision.Refuse(new TypedError(
                        PluginErrorCodes.InvalidManifest,
                        "Every added column requires a non-blank field and (if supplied) non-blank 'en' label.",
                        "viewExtension",
                        "view-column-valid"));
                }
            }

            foreach (var act in c.ViewExtension.AddListActions ?? [])
            {
                if (act is null || string.IsNullOrWhiteSpace(act.Command) || !ContractNameAttribute.IsValid(act.Command)
                    || act.Labels is null || !act.Labels.TryGetValue("en", out var en) || string.IsNullOrWhiteSpace(en)
                    || act.Prefill.ValueKind != System.Text.Json.JsonValueKind.Object)
                {
                    return Decision.Refuse(new TypedError(
                        PluginErrorCodes.InvalidManifest,
                        "Every list action requires a valid command, 'en' label and JSON object prefill.",
                        "viewExtension",
                        "view-action-valid"));
                }
            }

            foreach (var sec in c.ViewExtension.AddFormSections ?? [])
            {
                if (sec is null || string.IsNullOrWhiteSpace(sec.Id)
                    || sec.Title is null || !sec.Title.TryGetValue("en", out var en) || string.IsNullOrWhiteSpace(en)
                    || sec.Fields is null || sec.Fields.Count == 0 || sec.Fields.Any(string.IsNullOrWhiteSpace))
                {
                    return Decision.Refuse(new TypedError(
                        PluginErrorCodes.InvalidManifest,
                        "Every form section requires a non-empty id, 'en' title and non-blank fields.",
                        "viewExtension",
                        "view-section-valid"));
                }
            }
        }

        var stream = ExtensionStreams.UiExtension(reads.Context.Company, c.TargetKind, c.TargetId.Trim());
        var state = new UiExtensionState(c.TargetKind, c.TargetId.Trim(), Active: true, c.RecordExtension, c.ViewExtension);
        return Decision.Save(stream, state);
    }

    private static Decision HandleRemoveUiExtension(RemoveUiExtension c, IReadContext reads)
    {
        if (reads.Context.Actor.Kind != ActorKind.Person)
        {
            return Decision.Refuse(new TypedError(
                PluginErrorCodes.PersonRequired,
                "Only a person can remove company UI extensions.",
                rule: "person-required"));
        }

        if (reads.Context.Company.Value == Guid.Empty)
        {
            return Decision.Refuse(new TypedError(
                PluginErrorCodes.InvalidManifest,
                "A company context is required to remove company UI extensions.",
                rule: "company-required"));
        }

        if (!Enum.IsDefined(c.TargetKind))
        {
            return Decision.Refuse(new TypedError(
                PluginErrorCodes.InvalidManifest,
                $"Unknown targetKind '{c.TargetKind}'.",
                "targetKind",
                "target-kind-valid"));
        }

        if (string.IsNullOrWhiteSpace(c.TargetId) || c.TargetId.Contains('/', StringComparison.Ordinal))
        {
            return Decision.Refuse(new TypedError(
                PluginErrorCodes.InvalidManifest,
                "TargetId must be non-empty and cannot contain '/'.",
                "targetId",
                "target-id-required"));
        }

        var stream = ExtensionStreams.UiExtension(reads.Context.Company, c.TargetKind, c.TargetId.Trim());
        var existing = reads.Get<UiExtensionState>(stream);
        if (existing is null || !existing.Active)
        {
            return Decision.Refuse(new TypedError(
                PluginErrorCodes.NotInstalled,
                $"No active UI extension exists for {c.TargetKind.ToString().ToLowerInvariant()} '{c.TargetId}'.",
                "targetId",
                "ui-extension-exists"));
        }

        return Decision.Save(stream, existing with { Active = false, RecordExtension = null, ViewExtension = null });
    }

    private static TypedError UnknownTarget(string target) =>
        new(
            PluginErrorCodes.UnknownTarget,
            $"Hook target '{target}' does not exist in this server's catalog.",
            "hooks",
            "hook-target-exists",
            args: ErrorArgs.Of(("target", target)));

    private sealed class RefuseExtensionRestoreValidator : ICommandValidator<RestoreRecordVersion>
    {
        public IEnumerable<TypedError> Validate(RestoreRecordVersion command, IReadContext reads)
        {
            if (string.IsNullOrWhiteSpace(command.Record))
            {
                yield break;
            }

            if (command.Record.StartsWith(ExtensionStreams.PackageCategory + "/", StringComparison.Ordinal)
                || command.Record.StartsWith(ExtensionStreams.RegistryCategory + "/", StringComparison.Ordinal)
                || command.Record.StartsWith(ExtensionStreams.UiExtensionCategory + "/", StringComparison.Ordinal))
            {
                yield return new TypedError(
                    PluginErrorCodes.RestoreNotSupported,
                    "Installed extensions are changed with extensions.install and extensions.uninstall, not record.restore-version.",
                    "record",
                    "extensions-change-by-command",
                    new SuggestedCommand("extensions.install", "Install or uninstall the extension directly."));
            }
        }
    }
}
