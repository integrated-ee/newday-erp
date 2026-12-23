using System.Collections.Concurrent;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NewDay.Contracts;
using NewDay.Host;
using NewDay.Host.Identity;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Platform;

namespace NewDay.Modules.Documents.Inbox;

/// <summary>What <c>POST /files</c> returns (spec section 5).</summary>
/// <param name="ItemId">The inbox item (new, or the existing one of a duplicate).</param>
/// <param name="ContentSha256">The file's SHA-256.</param>
/// <param name="Length">Its length.</param>
/// <param name="MediaType">The media type detected from its bytes.</param>
/// <param name="Kind">Its structural kind.</param>
/// <param name="Format">Its format code, or null.</param>
/// <param name="Duplicate">True when the company had this file already (HTTP 200); false for a new item (HTTP 201).</param>
public sealed record FileUploadResponse(Guid ItemId, string ContentSha256, long Length, string MediaType, string Kind, string? Format, bool Duplicate);

/// <summary>
/// The inbox's server edge (spec docs/specs/slice-4/inbound-channels.md sections 4 and 5; reached through
/// <see cref="IHostedModule"/>): the upload route <c>POST /files</c> (<c>files.upload</c>), the content download
/// <c>GET /inbox/{itemId}/content</c>, the inbox addresses, the local mail provider and, with a database, the hosted
/// mailbox poll. Reading files, storing them and talking to the provider happen here and in the worker, never in handlers.
/// </summary>
public static class InboxServer
{
    /// <summary>The operation name the upload route authorizes like a command (scope <c>inbox.write</c>).</summary>
    public const string UploadOperation = "files.upload";

    /// <summary>Configuration key of the local part's prefix of company addresses (default <c>invoices</c>).</summary>
    public const string LocalPrefixKey = "Inbox:LocalPrefix";

    /// <summary>Configuration key of the inbound mail domain (default <c>in.localhost</c>).</summary>
    public const string DomainKey = "Inbox:Domain";

    /// <summary>Configuration key of the time between mailbox polls (a <see cref="TimeSpan"/>; default 1 minute, at least 5 seconds, at most a day).</summary>
    public const string PollIntervalKey = "Inbox:PollInterval";

    /// <summary>The name of an upload whose own name leaves nothing usable.</summary>
    private const string UploadFallback = "upload";

    /// <summary>Registers the content store, classifiers, address settings, the local mail provider and, with a database, the mailbox poll.</summary>
    /// <param name="services">The services; the host's blob store is registered already.</param>
    /// <param name="context">The host context: configuration, installed modules and whether a database is configured.</param>
    internal static void AddServices(IServiceCollection services, HostedModuleContext context)
    {
        services.TryAddSingleton(sp => new ContentStore(sp.GetRequiredService<IBlobStore>()));
        services.TryAddSingleton(InboxClassifiers.Of(context.Modules));
        services.AddSingleton(new RouteOperation(UploadOperation));
        var defaults = new InboxAddressOptions();
        services.TryAddSingleton(new InboxAddressOptions(
            context.Configuration[LocalPrefixKey] is { Length: > 0 } prefix ? prefix : defaults.LocalPrefix,
            context.Configuration[DomainKey] is { Length: > 0 } domain ? domain : defaults.Domain));

        // Local first: messages delivered into the in-memory provider; a real EU provider replaces it in the composition root.
        services.TryAddSingleton<LocalInboundMailProvider>();
        services.TryAddSingleton<IInboundMailProvider>(sp => sp.GetRequiredService<LocalInboundMailProvider>());
        if (context.HasDatabase)
        {
            services.AddHostedService<InboxMailboxService>();
        }
    }

    /// <summary>Maps the inbox routes; the host's group requires a signed-in caller.</summary>
    /// <param name="routes">Where to map them.</param>
    internal static void MapRoutes(IEndpointRouteBuilder routes)
    {
        // Declared and mapped from its declaration, which checks files.upload before the handler (spec mcp-parity decision 5).
        routes.MapContract(InboxRoutes.UploadFile, (Delegate)UploadAsync).DisableAntiforgery();
        routes.MapGet("/inbox/{itemId}/content", (Delegate)ContentAsync).WithName("get_inbox_item_content");
    }

    /// <summary><c>POST /files</c>: one inbox item per uploaded file, recorded as the caller (spec IN30-IN35).</summary>
    private static async Task<IResult> UploadAsync(HttpContext http)
    {
        var (caller, refusal) = await ContractEndpoints.ReadCallerAsync(http).ConfigureAwait(false);
        if (caller is null)
        {
            return refusal!;
        }

        // files.upload was checked before the handler (MapContract, or the MCP tool before it read its arguments).
        var services = http.RequestServices;
        if (services.GetService<IKernel>() is not { } kernel)
        {
            return ContractEndpoints.Refusal(StatusCodes.Status503ServiceUnavailable, new TypedError(
                ContractErrorCodes.KernelUnavailable, "No kernel is configured on this server.", rule: "kernel-configured"));
        }

        // The caller's reason (the multipart field reason), checked once the form is read and before a slot is taken or
        // anything stored; an agent must give one, so it is never satisfied by the upload's own words (review of #368, PV97).
        string? reason = null;
        var (lease, failure, refused) = await MultipartUpload.ReadFileAsync(http, InboxLimits.MaxBytes, form =>
        {
            var (given, invalidReason) = ProvenanceEnvelope.ReadUploadReason(form[ProvenanceEnvelope.UploadReasonField].FirstOrDefault(), caller.Context.Actor);
            reason = given;
            return invalidReason is null ? null : ContractEndpoints.Refusal(StatusCodes.Status400BadRequest, invalidReason);
        }).ConfigureAwait(false);
        if (refused is not null)
        {
            return refused;
        }

        if (lease is null)
        {
            return MultipartUpload.Refusal(
                failure,
                noFile: () => FileRefusal(StatusCodes.Status400BadRequest, FileUploadErrors.NoFile, "Send the file as multipart/form-data in the field 'file'.", "file-present"),
                empty: () => FileRefusal(StatusCodes.Status400BadRequest, FileUploadErrors.Empty, "The file is empty.", "file-not-empty"),
                tooLarge: TooLarge);
        }

        // The slot (and the file's memory) is held until the bytes are stored and recorded.
        using var held = lease;
        var upload = lease.File;
        var bytes = upload.Bytes;

        // The declared type and the file name are the sender's claims: the type is decided from the bytes.
        if (InboundMediaTypes.Detect(bytes) is not { } mediaType)
        {
            return FileRefusal(
                StatusCodes.Status415UnsupportedMediaType,
                FileUploadErrors.TypeNotAllowed,
                "By its bytes the file is none of the types the inbox accepts: " + string.Join(", ", InboundMediaTypes.Allowed) + ".",
                "inbound-media-type");
        }

        var tenant = caller.Context.Tenant;
        var company = caller.Context.Company;
        var stored = await services.GetRequiredService<ContentStore>().PutAsync(tenant, company, bytes, http.RequestAborted).ConfigureAwait(false);
        var classification = services.GetRequiredService<InboxClassifiers>().Classify(bytes);
        var fileName = InboxFileNames.Clean(upload.FileName, UploadFallback);
        var time = services.GetService<TimeProvider>() ?? TimeProvider.System;
        var command = new ReceiveInboundFile(
            Guid.CreateVersion7(),
            InboundChannel.Upload,
            stored.Sha256,
            stored.Length,
            fileName,
            mediaType,
            time.GetUtcNow().ToUniversalTime(),
            classification.Kind,
            classification.Format);
        var context = caller.Context with
        {
            Provenance = new Provenance(
                reason ?? "File upload to the company inbox",
                [new SourceReference("file", stored.Sha256, "sha256:" + stored.Sha256, fileName)]),
            Scopes = services.GetService<ICommandAccess>() is null ? caller.Context.Scopes : [.. caller.Scopes.Order(StringComparer.Ordinal)],
        };
        var result = await kernel.ExecuteAsync(context, command, http.RequestAborted).ConfigureAwait(false);
        var itemId = InboxIds.Item(tenant, company, stored.Sha256);
        var duplicate = !result.Committed && result.Errors.Any(e => e.Code == InboxErrors.Duplicate);
        if (!duplicate && !(result.Committed && result.Succeeded))
        {
            return Results.Json(new ErrorResponse(result.Errors), ContractJson.Options, contentType: null, statusCode: StatusCodes.Status422UnprocessableEntity);
        }

        var response = new FileUploadResponse(itemId, stored.Sha256, stored.Length, mediaType, classification.Kind, classification.Format, duplicate);
        return Results.Json(response, ContractJson.Options, contentType: null, statusCode: duplicate ? StatusCodes.Status200OK : StatusCodes.Status201Created);
    }

    /// <summary>The channel as the content refusal names it: <c>mailbox</c>, <c>file-drop</c> or <c>upload</c>.</summary>
    private static string ChannelName(InboundChannel channel) => channel switch
    {
        InboundChannel.Mailbox => "mailbox",
        InboundChannel.FileDrop => "file-drop",
        _ => "upload",
    };

    /// <summary><c>GET /inbox/{itemId}/content</c>: the stored bytes of an inbox item of the caller's company, as a download.</summary>
    private static async Task<IResult> ContentAsync(HttpContext http, string itemId)
    {
        var (caller, refusal) = await ContractEndpoints.ReadCallerAsync(http).ConfigureAwait(false);
        if (caller is null)
        {
            return refusal!;
        }

        var services = http.RequestServices;
        var state = services.GetService<IStateStore>() ?? services.GetService<IKernel>() as IStateStore;
        if (!Guid.TryParse(itemId, out var id)
            || state is null
            || (await state.GetStateAsync(caller.Context.Tenant, InboxStreams.Item(caller.Context.Company, id), http.RequestAborted).ConfigureAwait(false))?.State is not InboxItemState item)
        {
            return NoItem(itemId);
        }

        // An inbox item's bytes came from outside: persons only (spec agent-redaction decision 9).
        if (ContractEndpoints.UntrustedContentRefusal(http, caller, ChannelName(item.Provenance.Channel), "itemId") is { } untrusted)
        {
            return untrusted;
        }

        byte[]? bytes;
        try
        {
            bytes = await services.GetRequiredService<ContentStore>().ReadAsync(caller.Context.Tenant, caller.Context.Company, item.ContentSha256, http.RequestAborted).ConfigureAwait(false);
        }
        catch (ContentIntegrityException e)
        {
            return ContractEndpoints.Refusal(StatusCodes.Status500InternalServerError, new TypedError("inbox.content-damaged", e.Message, "itemId", "content-integrity"));
        }

        if (bytes is null)
        {
            return NoItem(itemId);
        }

        // Bytes from outside: never run or sniffed by the browser, never shown inline.
        http.Response.Headers.ContentSecurityPolicy = "sandbox; default-src 'none'";
        http.Response.Headers.XContentTypeOptions = "nosniff";
        return Results.File(bytes, item.MediaType, item.FileName);
    }

    private static IResult TooLarge() => FileRefusal(
        StatusCodes.Status413PayloadTooLarge,
        FileUploadErrors.TooLarge,
        string.Create(System.Globalization.CultureInfo.InvariantCulture, $"The file is larger than {InboxLimits.MaxBytes} bytes (25 MiB)."),
        "file-size");

    private static IResult FileRefusal(int status, string code, string message, string rule) =>
        ContractEndpoints.Refusal(status, new TypedError(code, message, "file", rule));

    private static IResult NoItem(string itemId) =>
        ContractEndpoints.Refusal(StatusCodes.Status404NotFound, new TypedError(InboxErrors.ItemNotFound, $"This company has no inbox item '{itemId}'.", "itemId", "item-exists"));
}

/// <summary>
/// The hosted mailbox poll: every <see cref="InboxServer.PollIntervalKey"/>, for each tenant, assigns an address to every
/// company without one, then reads every stored address through the registered <see cref="IInboundMailProvider"/> with
/// an <see cref="InboundMailWorker"/> of that tenant. A failure is logged; the message stays listed and is read again.
/// </summary>
internal sealed partial class InboxMailboxService(IServiceProvider services, ILogger<InboxMailboxService> logger) : BackgroundService
{
    private readonly TimeSpan _every = PassInterval.Of(services.GetService<IConfiguration>(), InboxServer.PollIntervalKey, TimeSpan.FromMinutes(1), atLeast: TimeSpan.FromSeconds(5));

    private readonly ConcurrentDictionary<TenantId, InboundMailWorker> _workers = new();

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (services.GetService<IKernel>() is not PostgresKernel kernel)
        {
            return;
        }

        using var timer = new PeriodicTimer(_every);
        try
        {
            // The first poll waits one interval, so a starting server (migrations, seeds) is never polled half-ready.
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false))
            {
                try
                {
                    await PollAllAsync(kernel, stoppingToken).ConfigureAwait(false);
                }
                catch (Exception e) when (!stoppingToken.IsCancellationRequested)
                {
                    LogPollFailed(logger, "-", e);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Stopping.
        }
    }

    private async Task PollAllAsync(PostgresKernel kernel, CancellationToken cancellationToken)
    {
        // None while the identity store holds more than one tenant outside Development and Testing (#449).
        var tenants = await services.GetRequiredService<TenancyGuard>().TenantsToServeAsync("The inbox poll", cancellationToken).ConfigureAwait(false);

        var options = services.GetRequiredService<InboxAddressOptions>();
        foreach (var tenant in tenants.Select(t => new TenantId(t)))
        {
            var worker = _workers.GetOrAdd(tenant, t => new InboundMailWorker(
                kernel,
                services.GetRequiredService<ContentStore>(),
                services.GetRequiredService<IInboundMailProvider>(),
                services.GetRequiredService<InboxClassifiers>(),
                t,
                logger));

            // Every company gets its address once (stored, so a rename keeps it), then every stored address is read (IN53).
            // An archived company's mailbox is not read (spec company-archive CA42).
            await InboxMailboxes.AssignMissingAsync(kernel, kernel, tenant, options, cancellationToken).ConfigureAwait(false);
            var mailboxes = await InboxMailboxes.AllAsync(kernel, tenant, cancellationToken).ConfigureAwait(false);
            foreach (var mailbox in await CompanyArchive.LeaveArchivedOutAsync(kernel, tenant, mailboxes, m => new CompanyId(m.Company), cancellationToken).ConfigureAwait(false))
            {
                var id = new CompanyId(mailbox.Company);
                try
                {
                    var outcomes = await worker.PollAsync(id, mailbox.Address, cancellationToken).ConfigureAwait(false);
                    foreach (var outcome in outcomes)
                    {
                        Log(outcome);
                    }
                }
                catch (Exception e) when (!cancellationToken.IsCancellationRequested)
                {
                    LogPollFailed(logger, id.ToString(), e);
                }
            }
        }
    }

    /// <summary>Logs one outcome; the Message-ID is text from outside and is escaped.</summary>
    private void Log(InboxOutcome outcome)
    {
        if (!logger.IsEnabled(LogLevel.Information))
        {
            return;
        }

        var messageId = InboxLog.Escape(outcome.MessageId);
        var error = outcome.Errors is { Count: > 0 } errors ? errors[0].Code : null;
        LogOutcome(logger, outcome.Kind, messageId, outcome.ItemId, error);
    }

    [LoggerMessage(EventId = 5101, Level = LogLevel.Information, Message = "Inbox: {Kind} {MessageId} item {ItemId} {Error}")]
    private static partial void LogOutcome(ILogger logger, InboxOutcomeKind kind, string messageId, Guid? itemId, string? error);

    [LoggerMessage(EventId = 5102, Level = LogLevel.Error, Message = "Inbox: polling {Company} failed; it is tried again on the next tick")]
    private static partial void LogPollFailed(ILogger logger, string company, Exception exception);
}
