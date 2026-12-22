namespace NewDay.Modules.Reporting;

/// <summary>What a report catalogue entry opens (spec docs/specs/reports-and-navigation-ui.md RN1).</summary>
public enum ReportCatalogKind
{
    /// <summary>A report definition (standard or saved), run at <c>/reports/run/{code}</c>.</summary>
    Statement,

    /// <summary>The G/L detail (<c>/reports/gl-detail</c>).</summary>
    GlDetail,

    /// <summary>Aged receivables (<c>/reports/aged/receivables</c>).</summary>
    AgedReceivables,

    /// <summary>Aged payables (<c>/reports/aged/payables</c>).</summary>
    AgedPayables,

    /// <summary>The VAT reconciliation across periods (<c>/reports/vat-reconciliation</c>), with the tax returns module.</summary>
    VatReconciliation,
}

/// <summary>Which parameters a report asks for (RN1, RN2).</summary>
public enum ReportParameterKind
{
    /// <summary>A period: from and to.</summary>
    Period,

    /// <summary>One date: a statement whose every non-formula column is a balance, or an aged report.</summary>
    AsOf,
}

/// <summary>A report the company can run (RN1).</summary>
/// <param name="Kind">What it opens.</param>
/// <param name="Code">The definition's code for a statement; null otherwise.</param>
/// <param name="Name">Its name (English).</param>
/// <param name="Translations">Its name in other UI languages; empty when it has none.</param>
/// <param name="Parameters">Whether it asks for a period or one date.</param>
public sealed record ReportCatalogEntry(
    ReportCatalogKind Kind,
    string? Code,
    string Name,
    IReadOnlyList<ReportText> Translations,
    ReportParameterKind Parameters);

/// <summary>The report catalogue (spec reports-and-navigation-ui RN1, RN2).</summary>
public sealed partial class ReportService
{
    private static readonly ReportCatalogEntry GlDetailEntry = new(
        ReportCatalogKind.GlDetail, null, "G/L detail", [new("et", "Pearaamatu kanded")], ReportParameterKind.Period);

    private static readonly ReportCatalogEntry AgedReceivablesEntry = new(
        ReportCatalogKind.AgedReceivables, null, "Aged receivables", [new("et", "Nõuete vanuseline analüüs")], ReportParameterKind.AsOf);

    private static readonly ReportCatalogEntry AgedPayablesEntry = new(
        ReportCatalogKind.AgedPayables, null, "Aged payables", [new("et", "Võlgade vanuseline analüüs")], ReportParameterKind.AsOf);

    private static readonly ReportCatalogEntry VatReconciliationEntry = new(
        ReportCatalogKind.VatReconciliation, null, "VAT reconciliation", [new("et", "Käibemaksu võrdlus")], ReportParameterKind.Period);

    /// <summary>
    /// The reports the company can run: <c>TB</c>, <c>BS</c>, <c>IS</c>, the G/L detail, aged receivables, aged payables
    /// and, with the tax returns module, the VAT reconciliation; then the company's saved definitions by code (ordinal).
    /// Never another company's definitions. The order and the condition are standard-reports decision 16.
    /// </summary>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The entries in that order.</returns>
    public async Task<IReadOnlyList<ReportCatalogEntry>> CatalogAsync(CancellationToken cancellationToken = default)
    {
        var saved = (await _scope.AllStatesWithinCapAsync(ReportingStreams.DefinitionCategory, _scope.CompanyPrefix, MaxRows, cancellationToken).ConfigureAwait(false))
            .Select(r => r.State)
            .OfType<ReportDefinitionState>()
            .OrderBy(d => d.Code, StringComparer.Ordinal);
        List<ReportCatalogEntry> entries =
        [
            Statement(StandardDefinitions.Of(StandardReports.TrialBalance)!),
            Statement(StandardDefinitions.Of(StandardReports.BalanceSheet)!),
            Statement(StandardDefinitions.Of(StandardReports.IncomeStatement)!),
            GlDetailEntry,
            AgedReceivablesEntry,
            AgedPayablesEntry,
        ];
        if (_modules?.Has(InstalledModules.TaxReturns) == true)
        {
            entries.Add(VatReconciliationEntry);
        }

        entries.AddRange(saved.Select(Statement));
        return entries;
    }

    /// <summary>A definition's entry: <c>as-of</c> when every non-formula column is a balance (RN2), else <c>period</c>.</summary>
    private static ReportCatalogEntry Statement(ReportDefinitionState definition)
    {
        var amounts = definition.Columns.Where(c => c.Type != ReportColumnType.Formula).ToList();
        var asOf = amounts.Count > 0 && amounts.All(c => c.Type == ReportColumnType.Balance);
        return new ReportCatalogEntry(
            ReportCatalogKind.Statement, definition.Code, definition.Name, Texts(definition.Translations), asOf ? ReportParameterKind.AsOf : ReportParameterKind.Period);
    }

    /// <summary>Captions in other languages as a list: empty when there are none.</summary>
    private static IReadOnlyList<ReportText> Texts(IReadOnlyList<ReportText>? translations) => translations is null ? [] : [.. translations];
}
