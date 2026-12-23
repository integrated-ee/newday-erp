using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace NewDay.Kernel;

/// <summary>
/// Scheduled commands (#38, spec docs/specs/slice-2/currencies.md §1–2). A schedule is a versioned
/// record per company, <see cref="Record"/>: a code, a name, the steps it runs as one plan, a recurrence,
/// enabled or paused, and the principal it runs as, which is always the principal who last saved it
/// (create, update or resume). The kernel installs the <c>schedule.*</c> commands; the scheduler module
/// offers them on the surfaces, and the host's worker runs due occurrences through <c>IKernel</c>.
/// Every occurrence is recorded once in the schedule's run stream, <see cref="Runs"/>.
/// </summary>
public static partial class Schedules
{
    /// <summary>The record category of schedules.</summary>
    public const string Category = "schedule";

    /// <summary>The stream category of schedule runs (event-sourced: one event per recorded occurrence).</summary>
    public const string RunCategory = "schedule-run";

    /// <summary>The source kind a scheduled plan's provenance names (<see cref="SourceReference.Kind"/>).</summary>
    public const string SourceKind = "schedule";

    /// <summary>The record of a schedule.</summary>
    /// <param name="company">The company.</param>
    /// <param name="code">The schedule code.</param>
    public static StreamId Record(CompanyId company, string code) => StreamId.For(Category, $"{company}:{code}");

    /// <summary>The run stream of a schedule.</summary>
    /// <param name="company">The company.</param>
    /// <param name="code">The schedule code.</param>
    public static StreamId Runs(CompanyId company, string code) => StreamId.For(RunCategory, $"{company}:{code}");

    /// <summary>True for a valid schedule code: lowercase letters, digits and hyphens, starting with a letter or digit, at most 50 characters.</summary>
    /// <param name="code">The candidate code.</param>
    public static bool IsValidCode(string? code) => code is not null && CodePattern().IsMatch(code);

    /// <summary>The text form of an occurrence used in ids and provenance: UTC, to the minute, e.g. <c>2026-11-09T16:00Z</c>.</summary>
    /// <param name="occurrence">The occurrence.</param>
    public static string OccurrenceKey(DateTimeOffset occurrence) =>
        occurrence.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm'Z'", CultureInfo.InvariantCulture);

    /// <summary>
    /// The id of the plan that runs an occurrence (its idempotency key): a UUID version 8 derived from tenant,
    /// company, code and occurrence (spec currencies X12, X28). Clients cannot send version 8 ids.
    /// </summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="company">The company.</param>
    /// <param name="code">The schedule code.</param>
    /// <param name="occurrence">The occurrence.</param>
    public static Guid PlanId(TenantId tenant, CompanyId company, string code, DateTimeOffset occurrence) =>
        Derive("schedule-plan", tenant, company, code, occurrence, null);

    /// <summary>The command id of step <paramref name="step"/> (from 0) of an occurrence's plan: a UUID version 8 derived like <see cref="PlanId(TenantId, CompanyId, string, DateTimeOffset)"/>.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="company">The company.</param>
    /// <param name="code">The schedule code.</param>
    /// <param name="occurrence">The occurrence.</param>
    /// <param name="step">The step index, from 0.</param>
    public static Guid StepId(TenantId tenant, CompanyId company, string code, DateTimeOffset occurrence, int step) =>
        Derive("schedule-step", tenant, company, code, occurrence, step.ToString(CultureInfo.InvariantCulture));

    /// <summary>The command id of a <see cref="RecordScheduleRun"/> committed on its own (Refused, Missed): a UUID version 8 derived like <see cref="PlanId(TenantId, CompanyId, string, DateTimeOffset)"/>.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="company">The company.</param>
    /// <param name="code">The schedule code.</param>
    /// <param name="occurrence">The occurrence.</param>
    public static Guid RecordId(TenantId tenant, CompanyId company, string code, DateTimeOffset occurrence) =>
        Derive("schedule-record", tenant, company, code, occurrence, null);

    /// <summary>
    /// The command id of the <paramref name="index"/>-th command (from 0) an <see cref="IScheduledInput"/> put before
    /// step <paramref name="step"/> (<see cref="ScheduledInputResult.Preceding"/>, e.g. a backfilled day's import): a
    /// UUID version 8 derived like <see cref="PlanId(TenantId, CompanyId, string, DateTimeOffset)"/>.
    /// </summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="company">The company.</param>
    /// <param name="code">The schedule code.</param>
    /// <param name="occurrence">The occurrence.</param>
    /// <param name="step">The step index, from 0.</param>
    /// <param name="index">The preceding command's index, from 0.</param>
    public static Guid PrecedingStepId(TenantId tenant, CompanyId company, string code, DateTimeOffset occurrence, int step, int index) =>
        Derive("schedule-preceding-step", tenant, company, code, occurrence, string.Create(CultureInfo.InvariantCulture, $"{step}/{index}"));

    /// <summary>The <see cref="DerivedIds.For"/> id of an occurrence (spec kernel-ids-audit K2: unchanged from before the helper).</summary>
    private static Guid Derive(string kind, TenantId tenant, CompanyId company, string code, DateTimeOffset occurrence, string? step)
    {
        ArgumentNullException.ThrowIfNull(code);
        return DerivedIds.For(tenant, kind, company.Value.ToString("D", CultureInfo.InvariantCulture), code, OccurrenceKey(occurrence), step ?? string.Empty);
    }

    [GeneratedRegex("^[a-z0-9][a-z0-9-]{0,49}$", RegexOptions.CultureInvariant)]
    private static partial Regex CodePattern();
}

/// <summary>When a schedule runs: a standard 5-field cron expression evaluated in an IANA time zone.</summary>
/// <param name="Cron">Minute, hour, day of month, month, day of week, e.g. <c>0 17 * * 1-5</c> (17:00 Monday to Friday).</param>
/// <param name="TimeZone">The IANA time zone the cron is read in, e.g. <c>Europe/Berlin</c>. Omitted or blank on <c>schedule.create</c> and <c>schedule.update</c>: the company's zone (spec company-time-zone Z21–Z25); a saved schedule always has one.</param>
[Label("en", "Recurrence")]
[Label("et", "Kordumine")]
public sealed record Recurrence(
    [Label("en", "Cron expression"), Label("et", "Croni avaldis")] string Cron,
    [Label("en", "Time zone"), Label("et", "Ajavöönd")] string? TimeZone = null);

/// <summary>One command a schedule runs.</summary>
/// <param name="Command">The command's contract name, e.g. <c>currency.import-rates</c>; must be on the contract surfaces and not a <c>schedule.*</c> or company-creating command.</param>
/// <param name="Arguments">The command's fields as a JSON object, without <c>commandId</c> (the scheduler derives one per occurrence).</param>
[Label("en", "Step")]
[Label("et", "Samm")]
public sealed record ScheduledStep(
    [Label("en", "Command"), Label("et", "Käsk")] string Command,
    [AgentVisible("a stored command's arguments, redacted by its own command type for a redacted reader (agent-redaction decision 6)")] [StoredArguments(nameof(Command))]
    [UnattributedPersonalData("free arguments of a scheduled command (spec personal-data PD62): any field of any command, so they can name a person, but they belong to no one subject; the command seals its own personal members when it runs")]
    [Label("en", "Arguments"), Label("et", "Argumendid")] JsonElement Arguments);

/// <summary>
/// Creates a schedule in the company of the context, running as the issuing principal (and the person
/// it acts for). Version 1 of <see cref="Schedules.Record"/>.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="Code">Unique per company: lowercase letters, digits and hyphens, e.g. <c>ecb-rates</c>.</param>
/// <param name="Name">Display name; required.</param>
/// <param name="Steps">The commands it runs as one plan, in order; at least one.</param>
/// <param name="Recurrence">When it runs.</param>
/// <param name="Enabled">False to create it paused.</param>
/// <param name="Reason">
/// Why the schedule runs its commands: each occurrence is audited with it (review M3 of #368). Required, here or in the
/// request's provenance, when a step is a command marked <see cref="RequiresReasonAttribute"/>; the kernel keeps the
/// provenance's reason here when this is left out.
/// </param>
[ContractName("schedule.create")]
[Keywords("en", "new schedule")]
[Keywords("et", "uus ajakava")]
[Label("en", "Create schedule")]
[Label("et", "Loo ajakava")]
public sealed record CreateSchedule(
    Guid CommandId,
    [Label("en", "Code"), Label("et", "Kood")] string Code,
    [AgentVisible(TrustReasons.CompanyText)] [Label("en", "Name"), Label("et", "Nimi")] string Name,
    [Label("en", "Steps"), Label("et", "Sammud")] IReadOnlyList<ScheduledStep> Steps,
    [Label("en", "Recurrence"), Label("et", "Kordumine")] Recurrence Recurrence,
    [Label("en", "Enabled"), Label("et", "Lubatud")] bool Enabled = true,
    [AgentVisible(TrustReasons.CompanyText)] [Label("en", "Reason"), Label("et", "Põhjus"), Hint("en", "Why the schedule runs its commands; required when a step is a correction or a settings change, and each run is audited with it."), Hint("et", "Miks ajakava oma käske käivitab; kohustuslik, kui mõni samm on parandus või seadistuse muutmine, ja iga käivitus auditeeritakse sellega.")]
    [UnattributedPersonalData("free text of whoever saves the schedule (spec provenance-and-activity-log, review M3 of #368): it may name a person but belongs to no one subject")]
    [MaxTextLength(1000)]
    string? Reason = null) : Command(CommandId);

/// <summary>Changes a schedule's name, steps and recurrence; it then runs as the issuing principal.</summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="Code">The schedule code.</param>
/// <param name="Name">Display name; required.</param>
/// <param name="Steps">The commands it runs as one plan, in order; at least one.</param>
/// <param name="Recurrence">When it runs.</param>
/// <param name="Reason">Why the schedule runs its commands, as on <see cref="CreateSchedule"/>; it replaces the stored one.</param>
[ContractName("schedule.update")]
[Label("en", "Change schedule")]
[Label("et", "Muuda ajakava")]
public sealed record UpdateSchedule(
    Guid CommandId,
    [Label("en", "Code"), Label("et", "Kood")] string Code,
    [AgentVisible(TrustReasons.CompanyText)] [Label("en", "Name"), Label("et", "Nimi")] string Name,
    [Label("en", "Steps"), Label("et", "Sammud")] IReadOnlyList<ScheduledStep> Steps,
    [Label("en", "Recurrence"), Label("et", "Kordumine")] Recurrence Recurrence,
    [AgentVisible(TrustReasons.CompanyText)] [Label("en", "Reason"), Label("et", "Põhjus"), Hint("en", "Why the schedule runs its commands; required when a step is a correction or a settings change, and each run is audited with it."), Hint("et", "Miks ajakava oma käske käivitab; kohustuslik, kui mõni samm on parandus või seadistuse muutmine, ja iga käivitus auditeeritakse sellega.")]
    [UnattributedPersonalData("free text of whoever saves the schedule (spec provenance-and-activity-log, review M3 of #368): it may name a person but belongs to no one subject")]
    [MaxTextLength(1000)]
    string? Reason = null) : Command(CommandId);

/// <summary>Pauses a schedule: no occurrence runs or is recorded until it is resumed. Pausing a paused schedule saves nothing.</summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="Code">The schedule code.</param>
[ContractName("schedule.pause")]
[Label("en", "Pause schedule")]
[Label("et", "Peata ajakava")]
public sealed record PauseSchedule(
    Guid CommandId,
    [Label("en", "Code"), Label("et", "Kood")] string Code) : Command(CommandId);

/// <summary>Resumes a paused schedule; it then runs as the issuing principal. Occurrences while it was paused are not run.</summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="Code">The schedule code.</param>
[ContractName("schedule.resume")]
[Label("en", "Resume schedule")]
[Label("et", "Jätka ajakava")]
public sealed record ResumeSchedule(
    Guid CommandId,
    [Label("en", "Code"), Label("et", "Kood")] string Code) : Command(CommandId);

/// <summary>
/// Records the outcome of one occurrence in the schedule's run stream. Kernel-internal: only the
/// scheduler issues it (on no surface). A Succeeded record is the last step of the occurrence's own
/// plan; Refused and Missed records commit alone. Occurrences are recorded in order and once.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="Code">The schedule code.</param>
/// <param name="Occurrence">The occurrence (UTC).</param>
/// <param name="Outcome">What happened.</param>
/// <param name="PlanId">The occurrence's plan id when it ran; null when Missed.</param>
/// <param name="Errors">The errors of a Refused occurrence, the reason of a Skipped one, stored as codes (<see cref="ScheduleRunError.Of"/>, spec currencies §8 decision 1); empty otherwise.</param>
/// <param name="Count">How many occurrences the record covers: the skipped ones of a Missed record; 1 otherwise.</param>
/// <param name="Through">The last skipped occurrence of a Missed record (equal to <paramref name="Occurrence"/> when it covers one); null otherwise.</param>
[ContractName("schedule.record-run")]
[Label("en", "Record schedule run"), Label("et", "Salvesta ajakava käivitus")]
[InternalCommand]
public sealed record RecordScheduleRun(
    Guid CommandId,
    string Code,
    DateTimeOffset Occurrence,
    ScheduleRunOutcome Outcome,
    Guid? PlanId,
    IReadOnlyList<ScheduleRunError> Errors,
    int Count = 1,
    DateTimeOffset? Through = null) : Command(CommandId);

/// <summary>What happened to an occurrence.</summary>
public enum ScheduleRunOutcome
{
    /// <summary>Its plan committed.</summary>
    Succeeded,

    /// <summary>It was refused (authorization, input or a typed error of a step); nothing of it committed.</summary>
    Refused,

    /// <summary>It was due while the scheduler was not running and a later occurrence ran instead.</summary>
    Missed,

    /// <summary>A policy required approval: its plan waits as a pending approval (spec policy-engine decision 14); nothing of it committed yet.</summary>
    AwaitingApproval,

    /// <summary>
    /// The occurrence ran and found nothing to do: a step's <see cref="IScheduledInput"/> returned
    /// <see cref="ScheduledInputResult.Skip"/> (docs/specs/planning.md "Changes to other specs", Kernel scheduler, P3). No
    /// step ran; the record commits alone, as for <see cref="Missed"/>, with the reason in its errors. Not a failure.
    /// </summary>
    Skipped,
}

/// <summary>An occurrence of a schedule was recorded.</summary>
/// <param name="Code">The schedule code.</param>
/// <param name="Occurrence">The occurrence (UTC).</param>
/// <param name="Outcome">What happened.</param>
/// <param name="PlanId">The occurrence's plan id, or null when Missed.</param>
/// <param name="Errors">The errors of a Refused occurrence (stored as codes from #741; with messages in older records).</param>
/// <param name="Count">How many occurrences the record covers: the skipped ones of a Missed record; 1 otherwise.</param>
/// <param name="Through">The last skipped occurrence of a Missed record; null otherwise.</param>
/// <param name="ScheduleVersion">The version of the schedule record the handler read (spec currencies §8 decision 5); null (and left out of the JSON) in records stored before #740.</param>
[ContractName("schedule.run-recorded")]
[Label("en", "Schedule run recorded"), Label("et", "Ajakava käivitus registreeritud")]
public sealed record ScheduleRunRecorded(
    string Code,
    DateTimeOffset Occurrence,
    ScheduleRunOutcome Outcome,
    Guid? PlanId,
    IReadOnlyList<ScheduleRunError> Errors,
    int Count = 1,
    DateTimeOffset? Through = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] long? ScheduleVersion = null) : Event;

/// <summary>A schedule as saved (the record's state; its version is the record version).</summary>
/// <param name="Code">The schedule code.</param>
/// <param name="Name">The name.</param>
/// <param name="Steps">The commands it runs as one plan.</param>
/// <param name="Recurrence">When it runs.</param>
/// <param name="Enabled">False while paused.</param>
/// <param name="RunAs">The principal who last saved it; occurrences run as this principal.</param>
/// <param name="RunAsOnBehalfOf">The person <paramref name="RunAs"/> acted for when it saved the schedule, or null.</param>
/// <param name="Scopes">
/// The scopes the saver's token was granted (<see cref="CommandContext.Scopes"/>), sorted ordinally; every run checks
/// each step's scope against them. Null when it was saved in-process without a token: a host that checks scopes then
/// refuses every run (<see cref="ScheduleErrorCodes.ScopeNotGranted"/>) until it is saved again; without such a check
/// (in-process tests) there is no ceiling.
/// </param>
/// <param name="Reason">Why the schedule runs its commands, as the saver gave it; each occurrence is audited with it. Null when none was given.</param>
public sealed record ScheduleState(
    string Code,
    [AgentVisible(TrustReasons.CompanyText)] string Name,
    IReadOnlyList<ScheduledStep> Steps,
    Recurrence Recurrence,
    bool Enabled,
    Actor RunAs,
    Actor? RunAsOnBehalfOf,
    IReadOnlyList<string>? Scopes = null,
    [AgentVisible(TrustReasons.CompanyText)] [UnattributedPersonalData("free text of whoever saved the schedule (review M3 of #368): it may name a person but belongs to no one subject")]
    string? Reason = null);

/// <summary>The run stream's state: the last recorded occurrence.</summary>
/// <param name="Code">The schedule code.</param>
/// <param name="LastOccurrence">The latest occurrence recorded.</param>
/// <param name="LastOutcome">Its outcome.</param>
/// <param name="LastPlanId">Its plan id, or null.</param>
/// <param name="LastErrors">Its errors.</param>
/// <param name="Recorded">How many occurrences were recorded.</param>
/// <param name="Awaiting">
/// The occurrences (the most recent 100) recorded <see cref="ScheduleRunOutcome.AwaitingApproval"/> and not yet resolved:
/// when a person approves one, its stored <see cref="ScheduleRunOutcome.Succeeded"/> record is accepted although later
/// occurrences were recorded since; when one is rejected, the scheduler records it
/// <see cref="ScheduleRunOutcome.Refused"/> (spec policy-engine decision 14). Null for none.
/// </param>
/// <param name="LastScheduleVersion">The <see cref="ScheduleRunRecorded.ScheduleVersion"/> of the last record (not changed by a late-resolved one); null for records stored before #740.</param>
/// <param name="RefusedSince">
/// The first refused occurrence of the open streak (spec currencies §8 decision 6); null when none, and in states folded
/// from records stored before #740, which have no stamp (their queue item is created at <paramref name="LastOccurrence"/>).
/// </param>
public sealed record ScheduleRunState(
    string Code,
    DateTimeOffset LastOccurrence,
    ScheduleRunOutcome LastOutcome,
    Guid? LastPlanId,
    IReadOnlyList<ScheduleRunError> LastErrors,
    long Recorded,
    IReadOnlyList<AwaitingRun>? Awaiting = null,
    long? LastScheduleVersion = null,
    DateTimeOffset? RefusedSince = null);

/// <summary>An occurrence whose plan waits for a person's approval.</summary>
/// <param name="PlanId">The occurrence's plan id.</param>
/// <param name="Occurrence">The occurrence (UTC).</param>
public sealed record AwaitingRun(Guid PlanId, DateTimeOffset Occurrence);

/// <summary>Stable error codes of schedules.</summary>
public static class ScheduleErrorCodes
{
    /// <summary>
    /// A schedule's reason is too long or not plain text: the code of a command's <c>provenance.reason</c> refusal, as the
    /// schedule's reason follows the same rules (spec provenance-and-activity-log PV105).
    /// </summary>
    [Text("en", "The reason must be plain text of at most 1000 characters.")]
    [Text("et", "Põhjus peab olema lihttekst ja kuni 1000 märki pikk.")]
    public const string ReasonInvalid = "provenance.invalid-reason";

    /// <summary>The code is not lowercase letters, digits and hyphens (at most 50).</summary>
    [Text("en", "The schedule code may have only lowercase letters, digits and hyphens (at most 50).")]
    [Text("et", "Ajakava koodis võivad olla ainult väiketähed, numbrid ja sidekriipsud (kuni 50).")]
    public const string CodeInvalid = "schedule.code-invalid";

    /// <summary>A schedule with this code already exists in the company.</summary>
    [Text("en", "A schedule with this code already exists.")]
    [Text("et", "Selle koodiga ajakava on juba olemas.")]
    [NextStep("en", "Change the existing schedule instead.")]
    [NextStep("et", "Muuda hoopis olemasolevat ajakava.")]
    public const string Duplicate = "schedule.duplicate";

    /// <summary>No schedule has this code. Suggests <c>schedule.create</c>.</summary>
    [Text("en", "There is no schedule with this code.")]
    [Text("et", "Selle koodiga ajakava pole.")]
    [NextStep("en", "Create the schedule first.")]
    [NextStep("et", "Loo kõigepealt ajakava.")]
    public const string NotFound = "schedule.not-found";

    /// <summary>The name is blank.</summary>
    [Text("en", "The schedule needs a name.")]
    [Text("et", "Ajakaval peab olema nimi.")]
    public const string NameRequired = "schedule.name-required";

    /// <summary>The schedule has no steps.</summary>
    [Text("en", "The schedule has no steps.")]
    [Text("et", "Ajakaval pole ühtegi sammu.")]
    public const string NoSteps = "schedule.no-steps";

    /// <summary>A step names a command no installed module has.</summary>
    [Text("en", "A step names a command that does not exist.")]
    [Text("et", "Samm viitab käsule, mida pole.")]
    public const string UnknownCommand = "schedule.unknown-command";

    /// <summary>
    /// A step names a command that cannot be scheduled: a <c>schedule.*</c> command, a company-creating or kernel-internal
    /// command, a decision on an approval (<c>approval.approve</c>, <c>approval.reject</c>, rule <c>approval-by-person</c>,
    /// #921), or one only a person signed in now may run (<see cref="RequiresSignedInPersonAttribute"/>, rule
    /// <c>signed-in-person</c>, #813), refused when the schedule is saved, updated, resumed or runs.
    /// </summary>
    [Text("en", "A step names a command that cannot be scheduled.")]
    [Text("et", "Samm viitab käsule, mida ei saa ajastada.")]
    public const string CommandNotSchedulable = "schedule.command-not-schedulable";

    /// <summary>
    /// A step's arguments do not read as its command, by the rules of a command over REST and MCP (spec currencies 8.11): not an object, a
    /// member the command does not have, one in another casing or given twice, a value of another kind, a number with more decimals than
    /// its member takes (rule <c>scale</c>), a member only the server fills (rule <c>server-filled</c>), or a <c>commandId</c>. The args
    /// name the command, the member and, for another casing, the name it must have (<c>expected</c>).
    /// </summary>
    [Text("en", "The arguments of a step do not fit its command[ {command:command}][: {member}][ must be written {expected}].")]
    [Text("et", "Sammu argumendid ei sobi selle käsuga[ {command:command}][: {member}][ tuleb kirjutada kujul {expected}].")]
    [NextStep("en", "Correct the arguments of the step and save the schedule again.")]
    [NextStep("et", "Paranda sammu argumendid ja salvesta ajakava uuesti.")]
    public const string InvalidArguments = "schedule.invalid-arguments";

    /// <summary>The cron expression is not a valid 5-field expression.</summary>
    [Text("en", "The repetition rule is not a valid cron expression.")]
    [Text("et", "Kordumise reegel pole kehtiv cron-avaldis.")]
    public const string InvalidRecurrence = "schedule.invalid-recurrence";

    /// <summary>The time zone is not a known IANA time zone.</summary>
    [Text("en", "The time zone is not known.")]
    [Text("et", "Ajavöönd on tundmatu.")]
    public const string InvalidTimeZone = "schedule.invalid-time-zone";

    /// <summary><c>record.restore-version</c> on a schedule. Suggests <c>schedule.update</c>.</summary>
    [Text("en", "A schedule cannot be set back to an earlier version this way.")]
    [Text("et", "Ajakava ei saa sel viisil varasemale versioonile taastada.")]
    [NextStep("en", "Change the schedule to what the earlier version had.")]
    [NextStep("et", "Muuda ajakava selliseks, nagu see varasemas versioonis oli.")]
    public const string RestoreNotSupported = "schedule.restore-not-supported";

    /// <summary>The occurrence is not after the last one recorded.</summary>
    [Text("en", "This run of the schedule is already recorded.")]
    [Text("et", "See ajakava käivitus on juba kirjas.")]
    public const string OccurrenceAlreadyRecorded = "schedule.occurrence-already-recorded";

    /// <summary>A step's command needs a scope the saver's token was not granted (at save), or the schedule's stored scopes lack (at run); <see cref="TypedError.Rule"/> names the scope.</summary>
    [Text("en", "A step needs a permission the schedule was not given.")]
    [Text("et", "Samm vajab õigust, mida ajakavale pole antud.")]
    [NextStep("en", "Save the schedule again as a user who has the permissions its steps need.")]
    [NextStep("et", "Salvesta ajakava uuesti kasutajana, kellel on sammude jaoks vajalikud õigused.")]
    public const string ScopeNotGranted = "schedule.scope-not-granted";

    /// <summary>A step's arguments miss a member the command requires and no scheduled input fills. The args name the command and the members.</summary>
    [Text("en", "A step is missing a value its command requires[: {command:command} needs {members}].")]
    [Text("et", "Sammul puudub väärtus, mida selle käsk nõuab[: {command:command} vajab {members}].")]
    [NextStep("en", "Add the missing values to the step and save the schedule again.")]
    [NextStep("et", "Lisa sammule puuduvad väärtused ja salvesta ajakava uuesti.")]
    public const string StepInvalid = "schedule.step-invalid";

    /// <summary>A Succeeded run was recorded for a paused schedule: a run that started before the pause aborts.</summary>
    [Text("en", "The schedule is paused.")]
    [Text("et", "Ajakava on peatatud.")]
    [NextStep("en", "Resume the schedule; its next run then takes place.")]
    [NextStep("et", "Jätka ajakava; siis toimub selle järgmine käivitus.")]
    public const string Paused = "schedule.paused";

    /// <summary>
    /// A run record's error carries a message or a suggestion: a run record holds only error codes (spec currencies §8
    /// decision 1, #741). Field <c>errors[i]</c>, rule <c>errors-stored-as-codes</c>.
    /// </summary>
    [Text("en", "A run record may hold only error codes, not messages.")]
    [Text("et", "Käivituse kirjes tohib olla ainult veakoode, mitte teateid.")]
    public const string ErrorNotStoredAsCode = "schedule.error-not-stored-as-code";
}

/// <summary>
/// Decides whether a schedule's principal may run a command now, and builds its context. The host
/// implements it over the identity store with the same rules as a token (active membership, a role in
/// the company that allows the command; for an agent, its ceiling and its owner). Never used by handlers.
/// </summary>
public interface ISchedulePrincipals
{
    /// <summary>Allows with the context to run in, or denies with a typed error (<see cref="AccessErrorCodes"/>).</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="company">The schedule's company.</param>
    /// <param name="runAs">The schedule's principal.</param>
    /// <param name="onBehalfOf">The person the principal acted for, or null.</param>
    /// <param name="contractName">The command to run.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    Task<AccessDecision> AuthorizeAsync(TenantId tenant, CompanyId company, Actor runAs, Actor? onBehalfOf, string contractName, CancellationToken cancellationToken = default);

    /// <summary>
    /// Whether somebody who is not calling now may run a command in the company: whoever asked for a plan that approves
    /// another approval, at the moment that plan is approved (spec policy-engine decision 16). The rules of
    /// <see cref="AuthorizeAsync"/>, except those that hold only for schedules. Null when they may, else the refusal.
    /// The default asks <see cref="AuthorizeAsync"/>.
    /// </summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="company">The approval's company.</param>
    /// <param name="actor">Who asked for the plan.</param>
    /// <param name="onBehalfOf">The person they acted for, or null.</param>
    /// <param name="contractName">The command (or route operation).</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    async Task<TypedError?> RefusalOfAsync(TenantId tenant, CompanyId company, Actor actor, Actor? onBehalfOf, string contractName, CancellationToken cancellationToken = default)
    {
        var decision = await AuthorizeAsync(tenant, company, actor, onBehalfOf, contractName, cancellationToken).ConfigureAwait(false);
        return decision.Allowed ? null : decision.Error ?? new TypedError(AccessErrorCodes.NotPermitted, $"They may not run '{contractName}'.", rule: "role");
    }
}

/// <summary>
/// Prepares the I/O-derived fields of a scheduled command outside the deterministic core before the
/// scheduler submits it, e.g. fetching the day's exchange rates for <c>currency.import-rates</c>. One
/// per command contract name. It may do I/O; it never writes; what it returns runs through the normal
/// command pipeline.
/// </summary>
public interface IScheduledInput
{
    /// <summary>The contract name of the command it prepares.</summary>
    string Command { get; }

    /// <summary>Returns the command to run, or typed errors that refuse the occurrence.</summary>
    /// <param name="request">The occurrence and the command decoded from the step's arguments.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    Task<ScheduledInputResult> PrepareAsync(ScheduledInputRequest request, CancellationToken cancellationToken = default);
}

/// <summary>What an <see cref="IScheduledInput"/> is asked to prepare.</summary>
/// <param name="Context">The context the occurrence runs in (the schedule's principal and company).</param>
/// <param name="Schedule">The schedule code.</param>
/// <param name="Step">The step index, from 0; errors name fields under <c>steps[{Step}].arguments</c>.</param>
/// <param name="Occurrence">The occurrence (UTC).</param>
/// <param name="OccurrenceDate">The occurrence's date in the schedule's time zone.</param>
/// <param name="Command">
/// The command decoded from the step's arguments, with the step's derived command id and without what they say of a member only the
/// server fills.
/// </param>
/// <param name="State">
/// Committed state of the tenant, read-only, for an input that needs to know what is stored (e.g. the latest imported
/// rate, to backfill the days after it); null when the caller gives none.
/// </param>
public sealed record ScheduledInputRequest(
    CommandContext Context,
    string Schedule,
    int Step,
    DateTimeOffset Occurrence,
    DateOnly OccurrenceDate,
    Command Command,
    IStateStore? State = null);

/// <summary>The prepared command, or why the occurrence is refused.</summary>
/// <param name="Command">The command to run (the scheduler keeps the step's command id); null when refused.</param>
/// <param name="Errors">Typed errors; non-empty refuses the occurrence.</param>
/// <param name="Sources">Inputs the command was derived from (e.g. the fetched feed and its hash), added to the plan's provenance.</param>
/// <param name="Preceding">
/// Further commands to run before <paramref name="Command"/> in the occurrence's one plan, in order (e.g. the imports of
/// days a failed run left out); the scheduler gives them derived ids (<see cref="Schedules.PrecedingStepId"/>).
/// </param>
/// <param name="Skip">
/// Why the occurrence has nothing to do (docs/specs/planning.md "Changes to other specs", Kernel scheduler, P3): with no
/// command and no errors, no step of the occurrence runs and the run is recorded <see cref="ScheduleRunOutcome.Skipped"/>
/// with this reason in its errors. Null otherwise; a null command without errors and without a skip is refused as before.
/// </param>
public sealed record ScheduledInputResult(
    Command? Command,
    IReadOnlyList<TypedError> Errors,
    IReadOnlyList<SourceReference>? Sources = null,
    IReadOnlyList<Command>? Preceding = null,
    TypedError? Skip = null)
{
    /// <summary>Nothing to do this occurrence: no command, no errors, <see cref="Skip"/> = <paramref name="reason"/>.</summary>
    /// <param name="reason">The typed reason, e.g. <c>planning.nothing-to-save</c>.</param>
    public static ScheduledInputResult Nothing(TypedError reason) =>
        new(null, [], Skip: reason ?? throw new ArgumentNullException(nameof(reason)));
}
