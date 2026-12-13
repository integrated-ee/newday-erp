using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Modules.Reporting;

/// <summary>
/// The handlers of <c>annual-report.set-mapping</c> and <c>annual-report.set-comparatives</c> (docs/specs/annual-report.md
/// Model "Commands", decisions 5 and 9). Pure: the definitions come from the slot through the read context, so simulate
/// and execute run the same code.
/// </summary>
internal static class AnnualReportHandlers
{
    /// <summary>The most rows a company's mapping record holds.</summary>
    public const int MaxMappingRows = 2000;

    /// <summary>The longest prior period of entered comparatives, in months.</summary>
    public const int MaxPriorMonths = 18;

    public static Decision SetMapping(SetAnnualReportMapping command, IReadContext reads)
    {
        var company = reads.Context.Company;
        if (Latest(reads, company, command.Definition) is not { } latest)
        {
            return Decision.Refuse(DefinitionUnknown(command.Definition));
        }

        var mappable = AnnualReportVersions.Mappable(latest).ToDictionary(l => l.Code, StringComparer.Ordinal);
        var stream = AnnualReportStreams.Mapping(company, command.Definition);
        var saved = reads.Get<AnnualReportMappingState>(stream);
        var rows = new SortedDictionary<string, string>(StringComparer.Ordinal);
        foreach (var row in saved?.Rows ?? [])
        {
            rows[row.Account] = row.Line;
        }

        var errors = new List<TypedError>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var input = command.Rows ?? [];
        for (var i = 0; i < input.Count; i++)
        {
            var row = input[i];
            var accountField = $"rows[{i}].account";
            var lineField = $"rows[{i}].line";
            if (row?.Account is not { Length: > 0 } accountNo)
            {
                errors.Add(AccountNotFound(row?.Account, accountField));
                continue;
            }

            if (!seen.Add(accountNo))
            {
                errors.Add(new TypedError(
                    AnnualReportErrors.MappingDuplicateAccount,
                    $"Account {accountNo} is listed twice.",
                    accountField,
                    "mapping-rows",
                    args: ErrorArgs.Of(("account", accountNo))));
                continue;
            }

            var account = reads.Get<AccountState>(FinanceStreams.Account(company, accountNo));
            if (account is null)
            {
                errors.Add(AccountNotFound(accountNo, accountField));
            }

            if (row.Line is not { } line)
            {
                if (account is not null)
                {
                    rows.Remove(accountNo);
                }

                continue;
            }

            if (!mappable.TryGetValue(line, out var target))
            {
                errors.Add(LineUnknown(line, command.Definition, lineField));
                continue;
            }

            if (account is null)
            {
                continue;
            }

            if (target.Statement != AnnualReportLineRule.StatementOf(account.Category))
            {
                var statement = latest.Statements.First(s => s.Lines.Any(l => string.Equals(l.Code, line, StringComparison.Ordinal))).Code;
                errors.Add(new TypedError(
                    AnnualReportErrors.MappingWrongStatement,
                    $"Account {accountNo} ({AnnualReportComputation.Errors.CategoryText(account.Category)}) cannot feed {line} on statement {statement}.",
                    lineField,
                    "mapping-fits-statement",
                    new SuggestedCommand(ContractNameAttribute.Of(typeof(SetAnnualReportMapping))!, $"Map account {accountNo} to a line of the {statement} statement's kind that fits it."),
                    ErrorArgs.Of(("account", accountNo), ("category", AnnualReportComputation.Errors.CategoryText(account.Category)), ("line", line), ("statement", statement))));
                continue;
            }

            rows[accountNo] = line;
        }

        if (rows.Count > MaxMappingRows)
        {
            var count = rows.Count.ToString(System.Globalization.CultureInfo.InvariantCulture);
            errors.Add(new TypedError(
                AnnualReportErrors.MappingTooManyRows,
                $"The mapping would have {count} rows; at most {MaxMappingRows} are allowed.",
                "rows",
                "mapping-rows",
                args: ErrorArgs.Of(("count", count))));
        }

        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        var state = new AnnualReportMappingState([.. rows.Select(r => new AnnualReportMappingRow(r.Key, r.Value))]);
        var unchanged = (saved?.Rows ?? []).Select(r => (r.Account, r.Line)).SequenceEqual(state.Rows.Select(r => (r.Account, r.Line)));
        return unchanged ? Decision.None : Decision.Save(stream, state);
    }

    public static Decision SetComparatives(SetAnnualReportComparatives command, IReadContext reads)
    {
        var company = reads.Context.Company;
        if (Latest(reads, company, command.Definition) is not { } latest)
        {
            return Decision.Refuse(DefinitionUnknown(command.Definition));
        }

        var errors = new List<TypedError>();
        var year = reads.Get<FiscalYearState>(FinanceStreams.FiscalYear(company, command.FiscalYearStart.Year));
        if (year is null || year.Start != command.FiscalYearStart)
        {
            errors.Add(FiscalYearNotFound(command.FiscalYearStart));
        }

        if (command.PriorStart >= command.FiscalYearStart || command.PriorStart < command.FiscalYearStart.AddMonths(-MaxPriorMonths))
        {
            errors.Add(new TypedError(
                AnnualReportErrors.ComparativesPeriodInvalid,
                $"The prior year must start before {ErrorArgs.Date(command.FiscalYearStart)} and last at most {MaxPriorMonths} months; it starts on {ErrorArgs.Date(command.PriorStart)}.",
                "priorStart",
                "comparatives-valid",
                args: ErrorArgs.Of(("priorStart", ErrorArgs.Date(command.PriorStart)), ("fiscalYearStart", ErrorArgs.Date(command.FiscalYearStart)))));
        }

        var mappable = AnnualReportVersions.Mappable(latest).Select(l => l.Code).ToHashSet(StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var amounts = command.Amounts ?? [];
        for (var i = 0; i < amounts.Count; i++)
        {
            var amount = amounts[i];
            var line = amount?.Line ?? string.Empty;
            if (!mappable.Contains(line))
            {
                errors.Add(LineUnknown(line, command.Definition, $"amounts[{i}].line"));
            }
            else if (!seen.Add(line))
            {
                errors.Add(new TypedError(
                    AnnualReportErrors.ComparativesDuplicateLine,
                    $"Line {line} is listed twice.",
                    $"amounts[{i}].line",
                    "comparatives-valid",
                    args: ErrorArgs.Of(("line", line))));
            }

            if (amount is not null && decimal.Round(amount.Amount, 2) != amount.Amount)
            {
                var text = amount.Amount.ToString(System.Globalization.CultureInfo.InvariantCulture);
                errors.Add(new TypedError(
                    AnnualReportErrors.AmountPrecision,
                    $"The amount {text} has more than two decimals.",
                    $"amounts[{i}].amount",
                    "comparatives-valid",
                    args: ErrorArgs.Of(("amount", text))));
            }
        }

        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        // Amounts keep the order given (the spec's record keeps the caller's order); the same figures again save nothing.
        var stream = AnnualReportStreams.Comparatives(company, command.Definition, command.FiscalYearStart);
        var state = new AnnualReportComparativesState(command.PriorStart, command.FiscalYearStart.AddDays(-1), [.. amounts]);
        var saved = reads.Get<AnnualReportComparativesState>(stream);
        var unchanged = saved is not null
            && saved.PriorStart == state.PriorStart
            && saved.PriorEnd == state.PriorEnd
            && saved.Amounts.Select(a => (a.Line, a.Amount)).SequenceEqual(state.Amounts.Select(a => (a.Line, a.Amount)));
        return unchanged ? Decision.None : Decision.Save(stream, state);
    }

    /// <summary>The newest version of the definition the slot offers the company, or null when none has the code.</summary>
    private static AnnualReportDefinition? Latest(IReadContext reads, CompanyId company, string? code)
    {
        if (string.IsNullOrEmpty(code))
        {
            return null;
        }

        var country = reads.Use<CompanyState, string?>(FinanceStreams.Company(company), s => s?.Country) ?? string.Empty;
        var offered = reads.Provide(AnnualReportSlots.Definitions, new AnnualReportDefinitionRequest(company, country)) ?? [];
        return AnnualReportVersions.Latest(offered, code);
    }

    public static TypedError DefinitionUnknown(string? definition) => new(
        AnnualReportErrors.DefinitionUnknown,
        $"No annual report {definition} is available to this company.",
        "definition",
        "definition-offered",
        args: ErrorArgs.Of(("definition", definition)));

    public static TypedError FiscalYearNotFound(DateOnly start) => new(
        AnnualReportErrors.FiscalYearNotFound,
        $"No fiscal year starts on {ErrorArgs.Date(start)}.",
        "fiscalYearStart",
        "fiscal-year-exists",
        new SuggestedCommand(ContractNameAttribute.Of(typeof(OpenFiscalYear))!, "Open the fiscal year first."),
        ErrorArgs.Of(("start", ErrorArgs.Date(start))));

    private static TypedError LineUnknown(string line, string definition, string field) => new(
        AnnualReportErrors.LineUnknown,
        $"{line} is not a line of {definition} that accounts can feed.",
        field,
        "line-mappable",
        args: ErrorArgs.Of(("line", line), ("definition", definition)));

    private static TypedError AccountNotFound(string? account, string field) => new(
        FinanceErrors.AccountNotFound,
        $"Account '{account}' does not exist.",
        field,
        "account-exists",
        new SuggestedCommand(ContractNameAttribute.Of(typeof(CreateAccount))!, "Create the account first."),
        ErrorArgs.Of(("account", account)));
}
