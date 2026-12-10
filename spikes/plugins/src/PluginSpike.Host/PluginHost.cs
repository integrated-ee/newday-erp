using System.Diagnostics;
using System.Text.Json;
using Extism.Sdk;

namespace PluginSpike.Host;

/// <summary>
/// Per-call sandbox limits. Fuel is a count of WebAssembly instructions, so it stops a runaway
/// plugin at the same point every time; the timeout is a wall-clock backstop; memory is capped
/// in 64 KiB WebAssembly pages.
/// </summary>
public sealed record PluginLimits(long? Fuel, TimeSpan? Timeout, int? MaxMemoryPages)
{
    /// <summary>50 M instructions, 2 s, 256 pages (16 MiB).</summary>
    public static readonly PluginLimits Default = new(50_000_000, TimeSpan.FromSeconds(2), 256);

    public static readonly PluginLimits None = new(null, null, null);
}

public enum InstanceMode
{
    /// <summary>A new instance from the compiled module for every call: no state survives a call.</summary>
    FreshPerCall,

    /// <summary>One instance reused across calls (faster; state in plugin memory can survive).</summary>
    Reuse,
}

/// <summary>Stable error codes, in the shape every kernel error has (code, field, rule, suggestion).</summary>
public static class PluginErrorCodes
{
    public const string FuelExhausted = "PLUGIN_FUEL_EXHAUSTED";
    public const string Timeout = "PLUGIN_TIMEOUT";
    public const string Cancelled = "PLUGIN_CANCELLED";
    public const string MemoryLimit = "PLUGIN_MEMORY_LIMIT";
    public const string Trap = "PLUGIN_TRAP";
    public const string Failed = "PLUGIN_FAILED";
    public const string InvalidOutput = "PLUGIN_INVALID_OUTPUT";
    public const string HostFunctionFailed = "PLUGIN_HOST_FUNCTION_FAILED";
    public const string LoadFailed = "PLUGIN_LOAD_FAILED";
}

public sealed record PluginError(string Code, string Plugin, string Function, string Message);

/// <summary>Everything one plugin call produced. Never thrown: a failed call is a value.</summary>
public sealed record PluginCall(
    string? Output,
    PluginError? Error,
    IReadOnlyList<RecordedRead> Reads,
    IReadOnlyList<long> Progress,
    TimeSpan Elapsed)
{
    public bool Ok => Error is null;
}

public sealed record ValidationError(string Code, string Field, string Rule, string? Suggestion);

public sealed record ValidationResult(bool Valid, IReadOnlyList<ValidationError> Errors);

public sealed record PluginResult<T>(T? Value, PluginCall Call)
{
    public bool Ok => Call.Error is null && Value is not null;
    public PluginError? Error => Call.Error;
}

/// <summary>State for one call, reachable from host functions through Extism's per-call host context.</summary>
public sealed class CallContext
{
    public ReadSet ReadSet { get; } = new();
    public List<long> Progress { get; } = [];
    public Exception? HostFailure { get; set; }
}

/// <summary>
/// Hosts one WebAssembly plugin through the Extism .NET SDK. WASI is off; the plugin can only
/// reach the host through <c>read_party</c> (recorded into the call's read set) and
/// <c>report_progress</c> (used by the chaos plugin to show where it was stopped).
/// No exception escapes <see cref="Call"/>: every failure comes back as a typed <see cref="PluginError"/>.
/// </summary>
public sealed class PluginHost : IDisposable
{
    private readonly IPartyDirectory _parties;
    private readonly HostFunction[] _functions;
    private readonly CompiledPlugin _compiled;
    private readonly InstanceMode _mode;
    private readonly Lock _gate = new();
    private Plugin? _reused;
    private bool _disposed;

    public string Name { get; }
    public PluginLimits Limits { get; }

    /// <summary>Off by default. Plugins built with extism-js import WASI and cannot load without it.</summary>
    public bool WithWasi { get; }

    public PluginHost(string name, byte[] wasm, IPartyDirectory parties, PluginLimits? limits = null, InstanceMode mode = InstanceMode.FreshPerCall, bool withWasi = false)
    {
        Name = name;
        WithWasi = withWasi;
        Limits = limits ?? PluginLimits.Default;
        _parties = parties;
        _mode = mode;
        _functions =
        [
            HostFunction.FromMethod<long, long>("read_party", this, ReadParty),
            HostFunction.FromMethod<long>("report_progress", this, ReportProgress),
        ];

        var manifest = new Manifest(new ByteArrayWasmSource(wasm, "main"))
        {
            Timeout = Limits.Timeout,
            MemoryOptions = Limits.MaxMemoryPages is { } pages ? new MemoryOptions { MaxPages = pages } : null,
        };
        _compiled = new CompiledPlugin(manifest, _functions, new PluginIntializationOptions
        {
            WithWasi = withWasi,
            FuelLimit = Limits.Fuel,
        });
    }

    public static PluginHost FromFile(string fileName, IPartyDirectory parties, PluginLimits? limits = null, InstanceMode mode = InstanceMode.FreshPerCall, bool withWasi = false) =>
        new(Path.GetFileNameWithoutExtension(fileName), File.ReadAllBytes(WasmPath(fileName)), parties, limits, mode, withWasi);

    /// <summary>The committed plugin artifacts are copied to <c>wasm/</c> next to the binaries.</summary>
    public static string WasmPath(string fileName) => Path.Combine(AppContext.BaseDirectory, "wasm", fileName);

    public PluginCall Call(string function, string input, CancellationToken? cancellationToken = null)
    {
        var context = new CallContext();
        var sw = Stopwatch.StartNew();
        string? output = null;
        PluginError? error = null;

        lock (_gate)
        {
            Plugin? plugin = null;
            try
            {
                ObjectDisposedException.ThrowIf(_disposed, this);
                plugin = _mode == InstanceMode.Reuse ? (_reused ??= _compiled.Instantiate()) : _compiled.Instantiate();
                var bytes = plugin.CallWithHostContext(function, System.Text.Encoding.UTF8.GetBytes(input), context, cancellationToken);
                output = System.Text.Encoding.UTF8.GetString(bytes);
            }
            catch (OperationCanceledException ex)
            {
                error = new PluginError(PluginErrorCodes.Cancelled, Name, function, ex.Message);
                DropReused();
            }
            catch (ExtismException ex)
            {
                // The runtime reports a cancel through the same interrupt as a timeout; the token tells them apart.
                var code = cancellationToken?.IsCancellationRequested == true ? PluginErrorCodes.Cancelled : Classify(ex.Message);
                error = new PluginError(code, Name, function, ex.Message);

                // After a failed call the instance's memory may be inconsistent: never reuse it.
                DropReused();
            }
#pragma warning disable CA1031 // The contract is that no exception escapes Call.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                error = new PluginError(PluginErrorCodes.Failed, Name, function, $"{ex.GetType().Name}: {ex.Message}");
                DropReused();
            }
            finally
            {
                if (_mode == InstanceMode.FreshPerCall)
                {
                    plugin?.Dispose();
                }
            }
        }

        // A host function failure fails the call whatever the plugin did with the sentinel it got.
        if (context.HostFailure is { } hostFailure)
        {
            error = new PluginError(PluginErrorCodes.HostFunctionFailed, Name, function, hostFailure.Message);
            output = null;
        }

        return new PluginCall(output, error, context.ReadSet.Reads, context.Progress, sw.Elapsed);
    }

    /// <summary>Calls the plugin's <c>validate</c> export and parses the typed result.</summary>
    public PluginResult<ValidationResult> Validate(string commandJson, CancellationToken? cancellationToken = null) =>
        CallJson<ValidationResult>("validate", commandJson, IsConsistent, cancellationToken);

    /// <summary>Valid exactly when there are no errors, and every error has a code and a field.</summary>
    public static bool IsConsistent(ValidationResult r) =>
        r.Errors is not null
        && r.Valid == (r.Errors.Count == 0)
        && r.Errors.All(e => e is not null && !string.IsNullOrEmpty(e.Code) && !string.IsNullOrEmpty(e.Field) && e.Rule is not null);

    /// <summary>Calls an export and parses its JSON output; output that does not parse is a typed error.</summary>
    public PluginResult<T> CallJson<T>(string function, string input, Func<T, bool>? isComplete = null, CancellationToken? cancellationToken = null)
        where T : class
    {
        var call = Call(function, input, cancellationToken);
        if (!call.Ok)
        {
            return new PluginResult<T>(null, call);
        }

        try
        {
            var result = JsonSerializer.Deserialize<T>(call.Output!, Json.Options);
            if (result is null || (isComplete is not null && !isComplete(result)))
            {
                throw new JsonException($"output is not a complete {typeof(T).Name}");
            }

            return new PluginResult<T>(result, call);
        }
        catch (JsonException ex)
        {
            var bad = call with { Error = new PluginError(PluginErrorCodes.InvalidOutput, Name, function, ex.Message) };
            return new PluginResult<T>(null, bad);
        }
    }

    /// <summary>
    /// Maps the runtime's error text to a stable code. The Extism .NET SDK only surfaces a message,
    /// so this matching is the weakest point of the integration (see the results write-up).
    /// </summary>
    public static string Classify(string message)
    {
        var m = message.ToUpperInvariant();
        if (m.Contains("UNABLE TO CREATE", StringComparison.Ordinal) || m.Contains("UNKNOWN IMPORT", StringComparison.Ordinal))
        {
            return PluginErrorCodes.LoadFailed;
        }

        if (m.Contains("FUEL", StringComparison.Ordinal))
        {
            return PluginErrorCodes.FuelExhausted;
        }

        if (m.Contains("TIMEOUT", StringComparison.Ordinal) || m.Contains("TIMED OUT", StringComparison.Ordinal))
        {
            return PluginErrorCodes.Timeout;
        }

        if (m.StartsWith("OOM", StringComparison.Ordinal) || m.Contains("MEMORY LIMIT", StringComparison.Ordinal)
            || m.Contains("FAILED TO GROW", StringComparison.Ordinal))
        {
            return PluginErrorCodes.MemoryLimit;
        }

        if (m.Contains("CANCEL", StringComparison.Ordinal))
        {
            return PluginErrorCodes.Cancelled;
        }

        if (m.Contains("UNREACHABLE", StringComparison.Ordinal) || m.Contains("WASM TRAP", StringComparison.Ordinal)
            || m.Contains("WASM BACKTRACE", StringComparison.Ordinal) || m.Contains("OUT OF BOUNDS", StringComparison.Ordinal))
        {
            return PluginErrorCodes.Trap;
        }

        return PluginErrorCodes.Failed;
    }

    private void DropReused()
    {
        _reused?.Dispose();
        _reused = null;
    }

    // Host functions run on a native callback. An exception escaping here would cross the native
    // boundary and take the process down, so each one catches everything and records it instead.
    // A read without a call context is refused (sentinel 0): no data is served that the read set
    // does not record.
    private static long ReadParty(CurrentPlugin plugin, long offset)
    {
        CallContext? context = null;
        try
        {
            context = plugin.GetCallHostContext<CallContext>();
            if (context is null)
            {
                return 0;
            }

            var self = plugin.GetUserData<PluginHost>()!;
            var id = plugin.ReadString(offset);
            var party = self._parties.Find(id);
            context.ReadSet.Add(new RecordedRead("party", id, party?.Version));
            var json = party is null
                ? """{"found":false}"""
                : JsonSerializer.Serialize(new
                {
                    found = true,
                    id = party.Id,
                    name = party.Name,
                    blocked = party.Blocked,
                    currency = party.Currency,
                    creditLimit = party.CreditLimit,
                    balance = party.Balance,
                }, Json.Options);
            return plugin.WriteString(json);
        }
#pragma warning disable CA1031 // Catch everything: nothing may cross the native boundary.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            if (context is not null)
            {
                context.HostFailure = ex;
            }

            // A sentinel the plugin cannot mistake for data; the host fails the call afterwards anyway.
            return 0;
        }
    }

    private static void ReportProgress(CurrentPlugin plugin, long offset)
    {
        CallContext? context = null;
        try
        {
            context = plugin.GetCallHostContext<CallContext>();
            context?.Progress.Add(long.Parse(plugin.ReadString(offset), System.Globalization.CultureInfo.InvariantCulture));
        }
#pragma warning disable CA1031 // Catch everything: nothing may cross the native boundary.
        catch (Exception ex)
#pragma warning restore CA1031
        {
            if (context is not null)
            {
                context.HostFailure = ex;
            }
        }
    }

    /// <summary>Waits for a running call to finish, so native memory is never freed under it.</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _reused?.Dispose();
            _reused = null;
            _compiled.Dispose();
            foreach (var f in _functions)
            {
                f.Dispose();
            }
        }
    }
}
