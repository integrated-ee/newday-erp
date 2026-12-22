using System.Security.Cryptography;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Metadata;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Contracts;
using NewDay.Host;
using NewDay.Kernel;
using NewDay.Modules.Documents.Inbox;

namespace NewDay.Modules.Documents;

/// <summary>
/// The routes of the company's logo (spec docs/specs/invoice-logo-and-address.md decisions B5 and B10, #503):
/// <c>POST /documents/logo</c> checks and stores the uploaded bytes and runs <see cref="SetCompanyLogo"/>;
/// <c>GET /documents/logo</c> hands out the stored ones. The file is untrusted: its type and size come from its bytes, its
/// name is only a label in the provenance, and the bytes go back out as a download under one of two fixed names.
/// </summary>
internal static class CompanyLogoServer
{
    private const string DefaultReason = "Company logo upload";

    /// <summary>Maps the two routes from their declarations, which check the operation before the handler.</summary>
    /// <param name="routes">Where to map them.</param>
    internal static void MapRoutes(IEndpointRouteBuilder routes)
    {
        routes.MapContract(DocumentRoutes.LogoUpload, (Delegate)UploadAsync)
            .WithMetadata(new LogoSizeLimit())
            .DisableAntiforgery();
        routes.MapContract(DocumentRoutes.Logo, (Delegate)ContentAsync);
    }

    /// <summary>The request size limit of the upload: the largest logo and its framing.</summary>
    private sealed class LogoSizeLimit : IRequestSizeLimitMetadata
    {
        public long? MaxRequestBodySize => MultipartUpload.RequestLimit(CompanyLogoImages.MaxBytes);
    }

    private static async Task<IResult> UploadAsync(HttpContext http)
    {
        var (caller, refusal) = await ContractEndpoints.ReadCallerAsync(http).ConfigureAwait(false);
        if (caller is null)
        {
            return refusal!;
        }

        // Before the file is read: the command would refuse them too, but only after the bytes were stored.
        if (CompanyLogoHandlers.PersonRefusal(caller.Context.Actor) is { } notAPerson)
        {
            return ContractEndpoints.Refusal(StatusCodes.Status403Forbidden, notAPerson);
        }

        var services = http.RequestServices;
        if (services.GetService<IKernel>() is not { } kernel)
        {
            return ContractEndpoints.Refusal(StatusCodes.Status503ServiceUnavailable, new TypedError(
                ContractErrorCodes.KernelUnavailable, "No kernel is configured on this server.", rule: "kernel-configured"));
        }

        // Only true or false (or nothing) is taken, so a typo never changes the logo.
        var simulate = false;
        if (http.Request.Query.TryGetValue("simulate", out var values) && values.LastOrDefault() is var value && value != "false")
        {
            if (value != "true")
            {
                return ContractEndpoints.Refusal(StatusCodes.Status400BadRequest, new TypedError(
                    ContractErrorCodes.InvalidPayload, "simulate takes true or false.", "simulate", "upload-simulate-true-or-false"));
            }

            simulate = true;
        }

        string? reason = null;
        var (lease, failure, refused) = await MultipartUpload.ReadFileAsync(http, CompanyLogoImages.MaxBytes, form =>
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
                noFile: () => ContractEndpoints.Refusal(StatusCodes.Status400BadRequest, new TypedError(
                    DocumentErrors.LogoNoFile, "Send the image as multipart/form-data in the field 'file'.", "file", "file-present")),
                empty: () => ContractEndpoints.Refusal(StatusCodes.Status400BadRequest, new TypedError(DocumentErrors.LogoEmpty, "The file is empty.", "file", "file-not-empty")),
                tooLarge: () => ContractEndpoints.Refusal(StatusCodes.Status413PayloadTooLarge, CompanyLogoImages.TooLarge("file")));
        }

        // The slot (and the file's memory) is held until the bytes are stored and the command has run.
        using var held = lease;
        var bytes = lease.File.Bytes;
        var image = CompanyLogoImages.Check(bytes);
        if (image.Error is { } invalid)
        {
            return ContractEndpoints.Refusal(
                invalid.Code == DocumentErrors.LogoTypeNotAllowed ? StatusCodes.Status415UnsupportedMediaType : StatusCodes.Status422UnprocessableEntity,
                invalid);
        }

        var (tenant, company) = (caller.Context.Tenant, caller.Context.Company);
        var store = services.GetRequiredService<ContentStore>();
        var sha256 = simulate
            ? Convert.ToHexStringLower(SHA256.HashData(bytes))
            : (await store.StoreAsync(tenant, company, bytes, http.RequestAborted).ConfigureAwait(false)).Content.Sha256;

        // Storing leaves a blob of the same hash as it is, so a damaged copy would stay: read it back before it is named.
        if (await StoredAsync(store, tenant, company, sha256, http.RequestAborted).ConfigureAwait(false) is var (stored, damaged)
            && (damaged || (stored is null && !simulate)))
        {
            return ContractEndpoints.Refusal(StatusCodes.Status500InternalServerError, new TypedError(
                DocumentErrors.LogoContentDamaged, "The stored copy of this image is missing or damaged; the logo was not changed.", "file", "content-integrity"));
        }

        var context = caller.Context with
        {
            Provenance = new Provenance(
                reason ?? DefaultReason,
                [new SourceReference("file", sha256, "sha256:" + sha256, InboxFileNames.Clean(lease.File.FileName, "logo"))]),
            Scopes = services.GetService<ICommandAccess>() is null ? caller.Context.Scopes : [.. caller.Scopes.Order(StringComparer.Ordinal)],
        };

        // Every request is a new intent, so its command id is new: the same image after another one is a change again.
        var plan = CommandPlan.Of(new SetCompanyLogo(Guid.CreateVersion7(), sha256, bytes.Length, image.MediaType!, image.Width, image.Height));
        var result = simulate
            ? await kernel.SimulateAsync(context, plan, http.RequestAborted).ConfigureAwait(false)
            : await kernel.ExecuteAsync(context, plan, http.RequestAborted).ConfigureAwait(false);
        if (result.Policy is { Level: AutonomyLevel.ApprovalRequired, ApprovalId: { } approval } && result.Succeeded)
        {
            return Answer(changed: false, approval, simulate ? StatusCodes.Status200OK : StatusCodes.Status202Accepted);
        }

        return result.Succeeded && (simulate || result.Committed)
            ? Answer(result.Records.Count > 0, null, StatusCodes.Status200OK)
            : Results.Json(new ErrorResponse(result.Errors), ContractJson.Options, contentType: null, statusCode: StatusCodes.Status422UnprocessableEntity);

        IResult Answer(bool changed, Guid? approvalId, int status) => Results.Json(
            new CompanyLogoUploaded(sha256, bytes.Length, image.MediaType!, image.Width, image.Height, changed, approvalId),
            ContractJson.Options,
            contentType: null,
            statusCode: status);
    }

    private static async Task<IResult> ContentAsync(HttpContext http)
    {
        var (caller, refusal) = await ContractEndpoints.ReadCallerAsync(http).ConfigureAwait(false);
        if (caller is null)
        {
            return refusal!;
        }

        if (ContractEndpoints.UntrustedContentRefusal(http, caller, "upload") is { } untrusted)
        {
            return untrusted;
        }

        var services = http.RequestServices;
        var (tenant, company) = (caller.Context.Tenant, caller.Context.Company);
        var state = services.GetService<IStateStore>() ?? services.GetService<IKernel>() as IStateStore;
        var record = state is null ? null : await state.GetStateAsync(tenant, DocumentStreams.CompanyLogo(company), http.RequestAborted).ConfigureAwait(false);
        if ((record?.State as CompanyLogoState)?.Logo is not { } logo)
        {
            return ContractEndpoints.Refusal(StatusCodes.Status404NotFound, new TypedError(DocumentErrors.LogoNotSet, "The company has no logo.", rule: "logo-set"));
        }

        var (bytes, _) = await StoredAsync(services.GetRequiredService<ContentStore>(), tenant, company, logo.Sha256, http.RequestAborted).ConfigureAwait(false);
        if (bytes is null)
        {
            return ContractEndpoints.Refusal(StatusCodes.Status500InternalServerError, new TypedError(
                DocumentErrors.LogoContentDamaged, "The stored bytes of the logo are missing or damaged.", rule: "content-integrity"));
        }

        DocumentsServer.SafeDownload(http.Response);
        var (mediaType, name) = logo.MediaType == CompanyLogoImages.Jpeg ? (CompanyLogoImages.Jpeg, "logo.jpg") : (CompanyLogoImages.Png, "logo.png");
        return Results.File(bytes, mediaType, name);
    }

    /// <summary>The company's stored bytes, or null when there are none or they do not match their hash (<c>Damaged</c>).</summary>
    private static async Task<(byte[]? Bytes, bool Damaged)> StoredAsync(ContentStore store, TenantId tenant, CompanyId company, string sha256, CancellationToken cancellationToken)
    {
        try
        {
            return (await store.ReadAsync(tenant, company, sha256, cancellationToken).ConfigureAwait(false), false);
        }
        catch (ContentIntegrityException)
        {
            return (null, true);
        }
    }
}
