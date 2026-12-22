using System.Globalization;
using System.Text.RegularExpressions;
using NewDay.Kernel;

namespace NewDay.Modules.Reporting;

/// <summary>
/// Whether a definition a localization offers can be computed, by the server and by the browser (decision 2): a total is a
/// formula of numbers, lines of its own statement, <c>+ - *</c>, parentheses and <c>sum</c>, and no total needs itself.
/// </summary>
public static partial class AnnualReportDefinitionCheck
{
    /// <summary>
    /// Every total whose formula the annual report cannot use, in statement and line order; empty when there is none.
    /// <see cref="AnnualReportErrors.FormulaInvalid"/> (also for a line the statement does not have) and
    /// <see cref="AnnualReportErrors.FormulaCircular"/> (each total of the circle).
    /// </summary>
    /// <param name="definition">The definition.</param>
    public static IReadOnlyList<TypedError> Check(AnnualReportDefinition definition)
    {
        ArgumentNullException.ThrowIfNull(definition);
        var errors = new List<TypedError>();
        for (var s = 0; s < definition.Statements.Count; s++)
        {
            var lines = definition.Statements[s].Lines;
            var order = lines.Select(l => l.Code).ToList();
            var totals = lines.Where(l => l.Kind == AnnualReportLineKind.Total).ToList();
            var needs = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
            foreach (var total in totals)
            {
                if (Usable(total.Formula, order) is { } formula)
                {
                    needs[total.Code] = [.. formula.References().Distinct(StringComparer.Ordinal)];
                }
            }

            for (var l = 0; l < lines.Count; l++)
            {
                var line = lines[l];
                if (line.Kind != AnnualReportLineKind.Total)
                {
                    continue;
                }

                var field = string.Create(CultureInfo.InvariantCulture, $"statements[{s}].lines[{l}].formula");
                if (!needs.ContainsKey(line.Code))
                {
                    errors.Add(new TypedError(
                        AnnualReportErrors.FormulaInvalid,
                        $"Report form {definition.Code}: line {line.Code} has a formula the annual report cannot use: {line.Formula}",
                        field,
                        "formula-valid",
                        args: ErrorArgs.Of(("definition", definition.Code), ("line", line.Code), ("formula", line.Formula ?? string.Empty))));
                }
                else if (NeedsItself(line.Code, needs))
                {
                    errors.Add(new TypedError(
                        AnnualReportErrors.FormulaCircular,
                        $"Report form {definition.Code}: the totals refer to each other in a circle through line {line.Code}.",
                        field,
                        "formula-acyclic",
                        args: ErrorArgs.Of(("definition", definition.Code), ("line", line.Code), ("formula", line.Formula ?? string.Empty))));
                }
            }
        }

        return errors;
    }

    /// <summary>The formula bound to the statement's lines; null when it does not parse, divides, or names a line that is not there.</summary>
    private static Formula? Usable(string? text, IReadOnlyList<string> order)
    {
        if (Formula.Parse(text) is not { } formula || NotInAnnualReports().IsMatch(text!))
        {
            return null;
        }

        string? unknown = null;
        var bound = formula.Bind(order, ref unknown);
        return unknown is null ? bound : null;
    }

    /// <summary>True when computing the total <paramref name="code"/> needs the total itself.</summary>
    private static bool NeedsItself(string code, Dictionary<string, IReadOnlyList<string>> needs)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var next = new Stack<string>(needs[code]);
        while (next.TryPop(out var needed))
        {
            if (string.Equals(needed, code, StringComparison.Ordinal))
            {
                return true;
            }

            if (seen.Add(needed) && needs.TryGetValue(needed, out var further))
            {
                foreach (var line in further)
                {
                    next.Push(line);
                }
            }
        }

        return false;
    }

    /// <summary>What report definitions have and annual reports do not (decision 2): division and the functions beside <c>sum</c>, in a formula that parsed.</summary>
    [GeneratedRegex("/|\\b(?:abs|divnz)\\s*\\(", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex NotInAnnualReports();
}
