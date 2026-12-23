using System.Globalization;
using System.Text.Json;

namespace NewDay.Kernel;

/// <summary>
/// The scheduler's surface (#38): offers the kernel's <c>schedule.create</c>, <c>schedule.update</c>,
/// <c>schedule.pause</c> and <c>schedule.resume</c> on REST, MCP and the UI (never
/// <c>schedule.record-run</c>, which only the scheduler issues), and registers the schedule list, the
/// schedule record with its runs, the run rows with their list index, and the list view (spec X62–X63). The commands,
/// the schedule records and the run streams themselves are kernel built-ins, so they exist in every
/// catalog; a distribution installs this module to show and manage them.
/// </summary>
public sealed class SchedulerModule : IModule
{
    /// <summary>The schedule list (X62).</summary>
    internal const string ScheduleListView = """
        {
          "id": "schedule.list",
          "version": 1,
          "kind": "grid",
          "title": { "et": "Ajakavad", "en": "Schedules" },
          "query": "schedule.list",
          "section": { "id": "setup", "title": { "en": "Setup", "et": "Seadistus" }, "order": 90 },
          "navOrder": 100,
          "scope": "setup.admin",
          "columns": [
            { "field": "name" },
            { "field": "commands" },
            { "field": "cron" },
            { "field": "timeZone" },
            { "field": "enabled" },
            { "field": "runAs" },
            { "field": "lastRunAt" },
            { "field": "lastOutcome" }
          ],
          "filters": [
            { "field": "enabled" },
            { "field": "lastOutcome" }
          ]
        }
        """;

    /// <inheritdoc />
    public string Name => "scheduler";

    /// <inheritdoc />
    public void Register(IModuleBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.About(ModuleTexts.About(null, "Scheduler", "Ajastaja", "Schedules that run commands at set times.", "Ajakavad, mis käivitavad käske kindlal ajal."));
        builder
            .Surface<CreateSchedule>()
            .Surface<UpdateSchedule>()
            .Surface<PauseSchedule>()
            .Surface<ResumeSchedule>()
            .SyncProjection<ScheduleRunRecorded, ScheduleRunRow>(ScheduleReadNames.RunRowCategory, RunRowKey, ApplyRun)
            .ListIndex<ScheduleRunRow>(ScheduleReadNames.RunList, ScheduleReadNames.RunRowCategory, RunEntries)
            .ListIndex<ScheduleRunState>(ScheduleReadNames.OpenRefusals, Schedules.RunCategory, OpenRefusalEntries)
            .RecordRead(RecordReadDefinition.For<ScheduleView>(ScheduleReadNames.Schedule, Schedules.Category, ReadScheduleAsync) with
            {
                TitleField = "name",
                History = true,
                Related =
                [
                    new RelatedList(
                        "runs",
                        ScheduleReadNames.RunList,
                        "schedule",
                        new Dictionary<string, string> { ["en"] = "Runs", ["et"] = "Käivitused" },
                        ["occurrence", "outcome", "count", "through", "errors"]),
                ],
                Actions =
                [
                    new RecordAction(
                        "schedule.pause",
                        new Dictionary<string, string> { ["code"] = "code" },
                        new Dictionary<string, string> { ["en"] = "Pause", ["et"] = "Peata" },
                        WhenField: "enabled",
                        WhenEquals: "true"),
                    new RecordAction(
                        "schedule.resume",
                        new Dictionary<string, string> { ["code"] = "code" },
                        new Dictionary<string, string> { ["en"] = "Resume", ["et"] = "Jätka" },
                        WhenField: "enabled",
                        WhenEquals: "false"),
                ],
            })
            .Query(QueryDefinition.For<ScheduleListRow>(ScheduleReadNames.List, ScheduleReadNames.Schedule, ListAsync))
            .Query(QueryDefinition.For<ScheduleRunRow>(ScheduleReadNames.RunList, ScheduleReadNames.Schedule, RunListAsync))
            .View(ScheduleListView);
    }

    /// <summary>The most schedules or runs a list reads per company.</summary>
    private const int MaxRows = 5000;

    /// <summary>The row of a recorded occurrence: <c>{company}:{code}:{occurrence key}</c>; a record of the same occurrence replaces it.</summary>
    internal static string? RunRowKey(StreamId stream, ScheduleRunRecorded run) =>
        CompanyOf(stream) is { } company ? company + ":" + run.Code + ":" + Schedules.OccurrenceKey(run.Occurrence) : null;

    /// <summary>A recorded occurrence as its row shows it.</summary>
    internal static ScheduleRunRow ApplyRun(ScheduleRunRow? row, ScheduleRunRecorded run) =>
        new(run.Code + ":" + Schedules.OccurrenceKey(run.Occurrence), run.Code, run.Occurrence, Outcome(run.Outcome), run.Count, run.Through, run.PlanId, Errors(run.Errors), StoredErrors(run.Errors));

    /// <summary>
    /// A run row's list entries: the company's runs and the schedule's, by occurrence; the run list reads them newest
    /// first, so one busy schedule cannot push the others' recent runs off the first page (spec X65).
    /// </summary>
    internal static IReadOnlyList<ListIndexEntry> RunEntries(StreamId row, ScheduleRunRow run)
    {
        var company = ListKeys.Company(row);
        var key = ListKeys.Moment(run.Occurrence);
        return [new(company, key), new(ListKeys.Filter(company, "schedule", run.Schedule), key)];
    }

    /// <summary>
    /// A run state's entry in <see cref="ScheduleReadNames.OpenRefusals"/> (spec currencies §8 decision 8): one, in the
    /// company's partition, while its latest outcome is Refused and not by a rejected approval, sorted by the streak's
    /// first refusal (else the last occurrence, for a state folded from records stored before #740). Whether the
    /// schedule is enabled and unsaved since is read from its record by the queue source.
    /// </summary>
    internal static IReadOnlyList<ListIndexEntry> OpenRefusalEntries(StreamId runs, ScheduleRunState state) =>
        state.LastOutcome == ScheduleRunOutcome.Refused && !ScheduleHandlers.IsRejection(state.LastErrors)
            ? [new(ListKeys.Company(runs), ListKeys.Moment(state.RefusedSince ?? state.LastOccurrence))]
            : [];

    private static async Task<RecordSnapshot?> ReadScheduleAsync(ReadScope scope, string id, CancellationToken cancellationToken)
    {
        if (!Schedules.IsValidCode(id))
        {
            return null;
        }

        var record = Schedules.Record(scope.Company, id);
        if ((await scope.State.GetStateAsync(scope.Tenant, record, cancellationToken).ConfigureAwait(false)) is not { State: ScheduleState schedule } row)
        {
            return null;
        }

        var last = await LastRunAsync(scope, schedule.Code, cancellationToken).ConfigureAwait(false);
        return new RecordSnapshot(record, row.Version, new ScheduleView(
            schedule.Code,
            schedule.Name,
            [.. schedule.Steps.Select(s => new ScheduleStepView(s.Command, s.Arguments.GetRawText()))],
            schedule.Recurrence.Cron,
            schedule.Recurrence.TimeZone ?? string.Empty,
            schedule.Enabled,
            schedule.RunAs.Id,
            schedule.RunAsOnBehalfOf?.Id,
            last?.LastOccurrence,
            last is null ? null : Outcome(last.LastOutcome),
            last is null ? null : Errors(last.LastErrors),
            last is null ? null : StoredErrors(last.LastErrors)));
    }

    private static async Task<QueryPage> ListAsync(ReadScope scope, QueryRequest request, CancellationToken cancellationToken)
    {
        var rows = new List<ScheduleListRow>();
        foreach (var state in (await scope.AllStatesAsync(Schedules.Category, scope.CompanyPrefix, MaxRows, cancellationToken).ConfigureAwait(false))
                     .Select(r => r.State)
                     .OfType<ScheduleState>())
        {
            var last = await LastRunAsync(scope, state.Code, cancellationToken).ConfigureAwait(false);
            rows.Add(new ScheduleListRow(
                state.Code,
                state.Code,
                state.Name,
                string.Join(", ", state.Steps.Select(s => s.Command)),
                state.Recurrence.Cron,
                state.Recurrence.TimeZone ?? string.Empty,
                state.Enabled,
                state.RunAs.Id,
                last?.LastOccurrence,
                last is null ? null : Outcome(last.LastOutcome)));
        }

        // By code (ordinal) unless sorted; searched, filtered and paged in memory (docs/specs/list-usability-2.md LV38).
        return ListPaging.Page(scope, rows, request, r => r.Code, new Dictionary<string, Func<ScheduleListRow, string?>>(StringComparer.Ordinal) { ["code"] = r => r.Code });
    }

    /// <summary>The recorded occurrences of the company's schedules (of one with the <c>schedule</c> filter), newest first.</summary>
    private static async Task<QueryPage> RunListAsync(ReadScope scope, QueryRequest request, CancellationToken cancellationToken)
    {
        var company = ListKeys.Company(scope.Company);
        var partition = request.Filters.GetValueOrDefault("schedule") is { } schedule ? ListKeys.Filter(company, "schedule", schedule) : company;
        return (await scope.PageAsync(request, ScheduleReadNames.RunList, partition, descending: true, cancellationToken: cancellationToken).ConfigureAwait(false))
            .ToQueryPage(r => (ScheduleRunRow)r.State);
    }

    private static async Task<ScheduleRunState?> LastRunAsync(ReadScope scope, string code, CancellationToken cancellationToken) =>
        (await scope.State.GetStateAsync(scope.Tenant, Schedules.Runs(scope.Company, code), cancellationToken).ConfigureAwait(false))?.State as ScheduleRunState;

    private static string Outcome(ScheduleRunOutcome outcome) => JsonNamingPolicy.KebabCaseLower.ConvertName(outcome.ToString());

    /// <summary>
    /// The errors as text (spec currencies §8 decision 3): <c>{code} ({field})</c>, or <c>{code}</c> without a field, joined
    /// with <c>; </c>; an error stored before #741 as it read then, <c>{code} ({field}): {message}</c>. Null when none.
    /// </summary>
    internal static string? Errors(IReadOnlyList<ScheduleRunError> errors) =>
        errors.Count == 0 ? null : string.Join("; ", errors.Select(Text));

    private static string Text(ScheduleRunError e)
    {
        var head = e.Field is null ? e.Code : $"{e.Code} ({e.Field})";
        return e.Message is null ? head : $"{head}: {e.Message}";
    }

    /// <summary>The stored errors (<see cref="ScheduleRunError.Stored"/>), or null when none.</summary>
    internal static IReadOnlyList<StoredError>? StoredErrors(IReadOnlyList<ScheduleRunError> errors) =>
        errors.Count == 0 ? null : [.. errors.Select(e => e.Stored)];

    /// <summary>The company id of a run stream key (<c>{company}:{code}</c>), or null.</summary>
    private static string? CompanyOf(StreamId stream)
    {
        var colon = stream.Key.IndexOf(':', StringComparison.Ordinal);
        return colon > 0 && Guid.TryParse(stream.Key.AsSpan(0, colon), out _) ? stream.Key[..colon] : null;
    }
}

/// <summary>Names of the scheduler's read surface.</summary>
public static class ScheduleReadNames
{
    /// <summary>The schedule record (<c>/records/schedule/{code}</c>).</summary>
    public const string Schedule = "schedule";

    /// <summary>The schedules of the company, by name; rows <see cref="ScheduleListRow"/>.</summary>
    public const string List = "schedule.list";

    /// <summary>The recorded occurrences of a schedule, newest first; rows <see cref="ScheduleRunRow"/>, filter <c>schedule</c>.</summary>
    public const string RunList = "schedule.run-list";

    /// <summary>
    /// The synchronous projection of recorded occurrences, one row per occurrence keyed <c>{company}:{code}:{occurrence key}</c>,
    /// listed by the <see cref="RunList"/> list index (docs/specs/paged-read-models.md, open question 6).
    /// </summary>
    public const string RunRowCategory = "schedule.run-row";

    /// <summary>
    /// The list index of run states whose latest outcome is Refused and whose first stored error is not
    /// <c>approval.rejected</c>: partition the company, sort key <c>RefusedSince</c> (else the last occurrence); the
    /// schedule queue source pages it (spec currencies §8 decision 8, #740).
    /// </summary>
    public const string OpenRefusals = "schedule.open-refusals";
}

/// <summary>A row of <see cref="ScheduleReadNames.List"/>.</summary>
/// <param name="Id">The schedule code (the record id).</param>
/// <param name="Code">The schedule code.</param>
/// <param name="Name">The name.</param>
/// <param name="Commands">The steps' command names, comma-separated.</param>
/// <param name="Cron">The cron expression.</param>
/// <param name="TimeZone">The time zone.</param>
/// <param name="Enabled">False while paused.</param>
/// <param name="RunAs">The id of the principal it runs as.</param>
/// <param name="LastRunAt">The last recorded occurrence, or null.</param>
/// <param name="LastOutcome">Its outcome (<c>succeeded</c>, <c>refused</c>, <c>missed</c>, <c>skipped</c>), or null.</param>
[Label("en", "Schedules")]
[Label("et", "Ajakavad")]
public sealed record ScheduleListRow(
    [Hidden] string Id,
    [Label("en", "Code"), Label("et", "Kood"), Searchable, Sortable(SortOrder.Ascending)] string Code,
    [AgentVisible(TrustReasons.CompanyText)] [Label("en", "Name"), Label("et", "Nimi"), Searchable, Sortable] string Name,
    [Label("en", "Commands"), Label("et", "Käsud")] string Commands,
    [Label("en", "Cron expression"), Label("et", "Croni avaldis")] string Cron,
    [Label("en", "Time zone"), Label("et", "Ajavöönd")] string TimeZone,
    [Label("en", "Enabled"), Label("et", "Lubatud"), Filter] bool Enabled,
    [Label("en", "Runs as"), Label("et", "Käivitaja")] string RunAs,
    [Label("en", "Last run"), Label("et", "Viimane käivitus")] DateTimeOffset? LastRunAt,
    [Label("en", "Last outcome"), Label("et", "Viimane tulemus"), Option("succeeded", "en", "Succeeded"), Option("succeeded", "et", "Õnnestus"), Option("refused", "en", "Refused"), Option("refused", "et", "Keelduti"), Option("missed", "en", "Missed"), Option("missed", "et", "Vahele jäänud"), Option("skipped", "en", "Skipped"), Option("skipped", "et", "Vahele jäetud"), Filter] string? LastOutcome);

/// <summary>One step of a schedule as its record shows it.</summary>
/// <param name="Command">The command's contract name.</param>
/// <param name="Arguments">The arguments as JSON text; null for a reader that may not see them.</param>
[Label("en", "Step")]
[Label("et", "Samm")]
public sealed record ScheduleStepView(
    [Label("en", "Command"), Label("et", "Käsk")] string Command,
    [AgentVisible("a stored command's arguments, redacted by its own command type for a redacted reader (agent-redaction decision 6)")] [StoredArguments(nameof(Command))]
    [Label("en", "Arguments"), Label("et", "Argumendid")] string? Arguments);

/// <summary>A schedule as its record shows it (<c>GET /records/schedule/{code}</c>).</summary>
/// <param name="Code">The schedule code.</param>
/// <param name="Name">The name.</param>
/// <param name="Steps">The steps.</param>
/// <param name="Cron">The cron expression.</param>
/// <param name="TimeZone">The time zone.</param>
/// <param name="Enabled">False while paused.</param>
/// <param name="RunAs">The id of the principal it runs as.</param>
/// <param name="RunAsOnBehalfOf">The person that principal acted for, or null.</param>
/// <param name="LastRunAt">The last recorded occurrence, or null.</param>
/// <param name="LastOutcome">Its outcome, or null.</param>
/// <param name="LastErrors">Its errors as text (<c>{code} ({field})</c>, or as stored before #741), or null; for persons only.</param>
/// <param name="LastStoredErrors">Its errors as stored errors (codes, fields, rules, args, suggested commands), or null.</param>
[Label("en", "Schedule")]
[Label("et", "Ajakava")]
public sealed record ScheduleView(
    [Label("en", "Code"), Label("et", "Kood")] string Code,
    [AgentVisible(TrustReasons.CompanyText)] [Label("en", "Name"), Label("et", "Nimi"), Importance(FieldImportance.Primary)] string Name,
    [Label("en", "Steps"), Label("et", "Sammud")] IReadOnlyList<ScheduleStepView> Steps,
    [Label("en", "Cron expression"), Label("et", "Croni avaldis"), Importance(FieldImportance.Primary)] string Cron,
    [Label("en", "Time zone"), Label("et", "Ajavöönd")] string TimeZone,
    [Label("en", "Enabled"), Label("et", "Lubatud"), Importance(FieldImportance.Primary)] bool Enabled,
    [Label("en", "Runs as"), Label("et", "Käivitaja")] string RunAs,
    [Label("en", "On behalf of"), Label("et", "Kelle nimel")] string? RunAsOnBehalfOf,
    [Label("en", "Last run"), Label("et", "Viimane käivitus"), Importance(FieldImportance.Primary)] DateTimeOffset? LastRunAt,
    [Label("en", "Last outcome"), Label("et", "Viimane tulemus"), Option("succeeded", "en", "Succeeded"), Option("succeeded", "et", "Õnnestus"), Option("refused", "en", "Refused"), Option("refused", "et", "Keelduti"), Option("missed", "en", "Missed"), Option("missed", "et", "Vahele jäänud"), Option("skipped", "en", "Skipped"), Option("skipped", "et", "Vahele jäetud")] string? LastOutcome,
    [UntrustedText("stored before #741; may name a party or quote a remote answer")] [Label("en", "Last error text"), Label("et", "Viimaste vigade tekst")] string? LastErrors,
    [Label("en", "Last errors"), Label("et", "Viimased vead")] IReadOnlyList<StoredError>? LastStoredErrors = null);

/// <summary>A row of <see cref="ScheduleReadNames.RunList"/>, and the state of a <see cref="ScheduleReadNames.RunRowCategory"/> row.</summary>
/// <param name="Id">The row key within the company: <c>{code}:{occurrence key}</c>.</param>
/// <param name="Schedule">The schedule code (filter).</param>
/// <param name="Occurrence">The occurrence (UTC).</param>
/// <param name="Outcome"><c>succeeded</c>, <c>refused</c>, <c>missed</c> or <c>skipped</c>.</param>
/// <param name="Count">How many occurrences the record covers (a Missed range); 1 otherwise.</param>
/// <param name="Through">The last occurrence of a Missed range, or null.</param>
/// <param name="PlanId">The occurrence's plan id, or null.</param>
/// <param name="Errors">The errors as text (<c>{code} ({field})</c>, or as stored before #741), or null; for persons only.</param>
/// <param name="StoredErrors">The errors as stored errors, or null (and for rows written before #741 until the projections are rebuilt).</param>
[Label("en", "Schedule runs")]
[Label("et", "Ajakava käivitused")]
public sealed record ScheduleRunRow(
    [Hidden] string Id,
    [Hidden, Filter] string Schedule,
    [Label("en", "Occurrence"), Label("et", "Käivitusaeg")] DateTimeOffset Occurrence,
    [Label("en", "Outcome"), Label("et", "Tulemus"), Option("succeeded", "en", "Succeeded"), Option("succeeded", "et", "Õnnestus"), Option("refused", "en", "Refused"), Option("refused", "et", "Keelduti"), Option("missed", "en", "Missed"), Option("missed", "et", "Vahele jäänud"), Option("skipped", "en", "Skipped"), Option("skipped", "et", "Vahele jäetud")] string Outcome,
    [Label("en", "Occurrences"), Label("et", "Käivitusi")] int Count,
    [Label("en", "Through"), Label("et", "Kuni")] DateTimeOffset? Through,
    [Label("en", "Plan"), Label("et", "Plaan"), Hidden] Guid? PlanId,
    [UntrustedText("stored before #741; may name a party or quote a remote answer")] [Label("en", "Error text"), Label("et", "Vigade tekst")] string? Errors,
    [Label("en", "Errors"), Label("et", "Vead"), Hidden] IReadOnlyList<StoredError>? StoredErrors = null);
