using PluginSpike.Host;

namespace PluginSpike.Tests;

/// <summary>The committed plugin artifacts. The JS plugin needs WASI (see WasiTests).</summary>
internal static class Hosts
{
    public const string Rust = "validator_rust.wasm";
    public const string Js = "validator_js.wasm";
    public const string Chaos = "chaos_rust.wasm";

    public static bool NeedsWasi(string file) => file == Js;

    public static PluginHost Create(string file, IPartyDirectory? parties = null, PluginLimits? limits = null, InstanceMode mode = InstanceMode.FreshPerCall) =>
        PluginHost.FromFile(file, parties ?? SampleData.Parties(), limits, mode, withWasi: NeedsWasi(file));

    public static TheoryData<string> Validators => new() { Rust, Js };
}
