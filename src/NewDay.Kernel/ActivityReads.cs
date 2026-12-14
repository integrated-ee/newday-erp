using System.Globalization;

namespace NewDay.Kernel;

/// <summary>
/// The activity log's screen (spec docs/specs/provenance-and-activity-log.md section 5, #368): the grid view over the
/// kernel's query <c>activity.list</c> (<see cref="ModuleCatalog.KernelQueries"/>, served in every catalog). Every member
/// of the company may read the log, as a record's History; reasons and source labels (free text that may come from
/// outside) only reach a person (design rule 7, PV71).
/// </summary>
public sealed class ActivityLogModule : IModule
{
    /// <summary>The module name.</summary>
    public const string ModuleName = "activity";

    /// <inheritdoc />
    public string Name => ModuleName;

    /// <inheritdoc />
    public void Register(IModuleBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.About(ModuleTexts.About(null, "Activity log", "Tegevuslogi", "Who did what, and when.", "Kes mida ja millal tegi."));
        builder.View(ActivityReads.View);
    }
}

/// <summary>The activity log's query and view.</summary>
internal static class ActivityReads
{
    /// <summary>The query and view name.</summary>
    public const string Name = "activity.list";

    /// <summary>The entity of the log's rows.</summary>
    public const string Entity = "activity";

    /// <summary>The grid view (views as data), in the setup section of the navigation at navOrder 110 (reports-and-navigation-ui RN60), for every member.</summary>
    public const string View = """
        {
          "id": "activity.list",
          "version": 2,
          "kind": "grid",
          "title": { "et": "Tegevuslogi", "en": "Activity log" },
          "query": "activity.list",
          "section": { "id": "setup", "title": { "en": "Setup", "et": "Seadistus" }, "order": 90 },
          "navOrder": 110,
          "columns": [
            { "field": "committedAt" },
            { "field": "actorId" },
            { "field": "onBehalfOfId" },
            { "field": "command" },
            { "field": "record" },
            { "field": "documentNo" },
            { "field": "reason" },
            { "field": "sources" },
            { "field": "warnings" }
          ],
          "filters": [
            { "field": "actorKind" },
            { "field": "command" },
            { "field": "hasReason" },
            { "field": "hasWarnings" },
            { "field": "committedOn" }
          ]
        }
        """;

    /// <summary>The query.</summary>
    public static QueryDefinition Query() => QueryDefinition.For<ActivityRow>(Name, Entity, ReadAsync);

    private static async Task<QueryPage> ReadAsync(ReadScope scope, QueryRequest request, CancellationToken cancellationToken)
    {
        if ((scope.State as IKernelHistory ?? scope.ReadModels as IKernelHistory) is not { } history)
        {
            return new QueryPage([], null);
        }

        // The installed record types name a record's entity; an in-process read without the host's services has none.
        var catalog = scope.Services?.GetService(typeof(ModuleCatalog)) as ModuleCatalog;
        var zone = CompanyTime.Find(scope.TimeZone);
        var filters = request.Filters;
        StreamId? record = null;
        if (filters.GetValueOrDefault("record") is { } named)
        {
            record = await RecordStreamAsync(catalog, scope, named, cancellationToken).ConfigureAwait(false);
            if (record is null)
            {
                // No such record in this company: nothing changed it.
                return new QueryPage([], null);
            }
        }

        var range = request.Ranges.GetValueOrDefault("committedOn");
        var query = new ActivityQuery
        {
            ActorKind = filters.GetValueOrDefault("actorKind") is { } kind ? KindOf(kind) : null,
            ActorId = filters.GetValueOrDefault("actorId"),
            OnBehalfOfId = filters.GetValueOrDefault("onBehalfOfId"),
            CommandName = filters.GetValueOrDefault("command"),
            Record = record,
            From = range?.From is { } from ? StartOf(from, zone) : null,
            To = range?.To is { } to ? StartOf(to.AddDays(1), zone) : null,
            HasReason = filters.GetValueOrDefault("hasReason") is { } has ? has == "true" : null,
            HasWarnings = filters.GetValueOrDefault("hasWarnings") is { } warned ? warned == "true" : null,
        };
        var page = await history.FindActivityAsync(scope.Tenant, scope.Company, query, request.Limit, request.After, cancellationToken).ConfigureAwait(false);
        // Every reader gets reasons and labels here; the read surface's redactor hides them from a reader that does not see
        // untrusted text (spec agent-redaction decision 6).
        return new QueryPage([.. page.Entries.Select(e => (object)Row(catalog, e, zone, scope.Company))], page.Next);
    }

    private static ActivityRow Row(ModuleCatalog? catalog, ActivityEntry entry, TimeZoneInfo? zone, CompanyId company)
    {
        var audit = entry.Audit;
        var at = zone is null ? audit.CommittedAt.ToUniversalTime() : TimeZoneInfo.ConvertTime(audit.CommittedAt, zone);
        return new ActivityRow(
            audit.CommandId.ToString("D"),
            at,
            DateOnly.FromDateTime(at.DateTime),
            KindName(audit.Actor.Kind),
            audit.Actor.Id,
            audit.OnBehalfOf?.Id,
            audit.CommandName,
            entry.Streams.Select(s => RecordOf(catalog, s, company)).FirstOrDefault(r => r is not null),
            entry.DocumentNo,
            audit.Provenance.Reason,
            audit.Provenance.Reason is not null,
            [.. audit.Provenance.Sources.Select(s => new ActivitySource(s.Kind, SourceIds.Shown(s.Kind, s.Id), s.Label))],

            // Module output built from state, naming parties by kind, id and number only: every reader sees them
            // (spec command-warnings decision 6).
            audit.Warnings,
            audit.Warnings.Count > 0);
    }

    /// <summary><c>{entity}/{id}</c> of a record stream of the company, or null when no record type reads its category.</summary>
    private static string? RecordOf(ModuleCatalog? catalog, StreamId stream, CompanyId company)
    {
        if (catalog?.RecordReads.FirstOrDefault(r => r.Category == stream.Category) is not { } read)
        {
            return null;
        }

        var prefix = company.Value.ToString("D") + ":";
        var id = stream.Key.StartsWith(prefix, StringComparison.Ordinal) ? stream.Key[prefix.Length..] : stream.Key;
        return id.Length == 0 ? null : read.Entity + "/" + id;
    }

    /// <summary>The stream of <c>{entity}/{id}</c> in the scope's company, as its record type's probe locates it (#745); null when there is none.</summary>
    /// <exception cref="QueryRefusedException">Not <c>{entity}/{id}</c> of a record type.</exception>
    private static async Task<StreamId?> RecordStreamAsync(ModuleCatalog? catalog, ReadScope scope, string named, CancellationToken cancellationToken)
    {
        var slash = named.IndexOf('/', StringComparison.Ordinal);
        var read = slash > 0 ? catalog?.RecordReads.FirstOrDefault(r => r.Entity == named[..slash]) : null;
        if (read is null || slash == named.Length - 1)
        {
            throw new QueryRefusedException(new TypedError(
                "query.invalid-filter",
                $"'{named}' is not a record: give {{entity}}/{{id}}, e.g. sales-invoice/SI-1.",
                "record",
                "query-filter-value"));
        }

        // The existence probe reads the record's state row only, never the full read (#745).
        return await read.LocateAsync(scope, named[(slash + 1)..], cancellationToken).ConfigureAwait(false);
    }

    private static DateTimeOffset StartOf(DateOnly day, TimeZoneInfo? zone)
    {
        var local = day.ToDateTime(TimeOnly.MinValue, DateTimeKind.Unspecified);
        return zone is null
            ? new DateTimeOffset(local, TimeSpan.Zero)
            : new DateTimeOffset(local, zone.GetUtcOffset(local)).ToUniversalTime();
    }

    private static ActorKind? KindOf(string text) => text switch
    {
        "person" => ActorKind.Person,
        "agent" => ActorKind.Agent,
        "plugin" => ActorKind.Plugin,
        "system" => ActorKind.System,
        _ => null,
    };

    private static string KindName(ActorKind kind) => kind switch
    {
        ActorKind.Person => "person",
        ActorKind.Agent => "agent",
        ActorKind.Plugin => "plugin",
        _ => "system",
    };
}

/// <summary>A row of the activity log (<c>activity.list</c>): one committed command, newest first.</summary>
/// <param name="Id">The command id.</param>
/// <param name="CommittedAt">When it was committed, in the company's time zone.</param>
/// <param name="CommittedOn">The commit date in the company's time zone (the date range filter).</param>
/// <param name="ActorKind"><c>person</c>, <c>agent</c>, <c>plugin</c> or <c>system</c>.</param>
/// <param name="ActorId">The principal that issued it.</param>
/// <param name="OnBehalfOfId">The person it acted for, or null.</param>
/// <param name="Command">The command's contract name.</param>
/// <param name="Record"><c>{entity}/{id}</c> of the first record it changed, or null.</param>
/// <param name="DocumentNo">The document number of the first journal entry it posted, or null.</param>
/// <param name="Reason">The reason; hidden from a reader that does not see untrusted text (spec agent-redaction decision 6).</param>
/// <param name="HasReason">True when a reason was given.</param>
/// <param name="Sources">Each source: its kind, id and label (the label hidden from a reader that does not see untrusted text); the web shows <c>{kind}:{id} ({label})</c>.</param>
/// <param name="Warnings">The warnings the command was accepted with (spec docs/specs/command-warnings.md decision 7).</param>
/// <param name="HasWarnings">True when it was accepted with warnings.</param>
[Label("en", "Activity log")]
[Label("et", "Tegevuslogi")]
public sealed record ActivityRow(
    [Hidden] string Id,
    [Label("en", "When"), Label("et", "Aeg")] DateTimeOffset CommittedAt,
    [Label("en", "Date"), Label("et", "Kuupäev"), Hidden, RangeFilter] DateOnly CommittedOn,
    [Label("en", "Actor kind"), Label("et", "Tegija liik"), Filter,
     Option("person", "en", "Person"), Option("person", "et", "Isik"),
     Option("agent", "en", "AI agent"), Option("agent", "et", "AI-agent"),
     Option("plugin", "en", "Integration"), Option("plugin", "et", "Liidestus"),
     Option("system", "en", "System"), Option("system", "et", "Süsteem")] string ActorKind,
    [Label("en", "Actor"), Label("et", "Tegija"), Filter, ActorKindField("actorKind")] string ActorId,
    [Label("en", "On behalf of"), Label("et", "Kelle nimel"), Filter] string? OnBehalfOfId,
    [Label("en", "Command"), Label("et", "Käsk"), Filter, CommandOptions] string Command,
    [Label("en", "Record"), Label("et", "Kirje"), Filter, RecordLink] string? Record,
    [Label("en", "Document"), Label("et", "Dokument"), ExplainDocument("documentNo")] string? DocumentNo,
    [UntrustedText("a principal's or outside channel's free text (provenance, persons only)")] [Label("en", "Reason"), Label("et", "Põhjus")] string? Reason,
    [Label("en", "Has reason"), Label("et", "Põhjusega"), Filter,
     Option("true", "en", "Yes"), Option("true", "et", "Jah"),
     Option("false", "en", "No"), Option("false", "et", "Ei")] bool HasReason,
    [Label("en", "Sources"), Label("et", "Allikad")] IReadOnlyList<ActivitySource> Sources,
    [Label("en", "Warnings"), Label("et", "Hoiatused"), Warnings] IReadOnlyList<TypedError> Warnings,
    [Label("en", "Has warnings"), Label("et", "Hoiatustega"), Filter,
     Option("true", "en", "Yes"), Option("true", "et", "Jah"),
     Option("false", "en", "No"), Option("false", "et", "Ei")] bool HasWarnings);

/// <summary>A source of a command as the activity log lists it (spec agent-redaction decision 6).</summary>
/// <param name="Kind">The source kind, e.g. <c>file</c> or <c>email</c>.</param>
/// <param name="Id">The source's id; an <c>email</c> source's is a <c>sha256:</c> hash (decision 8).</param>
/// <param name="Label">The source's label; hidden from a reader that does not see untrusted text.</param>
public sealed record ActivitySource(
    string Kind,
    string Id,
    [UntrustedText("a principal's or outside channel's free text (provenance, persons only)")] string? Label);
