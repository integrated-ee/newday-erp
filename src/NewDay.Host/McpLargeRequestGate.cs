using System.Globalization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.AspNetCore.Server.Kestrel.Core.Features;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Contracts;
using NewDay.Kernel;

namespace NewDay.Host;

/// <summary>
/// The host's gate for large <c>/mcp</c> requests (spec docs/specs/mcp-parity.md decision 5, approved by Villem on
/// 5 Dec 2026, with the orchestrator's ruling on the #633 gate for bodies of unknown length). The MCP SDK parses a whole
/// JSON-RPC body into memory before any tool runs, and an upload tool's file is in that body as base64, so large bodies
/// are limited here, on <c>/mcp</c> only:
/// <list type="bullet">
/// <item><c>/mcp</c>'s request size limit is <see cref="RequestLimitBytes"/>; Kestrel refuses a larger body (413). A
/// request whose declared <c>Content-Length</c> is over it takes no slot: the transport refuses it when the SDK reads it.</item>
/// <item>A large request takes one of <see cref="TotalSlots"/> slots, at most <see cref="SlotsPerCaller"/> per caller (the
/// principal id), inside the endpoint (after authentication and authorization). With no slot free it is answered 503
/// <c>upload.busy</c> with <c>Retry-After: 10</c> and the REST error body. A request is large when its
/// <c>Content-Length</c> is over <see cref="LargeRequestBytes"/> (it takes the slot before the SDK reads the body), or
/// when a body of unknown length grows past <see cref="LargeRequestBytes"/> while it is read (it takes the slot then). A
/// small request never takes a slot, so it is never answered <c>upload.busy</c>.</item>
/// <item>A large request whose caller does not resolve is refused 401 with no slot (a declared one before its body is read).</item>
/// <item>While it holds a slot the request's minimum body data rate is <see cref="MinBodyBytesPerSecond"/> after
/// <see cref="MinBodyRateGrace"/>, so a slow client cannot hold a slot by trickling its body. Where the server cannot set
/// it per request (Kestrel's HTTP/2 and HTTP/3, other servers) the gate ends the request itself when the rest of its body
/// is not read by <see cref="MinBodyRateGrace"/> plus that rest (or <see cref="RequestLimitBytes"/>) at that rate.</item>
/// </list>
/// The slots are the gate's own, never the upload routes' (<c>MultipartUpload</c>): a tool call under the gate takes a
/// route slot only after the body is parsed, always in that order, so the two cannot deadlock. Each mapped MCP endpoint
/// has its own slots (one host, one set).
/// </summary>
public static class McpLargeRequestGate
{
    /// <summary>The request size limit of <c>/mcp</c> only (16 MiB).</summary>
    public const long RequestLimitBytes = 16 * 1024 * 1024;

    /// <summary>A request declared over this, or whose body of unknown length grows past it, takes a slot (1 MiB).</summary>
    public const long LargeRequestBytes = 1024 * 1024;

    /// <summary>Large requests at once, in all.</summary>
    public const int TotalSlots = 2;

    /// <summary>Large requests at once per caller (principal).</summary>
    public const int SlotsPerCaller = 1;

    /// <summary>The minimum body data rate of a request that holds a slot (64 KiB/s).</summary>
    public const double MinBodyBytesPerSecond = 64 * 1024;

    /// <summary>The time a request holding a slot has before its minimum body data rate applies.</summary>
    public static readonly TimeSpan MinBodyRateGrace = TimeSpan.FromSeconds(5);

    /// <summary>The Retry-After of the busy answer, in seconds (as the upload routes').</summary>
    public const int RetryAfterSeconds = 10;

    /// <summary>The code of the busy answer: the upload routes' <c>upload.busy</c> (Documents' <c>DocumentErrors.UploadBusy</c>).</summary>
    private const string UploadBusy = "upload.busy";

    /// <summary>
    /// Puts the gate on the MCP endpoint (<c>ContractEndpoints.MapNewDayContracts</c>): its request size limit and, inside
    /// the endpoint (so after authentication and authorization), the slots around the SDK's handler.
    /// </summary>
    /// <param name="mcp">The MCP endpoint's conventions.</param>
    public static void Configure(IEndpointConventionBuilder mcp)
    {
        ArgumentNullException.ThrowIfNull(mcp);
        mcp.Add(endpoint =>
        {
            endpoint.Metadata.Add(new McpRequestSizeLimit());
            if (endpoint.RequestDelegate is { } handler)
            {
                // The host's one set of slots (a singleton of the application's services).
                var slots = endpoint.ApplicationServices.GetRequiredService<Slots>();
                endpoint.RequestDelegate = http => InvokeAsync(http, handler, slots);
            }
        });
    }

    /// <summary>Registers the gate's slots; <c>NewDayHost.CreateBuilder</c> calls it.</summary>
    /// <param name="services">The host's services.</param>
    internal static void AddServices(IServiceCollection services) => services.AddSingleton<Slots>();

    /// <summary>
    /// Runs <paramref name="handler"/>: a small request as it is, a declared large one once it holds a slot, one of unknown
    /// length with its body counted, taking a slot when it grows past <see cref="LargeRequestBytes"/>.
    /// </summary>
    private static async Task InvokeAsync(HttpContext http, RequestDelegate handler, Slots slots)
    {
        var length = http.Request.ContentLength;
        if (!HttpMethods.IsPost(http.Request.Method)
            || http.Features.Get<IHttpRequestBodyDetectionFeature>() is { CanHaveBody: false }
            || length <= LargeRequestBytes
            || length > RequestLimitBytes)
        {
            await handler(http).ConfigureAwait(false);
            return;
        }

        using var admission = new Admission(http, slots);
        try
        {
            if (length is not null)
            {
                // Declared large: the slot first, before the SDK reads a byte.
                if (!await admission.TryEnterAsync(http.RequestAborted).ConfigureAwait(false))
                {
                    await admission.AnswerRefusalAsync().ConfigureAwait(false);
                    return;
                }

                admission.LimitRate(length.Value);
            }

            http.Request.Body = new GateStream(http.Request.Body, admission, length);
            await handler(http).ConfigureAwait(false);
            if (admission.IsRefused)
            {
                // The SDK caught the refusal thrown from the body: the gate's answer still applies.
                await admission.AnswerRefusalAsync().ConfigureAwait(false);
            }
        }
        catch (GateRefusedException) when (admission.IsRefused)
        {
            await admission.AnswerRefusalAsync().ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Sets the minimum body data rate where the server supports one per request (Kestrel over HTTP/1.1); false where it
    /// does not (no feature, or a protocol without a per-request rate: Kestrel's HTTP/2 and HTTP/3).
    /// </summary>
    private static bool TrySetMinimumBodyRate(HttpContext http)
    {
        if (http.Features.Get<IHttpMinRequestBodyDataRateFeature>() is not { } rate)
        {
            return false;
        }

        try
        {
            rate.MinDataRate = new MinDataRate(MinBodyBytesPerSecond, MinBodyRateGrace);
            return true;
        }
        catch (NotSupportedException)
        {
            return false;
        }
    }

    /// <summary>The request size limit of the MCP endpoint.</summary>
    private sealed class McpRequestSizeLimit : IRequestSizeLimitMetadata
    {
        public long? MaxRequestBodySize => RequestLimitBytes;
    }

    /// <summary>Thrown from a body read when the request grew large and no slot was free for it (or its caller did not resolve).</summary>
    private sealed class GateRefusedException() : IOException("The MCP gate refused the request.");

    /// <summary>
    /// One large request's admission: the slot it holds (released exactly once, on dispose), its refusal, and its minimum
    /// body rate where the server cannot set one (a deadline: the pending read is cancelled and the request aborted unless
    /// the body is read to its end by <see cref="MinBodyRateGrace"/> plus the rest of it at <see cref="MinBodyBytesPerSecond"/>).
    /// </summary>
    private sealed class Admission(HttpContext http, Slots slots) : IDisposable
    {
        private string? _principal;
        private int _released;
        private int _bodyRead;
        private (int Status, TypedError Error)? _refusal;
        private CancellationTokenSource? _deadline;
        private CancellationTokenRegistration _abort;

        public bool Entered => _principal is not null;

        public bool IsRefused => _refusal is not null;

        public CancellationToken Expired => _deadline?.Token ?? CancellationToken.None;

        /// <summary>Takes a slot for the request's caller; false (with the refusal kept) when it does not resolve or none is free.</summary>
        public async Task<bool> TryEnterAsync(CancellationToken cancellationToken)
        {
            // Per caller: the principal the request authenticated as (an agent and the person it acts for are two callers).
            // A caller that does not resolve would be refused by the handler: refuse it here.
            var caller = await http.RequestServices.GetRequiredService<ICallerContext>()
                .ResolveAsync(http, ApiSurface.Mcp, cancellationToken).ConfigureAwait(false);
            if (caller is null)
            {
                _refusal = (StatusCodes.Status401Unauthorized,
                    new TypedError(ContractErrorCodes.Unauthenticated, "Sign in first: this call needs an authenticated caller.", rule: "authenticated"));
                return false;
            }

            var principal = caller.Context.Actor.Id ?? "";
            if (!slots.TryEnter(principal))
            {
                _refusal = (StatusCodes.Status503ServiceUnavailable,
                    new TypedError(UploadBusy, "Too many large MCP requests are in progress; try again shortly.", rule: "mcp-large-request-slots"));
                return false;
            }

            _principal = principal;
            return true;
        }

        /// <summary>Applies the minimum body rate to the <paramref name="rest"/> of the body still to come.</summary>
        public void LimitRate(long rest)
        {
            if (TrySetMinimumBodyRate(http))
            {
                return;
            }

            _deadline = new CancellationTokenSource();
            _abort = _deadline.Token.Register(() =>
            {
                if (Volatile.Read(ref _bodyRead) == 0)
                {
                    http.Abort();
                }
            });
            _deadline.CancelAfter(MinBodyRateGrace + TimeSpan.FromSeconds(Math.Max(rest, 0) / MinBodyBytesPerSecond));
        }

        public void BodyRead() => Volatile.Write(ref _bodyRead, 1);

        /// <summary>Answers the refusal (503 with Retry-After, or 401) if the response has not started; aborts it otherwise.</summary>
        public async Task AnswerRefusalAsync()
        {
            if (_refusal is not { } refusal)
            {
                return;
            }

            if (http.Response.HasStarted)
            {
                http.Abort();
                return;
            }

            http.Response.Clear();
            if (refusal.Status == StatusCodes.Status503ServiceUnavailable)
            {
                http.Response.Headers.RetryAfter = RetryAfterSeconds.ToString(CultureInfo.InvariantCulture);
            }

            await ContractEndpoints.Refusal(refusal.Status, refusal.Error).ExecuteAsync(http).ConfigureAwait(false);
        }

        public void Dispose()
        {
            _abort.Dispose();
            _deadline?.Dispose();
            if (_principal is { } principal && Interlocked.Exchange(ref _released, 1) == 0)
            {
                slots.Exit(principal);
            }
        }
    }

    /// <summary>
    /// The request body of a large or unknown-length request: counted, so a body of unknown length takes a slot when it
    /// grows past <see cref="LargeRequestBytes"/> (or ends the request when none is free), and read under the admission's
    /// deadline, if any.
    /// </summary>
    private sealed class GateStream(Stream inner, Admission admission, long? length) : Stream
    {
        private long _total;

        public override bool CanRead => true;

        public override bool CanSeek => false;

        public override bool CanWrite => false;

        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (admission.IsRefused)
            {
                throw new GateRefusedException();
            }

            int read;
            var expired = admission.Expired;
            if (expired.CanBeCanceled)
            {
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, expired);
                read = await inner.ReadAsync(buffer, linked.Token).ConfigureAwait(false);
            }
            else
            {
                read = await inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            }

            _total += read;
            if (read == 0 && buffer.Length > 0 || _total >= length)
            {
                admission.BodyRead();
            }
            else if (!admission.Entered && _total > LargeRequestBytes)
            {
                // A body of unknown length has grown large: it needs a slot from here on (orchestrator ruling, #633 gate).
                if (!await admission.TryEnterAsync(cancellationToken).ConfigureAwait(false))
                {
                    throw new GateRefusedException();
                }

                admission.LimitRate(RequestLimitBytes - _total);
            }

            return read;
        }

        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
            ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException("The request body is read asynchronously.");

        public override void Flush()
        {
        }

        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

        public override void SetLength(long value) => throw new NotSupportedException();

        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    /// <summary>
    /// The gate's slots: <see cref="TotalSlots"/> in all, <see cref="SlotsPerCaller"/> per principal, counted under one
    /// lock. Nothing in it is disposable, so a request still in the pipeline at shutdown can always give its slot back.
    /// </summary>
    internal sealed class Slots
    {
        private int _all;
        private readonly Dictionary<string, int> _held = new(StringComparer.Ordinal);
        private readonly Lock _lock = new();

        /// <summary>Takes a slot for <paramref name="principal"/> without waiting; false when none is free for it.</summary>
        public bool TryEnter(string principal)
        {
            lock (_lock)
            {
                var held = _held.GetValueOrDefault(principal);
                if (held >= SlotsPerCaller || _all >= TotalSlots)
                {
                    return false;
                }

                _held[principal] = held + 1;
                _all++;
                return true;
            }
        }

        /// <summary>Gives back a slot <paramref name="principal"/> took.</summary>
        public void Exit(string principal)
        {
            lock (_lock)
            {
                if (_held.GetValueOrDefault(principal) <= 1)
                {
                    _held.Remove(principal);
                }
                else
                {
                    _held[principal]--;
                }

                _all--;
            }
        }
    }
}
