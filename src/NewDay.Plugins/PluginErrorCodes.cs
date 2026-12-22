using NewDay.Kernel;

namespace NewDay.Plugins;

/// <summary>
/// Stable error codes for the WebAssembly plugin runtime and extension package lifecycle
/// (spec <c>docs/specs/wasm-plugin-host.md</c>, #35). Every code carries <c>en</c> and <c>et</c> texts for the UI message
/// catalogue (<c>MessageCatalogTests</c>).
/// </summary>
public static class PluginErrorCodes
{
    /// <summary>A plugin call ran out of its deterministic instruction fuel budget.</summary>
    [Text("en", "Plugin {plugin} ran out of fuel in {function}.")]
    [Text("et", "Plugin {plugin} ületas funktsioonis {function} juhiste limiidi.")]
    public const string FuelExhausted = "plugin.fuel-exhausted";

    /// <summary>A plugin call exceeded its wall-clock timeout.</summary>
    [Text("en", "Plugin {plugin} timed out in {function}.")]
    [Text("et", "Plugina {plugin} funktsioon {function} aegus.")]
    public const string Timeout = "plugin.timeout";

    /// <summary>A plugin call was cancelled via its cancellation token.</summary>
    [Text("en", "Plugin {plugin} call {function} was cancelled.")]
    [Text("et", "Plugina {plugin} väljakutse {function} katkestati.")]
    public const string Cancelled = "plugin.cancelled";

    /// <summary>A plugin call exceeded its WebAssembly linear memory page limit.</summary>
    [Text("en", "Plugin {plugin} exceeded its memory limit in {function}.")]
    [Text("et", "Plugin {plugin} ületas funktsioonis {function} mälulimiidi.")]
    public const string MemoryLimit = "plugin.memory-limit";

    /// <summary>A plugin executed a WebAssembly trap (e.g. unreachable or out-of-bounds access).</summary>
    [Text("en", "Plugin {plugin} trapped in {function}.")]
    [Text("et", "Plugin {plugin} peatus funktsioonis {function} veaga.")]
    public const string Trap = "plugin.trap";

    /// <summary>A plugin call failed with an error from the plugin or runtime.</summary>
    [Text("en", "Plugin {plugin} failed in {function}.")]
    [Text("et", "Plugina {plugin} funktsioon {function} ebaõnnestus.")]
    public const string Failed = "plugin.failed";

    /// <summary>A plugin returned output that did not match the expected JSON contract.</summary>
    [Text("en", "Plugin {plugin} returned invalid output from {function}.")]
    [Text("et", "Plugin {plugin} tagastas funktsioonist {function} vigase väljundi.")]
    [NextStep("en", "Ask the publisher for a corrected version of the extension.")]
    [NextStep("et", "Küsi laienduse väljaandjalt parandatud versiooni.")]
    public const string InvalidOutput = "plugin.invalid-output";

    /// <summary>A host function invoked by the plugin failed.</summary>
    [Text("en", "A host read requested by plugin {plugin} in {function} failed.")]
    [Text("et", "Plugina {plugin} funktsiooni {function} andmepäring ebaõnnestus.")]
    public const string HostFunctionFailed = "plugin.host-function-failed";

    /// <summary>A plugin module could not be compiled or instantiated by the runtime.</summary>
    [Text("en", "Plugin {plugin} could not be loaded.")]
    [Text("et", "Pluginat {plugin} ei saanud laadida.")]
    public const string LoadFailed = "plugin.load-failed";

    /// <summary>A plugin tried to read a stream category it did not declare permission for.</summary>
    [Text("en", "Plugin {plugin} is not permitted to read category {category}.")]
    [Text("et", "Pluginal {plugin} puudub õigus lugeda kategooriat {category}.")]
    public const string ReadNotPermitted = "plugin.read-not-permitted";

    /// <summary>Only a person may install or uninstall extensions.</summary>
    [Text("en", "Only a person can manage installed extensions.")]
    [Text("et", "Ainult inimene saab paigaldatud laiendusi hallata.")]
    public const string PersonRequired = "extensions.person-required";

    /// <summary>The extension package carries no signature.</summary>
    [Text("en", "The extension package is not signed.")]
    [Text("et", "Laienduspakett ei ole allkirjastatud.")]
    public const string UnsignedPackage = "extensions.unsigned-package";

    /// <summary>The extension package was signed by a key not in the trust store.</summary>
    [Text("en", "Signing key {keyId} is not trusted.")]
    [Text("et", "Allkirjastamisvõti {keyId} ei ole usaldusväärne.")]
    public const string UntrustedKey = "extensions.untrusted-key";

    /// <summary>The Ed25519 signature did not verify over the canonical manifest.</summary>
    [Text("en", "The extension package signature is invalid.")]
    [Text("et", "Laienduspaketi allkiri on vigane.")]
    public const string InvalidSignature = "extensions.invalid-signature";

    /// <summary>The extension manifest JSON is malformed or missing required fields.</summary>
    [Text("en", "The extension manifest is invalid.")]
    [Text("et", "Laienduse manifest on vigane.")]
    public const string InvalidManifest = "extensions.invalid-manifest";

    /// <summary>The WebAssembly binary does not match the digest or size declared in the manifest.</summary>
    [Text("en", "The WebAssembly binary does not match the digest declared in the manifest.")]
    [Text("et", "WebAssembly binaarfail ei vasta manifestis toodud räsile.")]
    public const string DigestMismatch = "extensions.digest-mismatch";

    /// <summary>The WebAssembly binary is not valid WebAssembly bytecode.</summary>
    [Text("en", "The WebAssembly binary is malformed.")]
    [Text("et", "WebAssembly binaarfail on vigane.")]
    public const string InvalidWasm = "extensions.invalid-wasm";

    /// <summary>The WebAssembly binary imports WASI, which is disallowed without a deterministic WASI layer.</summary>
    [Text("en", "WebAssembly plugins that import WASI are not allowed.")]
    [Text("et", "WASI liidest importivad WebAssembly pluginad ei ole lubatud.")]
    public const string WasiNotAllowed = "extensions.wasi-not-allowed";

    /// <summary>The WebAssembly binary imports a host function outside the allowed Extism/New Day interface.</summary>
    [Text("en", "The plugin imports an unsupported host function ({import}).")]
    [Text("et", "Plugin impordib toetamata hostifunktsiooni ({import}).")]
    public const string UnknownImport = "extensions.unknown-import";

    /// <summary>A hook in the manifest names a function the WebAssembly binary does not export.</summary>
    [Text("en", "The plugin does not export the declared hook function {function}.")]
    [Text("et", "Plugin ei ekspordi deklareeritud funktsiooni {function}.")]
    public const string MissingExport = "extensions.missing-export";

    /// <summary>An extension with the same id is already installed in this tenant.</summary>
    [Text("en", "Extension {extensionId} is already installed.")]
    [Text("et", "Laiendus {extensionId} on juba paigaldatud.")]
    public const string AlreadyInstalled = "extensions.already-installed";

    /// <summary>The requested extension is not installed in this tenant.</summary>
    [Text("en", "Extension {extensionId} is not installed.")]
    [Text("et", "Laiendus {extensionId} ei ole paigaldatud.")]
    public const string NotInstalled = "extensions.not-installed";

    /// <summary>A hook targets a command, event or slot that does not exist in this server's catalog.</summary>
    [Text("en", "Extension hook target {target} does not exist.")]
    [Text("et", "Laienduse sihtmärki {target} ei ole olemas.")]
    public const string UnknownTarget = "extensions.unknown-target";

    /// <summary>An exclusive provider slot is already filled by another module or extension.</summary>
    [Text("en", "Exclusive slot {slot} is already filled.")]
    [Text("et", "Eksklusiivne pesa {slot} on juba täidetud.")]
    public const string SlotConflict = "extensions.slot-conflict";

    /// <summary>A defaulter claims a command field already claimed by another extension.</summary>
    [Text("en", "Default field {field} on {command} is already claimed by another extension.")]
    [Text("et", "Vaikeväärtuse väli {field} käsul {command} on juba teise laienduse poolt hõivatud.")]
    public const string DefaulterFieldConflict = "extensions.defaulter-field-conflict";

    /// <summary>
    /// A defaulter is declared on a command no extension may change: one about approvals, the policy, who may do what, schedules,
    /// extensions or which rule decides (<see cref="ReservedCommands"/>, spec WPH39).
    /// </summary>
    [Text("en", "An extension may not fill in values on {command}.")]
    [Text("et", "Laiendus ei tohi käsu {command} väärtusi täita.")]
    [NextStep("en", "Ask the publisher for a corrected version of the extension.")]
    [NextStep("et", "Küsi laienduse väljaandjalt parandatud versiooni.")]
    public const string DefaulterNotAllowed = "extensions.defaulter-not-allowed";

    /// <summary>A decision rule provider name is invalid, reserved, or already taken on that slot.</summary>
    [Text("en", "Rule provider {provider} conflicts on slot {slot}.")]
    [Text("et", "Reeglipakkuja {provider} on pesas {slot} konfliktis.")]
    public const string RuleProviderConflict = "extensions.rule-provider-conflict";

    /// <summary>The manifest requests permission to read a protected or unknown category.</summary>
    [Text("en", "Extension permission for category {category} is not allowed.")]
    [Text("et", "Laiendusel ei ole lubatud lugeda kategooriat {category}.")]
    public const string ForbiddenCategory = "extensions.forbidden-category";

    /// <summary>Extension records cannot be restored with record.restore-version.</summary>
    [Text("en", "Installed extensions are changed with extensions.install and extensions.uninstall, not record.restore-version.")]
    [Text("et", "Paigaldatud laiendusi muudetakse käskudega extensions.install ja extensions.uninstall, mitte record.restore-version.")]
    [NextStep("en", "Install or uninstall the extension directly.")]
    [NextStep("et", "Paigalda või eemalda laiendus otse.")]
    public const string RestoreNotSupported = "extensions.restore-not-supported";
}
