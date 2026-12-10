using NewDay.Kernel;

namespace NewDay.Modules.Manufacturing.Tests.ReservationRules;

/// <summary>
/// RESERVATION RULE PENDING MEMBERS (test-first, #549). docs/specs/reservation-due-date-numbering-rules.md adds members to
/// Manufacturing types that already exist: the slot <c>ManufacturingSlots.ReserveMaterial</c> (Model §1) and the event
/// member <c>ProductionMaterialReserved.Rule</c> (decision 11, an init property, default null). A test project cannot add
/// them, so the tests reach them through these helpers. Each body throws until the member exists. THE IMPLEMENTATION
/// REPLACES EACH BODY WITH THE EXPRESSION IN ITS COMMENT and changes nothing else in the tests.
/// </summary>
public static class PendingReservation
{
    /// <summary>The slot name.</summary>
    public const string SlotName = "manufacturing.reserve-material";

    /// <summary>Manufacturing's named provider (decision 12).</summary>
    public const string ReserveNone = "manufacturing.reserve-none";

    private static NotImplementedException Pending(string member) => new($"Reservation rule pending member: {member} (#549).");

    /// <summary><c>ManufacturingSlots.ReserveMaterial</c></summary>
    public static ProviderSlot<ReserveMaterialRequest, ReserveMaterialResult> Slot => ManufacturingSlots.ReserveMaterial;

    /// <summary><c>reserved.Rule</c></summary>
    public static string? RuleOf(ProductionMaterialReserved reserved) => reserved.Rule;
}
