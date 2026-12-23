namespace NewDay.Plugins;

/// <summary>
/// Per-call sandbox resource limits for a WebAssembly plugin (spec <c>docs/specs/wasm-plugin-host.md</c> decision 4).
/// Fuel counts WebAssembly instructions deterministically; timeout is a wall-clock backstop for the time the plugin itself
/// runs, without the time the store takes for its reads (#1046); memory is capped in 64 KiB WebAssembly pages.
/// </summary>
/// <param name="Fuel">Maximum WebAssembly instructions per call, or null for unbounded fuel (tests only).</param>
/// <param name="Timeout">Wall-clock backstop per call for the plugin's own running time, or null for no wall-clock timeout.</param>
/// <param name="MaxMemoryPages">Maximum WebAssembly linear memory in 64 KiB pages, or null for runtime default.</param>
public sealed record PluginLimits(long? Fuel, TimeSpan? Timeout, int? MaxMemoryPages)
{
    /// <summary>Default sandbox limits: 50,000,000 instructions, 2 seconds, 256 pages (16 MiB).</summary>
    public static PluginLimits Default { get; } = new(50_000_000, TimeSpan.FromSeconds(2), 256);

    /// <summary>Hard ceiling a manifest cannot exceed: 200,000,000 instructions, 10 seconds, 512 pages (32 MiB).</summary>
    public static PluginLimits Ceiling { get; } = new(200_000_000, TimeSpan.FromSeconds(10), 512);

    /// <summary>
    /// The most the store may take for all reads of one call together: 30 seconds, as long as one statement of the database
    /// may take. It is no limit of the plugin, so no manifest changes it, and a call over it ends as a fault of the platform (#1046).
    /// </summary>
    public static TimeSpan StoreTime { get; } = TimeSpan.FromSeconds(30);

    /// <summary>No limits (for targeted timeout or cancellation tests).</summary>
    public static PluginLimits None { get; } = new(null, null, null);

    /// <summary>
    /// Clamps requested manifest limits to <paramref name="ceiling"/> (or <see cref="Ceiling"/> when null), filling
    /// omitted values from <see cref="Default"/>.
    /// </summary>
    /// <param name="requested">Requested limits, or null to use <see cref="Default"/>.</param>
    /// <param name="ceiling">Maximum allowed limits.</param>
    public static PluginLimits Clamp(PluginLimits? requested, PluginLimits? ceiling = null)
    {
        var cap = ceiling ?? Ceiling;
        if (requested is null)
        {
            return new PluginLimits(
                MinNullable(Default.Fuel, cap.Fuel),
                MinNullable(Default.Timeout, cap.Timeout),
                MinNullable(Default.MaxMemoryPages, cap.MaxMemoryPages));
        }

        var fuel = requested.Fuel is { } f and > 0 ? MinNullable(f, cap.Fuel) : MinNullable(Default.Fuel, cap.Fuel);
        var timeout = requested.Timeout is { } t && t > TimeSpan.Zero ? MinNullable(t, cap.Timeout) : MinNullable(Default.Timeout, cap.Timeout);
        var pages = requested.MaxMemoryPages is { } p and > 0 ? MinNullable(p, cap.MaxMemoryPages) : MinNullable(Default.MaxMemoryPages, cap.MaxMemoryPages);
        return new PluginLimits(fuel, timeout, pages);
    }

    private static long? MinNullable(long? a, long? b) => (a, b) switch
    {
        (null, var y) => y,
        (var x, null) => x,
        ({ } x, { } y) => Math.Min(x, y),
    };

    private static int? MinNullable(int? a, int? b) => (a, b) switch
    {
        (null, var y) => y,
        (var x, null) => x,
        ({ } x, { } y) => Math.Min(x, y),
    };

    private static TimeSpan? MinNullable(TimeSpan? a, TimeSpan? b) => (a, b) switch
    {
        (null, var y) => y,
        (var x, null) => x,
        ({ } x, { } y) => x < y ? x : y,
    };
}
