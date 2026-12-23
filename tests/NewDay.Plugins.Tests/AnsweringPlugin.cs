using System.Globalization;
using System.Text;

namespace NewDay.Plugins.Tests;

/// <summary>
/// An extension whose functions give one fixed answer each, whatever they are asked, so a test says in one line what a plugin returns.
/// It is signed, verified and mounted like any other; only its WebAssembly is written here instead of compiled from Rust.
/// </summary>
internal static class AnsweringPlugin
{
    /// <summary>The extension's id.</summary>
    public const string Id = "acme.answers";

    /// <summary>The category of the stream its own events go to.</summary>
    public const string Log = Id + ".log";

    private const byte I32 = 0x7F;

    private const byte I64 = 0x7E;

    /// <summary>The extension, mounted.</summary>
    /// <param name="hooks">Its hooks, each with what its function answers.</param>
    public static WasmPluginModule Module(params (ExtensionHookDeclaration Hook, string Answer)[] hooks) => Module([], hooks);

    /// <summary>The extension, mounted, with events of its own.</summary>
    /// <param name="events">The events it declares, each by its name, or <c>name@version</c> when it is not at version 1.</param>
    /// <param name="hooks">Its hooks, each with what its function answers.</param>
    public static WasmPluginModule Module(string[] events, params (ExtensionHookDeclaration Hook, string Answer)[] hooks)
    {
        var (bundle, trust) = Package(events, hooks);
        return new WasmPluginModule(bundle, trust);
    }

    /// <summary>The extension as its publisher signs it, and the keys a server that trusts them has.</summary>
    /// <param name="events">The events it declares.</param>
    /// <param name="hooks">Its hooks, each with what its function answers.</param>
    public static (ExtensionPackageBundle Bundle, ExtensionTrustStore Trust) Package(string[] events, params (ExtensionHookDeclaration Hook, string Answer)[] hooks)
    {
        var (key, trust) = PluginTestFixtures.CreateTrust();
        var wasm = Wasm(hooks);
        var bundle = PluginTestFixtures.CreateSignedBundle(Id, wasm, key, [.. hooks.Select(h => h.Hook)]);
        Assert.True(ExtensionPackageManifest.TryParse(bundle.ManifestJson, out var manifest, out var error), error);
        var labels = new Dictionary<string, string>(StringComparer.Ordinal) { ["en"] = "Event" };
        return (ExtensionSigner.CreateSignedBundle(manifest! with { Events = [.. events.Select(Declared)] }, wasm, key), trust);

        PartnerEventManifest Declared(string e) => e.Split('@') is [var name, var version]
            ? new(name, labels, []) { SchemaVersion = int.Parse(version, CultureInfo.InvariantCulture) }
            : new(e, labels, []);
    }

    /// <summary>A module that exports every hook's function: it copies its answer into the call's output and returns 0.</summary>
    private static byte[] Wasm((ExtensionHookDeclaration Hook, string Answer)[] hooks) =>
    [
        0x00, 0x61, 0x73, 0x6D, 0x01, 0x00, 0x00, 0x00,

        // Types: alloc, store_u8, output_set, a plugin's function. Then the three imports, and one function, export and body per hook.
        .. Section(1, [4, 0x60, 1, I64, 1, I64, 0x60, 2, I64, I32, 0, 0x60, 2, I64, I64, 0, 0x60, 0, 1, I32]),
        .. Section(2, [3, .. Import("alloc", 0), .. Import("store_u8", 1), .. Import("output_set", 2)]),
        .. Section(3, [.. Number(hooks.Length), .. hooks.Select(_ => (byte)3)]),
        .. Section(7, [.. Number(hooks.Length), .. hooks.SelectMany((h, i) => (byte[])[.. Name(h.Hook.Function), 0, .. Number(3 + i)])]),
        .. Section(10, [.. Number(hooks.Length), .. hooks.SelectMany(h => Body(Encoding.UTF8.GetBytes(h.Answer)))]),
    ];

    private static byte[] Body(byte[] answer)
    {
        byte[] code =
        [
            // One local, the answer's place: local = alloc(length).
            1, 1, I64, 0x42, .. Number(answer.Length), 0x10, 0, 0x21, 0,

            // store_u8(local + i, byte)
            .. answer.SelectMany((b, i) => (byte[])[0x20, 0, 0x42, .. Number(i), 0x7C, 0x41, .. Number(b), 0x10, 1]),

            // output_set(local, length); return 0
            0x20, 0, 0x42, .. Number(answer.Length), 0x10, 2, 0x41, 0, 0x0B,
        ];
        return [.. Number(code.Length), .. code];
    }

    private static byte[] Section(byte id, byte[] content) => [id, .. Number(content.Length), .. content];

    private static byte[] Import(string name, byte type) => [.. Name("extism:host/env"), .. Name(name), 0, type];

    private static byte[] Name(string name) => [.. Number(Encoding.UTF8.GetByteCount(name)), .. Encoding.UTF8.GetBytes(name)];

    /// <summary>A number that is not negative, in WebAssembly's encoding (LEB128) for both signed and unsigned numbers.</summary>
    private static byte[] Number(int value) => value > 0x3F ? [(byte)((value & 0x7F) | 0x80), .. Number(value >> 7)] : [(byte)value];
}
