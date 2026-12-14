using System.Globalization;
using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Modules.Ledger;

/// <summary>
/// The fiscal year list and record (docs/specs/year-end-close.md section 9, increment B): finance's fiscal years with the
/// ledger's year-end state. Reads only; the commands are <see cref="CloseFiscalYear"/>, <see cref="ReopenFiscalYear"/> and
/// <see cref="HardCloseFiscalYear"/>. <c>closedAt</c> is the commit time of the holding <c>year-end.closed</c> event (its
/// envelope, read through <see cref="IStreamLog"/>), <c>closedBy</c> the actor that close ran as, kept with its closing
/// entry (decision 22).
/// </summary>
internal static class YearEndReads
{
    /// <summary>The fiscal year list (grid <c>fiscal-year.list</c>).</summary>
    public const string List = "fiscal-year.list";

    /// <summary>The fiscal year record (<c>/records/fiscal-year/{start yyyy-MM-dd}</c>).</summary>
    public const string Entity = "fiscal-year";

    /// <summary>A company has a few dozen fiscal years at most; the cap only guards the read.</summary>
    private const int MaxRows = 1000;

    /// <summary>The grid view: in the Finance section after the currencies (navOrder 60), for setup admins as the period list.</summary>
    public const string View = """
        {
          "id": "fiscal-year.list",
          "version": 1,
          "kind": "grid",
          "title": { "et": "Majandusaastad", "en": "Fiscal years" },
          "query": "fiscal-year.list",
          "section": { "id": "finance", "title": { "en": "Finance", "et": "Finants" }, "order": 30 },
          "navOrder": 60,
          "scope": "setup.admin",
          "columns": [
            { "field": "start" },
            { "field": "end" },
            { "field": "status" },
            { "field": "documentNo" },
            { "field": "result" },
            { "field": "closedAt" },
            { "field": "closedBy" }
          ],
          "filters": [
            { "field": "status" }
          ]
        }
        """;

    /// <summary>A fiscal year's status as rows and records show it (the wire form of <see cref="YearEndStatus"/>).</summary>
    internal static class Status
    {
        public const string Open = "open";
        public const string Closed = "closed";
        public const string HardClosed = "hard-closed";
    }

    internal static IModuleBuilder Register(IModuleBuilder builder) =>
        builder
            .RecordRead(RecordReadDefinition.For<FiscalYearView>(Entity, LedgerStreams.YearEndCategory, ReadAsync) with
            {
                // The record is the fiscal year's (its finance row), shown at its year-end stream, closed or not (#745).
                Locate = async (scope, id, ct) => await FiscalYearAsync(scope, id, ct).ConfigureAwait(false) is { } year ? LedgerStreams.YearEnd(scope.Company, year.Start) : null,
                TitleField = "start",
                StatusField = "status",
                History = true,
                Actions =
                [
                    new RecordAction(
                        LedgerRules.Name<CloseFiscalYear>(),
                        new Dictionary<string, string> { ["start"] = "$self" },
                        Labels("Close year", "Sulge majandusaasta"),
                        WhenField: "status",
                        WhenEquals: Status.Open),
                    new RecordAction(
                        LedgerRules.Name<ReopenFiscalYear>(),
                        new Dictionary<string, string> { ["start"] = "$self" },
                        Labels("Reopen year", "Ava majandusaasta uuesti"),
                        WhenField: "status",
                        WhenEquals: Status.Closed),
                    new RecordAction(
                        LedgerRules.Name<HardCloseFiscalYear>(),
                        new Dictionary<string, string> { ["start"] = "$self" },
                        Labels("Hard close", "Lukusta majandusaasta"),
                        WhenField: "status",
                        WhenEquals: Status.Closed),
                ],
            })
            .Query(QueryDefinition.For<FiscalYearRow>(List, Entity, ListAsync))
            .View(View);

    private static Dictionary<string, string> Labels(string en, string et) => new(StringComparer.Ordinal) { ["en"] = en, ["et"] = et };

    private static async Task<QueryPage> ListAsync(ReadScope scope, QueryRequest request, CancellationToken cancellationToken)
    {
        var years = (await scope.AllStatesWithinCapAsync(FinanceStreams.FiscalYearCategory, scope.CompanyPrefix, MaxRows, cancellationToken).ConfigureAwait(false))
            .Select(r => r.State)
            .OfType<FiscalYearState>()
            .OrderBy(y => y.Start);
        var rows = new List<FiscalYearRow>();
        foreach (var year in years)
        {
            rows.Add((await RowAsync(scope, year, cancellationToken).ConfigureAwait(false)).Row);
        }

        return ListPaging.Page(scope, rows, request);
    }

    /// <summary>The fiscal year a record id (its first day, <c>yyyy-MM-dd</c>) names; null when the company has none starting then.</summary>
    private static async Task<FiscalYearState?> FiscalYearAsync(ReadScope scope, string id, CancellationToken cancellationToken) =>
        DateOnly.TryParseExact(id, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var start)
        && (await scope.State.GetStateAsync(scope.Tenant, FinanceStreams.FiscalYear(scope.Company, start.Year), cancellationToken).ConfigureAwait(false))?.State is FiscalYearState year
        && year.Start == start
            ? year
            : null;

    private static async Task<RecordSnapshot?> ReadAsync(ReadScope scope, string id, CancellationToken cancellationToken)
    {
        if (await FiscalYearAsync(scope, id, cancellationToken).ConfigureAwait(false) is not { } year)
        {
            return null;
        }

        var (row, version) = await RowAsync(scope, year, cancellationToken).ConfigureAwait(false);
        var calendar = (await scope.State.GetStateAsync(scope.Tenant, Periods.Calendar(scope.Company), cancellationToken).ConfigureAwait(false))?.State as PeriodCalendar;
        var periods = (calendar?.Periods ?? [])
            .Where(p => year.Start <= p.Start && p.End <= year.End)
            .Select(p => new FiscalYearPeriodView(p.Start, p.End, PeriodStatusCode(p.Status)))
            .ToArray();
        return new RecordSnapshot(
            LedgerStreams.YearEnd(scope.Company, year.Start),
            version,
            new FiscalYearView(row.Start, row.End, row.Status, row.DocumentNo, row.Result, row.ClosedAt, row.ClosedBy, periods));
    }

    /// <summary>A fiscal year's row and its year-end stream's version (0 before its first close).</summary>
    private static async Task<(FiscalYearRow Row, long Version)> RowAsync(ReadScope scope, FiscalYearState year, CancellationToken cancellationToken)
    {
        var stream = LedgerStreams.YearEnd(scope.Company, year.Start);
        var row = await scope.State.GetStateAsync(scope.Tenant, stream, cancellationToken).ConfigureAwait(false);
        var state = row?.State as YearEndState;
        var status = state?.Status switch
        {
            YearEndStatus.Closed => Status.Closed,
            YearEndStatus.HardClosed => Status.HardClosed,
            _ => Status.Open,
        };
        if (state is null || state.Status == YearEndStatus.Open)
        {
            return (new FiscalYearRow(ErrorArgs.Date(year.Start), year.Start, year.End, status, null, null, null, null), row?.Version ?? 0);
        }

        // The close that holds is the stream's last year-end.closed: its envelope's commit time, and the actor kept with it.
        var closedAt = scope.State is IStreamLog log
            ? (await log.ReadStreamAsync(scope.Tenant, stream, cancellationToken).ConfigureAwait(false)).LastOrDefault(e => e.Event is YearClosed)?.CommittedAt
            : null;
        var closing = (await scope.State.GetStateAsync(scope.Tenant, YearEndHandlers.ClosingOf(scope.Company, year.Start), cancellationToken).ConfigureAwait(false))?.State as YearEndClosing;
        return (new FiscalYearRow(ErrorArgs.Date(year.Start), year.Start, year.End, status, state.DocumentNo, closing?.Result, closedAt, closing?.ClosedBy), row!.Version);
    }

    private static string PeriodStatusCode(PeriodStatus status) => status switch
    {
        PeriodStatus.SoftClosed => "soft-closed",
        PeriodStatus.Closed => "closed",
        _ => "open",
    };
}

/// <summary>A row of the fiscal year list (<c>fiscal-year.list</c>): one opened fiscal year, oldest first.</summary>
/// <param name="Id">The year's first day, <c>yyyy-MM-dd</c> (the record id).</param>
/// <param name="Start">The year's first day.</param>
/// <param name="End">The year's last day.</param>
/// <param name="Status"><c>open</c>, <c>closed</c> or <c>hard-closed</c>.</param>
/// <param name="DocumentNo">The holding closing entry's document number, or null (open, or closed without an entry).</param>
/// <param name="Result">The closed result (a profit positive): null while open, 0.00 for a close without an entry.</param>
/// <param name="ClosedAt">When the holding close committed (UTC), or null while open.</param>
/// <param name="ClosedBy">Who ran the holding close (the actor id), or null while open.</param>
[Label("en", "Fiscal years")]
[Label("et", "Majandusaastad")]
public sealed record FiscalYearRow(
    [Hidden] string Id,
    [Label("en", "Start"), Label("et", "Algus"), Sortable(SortOrder.Ascending)] DateOnly Start,
    [Label("en", "End"), Label("et", "Lõpp")] DateOnly End,
    [Label("en", "Status"), Label("et", "Olek"), Filter,
     Option("open", "en", "Open"), Option("open", "et", "Avatud"),
     Option("closed", "en", "Closed"), Option("closed", "et", "Suletud"),
     Option("hard-closed", "en", "Hard-closed"), Option("hard-closed", "et", "Lõplikult suletud")] string Status,
    [Label("en", "Closing entry"), Label("et", "Sulgemiskanne"), ExplainDocument("documentNo")] string? DocumentNo,
    [Label("en", "Result"), Label("et", "Tulem"), Money] decimal? Result,
    [Label("en", "Closed at"), Label("et", "Suletud")] DateTimeOffset? ClosedAt,
    [Label("en", "Closed by"), Label("et", "Sulgeja")] string? ClosedBy);

/// <summary>A fiscal year as its record shows it (<c>GET /records/fiscal-year/{start}</c>): the list's fields and its periods.</summary>
/// <param name="Start">The year's first day.</param>
/// <param name="End">The year's last day.</param>
/// <param name="Status"><c>open</c>, <c>closed</c> or <c>hard-closed</c>.</param>
/// <param name="DocumentNo">The holding closing entry's document number, or null.</param>
/// <param name="Result">The closed result, or null while open.</param>
/// <param name="ClosedAt">When the holding close committed (UTC), or null.</param>
/// <param name="ClosedBy">Who ran the holding close, or null.</param>
/// <param name="Periods">The year's accounting periods, oldest first.</param>
[Label("en", "Fiscal year")]
[Label("et", "Majandusaasta")]
public sealed record FiscalYearView(
    [Label("en", "Start"), Label("et", "Algus"), Importance(FieldImportance.Primary)] DateOnly Start,
    [Label("en", "End"), Label("et", "Lõpp"), Importance(FieldImportance.Primary)] DateOnly End,
    [Label("en", "Status"), Label("et", "Olek"),
     Option("open", "en", "Open"), Option("open", "et", "Avatud"),
     Option("closed", "en", "Closed"), Option("closed", "et", "Suletud"),
     Option("hard-closed", "en", "Hard-closed"), Option("hard-closed", "et", "Lõplikult suletud")] string Status,
    [Label("en", "Closing entry"), Label("et", "Sulgemiskanne"), ExplainDocument("documentNo")] string? DocumentNo,
    [Label("en", "Result"), Label("et", "Tulem"), Money, Importance(FieldImportance.Primary)] decimal? Result,
    [Label("en", "Closed at"), Label("et", "Suletud")] DateTimeOffset? ClosedAt,
    [Label("en", "Closed by"), Label("et", "Sulgeja")] string? ClosedBy,
    [Label("en", "Periods"), Label("et", "Perioodid")] IReadOnlyList<FiscalYearPeriodView> Periods);

/// <summary>An accounting period of a fiscal year's record.</summary>
/// <param name="Start">First day.</param>
/// <param name="End">Last day.</param>
/// <param name="Status"><c>open</c>, <c>soft-closed</c> or <c>closed</c>.</param>
public sealed record FiscalYearPeriodView(
    [Label("en", "Starting date"), Label("et", "Alguskuupäev")] DateOnly Start,
    [Label("en", "Ending date"), Label("et", "Lõppkuupäev")] DateOnly End,
    [Label("en", "Status"), Label("et", "Olek"),
     Option("open", "en", "Open"), Option("open", "et", "Avatud"),
     Option("soft-closed", "en", "Soft-closed"), Option("soft-closed", "et", "Osaliselt suletud"),
     Option("closed", "en", "Closed"), Option("closed", "et", "Suletud")] string Status);
