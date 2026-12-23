namespace NewDay.Kernel;

/// <summary>Asks whether a person is a member of a company (slot <see cref="KernelSlots.CompanyMember"/>).</summary>
/// <param name="Company">The company.</param>
/// <param name="PersonId">The person, as an actor id (<see cref="Actor.Id"/>).</param>
public sealed record CompanyMemberRequest(CompanyId Company, string PersonId);

/// <summary>The status of a membership.</summary>
public enum MembershipStatus
{
    /// <summary>The person is a member now.</summary>
    Active,

    /// <summary>The membership was revoked.</summary>
    Revoked,
}

/// <summary>A person's membership of a company, as the identity behind the host knows it.</summary>
/// <param name="PersonId">The person, as an actor id.</param>
/// <param name="Status">Active or revoked.</param>
public sealed record CompanyMembership(string PersonId, MembershipStatus Status);

/// <summary>
/// Provider slots the kernel declares for seams that modules need but no module owns: the host (or a test) fills them,
/// so a module can ask without referencing the host. Those of <see cref="HostSlots"/> are closed for every other module.
/// </summary>
public static partial class KernelSlots
{
    /// <summary>
    /// The person picker's lookup entity (<c>person</c>): the company's members, id = the person's actor id. The host's
    /// identity module registers it; a command field of person ids names it with <see cref="ReferenceAttribute"/>.
    /// </summary>
    public const string PersonLookup = "person";

    /// <summary>
    /// A person's membership of a company: chained, starting from null (not a member). The host answers from its identity
    /// records, read with a version read so a revocation racing a command reruns it; the in-memory kernel of a test
    /// registers a provider over a fixed member list. Used by inventory counts (docs/specs/inventory.md, "Membership, a
    /// kernel seam"). A later provider keeps that a membership is revoked (docs/specs/slice-4/period-close.md erratum #909).
    /// </summary>
    public static readonly ProviderSlot<CompanyMemberRequest, CompanyMembership?> CompanyMember =
        ProviderSlot.Chained<CompanyMemberRequest, CompanyMembership?>(
            "company.member",
            _ => null,
            keeps: member => member!.Status == MembershipStatus.Revoked ? [new KeptAnswer($"revoked membership of {member.PersonId}")] : []);
}
