using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NewDay.Contracts;
using NewDay.Host;
using NewDay.Host.Documents;
using NewDay.Host.Identity;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;
using NewDay.Platform;
using Npgsql;

namespace NewDay.Modules.Documents;

/// <summary>The system templates of the installed modules, for the render worker and previews.</summary>
/// <param name="Templates">The templates (<see cref="TemplateSelector.SystemTemplatesOf"/>).</param>
public sealed record InstalledSystemTemplates(IReadOnlyList<SystemTemplate> Templates);

/// <summary>
/// The documents module's server edge (spec docs/specs/slice-2/documents.md; reached through
/// <see cref="IHostedModule"/>, spec docs/specs/platform-hooks-invites.md W8): the content store over the host's blob
/// store, the Gotenberg renderer when <c>Gotenberg:Url</c> is set, the hosted render worker and the routes
/// <c>GET /documents/{type}/{number}</c>, <c>POST /documents/{type}/{number}/preview</c> and
/// <c>GET /attachments/{id}/content</c>, and the logo's routes (<see cref="CompanyLogoServer"/>). Rendering and storing are I/O and happen here, never in handlers.
/// </summary>
public static class DocumentsServer
{
    /// <summary>Configuration key of Gotenberg's base URL (the AppHost sets it).</summary>
    public const string GotenbergUrlKey = "Gotenberg:Url";

    /// <summary>Configuration key of the render worker's wait between empty polls (a <see cref="TimeSpan"/>; default 2 s).</summary>
    public const string PollIntervalKey = "Documents:PollInterval";

    /// <summary>Registers the content store, the renderer (when configured), the system templates and, with a database, the render worker.</summary>
    /// <param name="services">The services; the host's blob store is registered already.</param>
    /// <param name="context">The host's configuration, installed modules and whether it has a database.</param>
    internal static void AddServices(IServiceCollection services, HostedModuleContext context)
    {
        services.TryAddSingleton(sp => new ContentStore(sp.GetRequiredService<IBlobStore>()));
        services.AddSingleton(new InstalledSystemTemplates(TemplateSelector.SystemTemplatesOf(context.Modules)));
        services.AddSingleton(new RouteOperation(AttachmentUploads.Operation));
        services.AddSingleton(new RouteOperation(DocumentRoutes.LogoUploadOperation));
        if (context.Configuration[GotenbergUrlKey] is { Length: > 0 } url)
        {
            var baseAddress = new Uri(url.EndsWith('/') ? url : url + "/", UriKind.Absolute);
            services.AddHttpClient(nameof(GotenbergPdfRenderer), client =>
            {
                client.BaseAddress = baseAddress;
                client.Timeout = TimeSpan.FromSeconds(30); // with two attempts, a stuck document holds the subscriber about a minute
            });
            services.AddSingleton<IPdfRenderer>(sp => new GotenbergPdfRenderer(sp.GetRequiredService<IHttpClientFactory>().CreateClient(nameof(GotenbergPdfRenderer))));
        }

        if (context.HasDatabase)
        {
            services.AddHostedService<DocumentsWorker>();
        }

        EmailServer.AddServices(services, context);
    }

    /// <summary>Maps the documents routes; the host puts them behind authentication and tags them with the module.</summary>
    /// <param name="routes">Where to map them.</param>
    internal static void MapRoutes(IEndpointRouteBuilder routes)
    {
        // Declared once and mapped from the declaration (spec mcp-parity decision 6): each is an MCP read tool.
        routes.MapContract(DocumentRoutes.Status, (Delegate)StatusAsync);
        routes.MapContract(DocumentRoutes.Preview, (Delegate)PreviewAsync);
        routes.MapContract(DocumentRoutes.AttachmentContent, (Delegate)ContentAsync);

        // A body larger than the server's default request limit (spec file-upload open question 2); declared and mapped
        // from its declaration, which checks attachment.upload before the handler (spec mcp-parity decision 5).
        routes.MapContract(DocumentRoutes.AttachmentContentUpload, (Delegate)UploadAsync)
            .WithMetadata(new UploadSizeLimit())
            .DisableAntiforgery();

        CompanyLogoServer.MapRoutes(routes);
    }

    /// <summary>The request size limit of <see cref="AttachmentUploads.Route"/>: the largest file and its framing.</summary>
    private sealed class UploadSizeLimit : IRequestSizeLimitMetadata
    {
        public long? MaxRequestBodySize => MultipartUpload.RequestLimit(AttachmentUploads.MaxBytes);
    }

    /// <summary>
    /// <c>POST /attachments/content</c> (spec file-upload FU1–FU8): stores one file's bytes in the caller's company's
    /// content store after deciding its type from the bytes and cleaning its name. Writes no event and links nothing;
    /// the caller names the answer in <c>attachment.add</c>.
    /// </summary>
    private static async Task<IResult> UploadAsync(HttpContext http)
    {
        var (caller, refusal) = await ContractEndpoints.ReadCallerAsync(http).ConfigureAwait(false);
        if (caller is null)
        {
            return refusal!;
        }

        // attachment.upload was checked before the handler (MapContract, or the MCP tool before it read its arguments).
        var (lease, failure) = await MultipartUpload.ReadFileAsync(http, AttachmentUploads.MaxBytes).ConfigureAwait(false);
        if (lease is null)
        {
            return MultipartUpload.Refusal(
                failure,
                noFile: () => UploadRefusal(StatusCodes.Status400BadRequest, DocumentErrors.AttachmentNoFile, "Send the file as multipart/form-data in the field 'file'.", "file-present"),
                empty: () => UploadRefusal(StatusCodes.Status400BadRequest, DocumentErrors.AttachmentEmpty, "The file is empty.", "file-not-empty"),
                tooLarge: UploadTooLarge);
        }

        // The slot (and the file's memory) is held until the bytes are stored.
        using var held = lease;
        var upload = lease.File;
        var bytes = upload.Bytes;

        // The declared type and the name are the browser's claims: the type is decided from the bytes, HTML and SVG never.
        if (AttachmentUploads.Detect(bytes) is not { } mediaType)
        {
            return UploadRefusal(
                StatusCodes.Status415UnsupportedMediaType,
                DocumentErrors.AttachmentTypeNotAllowed,
                "By its bytes the file is none of the types that can be attached: " + string.Join(", ", AttachmentUploads.AllowedMediaTypes) + ".",
                "upload-media-type");
        }

        // Only ever the caller's company's folder of the store (documents decision 11, D32a).
        var store = http.RequestServices.GetRequiredService<ContentStore>();
        var tenant = caller.Context.Tenant;
        var company = caller.Context.Company;
        var stored = await store.StoreAsync(tenant, company, bytes, http.RequestAborted).ConfigureAwait(false);
        var answer = new UploadedContent(stored.Content.Sha256, stored.Content.Length, mediaType, AttachmentUploads.FileName(upload.FileName, mediaType), stored.Existed);
        return Results.Json(answer, ContractJson.Options, contentType: null, statusCode: stored.Existed ? StatusCodes.Status200OK : StatusCodes.Status201Created);
    }

    private static IResult UploadTooLarge() => UploadRefusal(
        StatusCodes.Status413PayloadTooLarge,
        DocumentErrors.AttachmentTooLarge,
        string.Create(System.Globalization.CultureInfo.InvariantCulture, $"The file is larger than {AttachmentUploads.MaxBytes} bytes (50 MiB)."),
        "file-size");

    private static IResult UploadRefusal(int status, string code, string message, string rule) =>
        ContractEndpoints.Refusal(status, new TypedError(code, message, "file", rule));

    /// <summary><c>GET /documents/{type}/{number}</c>: where the document's PDF stands (spec D42).</summary>
    private static async Task<IResult> StatusAsync(HttpContext http, string documentType, string number)
    {
        var (caller, refusal) = await ContractEndpoints.ReadCallerAsync(http).ConfigureAwait(false);
        if (caller is null)
        {
            return refusal!;
        }

        var state = http.RequestServices.GetService<IStateStore>() ?? http.RequestServices.GetService<IKernel>() as IStateStore;
        var documentNo = RouteNumber(http, number, fromEnd: 0);
        var company = caller.Context.Company;
        if (state is null || !await IsPostedAsync(state, caller.Context.Tenant, company, documentType, documentNo, http.RequestAborted).ConfigureAwait(false))
        {
            return NotPosted(documentType, documentNo);
        }

        var row = await state.GetStateAsync(caller.Context.Tenant, DocumentStreams.Document(company, documentType, documentNo), http.RequestAborted).ConfigureAwait(false);
        return Results.Text(JsonSerializer.Serialize(DocumentStatusResponse.Of(row?.State as DocumentRenderState), ContractJson.Options), "application/json");
    }

    /// <summary><c>POST /documents/{type}/{number}/preview</c>: the document rendered now as a draft, nothing stored (spec D26, D44).</summary>
    private static async Task<IResult> PreviewAsync(HttpContext http, string documentType, string number)
    {
        var (caller, refusal) = await ContractEndpoints.ReadCallerAsync(http).ConfigureAwait(false);
        if (caller is null)
        {
            return refusal!;
        }

        // A preview renders with the company's templates: the operation documents.preview (scope documents.write, checked
        // by MapContract), and documents.admin for a template not yet activated (it shows a template's draft content).
        DocumentPreviewRequest? body = null;
        if (http.Request.ContentLength is not 0 && http.Request.HasJsonContentType())
        {
            try
            {
                body = await JsonSerializer.DeserializeAsync<DocumentPreviewRequest>(http.Request.Body, ContractJson.Options, http.RequestAborted).ConfigureAwait(false);
            }
            catch (JsonException e)
            {
                return ContractEndpoints.Refusal(StatusCodes.Status400BadRequest, new TypedError(ContractErrorCodes.InvalidPayload, "The preview request is not valid: " + e.Message, null, "schema"));
            }
        }

        var format = body?.Format?.ToLowerInvariant() switch
        {
            null or "pdf" => PreviewFormat.Pdf,
            "html" => PreviewFormat.Html,
            var other => (PreviewFormat?)null,
        };
        if (format is null)
        {
            return ContractEndpoints.Refusal(StatusCodes.Status400BadRequest, new TypedError(ContractErrorCodes.InvalidPayload, "format is 'pdf' or 'html'.", "format", "preview-format"));
        }

        var services = http.RequestServices;
        if (body?.TemplateCode is not null && MissingScope(services, caller, NewDayScopes.DocumentsAdmin) is { } scopeRefusal)
        {
            return scopeRefusal;
        }

        var documentNo = RouteNumber(http, number, fromEnd: 1);
        var kernel = services.GetService<IKernel>();
        var state = services.GetService<IStateStore>() ?? kernel as IStateStore;
        if (kernel is null || state is null)
        {
            return NotPosted(documentType, documentNo);
        }

        // The logo is a file from outside, refused to an agent as a file: so an agent's HTML goes without its bytes, which the
        // agent would read as text. Its PDF has the logo: it is the document the customer gets.
        var includeLogo = format == PreviewFormat.Pdf || ContractEndpoints.UntrustedContentRefusal(http, caller, "upload") is null;
        var worker = new DocumentRenderWorker(
            kernel,
            state,
            services.GetService<IPdfRenderer>(),
            services.GetRequiredService<ContentStore>(),
            services.GetRequiredService<InstalledSystemTemplates>().Templates,
            caller.Context.Tenant);
        var preview = await worker.PreviewAsync(
            caller.Context.Company,
            documentType,
            documentNo,
            new PreviewRequest(format.Value, body?.TemplateCode, body?.Language, body?.RenderTime, includeLogo),
            http.RequestAborted).ConfigureAwait(false);
        if (preview.Errors.Count > 0)
        {
            var error = preview.Errors[0];
            var status = error.Code switch
            {
                DocumentErrors.UnknownDocument => StatusCodes.Status404NotFound,
                DocumentErrors.RendererUnavailable => StatusCodes.Status503ServiceUnavailable,
                _ => StatusCodes.Status422UnprocessableEntity,
            };
            return Results.Json(new ErrorResponse(preview.Errors), ContractJson.Options, contentType: null, statusCode: status);
        }

        // The bytes are made from data of the books: never run or sniffed by the browser, never shown inline.
        SafeDownload(http.Response);
        http.Response.Headers.ContentDisposition = DocumentsHosting.AttachmentDisposition(documentNo + (format == PreviewFormat.Html ? ".html" : ".pdf"));
        return Results.Bytes(preview.Content!, preview.MediaType);
    }

    /// <summary>The refusal when the caller's token lacks <paramref name="scope"/> (only where scopes are enforced, as for commands).</summary>
    private static IResult? MissingScope(IServiceProvider services, Caller caller, string scope) =>
        services.GetService<ICommandAccess>() is null || caller.Scopes.Contains(scope)
            ? null
            : ContractEndpoints.Refusal(StatusCodes.Status403Forbidden, new TypedError(
                AccessErrorCodes.MissingScope, $"This needs the scope {scope}.", null, scope));

    /// <summary>
    /// Headers of every file the server hands out from the books: a sandbox without scripts, no sniffing, and no cache that keeps
    /// it, shared or the browser's own: what was read under the caller's rights of this moment, such as a picture that waits for
    /// approval, is not read again from a cache once it is answered or those rights are gone.
    /// </summary>
    internal static void SafeDownload(HttpResponse response)
    {
        response.Headers.ContentSecurityPolicy = "sandbox; default-src 'none'";
        response.Headers.XContentTypeOptions = "nosniff";
        response.Headers.CacheControl = "private, no-store";
    }

    /// <summary>
    /// A document number from the raw request path, decoded exactly once (a number may contain '/', sent as %2F, which
    /// the router leaves encoded). <paramref name="fromEnd"/> counts path segments from the last (0 = last).
    /// </summary>
    private static string RouteNumber(HttpContext http, string routeValue, int fromEnd)
    {
        var raw = http.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpRequestFeature>()?.RawTarget;
        if (string.IsNullOrEmpty(raw))
        {
            return routeValue;
        }

        var path = raw.Split('?', 2)[0];
        var segments = path.Split('/');
        var index = segments.Length - 1 - fromEnd;
        return index > 0 ? Uri.UnescapeDataString(segments[index]) : routeValue;
    }

    /// <summary><c>GET /attachments/{id}/content</c>: the stored bytes of an attachment of the caller's company (spec D43).</summary>
    private static async Task<IResult> ContentAsync(HttpContext http, string id)
    {
        var (caller, refusal) = await ContractEndpoints.ReadCallerAsync(http).ConfigureAwait(false);
        if (caller is null)
        {
            return refusal!;
        }

        var services = http.RequestServices;
        var readModels = services.GetService<IReadModelStore>() ?? services.GetService<IKernel>() as IReadModelStore;
        if (!Guid.TryParse(id, out var attachmentId) || readModels is null)
        {
            return NoAttachment();
        }

        var row = await readModels.GetAsync<AttachmentRow>(DocumentReadNames.AttachmentsModel, attachmentId.ToString("D"), http.RequestAborted).ConfigureAwait(false);
        if (row is null || !OfCompany(row.Record, caller.Context.Company) || !await RecordExistsAsync(services, caller.Context.Tenant, row.Record, http.RequestAborted).ConfigureAwait(false))
        {
            return NoAttachment();
        }

        // A file that did not come from the render worker came from outside: persons only (spec agent-redaction decision 9).
        if (!string.Equals(row.Source, "rendered", StringComparison.OrdinalIgnoreCase)
            && ContractEndpoints.UntrustedContentRefusal(http, caller, row.Source.ToLowerInvariant(), "id") is { } untrusted)
        {
            return untrusted;
        }

        byte[]? bytes;
        try
        {
            bytes = await services.GetRequiredService<ContentStore>().ReadAsync(caller.Context.Tenant, caller.Context.Company, row.Sha256, http.RequestAborted).ConfigureAwait(false);
        }
        catch (ContentIntegrityException e)
        {
            return ContractEndpoints.Refusal(StatusCodes.Status500InternalServerError, new TypedError("attachment.content-damaged", e.Message, "id", "content-integrity"));
        }

        if (bytes is null)
        {
            return NoAttachment();
        }

        SafeDownload(http.Response);
        return Results.File(bytes, ServedMediaType(row.MediaType), row.FileName);
    }

    /// <summary>
    /// The media type a download is served as: the recorded one when it is one of
    /// <see cref="AttachmentUploads.AllowedMediaTypes"/>, anything else as <c>application/octet-stream</c> (spec
    /// file-upload FU12). Every download is an attachment in a sandbox either way.
    /// </summary>
    private static string ServedMediaType(string mediaType) =>
        AttachmentUploads.IsAllowed(mediaType) ? mediaType.ToLowerInvariant() : "application/octet-stream";

    /// <summary>True when the record an attachment belongs to still exists in the caller's books.</summary>
    private static async Task<bool> RecordExistsAsync(IServiceProvider services, TenantId tenant, string record, CancellationToken cancellationToken)
    {
        var state = services.GetService<IStateStore>() ?? services.GetService<IKernel>() as IStateStore;
        if (state is null)
        {
            return false;
        }

        StreamId stream;
        try
        {
            stream = StreamId.Parse(record);
        }
        catch (Exception e) when (e is FormatException or ArgumentException)
        {
            return false;
        }

        try
        {
            return await state.GetStateAsync(tenant, stream, cancellationToken).ConfigureAwait(false) is not null;
        }
        catch (InvalidOperationException)
        {
            return false; // a category no installed module registers
        }
    }

    private static async Task<bool> IsPostedAsync(IStateStore state, TenantId tenant, CompanyId company, string documentType, string documentNo, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(documentNo))
        {
            return false;
        }

        StreamId? stream = documentType switch
        {
            DocumentTypes.SalesInvoice => SalesStreams.Invoice(company, documentNo),
            DocumentTypes.SalesCreditMemo => SalesStreams.CreditMemo(company, documentNo),
            _ => null,
        };
        return stream is { } s && await state.GetStateAsync(tenant, s, cancellationToken).ConfigureAwait(false) is not null;
    }

    private static bool OfCompany(string record, CompanyId company)
    {
        var slash = record.IndexOf('/', StringComparison.Ordinal);
        var key = slash < 0 ? "" : record[(slash + 1)..];
        return key.StartsWith(company.Value.ToString("D") + ":", StringComparison.Ordinal);
    }

    private static IResult NotPosted(string documentType, string documentNo) =>
        ContractEndpoints.Refusal(StatusCodes.Status404NotFound, new TypedError(
            DocumentErrors.UnknownDocument, $"No {documentType} numbered '{documentNo}' is posted in this company.", "number", "document-posted"));

    private static IResult NoAttachment() =>
        ContractEndpoints.Refusal(StatusCodes.Status404NotFound, new TypedError(
            DocumentErrors.AttachmentNotFound, "This company has no such attachment.", "id", "attachment-exists"));
}

/// <summary>
/// The hosted render worker: follows the event log as the subscriber <c>documents.render</c> and hands
/// <c>sales.invoice-posted</c>, <c>sales.credit-memo-posted</c> and <c>documents.render-requested</c> to a
/// <see cref="DocumentRenderWorker"/> of the tenant whose command committed the event (from its audit record), so
/// PDFs are stored in that tenant's container. A failure (Gotenberg down) is logged and the event is delivered again
/// on the next poll. Without a renderer configured it does not run; documents stay pending. One instance renders at a time,
/// under a lease; when that is lost it makes no further PDF until it holds the lease again (#906).
/// </summary>
internal sealed partial class DocumentsWorker(IServiceProvider services, ILogger<DocumentsWorker> logger) : BackgroundService
{
    /// <summary>The subscriber's name: its position in the event log is kept under it.</summary>
    public const string SubscriberName = "documents.render";

    /// <summary>Configuration key of the attempts per event before its failure is recorded (default 5).</summary>
    public const string MaxAttemptsKey = "Documents:MaxAttempts";

    private readonly TimeSpan _poll = PassInterval.Of(services.GetService<IConfiguration>(), DocumentsServer.PollIntervalKey, TimeSpan.FromSeconds(2));

    private readonly ConcurrentDictionary<TenantId, DocumentRenderWorker> _workers = new();

    /// <summary>The lease this instance works under; the workers are made once and ask about whichever it is.</summary>
    private volatile SubscriberLease? _lease;

    /// <summary>
    /// Runs the one-time copy of legacy seller data into the finance company details (spec seller-master-data decisions 8
    /// and 13) as a start-up step: hosted services start before the server accepts requests, so no document is issued
    /// from a company that is still being copied. A failure is logged as an error and never stops the server; the
    /// company's postings then wait for its details (<c>documents.seller-details-required</c>). It takes no lease: servers
    /// that start together save one version (SM73), because the command's id comes from the tenant and the company, and it
    /// is refused once the company has details.
    /// </summary>
    /// <param name="cancellationToken">Stops the start.</param>
    public override async Task StartAsync(CancellationToken cancellationToken)
    {
        await new SellerDetailsUpgradeService(services, logger).RunAsync(cancellationToken).ConfigureAwait(false);
        await base.StartAsync(cancellationToken).ConfigureAwait(false);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (services.GetService<IPdfRenderer>() is not { } pdf)
        {
            LogNoRenderer(logger);
            return;
        }

        if (services.GetService<IKernel>() is not PostgresKernel kernel)
        {
            return;
        }

        var configuration = services.GetService<IConfiguration>();
        var dataSource = services.GetRequiredService<NpgsqlDataSource>();
        var subscriber = kernel.Subscriber(SubscriberName);
        var interval = _poll;
        var retries = new RenderRetries(configuration?.GetValue<int?>(MaxAttemptsKey) ?? RenderRetries.DefaultMaxAttempts);
        var wait = new LongWait(SubscriberName, logger, retries.IsTransient);

        // One instance renders at a time: a second server waits on the lock, so two do not render the same event.
        await SubscriberLease.RunWhileHeldAsync(
            dataSource,
            SubscriberName,
            interval,
            (lease, held) =>
            {
                _lease = lease;
                return lease.FollowAsync(subscriber, (recorded, ct) => HandleAsync(kernel, pdf, retries, recorded, ct), interval, Failed, held, wait);
            },
            failure => SubscriberLease.LogInterrupted(logger, SubscriberName, failure),
            stoppingToken).ConfigureAwait(false);

        TimeSpan Failed(int failures, Exception e)
        {
            LogFailed(logger, failures, e);
            return RenderRetries.Backoff(interval, failures);
        }
    }

    /// <summary>Throws when another instance may be rendering by now.</summary>
    private Task EnsureLeaseAsync(CancellationToken cancellationToken) =>
        (_lease ?? throw new InvalidOperationException("The render worker works only under its lease.")).EnsureHeldAsync(cancellationToken);

    private async Task HandleAsync(PostgresKernel kernel, IPdfRenderer pdf, RenderRetries retries, RecordedEvent recorded, CancellationToken cancellationToken)
    {
        if (recorded.Event is not (SalesInvoicePosted or SalesCreditMemoPosted or DocumentRenderRequested))
        {
            return;
        }

        if (await kernel.FindTenantAsync(recorded.CommandId, cancellationToken).ConfigureAwait(false) is not { } tenant)
        {
            // Every committed command has an audit record; without one the tenant (and so the content's container) is unknown.
            LogNoAudit(logger, recorded.ContractName, recorded.Stream.ToString(), recorded.CommandId);
            return;
        }

        var worker = _workers.GetOrAdd(tenant, t => new DocumentRenderWorker(
            kernel,
            kernel,
            pdf,
            services.GetRequiredService<ContentStore>(),
            services.GetRequiredService<InstalledSystemTemplates>().Templates,
            t)
        { BeforeStep = EnsureLeaseAsync });
        var outcome = await retries.HandleAsync(worker, recorded, cancellationToken).ConfigureAwait(false);
        LogOutcome(logger, outcome.Kind, outcome.DocumentType, outcome.DocumentNo);
    }

    [LoggerMessage(EventId = 4801, Level = LogLevel.Information, Message = "Documents: {Kind} {DocumentType} {DocumentNo}")]
    private static partial void LogOutcome(ILogger logger, RenderOutcomeKind kind, string? documentType, string? documentNo);

    [LoggerMessage(EventId = 4802, Level = LogLevel.Error, Message = "Documents: rendering failed ({Failures} in a row); the event is delivered again after a pause")]
    private static partial void LogFailed(ILogger logger, int failures, Exception exception);

    [LoggerMessage(EventId = 4803, Level = LogLevel.Warning, Message = "Documents: no PDF renderer is configured (Gotenberg:Url), so posted documents stay pending")]
    private static partial void LogNoRenderer(ILogger logger);

    [LoggerMessage(EventId = 4804, Level = LogLevel.Warning, Message = "Documents: no audit record for {ContractName} in {Stream} (command {CommandId}); its tenant is unknown, so it is not rendered")]
    private static partial void LogNoAudit(ILogger logger, string contractName, string stream, Guid commandId);
}

/// <summary>
/// Runs <see cref="SellerDetailsUpgradeHost.RunAllAsync"/> at server start on the PostgreSQL kernel and logs every company
/// that was copied, refused, failed or left out (spec docs/specs/slice-4/seller-master-data.md decisions 8 and 13). Started by
/// the documents module's one hosted service (<see cref="DocumentsWorker"/>) before it starts; never throws but on cancel.
/// </summary>
internal sealed partial class SellerDetailsUpgradeService(IServiceProvider services, ILogger logger)
{
    /// <summary>Upgrades every company; logs the outcome.</summary>
    /// <param name="cancellationToken">Stops the start.</param>
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        if (services.GetService<IKernel>() is not PostgresKernel kernel)
        {
            return;
        }

        IReadOnlyList<SellerDetailsUpgradeRun> runs;
        try
        {
            var options = new SellerDetailsUpgradeHostOptions(LeftOut: company => LogLeftOut(logger, company.Value));
            runs = await SellerDetailsUpgradeHost.RunAllAsync(kernel, options, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (!cancellationToken.IsCancellationRequested)
        {
            LogFailed(logger, e);
            return;
        }

        foreach (var run in runs)
        {
            if (run.Result.Outcome == SellerDetailsUpgradeOutcome.Failed)
            {
                LogCompanyFailed(logger, run.Tenant.Value, run.Company.Value);
            }
            else if (run.Result.Outcome is SellerDetailsUpgradeOutcome.Copied or SellerDetailsUpgradeOutcome.Refused)
            {
                Report(run);
            }
        }
    }

    private void Report(SellerDetailsUpgradeRun run)
    {
        if (logger.IsEnabled(LogLevel.Information))
        {
            var leftOut = string.Join(", ", run.Result.LeftOutBankAccounts);
            var errors = string.Join(", ", run.Result.Errors.Select(e => e.Code + (e.Field is null ? string.Empty : " (" + e.Field + ")")));
            LogOutcome(logger, run.Result.Outcome, run.Tenant.Value, run.Company.Value, leftOut, errors);
        }
    }

    [LoggerMessage(EventId = 4811, Level = LogLevel.Information, Message = "Seller details upgrade: {Outcome} for tenant {Tenant} company {Company}; bank accounts left out: [{LeftOut}]; errors: [{Errors}]")]
    private static partial void LogOutcome(ILogger logger, SellerDetailsUpgradeOutcome outcome, Guid tenant, Guid company, string leftOut, string errors);

    [LoggerMessage(EventId = 4812, Level = LogLevel.Error, Message = "Seller details upgrade failed for tenant {Tenant} company {Company}; it cannot issue documents until a person sets its company details")]
    private static partial void LogCompanyFailed(ILogger logger, Guid tenant, Guid company);

    [LoggerMessage(EventId = 4813, Level = LogLevel.Error, Message = "Seller details upgrade could not list the companies; companies with a legacy seller cannot issue documents until their company details are set")]
    private static partial void LogFailed(ILogger logger, Exception exception);

    [LoggerMessage(EventId = 4822, Level = LogLevel.Warning, Message = "Seller details upgrade: nothing tells the tenant of company {Company}, so it is left out; with a legacy seller it cannot issue documents until its company details are set")]
    private static partial void LogLeftOut(ILogger logger, Guid company);
}

/// <summary>What <c>POST /attachments/content</c> answers: the content reference to name in <c>attachment.add</c>.</summary>
/// <param name="Sha256">The lowercase hex SHA-256 of the bytes.</param>
/// <param name="Length">Their length.</param>
/// <param name="MediaType">The media type decided from the bytes.</param>
/// <param name="FileName">The cleaned file name, ending with an extension of the media type.</param>
/// <param name="Duplicate">True when the company had these bytes already (HTTP 200); false when they were stored now (HTTP 201).</param>
public sealed record UploadedContent(
    string Sha256,
    long Length,
    string MediaType,
    [AgentVisible("the caller's own declared name, cleaned by AttachmentUploads.FileName; returned only to the caller that sent it")] string FileName,
    bool Duplicate);
