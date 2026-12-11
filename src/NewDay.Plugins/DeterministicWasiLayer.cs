using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using NewDay.Kernel;

namespace NewDay.Plugins;

/// <summary>
/// Command-supplied deterministic inputs for WebAssembly calls running under the deterministic WASI layer
/// (#179, spec <c>docs/specs/deterministic-wasi.md</c>): a fixed command timestamp in UTC nanoseconds (never wall-clock
/// time) and a 64-bit PRNG seed derived from <see cref="Command.CommandId"/> (never host OS randomness).
/// </summary>
/// <param name="ClockTimeNs">UTC timestamp in nanoseconds since Unix epoch (1970-01-01T00:00:00Z).</param>
/// <param name="RandomSeed">Deterministic 64-bit seed for the Wasm SplitMix64 PRNG.</param>
public sealed record WasmCallDeterminism(long ClockTimeNs, long RandomSeed)
{
    /// <summary>Fixed deterministic fallback epoch: <c>2000-01-01T00:00:00Z</c> in nanoseconds.</summary>
    public const long DefaultClockTimeNs = 946_684_800_000_000_000L;

    /// <summary>Safe nanosecond timestamp window avoiding signed 64-bit overflow (1970-01-01 .. 2260-12-31 UTC).</summary>
    private static readonly DateTimeOffset MinSafeUtc = new(1970, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset MaxSafeUtc = new(2260, 12, 31, 23, 59, 59, TimeSpan.Zero);

    /// <summary>Default deterministic values when no command or explicit timestamp is provided.</summary>
    public static WasmCallDeterminism Default { get; } = new(DefaultClockTimeNs, 0x243F_6A88_85A3_08D3L);

    /// <summary>Creates deterministic call inputs from an explicit command timestamp and command id.</summary>
    /// <param name="timestamp">Command-supplied timestamp (converted to UTC; out-of-range dates fall back safely to <see cref="DefaultClockTimeNs"/>).</param>
    /// <param name="commandId">Command idempotency key used to seed deterministic random generation.</param>
    /// <param name="tenant">Optional tenant id included in the seed derivation.</param>
    /// <param name="company">Optional company id included in the seed derivation.</param>
    public static WasmCallDeterminism FromTimestamp(DateTimeOffset timestamp, Guid commandId, TenantId? tenant = null, CompanyId? company = null) =>
        new(SafeUnixTimeNanoseconds(timestamp), DeriveSeed(commandId, tenant, company));

    /// <summary>Creates deterministic call inputs from a command context, command and optional command date.</summary>
    /// <param name="context">The command execution context.</param>
    /// <param name="command">The command being processed.</param>
    /// <param name="commandDate">Optional business/command date (converted to UTC midnight); falls back to <see cref="DefaultClockTimeNs"/>.</param>
    public static WasmCallDeterminism FromCommand(CommandContext? context, Command? command, DateOnly? commandDate = null)
    {
        var clockNs = commandDate is { } d
            ? SafeUnixTimeNanoseconds(d)
            : ExtractDateNs(command) ?? DefaultClockTimeNs;
        var seed = DeriveSeed(command?.CommandId ?? Guid.Empty, context?.Tenant, context?.Company);
        return new WasmCallDeterminism(clockNs, seed);
    }

    /// <summary>
    /// Creates deterministic call inputs for non-command hooks (<c>Provider</c>, <c>RuleProvider</c>, <c>SyncReactor</c>):
    /// derives clock from any date property on <paramref name="payload"/> (never host wall clock) and seed from
    /// tenant, company, correlation id, hook target and payload fingerprint.
    /// </summary>
    /// <param name="context">The active execution context.</param>
    /// <param name="target">Hook target name (slot or event contract name).</param>
    /// <param name="payload">Provider request or triggering event.</param>
    public static WasmCallDeterminism FromHookContext(CommandContext? context, string target, object? payload = null)
    {
        var clockNs = ExtractDateNs(payload) ?? DefaultClockTimeNs;
        var material = $"newday.wasi.hook\n{context?.Tenant.Value ?? Guid.Empty:D}\n{context?.Company.Value ?? Guid.Empty:D}\n{context?.CorrelationId ?? Guid.Empty:D}\n{target}";
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(material));
        return new WasmCallDeterminism(clockNs, BinaryPrimitives.ReadInt64LittleEndian(hash));
    }

    /// <summary>Derives a deterministic 64-bit seed from tenant, company and command id via SHA-256.</summary>
    /// <param name="commandId">Command idempotency key.</param>
    /// <param name="tenant">Optional tenant id.</param>
    /// <param name="company">Optional company id.</param>
    public static long DeriveSeed(Guid commandId, TenantId? tenant = null, CompanyId? company = null)
    {
        var material = $"newday.wasi.rng\n{tenant?.Value ?? Guid.Empty:D}\n{company?.Value ?? Guid.Empty:D}\n{commandId:D}";
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(material));
        return BinaryPrimitives.ReadInt64LittleEndian(hash);
    }

    private static long SafeUnixTimeNanoseconds(DateTimeOffset timestamp)
    {
        var utc = timestamp.ToUniversalTime();
        if (utc < MinSafeUtc || utc > MaxSafeUtc)
        {
            return DefaultClockTimeNs;
        }

        return checked(utc.ToUnixTimeMilliseconds() * 1_000_000L);
    }

    private static long SafeUnixTimeNanoseconds(DateOnly date)
    {
        if (date.Year < 1970 || date.Year > 2260)
        {
            return DefaultClockTimeNs;
        }

        var utc = new DateTimeOffset(date.ToDateTime(TimeOnly.MinValue, DateTimeKind.Utc));
        return checked(utc.ToUnixTimeMilliseconds() * 1_000_000L);
    }

    private static long? ExtractDateNs(object? obj)
    {
        if (obj is null)
        {
            return null;
        }

        // Check standard DateOnly properties without reading any host wall clock.
        if (obj is PartnerCommand pc && pc.Payload.ValueKind == System.Text.Json.JsonValueKind.Object)
        {
            return ExtractJsonDateNs(pc.Payload);
        }

        if (obj is PartnerEvent pe && pe.Payload.ValueKind == System.Text.Json.JsonValueKind.Object)
        {
            return ExtractJsonDateNs(pe.Payload);
        }

        var type = obj.GetType();
        foreach (var propName in new[] { "PostingDate", "InvoiceDate", "Date" })
        {
            var prop = type.GetProperty(propName, BindingFlags.Public | BindingFlags.Instance);
            if (prop?.PropertyType == typeof(DateOnly) && prop.GetValue(obj) is DateOnly d)
            {
                return SafeUnixTimeNanoseconds(d);
            }
        }

        return null;
    }

    private static long? ExtractJsonDateNs(System.Text.Json.JsonElement payload)
    {
        foreach (var name in new[] { "postingDate", "invoiceDate", "date" })
        {
            if (payload.TryGetProperty(name, out var prop)
                && prop.ValueKind == System.Text.Json.JsonValueKind.String
                && DateOnly.TryParseExact(prop.GetString(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
            {
                return SafeUnixTimeNanoseconds(d);
            }
        }

        return null;
    }
}

/// <summary>
/// Merges the deterministic WASI preview1 shim into a partner WebAssembly binary at install time (#179) so the
/// resulting binary has zero <c>wasi_snapshot_preview1</c> imports and runs with <c>WithWasi = false</c>.
/// </summary>
public interface IDeterministicWasiMerger
{
    /// <summary>Merges the deterministic WASI shim into <paramref name="pluginWasmBytes"/> and returns the merged bytes.</summary>
    /// <param name="pluginWasmBytes">Verified raw partner Wasm module importing only allowed WASI preview1 functions.</param>
    byte[] Merge(byte[] pluginWasmBytes);
}

/// <summary>
/// Deterministic WASI layer metadata, import allow-list and embedded shim module bytes (#179, spec
/// <c>docs/specs/deterministic-wasi.md</c>).
/// </summary>
public static class DeterministicWasiLayer
{
    private const string EmbeddedShimResource = "deterministic_wasi.wasm";

    /// <summary>
    /// Exact allow-list of <c>wasi_snapshot_preview1</c> functions implemented deterministically by the embedded shim.
    /// Any WASI import outside this set (e.g. <c>path_open</c>, <c>sock_accept</c>, <c>wasi_unstable</c>) is refused.
    /// </summary>
    public static IReadOnlySet<string> SupportedWasiFunctions { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        "clock_time_get",
        "clock_res_get",
        "random_get",
        "environ_sizes_get",
        "environ_get",
        "args_sizes_get",
        "args_get",
        "fd_fdstat_get",
        "fd_write",
        "fd_read",
        "fd_close",
        "fd_seek",
        "fd_prestat_get",
        "fd_prestat_dir_name",
        "sched_yield",
        "proc_exit",
    };

    private static readonly Lazy<byte[]> CachedShimBytes = new(LoadEmbeddedShim);

    /// <summary>Returns a copy of the embedded <c>deterministic_wasi.wasm</c> shim bytes.</summary>
    public static byte[] ShimWasmBytes() => [.. CachedShimBytes.Value];

    /// <summary>True when <paramref name="import"/> is a WASI preview1 function implemented by the deterministic shim.</summary>
    /// <param name="import">Parsed WebAssembly import entry.</param>
    public static bool IsSupportedWasiImport(WasmImport import) =>
        string.Equals(import.Module, "wasi_snapshot_preview1", StringComparison.Ordinal)
        && SupportedWasiFunctions.Contains(import.Name);

    /// <summary>Validates that every WASI import in <paramref name="info"/> is in <see cref="SupportedWasiFunctions"/>.</summary>
    /// <param name="info">Parsed Wasm module info.</param>
    public static IReadOnlyList<TypedError> ValidateWasiImports(WasmModuleInfo info)
    {
        ArgumentNullException.ThrowIfNull(info);
        var errors = new List<TypedError>();
        foreach (var import in info.Imports)
        {
            if (string.Equals(import.Module, "wasi_unstable", StringComparison.Ordinal))
            {
                errors.Add(new TypedError(
                    PluginErrorCodes.WasiNotAllowed,
                    $"Legacy WASI module 'wasi_unstable.{import.Name}' is not supported by the deterministic WASI layer.",
                    "wasm",
                    "wasi-deterministic-allowlist"));
            }
            else if (string.Equals(import.Module, "wasi_snapshot_preview1", StringComparison.Ordinal)
                && !SupportedWasiFunctions.Contains(import.Name))
            {
                errors.Add(new TypedError(
                    PluginErrorCodes.WasiNotAllowed,
                    $"WASI function 'wasi_snapshot_preview1.{import.Name}' is not allowed by the deterministic WASI layer.",
                    "wasm",
                    "wasi-deterministic-allowlist"));
            }
        }

        return errors;
    }

    private static byte[] LoadEmbeddedShim()
    {
        var assembly = typeof(DeterministicWasiLayer).Assembly;
        using var stream = assembly.GetManifestResourceStream(EmbeddedShimResource)
            ?? throw new InvalidOperationException($"Embedded deterministic WASI shim '{EmbeddedShimResource}' was not found.");
        using var ms = new MemoryStream();
        stream.CopyTo(ms);
        return ms.ToArray();
    }
}

/// <summary>
/// Runs Binaryen <c>wasm-merge</c> to merge the embedded deterministic WASI shim into a partner plugin binary at
/// install time (#179), enforcing size limits and verifying afterwards that zero WASI imports remain.
/// </summary>
public sealed class BinaryenWasiMerger : IDeterministicWasiMerger
{
    private readonly string _executable;
    private readonly TimeSpan _timeout;

    /// <summary>Creates a Binaryen merger.</summary>
    /// <param name="wasmMergeExecutable">Path or command name of Binaryen <c>wasm-merge</c> (defaults to <c>"wasm-merge"</c>).</param>
    /// <param name="timeout">Process execution timeout (defaults to 30 seconds; must be positive).</param>
    public BinaryenWasiMerger(string? wasmMergeExecutable = null, TimeSpan? timeout = null)
    {
        _executable = string.IsNullOrWhiteSpace(wasmMergeExecutable) ? "wasm-merge" : wasmMergeExecutable;
        _timeout = timeout ?? TimeSpan.FromSeconds(30);
        if (_timeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(timeout), "Merge timeout must be positive.");
        }
    }

    /// <inheritdoc />
    public byte[] Merge(byte[] pluginWasmBytes)
    {
        ArgumentNullException.ThrowIfNull(pluginWasmBytes);
        var tempDir = Path.Combine(Path.GetTempPath(), "newday-wasi-merge-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            var inputPath = Path.Combine(tempDir, "plugin.wasm");
            var shimPath = Path.Combine(tempDir, "deterministic_wasi.wasm");
            var outputPath = Path.Combine(tempDir, "merged.wasm");

            File.WriteAllBytes(inputPath, pluginWasmBytes);
            File.WriteAllBytes(shimPath, DeterministicWasiLayer.ShimWasmBytes());

            var psi = new ProcessStartInfo(_executable)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            psi.ArgumentList.Add(inputPath);
            psi.ArgumentList.Add("main");
            psi.ArgumentList.Add(shimPath);
            psi.ArgumentList.Add("wasi_snapshot_preview1");
            psi.ArgumentList.Add("-o");
            psi.ArgumentList.Add(outputPath);

            using var proc = Process.Start(psi)
                ?? throw new InvalidOperationException($"Failed to start '{_executable}'.");
            var stderrTask = proc.StandardError.ReadToEndAsync();
            var stdoutTask = proc.StandardOutput.ReadToEndAsync();
            if (!proc.WaitForExit(_timeout))
            {
                try
                {
                    proc.Kill(entireProcessTree: true);
                }
#pragma warning disable CA1031
                catch
                {
                }
#pragma warning restore CA1031
                ObserveTask(stderrTask);
                ObserveTask(stdoutTask);
                throw new TimeoutException($"'{_executable}' timed out after {_timeout.TotalSeconds:F0}s.");
            }

            var stderr = stderrTask.GetAwaiter().GetResult();
            _ = stdoutTask.GetAwaiter().GetResult();
            if (proc.ExitCode != 0 || !File.Exists(outputPath))
            {
                throw new InvalidOperationException($"'{_executable}' failed with exit code {proc.ExitCode}: {stderr.Trim()}");
            }

            var fileInfo = new FileInfo(outputPath);
            if (fileInfo.Length > ExtensionPackageVerifier.MaxWasmBytes)
            {
                throw new InvalidOperationException($"Merged WebAssembly binary ({fileInfo.Length} bytes) exceeds maximum allowed size ({ExtensionPackageVerifier.MaxWasmBytes} bytes).");
            }

            var merged = File.ReadAllBytes(outputPath);
            if (!WasmBinaryInspector.TryInspect(merged, out var inspected, out var inspectErr) || inspected is null)
            {
                throw new InvalidOperationException($"Merged WebAssembly binary is invalid: {inspectErr}");
            }

            if (inspected.ImportsWasi)
            {
                throw new InvalidOperationException("Merged WebAssembly binary still contains WASI imports after deterministic shim merge.");
            }

            return merged;
        }
        finally
        {
            try
            {
                Directory.Delete(tempDir, recursive: true);
            }
#pragma warning disable CA1031
            catch
            {
            }
#pragma warning restore CA1031
        }
    }

    private static void ObserveTask(Task task)
    {
        try
        {
            task.Wait(TimeSpan.FromSeconds(1));
        }
#pragma warning disable CA1031
        catch
        {
        }
#pragma warning restore CA1031
    }
}
