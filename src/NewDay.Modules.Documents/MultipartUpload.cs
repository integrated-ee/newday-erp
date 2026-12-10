using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using NewDay.Contracts;
using NewDay.Kernel;

// The bank statement upload reads its file through MultipartUpload too (spec mcp-parity decision 5).
[assembly: System.Runtime.CompilerServices.InternalsVisibleTo("NewDay.Modules.Banking")]

namespace NewDay.Modules.Documents;

/// <summary>Why <see cref="MultipartUpload.ReadFileAsync(HttpContext, long)"/> has no file.</summary>
internal enum UploadFailure
{
    /// <summary>Not multipart/form-data, or no part named <c>file</c>.</summary>
    NoFile,

    /// <summary>The file is empty.</summary>
    Empty,

    /// <summary>The file or the request is over the limit.</summary>
    TooLarge,

    /// <summary>The multipart body is malformed (also a boundary, line or header over its limit).</summary>
    Malformed,

    /// <summary>The body ended early or the client went away.</summary>
    Interrupted,

    /// <summary>Every upload slot stayed taken for <see cref="MultipartUpload.SlotWait"/>: HTTP 503 with Retry-After.</summary>
    Busy,
}

/// <summary>One uploaded file read into memory: its bytes (exactly one array of its length) and the name the sender gave.</summary>
/// <param name="Bytes">The bytes.</param>
/// <param name="FileName">The declared name; a claim of the sender, never trusted.</param>
internal sealed record UploadedFile(byte[] Bytes, string? FileName);

/// <summary>
/// An uploaded file and the memory slot it holds: the route disposes it after it stored the bytes, which frees the slot.
/// </summary>
internal sealed class UploadLease : IDisposable
{
    private readonly SemaphoreSlim _gate;
    private int _released;

    internal UploadLease(UploadedFile file, SemaphoreSlim gate)
    {
        File = file;
        _gate = gate;
    }

    /// <summary>The file.</summary>
    public UploadedFile File { get; }

    /// <summary>Frees the slot (once).</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _released, 1) == 0)
        {
            _gate.Release();
        }
    }
}

/// <summary>
/// Reads the multipart field <c>file</c> of the upload routes (<c>POST /files</c>, <c>POST /attachments/content</c>,
/// <c>POST /bank/statements</c>).
/// The form is read first, without a slot: the form reader keeps a part over 64 KiB in a temporary file, so a slow
/// client holds no memory and no slot. Only then is a slot taken (at most <see cref="MaxConcurrent"/> per process,
/// waiting at most <see cref="SlotWait"/>), and the file is copied into one array of its length, which lives until the
/// route disposes the <see cref="UploadLease"/>; so at most <see cref="MaxConcurrent"/> such arrays exist at once. Every
/// failure is an <see cref="UploadFailure"/>, never an exception.
/// </summary>
internal static class MultipartUpload
{
    /// <summary>Room for the multipart framing around the largest file.</summary>
    public const long Overhead = 64 * 1024;

    /// <summary>Files held in memory at the same time in one process.</summary>
    public const int MaxConcurrent = 4;

    /// <summary>The Retry-After of a busy answer, in seconds.</summary>
    public const int RetryAfterSeconds = 10;

    /// <summary>How long an upload waits for a slot before it is answered 503.</summary>
    public static readonly TimeSpan SlotWait = TimeSpan.FromSeconds(30);

    private static readonly SemaphoreSlim Gate = new(MaxConcurrent, MaxConcurrent);

    /// <summary>The request size limit of a route whose files are at most <paramref name="maxBytes"/>.</summary>
    /// <param name="maxBytes">The largest file.</param>
    public static long RequestLimit(long maxBytes) => maxBytes + Overhead;

    /// <summary>Reads the field <c>file</c>; the caller disposes the lease after storing the bytes.</summary>
    /// <param name="http">The request.</param>
    /// <param name="maxBytes">The largest file accepted.</param>
    /// <returns>The file with its slot, or why there is none.</returns>
    public static async Task<(UploadLease? Lease, UploadFailure Failure)> ReadFileAsync(HttpContext http, long maxBytes)
    {
        var (lease, failure, _) = await ReadFileAsync(http, maxBytes, checkForm: null).ConfigureAwait(false);
        return (lease, failure);
    }

    /// <summary>
    /// Reads the field <c>file</c> and checks the form's other fields with <paramref name="checkForm"/> once a file is
    /// there, before a slot is taken and before anything is stored (e.g. the caller's reason, spec
    /// provenance-and-activity-log PV97); the caller disposes the lease after storing the bytes.
    /// </summary>
    /// <param name="http">The request.</param>
    /// <param name="maxBytes">The largest file accepted.</param>
    /// <param name="checkForm">The route's check of the form's fields: its refusal, or null to go on.</param>
    /// <returns>The file with its slot; or why there is none, or the route's own refusal.</returns>
    public static async Task<(UploadLease? Lease, UploadFailure Failure, IResult? Refused)> ReadFileAsync(HttpContext http, long maxBytes, Func<IFormCollection, IResult?>? checkForm)
    {
        if (!http.Request.HasFormContentType)
        {
            return (null, UploadFailure.NoFile, null);
        }

        var limit = RequestLimit(maxBytes);
        if (http.Request.ContentLength > limit)
        {
            return (null, UploadFailure.TooLarge, null);
        }

        // Where the server has a request limit that routing did not raise already, raise it for this request only.
        if (http.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } bodyLimit
            && bodyLimit.MaxRequestBodySize is { } current
            && current < limit)
        {
            bodyLimit.MaxRequestBodySize = limit;
        }

        IFormFile? upload;
        IFormCollection form;
        try
        {
            // The form is read with a limit just above the largest file, so a larger body is refused while it streams in;
            // a boundary longer than RFC 2046 allows (70 characters) is a malformed body.
            http.Features.Set<IFormFeature>(new FormFeature(http.Request, new FormOptions { MultipartBodyLengthLimit = limit, MultipartBoundaryLengthLimit = 70 }));
            form = await http.Request.ReadFormAsync(http.RequestAborted).ConfigureAwait(false);
            upload = form.Files.GetFile("file");
        }
        catch (Exception e) when (ReadFailure(e) is { } failure)
        {
            return (null, failure, null);
        }

        if (upload is null)
        {
            return (null, UploadFailure.NoFile, null);
        }

        if (checkForm?.Invoke(form) is { } refused)
        {
            return (null, UploadFailure.NoFile, refused);
        }

        if (upload.Length == 0)
        {
            return (null, UploadFailure.Empty, null);
        }

        if (upload.Length > maxBytes)
        {
            return (null, UploadFailure.TooLarge, null);
        }

        try
        {
            if (!await Gate.WaitAsync(SlotWait, http.RequestAborted).ConfigureAwait(false))
            {
                return (null, UploadFailure.Busy, null);
            }
        }
        catch (OperationCanceledException)
        {
            return (null, UploadFailure.Interrupted, null);
        }

        try
        {
            var bytes = new byte[upload.Length];
            var stream = upload.OpenReadStream();
            await using (stream.ConfigureAwait(false))
            {
                await stream.ReadExactlyAsync(bytes, http.RequestAborted).ConfigureAwait(false);
            }

            return (new UploadLease(new UploadedFile(bytes, upload.FileName), Gate), default, null);
        }
        catch (Exception e) when (e is IOException or OperationCanceledException)
        {
            Gate.Release();
            return (null, UploadFailure.Interrupted, null);
        }
    }

    /// <summary>The answer of a route to a failure, with the route's own refusals for the three the caller can fix.</summary>
    /// <param name="failure">The failure.</param>
    /// <param name="noFile">The refusal when there is no file.</param>
    /// <param name="empty">The refusal of an empty file.</param>
    /// <param name="tooLarge">The refusal of a file over the limit.</param>
    public static IResult Refusal(UploadFailure failure, Func<IResult> noFile, Func<IResult> empty, Func<IResult> tooLarge) => failure switch
    {
        UploadFailure.Empty => empty(),
        UploadFailure.TooLarge => tooLarge(),
        UploadFailure.Malformed => Invalid("The multipart body is malformed."),
        UploadFailure.Interrupted => Invalid("The upload ended before the whole file arrived."),
        UploadFailure.Busy => new BusyResult(),
        _ => noFile(),
    };

    private static IResult Invalid(string message) =>
        ContractEndpoints.Refusal(StatusCodes.Status400BadRequest, new TypedError(ContractErrorCodes.InvalidPayload, message, "file", "multipart"));

    /// <summary>What a failure while the form is read means; null for an exception that is not about the request.</summary>
    private static UploadFailure? ReadFailure(Exception e) => e switch
    {
        BadHttpRequestException { StatusCode: StatusCodes.Status413PayloadTooLarge } => UploadFailure.TooLarge,

        // Only the body and value limits are about size; a boundary, line or header over its limit is a malformed body.
        InvalidDataException when e.Message.Contains("Multipart body length limit", StringComparison.Ordinal)
            || e.Message.Contains("Form value length limit", StringComparison.Ordinal) => UploadFailure.TooLarge,
        InvalidDataException or BadHttpRequestException => UploadFailure.Malformed,
        IOException or OperationCanceledException => UploadFailure.Interrupted,
        _ => null,
    };

    /// <summary>503 <c>upload.busy</c> with Retry-After: every slot stayed taken.</summary>
    private sealed class BusyResult : IResult
    {
        public Task ExecuteAsync(HttpContext httpContext)
        {
            httpContext.Response.Headers.RetryAfter = RetryAfterSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
            return ContractEndpoints.Refusal(
                StatusCodes.Status503ServiceUnavailable,
                new TypedError(DocumentErrors.UploadBusy, "Every upload slot of the server is taken; try again shortly.", "file", "upload-slots")).ExecuteAsync(httpContext);
        }
    }
}
