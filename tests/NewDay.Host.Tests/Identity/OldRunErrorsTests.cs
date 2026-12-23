using System.Net;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Contracts;
using NewDay.Host.Identity;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Localization.EE;
using Npgsql;
using static NewDay.Host.Tests.Identity.ReadSurface;

namespace NewDay.Host.Tests.Identity;

/// <summary>
/// Spec docs/specs/slice-2/currencies.md §8, erratum #958, with docs/specs/slice-2/identity.md I61: a schedule run stored before #741
/// holds the text of its errors. An error about access or personal data is shown by its codes to a reader without the right to those
/// commands; every other error, and every run stored since, reads as before. Needs Docker.
/// </summary>
public sealed class OldRunErrorsTests(OldRunErrorsHost given) : IClassFixture<OldRunErrorsHost>
{
    /// <summary>An error as a history shows it.</summary>
    private sealed record Shown(string? Code, string? Field, string? Rule, string? Message, string? Reason, string? Command);

    private static Shown Whole(TypedError e) => new(e.Code, e.Field, e.Rule, e.Message, e.Suggestion?.Reason, e.Suggestion?.Command);

    private static Shown ByCodes(TypedError e) => Whole(e) with { Message = null, Reason = null };

    private static Shown[] Errors(JsonNode? list) =>
        [.. Arr(list).Select(Obj).Select(e => new Shown(
            Str(e["code"]), Str(e["field"]), Str(e["rule"]), Str(e["message"]), Str(e["suggestion"]?["reason"]), Str(e["suggestedCommand"]) ?? Str(e["suggestion"]?["command"])))];

    [Fact]
    public async Task I61_the_history_of_the_runs_shows_an_error_about_access_by_its_codes_to_who_lacks_the_right()
    {
        // [SCENARIO] #958: wherever a history gives the errors: the state after the run and before the next one, and the field that changed.
        foreach (var token in new[] { given.Accountant, given.AdminWithoutScope, given.Admin })
        {
            Shown[] expected = token == given.Admin
                ? [Whole(OldRunErrorsHost.AboutAccess), Whole(OldRunErrorsHost.Blocked)]
                : [ByCodes(OldRunErrorsHost.AboutAccess), Whole(OldRunErrorsHost.Blocked)];

            var (status, body) = await given.GetAsync(OldRunErrorsHost.HistoryOf(OldRunErrorsHost.Access), token);

            Assert.True(status == HttpStatusCode.OK, $"{(int)status}: {body}");
            Assert.Equal(token == given.Admin, body.Contains(OldRunErrorsHost.Name, StringComparison.Ordinal));
            var changes = Arr(JsonNode.Parse(body)!["changes"]).Select(Obj).ToArray();
            Assert.Equal(2, changes.Length);
            Assert.Equal(expected, Errors(changes[0]["after"]!["lastErrors"]));
            Assert.Equal(expected, Errors(changes[1]["before"]!["lastErrors"]));
            Assert.Equal(expected, Errors(JsonNode.Parse(Str(Find(changes[0]["fields"], "field", "lastErrors")["after"])!)));
            Assert.Equal(expected, Errors(JsonNode.Parse(Str(Find(changes[1]["fields"], "field", "lastErrors")["before"])!)));
            Assert.Equal([Whole(OldRunErrorsHost.Blocked)], Errors(changes[1]["after"]!["lastErrors"]));
        }
    }

    [Fact]
    public async Task I61_the_run_list_withholds_a_text_that_holds_such_an_error_and_no_other()
    {
        // [SCENARIO] #958: newest first.
        var path = OldRunErrorsHost.RunsOf(OldRunErrorsHost.Access);
        foreach (var token in new[] { given.Accountant, given.AdminWithoutScope })
        {
            Assert.Equal([OldRunErrorsHost.Text(OldRunErrorsHost.Blocked), null], Column(await given.OkAsync(path, token), "errors"));
        }

        Assert.Equal(
            [OldRunErrorsHost.Text(OldRunErrorsHost.Blocked), OldRunErrorsHost.Text(OldRunErrorsHost.AboutAccess, OldRunErrorsHost.Blocked)],
            Column(await given.OkAsync(path, given.Admin), "errors"));
    }

    [Fact]
    public async Task I61_the_run_list_withholds_the_text_of_such_an_error_without_a_field()
    {
        // [SCENARIO] #958: an error about the whole command, "{code}: {message}".
        var path = OldRunErrorsHost.RunsOf(OldRunErrorsHost.Whole);

        Assert.Equal(["identity.already-member: Mari Maasikas is a member already."], Column(await given.OkAsync(path, given.Admin), "errors"));
        Assert.Equal([null], Column(await given.OkAsync(path, given.Accountant), "errors"));
        Assert.Equal([null], Column(await given.OkAsync(path, given.AdminWithoutScope), "errors"));
    }

    [Theory]
    [InlineData(OldRunErrorsHost.Person)]
    [InlineData(OldRunErrorsHost.Whole)]
    [InlineData(OldRunErrorsHost.Named)]
    public async Task I61_the_schedule_withholds_the_text_of_its_last_run_and_keeps_the_codes(string code)
    {
        // [SCENARIO] #958: an error about a person's data, one without a field, and one of a member with a name of its own: the codes
        // the schedule gives beside the text decide.
        var errors = OldRunErrorsHost.Old[code][^1];
        var path = OldRunErrorsHost.RecordOf(code);
        var shown = Obj((await given.OkAsync(path, given.Admin))["values"]);
        Assert.Equal(OldRunErrorsHost.Text(errors), Str(shown["lastErrors"]));

        foreach (var token in new[] { given.Accountant, given.AdminWithoutScope })
        {
            var hidden = Obj((await given.OkAsync(path, token))["values"]);

            Assert.Null(hidden["lastErrors"]);
            Assert.Equal(errors.Select(ByCodes), Errors(hidden["lastStoredErrors"]));
            shown["lastErrors"] = null;
            Assert.Equal(shown.ToJsonString(), hidden.ToJsonString());
        }
    }

    [Theory]
    [InlineData(OldRunErrorsHost.Ordinary, "Kask AS is blocked")]
    [InlineData(OldRunErrorsHost.Since, "identity.already-member (steps[0].arguments.email)")]
    public async Task Any_other_old_error_and_every_run_stored_since_reads_the_same_to_everybody(string code, string text)
    {
        // [SCENARIO] #958
        foreach (var path in new[] { OldRunErrorsHost.HistoryOf(code), OldRunErrorsHost.RunsOf(code), OldRunErrorsHost.RecordOf(code) })
        {
            var (status, body) = await given.GetAsync(path, given.Admin);

            Assert.True(status == HttpStatusCode.OK, $"{path}: {(int)status} {body}");
            Assert.Contains(path.StartsWith("/history", StringComparison.Ordinal) ? text.Split(' ')[0] : text, body, StringComparison.Ordinal);
            Assert.Equal((status, body), await given.GetAsync(path, given.Accountant));
            Assert.Equal((status, body), await given.GetAsync(path, given.AdminWithoutScope));
        }
    }

    [Fact]
    public async Task X91_reading_an_old_run_changes_no_stored_byte()
    {
        // [SCENARIO] #958: the text is withheld from a reader, not from the log.
        var stored = await given.StoredAsync();
        foreach (var path in new[] { OldRunErrorsHost.HistoryOf(OldRunErrorsHost.Access), OldRunErrorsHost.RunsOf(OldRunErrorsHost.Access), OldRunErrorsHost.RecordOf(OldRunErrorsHost.Person) })
        {
            Assert.Equal(HttpStatusCode.OK, (await given.GetAsync(path, given.Accountant)).Status);
        }

        Assert.Equal(stored, await given.StoredAsync());

        // Four events and four rows, and the state of the three schedules whose last run it is.
        Assert.Equal(11, stored.Count(s => s.Contains(OldRunErrorsHost.Name, StringComparison.Ordinal)));
    }

    [Fact]
    public void I61_every_error_code_about_access_and_personal_data_needs_the_right_and_no_other()
    {
        // [SCENARIO] #958: the codes of the commands I61 names, so a new one is among them.
        var policy = given.Host.App.Services.GetRequiredService<IReadAccessPolicy>();
        var guarded = new[] { typeof(IdentityErrors), typeof(PersonalDataErrorCodes) }
            .SelectMany(t => t.GetFields(BindingFlags.Public | BindingFlags.Static))
            .Where(f => f is { IsLiteral: true })
            .Select(f => (string)f.GetRawConstantValue()!)
            .ToArray();

        Assert.True(guarded.Length > 30, $"Only {guarded.Length} codes were found.");
        Assert.Equal([], guarded.Where(c => policy.MayReadErrorText(With("setup.admin"), c)));
        Assert.Equal([], guarded.Where(c => !policy.MayReadErrorText(With("setup.admin", NewDayScopes.IdentityAdmin), c)));
        Assert.Equal([], new[] { "customer.blocked", "auth.missing-scope", "schedule.scope-not-granted", "identity-card.lost" }.Where(c => !policy.MayReadErrorText(With("setup.admin"), c)));
    }

    private static Caller With(params string[] scopes) =>
        new(new CommandContext(new TenantId(DevTenant.TenantId), new CompanyId(Demo), new Actor("somebody", ActorKind.Person)), scopes.ToHashSet(StringComparer.Ordinal));
}

/// <summary>One host on a database with runs stored before #741 and since, of schedules whose own steps are ordinary. The tests only read.</summary>
public sealed class OldRunErrorsHost : IAsyncLifetime
{
    /// <summary>Two old runs: one with an error about access and an ordinary one, and a later one with only the ordinary one.</summary>
    public const string Access = "access";

    /// <summary>An old run with an ordinary error and one about a person's data.</summary>
    public const string Person = "person";

    /// <summary>An old run with an error about access that names no field.</summary>
    public const string Whole = "whole";

    /// <summary>An old run with an error about access whose field has a name in brackets.</summary>
    public const string Named = "named";

    /// <summary>An old run with an ordinary error.</summary>
    public const string Ordinary = "ordinary";

    /// <summary>A run stored since: the error about access, as codes.</summary>
    public const string Since = "since";

    public const string Name = "Mari Maasikas";

    internal static readonly TypedError AboutAccess = AccessAt("steps[0].arguments.email");

    internal static readonly TypedError AboutPerson = new(
        "personal-data.open-balance", $"{Name} has an open balance; erase it later.", "steps[1].arguments.subjects", "no-open-balance", new SuggestedCommand("person-data.erase", $"Settle what {Name} owes first."));

    internal static readonly TypedError Blocked = new(
        "customer.blocked", "Customer Kask AS is blocked: no new invoices.", "steps[1].arguments.customerId", "customer-not-blocked", new SuggestedCommand("customer.update", "Unblock Kask AS if it may buy again."));

    /// <summary>The errors of the runs stored before #741, by schedule, one run a day.</summary>
    internal static readonly IReadOnlyDictionary<string, TypedError[][]> Old = new Dictionary<string, TypedError[][]>(StringComparer.Ordinal)
    {
        [Access] = [[AboutAccess, Blocked], [Blocked]],
        [Person] = [[Blocked, AboutPerson]],
        [Whole] = [[AccessAt(null)]],
        [Named] = [[AccessAt("steps[0].arguments['e-mail (work)']")]],
        [Ordinary] = [[Blocked]],
    };

    private static readonly DateTimeOffset First = new(2026, 11, 11, 4, 0, 0, TimeSpan.Zero);

    private readonly Postgres _postgres = new();
    private IdentityTestHost? _host;
    private string _database = "";

    internal IdentityTestHost Host => _host ?? throw new InvalidOperationException("The fixture has not started.");

    internal string Accountant { get; private set; } = "";

    internal string Admin { get; private set; } = "";

    internal string AdminWithoutScope { get; private set; } = "";

    private static CompanyId Company => new(Demo);

    private static TypedError AccessAt(string? field) =>
        new("identity.already-member", $"{Name} is a member already.", field, "one-membership", new SuggestedCommand("identity.assign-role", $"Give {Name} the role instead."));

    public static string HistoryOf(string code) => $"/history/{Schedules.RunCategory}/{Schedules.Runs(Company, code).Key}";

    public static string RunsOf(string code) => $"/queries/{ScheduleReadNames.RunList}?schedule={code}";

    public static string RecordOf(string code) => $"/records/{ScheduleReadNames.Schedule}/{code}";

    /// <summary>The errors as the kernel before #741 joined them.</summary>
    internal static string Text(params TypedError[] errors) =>
        string.Join("; ", errors.Select(e => e.Field is null ? $"{e.Code}: {e.Message}" : $"{e.Code} ({e.Field}): {e.Message}"));

    public async Task<(HttpStatusCode Status, string Body)> GetAsync(string path, string token)
    {
        using var response = await ReadSurface.GetAsync(Host, path, token, DemoId);
        return (response.StatusCode, await response.Content.ReadAsStringAsync(CancellationToken.None));
    }

    public Task<JsonNode> OkAsync(string path, string token) => ReadSurface.OkAsync(Host, path, token, DemoId);

    /// <summary>The events, states and rows of the runs, as they are stored.</summary>
    public async Task<string[]> StoredAsync()
    {
        await using var connection = new NpgsqlConnection(_database);
        await connection.OpenAsync(CancellationToken.None);
        await using var command = new NpgsqlCommand(
            """
            SELECT data::text FROM event WHERE category = 'schedule-run'
            UNION ALL SELECT state::text FROM stream WHERE category IN ('schedule-run', 'schedule.run-row')
            ORDER BY 1
            """,
            connection);
        await using var reader = await command.ExecuteReaderAsync(CancellationToken.None);
        var stored = new List<string>();
        while (await reader.ReadAsync(CancellationToken.None))
        {
            stored.Add(reader.GetString(0));
        }

        return [.. stored];
    }

    public async ValueTask InitializeAsync()
    {
        await _postgres.InitializeAsync();
        _database = await _postgres.CreateDatabaseAsync();
        IModule[] modules = [new SchedulerModule(), .. SalesModules()];
        await using (var kernel = await PostgresKernel.CreateAsync(_database, modules, cancellationToken: CancellationToken.None))
        {
            await GivenAsync(kernel, Demo, EstonianDemoCompany.Plan(Demo, 2026));
            foreach (var (code, runs) in Old)
            {
                await RunsAsync(kernel, code, runs);
            }

            await RunsAsync(kernel, Since, [AboutAccess]);
        }

        foreach (var (code, runs) in Old)
        {
            foreach (var (day, errors) in runs.Index())
            {
                await AsBeforeAsync(code, First.AddDays(day), errors);
            }
        }

        _host = await IdentityTestHost.StartOnDatabaseAsync(_database, modules: modules);
        Accountant = (await _host.SignInWebAsync(DevTenant.Accountant, AccountantScopes)).RequireAccessToken();
        Admin = (await _host.SignInWebAsync(DevTenant.Admin, AdminScopes)).RequireAccessToken();
        AdminWithoutScope = (await _host.SignInWebAsync(DevTenant.Admin, "openid customer.write sales.post setup.admin")).RequireAccessToken();
    }

    public async ValueTask DisposeAsync()
    {
        if (_host is not null)
        {
            await _host.DisposeAsync();
        }

        await _postgres.DisposeAsync();
    }

    /// <summary>A schedule with an ordinary step, and its refused runs, one a day.</summary>
    private static async Task RunsAsync(PostgresKernel kernel, string code, params TypedError[][] runs)
    {
        var step = new ScheduledStep("currency.set-exchange-rate", JsonElement.Parse("""{"currency":"USD","validFrom":"2026-11-01","rate":0.95}"""));
        await GivenAsync(kernel, Demo, new CreateSchedule(Guid.NewGuid(), code, code, [step], new Recurrence("0 6 * * *", "Europe/Tallinn")));
        foreach (var (day, errors) in runs.Index())
        {
            var occurrence = First.AddDays(day);
            var record = new RecordScheduleRun(
                Guid.NewGuid(), code, occurrence, ScheduleRunOutcome.Refused, Schedules.PlanId(new TenantId(DevTenant.TenantId), Company, code, occurrence), [.. errors.Select(ScheduleRunError.Of)]);
            var result = await kernel.ExecuteAsync(Seed(Demo) with { Actor = ScheduleRunner.SystemActor }, CommandPlan.Of(record), CancellationToken.None);
            Assert.True(result.Committed, "Test setup: the run must be recorded; got " + KernelJson.Canonical(result.Errors));
        }
    }

    /// <summary>
    /// Puts a run back into the shape the kernel before #741 stored: the whole errors in the event and, for the last run, the state, and
    /// one text in the row. Triggers are off for the session, as these tables take no updates.
    /// </summary>
    private async Task AsBeforeAsync(string code, DateTimeOffset occurrence, TypedError[] errors)
    {
        await using var connection = new NpgsqlConnection(_database);
        await connection.OpenAsync(CancellationToken.None);
        await using var command = new NpgsqlCommand(
            """
            SET session_replication_role = replica;
            UPDATE event SET data = jsonb_set(data - 'scheduleVersion', '{errors}', @errors::jsonb)
                WHERE category = 'schedule-run' AND key = @runs AND (data->>'occurrence')::timestamptz = @occurrence;
            UPDATE stream SET state = jsonb_set(state - 'lastScheduleVersion' - 'refusedSince', '{lastErrors}', @errors::jsonb)
                WHERE category = 'schedule-run' AND key = @runs AND (state->>'lastOccurrence')::timestamptz = @occurrence;
            UPDATE stream SET state = jsonb_set(state - 'storedErrors', '{errors}', to_jsonb(@text::text))
                WHERE category = 'schedule.run-row' AND key LIKE @runs || ':%' AND (state->>'occurrence')::timestamptz = @occurrence;
            SET session_replication_role = origin;
            """,
            connection);
        command.Parameters.AddWithValue("runs", Schedules.Runs(Company, code).Key);
        command.Parameters.AddWithValue("occurrence", occurrence);
        command.Parameters.AddWithValue("text", Text(errors));
        command.Parameters.AddWithValue("errors", JsonSerializer.Serialize(errors.Select(e => new
        {
            code = e.Code,
            message = e.Message,
            field = e.Field,
            rule = e.Rule,
            suggestion = new { command = e.Suggestion!.Command, reason = e.Suggestion.Reason },
            args = (string?)null,
        })));
        Assert.True(await command.ExecuteNonQueryAsync(CancellationToken.None) >= 2, "Test setup: the run must be stored as before.");
    }
}
