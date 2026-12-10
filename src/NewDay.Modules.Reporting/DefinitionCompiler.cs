using System.Globalization;
using System.Text.RegularExpressions;
using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Modules.Reporting;

/// <summary>What a definition check needs to know about the company's dimensions.</summary>
internal interface IDimensionLookup
{
    /// <summary>True when the company has the dimension.</summary>
    bool Exists(string dimension);

    /// <summary>The global dimension slot (1–4) the dimension fills, or null when it is not global.</summary>
    int? GlobalSlot(string dimension);

    /// <summary>True when the dimension has the value.</summary>
    bool ValueExists(string dimension, string value);
}

/// <summary>A row of a checked definition.</summary>
internal sealed record CompiledRow(int Index, ReportRowDefinition Definition, AccountSelector? Selector, Formula? Formula)
{
    public string Code => Definition.Code;

    public bool IsFormula => Definition.Type is ReportRowType.Total or ReportRowType.Formula;
}

/// <summary>A column of a checked definition.</summary>
internal sealed record CompiledColumn(int Index, ReportColumnDefinition Definition, Formula? Formula)
{
    public string Code => Definition.Code;

    public bool IsFormula => Definition.Type == ReportColumnType.Formula;
}

/// <summary>A definition that passed every check except coverage, with its formulas bound and in evaluation order.</summary>
internal sealed record CompiledDefinition(
    ReportDefinitionState State,
    IReadOnlyList<CompiledRow> Rows,
    IReadOnlyList<CompiledColumn> Columns,
    Formula? BalanceCheck,
    IReadOnlyList<CompiledRow> RowFormulaOrder,
    IReadOnlyList<CompiledColumn> ColumnFormulaOrder);

/// <summary>
/// The checks of <c>reporting.define-report</c> (spec R4–R13), shared by the handler and <see cref="ReportService.PreviewAsync"/>,
/// and the coverage check. Pure.
/// </summary>
internal static partial class DefinitionCompiler
{
    /// <summary>Checks a definition and binds its formulas; the errors when it is malformed.</summary>
    /// <param name="definition">The definition.</param>
    /// <param name="dimensions">The company's dimensions.</param>
    /// <param name="standard">True for a built-in standard report (its code is reserved, not refused).</param>
    public static (CompiledDefinition? Definition, IReadOnlyList<TypedError> Errors) Compile(ReportDefinitionState definition, IDimensionLookup dimensions, bool standard = false)
    {
        ArgumentNullException.ThrowIfNull(definition);
        var errors = new List<TypedError>();

        // The size limits come before any other check (spec R14).
        if (definition.Rows?.Count > MaxRows)
        {
            errors.Add(new TypedError(ReportingErrors.TooManyRows, $"A report can have at most {MaxRows} rows.", "rows", "max-rows"));
        }

        if (definition.Columns?.Count > MaxColumns)
        {
            errors.Add(new TypedError(ReportingErrors.TooManyColumns, $"A report can have at most {MaxColumns} columns.", "columns", "max-columns"));
        }

        if (errors.Count > 0)
        {
            return (null, errors);
        }

        if (definition.Code is null || !ReportCodePattern().IsMatch(definition.Code))
        {
            errors.Add(new TypedError(ReportingErrors.CodeInvalid, "The report code must be 1–20 uppercase letters, digits, '-' or '_'.", "code", "report-code", args: ErrorArgs.Of(("code", definition.Code))));
        }
        else if (!standard && StandardReports.Codes.Contains(definition.Code, StringComparer.Ordinal))
        {
            errors.Add(new TypedError(ReportingErrors.CodeReserved, $"The code {definition.Code} belongs to a standard report.", "code", "reserved-code", args: ErrorArgs.Of(("code", definition.Code))));
        }

        if (string.IsNullOrWhiteSpace(definition.Name))
        {
            errors.Add(new TypedError(ReportingErrors.NameRequired, "The report needs a name.", "name", "required"));
        }

        var rowDefinitions = definition.Rows ?? [];
        var columnDefinitions = definition.Columns ?? [];
        if (rowDefinitions.Count == 0)
        {
            errors.Add(new TypedError(ReportingErrors.NoRows, "The report needs at least one row.", "rows", "rows-required"));
        }

        if (columnDefinitions.Count == 0)
        {
            errors.Add(new TypedError(ReportingErrors.NoColumns, "The report needs at least one column.", "columns", "columns-required"));
        }

        CheckCodes(rowDefinitions.Select(r => r?.Code), "rows", errors);
        CheckCodes(columnDefinitions.Select(c => c?.Code), "columns", errors);

        // Codes a row formula may name: every non-heading row, in definition order; a column formula: every column.
        var rowOrder = rowDefinitions.Where(r => r is not null && r.Type != ReportRowType.Heading).Select(r => r.Code).ToList();
        var columnOrder = columnDefinitions.Where(c => c is not null).Select(c => c.Code).ToList();

        var rows = new List<CompiledRow>();
        for (var i = 0; i < rowDefinitions.Count; i++)
        {
            var row = rowDefinitions[i];
            if (row is null)
            {
                errors.Add(new TypedError(ReportingErrors.LineCodeInvalid, "A row is missing.", $"rows[{i}].code", "line-code"));
                continue;
            }

            var field = $"rows[{i}]";
            AccountSelector? selector = null;
            Formula? formula = null;
            if (row.Type == ReportRowType.Accounts)
            {
                selector = AccountSelector.Parse(row.Accounts);
                if (selector is null)
                {
                    errors.Add(SelectorInvalid(row.Accounts, field + ".accounts"));
                }
            }
            else if (!string.IsNullOrWhiteSpace(row.Accounts))
            {
                errors.Add(SelectorInvalid(row.Accounts, field + ".accounts"));
            }

            if (row.Type is ReportRowType.Total or ReportRowType.Formula)
            {
                formula = BindFormula(row.Formula, rowOrder, field + ".formula", errors);
            }
            else if (!string.IsNullOrWhiteSpace(row.Formula))
            {
                errors.Add(FormulaInvalid(row.Formula, field + ".formula"));
            }

            if (row.Dimension is { } dimension && DimensionError(dimension, field + ".dimension", dimensions) is { } error)
            {
                errors.Add(error);
            }

            rows.Add(new CompiledRow(i, row, selector, formula));
        }

        var columns = new List<CompiledColumn>();
        for (var i = 0; i < columnDefinitions.Count; i++)
        {
            var column = columnDefinitions[i];
            if (column is null)
            {
                errors.Add(new TypedError(ReportingErrors.LineCodeInvalid, "A column is missing.", $"columns[{i}].code", "line-code"));
                continue;
            }

            var field = $"columns[{i}]";
            Formula? formula = null;
            if (column.Type == ReportColumnType.Formula)
            {
                formula = BindFormula(column.Formula, columnOrder, field + ".formula", errors);
            }
            else if (!string.IsNullOrWhiteSpace(column.Formula))
            {
                errors.Add(FormulaInvalid(column.Formula, field + ".formula"));
            }

            if (column.Dimension is { } dimension && DimensionError(dimension, field + ".dimension", dimensions) is { } error)
            {
                errors.Add(error);
            }

            columns.Add(new CompiledColumn(i, column, formula));
        }

        Formula? balanceCheck = null;
        if (!string.IsNullOrWhiteSpace(definition.BalanceCheck))
        {
            balanceCheck = BindFormula(definition.BalanceCheck, rowOrder, "balanceCheck", errors);
        }

        if (errors.Count > 0)
        {
            return (null, errors);
        }

        var rowFormulas = rows.Where(r => r.IsFormula).ToDictionary(r => r.Code, StringComparer.Ordinal);
        var rowOrderOfEvaluation = Order(rows.Where(r => r.IsFormula).ToList(), r => r.Code, r => r.Formula!, rowFormulas.ContainsKey, r => $"rows[{r.Index}].formula", errors);
        var columnFormulas = columns.Where(c => c.IsFormula).ToDictionary(c => c.Code, StringComparer.Ordinal);
        var columnOrderOfEvaluation = Order(columns.Where(c => c.IsFormula).ToList(), c => c.Code, c => c.Formula!, columnFormulas.ContainsKey, c => $"columns[{c.Index}].formula", errors);
        return errors.Count > 0
            ? (null, errors)
            : (new CompiledDefinition(definition, rows, columns, balanceCheck, rowOrderOfEvaluation, columnOrderOfEvaluation), []);
    }

    /// <summary>
    /// The coverage check: the accounts of the covered categories no account row picks (ordinal), and those more than one
    /// row picks, each with the index of the second row that picks it. Empty without coverage.
    /// </summary>
    /// <param name="definition">The checked definition.</param>
    /// <param name="chart">The company's chart.</param>
    public static (IReadOnlyList<string> Unmapped, IReadOnlyList<(string Account, int Row)> Twice) Coverage(CompiledDefinition definition, IEnumerable<ChartAccount> chart)
    {
        ArgumentNullException.ThrowIfNull(definition);
        ArgumentNullException.ThrowIfNull(chart);
        if (definition.State.Coverage == ReportCoverage.None)
        {
            return ([], []);
        }

        var unmapped = new List<string>();
        var twice = new List<(string, int)>();
        var accountRows = definition.Rows.Where(r => r.Selector is not null).ToList();
        foreach (var account in chart.Where(a => Covers(definition.State.Coverage, a.Category)).OrderBy(a => a.No, StringComparer.Ordinal))
        {
            var picking = accountRows.Where(r => r.Selector!.Picks(account)).ToList();
            if (picking.Count == 0)
            {
                unmapped.Add(account.No);
            }
            else if (picking.Count > 1)
            {
                twice.Add((account.No, picking[1].Index));
            }
        }

        return (unmapped, twice);
    }

    /// <summary>The coverage refusals of <c>reporting.define-report</c>.</summary>
    /// <param name="definition">The checked definition.</param>
    /// <param name="chart">The company's chart.</param>
    public static IReadOnlyList<TypedError> CoverageErrors(CompiledDefinition definition, IEnumerable<ChartAccount> chart)
    {
        var (unmapped, twice) = Coverage(definition, chart);
        return
        [
            .. unmapped.Select(a => new TypedError(ReportingErrors.AccountNotCovered, $"Account {a} is not mapped to any row of the statement.", "rows", "coverage", args: ErrorArgs.Of(("account", a)))),
            .. twice.Select(t => new TypedError(ReportingErrors.AccountCoveredTwice, $"Account {t.Account} is mapped to more than one row of the statement.", $"rows[{t.Row}].accounts", "coverage", args: ErrorArgs.Of(("account", t.Account)))),
        ];
    }

    /// <summary>The error of a dimension filter (field prefix <paramref name="field"/>), or null when it names a value of a global dimension.</summary>
    /// <param name="filter">The filter.</param>
    /// <param name="field">The filter's field, e.g. <c>rows[0].dimension</c>.</param>
    /// <param name="dimensions">The company's dimensions.</param>
    public static TypedError? DimensionError(DimensionFilter filter, string field, IDimensionLookup dimensions)
    {
        ArgumentNullException.ThrowIfNull(filter);
        ArgumentNullException.ThrowIfNull(dimensions);
        if (string.IsNullOrEmpty(filter.Dimension) || !dimensions.Exists(filter.Dimension))
        {
            return new TypedError(ReportingErrors.DimensionNotFound, $"There is no dimension {filter.Dimension}.", field + ".dimension", "dimension-exists", args: ErrorArgs.Of(("dimension", filter.Dimension)));
        }

        if (dimensions.GlobalSlot(filter.Dimension) is null)
        {
            return new TypedError(ReportingErrors.DimensionNotGlobal, $"Dimension {filter.Dimension} is not a global dimension; reports filter by global dimensions only.", field + ".dimension", "dimension-global", args: ErrorArgs.Of(("dimension", filter.Dimension)));
        }

        return string.IsNullOrEmpty(filter.Value) || !dimensions.ValueExists(filter.Dimension, filter.Value)
            ? new TypedError(ReportingErrors.DimensionValueNotFound, $"Dimension {filter.Dimension} has no value {filter.Value}.", field + ".value", "dimension-value-exists", args: ErrorArgs.Of(("dimension", filter.Dimension), ("value", filter.Value)))
            : null;
    }

    /// <summary>The account categories a coverage names.</summary>
    public static bool Covers(ReportCoverage coverage, AccountCategory category) => coverage switch
    {
        ReportCoverage.BalanceSheet => category is AccountCategory.Asset or AccountCategory.Liability or AccountCategory.Equity,
        ReportCoverage.IncomeStatement => category is AccountCategory.Income or AccountCategory.Expense,
        ReportCoverage.All => true,
        _ => false,
    };

    private static void CheckCodes(IEnumerable<string?> codes, string list, List<TypedError> errors)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var i = 0;
        foreach (var code in codes)
        {
            var field = $"{list}[{i}].code";
            if (code is null || !LineCodePattern().IsMatch(code))
            {
                errors.Add(new TypedError(ReportingErrors.LineCodeInvalid, "A row or column code must be 1–20 uppercase letters, digits or '_', starting with a letter.", field, "line-code", args: ErrorArgs.Of(("code", code))));
            }
            else if (!seen.Add(code))
            {
                errors.Add(new TypedError(ReportingErrors.DuplicateCode, $"The code {code} is used twice.", field, "unique-code", args: ErrorArgs.Of(("code", code))));
            }

            i++;
        }
    }

    private static Formula? BindFormula(string? text, IReadOnlyList<string> order, string field, List<TypedError> errors)
    {
        if (Formula.Parse(text) is not { } parsed)
        {
            errors.Add(FormulaInvalid(text, field));
            return null;
        }

        string? unknown = null;
        var bound = parsed.Bind(order, ref unknown);
        if (unknown is not null)
        {
            errors.Add(new TypedError(ReportingErrors.FormulaUnknownCode, $"The formula names {unknown}, a row or column the report does not have.", field, "formula-code", args: ErrorArgs.Of(("code", unknown), ("formula", text))));
            return null;
        }

        return bound;
    }

    /// <summary>
    /// The formulas in an order that evaluates every formula after the formulas it reads (Kahn's algorithm, no
    /// recursion). Adds one <c>formula-circular</c> error, on a formula in a circle, when formulas refer to each other in
    /// a circle, and a <c>formula-too-deep</c> error on each formula that depends on a chain of more than
    /// <see cref="MaxChain"/> formulas (a formula naming no formula is 1 deep).
    /// </summary>
    private static List<T> Order<T>(
        IReadOnlyList<T> items, Func<T, string> code, Func<T, Formula> formula, Func<string, bool> isFormula, Func<T, string> field, List<TypedError> errors)
    {
        var index = new Dictionary<string, int>(StringComparer.Ordinal);
        for (var i = 0; i < items.Count; i++)
        {
            index[code(items[i])] = i;
        }

        // reads[i]: the formulas item i reads; readers[j]: the formulas that read item j.
        var reads = items.Select(item => formula(item).References().Where(isFormula).Distinct(StringComparer.Ordinal).Select(r => index[r]).ToList()).ToList();
        var readers = items.Select(_ => new List<int>()).ToList();
        for (var i = 0; i < items.Count; i++)
        {
            foreach (var j in reads[i])
            {
                readers[j].Add(i);
            }
        }

        var waiting = reads.Select(r => r.Count).ToArray();
        var depth = new int[items.Count];
        var ready = new Queue<int>(Enumerable.Range(0, items.Count).Where(i => waiting[i] == 0));
        var ordered = new List<T>();
        while (ready.TryDequeue(out var next))
        {
            depth[next] = 1 + reads[next].Select(j => depth[j]).DefaultIfEmpty(0).Max();
            if (depth[next] == MaxChain + 1)
            {
                errors.Add(new TypedError(ReportingErrors.FormulaTooDeep, $"The formula depends on a chain of more than {MaxChain} formulas through {code(items[next])}.", field(items[next]), "formula-chain", args: ErrorArgs.Of(("code", code(items[next])))));
            }

            ordered.Add(items[next]);
            foreach (var reader in readers[next])
            {
                if (--waiting[reader] == 0)
                {
                    ready.Enqueue(reader);
                }
            }
        }

        if (ordered.Count < items.Count)
        {
            // Left over: formulas in a circle and formulas that read one. Peel off those no left-over formula reads;
            // what remains is in a circle (or between circles).
            var left = Enumerable.Range(0, items.Count).Where(i => waiting[i] > 0).ToHashSet();
            bool peeled;
            do
            {
                peeled = false;
                foreach (var i in left.Where(i => !readers[i].Any(left.Contains)).ToList())
                {
                    left.Remove(i);
                    peeled = true;
                }
            }
            while (peeled);

            var circle = left.Count > 0 ? left.Min() : Enumerable.Range(0, items.Count).First(i => waiting[i] > 0);
            errors.Add(new TypedError(ReportingErrors.FormulaCircular, $"The formulas refer to each other in a circle through {code(items[circle])}.", field(items[circle]), "formula-circular", args: ErrorArgs.Of(("code", code(items[circle])))));
        }

        return ordered;
    }

    private static TypedError SelectorInvalid(string? selector, string field) =>
        new(ReportingErrors.SelectorInvalid, string.IsNullOrWhiteSpace(selector) ? "An account row needs an account selector." : $"The account selector {selector} is not valid.", field, "account-selector", args: ErrorArgs.Of(("selector", selector)));

    private static TypedError FormulaInvalid(string? formula, string field) =>
        new(ReportingErrors.FormulaInvalid, string.IsNullOrWhiteSpace(formula) ? "A formula is needed here, and only here." : $"The formula {formula} is not valid here.", field, "formula", args: ErrorArgs.Of(("formula", formula)));

    /// <summary>The most rows of a definition (spec R14).</summary>
    public const int MaxRows = 500;

    /// <summary>The most columns of a definition (spec R14).</summary>
    public const int MaxColumns = 50;

    /// <summary>The longest chain of formulas a formula may depend on (spec R14).</summary>
    public const int MaxChain = 32;

    [GeneratedRegex(@"^[A-Z0-9_-]{1,20}\z", RegexOptions.CultureInvariant)]
    private static partial Regex ReportCodePattern();

    [GeneratedRegex(@"^[A-Z][A-Z0-9_]{0,19}\z", RegexOptions.CultureInvariant)]
    private static partial Regex LineCodePattern();

    /// <summary>Rounds a formula result to the base currency's precision, half away from zero.</summary>
    public static decimal? Round(decimal? value, int decimals) =>
        value is { } v ? Math.Round(v, decimals, MidpointRounding.AwayFromZero) : null;

    /// <summary>An invariant text of a number for error arguments.</summary>
    public static string Text(decimal value) => value.ToString(CultureInfo.InvariantCulture);
}
