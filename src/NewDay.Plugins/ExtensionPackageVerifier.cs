using NewDay.Kernel;

namespace NewDay.Plugins;

/// <summary>A verified extension package ready to compile and mount into a <see cref="ModuleCatalog"/> or install into a tenant.</summary>
/// <param name="Manifest">Parsed and validated manifest.</param>
/// <param name="ManifestJson">Exact signed manifest JSON.</param>
/// <param name="WasmBytes">Verified WebAssembly binary bytes.</param>
/// <param name="WasmInfo">Parsed imports and exports of <paramref name="WasmBytes"/>.</param>
/// <param name="Signature">Verified Ed25519 signature.</param>
public sealed record VerifiedExtensionPackage(
    ExtensionPackageManifest Manifest,
    string ManifestJson,
    byte[] WasmBytes,
    WasmModuleInfo WasmInfo,
    ExtensionSignature Signature);

/// <summary>Result of verifying an extension package at load or install time.</summary>
/// <param name="Package">The verified package when <see cref="Errors"/> is empty; otherwise null.</param>
/// <param name="Errors">All verification refusals found.</param>
public sealed record ExtensionVerificationResult(VerifiedExtensionPackage? Package, IReadOnlyList<TypedError> Errors)
{
    /// <summary>True when verification succeeded with zero errors.</summary>
    public bool Succeeded => Errors.Count == 0 && Package is not null;
}

/// <summary>
/// Verifies signed extension bundles before compilation or installation (spec <c>docs/specs/wasm-plugin-host.md</c>
/// decisions 3 and 8): Ed25519 signature, trust store membership, manifest validity, SHA-256 digest, WebAssembly
/// import allow-list (WASI off), exported hook functions and read-category restrictions.
/// </summary>
public static class ExtensionPackageVerifier
{
    /// <summary>Maximum allowed WebAssembly binary size (16 MiB).</summary>
    public const int MaxWasmBytes = 16 * 1024 * 1024;

    /// <summary>Host functions exposed to partner plugins under <c>extism:host/user</c>.</summary>
    public static IReadOnlySet<string> AllowedUserHostFunctions { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        WasmHostFunctions.GetContext,
        WasmHostFunctions.ReadStream,
        WasmHostFunctions.ReadStreamWithVersion,
        WasmHostFunctions.ReadRecordVersion,
        WasmHostFunctions.ReportProgress,
    };

    /// <summary>Category prefixes a partner plugin may never request read access to.</summary>
    private static readonly string[] ForbiddenCategoryPrefixes =
    [
        "person-data.",
        "personal-data.",
        "extensions.",
        "identity.",
        "number-series",
    ];

    /// <summary>Verifies <paramref name="bundle"/> against <paramref name="trustStore"/>.</summary>
    /// <param name="bundle">The signed bundle.</param>
    /// <param name="trustStore">Trusted publisher Ed25519 public keys.</param>
    /// <param name="allowWasi">False by default (Release 1); set true only when wrapped by a deterministic WASI layer (#179).</param>
    public static ExtensionVerificationResult Verify(
        ExtensionPackageBundle bundle,
        ExtensionTrustStore trustStore,
        bool allowWasi = false)
    {
        ArgumentNullException.ThrowIfNull(bundle);
        ArgumentNullException.ThrowIfNull(trustStore);

        if (bundle.Signature is null || string.IsNullOrWhiteSpace(bundle.Signature.Value))
        {
            return Fail(new TypedError(
                PluginErrorCodes.UnsignedPackage,
                "The extension package is not signed.",
                "signature",
                "package-signed"));
        }

        if (!string.Equals(bundle.Signature.Algorithm, ExtensionSigner.Algorithm, StringComparison.OrdinalIgnoreCase))
        {
            return Fail(new TypedError(
                PluginErrorCodes.InvalidSignature,
                $"Unsupported signature algorithm '{bundle.Signature.Algorithm}'; expected '{ExtensionSigner.Algorithm}'.",
                "signature",
                "signature-valid"));
        }

        if (string.IsNullOrWhiteSpace(bundle.Signature.KeyId) || !trustStore.TryGetKey(bundle.Signature.KeyId, out var publicKey))
        {
            var keyId = bundle.Signature.KeyId ?? string.Empty;
            return Fail(new TypedError(
                PluginErrorCodes.UntrustedKey,
                $"Signing key '{keyId}' is not in the trust store.",
                "keyId",
                "signing-key-trusted",
                args: ErrorArgs.Of(("keyId", keyId))));
        }

        if (!ExtensionSigner.VerifyManifest(bundle.ManifestJson, bundle.Signature.Value, publicKey))
        {
            return Fail(new TypedError(
                PluginErrorCodes.InvalidSignature,
                "The Ed25519 signature did not verify over the manifest JSON.",
                "signature",
                "signature-valid"));
        }

        if (!ExtensionPackageManifest.TryParse(bundle.ManifestJson, out var manifest, out var parseError) || manifest is null)
        {
            return Fail(new TypedError(
                PluginErrorCodes.InvalidManifest,
                parseError ?? "Manifest JSON is invalid.",
                "manifestJson",
                "manifest-valid"));
        }

        var errors = new List<TypedError>();
        ValidateManifestFields(manifest, bundle.Signature.KeyId, allowWasi, errors);
        if (errors.Count > 0)
        {
            return new ExtensionVerificationResult(null, errors);
        }

        if (bundle.WasmBytes is null || bundle.WasmBytes.Length == 0 || bundle.WasmBytes.Length > MaxWasmBytes)
        {
            return Fail(new TypedError(
                PluginErrorCodes.InvalidWasm,
                $"WebAssembly binary must be between 1 and {MaxWasmBytes} bytes.",
                "wasm",
                "wasm-valid"));
        }

        var actualDigest = ExtensionSigner.ComputeDigest(bundle.WasmBytes);
        if (bundle.WasmBytes.Length != manifest.Wasm.Size
            || !string.Equals(actualDigest, manifest.Wasm.Digest, StringComparison.Ordinal))
        {
            return Fail(new TypedError(
                PluginErrorCodes.DigestMismatch,
                $"WebAssembly binary digest/size mismatch: expected {manifest.Wasm.Digest} ({manifest.Wasm.Size} bytes), got {actualDigest} ({bundle.WasmBytes.Length} bytes).",
                "wasm",
                "wasm-digest-matches"));
        }

        if (!WasmBinaryInspector.TryInspect(bundle.WasmBytes, out var info, out var wasmError) || info is null)
        {
            return Fail(new TypedError(
                PluginErrorCodes.InvalidWasm,
                wasmError ?? "WebAssembly binary is malformed.",
                "wasm",
                "wasm-valid"));
        }

        if (info.ImportsWasi && !allowWasi)
        {
            return Fail(new TypedError(
                PluginErrorCodes.WasiNotAllowed,
                "WebAssembly plugins that import WASI (wasi_snapshot_preview1 / wasi_unstable) are refused.",
                "wasm",
                "wasi-off"));
        }

        foreach (var import in info.Imports)
        {
            if (IsAllowedImport(import, allowWasi))
            {
                continue;
            }

            var qualified = $"{import.Module}.{import.Name}";
            errors.Add(new TypedError(
                PluginErrorCodes.UnknownImport,
                $"The plugin imports an unsupported host function '{qualified}'.",
                "wasm",
                "imports-allowed",
                args: ErrorArgs.Of(("import", qualified))));
        }

        foreach (var hook in manifest.Hooks)
        {
            if (!info.ExportsFunction(hook.Function))
            {
                errors.Add(new TypedError(
                    PluginErrorCodes.MissingExport,
                    $"The plugin does not export hook function '{hook.Function}' declared for {hook.Kind} on '{hook.Target}'.",
                    "hooks",
                    "hook-export-exists",
                    args: ErrorArgs.Of(("function", hook.Function))));
            }
        }

        if (errors.Count > 0)
        {
            return new ExtensionVerificationResult(null, errors);
        }

        return new ExtensionVerificationResult(
            new VerifiedExtensionPackage(manifest, bundle.ManifestJson, [.. bundle.WasmBytes], info, bundle.Signature),
            []);
    }

    /// <summary>True when <paramref name="category"/> is protected and cannot be read by partner plugins.</summary>
    /// <param name="category">The stream/record category.</param>
    public static bool IsForbiddenCategory(string category) =>
        string.IsNullOrWhiteSpace(category)
        || ForbiddenCategoryPrefixes.Any(p => category.Equals(p, StringComparison.Ordinal) || category.StartsWith(p, StringComparison.Ordinal));

    private static bool IsAllowedImport(WasmImport import, bool allowWasi)
    {
        if (string.Equals(import.Module, "extism:host/env", StringComparison.Ordinal))
        {
            return true;
        }

        if (string.Equals(import.Module, "extism:host/user", StringComparison.Ordinal))
        {
            return AllowedUserHostFunctions.Contains(import.Name);
        }

        if (allowWasi && (string.Equals(import.Module, "wasi_snapshot_preview1", StringComparison.Ordinal)
            || string.Equals(import.Module, "wasi_unstable", StringComparison.Ordinal)))
        {
            return true;
        }

        return false;
    }

    private static void ValidateManifestFields(ExtensionPackageManifest manifest, string signatureKeyId, bool allowWasi, List<TypedError> errors)
    {
        if (manifest.SchemaVersion != ExtensionPackageManifest.CurrentSchemaVersion)
        {
            errors.Add(InvalidManifest($"Unsupported schemaVersion {manifest.SchemaVersion}; expected {ExtensionPackageManifest.CurrentSchemaVersion}."));
        }

        if (!ContractNameAttribute.IsValid(manifest.Id))
        {
            errors.Add(InvalidManifest($"Extension id '{manifest.Id}' must be in contract-name format (e.g. 'acme.invoice-guard')."));
        }

        if (string.IsNullOrWhiteSpace(manifest.Version))
        {
            errors.Add(InvalidManifest("Extension version must be non-empty."));
        }

        if (!string.Equals(manifest.AbiVersion, ExtensionPackageManifest.CurrentAbiVersion, StringComparison.Ordinal))
        {
            errors.Add(InvalidManifest($"Unsupported abiVersion '{manifest.AbiVersion}'; expected '{ExtensionPackageManifest.CurrentAbiVersion}'."));
        }

        if (manifest.Title is null || !manifest.Title.TryGetValue("en", out var enTitle) || string.IsNullOrWhiteSpace(enTitle))
        {
            errors.Add(InvalidManifest("Extension manifest requires a non-blank 'en' title."));
        }

        if (manifest.Publisher is null || !string.Equals(manifest.Publisher.KeyId, signatureKeyId, StringComparison.Ordinal))
        {
            errors.Add(new TypedError(
                PluginErrorCodes.InvalidSignature,
                "Manifest publisher.keyId does not match the signature keyId.",
                "keyId",
                "signature-valid"));
        }

        if (manifest.Wasm is null || string.IsNullOrWhiteSpace(manifest.Wasm.Digest) || manifest.Wasm.Size <= 0)
        {
            errors.Add(InvalidManifest("Extension manifest requires a valid wasm layer digest and positive size."));
        }
        else if (manifest.Wasm.RequiresWasi && !allowWasi)
        {
            errors.Add(new TypedError(
                PluginErrorCodes.WasiNotAllowed,
                "Extension manifest declares requiresWasi=true, which is disallowed without a deterministic WASI layer.",
                "wasm",
                "wasi-off"));
        }

        foreach (var category in manifest.Permissions?.ReadCategories ?? [])
        {
            if (IsForbiddenCategory(category))
            {
                errors.Add(new TypedError(
                    PluginErrorCodes.ForbiddenCategory,
                    $"Category '{category}' is protected and may not be read by partner extensions.",
                    "permissions",
                    "read-category-allowed",
                    args: ErrorArgs.Of(("category", category ?? string.Empty))));
            }
        }

        if (manifest.Hooks is null)
        {
            errors.Add(InvalidManifest("Extension manifest requires a hooks array."));
            return;
        }

        foreach (var hook in manifest.Hooks)
        {
            if (hook is null || string.IsNullOrWhiteSpace(hook.Target) || string.IsNullOrWhiteSpace(hook.Function))
            {
                errors.Add(InvalidManifest("Every hook requires a non-empty target and function name."));
                continue;
            }

            if (hook.Kind == ExtensionHookKind.Defaulter)
            {
                foreach (var field in hook.Fields ?? [])
                {
                    if (string.IsNullOrWhiteSpace(field))
                    {
                        errors.Add(InvalidManifest($"Defaulter on '{hook.Target}' declares a blank field name."));
                    }
                }
            }

            if (hook.Kind == ExtensionHookKind.RuleProvider)
            {
                if (string.IsNullOrWhiteSpace(hook.ProviderName)
                    || string.Equals(hook.ProviderName, RuleBindings.BuiltIn, StringComparison.Ordinal)
                    || !ContractNameAttribute.IsValid(hook.ProviderName))
                {
                    errors.Add(new TypedError(
                        PluginErrorCodes.RuleProviderConflict,
                        $"Rule provider name '{hook.ProviderName}' on slot '{hook.Target}' must be a valid contract name and never '{RuleBindings.BuiltIn}'.",
                        "hooks",
                        "rule-provider-valid",
                        args: ErrorArgs.Of(("provider", hook.ProviderName ?? string.Empty), ("slot", hook.Target))));
                }

                if (hook.Title is not null && (!hook.Title.TryGetValue("en", out var ruleEn) || string.IsNullOrWhiteSpace(ruleEn)))
                {
                    errors.Add(InvalidManifest($"Rule provider '{hook.ProviderName}' on slot '{hook.Target}' declares a title without a non-blank 'en' entry."));
                }
            }
        }
    }

    private static TypedError InvalidManifest(string message) =>
        new(PluginErrorCodes.InvalidManifest, message, "manifestJson", "manifest-valid");

    private static ExtensionVerificationResult Fail(TypedError error) => new(null, [error]);
}
