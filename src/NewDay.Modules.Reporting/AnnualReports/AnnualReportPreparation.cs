using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Modules.Reporting;

/// <summary>
/// What a report needs from committed state besides the books (docs/specs/annual-report.md decision 8), read through one
/// <see cref="IReadContext"/>: by the read's committed context and by the filing handler alike.
/// </summary>
/// <param name="Version">The version in force on the filing date; null only when refused.</param>
/// <param name="Year">The fiscal year.</param>
/// <param name="PriorBooks">The fiscal year that contains the day before the year, or null.</param>
/// <param name="Entered">The entered comparatives, or null when there are none.</param>
/// <param name="Rows">The company's mapping rows.</param>
/// <param name="Format">The format of the version, or null when no installed module writes it.</param>
/// <param name="Filer">The company.</param>
/// <param name="Refusals">Why there is no report; empty when there is one.</param>
internal sealed record AnnualReportSetup(
    AnnualReportDefinition? Version,
    AnnualReportYear Year,
    FiscalYearState? PriorBooks,
    AnnualReportComparativesState? Entered,
    IReadOnlyList<AnnualReportMappingRow> Rows,
    IAnnualReportFormat? Format,
    AnnualReportFiler Filer,
    IReadOnlyList<TypedError> Refusals);

/// <summary>
/// The steps the preview (<see cref="AnnualReportReader"/>) and the handler of <c>annual-report.record-filing</c> share, so
/// both write the same file from the same books (docs/specs/annual-report.md decisions 8 and 15). Pure.
/// </summary>
internal static class AnnualReportPreparation
{
    /// <summary>Loads the setup of a report, or its refusal.</summary>
    /// <param name="reads">The read context.</param>
    /// <param name="company">The company.</param>
    /// <param name="definition">The definition's code.</param>
    /// <param name="fiscalYearStart">The fiscal year's first day.</param>
    /// <param name="on">The filing date.</param>
    /// <param name="toFile">True to refuse a year that has not ended on <paramref name="on"/> (decision 12); a preview only warns.</param>
    public static AnnualReportSetup Load(IReadContext reads, CompanyId company, string? definition, DateOnly fiscalYearStart, DateOnly on, bool toFile = false)
    {
        AnnualReportSetup Refused(params IReadOnlyList<TypedError> errors) => new(
            null, new AnnualReportYear(fiscalYearStart, fiscalYearStart), null, null, [], null, new AnnualReportFiler(string.Empty, null, string.Empty), errors);

        var offered = Offered(reads, company);
        var code = definition ?? string.Empty;
        var versions = AnnualReportVersions.Of(offered, code);
        if (versions.Count == 0)
        {
            return Refused(AnnualReportHandlers.DefinitionUnknown(definition));
        }

        if (reads.Get<FiscalYearState>(FinanceStreams.FiscalYear(company, fiscalYearStart.Year)) is not { } year || year.Start != fiscalYearStart)
        {
            return Refused(AnnualReportHandlers.FiscalYearNotFound(fiscalYearStart));
        }

        if (toFile && on <= year.End)
        {
            return Refused(YearNotEnded(year.End, on));
        }

        if (AnnualReportVersions.Pick(offered, code, on) is not { } version)
        {
            return Refused(new TypedError(
                AnnualReportErrors.NoVersion,
                $"The annual report {code} has no version in force on {ErrorArgs.Date(on)}; the first applies from {ErrorArgs.Date(versions[0].ValidFrom)}.",
                "on",
                "version-in-force",
                args: ErrorArgs.Of(("definition", code), ("on", ErrorArgs.Date(on)), ("first", ErrorArgs.Date(versions[0].ValidFrom)))));
        }

        // A form whose totals the server or the browser cannot compute gives no report at all (decision 2).
        if (AnnualReportDefinitionCheck.Check(version) is { Count: > 0 } unusable)
        {
            return Refused(unusable);
        }

        var entered = reads.Get<AnnualReportComparativesState>(AnnualReportStreams.Comparatives(company, code, fiscalYearStart));
        var priorBooks = FiscalYears.Containing(reads, company, fiscalYearStart.AddDays(-1));
        var rows = reads.Get<AnnualReportMappingState>(AnnualReportStreams.Mapping(company, code))?.Rows ?? [];
        var state = reads.Get<CompanyState>(FinanceStreams.Company(company));
        var details = reads.Get<CompanyDetails>(FinanceStreams.CompanyDetails(company));
        var filer = new AnnualReportFiler(
            details?.LegalName ?? state?.Name ?? string.Empty,
            details is not null ? Blank(details.RegistrationNumber) : Blank(state?.RegistrationNo),
            state?.Country ?? string.Empty);
        var format = reads.Provide(AnnualReportSlots.Format, new AnnualReportFormatRequest(version.FormatCode));
        return new AnnualReportSetup(
            version,
            new AnnualReportYear(year.Start, year.End),
            priorBooks,
            entered is { Amounts.Count: > 0 } ? entered : null,
            rows,
            format,
            filer,
            []);
    }

    /// <summary>What the definitions slot offers the company for its country.</summary>
    /// <param name="reads">The read context.</param>
    /// <param name="company">The company.</param>
    public static IReadOnlyList<AnnualReportDefinition> Offered(IReadContext reads, CompanyId company)
    {
        var country = reads.Use<CompanyState, string?>(FinanceStreams.Company(company), s => s?.Country) ?? string.Empty;
        return reads.Provide(AnnualReportSlots.Definitions, new AnnualReportDefinitionRequest(company, country)) ?? [];
    }

    /// <summary>The fiscal year has not ended on the filing date: a warning of the preview, the filing's refusal.</summary>
    /// <param name="end">The year's last day.</param>
    /// <param name="on">The filing date.</param>
    public static TypedError YearNotEnded(DateOnly end, DateOnly on) => new(
        AnnualReportErrors.YearNotEnded,
        $"The fiscal year ends on {ErrorArgs.Date(end)}; on {ErrorArgs.Date(on)} it has not ended yet.",
        "on",
        "year-ended",
        args: ErrorArgs.Of(("end", ErrorArgs.Date(end)), ("on", ErrorArgs.Date(on))));

    /// <summary>
    /// The accounts with an amount in a column (decision 10): a balance for balance sheet accounts, the year's change for
    /// income and expense. The line rule is asked for these and no others.
    /// </summary>
    /// <param name="chart">The accounts.</param>
    /// <param name="columns">The columns from the books.</param>
    public static HashSet<string> Asked(IReadOnlyList<AnnualReportAccount> chart, IEnumerable<AnnualReportLegTotals> columns)
    {
        var categories = chart.ToDictionary(a => a.Number, a => a.Category, StringComparer.Ordinal);
        var asked = new HashSet<string>(StringComparer.Ordinal);
        foreach (var column in columns)
        {
            var opening = Sum(column.Opening);
            var movement = Sum(column.Movement);
            foreach (var account in opening.Keys.Concat(movement.Keys).Distinct(StringComparer.Ordinal))
            {
                var moved = movement.GetValueOrDefault(account);
                var amount = categories.TryGetValue(account, out var category) && AnnualReportLineRule.StatementOf(category) == StatementKind.ChangeOverYear
                    ? moved
                    : opening.GetValueOrDefault(account) + moved;
                if (amount != 0m)
                {
                    asked.Add(account);
                }
            }
        }

        return asked;
    }

    /// <summary>What the line rule is asked for each of <paramref name="accounts"/> (decision 3).</summary>
    /// <param name="company">The company.</param>
    /// <param name="version">The definition version.</param>
    /// <param name="accounts">The accounts.</param>
    /// <param name="rows">The company's mapping rows.</param>
    public static IReadOnlyList<AnnualReportLineRequest> LineRequests(
        CompanyId company, AnnualReportDefinition version, IReadOnlyList<AnnualReportAccount> accounts, IReadOnlyList<AnnualReportMappingRow> rows)
    {
        var lines = AnnualReportVersions.Mappable(version);
        var companyRows = rows.ToDictionary(r => r.Account, r => r.Line, StringComparer.Ordinal);
        return [.. accounts.Select(a => new AnnualReportLineRequest(
            company,
            version.Code,
            version.ValidFrom,
            a.Number,
            a.Name,
            a.Category,
            companyRows.GetValueOrDefault(a.Number),
            AnnualReportVersions.DefaultLine(version, a.Number, a.Category),
            lines))];
    }

    /// <summary>The prior column (decision 9): the entered record, else the books, else none.</summary>
    /// <param name="setup">The setup.</param>
    /// <param name="books">The prior year's legs, when it comes from the books.</param>
    public static AnnualReportColumnInput? Prior(AnnualReportSetup setup, AnnualReportLegTotals? books) =>
        setup.Entered is { } entered
            ? new AnnualReportColumnInput(new AnnualReportYear(entered.PriorStart, entered.PriorEnd), AnnualReportComparativesSource.Entered, null, entered.Amounts)
            : setup.PriorBooks is { } prior && books is not null
                ? new AnnualReportColumnInput(new AnnualReportYear(prior.Start, prior.End), AnnualReportComparativesSource.Books, books, null)
                : null;

    /// <summary>The file of the computed report with every error, the computation's first; no file when there is an error (decision 13).</summary>
    /// <param name="setup">The setup.</param>
    /// <param name="prior">The prior column, or null.</param>
    /// <param name="computed">The computed report.</param>
    /// <param name="on">The filing date.</param>
    public static AnnualReportFormatResult Write(AnnualReportSetup setup, AnnualReportColumnInput? prior, AnnualReportComputed computed, DateOnly on)
    {
        var version = setup.Version!;
        var errors = new List<TypedError>(computed.Errors);
        AnnualReportFile? file = null;
        if (setup.Format is not { } format)
        {
            errors.Add(new TypedError(
                AnnualReportErrors.FormatUnavailable,
                $"No installed module writes the annual report format {version.FormatCode}.",
                "definition",
                "format-installed",
                args: ErrorArgs.Of(("format", version.FormatCode))));
        }
        else
        {
            try
            {
                var written = format.Write(new AnnualReportFormatInput(version, setup.Year, prior?.Year, computed.Statements, setup.Filer, on));
                errors.AddRange(written.Errors ?? []);
                file = written.File;
                if (file is null && errors.Count == 0)
                {
                    const string reason = "it answered neither a file nor an error.";
                    errors.Add(new TypedError(
                        AnnualReportErrors.FormatInvalid,
                        $"The annual report format {version.FormatCode} wrote no file: {reason}",
                        "definition",
                        "format-valid",
                        args: ErrorArgs.Of(("reason", reason))));
                }
            }
            catch (XbrlInstanceException invalid)
            {
                // A format that builds an instance the writer refuses: typed errors, not a failed request.
                errors.AddRange(invalid.Errors);
            }
        }

        return new AnnualReportFormatResult(errors.Count == 0 ? file : null, errors);
    }

    private static string? Blank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text;

    private static Dictionary<string, decimal> Sum(IEnumerable<AnnualReportAccountNet> nets)
    {
        var sums = new Dictionary<string, decimal>(StringComparer.Ordinal);
        foreach (var net in nets)
        {
            sums[net.Account] = sums.GetValueOrDefault(net.Account) + net.Net;
        }

        return sums;
    }
}
