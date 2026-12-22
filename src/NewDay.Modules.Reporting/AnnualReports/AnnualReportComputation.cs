using System.Globalization;
using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Modules.Reporting;

// The computation (docs/specs/annual-report.md decisions 7, 8, 10 and 13): one pure function used by the read and by
// the filing handler.

/// <summary>An account of the chart as the computation sees it.</summary>
/// <param name="Number">The account number.</param>
/// <param name="Name">The account's name.</param>
/// <param name="Category">The account's category.</param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record AnnualReportAccount(string Number, string Name, AccountCategory Category);

/// <summary>An account's net (debit positive) in one leg.</summary>
/// <param name="Account">The account number.</param>
/// <param name="Net">The net.</param>
public sealed record AnnualReportAccountNet(string Account, decimal Net);

/// <summary>A column's two legs from the books (decision 7), each in account order.</summary>
/// <param name="Opening">Every line dated before the column's first day, closing entries included.</param>
/// <param name="Movement">The lines within the column's year, closing entries excluded.</param>
public sealed record AnnualReportLegTotals(IReadOnlyList<AnnualReportAccountNet> Opening, IReadOnlyList<AnnualReportAccountNet> Movement);

/// <summary>Where the prior column comes from (decision 9).</summary>
public enum AnnualReportComparativesSource
{
    /// <summary>Computed from the books, as the current column.</summary>
    Books,

    /// <summary>The company's entered record.</summary>
    Entered,

    /// <summary>No prior column.</summary>
    None,
}

/// <summary>A column's input: its year and either its legs from the books or its entered amounts.</summary>
/// <param name="Year">The column's year.</param>
/// <param name="Source">Books or entered (never none: a missing prior column is a null <see cref="AnnualReportComputationInput.Prior"/>).</param>
/// <param name="Books">The legs, for a column from the books; null otherwise.</param>
/// <param name="Entered">The entered amounts (signed as reported), for an entered column; null otherwise.</param>
public sealed record AnnualReportColumnInput(
    AnnualReportYear Year,
    AnnualReportComparativesSource Source,
    AnnualReportLegTotals? Books,
    IReadOnlyList<AnnualReportComparativeAmount>? Entered);

/// <summary>What <see cref="AnnualReportComputation.Compute"/> is given.</summary>
/// <param name="Definition">The definition version.</param>
/// <param name="Chart">The account chart (number, name, category), in account order.</param>
/// <param name="Answers">The rule's answer per account asked (accounts with an amount in either column); an account not listed feeds no line.</param>
/// <param name="Current">The current column.</param>
/// <param name="Prior">The prior column, or null when there is none.</param>
/// <param name="KnownAt">The read instant the legs' <see cref="CellQuery"/> carry.</param>
public sealed record AnnualReportComputationInput(
    AnnualReportDefinition Definition,
    IReadOnlyList<AnnualReportAccount> Chart,
    IReadOnlyDictionary<string, AnnualReportLineResult> Answers,
    AnnualReportColumnInput Current,
    AnnualReportColumnInput? Prior,
    DateTimeOffset? KnownAt);

/// <summary>An amount of a line in one column, with the legs that explain it (decision 8).</summary>
/// <param name="Value">The amount as shown.</param>
/// <param name="Legs">
/// The queries that explain it: two for a balance sheet <c>Mapped</c> line (opening, movement), one for an income
/// statement line, up to three for the <c>YearResult</c> line, none for a total or an entered amount.
/// </param>
public sealed record AnnualReportAmount(decimal Value, IReadOnlyList<CellQuery> Legs);

/// <summary>A computed line.</summary>
/// <param name="Code">The line's code.</param>
/// <param name="Labels">The labels by language code.</param>
/// <param name="Element">The element, or null for a heading.</param>
/// <param name="Kind">The line's kind.</param>
/// <param name="Sign">The line's sign.</param>
/// <param name="Required">True when written to the file even when zero.</param>
/// <param name="Current">The current amount; null for a heading.</param>
/// <param name="Prior">The prior amount; null for a heading and when there is no prior column.</param>
/// <param name="Operands">For a total: the lines it is computed from, in formula order; empty otherwise.</param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record AnnualReportLineView(
    string Code,
    IReadOnlyDictionary<string, string> Labels,
    string? Element,
    AnnualReportLineKind Kind,
    AnnualReportSign Sign,
    bool Required,
    AnnualReportAmount? Current,
    AnnualReportAmount? Prior,
    IReadOnlyList<string> Operands)
{
    /// <summary>The line's dimension members (decision 4).</summary>
    public IReadOnlyList<XbrlMember> Members { get; init; } = [];

    /// <summary>A total's formula as the definition writes it, so a client can compute the same total (AR64); null otherwise.</summary>
    public string? Formula { get; init; }
}

/// <summary>A computed statement.</summary>
/// <param name="Code">The statement's code.</param>
/// <param name="Labels">The labels by language code.</param>
/// <param name="Kind">Balance at end or change over the year.</param>
/// <param name="Lines">The lines, in definition order.</param>
[AgentVisible(TrustReasons.CompanyText)]
public sealed record AnnualReportStatementView(string Code, IReadOnlyDictionary<string, string> Labels, StatementKind Kind, IReadOnlyList<AnnualReportLineView> Lines);

/// <summary>What the computation gives: the statements and the errors (decisions 10 and 13).</summary>
/// <param name="Statements">The statements, in definition order.</param>
/// <param name="Errors">
/// Unmapped accounts, mappings that no longer fit, an earlier result not closed and failed checks, in that order within
/// each column; a column's checks are not evaluated while it has any of the others.
/// </param>
public sealed record AnnualReportComputed(IReadOnlyList<AnnualReportStatementView> Statements, IReadOnlyList<TypedError> Errors);

/// <summary>The annual report computation (decision 8). Pure.</summary>
public static class AnnualReportComputation
{
    /// <summary>Computes the statements and their errors.</summary>
    /// <param name="input">The definition, the rule's answers, the chart and the legs.</param>
    public static AnnualReportComputed Compute(AnnualReportComputationInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        var definition = input.Definition;
        var chart = new Dictionary<string, AnnualReportAccount>(StringComparer.Ordinal);
        foreach (var account in input.Chart)
        {
            chart.TryAdd(account.Number, account);
        }

        var mappable = new Dictionary<string, (AnnualReportLine Line, AnnualReportStatement Statement)>(StringComparer.Ordinal);
        foreach (var statement in definition.Statements)
        {
            foreach (var line in statement.Lines.Where(l => l.Kind is AnnualReportLineKind.Mapped or AnnualReportLineKind.YearResult))
            {
                mappable.TryAdd(line.Code, (line, statement));
            }
        }

        // Each account's line once, for both columns (decisions 3, 6, 10): the rule's answer when it names a mappable
        // line of the right statement; a company row or default that no longer fits is reported, never used.
        var lineOf = new Dictionary<string, string>(StringComparer.Ordinal);
        var problems = new Dictionary<string, TypedError>(StringComparer.Ordinal);
        foreach (var (account, answer) in input.Answers.OrderBy(a => a.Key, StringComparer.Ordinal))
        {
            if (answer?.Line is not { } line || !chart.TryGetValue(account, out var known))
            {
                continue;
            }

            if (!mappable.TryGetValue(line, out var target))
            {
                problems[account] = Errors.LineRetired(definition, account, line);
            }
            else if (target.Statement.Kind != AnnualReportLineRule.StatementOf(known.Category))
            {
                problems[account] = Errors.WrongStatement(definition, known, line, target.Statement.Code);
            }
            else
            {
                lineOf[account] = line;
            }
        }

        var incomeAndExpense = input.Chart
            .Where(a => AnnualReportLineRule.StatementOf(a.Category) == StatementKind.ChangeOverYear)
            .Select(a => a.Number)
            .Distinct(StringComparer.Ordinal)
            .Order(StringComparer.Ordinal)
            .ToArray();
        var accountsOf = lineOf.GroupBy(p => p.Value, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => (IReadOnlyList<string>)[.. g.Select(p => p.Key).Order(StringComparer.Ordinal)], StringComparer.Ordinal);

        var errors = new List<TypedError>();
        var reported = new HashSet<string>(StringComparer.Ordinal);
        var current = Column(input, input.Current, "current", chart, lineOf, accountsOf, problems, reported, incomeAndExpense, errors);
        var prior = input.Prior is { } priorInput
            ? Column(input, priorInput, "prior", chart, lineOf, accountsOf, problems, reported, incomeAndExpense, errors)
            : null;

        var statements = definition.Statements.Select(statement => new AnnualReportStatementView(
            statement.Code,
            statement.Labels,
            statement.Kind,
            [.. statement.Lines.Select(line => new AnnualReportLineView(
                line.Code,
                line.Labels,
                line.Element,
                line.Kind,
                line.Sign,
                line.Required,
                line.Kind == AnnualReportLineKind.Heading ? null : current.Amounts.GetValueOrDefault(line.Code),
                line.Kind == AnnualReportLineKind.Heading ? null : prior?.Amounts.GetValueOrDefault(line.Code),
                current.Operands.GetValueOrDefault(line.Code) ?? [])
            {
                Members = line.Members ?? [],
                Formula = line.Kind == AnnualReportLineKind.Total ? line.Formula : null,
            })])).ToList();
        return new AnnualReportComputed(statements, errors);
    }

    private sealed record ColumnResult(IReadOnlyDictionary<string, AnnualReportAmount> Amounts, IReadOnlyDictionary<string, IReadOnlyList<string>> Operands);

    /// <summary>One column: its amounts with their legs, and its errors appended to <paramref name="errors"/> in decision 13's order.</summary>
    private static ColumnResult Column(
        AnnualReportComputationInput input,
        AnnualReportColumnInput column,
        string name,
        Dictionary<string, AnnualReportAccount> chart,
        Dictionary<string, string> lineOf,
        Dictionary<string, IReadOnlyList<string>> accountsOf,
        Dictionary<string, TypedError> problems,
        HashSet<string> reported,
        string[] incomeAndExpense,
        List<TypedError> errors)
    {
        var definition = input.Definition;
        var year = column.Year;
        var values = new Dictionary<string, decimal>(StringComparer.Ordinal);
        var legs = new Dictionary<string, IReadOnlyList<CellQuery>>(StringComparer.Ordinal);
        var blocked = false;

        if (column.Source == AnnualReportComparativesSource.Entered || column.Books is null)
        {
            foreach (var entered in column.Entered ?? [])
            {
                values.TryAdd(entered.Line, entered.Amount);
            }
        }
        else
        {
            var opening = Sum(column.Books.Opening);
            var movement = Sum(column.Books.Movement);
            decimal AmountOf(string account) =>
                chart.TryGetValue(account, out var known) && AnnualReportLineRule.StatementOf(known.Category) == StatementKind.ChangeOverYear
                    ? movement.GetValueOrDefault(account)
                    : opening.GetValueOrDefault(account) + movement.GetValueOrDefault(account);

            var withAmount = opening.Keys.Concat(movement.Keys).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)
                .Where(a => AmountOf(a) != 0m)
                .ToList();

            // Unmapped accounts, then mappings that no longer fit (each account once, in the first column it has an
            // amount in), then an earlier result not closed.
            foreach (var account in withAmount.Where(a => !lineOf.ContainsKey(a) && !problems.ContainsKey(a)))
            {
                errors.Add(Errors.Unmapped(definition, account, chart.TryGetValue(account, out var known) ? known.Name : account, AmountOf(account), name));
                blocked = true;
            }

            foreach (var account in withAmount.Where(problems.ContainsKey))
            {
                blocked = true;
                if (reported.Add(account))
                {
                    errors.Add(problems[account]);
                }
            }

            var earlier = incomeAndExpense.Sum(a => opening.GetValueOrDefault(a));
            if (earlier != 0m)
            {
                errors.Add(Errors.EarlierResultNotClosed(earlier, year.Start, name));
                blocked = true;
            }

            var dayBefore = year.Start.AddDays(-1);
            CellQuery Leg(string line, string part, IReadOnlyList<string> accounts, bool openingLeg, bool flip) => new(
                new CellRef(line, name + "-" + part),
                CellMeasure.Net,
                accounts,
                openingLeg ? null : year.Start,
                openingLeg ? dayBefore : year.End,
                input.KnownAt,
                [],
                flip,
                [],
                openingLeg ? ClosingEntries.Include : ClosingEntries.Exclude);

            foreach (var statement in definition.Statements)
            {
                foreach (var line in statement.Lines)
                {
                    var accounts = accountsOf.GetValueOrDefault(line.Code) ?? [];
                    var sign = line.Sign == AnnualReportSign.Credit ? -1m : 1m;
                    var flip = line.Sign == AnnualReportSign.Credit;
                    var mapped = sign * accounts.Sum(AmountOf);
                    switch (line.Kind)
                    {
                        case AnnualReportLineKind.Mapped when statement.Kind == StatementKind.BalanceAtEnd:
                            values[line.Code] = mapped;
                            legs[line.Code] = [Leg(line.Code, "open", accounts, true, flip), Leg(line.Code, "movement", accounts, false, flip)];
                            break;
                        case AnnualReportLineKind.Mapped:
                            values[line.Code] = mapped;
                            legs[line.Code] = [Leg(line.Code, "movement", accounts, false, flip)];
                            break;
                        case AnnualReportLineKind.YearResult:
                            values[line.Code] = -incomeAndExpense.Sum(a => movement.GetValueOrDefault(a)) + mapped;
                            legs[line.Code] = accounts.Count == 0
                                ? [Leg(line.Code, "result", incomeAndExpense, false, true)]
                                : [Leg(line.Code, "result", incomeAndExpense, false, true), Leg(line.Code, "open", accounts, true, flip), Leg(line.Code, "movement", accounts, false, flip)];
                            break;
                    }
                }
            }
        }

        // Totals by the definition's formulas over the lines of their own statement (entered and books columns alike).
        var amounts = new Dictionary<string, AnnualReportAmount>(StringComparer.Ordinal);
        var operands = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        foreach (var statement in definition.Statements)
        {
            var totals = Totals(statement, values);
            foreach (var line in statement.Lines.Where(l => l.Kind != AnnualReportLineKind.Heading))
            {
                if (line.Kind == AnnualReportLineKind.Total)
                {
                    amounts[line.Code] = new AnnualReportAmount(Clean(totals.Values.GetValueOrDefault(line.Code)), []);
                    operands[line.Code] = totals.Operands.GetValueOrDefault(line.Code) ?? [];
                }
                else
                {
                    amounts[line.Code] = new AnnualReportAmount(Clean(values.GetValueOrDefault(line.Code)), legs.GetValueOrDefault(line.Code) ?? []);
                }
            }
        }

        if (!blocked)
        {
            foreach (var check in definition.Checks)
            {
                if (amounts.TryGetValue(check.Left, out var left) && amounts.TryGetValue(check.Right, out var right) && left.Value != right.Value)
                {
                    errors.Add(Errors.CheckFailed(check, left.Value, right.Value, name));
                }
            }
        }

        return new ColumnResult(amounts, operands);
    }

    /// <summary>The totals of a statement's <c>Total</c> lines and their operand lines, computed over its other lines.</summary>
    private static (Dictionary<string, decimal> Values, Dictionary<string, IReadOnlyList<string>> Operands) Totals(AnnualReportStatement statement, Dictionary<string, decimal> values)
    {
        var order = statement.Lines.Select(l => l.Code).ToList();
        var formulas = new Dictionary<string, Formula?>(StringComparer.Ordinal);
        var operands = new Dictionary<string, IReadOnlyList<string>>(StringComparer.Ordinal);
        foreach (var line in statement.Lines.Where(l => l.Kind == AnnualReportLineKind.Total))
        {
            string? unknown = null;
            var bound = Formula.Parse(line.Formula)?.Bind(order, ref unknown);
            formulas[line.Code] = bound;
            operands[line.Code] = bound is null ? [] : [.. bound.References().Distinct(StringComparer.Ordinal)];
        }

        var totals = new Dictionary<string, decimal>(StringComparer.Ordinal);
        var computing = new HashSet<string>(StringComparer.Ordinal);
        decimal? Value(string code)
        {
            if (!formulas.TryGetValue(code, out var formula))
            {
                return values.GetValueOrDefault(code);
            }

            if (totals.TryGetValue(code, out var done))
            {
                return done;
            }

            if (formula is null || !computing.Add(code))
            {
                // A formula that does not parse, or that names itself through other totals, counts as zero.
                return 0m;
            }

            var result = formula.Evaluate(Value) ?? 0m;
            computing.Remove(code);
            totals[code] = result;
            return result;
        }

        foreach (var code in formulas.Keys)
        {
            Value(code);
        }

        return (totals, operands);
    }

    private static Dictionary<string, decimal> Sum(IReadOnlyList<AnnualReportAccountNet>? nets)
    {
        var sums = new Dictionary<string, decimal>(StringComparer.Ordinal);
        foreach (var net in nets ?? [])
        {
            sums[net.Account] = sums.GetValueOrDefault(net.Account) + net.Net;
        }

        return sums;
    }

    /// <summary>The amount without a negative zero.</summary>
    private static decimal Clean(decimal value) => value == 0m ? 0m : value;

    /// <summary>The computation's errors (docs/specs/annual-report.md Model "Errors").</summary>
    internal static class Errors
    {
        public static TypedError Unmapped(AnnualReportDefinition definition, string account, string name, decimal amount, string column) => new(
            AnnualReportErrors.AccountUnmapped,
            $"Account {account} {name} has {Text(amount)} in the {column} year but feeds no line of {definition.Code}.",
            "mapping",
            "account-mapped",
            SetMapping(definition, account),
            ErrorArgs.Of(("account", account), ("name", name), ("amount", Text(amount)), ("column", column)));

        public static TypedError WrongStatement(AnnualReportDefinition definition, AnnualReportAccount account, string line, string statement) => new(
            AnnualReportErrors.MappingWrongStatement,
            $"Account {account.Number} ({CategoryText(account.Category)}) cannot feed {line} on statement {statement}.",
            "mapping",
            "mapping-fits-statement",
            SetMapping(definition, account.Number),
            ErrorArgs.Of(("account", account.Number), ("category", CategoryText(account.Category)), ("line", line), ("statement", statement)));

        public static TypedError LineRetired(AnnualReportDefinition definition, string account, string line) => new(
            AnnualReportErrors.MappingLineRetired,
            $"Account {account} is mapped to {line}, which version {ErrorArgs.Date(definition.ValidFrom)} of {definition.Code} no longer has.",
            "mapping",
            "line-mappable",
            SetMapping(definition, account),
            ErrorArgs.Of(("account", account), ("line", line), ("version", ErrorArgs.Date(definition.ValidFrom))));

        public static TypedError EarlierResultNotClosed(decimal amount, DateOnly asOf, string column) => new(
            AnnualReportErrors.EarlierResultNotClosed,
            $"Income and expense accounts hold {Text(amount)} on {ErrorArgs.Date(asOf)}: an earlier year's result is not closed.",
            "fiscalYearStart",
            "earlier-years-closed",
            new SuggestedCommand(ContractNameAttribute.Of(typeof(Ledger.CloseFiscalYear))!, "Close the earlier fiscal years whose result is still on income and expense accounts."),
            ErrorArgs.Of(("amount", Text(amount)), ("asOf", ErrorArgs.Date(asOf)), ("column", column)));

        public static TypedError CheckFailed(AnnualReportCheck check, decimal left, decimal right, string column) => new(
            AnnualReportErrors.CheckFailed,
            $"Check {check.Code} fails in the {column} year: {check.Left} {Text(left)} and {check.Right} {Text(right)} differ by {Text(left - right)}.",
            "statements",
            check.Code,
            null,
            ErrorArgs.Of(("check", check.Code), ("left", Text(left)), ("right", Text(right)), ("difference", Text(left - right)), ("column", column)));

        /// <summary>An amount as an error argument: invariant, at least two decimals, never a negative zero.</summary>
        public static string Text(decimal amount) => Clean(amount).ToString("0.00##", CultureInfo.InvariantCulture);

        public static string CategoryText(AccountCategory category) => category switch
        {
            AccountCategory.Asset => "asset",
            AccountCategory.Liability => "liability",
            AccountCategory.Equity => "equity",
            AccountCategory.Income => "income",
            AccountCategory.Expense => "expense",
            _ => category.ToString(),
        };

        private static SuggestedCommand SetMapping(AnnualReportDefinition definition, string account) =>
            new(ContractNameAttribute.Of(typeof(SetAnnualReportMapping))!, $"Map account {account} to a line of {definition.Code}.");
    }
}
