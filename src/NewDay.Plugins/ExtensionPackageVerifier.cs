using System.Text.Json;
using System.Text.RegularExpressions;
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
public static partial class ExtensionPackageVerifier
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
        WasmHostFunctions.WasiClockTimeNs,
        WasmHostFunctions.WasiRandomSeed,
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

        if (info.ImportsWasi)
        {
            if (!allowWasi)
            {
                return Fail(new TypedError(
                    PluginErrorCodes.WasiNotAllowed,
                    "WebAssembly plugins that import WASI (wasi_snapshot_preview1 / wasi_unstable) are refused.",
                    "wasm",
                    "wasi-off"));
            }

            var wasiErrors = DeterministicWasiLayer.ValidateWasiImports(info);
            if (wasiErrors.Count > 0)
            {
                errors.AddRange(wasiErrors);
            }
        }

        foreach (var import in info.Imports)
        {
            if (IsAllowedImport(import, allowWasi)
                || (allowWasi && (string.Equals(import.Module, "wasi_snapshot_preview1", StringComparison.Ordinal)
                    || string.Equals(import.Module, "wasi_unstable", StringComparison.Ordinal))))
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

        foreach (var command in manifest.Commands ?? [])
        {
            if (command is not null && !string.IsNullOrWhiteSpace(command.Function) && !info.ExportsFunction(command.Function))
            {
                errors.Add(new TypedError(
                    PluginErrorCodes.MissingExport,
                    $"The plugin does not export handler function '{command.Function}' declared for partner command '{command.Name}'.",
                    "commands",
                    "hook-export-exists",
                    args: ErrorArgs.Of(("function", command.Function))));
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

    internal static bool IsAllowedImport(WasmImport import, bool allowWasi)
    {
        if (string.Equals(import.Module, "extism:host/env", StringComparison.Ordinal))
        {
            return true;
        }

        if (string.Equals(import.Module, "extism:host/user", StringComparison.Ordinal))
        {
            return AllowedUserHostFunctions.Contains(import.Name);
        }

        if (allowWasi && DeterministicWasiLayer.IsSupportedWasiImport(import))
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
        else if (IsForbiddenCategory(manifest.Id)
            || ReservedCommands.Contains(manifest.Id + ".")
            || string.Equals(manifest.Id, "kernel", StringComparison.Ordinal)
            || manifest.Id.StartsWith("kernel.", StringComparison.Ordinal))
        {
            errors.Add(InvalidManifest($"Extension id '{manifest.Id}' uses a reserved platform namespace."));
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
                if (ReservedCommands.Contains(hook.Target))
                {
                    errors.Add(new TypedError(
                        PluginErrorCodes.DefaulterNotAllowed,
                        $"Extension '{manifest.Id}' registers a defaulter on '{hook.Target}', which no extension may change.",
                        "hooks",
                        ReservedCommands.Rule,
                        args: ErrorArgs.Of(("command", hook.Target))));
                }

                foreach (var field in hook.Fields ?? [])
                {
                    if (string.IsNullOrWhiteSpace(field))
                    {
                        errors.Add(InvalidManifest($"Defaulter on '{hook.Target}' declares a blank field name."));
                    }
                }
            }

            if (hook.Kind is ExtensionHookKind.Provider or ExtensionHookKind.RuleProvider && HostSlots.Contains(hook.Target))
            {
                errors.Add(new TypedError(
                    PluginErrorCodes.InvalidManifest,
                    $"Extension '{manifest.Id}' answers slot '{hook.Target}', which only the host fills.",
                    "hooks",
                    HostSlots.Rule,
                    args: ErrorArgs.Of(("slot", hook.Target))));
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

        ValidatePartnerDeclarations(manifest, errors);
    }

    private static void ValidatePartnerDeclarations(ExtensionPackageManifest manifest, List<TypedError> errors)
    {
        var nsPrefix = manifest.Id + ".";

        foreach (var rec in manifest.Records ?? [])
        {
            if (rec is null || !ContractNameAttribute.IsValid(rec.Category) || !rec.Category.StartsWith(nsPrefix, StringComparison.Ordinal))
            {
                errors.Add(InvalidManifest($"Partner record category '{rec?.Category}' must be a contract name starting with '{nsPrefix}'."));
                continue;
            }

            if (string.IsNullOrWhiteSpace(rec.Entity) || !EntityNamePattern().IsMatch(rec.Entity))
            {
                errors.Add(InvalidManifest($"Partner record '{rec.Category}' entity '{rec.Entity}' is not a valid entity name."));
            }

            if (rec.Labels is null || !rec.Labels.TryGetValue("en", out var en) || string.IsNullOrWhiteSpace(en))
            {
                errors.Add(InvalidManifest($"Partner record '{rec.Category}' requires a non-blank 'en' label."));
            }

            foreach (var problem in PartnerRecordDefinition.ValidateFields(rec.Category, rec.Fields))
            {
                errors.Add(InvalidManifest(problem));
            }

            var fieldNames = (rec.Fields ?? []).Where(f => f is not null && !string.IsNullOrWhiteSpace(f.Name)).Select(f => f.Name).ToHashSet(StringComparer.Ordinal);
            if (!string.IsNullOrWhiteSpace(rec.TitleField) && !fieldNames.Contains(rec.TitleField))
            {
                errors.Add(InvalidManifest($"Partner record '{rec.Category}' titleField '{rec.TitleField}' is not declared in fields."));
            }

            if (!string.IsNullOrWhiteSpace(rec.NumberField) && !fieldNames.Contains(rec.NumberField))
            {
                errors.Add(InvalidManifest($"Partner record '{rec.Category}' numberField '{rec.NumberField}' is not declared in fields."));
            }

            if (!string.IsNullOrWhiteSpace(rec.StatusField) && !fieldNames.Contains(rec.StatusField))
            {
                errors.Add(InvalidManifest($"Partner record '{rec.Category}' statusField '{rec.StatusField}' is not declared in fields."));
            }

            foreach (var action in rec.Actions ?? [])
            {
                if (action is null || string.IsNullOrWhiteSpace(action.Command))
                {
                    errors.Add(InvalidManifest($"Partner record '{rec.Category}' action requires a non-empty command name."));
                }
                else if (action.WhenStatus is { Count: > 1 })
                {
                    errors.Add(InvalidManifest($"Partner record '{rec.Category}' action '{action.Command}' whenStatus supports at most one status value."));
                }
            }

            if (rec.List is { } list)
            {
                if (string.IsNullOrWhiteSpace(list.QueryName) || !ContractNameAttribute.IsValid(list.QueryName) || !list.QueryName.StartsWith(nsPrefix, StringComparison.Ordinal))
                {
                    errors.Add(InvalidManifest($"Partner record '{rec.Category}' list queryName '{list.QueryName}' must be a valid query name starting with '{nsPrefix}'."));
                }

                if (!string.IsNullOrWhiteSpace(list.DefaultSort))
                {
                    try
                    {
                        var parsedSort = QuerySort.Parse(list.DefaultSort);
                        if (!fieldNames.Contains(parsedSort.Field))
                        {
                            errors.Add(InvalidManifest($"Partner record '{rec.Category}' defaultSort field '{parsedSort.Field}' is not declared in fields."));
                        }
                    }
                    catch (FormatException e)
                    {
                        errors.Add(InvalidManifest($"Partner record '{rec.Category}' has invalid defaultSort '{list.DefaultSort}': {e.Message}"));
                    }
                }
            }

            foreach (var problem in PartnerRecordMigrator.ValidateChain(rec.Category, rec.SchemaVersion, rec.Migrations))
            {
                errors.Add(InvalidManifest(problem));
            }
        }

        foreach (var cmd in manifest.Commands ?? [])
        {
            if (cmd is null || !ContractNameAttribute.IsValid(cmd.Name) || !cmd.Name.StartsWith(nsPrefix, StringComparison.Ordinal))
            {
                errors.Add(InvalidManifest($"Partner command '{cmd?.Name}' must be a contract name starting with '{nsPrefix}'."));
                continue;
            }

            if (string.IsNullOrWhiteSpace(cmd.Function))
            {
                errors.Add(InvalidManifest($"Partner command '{cmd.Name}' requires a non-empty Wasm export function name."));
            }

            if (cmd.Labels is null || !cmd.Labels.TryGetValue("en", out var en) || string.IsNullOrWhiteSpace(en))
            {
                errors.Add(InvalidManifest($"Partner command '{cmd.Name}' requires a non-blank 'en' label."));
            }

            foreach (var problem in PartnerRecordDefinition.ValidateFields(cmd.Name, cmd.Fields))
            {
                errors.Add(InvalidManifest(problem));
            }
        }

        foreach (var ev in manifest.Events ?? [])
        {
            if (ev is null || !ContractNameAttribute.IsValid(ev.Name) || !ev.Name.StartsWith(nsPrefix, StringComparison.Ordinal))
            {
                errors.Add(InvalidManifest($"Partner event '{ev?.Name}' must be a contract name starting with '{nsPrefix}'."));
                continue;
            }

            if (ev.SchemaVersion < 1)
            {
                errors.Add(InvalidManifest($"Partner event '{ev.Name}' schemaVersion must be at least 1."));
            }

            if (ev.Labels is null || !ev.Labels.TryGetValue("en", out var en) || string.IsNullOrWhiteSpace(en))
            {
                errors.Add(InvalidManifest($"Partner event '{ev.Name}' requires a non-blank 'en' label."));
            }

            foreach (var problem in PartnerRecordDefinition.ValidateFields(ev.Name, ev.Fields))
            {
                errors.Add(InvalidManifest(problem));
            }
        }

        foreach (var scope in manifest.Scopes ?? [])
        {
            if (scope is null || string.IsNullOrWhiteSpace(scope.Name) || !ContractNameAttribute.IsValid(scope.Name) || !scope.Name.StartsWith(nsPrefix, StringComparison.Ordinal))
            {
                errors.Add(InvalidManifest($"Partner scope '{scope?.Name}' must be a contract name starting with '{nsPrefix}'."));
                continue;
            }

            if (scope.Labels is null || !scope.Labels.TryGetValue("en", out var en) || string.IsNullOrWhiteSpace(en))
            {
                errors.Add(InvalidManifest($"Partner scope '{scope.Name}' requires a non-blank 'en' label."));
            }

            if (scope.Commands is null || scope.Commands.Count == 0)
            {
                errors.Add(InvalidManifest($"Partner scope '{scope.Name}' must declare at least one command pattern."));
                continue;
            }

            foreach (var pattern in scope.Commands)
            {
                var isValidPattern = !string.IsNullOrWhiteSpace(pattern)
                    && pattern.StartsWith(nsPrefix, StringComparison.Ordinal)
                    && (string.Equals(pattern, nsPrefix + "*", StringComparison.Ordinal)
                        || ContractNameAttribute.IsValid(pattern)
                        || (pattern.EndsWith(".*", StringComparison.Ordinal) && ContractNameAttribute.IsValid(pattern[..^2])));
                if (!isValidPattern)
                {
                    errors.Add(InvalidManifest($"Partner scope '{scope.Name}' command pattern '{pattern}' must start with '{nsPrefix}' and be a valid command or wildcard pattern."));
                }
            }
        }

        foreach (var viewJson in manifest.Views ?? [])
        {
            if (string.IsNullOrWhiteSpace(viewJson))
            {
                errors.Add(InvalidManifest("Partner view JSON cannot be empty."));
                continue;
            }

            try
            {
                using var doc = JsonDocument.Parse(viewJson);
                if (doc.RootElement.ValueKind != JsonValueKind.Object
                    || !doc.RootElement.TryGetProperty("id", out var idEl)
                    || idEl.ValueKind != JsonValueKind.String
                    || string.IsNullOrWhiteSpace(idEl.GetString())
                    || !idEl.GetString()!.StartsWith(nsPrefix, StringComparison.Ordinal))
                {
                    errors.Add(InvalidManifest($"Partner view must be a JSON object whose 'id' starts with '{nsPrefix}'."));
                }
            }
            catch (JsonException e)
            {
                errors.Add(InvalidManifest($"Partner view contains invalid JSON: {e.Message}"));
            }
        }

        foreach (var recExt in manifest.RecordExtensions ?? [])
        {
            if (recExt is null || string.IsNullOrWhiteSpace(recExt.Entity) || !EntityNamePattern().IsMatch(recExt.Entity))
            {
                errors.Add(InvalidManifest($"Record extension target entity '{recExt?.Entity}' is not a valid entity name."));
                continue;
            }

            foreach (var action in recExt.Actions ?? [])
            {
                if (action is null || string.IsNullOrWhiteSpace(action.Command) || !ContractNameAttribute.IsValid(action.Command))
                {
                    errors.Add(InvalidManifest($"Record extension on '{recExt.Entity}' declares invalid action command '{action?.Command}'."));
                }
                else if (action.Labels is null || !action.Labels.TryGetValue("en", out var en) || string.IsNullOrWhiteSpace(en))
                {
                    errors.Add(InvalidManifest($"Record extension action '{action.Command}' on '{recExt.Entity}' requires a non-blank 'en' label."));
                }
                else if (action.WhenStatus is { Count: > 1 })
                {
                    errors.Add(InvalidManifest($"Record extension action '{action.Command}' on '{recExt.Entity}' whenStatus supports at most one status value."));
                }
            }

            foreach (var rel in recExt.Related ?? [])
            {
                if (rel is null || string.IsNullOrWhiteSpace(rel.Id) || string.IsNullOrWhiteSpace(rel.Query) || string.IsNullOrWhiteSpace(rel.Filter))
                {
                    errors.Add(InvalidManifest($"Record extension on '{recExt.Entity}' declares an incomplete related list."));
                }
                else if (rel.Labels is null || !rel.Labels.TryGetValue("en", out var en) || string.IsNullOrWhiteSpace(en))
                {
                    errors.Add(InvalidManifest($"Record extension related list '{rel.Id}' on '{recExt.Entity}' requires a non-blank 'en' label."));
                }
            }

            foreach (var sec in recExt.Sections ?? [])
            {
                if (sec is null || string.IsNullOrWhiteSpace(sec.Id))
                {
                    errors.Add(InvalidManifest($"Record extension on '{recExt.Entity}' declares a section without an id."));
                }
                else if (sec.Labels is null || !sec.Labels.TryGetValue("en", out var en) || string.IsNullOrWhiteSpace(en))
                {
                    errors.Add(InvalidManifest($"Record extension section '{sec.Id}' on '{recExt.Entity}' requires a non-blank 'en' label."));
                }
                else if (sec.Fields is null || sec.Fields.Count == 0 || sec.Fields.Any(string.IsNullOrWhiteSpace))
                {
                    errors.Add(InvalidManifest($"Record extension section '{sec.Id}' on '{recExt.Entity}' requires at least one field."));
                }
            }
        }

        foreach (var viewExt in manifest.ViewExtensions ?? [])
        {
            if (viewExt is null || string.IsNullOrWhiteSpace(viewExt.ViewId))
            {
                errors.Add(InvalidManifest("View extension requires a non-empty viewId."));
                continue;
            }

            foreach (var col in viewExt.AddColumns ?? [])
            {
                if (col is null || string.IsNullOrWhiteSpace(col.Field))
                {
                    errors.Add(InvalidManifest($"View extension on '{viewExt.ViewId}' declares a blank column field."));
                }
                else if (col.Labels is not null && (!col.Labels.TryGetValue("en", out var en) || string.IsNullOrWhiteSpace(en)))
                {
                    errors.Add(InvalidManifest($"View extension column '{col.Field}' on '{viewExt.ViewId}' requires a non-blank 'en' label when labels are supplied."));
                }
            }

            foreach (var action in viewExt.AddListActions ?? [])
            {
                if (action is null || string.IsNullOrWhiteSpace(action.Command) || !ContractNameAttribute.IsValid(action.Command))
                {
                    errors.Add(InvalidManifest($"View extension on '{viewExt.ViewId}' declares invalid list action command '{action?.Command}'."));
                }
                else if (action.Labels is null || !action.Labels.TryGetValue("en", out var en) || string.IsNullOrWhiteSpace(en))
                {
                    errors.Add(InvalidManifest($"View extension list action '{action.Command}' on '{viewExt.ViewId}' requires a non-blank 'en' label."));
                }
                else if (action.Prefill.ValueKind != JsonValueKind.Object)
                {
                    errors.Add(InvalidManifest($"View extension list action '{action.Command}' on '{viewExt.ViewId}' prefill must be a JSON object."));
                }
            }

            foreach (var sec in viewExt.AddFormSections ?? [])
            {
                if (sec is null || string.IsNullOrWhiteSpace(sec.Id))
                {
                    errors.Add(InvalidManifest($"View extension on '{viewExt.ViewId}' declares a form section without an id."));
                }
                else if (sec.Title is null || !sec.Title.TryGetValue("en", out var en) || string.IsNullOrWhiteSpace(en))
                {
                    errors.Add(InvalidManifest($"View extension form section '{sec.Id}' on '{viewExt.ViewId}' requires a non-blank 'en' title."));
                }
                else if (sec.Fields is null || sec.Fields.Count == 0 || sec.Fields.Any(string.IsNullOrWhiteSpace))
                {
                    errors.Add(InvalidManifest($"View extension form section '{sec.Id}' on '{viewExt.ViewId}' requires at least one field."));
                }
            }
        }
    }

    private static TypedError InvalidManifest(string message) =>
        new(PluginErrorCodes.InvalidManifest, message, "manifestJson", "manifest-valid");

    private static ExtensionVerificationResult Fail(TypedError error) => new(null, [error]);

    [GeneratedRegex("^[a-z][a-z0-9-]*$", RegexOptions.CultureInvariant)]
    private static partial Regex EntityNamePattern();
}
