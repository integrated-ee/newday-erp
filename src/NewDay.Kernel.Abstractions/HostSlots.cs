namespace NewDay.Kernel;

/// <summary>
/// A module that is part of the host: only such a module may fill a slot of <see cref="HostSlots"/>. It marks trust in code that runs
/// in the server's own process; it does not stop hostile .NET code, which could implement it too. That no other module of the product
/// takes it is kept by the architecture test (<c>HostSlotTests</c>), and a partner's extension is stopped by the manifest rule
/// <c>slot-host-only</c>.
/// </summary>
public interface IHostModule : IModule;

/// <summary>
/// The provider slots that belong to the host (docs/specs/inventory.md, "Membership, a kernel seam", erratum #945): who a person is and
/// what they may do is what the host knows, not a rule that another module may answer differently. The catalog refuses a provider, a
/// refinement, a rule provider and a rule declaration from any module that is not an <see cref="IHostModule"/>, and an extension that names such a slot is not installed.
/// </summary>
public static class HostSlots
{
    /// <summary>What the refusals of an extension name as the broken rule.</summary>
    public const string Rule = "slot-host-only";

    /// <summary>The names of the slots, in order.</summary>
    public static IReadOnlyList<string> Names { get; } = [KernelSlots.CompanyMember.Name];

    /// <summary>True when only the host fills the slot.</summary>
    /// <param name="slot">The slot's name.</param>
    public static bool Contains(string slot) => Names.Contains(slot, StringComparer.Ordinal);
}
