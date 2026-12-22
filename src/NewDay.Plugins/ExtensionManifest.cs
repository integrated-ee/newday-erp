using System.Text.Json;
using System.Text.Json.Serialization;
using NewDay.Kernel;

namespace NewDay.Plugins;

/// <summary>The hook kinds a WebAssembly extension package may declare (spec <c>docs/specs/wasm-plugin-host.md</c>).</summary>
public enum ExtensionHookKind
{
    /// <summary>Validates a command before its handler runs (enforcing or advisory).</summary>
    Validator,

    /// <summary>Fills default fields on a command before validation and handling.</summary>
    Defaulter,

    /// <summary>Contributes extra events or errors after a command handler succeeds.</summary>
    Contributor,

    /// <summary>Fills an exclusive or chained <see cref="ProviderSlot{TRequest, TResult}"/>.</summary>
    Provider,

    /// <summary>Registers a named rule provider on a declared decision rule (ADR 0041).</summary>
    RuleProvider,

    /// <summary>Reacts to a decided event synchronously inside the same atomic plan.</summary>
    SyncReactor,
}

/// <summary>Describes the WebAssembly module layer of an OCI-compatible extension package.</summary>
/// <param name="Digest">Expected SHA-256 digest in OCI format <c>sha256:&lt;64 lowercase hex&gt;</c>.</param>
/// <param name="Size">Expected exact byte length of the <c>.wasm</c> binary.</param>
/// <param name="RequiresWasi">Whether the binary declares WASI imports (must be false without a deterministic WASI layer).</param>
public sealed record ExtensionWasmLayer(string Digest, long Size, bool RequiresWasi = false);

/// <summary>Declares one hook exported by a WebAssembly extension.</summary>
/// <param name="Kind">The hook kind.</param>
/// <param name="Target">Command contract name, event contract name, or provider slot name.</param>
/// <param name="Function">Exact WebAssembly export function name.</param>
public sealed record ExtensionHookDeclaration(ExtensionHookKind Kind, string Target, string Function)
{
    /// <summary>For <see cref="ExtensionHookKind.Validator"/>: <see cref="ValidatorMode.Enforcing"/> (default) or <see cref="ValidatorMode.Advisory"/>.</summary>
    public ValidatorMode ValidatorMode { get; init; } = ValidatorMode.Enforcing;

    /// <summary>For <see cref="ExtensionHookKind.Provider"/>: <see cref="SlotMode.Exclusive"/> or <see cref="SlotMode.Chained"/>.</summary>
    public SlotMode SlotMode { get; init; } = SlotMode.Exclusive;

    /// <summary>
    /// For <see cref="ExtensionHookKind.Defaulter"/>: the command's own members it fills in, by JSON name, without regard to case. It
    /// changes no other, no two extensions claim the same, and none may be one the server fills (spec WPH40). Required at install.
    /// </summary>
    public IReadOnlyList<string> Fields { get; init; } = [];

    /// <summary>For <see cref="ExtensionHookKind.RuleProvider"/>: the unique provider name (contract-name format, never <c>built-in</c>).</summary>
    [AgentVisible("signed extension manifest rule provider identifier")]
    public string? ProviderName { get; init; }

    /// <summary>For <see cref="ExtensionHookKind.RuleProvider"/>: localized title (must include <c>en</c>).</summary>
    [AgentVisible("signed extension manifest localized title")]
    public IReadOnlyDictionary<string, string>? Title { get; init; }

    /// <summary>For <see cref="ExtensionHookKind.RuleProvider"/>: localized description.</summary>
    [AgentVisible("signed extension manifest localized description")]
    public IReadOnlyDictionary<string, string>? Description { get; init; }
}

/// <summary>Least-privilege permissions declared in an extension manifest.</summary>
/// <param name="ReadCategories">Stream/record categories the plugin is permitted to read via host functions.</param>
public sealed record ExtensionPermissions(IReadOnlyList<string> ReadCategories);

/// <summary>Publisher identity metadata embedded in the signed manifest.</summary>
/// <param name="KeyId">Signing key identifier matching an entry in the host's <see cref="ExtensionTrustStore"/>.</param>
/// <param name="Name">Optional publisher display name.</param>
public sealed record ExtensionPublisher(string KeyId, string? Name = null);

/// <summary>Detached cryptographic signature over the canonical UTF-8 bytes of the extension manifest JSON.</summary>
/// <param name="Algorithm">Signature algorithm (currently <c>ed25519</c>).</param>
/// <param name="KeyId">Key identifier used to sign the manifest.</param>
/// <param name="Value">Base64-encoded signature bytes.</param>
public sealed record ExtensionSignature(string Algorithm, string KeyId, string Value);

/// <summary>
/// OCI-compatible manifest of a signed WebAssembly extension package (spec <c>docs/specs/wasm-plugin-host.md</c>).
/// Signed as canonical UTF-8 JSON with Ed25519; the <see cref="Wasm"/> layer digest binds the binary bytes.
/// </summary>
/// <param name="SchemaVersion">Manifest format version (1).</param>
/// <param name="Id">Unique extension identifier in contract-name format (e.g. <c>acme.invoice-guard</c>).</param>
/// <param name="Version">Semantic version (e.g. <c>1.0.0</c>).</param>
/// <param name="AbiVersion">Host ABI version (<c>"1"</c>).</param>
/// <param name="Title">Localized display title (must include <c>en</c>).</param>
/// <param name="Description">Localized description (must include <c>en</c>).</param>
/// <param name="Publisher">Publisher signing key metadata.</param>
/// <param name="Wasm">WebAssembly binary layer digest and size.</param>
/// <param name="Permissions">Least-privilege read permissions.</param>
/// <param name="Hooks">Hooks exported by the plugin.</param>
public sealed record ExtensionPackageManifest(
    int SchemaVersion,
    string Id,
    string Version,
    string AbiVersion,
    IReadOnlyDictionary<string, string> Title,
    IReadOnlyDictionary<string, string> Description,
    ExtensionPublisher Publisher,
    ExtensionWasmLayer Wasm,
    ExtensionPermissions Permissions,
    IReadOnlyList<ExtensionHookDeclaration> Hooks)
{
    /// <summary>Current manifest schema version.</summary>
    public const int CurrentSchemaVersion = 1;

    /// <summary>Current plugin host ABI version.</summary>
    public const string CurrentAbiVersion = "1";

    /// <summary>Optional requested per-call limits (clamped to <see cref="PluginLimits.Ceiling"/> by the host).</summary>
    public PluginLimits? Limits { get; init; }

    /// <summary>Optional partner-defined versioned record categories (#552).</summary>
    public IReadOnlyList<PartnerRecordManifest> Records { get; init; } = [];

    /// <summary>Optional partner-defined commands handled by Wasm exports (#552).</summary>
    public IReadOnlyList<PartnerCommandManifest> Commands { get; init; } = [];

    /// <summary>Optional partner-defined events (#552).</summary>
    public IReadOnlyList<PartnerEventManifest> Events { get; init; } = [];

    /// <summary>Optional partner-defined OAuth scopes (#552).</summary>
    public IReadOnlyList<PartnerScopeManifest> Scopes { get; init; } = [];

    /// <summary>Optional explicit view JSON objects registered into the catalog (#552).</summary>
    public IReadOnlyList<string> Views { get; init; } = [];

    /// <summary>Optional UI extensions adding actions, related lists, sections or layout onto existing record views (#553).</summary>
    public IReadOnlyList<PartnerRecordExtensionManifest> RecordExtensions { get; init; } = [];

    /// <summary>Optional UI extensions adding columns, list actions, filters or form sections onto existing views (#553).</summary>
    public IReadOnlyList<ViewExtension> ViewExtensions { get; init; } = [];

    /// <summary>Serializes this manifest into deterministic UTF-8 JSON for signing.</summary>
    public string ToCanonicalJson() => JsonSerializer.Serialize(this, ExtensionManifestJson.Options);

    /// <summary>Parses a manifest from JSON; returns null with an error description when malformed.</summary>
    /// <param name="json">Raw manifest JSON.</param>
    /// <param name="manifest">Parsed manifest on success.</param>
    /// <param name="error">Error message on failure.</param>
    public static bool TryParse(string json, out ExtensionPackageManifest? manifest, out string? error)
    {
        manifest = null;
        error = null;
        if (string.IsNullOrWhiteSpace(json))
        {
            error = "Manifest JSON is empty.";
            return false;
        }

        try
        {
            manifest = JsonSerializer.Deserialize<ExtensionPackageManifest>(json, ExtensionManifestJson.Options);
            if (manifest is null)
            {
                error = "Manifest JSON deserialized to null.";
                return false;
            }

            return true;
        }
        catch (JsonException ex)
        {
            error = $"Manifest JSON is malformed: {ex.Message}";
            return false;
        }
    }
}

/// <summary>
/// A complete signed extension bundle: exact signed manifest JSON, raw WebAssembly binary bytes, and Ed25519
/// signature.
/// </summary>
/// <param name="ManifestJson">Exact UTF-8 manifest JSON that was signed.</param>
/// <param name="WasmBytes">Raw WebAssembly module bytes.</param>
/// <param name="Signature">Detached signature over <paramref name="ManifestJson"/>.</param>
public sealed record ExtensionPackageBundle(string ManifestJson, byte[] WasmBytes, ExtensionSignature Signature);

/// <summary>Shared JSON options for extension manifests and bundles.</summary>
public static class ExtensionManifestJson
{
    /// <summary>Camel-case, strict JSON options for extension manifests.</summary>
    public static JsonSerializerOptions Options { get; } = CreateOptions();

    private static JsonSerializerOptions CreateOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            WriteIndented = false,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        };
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.KebabCaseLower));
        options.MakeReadOnly(populateMissingResolver: true);
        return options;
    }
}
