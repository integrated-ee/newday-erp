using NewDay.Kernel;

namespace NewDay.Modules.Reporting;

/// <summary>Whether a definition a localization offers can be computed, by the server and by the browser (decision 2).</summary>
public static class AnnualReportDefinitionCheck
{
    /// <summary>
    /// Every total whose formula the annual report cannot use, in statement and line order; empty when there is none.
    /// <see cref="AnnualReportErrors.FormulaInvalid"/> and <see cref="AnnualReportErrors.FormulaCircular"/>.
    /// </summary>
    /// <param name="definition">The definition.</param>
    public static IReadOnlyList<TypedError> Check(AnnualReportDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        throw new NotImplementedException($"The check of definition {definition.Code}.");
    }
}
