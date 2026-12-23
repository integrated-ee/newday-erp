using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Host;
using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Modules.Reporting;

/// <summary>
/// The reporting module (spec docs/specs/slice-4/reporting.md): report definitions as versioned master data
/// (<c>reporting.define-report</c>) and, through <see cref="ReportService"/>, the standard statements, G/L detail and
/// aged reports. Country-neutral; needs finance (accounts, fiscal years, dimensions) and payments (open items). Its
/// routes (<c>/reports/...</c>) reach the host through <see cref="IHostedModule"/>.
/// </summary>
public sealed class ReportingModule : IHostedModule
{
    /// <summary>The module's name.</summary>
    public const string ModuleName = "reporting";

    /// <summary>
    /// The Reports page in the navigation (spec docs/specs/reports-and-navigation-ui.md RN62): a page view, in the
    /// Finance section for people who may read reports.
    /// </summary>
    internal const string ReportsView = """
        {
          "id": "reporting.reports",
          "version": 1,
          "kind": "page",
          "title": { "et": "Aruanded", "en": "Reports" },
          "page": "reports",
          "section": { "id": "finance", "title": { "en": "Finance", "et": "Finants" }, "order": 30 },
          "navOrder": 40,
          "scope": "reporting.read",
          "keywords": {
            "en": ["report", "trial balance", "balance sheet", "income statement", "aged"],
            "et": ["aruanne", "proovibilanss", "bilanss", "kasumiaruanne", "võlgnevused"]
          }
        }
        """;

    /// <summary>
    /// The Annual report page in the navigation (spec docs/specs/annual-report.md AR60): a page view in the Finance section,
    /// after VAT returns, for people who may read reports. Country-neutral, like its keywords.
    /// </summary>
    internal const string AnnualReportView = """
        {
          "id": "reporting.annual-report",
          "version": 1,
          "kind": "page",
          "title": { "en": "Annual report", "et": "Majandusaasta aruanne" },
          "page": "annual-report",
          "section": { "id": "finance", "title": { "en": "Finance", "et": "Finants" }, "order": 30 },
          "navOrder": 47,
          "scope": "reporting.read",
          "keywords": {
            "en": ["annual report", "annual accounts", "financial statements", "xbrl"],
            "et": ["majandusaasta aruanne", "aastaaruanne", "raamatupidamise aastaaruanne", "xbrl"]
          }
        }
        """;

    /// <inheritdoc />
    public string Name => ModuleName;

    /// <inheritdoc />
    public void Register(IModuleBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.About(ModuleTexts.About(null, "Reporting", "Aruandlus", "Financial statements, G/L detail and aged reports.", "Finantsaruanded, pearaamatu detail ja võlgnevuste aruanded."));
        builder
            .Record<ReportDefinitionState>(ReportingStreams.DefinitionCategory)
            .SyncProjection<ReportingChartState>(ReportingStreams.ChartCategory, [typeof(AccountCreated), typeof(AccountUpdated)], ReportingChart.Key, ReportingChart.Apply)
            .Handle<DefineReport>(ReportingHandlers.Define)
            .View(ReportsView);

        // The annual report (docs/specs/annual-report.md, increments A and C): the company's mapping overrides and entered
        // comparatives as versioned records, their commands, the account-line decision rule (#549), and the filings a person
        // records, a stream per definition and year with the exact files. The definitions and the format are chained slots a
        // localization provides; the core knows no country.
        builder
            .Record<AnnualReportMappingState>(AnnualReportStreams.MappingCategory)
            .Record<AnnualReportComparativesState>(AnnualReportStreams.ComparativesCategory)
            .Handle<SetAnnualReportMapping>(AnnualReportHandlers.SetMapping)
            .Handle<SetAnnualReportComparatives>(AnnualReportHandlers.SetComparatives)
            .Event<AnnualReportFiledByHand>()
            .Projection<AnnualReportYearState>(AnnualReportStreams.YearCategory, AnnualReportFilings.Apply)
            .SyncProjection<AnnualReportFiledRow>(AnnualReportStreams.FiledCategory, [typeof(AnnualReportFiledByHand)], AnnualReportCountry.Key, AnnualReportCountry.Apply)
            .Validate(new AnnualReportCountry())
            .Handle<RecordAnnualReportFiling>(AnnualReportFilings.Record)
            .RecordRead(RecordReadDefinition.For<AnnualReportYearView>(AnnualReportReadNames.Year, AnnualReportStreams.YearCategory, AnnualReportFilings.ReadYearAsync) with
            {
                TitleField = "id",
                History = true,
            })
            .View(AnnualReportView)
            .DecisionRule(
                AnnualReportSlots.Line,
                ModuleTexts.Of("Annual report line of an account", "Konto rida majandusaasta aruandes"),
                ModuleTexts.Of(
                    "Which line of an annual report definition an account feeds: the company's mapping row, else the definition's default mapping.",
                    "Millisele majandusaasta aruande vormi reale konto läheb: ettevõtte vastavus, muidu vormi vaikimisi vastavus."));

        // The routes, declared so the generated OpenAPI and MCP read tools describe them (spec generated-module-routes).
        foreach (var endpoint in ReportingEndpoints.All)
        {
            builder.Endpoint(endpoint);
        }
    }

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, HostedModuleContext context)
    {
        // Reports read through the host's kernel; the module adds no services of its own.
    }

    /// <inheritdoc />
    public void MapRoutes(IEndpointRouteBuilder routes) => ReportingServer.MapRoutes(routes);
}

/// <summary>
/// The accounts of a company's chart with their categories, folded from the finance account events, so
/// <c>reporting.define-report</c> can check coverage: one row per company in <see cref="ReportingStreams.ChartCategory"/>,
/// each account with its category as last created or updated (a synchronous projection of several events, ADR 0017).
/// </summary>
/// <param name="Accounts">The accounts in ordinal order.</param>
public sealed record ReportingChartState(IReadOnlyList<ChartAccount> Accounts);

/// <summary>The folds of <see cref="ReportingChartState"/>. Pure.</summary>
internal static class ReportingChart
{
    /// <summary>The row key: the company part of the account stream's key.</summary>
    public static string? Key(StreamId stream, Event @event)
    {
        var colon = stream.Key.IndexOf(':', StringComparison.Ordinal);
        return colon > 0 ? stream.Key[..colon] : null;
    }

    public static ReportingChartState? Apply(ReportingChartState? state, SyncFoldInput input) => input.Event switch
    {
        AccountCreated created => With(state, created.No, created.Category),
        AccountUpdated updated => With(state, updated.No, updated.Category),
        _ => state,
    };

    private static ReportingChartState With(ReportingChartState? state, string no, AccountCategory category) =>
        new([.. (state?.Accounts ?? []).Where(a => !string.Equals(a.No, no, StringComparison.Ordinal)).Append(new ChartAccount(no, category)).OrderBy(a => a.No, StringComparer.Ordinal)]);
}

/// <summary>The handler of <c>reporting.define-report</c>. Pure.</summary>
internal static class ReportingHandlers
{
    public static Decision Define(DefineReport command, IReadContext reads)
    {
        var company = reads.Context.Company;
        var state = new ReportDefinitionState(command.Code, command.Name, command.Rows, command.Columns, command.Coverage, command.BalanceCheck, command.Translations);
        var (compiled, errors) = DefinitionCompiler.Compile(state, new ReadContextDimensions(reads, company));
        if (compiled is null)
        {
            return Decision.Refuse(errors);
        }

        var chart = reads.Get<ReportingChartState>(ReportingStreams.Chart(company))?.Accounts ?? [];
        var coverage = DefinitionCompiler.CoverageErrors(compiled, chart);
        return coverage.Count > 0
            ? Decision.Refuse(coverage)
            : Decision.Save(ReportingStreams.Definition(company, command.Code), state);
    }

    /// <summary>The slot (1–4) <paramref name="dimension"/> fills, or null.</summary>
    public static int? Slot(GlobalDimensionsState? globals, string dimension) =>
        globals is null ? null
        : string.Equals(globals.Global1, dimension, StringComparison.Ordinal) ? 1
        : string.Equals(globals.Global2, dimension, StringComparison.Ordinal) ? 2
        : string.Equals(globals.Global3, dimension, StringComparison.Ordinal) ? 3
        : string.Equals(globals.Global4, dimension, StringComparison.Ordinal) ? 4
        : null;

    /// <summary>The company's dimensions as a handler reads them (each read recorded).</summary>
    private sealed class ReadContextDimensions(IReadContext reads, CompanyId company) : IDimensionLookup
    {
        public bool Exists(string dimension) => reads.Get<DimensionState>(FinanceStreams.Dimension(company, dimension)) is not null;

        public int? GlobalSlot(string dimension) => Slot(reads.Get<GlobalDimensionsState>(FinanceStreams.GlobalDimensions(company)), dimension);

        public bool ValueExists(string dimension, string value) => reads.Get<DimensionValueState>(FinanceStreams.DimensionValue(company, dimension, value)) is not null;
    }
}
