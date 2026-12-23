using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Text.Json;
using Extism.Sdk;
using NewDay.Kernel;

namespace NewDay.Plugins;

/// <summary>Canonical names of the host functions exposed under <c>extism:host/user</c> to WebAssembly plugins.</summary>
public static class WasmHostFunctions
{
    /// <summary>Returns tenant, company, actor and correlation id (never provenance).</summary>
    public const string GetContext = "get_context";

    /// <summary>Reads a stream or record via <see cref="IReadContext.Get{TState}"/> and records a <see cref="VersionRead"/>.</summary>
    public const string ReadStream = "read_stream";

    /// <summary>Reads a stream or record with its version via <see cref="IReadContext.GetWithVersion{TState}"/> (#640).</summary>
    public const string ReadStreamWithVersion = "read_stream_with_version";

    /// <summary>Reads an earlier version of a versioned record via <see cref="IReadContext.GetVersion{TState}"/>.</summary>
    public const string ReadRecordVersion = "read_record_version";

    /// <summary>Records a diagnostic progress counter (used by fuel-determinism tests).</summary>
    public const string ReportProgress = "report_progress";

    /// <summary>Returns the command-supplied UTC timestamp in nanoseconds for the deterministic WASI layer (#179).</summary>
    public const string WasiClockTimeNs = "wasi_clock_time_ns";

    /// <summary>Returns the deterministic 64-bit PRNG seed derived from CommandId for the deterministic WASI layer (#179).</summary>
    public const string WasiRandomSeed = "wasi_random_seed";
}

/// <summary>Everything one WebAssembly plugin call produced. Failures are values, never thrown across FFI.</summary>
/// <param name="Output">UTF-8 output string from the plugin export on success; null on failure.</param>
/// <param name="Error">Typed error on failure; null on success.</param>
/// <param name="Progress">Diagnostic progress values reported via <c>report_progress</c>.</param>
/// <param name="Elapsed">Wall-clock duration of the call.</param>
public sealed record WasmCallResult(string? Output, TypedError? Error, IReadOnlyList<long> Progress, TimeSpan Elapsed)
{
    /// <summary>True when the call succeeded.</summary>
    public bool Succeeded => Error is null;
}

/// <summary>
/// Executes a compiled WebAssembly plugin through Extism (Wasmtime underneath) with strict sandbox limits:
/// fresh instance per call, WASI off (unless explicitly enabled for deterministic WASI in #179), fuel limit,
/// memory page cap, wall-clock timeout and cancellation.
/// Every host read function delegates to the caller's <see cref="IReadContext"/> so reads enter the command's
/// read set identically to trusted C# modules (design rule 6).
/// </summary>
public sealed class WasmPluginHost : IDisposable
{
    private static readonly ConcurrentDictionary<Type, Func<IReadContext, StreamId, object?>> GetInvokers = new();
    private static readonly ConcurrentDictionary<Type, Func<IReadContext, StreamId, (object? State, long Version)>> GetWithVersionInvokers = new();
    private static readonly ConcurrentDictionary<Type, Func<IReadContext, StreamId, long, object?>> GetVersionInvokers = new();

    private static readonly MethodInfo GetMethod = typeof(IReadContext).GetMethod(nameof(IReadContext.Get))!;
    private static readonly MethodInfo GetWithVersionMethod = typeof(IReadContext).GetMethod(nameof(IReadContext.GetWithVersion))!;
    private static readonly MethodInfo GetVersionMethod = typeof(IReadContext).GetMethod(nameof(IReadContext.GetVersion))!;

    private readonly HashSet<string> _allowedReadCategories;
    private readonly HostFunction[] _functions;
    private readonly CompiledPlugin _compiled;
    private readonly ReaderWriterLockSlim _gate = new();
    private bool _disposed;

    /// <summary>The extension identifier this host runs.</summary>
    public string PluginId { get; }

    /// <summary>The effective per-call limits enforced by this host.</summary>
    public PluginLimits Limits { get; }

    /// <summary>Whether WASI is enabled (false in Release 1).</summary>
    public bool WithWasi { get; }

    /// <summary>Creates a compiled host for <paramref name="wasmBytes"/>.</summary>
    /// <param name="pluginId">Extension identifier used in error messages and args.</param>
    /// <param name="wasmBytes">Verified WebAssembly binary bytes.</param>
    /// <param name="allowedReadCategories">Categories the plugin is permitted to read via host functions.</param>
    /// <param name="limits">Per-call limits; defaults to <see cref="PluginLimits.Default"/>.</param>
    /// <param name="withWasi">False by default (Release 1).</param>
    public WasmPluginHost(
        string pluginId,
        byte[] wasmBytes,
        IEnumerable<string>? allowedReadCategories = null,
        PluginLimits? limits = null,
        bool withWasi = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(pluginId);
        ArgumentNullException.ThrowIfNull(wasmBytes);
        PluginId = pluginId;
        Limits = limits ?? PluginLimits.Default;
        WithWasi = withWasi;
        _allowedReadCategories = new HashSet<string>(allowedReadCategories ?? [], StringComparer.Ordinal);
        _functions =
        [
            HostFunction.FromMethod<long>(WasmHostFunctions.GetContext, this, HostGetContext),
            HostFunction.FromMethod<long, long>(WasmHostFunctions.ReadStream, this, HostReadStream),
            HostFunction.FromMethod<long, long>(WasmHostFunctions.ReadStreamWithVersion, this, HostReadStreamWithVersion),
            HostFunction.FromMethod<long, long>(WasmHostFunctions.ReadRecordVersion, this, HostReadRecordVersion),
            HostFunction.FromMethod<long>(WasmHostFunctions.ReportProgress, this, HostReportProgress),
            HostFunction.FromMethod<long>(WasmHostFunctions.WasiClockTimeNs, this, HostWasiClockTimeNs),
            HostFunction.FromMethod<long>(WasmHostFunctions.WasiRandomSeed, this, HostWasiRandomSeed),
        ];

        try
        {
            var manifest = new Manifest(new ByteArrayWasmSource(wasmBytes, "main"))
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
        catch
        {
            foreach (var fn in _functions)
            {
                fn.Dispose();
            }

            _gate.Dispose();
            throw;
        }
    }

    /// <summary>
    /// Calls exported function <paramref name="function"/> on a fresh WebAssembly instance.
    /// Faults of the platform (<see cref="PlatformFaults"/>) thrown from <paramref name="reads"/> are rethrown in managed code after the native call finishes; all other
    /// plugin or host errors return as a typed <see cref="WasmCallResult"/>.
    /// </summary>
    /// <param name="function">Exact Wasm export name.</param>
    /// <param name="inputJson">UTF-8 JSON input payload.</param>
    /// <param name="reads">Read context for host read functions (null only when no reads are expected).</param>
    /// <param name="catalog">Catalog type lookup for resolving category state types.</param>
    /// <param name="cancellationToken">Optional cancellation token.</param>
    /// <param name="determinism">Optional command-supplied clock and PRNG seed for deterministic WASI plugins (#179).</param>
    public WasmCallResult Call(
        string function,
        string inputJson,
        IReadContext? reads,
        ICatalogTypeLookup? catalog,
        CancellationToken? cancellationToken = null,
        WasmCallDeterminism? determinism = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(function);
        ArgumentNullException.ThrowIfNull(inputJson);

        var context = new CallContext(reads, catalog, determinism ?? WasmCallDeterminism.Default);
        var sw = Stopwatch.StartNew();
        string? output = null;
        TypedError? error = null;

        _gate.EnterReadLock();
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            Plugin? plugin = null;
            try
            {
                plugin = _compiled.Instantiate();
                var bytes = plugin.CallWithHostContext(function, Encoding.UTF8.GetBytes(inputJson), context, cancellationToken);
                output = Encoding.UTF8.GetString(bytes);
            }
            catch (OperationCanceledException ex)
            {
                error = Error(PluginErrorCodes.Cancelled, function, ex.Message, "plugin-not-cancelled");
            }
            catch (ExtismException ex)
            {
                var code = cancellationToken?.IsCancellationRequested == true
                    ? PluginErrorCodes.Cancelled
                    : Classify(ex.Message);
                error = Error(code, function, ex.Message, RuleFor(code));
            }
#pragma warning disable CA1031 // Sandbox boundary: no non-pass-through exception may escape a plugin call.
            catch (Exception ex)
#pragma warning restore CA1031
            {
                error = Error(PluginErrorCodes.Failed, function, $"{ex.GetType().Name}: {ex.Message}", "plugin-succeeded");
            }
            finally
            {
                plugin?.Dispose();
            }
        }
        finally
        {
            _gate.ExitReadLock();
        }

        // Faults of the platform captured inside host functions are rethrown safely after leaving native FFI.
        if (context.PassThroughException is { } passThrough)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(passThrough).Throw();
        }

        if (context.HostError is { } hostError)
        {
            error = hostError;
            output = null;
        }

        return new WasmCallResult(output, error, context.Progress, sw.Elapsed);
    }

    /// <summary>Maps Extism runtime error text to a stable <see cref="PluginErrorCodes"/> value.</summary>
    /// <param name="message">Runtime exception text.</param>
    public static string Classify(string message)
    {
        var upper = (message ?? string.Empty).ToUpperInvariant();
        if (upper.Contains("UNABLE TO CREATE", StringComparison.Ordinal) || upper.Contains("UNKNOWN IMPORT", StringComparison.Ordinal))
        {
            return PluginErrorCodes.LoadFailed;
        }

        if (upper.Contains("FUEL", StringComparison.Ordinal))
        {
            return PluginErrorCodes.FuelExhausted;
        }

        if (upper.Contains("TIMEOUT", StringComparison.Ordinal) || upper.Contains("TIMED OUT", StringComparison.Ordinal))
        {
            return PluginErrorCodes.Timeout;
        }

        if (upper.StartsWith("OOM", StringComparison.Ordinal)
            || upper.Contains("MEMORY LIMIT", StringComparison.Ordinal)
            || upper.Contains("FAILED TO GROW", StringComparison.Ordinal))
        {
            return PluginErrorCodes.MemoryLimit;
        }

        if (upper.Contains("CANCEL", StringComparison.Ordinal))
        {
            return PluginErrorCodes.Cancelled;
        }

        if (upper.Contains("WASM TRAP", StringComparison.Ordinal)
            || upper.Contains("WASM BACKTRACE", StringComparison.Ordinal)
            || upper.Contains("UNREACHABLE", StringComparison.Ordinal))
        {
            return PluginErrorCodes.Trap;
        }

        return PluginErrorCodes.Failed;
    }

    /// <inheritdoc />
    public void Dispose()
    {
        _gate.EnterWriteLock();
        try
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _compiled.Dispose();
            foreach (var fn in _functions)
            {
                fn.Dispose();
            }
        }
        finally
        {
            _gate.ExitWriteLock();
        }
    }

    private static string RuleFor(string code) => code switch
    {
        PluginErrorCodes.FuelExhausted => "plugin-within-fuel",
        PluginErrorCodes.Timeout => "plugin-within-timeout",
        PluginErrorCodes.MemoryLimit => "plugin-within-memory",
        PluginErrorCodes.Cancelled => "plugin-not-cancelled",
        PluginErrorCodes.Trap => "plugin-no-trap",
        PluginErrorCodes.LoadFailed => "plugin-loads",
        _ => "plugin-succeeded",
    };

    private TypedError Error(string code, string function, string detail, string rule, params (string Key, string Value)[] extraArgs)
    {
        var args = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["plugin"] = PluginId,
            ["function"] = function,
        };
        foreach (var (key, value) in extraArgs)
        {
            args[key] = value;
        }

        return new TypedError(code, $"Plugin '{PluginId}' ({function}): {detail}", rule: rule, args: args);
    }

    // ---- Host functions (NEVER throw across the native FFI boundary) ------------------------------------------------

    private static long HostGetContext(CurrentPlugin plugin)
    {
        try
        {
            var call = plugin.GetCallHostContext<CallContext>();
            if (call?.Reads is null)
            {
                return plugin.WriteString("{}");
            }

            // Design rule 7: NEVER expose Provenance (untrusted input stays out of decisions).
            var ctx = call.Reads.Context;
            var dto = new HostContextDto(
                ctx.Tenant.Value,
                ctx.Company.Value,
                new HostActorDto(ctx.Actor.Id, ctx.Actor.Kind.ToString().ToLowerInvariant()),
                ctx.CorrelationId?.ToString("D"));
            return plugin.WriteString(PluginJson.Serialize(dto));
        }
#pragma warning disable CA1031
        catch (Exception ex)
#pragma warning restore CA1031
        {
            return RecordFailure(plugin, ex, WasmHostFunctions.GetContext);
        }
    }

    private static long HostReadStream(CurrentPlugin plugin, long requestOffset)
    {
        try
        {
            var host = plugin.GetUserData<WasmPluginHost>()!;
            var call = plugin.GetCallHostContext<CallContext>()!;
            var request = JsonSerializer.Deserialize<ReadStreamRequest>(plugin.ReadString(requestOffset), PluginJson.Options)
                ?? throw new InvalidOperationException("read_stream request was null.");

            if (!host.TryResolveCategory(request.Category, request.ExpectedType, call, WasmHostFunctions.ReadStream, out var stateType))
            {
                return plugin.WriteString("{\"found\":false,\"state\":null}");
            }

            var stream = StreamId.For(request.Category, request.Key);
            var state = UpcastIfPartner(InvokeGet(call.Reads!, stateType!, stream), call.Catalog);
            var response = new ReadStreamResponse(state is not null, state is null ? null : PluginJson.SerializeToElement(state));
            return plugin.WriteString(PluginJson.Serialize(response));
        }
#pragma warning disable CA1031
        catch (Exception ex)
#pragma warning restore CA1031
        {
            return RecordFailure(plugin, ex, WasmHostFunctions.ReadStream);
        }
    }

    private static long HostReadStreamWithVersion(CurrentPlugin plugin, long requestOffset)
    {
        try
        {
            var host = plugin.GetUserData<WasmPluginHost>()!;
            var call = plugin.GetCallHostContext<CallContext>()!;
            var request = JsonSerializer.Deserialize<ReadStreamRequest>(plugin.ReadString(requestOffset), PluginJson.Options)
                ?? throw new InvalidOperationException("read_stream_with_version request was null.");

            if (!host.TryResolveCategory(request.Category, request.ExpectedType, call, WasmHostFunctions.ReadStreamWithVersion, out var stateType))
            {
                return plugin.WriteString("{\"found\":false,\"version\":0,\"state\":null}");
            }

            var stream = StreamId.For(request.Category, request.Key);
            var (rawState, version) = InvokeGetWithVersion(call.Reads!, stateType!, stream);
            var state = UpcastIfPartner(rawState, call.Catalog);
            var response = new ReadStreamWithVersionResponse(
                state is not null,
                version,
                state is null ? null : PluginJson.SerializeToElement(state));
            return plugin.WriteString(PluginJson.Serialize(response));
        }
#pragma warning disable CA1031
        catch (Exception ex)
#pragma warning restore CA1031
        {
            return RecordFailure(plugin, ex, WasmHostFunctions.ReadStreamWithVersion);
        }
    }

    private static long HostReadRecordVersion(CurrentPlugin plugin, long requestOffset)
    {
        try
        {
            var host = plugin.GetUserData<WasmPluginHost>()!;
            var call = plugin.GetCallHostContext<CallContext>()!;
            var request = JsonSerializer.Deserialize<ReadRecordVersionRequest>(plugin.ReadString(requestOffset), PluginJson.Options)
                ?? throw new InvalidOperationException("read_record_version request was null.");

            if (!host.TryResolveCategory(request.Category, request.ExpectedType, call, WasmHostFunctions.ReadRecordVersion, out var stateType))
            {
                return plugin.WriteString("{\"found\":false,\"state\":null}");
            }

            var stream = StreamId.For(request.Category, request.Key);
            var state = UpcastIfPartner(InvokeGetVersion(call.Reads!, stateType!, stream, request.Version), call.Catalog);
            var response = new ReadStreamResponse(state is not null, state is null ? null : PluginJson.SerializeToElement(state));
            return plugin.WriteString(PluginJson.Serialize(response));
        }
#pragma warning disable CA1031
        catch (Exception ex)
#pragma warning restore CA1031
        {
            return RecordFailure(plugin, ex, WasmHostFunctions.ReadRecordVersion);
        }
    }

    private static void HostReportProgress(CurrentPlugin plugin, long value)
    {
        try
        {
            if (plugin.GetCallHostContext<CallContext>() is { } call)
            {
                call.Progress.Add(value);
            }
        }
#pragma warning disable CA1031
        catch (Exception)
#pragma warning restore CA1031
        {
            // Never let a managed exception cross the native boundary.
        }
    }

    private bool TryResolveCategory(string? category, string? expectedType, CallContext call, string hostFn, out Type? stateType)
    {
        stateType = null;
        if (call.PassThroughException is not null)
        {
            // The call ends with the fault it met (WPH46): asking the store again would only keep a failing database busy.
            return false;
        }

        if (string.IsNullOrWhiteSpace(category))
        {
            call.HostError ??= Error(PluginErrorCodes.HostFunctionFailed, hostFn, "Stream category must be non-empty.", "host-read-valid");
            return false;
        }

        if (ExtensionPackageVerifier.IsForbiddenCategory(category) || !_allowedReadCategories.Contains(category))
        {
            call.HostError ??= Error(
                PluginErrorCodes.ReadNotPermitted,
                hostFn,
                $"Category '{category}' is not in the plugin's declared readCategories.",
                "read-category-permitted",
                ("category", category));
            return false;
        }

        if (call.Reads is null || call.Catalog is null)
        {
            call.HostError ??= Error(PluginErrorCodes.HostFunctionFailed, hostFn, "No read context or catalog is attached to this plugin call.", "host-read-valid");
            return false;
        }

        stateType = call.Catalog.StateType(category);
        if (stateType is null)
        {
            call.HostError ??= Error(PluginErrorCodes.HostFunctionFailed, hostFn, $"No projection or record is registered for category '{category}'.", "host-read-valid");
            return false;
        }

        if (!string.IsNullOrWhiteSpace(expectedType)
            && !string.Equals(expectedType, stateType.Name, StringComparison.Ordinal)
            && !string.Equals(expectedType, ContractNameAttribute.Of(stateType), StringComparison.Ordinal))
        {
            call.HostError ??= Error(
                PluginErrorCodes.HostFunctionFailed,
                hostFn,
                $"Category '{category}' holds state type '{stateType.Name}', not '{expectedType}'.",
                "host-read-valid");
            return false;
        }

        return true;
    }

    private static object? UpcastIfPartner(object? state, ICatalogTypeLookup? catalog) =>
        state is PartnerRecordState prs && catalog?.PartnerRecordOf(prs.Category) is { } def
            ? def.Upcast(prs)
            : state;

    private static long RecordFailure(CurrentPlugin plugin, Exception ex, string hostFn)
    {
        if (plugin.GetCallHostContext<CallContext>() is { } call)
        {
            // Not the plugin's doing: the footprint abort (period-close decision 17, #318), a failing database, a lost key (#1026).
            if (PlatformFaults.Is(ex))
            {
                call.PassThroughException ??= ex;
            }
            else if (plugin.GetUserData<WasmPluginHost>() is { } host)
            {
                call.HostError ??= host.Error(PluginErrorCodes.HostFunctionFailed, hostFn, ex.Message, "host-read-valid");
            }
        }

        try
        {
            return plugin.WriteString("{\"found\":false,\"version\":0,\"state\":null}");
        }
#pragma warning disable CA1031
        catch (Exception)
#pragma warning restore CA1031
        {
            return 0;
        }
    }

    private static object? InvokeGet(IReadContext reads, Type stateType, StreamId stream) =>
        GetInvokers.GetOrAdd(stateType, static t =>
        {
            var method = GetMethod.MakeGenericMethod(t);
            return (r, s) => InvokeUnwrapped(() => method.Invoke(r, [s]));
        })(reads, stream);

    private static (object? State, long Version) InvokeGetWithVersion(IReadContext reads, Type stateType, StreamId stream) =>
        GetWithVersionInvokers.GetOrAdd(stateType, static t =>
        {
            var helper = typeof(WasmPluginHost).GetMethod(nameof(GetWithVersionCore), BindingFlags.NonPublic | BindingFlags.Static)!.MakeGenericMethod(t);
            return helper.CreateDelegate<Func<IReadContext, StreamId, (object?, long)>>();
        })(reads, stream);

    private static (object? State, long Version) GetWithVersionCore<TState>(IReadContext reads, StreamId stream)
        where TState : class
    {
        var (state, version) = reads.GetWithVersion<TState>(stream);
        return (state, version);
    }

    private static object? InvokeGetVersion(IReadContext reads, Type stateType, StreamId stream, long version) =>
        GetVersionInvokers.GetOrAdd(stateType, static t =>
        {
            var method = GetVersionMethod.MakeGenericMethod(t);
            return (r, s, v) => InvokeUnwrapped(() => method.Invoke(r, [s, v]));
        })(reads, stream, version);

    private static object? InvokeUnwrapped(Func<object?> call)
    {
        try
        {
            return call();
        }
        catch (TargetInvocationException ex) when (ex.InnerException is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
            throw;
        }
    }

    private static long HostWasiClockTimeNs(CurrentPlugin plugin)
    {
        try
        {
            var call = plugin.GetCallHostContext<CallContext>();
            return call?.Determinism.ClockTimeNs ?? WasmCallDeterminism.DefaultClockTimeNs;
        }
#pragma warning disable CA1031
        catch
        {
            return WasmCallDeterminism.DefaultClockTimeNs;
        }
#pragma warning restore CA1031
    }

    private static long HostWasiRandomSeed(CurrentPlugin plugin)
    {
        try
        {
            var call = plugin.GetCallHostContext<CallContext>();
            return call?.Determinism.RandomSeed ?? WasmCallDeterminism.Default.RandomSeed;
        }
#pragma warning disable CA1031
        catch
        {
            return WasmCallDeterminism.Default.RandomSeed;
        }
#pragma warning restore CA1031
    }

    private sealed class CallContext(IReadContext? reads, ICatalogTypeLookup? catalog, WasmCallDeterminism determinism)
    {
        public IReadContext? Reads { get; } = reads;

        public ICatalogTypeLookup? Catalog { get; } = catalog;

        public WasmCallDeterminism Determinism { get; } = determinism;

        public List<long> Progress { get; } = [];

        public TypedError? HostError { get; set; }

        public Exception? PassThroughException { get; set; }
    }

    private sealed record HostContextDto(Guid TenantId, Guid CompanyId, HostActorDto Actor, string? CorrelationId);

    private sealed record HostActorDto(string Id, string Kind);

    private sealed record ReadStreamRequest(string Category, string Key, string? ExpectedType = null);

    private sealed record ReadRecordVersionRequest(string Category, string Key, long Version, string? ExpectedType = null);

    private sealed record ReadStreamResponse(bool Found, JsonElement? State);

    private sealed record ReadStreamWithVersionResponse(bool Found, long Version, JsonElement? State);
}
