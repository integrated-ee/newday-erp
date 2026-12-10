using NewDay.Kernel;

namespace NewDay.Modules.Finance;

/// <summary>Handlers and projections of dimensions, dimension values, global slots and dimension sets.</summary>
internal static class DimensionHandlers
{
    public static Decision Create(CreateDimension c, IReadContext reads)
    {
        if (!Rules.CompanyExists(reads))
        {
            return Decision.Refuse(Rules.CompanyNotFound());
        }

        var errors = new List<TypedError>();
        CheckCodeAndName(c.Code, c.Name, errors);
        if (Rules.RefuseIfAny(errors) is { } refusal)
        {
            return refusal;
        }

        var stream = FinanceStreams.Dimension(reads.Context.Company, c.Code);
        return reads.Get<DimensionState>(stream) is not null
            ? Decision.Refuse(new TypedError(FinanceErrors.DimensionDuplicate, $"Dimension {c.Code} already exists.", "code", "dimension-unique"))
            : Decision.Emit(stream, new DimensionCreated(c.Code, c.Name));
    }

    public static Decision CreateValue(CreateDimensionValue c, IReadContext reads)
    {
        if (!Rules.CompanyExists(reads))
        {
            return Decision.Refuse(Rules.CompanyNotFound());
        }

        var company = reads.Context.Company;
        if (!DimensionExists(company, c.DimensionCode, reads))
        {
            return Decision.Refuse(DimensionNotFound(c.DimensionCode, "dimensionCode"));
        }

        var errors = new List<TypedError>();
        CheckCodeAndName(c.Code, c.Name, errors);
        if (Rules.RefuseIfAny(errors) is { } refusal)
        {
            return refusal;
        }

        var stream = FinanceStreams.DimensionValue(company, c.DimensionCode, c.Code);
        return reads.Get<DimensionValueState>(stream) is not null
            ? Decision.Refuse(new TypedError(FinanceErrors.DimensionValueDuplicate, $"Dimension {c.DimensionCode} already has value {c.Code}.", "code", "dimension-value-unique"))
            : Decision.Emit(stream, new DimensionValueCreated(c.DimensionCode, c.Code, c.Name));
    }

    public static Decision SetGlobal(SetGlobalDimensions c, IReadContext reads)
    {
        if (!Rules.CompanyExists(reads))
        {
            return Decision.Refuse(Rules.CompanyNotFound());
        }

        var company = reads.Context.Company;
        string?[] slots = [c.Global1, c.Global2, c.Global3, c.Global4];
        var errors = new List<TypedError>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < slots.Length; i++)
        {
            var code = slots[i];
            var field = FormattableString.Invariant($"global{i + 1}");
            if (code is null)
            {
                continue;
            }

            if (!DimensionExists(company, code, reads))
            {
                errors.Add(DimensionNotFound(code, field));
            }
            else if (!seen.Add(code))
            {
                errors.Add(new TypedError(FinanceErrors.DimensionGlobalDuplicate, $"Dimension {code} already fills another global slot.", field, "global-dimension-once"));
            }
        }

        if (Rules.RefuseIfAny(errors) is { } refusal)
        {
            return refusal;
        }

        var stream = FinanceStreams.GlobalDimensions(company);
        var next = new GlobalDimensionsState(c.Global1, c.Global2, c.Global3, c.Global4);
        return reads.Get<GlobalDimensionsState>(stream) == next
            ? Decision.None
            : Decision.Emit(stream, new GlobalDimensionsSet(c.Global1, c.Global2, c.Global3, c.Global4));
    }

    public static bool DimensionExists(CompanyId company, string? code, IReadContext reads) =>
        Rules.IsCode(code) && reads.Use<DimensionState, bool>(FinanceStreams.Dimension(company, code!), s => s is not null);

    public static bool ValueExists(CompanyId company, string dimension, string? code, IReadContext reads) =>
        Rules.IsCode(code) && reads.Use<DimensionValueState, bool>(FinanceStreams.DimensionValue(company, dimension, code!), s => s is not null);

    public static TypedError DimensionNotFound(string? code, string field) => new(
        FinanceErrors.DimensionNotFound,
        $"Dimension '{code}' does not exist.",
        field,
        "dimension-exists",
        new SuggestedCommand(Rules.Name<CreateDimension>(), "Create the dimension first."));

    public static DimensionState? ApplyDimension(DimensionState? state, Event e) =>
        e is DimensionCreated d ? new DimensionState(d.Code, d.Name) : state;

    public static DimensionValueState? ApplyValue(DimensionValueState? state, Event e) =>
        e is DimensionValueCreated v ? new DimensionValueState(v.DimensionCode, v.Code, v.Name) : state;

    public static GlobalDimensionsState? ApplyGlobal(GlobalDimensionsState? state, Event e) =>
        e is GlobalDimensionsSet g ? new GlobalDimensionsState(g.Global1, g.Global2, g.Global3, g.Global4) : state;

    public static DimensionSetState? ApplySet(DimensionSetState? state, Event e) =>
        e is DimensionSetRegistered r ? new DimensionSetState(r.DimensionSetId, r.Values) : state;

    private static void CheckCodeAndName(string code, string name, List<TypedError> errors)
    {
        if (!Rules.IsCode(code))
        {
            errors.Add(new TypedError(FinanceErrors.DimensionCodeInvalid, $"'{code}' is not a valid code: 1–20 characters, A–Z, 0–9, '.', '-' or '_'.", "code", "code-format"));
        }

        if (Rules.IsBlank(name))
        {
            errors.Add(new TypedError(FinanceErrors.DimensionNameRequired, "A name is required.", "name", "name-required"));
        }
    }
}
