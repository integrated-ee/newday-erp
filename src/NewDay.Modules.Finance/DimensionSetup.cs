using NewDay.Kernel;

namespace NewDay.Modules.Finance;

/// <summary>Creates a dimension, e.g. <c>DEPARTMENT</c> or <c>PROJECT</c>.</summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="Code">1–20 characters: uppercase letters, digits, '.', '-' or '_'; unique per company.</param>
/// <param name="Name">The display name; required.</param>
[ContractName("dimension.create")]
[Keywords("en", "new dimension")]
[Keywords("et", "uus dimensioon")]
[Label("en", "Create dimension")]
[Label("et", "Loo dimensioon")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record CreateDimension(
    Guid CommandId,
    [Label("en", "Code"), Label("et", "Kood")] string Code,
    [Label("en", "Name"), Label("et", "Nimi")] string Name) : Command(CommandId);

/// <summary>Creates a value of a dimension, e.g. <c>SALES</c> in <c>DEPARTMENT</c>.</summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="DimensionCode">The dimension; must exist.</param>
/// <param name="Code">1–20 characters: uppercase letters, digits, '.', '-' or '_'; unique within the dimension.</param>
/// <param name="Name">The display name; required.</param>
[ContractName("dimension.create-value")]
[Label("en", "Create dimension value")]
[Label("et", "Loo dimensiooni väärtus")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record CreateDimensionValue(
    Guid CommandId,
    [Label("en", "Dimension"), Label("et", "Dimensioon")] string DimensionCode,
    [Label("en", "Code"), Label("et", "Kood")] string Code,
    [Label("en", "Name"), Label("et", "Nimi")] string Name) : Command(CommandId);

/// <summary>
/// Chooses which dimensions fill the four global dimension slots of the journal (fast to filter and
/// total). Each slot holds a dimension code or null; one dimension fills at most one slot. Replaces
/// the previous choice.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="Global1">Dimension of slot 1, or null.</param>
/// <param name="Global2">Dimension of slot 2, or null.</param>
/// <param name="Global3">Dimension of slot 3, or null.</param>
/// <param name="Global4">Dimension of slot 4, or null.</param>
[ContractName("dimension.set-global")]
[RequiresReason]
[Label("en", "Set global dimensions")]
[Label("et", "Määra globaalsed dimensioonid")]
public sealed record SetGlobalDimensions(
    Guid CommandId,
    [Label("en", "Global dimension 1"), Label("et", "Globaalne dimensioon 1")] string? Global1,
    [Label("en", "Global dimension 2"), Label("et", "Globaalne dimensioon 2")] string? Global2,
    [Label("en", "Global dimension 3"), Label("et", "Globaalne dimensioon 3")] string? Global3,
    [Label("en", "Global dimension 4"), Label("et", "Globaalne dimensioon 4")] string? Global4) : Command(CommandId);

/// <summary>A dimension was created.</summary>
/// <param name="Code">The dimension code.</param>
/// <param name="Name">The display name.</param>
[ContractName("dimension.created")]
[Label("et", "Dimensioon loodud")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record DimensionCreated(
    [Label("en", "Code"), Label("et", "Kood")] string Code,
    [Label("en", "Name"), Label("et", "Nimi")] string Name) : Event;

/// <summary>A dimension value was created.</summary>
/// <param name="DimensionCode">The dimension.</param>
/// <param name="Code">The value code.</param>
/// <param name="Name">The display name.</param>
[ContractName("dimension.value-created")]
[Label("et", "Dimensiooni väärtus loodud")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record DimensionValueCreated(
    [Label("en", "Dimension"), Label("et", "Dimensioon")] string DimensionCode,
    [Label("en", "Code"), Label("et", "Kood")] string Code,
    [Label("en", "Name"), Label("et", "Nimi")] string Name) : Event;

/// <summary>The global dimension slots were set.</summary>
/// <param name="Global1">Dimension of slot 1, or null.</param>
/// <param name="Global2">Dimension of slot 2, or null.</param>
/// <param name="Global3">Dimension of slot 3, or null.</param>
/// <param name="Global4">Dimension of slot 4, or null.</param>
[ContractName("dimension.global-set")]
[Label("et", "Globaalsed dimensioonid määratud")]
public sealed record GlobalDimensionsSet(
    [Label("en", "Global dimension 1"), Label("et", "Globaalne dimensioon 1")] string? Global1,
    [Label("en", "Global dimension 2"), Label("et", "Globaalne dimensioon 2")] string? Global2,
    [Label("en", "Global dimension 3"), Label("et", "Globaalne dimensioon 3")] string? Global3,
    [Label("en", "Global dimension 4"), Label("et", "Globaalne dimensioon 4")] string? Global4) : Event;

/// <summary>A dimension set was used for the first time; records which values its id stands for.</summary>
/// <param name="DimensionSetId">The set id (<see cref="DimensionSets.IdOf"/>).</param>
/// <param name="Values">The values, ordered by dimension code (ordinal).</param>
[ContractName("dimension.set-registered")]
[Label("et", "Dimensioonide kombinatsioon registreeritud")]
public sealed record DimensionSetRegistered(
    [Label("en", "Dimension set"), Label("et", "Dimensioonide kombinatsioon")] long DimensionSetId,
    [Label("en", "Values"), Label("et", "Väärtused")] IReadOnlyList<DimensionValueRef> Values) : Event;

/// <summary>One dimension value on a line: which dimension and which of its values.</summary>
/// <param name="Dimension">The dimension code.</param>
/// <param name="Value">The value code.</param>
public sealed record DimensionValueRef(
    [Label("en", "Dimension"), Label("et", "Dimensioon")] string Dimension,
    [Label("en", "Value"), Label("et", "Väärtus")] string Value);

/// <summary>The state of a dimension.</summary>
/// <param name="Code">The dimension code.</param>
/// <param name="Name">The display name.</param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record DimensionState(string Code, string Name);

/// <summary>The state of a dimension value.</summary>
/// <param name="DimensionCode">The dimension.</param>
/// <param name="Code">The value code.</param>
/// <param name="Name">The display name.</param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record DimensionValueState(string DimensionCode, string Code, string Name);

/// <summary>Which dimensions fill the four global dimension slots.</summary>
/// <param name="Global1">Dimension of slot 1, or null.</param>
/// <param name="Global2">Dimension of slot 2, or null.</param>
/// <param name="Global3">Dimension of slot 3, or null.</param>
/// <param name="Global4">Dimension of slot 4, or null.</param>
public sealed record GlobalDimensionsState(string? Global1, string? Global2, string? Global3, string? Global4);

/// <summary>The state of a registered dimension set.</summary>
/// <param name="DimensionSetId">The set id.</param>
/// <param name="Values">The values, ordered by dimension code (ordinal).</param>
public sealed record DimensionSetState(long DimensionSetId, IReadOnlyList<DimensionValueRef> Values);

/// <summary>
/// The dimensions of a journal line resolved from the values a document line carries: the
/// kernel's <see cref="Dimensions"/> (global slots filled, set id) plus, when the set is new, the
/// event that registers it. A posting handler adds <see cref="Registration"/> to its decision.
/// </summary>
/// <param name="Dimensions">The line dimensions; null when <see cref="Errors"/> is not empty.</param>
/// <param name="Registration">The event registering a set used for the first time, or null.</param>
/// <param name="Errors">Unknown dimensions or values, a dimension given twice; empty when resolved.</param>
public sealed record DimensionResolution(Dimensions? Dimensions, EmittedEvent? Registration, IReadOnlyList<TypedError> Errors)
{
    /// <summary>True when the dimensions resolved without errors.</summary>
    public bool Succeeded => Errors.Count == 0;
}
