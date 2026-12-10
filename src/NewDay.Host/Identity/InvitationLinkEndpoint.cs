using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Contracts;
using NewDay.Kernel;
using OpenIddict.Abstractions;
using OpenIddict.Validation.AspNetCore;

namespace NewDay.Host.Identity;

/// <summary>
/// <c>POST /api/identity/invitations/{invitationId}/link</c> (#264, spec <c>docs/specs/platform-hooks-invites.md</c>
/// Q15–Q20): makes an invite link key from the CSPRNG here at the edge (never in a handler), issues
/// <see cref="IssueInvitationLink"/> with only its hash, and shows the key once, in this answer. The key is in no
/// record, audit record or log message (the host's log redaction covers the link's later requests). Only a person's
/// token issued to the web app (<see cref="DevTenant.WebClientId"/>) may fetch one (#284, Q23–Q26).
/// </summary>
internal static class InvitationLinkEndpoint
{
    private const string CommandName = "identity.issue-invitation-link";

    /// <summary>
    /// The endpoint's contract, which <see cref="IdentityModule"/> declares so the generated OpenAPI describes it from
    /// <see cref="InvitationLinkRequest"/> and <see cref="InvitationLink"/> (#285, Q27–Q28).
    /// </summary>
    internal static readonly EndpointContract Contract = new(
        "POST",
        IdentityPaths.InvitationLink,
        "create_invitation_link",
        "Create an invite link",
        "Creates (or replaces) the invite link of a pending invitation and shows its key once, in this answer; the server "
            + "keeps only the key's hash, so the link cannot be shown again. Only a person signed in to the New Day web app "
            + "with identity.admin may create one. The answer is sent with Cache-Control: no-store.",
        typeof(InvitationLinkRequest),
        typeof(InvitationLink),
        "The invite link and the last day it can be accepted.",
        [new EndpointParameter("invitationId", typeof(Guid), "The pending invitation.")],
        [
            new EndpointRefusal(
                StatusCodes.Status400BadRequest,
                $"The request is not valid ({ContractErrorCodes.InvalidPayload}): invitationId is not a UUID; the body is not "
                    + "InvitationLinkRequest (an unknown member, rule schema); or commandId is empty or a reserved version 8 UUID "
                    + $"({KernelErrorCodes.ReservedId})."),
            new EndpointRefusal(
                StatusCodes.Status401Unauthorized,
                $"Not signed in ({AccessErrorCodes.Unauthenticated}); the answer carries a WWW-Authenticate: Bearer challenge."),
            new EndpointRefusal(
                StatusCodes.Status403Forbidden,
                "The caller may not create invite links: no identity.admin scope, membership or role (auth.missing-scope, "
                    + $"auth.no-membership, auth.not-permitted); an agent ({IdentityErrors.LinkNeedsPerson}); or a person's token "
                    + $"from a client other than the web app ({IdentityErrors.LinkNeedsWebApp})."),
            new EndpointRefusal(
                StatusCodes.Status409Conflict,
                $"This commandId made a link already and its key was shown once ({IdentityErrors.LinkAlreadyIssued}); ask again with a new commandId."),
            new EndpointRefusal(
                StatusCodes.Status422UnprocessableEntity,
                $"The command was refused, e.g. no such invitation ({IdentityErrors.InvitationNotFound}), not pending "
                    + $"({IdentityErrors.InvitationNotPending}), expired ({IdentityErrors.InvitationExpired}) or granting more "
                    + $"than the caller holds ({IdentityErrors.GrantExceedsOwn})."),
            new EndpointRefusal(
                StatusCodes.Status503ServiceUnavailable,
                $"The server has no kernel or identity store ({ContractErrorCodes.KernelUnavailable}, rule kernel-configured)."),
        ]);

    /// <summary>
    /// Maps the route from <see cref="Contract"/> (Q38). The handler authenticates the bearer token itself, so a missing
    /// one gets the typed 401 the contract declares, with the challenge (Q36).
    /// </summary>
    public static void Map(WebApplication app) =>
        // Opts out of MapContract's authorization: IssueAsync authenticates the bearer token itself and answers the
        // typed 401 (ErrorResponse plus the Bearer challenge) its contract declares, which the policy's bare challenge would not.
        app.MapContract(Contract, (Delegate)IssueAsync, authenticatesItself: true);

    private static async Task<IResult> IssueAsync(HttpContext http, string invitationId)
    {
        var services = http.RequestServices;
        var cancellationToken = http.RequestAborted;
        if (services.GetService<ICommandAccess>() is not { } access || services.GetService<IKernel>() is not { } kernel)
        {
            return ContractEndpoints.Refusal(StatusCodes.Status503ServiceUnavailable, new TypedError(
                ContractErrorCodes.KernelUnavailable, "Invite links need the identity store and the kernel.", rule: "kernel-configured"));
        }

        var authentication = await http.AuthenticateAsync(OpenIddictValidationAspNetCoreDefaults.AuthenticationScheme).ConfigureAwait(false);
        if (!authentication.Succeeded)
        {
            return new Unauthenticated(new TypedError(
                AccessErrorCodes.Unauthenticated, "A valid bearer access token is required.", null, "authenticated"));
        }

        // The scope (identity.admin), an active membership and a role that allows the command, as for any command.
        var user = authentication.Principal;
        var decision = await access.AuthorizeAsync(user, CommandName, company: null, cancellationToken).ConfigureAwait(false);
        if (!decision.Allowed)
        {
            return decision.Denial switch
            {
                AccessDenial.Unauthenticated => new Unauthenticated(decision.Error!),
                AccessDenial.Invalid => ContractEndpoints.Refusal(StatusCodes.Status400BadRequest, decision.Error!),
                _ => ContractEndpoints.Refusal(StatusCodes.Status403Forbidden, decision.Error!),
            };
        }

        // A link is a bearer credential: agents never hold one (spec open question 9).
        var context = decision.Context!;
        if (context.Actor.Kind != ActorKind.Person)
        {
            return ContractEndpoints.Refusal(StatusCodes.Status403Forbidden, new TypedError(
                IdentityErrors.LinkNeedsPerson, "Only a signed-in person may create an invite link; an agent cannot.", null, "link-needs-person"));
        }

        // Only the first-party web app shows a bearer link (#284, spec open questions 22 and 24): the client New Day's
        // token service issued this token to, as /api/identity/me reports it; never the upstream provider's (Entra's) app.
        if (!string.Equals(ClientIdOf(user), DevTenant.WebClientId, StringComparison.Ordinal))
        {
            return ContractEndpoints.Refusal(StatusCodes.Status403Forbidden, new TypedError(
                IdentityErrors.LinkNeedsWebApp, "Invite links can only be created in the New Day web app.", null, "link-needs-web-app"));
        }

        // A malformed id is a typed 400, not a 404 from a route constraint (Q36).
        if (!Guid.TryParse(invitationId, out var invitation))
        {
            return ContractEndpoints.Refusal(StatusCodes.Status400BadRequest, new TypedError(
                ContractErrorCodes.InvalidPayload, $"'{invitationId}' is not an invitation id (a UUID).", "invitationId", "uuid"));
        }

        // The body is the declared InvitationLinkRequest, read like a command's input (Q35).
        var (request, invalid) = await ReadRequestAsync(http).ConfigureAwait(false);
        if (request is null || (invalid ??= CommandReader.CommandIdError(request.CommandId)) is not null)
        {
            return ContractEndpoints.Refusal(StatusCodes.Status400BadRequest, invalid!);
        }

        var commandId = request.CommandId;

        var key = InviteLinkKeys.NewKey();
        var today = DateOnly.FromDateTime(services.GetRequiredService<TimeProvider>().GetUtcNow().UtcDateTime);
        var command = new IssueInvitationLink(commandId, invitation, InviteLinkKeys.Hash(key), today);
        var result = await kernel.ExecuteAsync(context, command, cancellationToken).ConfigureAwait(false);

        // The server keeps no key, so a retried request cannot show the first link again.
        if (result.Duplicate || result.Errors.Any(e => e.Code == KernelErrorCodes.CommandIdReused))
        {
            return ContractEndpoints.Refusal(StatusCodes.Status409Conflict, new TypedError(
                IdentityErrors.LinkAlreadyIssued,
                "This request made a link already, and its key was shown once. Ask again with a new commandId for a new link (it replaces the first).",
                "commandId",
                "link-shown-once"));
        }

        if (!result.Succeeded)
        {
            return Results.Json(new ErrorResponse(result.Errors), ContractJson.Options, contentType: null, statusCode: StatusCodes.Status422UnprocessableEntity);
        }

        var issued = result.Records.Select(r => r.State).OfType<InvitationState>().Single();
        var tenant = await services.GetRequiredService<IdentityDirectory>().TenantAsync(context.Tenant.Value, cancellationToken).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"Tenant {context.Tenant.Value:D} of a signed-in person is not in the identity store.");
        var issuer = services.GetRequiredService<IdentityRuntime>().Issuer?.AbsoluteUri ?? $"{http.Request.Scheme}://{http.Request.Host}{http.Request.PathBase}/";
        var link = string.Create(
            CultureInfo.InvariantCulture,
            $"{issuer}{IdentityPaths.Invitation.TrimStart('/')}?tenant={Uri.EscapeDataString(tenant.Slug)}&id={invitation:D}&key={key}");

        http.Response.Headers.CacheControl = "no-store";
        http.Response.Headers.Pragma = "no-cache";
        return Results.Json(new InvitationLink(invitation, link, issued.ExpiresOn), ContractJson.Options);
    }

    /// <summary>The OAuth client the access token was issued to (its <c>client_id</c>, else its presenter), or null.</summary>
    private static string? ClientIdOf(ClaimsPrincipal user) =>
        user.GetClaim(OpenIddictConstants.Claims.ClientId) ?? user.GetPresenters().FirstOrDefault();

    /// <summary>The body as <see cref="InvitationLinkRequest"/>, or the typed refusal.</summary>
    private static async Task<(InvitationLinkRequest? Request, TypedError? Error)> ReadRequestAsync(HttpContext http)
    {
        JsonDocument body;
        try
        {
            body = await JsonDocument.ParseAsync(http.Request.Body, cancellationToken: http.RequestAborted).ConfigureAwait(false);
        }
        catch (JsonException)
        {
            return (null, new TypedError(ContractErrorCodes.InvalidPayload, "The body is not valid JSON.", null, "json"));
        }

        using (body)
        {
            return CommandReader.ReadBody<InvitationLinkRequest>(body.RootElement);
        }
    }

    /// <summary>401 with the bearer challenge and an <see cref="ErrorResponse"/> body, as the command surface answers.</summary>
    private sealed class Unauthenticated(TypedError error) : IResult
    {
        public async Task ExecuteAsync(HttpContext httpContext)
        {
            await httpContext.ChallengeAsync(OpenIddictValidationAspNetCoreDefaults.AuthenticationScheme).ConfigureAwait(false);
            if (!httpContext.Response.HasStarted)
            {
                httpContext.Response.StatusCode = StatusCodes.Status401Unauthorized;
                await httpContext.Response.WriteAsJsonAsync(new ErrorResponse([error]), ContractJson.Options, httpContext.RequestAborted).ConfigureAwait(false);
            }
        }
    }
}
