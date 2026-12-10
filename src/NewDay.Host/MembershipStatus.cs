namespace NewDay.Host;

/// <summary>
/// Membership status of a person's access to one tenant in the identity store (<see cref="Identity.MembershipRecord"/>).
/// It lives in <c>NewDay.Host</c>, not <c>NewDay.Host.Identity</c>, so code under <c>NewDay.Host</c> that imports both
/// <c>NewDay.Host.Identity</c> and <c>NewDay.Kernel</c> still finds this one first: the kernel has its own
/// <see cref="Kernel.MembershipStatus"/> (a company membership, <see cref="Kernel.KernelSlots.CompanyMember"/>).
/// </summary>
public enum MembershipStatus
{
    /// <summary>The person may work in the tenant.</summary>
    Active,

    /// <summary>Temporarily blocked.</summary>
    Suspended,

    /// <summary>Ended.</summary>
    Revoked,
}
