using System.Text;
using NewDay.Kernel;

namespace NewDay.Plugins.Tests;

/// <summary>Shared fixture helpers for loading compiled Wasm test binaries and creating signed bundles.</summary>
public static class PluginTestFixtures
{
    public static byte[] TestHooksWasm { get; } = File.ReadAllBytes(WasmPath("test_hooks.wasm"));

    public static byte[] InvoiceGuardWasm { get; } = File.ReadAllBytes(WasmPath("invoice_guard.wasm"));

    public static byte[] QualityInspectionWasm { get; } = File.ReadAllBytes(WasmPath("quality_inspection.wasm"));

    public static byte[] JsValidatorShimmedWasm { get; } = File.ReadAllBytes(WasmPath("js_validator_shimmed.wasm"));

    public static byte[] WasiProbeShimmedWasm { get; } = File.ReadAllBytes(WasmPath("wasi_probe_shimmed.wasm"));

    public static string WasmPath(string fileName) => Path.Combine(AppContext.BaseDirectory, "wasm", fileName);

    public static (ExtensionKeyPair KeyPair, ExtensionTrustStore TrustStore) CreateTrust(string keyId = "test-partner-key")
    {
        var pair = ExtensionKeyPair.Generate(keyId);
        var store = new ExtensionTrustStore().Add(pair);
        return (pair, store);
    }

    public static ExtensionPackageBundle CreateSignedBundle(
        string id,
        byte[] wasm,
        ExtensionKeyPair keyPair,
        IReadOnlyList<ExtensionHookDeclaration> hooks,
        IReadOnlyList<string>? readCategories = null,
        PluginLimits? limits = null,
        bool requiresWasi = false)
    {
        var manifest = new ExtensionPackageManifest(
            ExtensionPackageManifest.CurrentSchemaVersion,
            id,
            "1.0.0",
            ExtensionPackageManifest.CurrentAbiVersion,
            new Dictionary<string, string>(StringComparer.Ordinal) { ["en"] = id, ["et"] = id },
            new Dictionary<string, string>(StringComparer.Ordinal) { ["en"] = "Test extension.", ["et"] = "Testlaiendus." },
            new ExtensionPublisher(keyPair.KeyId, "Test Partner"),
            ExtensionSigner.DescribeLayer(wasm, requiresWasi),
            new ExtensionPermissions(readCategories ?? []),
            hooks)
        {
            Limits = limits,
        };
        return ExtensionSigner.CreateSignedBundle(manifest, wasm, keyPair);
    }

    /// <summary>
    /// Constructs a minimal syntactically valid WebAssembly binary importing a single function
    /// <c>(import "<paramref name="module"/>" "<paramref name="name"/>" (func (type 0)))</c>.
    /// Used to verify WasmBinaryInspector rejects WASI and disallowed imports without needing a compiler.
    /// </summary>
    public static byte[] BuildSyntheticImportWasm(string module, string name)
    {
        var bytes = new List<byte>
        {
            0x00, 0x61, 0x73, 0x6D, // \0asm
            0x01, 0x00, 0x00, 0x00, // version 1
            // Type section (id=1): 1 func type () -> ()
            0x01, 0x04, 0x01, 0x60, 0x00, 0x00,
        };

        var modBytes = Encoding.UTF8.GetBytes(module);
        var nameBytes = Encoding.UTF8.GetBytes(name);
        var importSection = new List<byte>
        {
            0x01, // 1 import
        };
        WriteVarUInt32(importSection, (uint)modBytes.Length);
        importSection.AddRange(modBytes);
        WriteVarUInt32(importSection, (uint)nameBytes.Length);
        importSection.AddRange(nameBytes);
        importSection.Add(0x00); // kind = func
        importSection.Add(0x00); // typeidx = 0

        bytes.Add(0x02); // Import section id
        WriteVarUInt32(bytes, (uint)importSection.Count);
        bytes.AddRange(importSection);
        return [.. bytes];
    }

    /// <summary>Builds a minimal synthetic Wasm module with one import and one exported function.</summary>
    public static byte[] BuildSyntheticImportExportWasm(string module, string importName, string exportName)
    {
        var bytes = BuildSyntheticImportWasm(module, importName).ToList();
        // Function section (id=3): 1 func of type 0 (index 1, after imported func index 0)
        bytes.AddRange([0x03, 0x02, 0x01, 0x00]);
        // Export section (id=7): export func index 1 under exportName
        var expBytes = Encoding.UTF8.GetBytes(exportName);
        var exportSection = new List<byte> { 0x01 };
        WriteVarUInt32(exportSection, (uint)expBytes.Length);
        exportSection.AddRange(expBytes);
        exportSection.Add(0x00); // kind = func
        exportSection.Add(0x01); // funcidx = 1
        bytes.Add(0x07);
        WriteVarUInt32(bytes, (uint)exportSection.Count);
        bytes.AddRange(exportSection);
        // Code section (id=10): 1 empty function body (size=2, locals=0, end=0x0b)
        bytes.AddRange([0x0A, 0x04, 0x01, 0x02, 0x00, 0x0B]);
        return [.. bytes];
    }

    private static void WriteVarUInt32(List<byte> target, uint value)
    {
        do
        {
            var b = (byte)(value & 0x7F);
            value >>= 7;
            if (value != 0)
            {
                b |= 0x80;
            }

            target.Add(b);
        }
        while (value != 0);
    }
}
