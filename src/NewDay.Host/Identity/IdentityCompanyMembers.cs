using NewDay.Kernel;

namespace NewDay.Host.Identity;

/// <summary>
/// Answers <see cref="KernelSlots.CompanyMember"/> from the identity records (docs/specs/inventory.md, "Membership, a
/// kernel seam"): a person is an active member of a company when their membership of the tenant is active and one of
/// their roles applies to the company (a role whose company list is null applies to every company). A revoked membership is
/// <see cref="Kernel.MembershipStatus.Revoked"/>. The answer carries the canonical id (<c>Guid.ToString("D")</c>). Anyone else (an id that is not a person id, a person the tenant does not
/// know, another tenant's record, or a member with no role here) falls through to the previous provider. The membership
/// is read with a version read (<c>Get</c>), so a revocation racing a command reruns that command.
/// </summary>
internal sealed class IdentityCompanyMembers : IChainedProvider<CompanyMemberRequest, CompanyMembership?>
{
    public CompanyMembership? Provide(CompanyMemberRequest request, CompanyMembership? previous, IReadContext reads)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(reads);
        if (!Guid.TryParse(request.PersonId, out var personId))
        {
            return previous;
        }

        var stream = IdentityStreams.Membership(personId);
        if (reads.Get<MembershipState>(stream) is not { } membership || IdentityHandlers.Foreign(reads, stream))
        {
            return previous;
        }

        if (membership.Status == MemberStatus.Revoked)
        {
            return new CompanyMembership(personId.ToString("D"), Kernel.MembershipStatus.Revoked);
        }

        return Covers(membership, request.Company.Value) ? new CompanyMembership(personId.ToString("D"), Kernel.MembershipStatus.Active) : previous;
    }

    /// <summary>True when one of the member's roles applies to the company; only a role without a company list (null) applies to every company.</summary>
    internal static bool Covers(MembershipState membership, Guid company) =>
        membership.Roles.Any(r => r.Companies is null || r.Companies.Contains(company));
}
