using NewDay.Kernel;

namespace NewDay.Host.Identity;

/// <summary>
/// Sets the invite link key hash of a pending invitation, replacing any earlier one so the older link stops working
/// (#264, spec <c>docs/specs/platform-hooks-invites.md</c> Q7–Q13). Issued only by the link endpoint
/// (<see cref="IdentityPaths.InvitationLink"/>), which makes the key, shows it once and passes only its hash; REST and
/// MCP refuse it (<see cref="AccessErrorCodes.InternalCommand"/>). The issuer must hold every role of the invitation
/// (grant ceiling).
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="InvitationId">The invitation; must be pending.</param>
/// <param name="LinkKeyHash">The new key's hash (<see cref="InviteLinkKeys.Hash"/>).</param>
/// <param name="IssuedOn">Today (UTC), from the endpoint's clock; not after the invitation's expiry.</param>
[ContractName("identity.issue-invitation-link")]
[InternalCommand]
[Label("en", "Create invite link")]
[Label("et", "Loo kutselink")]
public sealed record IssueInvitationLink(
    Guid CommandId,
    [Label("en", "Invitation"), Label("et", "Kutse")] Guid InvitationId,
    [Label("en", "Invite link key hash"), Label("et", "Kutselingi võtme räsi")] string LinkKeyHash,
    [Label("en", "Issued on"), Label("et", "Väljastatud")] DateOnly IssuedOn) : Command(CommandId);

/// <summary>The body of <c>POST /api/identity/invitations/{invitationId}/link</c>.</summary>
/// <param name="CommandId">The idempotency key of the <see cref="IssueInvitationLink"/> it runs.</param>
public sealed record InvitationLinkRequest(Guid CommandId);

/// <summary>The answer of <c>POST /api/identity/invitations/{invitationId}/link</c>: the only place the key is ever shown.</summary>
/// <param name="InvitationId">The invitation.</param>
/// <param name="Link">The invite link: <c>{issuer}account/invitation?tenant={slug}&amp;id={invitationId}&amp;key={key}</c>.</param>
/// <param name="ExpiresOn">The last day the invitation can be accepted.</param>
public sealed record InvitationLink(Guid InvitationId, string Link, DateOnly ExpiresOn);
