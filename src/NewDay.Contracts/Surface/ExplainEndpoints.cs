using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Kernel;
using KernelExplain = NewDay.Kernel.IExplainService;
using KernelExplainRequest = NewDay.Kernel.ExplainRequest;

namespace NewDay.Contracts;

/// <summary>
/// The thin REST surface of the kernel's read-side explain service (ADR 0002, audit and explain, §5):
/// <c>POST /explain</c> and <c>GET /history/{category}/{key}</c>. The web app's explain panel and
/// History tab use them. Free text that may come from outside (reasons, source labels) is returned only
/// to a person who asks for it, so an agent never receives it on its way to its next command (design rule 7).
/// </summary>
internal static class ExplainEndpoints
{
    internal static void Map(RouteGroupBuilder group)
    {
        group.MapPost(ContractEndpoints.ExplainPath, (Delegate)ExplainAsync).WithName("explain");

        // GET /history/{category}/{key} is a generic read route, mapped with the others from its declaration (ReadRoutes).
    }

    private static async Task<IResult> ExplainAsync(HttpContext http)
    {
        var cancellationToken = http.RequestAborted;
        if (await ContractEndpoints.CallerAsync(http).ConfigureAwait(false) is not { } caller)
        {
            return ContractEndpoints.Unauthenticated();
        }

        if (ReadRefusal(http, caller) is { } refusal)
        {
            return refusal;
        }

        if (!http.Request.HasJsonContentType())
        {
            return ContractEndpoints.UnsupportedMediaType();
        }

        KernelExplainRequest? request;
        try
        {
            request = await JsonSerializer.DeserializeAsync<KernelExplainRequest>(http.Request.Body, ContractJson.Options, cancellationToken).ConfigureAwait(false);
        }
        catch (JsonException e)
        {
            return Refused(StatusCodes.Status400BadRequest, CommandGateway.Invalid(
                $"The body does not match the explain request: {e.Message}", CommandGateway.FieldOf(e.Path), "schema"));
        }
        catch (NotSupportedException e)
        {
            // An abstract or unknown target type the serializer cannot create.
            return Refused(StatusCodes.Status400BadRequest, CommandGateway.Invalid($"The body does not match the explain request: {e.Message}", "target", "schema"));
        }
        catch (Exception e) when (e is ArgumentException or FormatException or InvalidOperationException)
        {
            // A value its record refuses while being read, e.g. a party with an empty kind.
            return Refused(StatusCodes.Status400BadRequest, CommandGateway.Invalid($"The body does not match the explain request: {e.Message}", "target", "schema"));
        }

        if (request?.Target is null)
        {
            return Refused(StatusCodes.Status400BadRequest, CommandGateway.Invalid("Name the target to explain.", "target", "target-required"));
        }

        if (ExplainServiceOf(http.RequestServices) is not { } service)
        {
            return Unavailable();
        }

        var freeText = FreeText(caller, request.IncludeFreeText);
        Explanation? explanation;
        try
        {
            explanation = await service.ExplainAsync(caller.Context, request with { IncludeFreeText = freeText }, cancellationToken).ConfigureAwait(false);
        }
        catch (ArgumentException e)
        {
            return Refused(StatusCodes.Status400BadRequest, CommandGateway.Invalid(e.Message, "target", "explain-request"));
        }

        if (explanation is null)
        {
            return Refused(StatusCodes.Status404NotFound, new TypedError(
                ContractErrorCodes.ExplainNotFound, "There is no such entry, line or document in this company.", "target", "target-exists"));
        }

        var stockBalances = await ExplainWire.StockBalancesAsync(service, caller.Context, explanation, cancellationToken).ConfigureAwait(false);
        return Results.Json(ExplainWire.From(explanation, freeText, stockBalances), ContractJson.Options);
    }

    internal static async Task<IResult> HistoryAsync(HttpContext http, string category, string key, string? includeFreeText)
    {
        var cancellationToken = http.RequestAborted;
        if (await ContractEndpoints.CallerAsync(http).ConfigureAwait(false) is not { } caller)
        {
            return ContractEndpoints.Unauthenticated();
        }

        if (ReadRefusal(http, caller) is { } refusal)
        {
            return refusal;
        }

        if (!bool.TryParse(includeFreeText ?? "false", out var requested))
        {
            return Refused(StatusCodes.Status400BadRequest, CommandGateway.Invalid("includeFreeText must be true or false.", "includeFreeText", "boolean"));
        }

        StreamId stream;
        try
        {
            stream = new StreamId(category, key);
        }
        catch (ArgumentException e)
        {
            return Refused(StatusCodes.Status400BadRequest, CommandGateway.Invalid(e.Message, "record", "stream-id"));
        }

        var policy = http.RequestServices.GetRequiredService<IReadAccessPolicy>();
        if (await policy.CheckHistoryAsync(caller, stream, cancellationToken).ConfigureAwait(false) is not null)
        {
            return NoSuchRecord();
        }

        if (HistoryOf(http.RequestServices) is not { } history)
        {
            return Unavailable();
        }

        var freeText = FreeText(caller, requested);
        var result = await history.GetHistoryAsync(caller.Context, new HistoryRequest(stream, freeText), cancellationToken).ConfigureAwait(false);
        if (policy.CheckContents(caller, stream, StatesOf(result)) is not null
            || !await InCompanyAsync(http.RequestServices, caller, result, cancellationToken).ConfigureAwait(false))
        {
            // Not found rather than forbidden: whether a record exists that the caller may not read, or another company's, is
            // not the caller's to know.
            return NoSuchRecord();
        }

        var catalog = http.RequestServices.GetService<ModuleCatalog>();
        return Results.Json(
            ExplainWire.From(OldRunErrors.Shown(result, caller, policy), freeText, redact: !caller.SeesUntrustedText, catalog is null ? null : catalog.CommandType),
            ContractJson.Options);
    }

    /// <summary>The one answer for a history the caller may not read and for one of a record that does not exist.</summary>
    private static IResult NoSuchRecord() =>
        Refused(StatusCodes.Status404NotFound, new TypedError(
            ContractErrorCodes.ExplainNotFound, "There is no such record in this company.", "record", "record-exists"));

    /// <summary>Every state a history shows, of every version.</summary>
    private static object[] StatesOf(RecordHistory history) =>
        [.. history.Changes.SelectMany(c => new[] { c.Before, c.After }).OfType<object>()];

    /// <summary>
    /// Streams and their history are per tenant (ADR 0002, audit and explain, §8), but a reader may see
    /// only its own company's records: a stream changed by a command of another company is refused.
    /// Commands without a company (tenant-level setup) and changes without a command (seeds) do not
    /// decide. Without the kernel's history the registered record history is trusted to scope itself.
    /// </summary>
    private static async Task<bool> InCompanyAsync(IServiceProvider services, Caller caller, RecordHistory history, CancellationToken cancellationToken)
    {
        var commandIds = history.Changes.Select(c => c.CommandId).Where(id => id != Guid.Empty).Distinct().ToArray();
        if (commandIds.Length == 0 || KernelHistoryOf(services) is not { } kernel)
        {
            return true;
        }

        var audits = await kernel.FindAuditAsync(caller.Context.Tenant, commandIds, cancellationToken).ConfigureAwait(false);
        var none = new CompanyId(Guid.Empty);
        return audits.All(a => a.Company == none || a.Company == caller.Context.Company);
    }

    /// <summary>
    /// Reads have no command for the command access policy to check, so the read policy decides whether
    /// the caller belongs to the company it names (otherwise any signed-in user could read another
    /// company's books by changing the company header).
    /// </summary>
    internal static IResult? ReadRefusal(HttpContext http, Caller caller)
    {
        if (http.RequestServices.GetRequiredService<IReadAccessPolicy>().CheckRead(caller) is not { } error)
        {
            return null;
        }

        var status = error.Code switch
        {
            AccessErrorCodes.Unauthenticated => StatusCodes.Status401Unauthorized,
            AccessErrorCodes.CompanyRequired => StatusCodes.Status400BadRequest,
            _ => StatusCodes.Status403Forbidden,
        };
        return Refused(status, error);
    }

    /// <summary>
    /// Free text only for a reader that sees untrusted text and asks for it (ADR 0002, audit and explain, §9; spec
    /// agent-redaction decision 6: a person on MCP no longer gets reasons and labels).
    /// </summary>
    private static bool FreeText(Caller caller, bool requested) => requested && caller.SeesUntrustedText;

    internal static KernelExplain? ExplainServiceOf(IServiceProvider services) =>
        services.GetService<KernelExplain>() ?? BuiltIn(services);

    private static IRecordHistory? HistoryOf(IServiceProvider services) =>
        services.GetService<IRecordHistory>() ?? BuiltIn(services);

    /// <summary>The kernel's explain service over the registered kernel, when that kernel keeps a history.</summary>
    private static ExplainService? BuiltIn(IServiceProvider services) =>
        KernelHistoryOf(services) is { } history ? new ExplainService(services.GetRequiredService<ModuleCatalog>(), history) : null;

    internal static IKernelHistory? KernelHistoryOf(IServiceProvider services) =>
        services.GetService<IKernelHistory>() ?? services.GetService<IKernel>() as IKernelHistory;

    private static IResult Unavailable() =>
        Refused(StatusCodes.Status503ServiceUnavailable, new TypedError(
            ContractErrorCodes.ExplainUnavailable, "Explain is not available on this server: no kernel with a history is configured.", rule: "explain-installed"));

    internal static IResult Refused(int status, TypedError error) =>
        Results.Json(new ErrorResponse([error]), ContractJson.Options, contentType: null, statusCode: status);
}
