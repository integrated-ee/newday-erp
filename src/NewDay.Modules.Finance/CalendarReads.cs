using System.Globalization;
using NewDay.Kernel;

namespace NewDay.Modules.Finance;

/// <summary>
/// The calendar screens (spec services J64): the list of the company's calendars, the calendar record with its working
/// days, hours, holiday set, company non-working days and history, the lookup a resource picks its calendar from, and
/// the list and form views.
/// </summary>
internal static class CalendarReads
{
    /// <summary>The calendar list.</summary>
    internal const string CalendarListView = """
        {
          "id": "calendar.list",
          "version": 1,
          "kind": "grid",
          "title": { "et": "Kalendrid", "en": "Calendars" },
          "query": "calendar.list",
          "section": { "id": "setup", "title": { "en": "Setup", "et": "Seadistus" }, "order": 90 },
          "navOrder": 80,
          "scope": "setup.admin",
          "columns": [
            { "field": "code" },
            { "field": "name" },
            { "field": "workingDays" },
            { "field": "hoursPerDay" },
            { "field": "holidaySet" }
          ]
        }
        """;

    /// <summary>The calendar form.</summary>
    internal const string CreateCalendarView = """
        {
          "id": "calendar.create",
          "version": 1,
          "kind": "form",
          "title": { "et": "Uus kalender", "en": "New calendar" },
          "command": "calendar.create",
          "sections": [
            { "id": "calendar", "columns": 2, "fields": [{ "field": "code" }, { "field": "name" }, { "field": "hoursPerDay" }, { "field": "holidaySet" }] },
            { "id": "days", "columns": 1, "fields": [{ "field": "workingDays" }, { "field": "nonWorkingDays" }] }
          ]
        }
        """;

    /// <summary>The most calendars a list reads per company.</summary>
    private const int MaxRows = 1000;

    /// <summary>Codes in ordinal order (docs/specs/list-usability-2.md section 1 "Orders").</summary>
    private static readonly Dictionary<string, Func<CalendarListRow, string?>> ByCode = new(StringComparer.Ordinal) { ["code"] = r => r.Code };

    internal static IModuleBuilder Register(IModuleBuilder builder) =>
        builder
            .RecordRead(RecordReadDefinition.For<CalendarView>(FinanceReadNames.Calendar, FinanceStreams.CalendarCategory, ReadCalendarAsync) with
            {
                TitleField = "name",
                History = true,
                Actions =
                [
                    new RecordAction(
                        "calendar.update",
                        new Dictionary<string, string>
                        {
                            ["code"] = "$self",
                            ["name"] = "name",
                            ["hoursPerDay"] = "hoursPerDay",
                            ["expectedVersion"] = "$version",
                        },
                        new Dictionary<string, string> { ["en"] = "Edit", ["et"] = "Muuda" }),
                ],
            })
            .Query(QueryDefinition.For<CalendarListRow>(FinanceReadNames.CalendarList, FinanceReadNames.Calendar, ListAsync))
            .Lookup(new LookupDefinition(FinanceReadNames.Calendar, LookupAsync))
            .View(CalendarListView)
            .View(CreateCalendarView);

    /// <summary>The working weekdays as short English names, Monday first, e.g. <c>Mon, Tue, Wed, Thu, Fri</c>.</summary>
    internal static string WorkingDaysText(IEnumerable<DayOfWeek> days) =>
        string.Join(", ", days.Select(d => CultureInfo.InvariantCulture.DateTimeFormat.GetAbbreviatedDayName(d)));

    private static async Task<RecordSnapshot?> ReadCalendarAsync(ReadScope scope, string id, CancellationToken cancellationToken)
    {
        if (!Rules.IsCode(id))
        {
            return null;
        }

        var stream = FinanceStreams.Calendar(scope.Company, id);
        if ((await scope.State.GetStateAsync(scope.Tenant, stream, cancellationToken).ConfigureAwait(false)) is not { State: CalendarState calendar } row)
        {
            return null;
        }

        return new RecordSnapshot(stream, row.Version, new CalendarView(
            calendar.Code,
            calendar.Name,
            WorkingDaysText(calendar.WorkingDays),
            calendar.HoursPerDay,
            calendar.HolidaySet,
            [.. calendar.NonWorkingDays.Select(d => new CalendarDayView(d))]));
    }

    private static async Task<IReadOnlyList<CalendarState>> CalendarsAsync(ReadScope scope, CancellationToken cancellationToken) =>
        [.. (await scope.AllStatesWithinCapAsync(FinanceStreams.CalendarCategory, scope.CompanyPrefix, MaxRows, cancellationToken).ConfigureAwait(false))
            .Select(r => r.State)
            .OfType<CalendarState>()];

    private static async Task<QueryPage> ListAsync(ReadScope scope, QueryRequest request, CancellationToken cancellationToken)
    {
        var rows = (await CalendarsAsync(scope, cancellationToken).ConfigureAwait(false))
            .Select(c => new CalendarListRow(c.Code, c.Code, c.Name, WorkingDaysText(c.WorkingDays), c.HoursPerDay, c.HolidaySet));
        return ListPaging.Page(scope, rows, request, r => r.Code, ByCode);
    }

    private static async Task<IReadOnlyList<LookupOption>> LookupAsync(ReadScope scope, string text, int limit, CancellationToken cancellationToken) =>
        LookupDefinition.Match(
            (await CalendarsAsync(scope, cancellationToken).ConfigureAwait(false))
                .OrderBy(c => c.Code, StringComparer.Ordinal)
                .Select(c => new LookupOption(c.Code, c.Code, c.Name)),
            text,
            limit);
}

/// <summary>A row of <see cref="FinanceReadNames.CalendarList"/>.</summary>
/// <param name="Id">The calendar code (the record id).</param>
/// <param name="Code">The code.</param>
/// <param name="Name">The name.</param>
/// <param name="WorkingDays">The working weekdays, e.g. <c>Mon, Tue, Wed, Thu, Fri</c>.</param>
/// <param name="HoursPerDay">Hours of a working day.</param>
/// <param name="HolidaySet">The holiday set, or null.</param>
[Label("en", "Calendars")]
[Label("et", "Kalendrid")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record CalendarListRow(
    [Hidden] string Id,
    [Label("en", "Code"), Label("et", "Kood"), Searchable, Sortable(SortOrder.Ascending)] string Code,
    [Label("en", "Name"), Label("et", "Nimi"), Searchable] string Name,
    [Label("en", "Working days"), Label("et", "Tööpäevad")] string WorkingDays,
    [Label("en", "Hours per day"), Label("et", "Tunde päevas"), Scale(2)] decimal HoursPerDay,
    [Label("en", "Holiday set"), Label("et", "Pühade komplekt")] string? HolidaySet);

/// <summary>A company non-working day as the calendar record shows it.</summary>
/// <param name="Date">The day.</param>
[Label("en", "Non-working day")]
[Label("et", "Puhkepäev")]
public sealed record CalendarDayView([Label("en", "Date"), Label("et", "Kuupäev")] DateOnly Date);

/// <summary>A company calendar as its record shows it (<c>GET /records/calendar/{code}</c>).</summary>
/// <param name="Code">The code.</param>
/// <param name="Name">The name.</param>
/// <param name="WorkingDays">The working weekdays, e.g. <c>Mon, Tue, Wed, Thu, Fri</c>.</param>
/// <param name="HoursPerDay">Hours of a working day.</param>
/// <param name="HolidaySet">The holiday set whose public holidays are non-working days, or null.</param>
/// <param name="NonWorkingDays">The company's own non-working days.</param>
[Label("en", "Calendar")]
[Label("et", "Kalender")]
[AgentVisible(TrustReasons.CompanyText)]
public sealed record CalendarView(
    [Label("en", "Code"), Label("et", "Kood"), Importance(FieldImportance.Primary)] string Code,
    [Label("en", "Name"), Label("et", "Nimi"), Importance(FieldImportance.Primary)] string Name,
    [Label("en", "Working days"), Label("et", "Tööpäevad"), Importance(FieldImportance.Primary)] string WorkingDays,
    [Label("en", "Hours per day"), Label("et", "Tunde päevas"), Scale(2), Importance(FieldImportance.Primary)] decimal HoursPerDay,
    [Label("en", "Holiday set"), Label("et", "Pühade komplekt")] string? HolidaySet,
    [Label("en", "Non-working days"), Label("et", "Puhkepäevad")] IReadOnlyList<CalendarDayView> NonWorkingDays);
