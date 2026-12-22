using System.Text.Json;

namespace NewDay.Kernel;

/// <summary>
/// Applies a replacement of personal texts (opening, the placeholder of an erased subject, a mask) to what the kernels
/// return: step results, recorded events, audit records, record versions and states (spec personal-data decision 3).
/// </summary>
public static class PersonalDataViews
{
    /// <summary>The mask personal texts are compared under when a retry names an erased subject (decision 11).</summary>
    public const string Mask = "*";

    /// <summary>A step with its command, events and records mapped.</summary>
    /// <param name="step">The step.</param>
    /// <param name="replace">The replacement of one text (null: kept).</param>
    public static StepResult Map(StepResult step, Func<PersonalText, string?> replace)
    {
        ArgumentNullException.ThrowIfNull(step);
        return step with
        {
            Command = PersonalDataInventory.Transform(step.Command, replace),
            Events = [.. step.Events.Select(e => e with { Event = PersonalDataInventory.Transform(e.Event, replace) })],
            Records = [.. step.Records.Select(r => r with { State = PersonalDataInventory.Transform(r.State, replace) })],
        };
    }

    /// <summary>An event with its personal texts mapped.</summary>
    /// <param name="recorded">The event.</param>
    /// <param name="replace">The replacement.</param>
    public static RecordedEvent Map(RecordedEvent recorded, Func<PersonalText, string?> replace)
    {
        ArgumentNullException.ThrowIfNull(recorded);
        return PersonalDataInventory.Holds(recorded.Event.GetType()) ? recorded with { Event = PersonalDataInventory.Transform(recorded.Event, replace) } : recorded;
    }

    /// <summary>An audit record with its command mapped.</summary>
    /// <param name="audit">The record.</param>
    /// <param name="replace">The replacement.</param>
    public static AuditRecord Map(AuditRecord audit, Func<PersonalText, string?> replace)
    {
        ArgumentNullException.ThrowIfNull(audit);
        return PersonalDataInventory.Holds(audit.Command.GetType()) ? audit with { Command = PersonalDataInventory.Transform(audit.Command, replace) } : audit;
    }

    /// <summary>A record version with its state mapped.</summary>
    /// <param name="version">The version.</param>
    /// <param name="replace">The replacement.</param>
    public static StoredRecordVersion Map(StoredRecordVersion version, Func<PersonalText, string?> replace)
    {
        ArgumentNullException.ThrowIfNull(version);
        return PersonalDataInventory.Holds(version.State.GetType()) ? version with { State = PersonalDataInventory.Transform(version.State, replace) } : version;
    }

    /// <summary>A snapshot with its state mapped.</summary>
    /// <param name="snapshot">The snapshot.</param>
    /// <param name="replace">The replacement.</param>
    public static StreamSnapshot Map(StreamSnapshot snapshot, Func<PersonalText, string?> replace) =>
        snapshot.State is { } state && PersonalDataInventory.Holds(state.GetType()) ? new StreamSnapshot(PersonalDataInventory.Transform(state, replace), snapshot.Version) : snapshot;

    /// <summary>
    /// The idempotency fingerprint of a command with every personal text masked: what a retry is compared on when a
    /// subject it names is erased, so the comparison is no oracle for the erased data (spec personal-data decision 11).
    /// </summary>
    /// <param name="context">The context.</param>
    /// <param name="command">The command.</param>
    public static string MaskedCommandFingerprint(CommandContext context, Command command) =>
        KernelIdempotency.CommandFingerprint(context, PersonalDataInventory.Transform(command, _ => Mask));

    /// <summary>The plan fingerprint with every personal text masked (see <see cref="MaskedCommandFingerprint"/>).</summary>
    /// <param name="context">The context.</param>
    /// <param name="plan">The plan.</param>
    public static string MaskedPlanFingerprint(CommandContext context, CommandPlan plan)
    {
        ArgumentNullException.ThrowIfNull(plan);
        return KernelIdempotency.PlanFingerprint(context, new CommandPlan(plan.PlanId, [.. plan.Commands.Select(c => PersonalDataInventory.Transform(c, _ => Mask))]));
    }

    /// <summary>The subjects a plan's commands name through their personal data.</summary>
    /// <param name="commands">The commands.</param>
    public static IReadOnlyList<PersonalDataSubject> Subjects(IEnumerable<Command> commands) =>
        [.. commands.SelectMany(PersonalDataInventory.Subjects).Distinct()];

    /// <summary>
    /// A JSON text of a value of <paramref name="type"/>, deserialized after <paramref name="replace"/> mapped its personal
    /// texts, and <paramref name="shared"/> each provenance text with its whole list (spec provenance-shared-key decision 9).
    /// </summary>
    /// <param name="json">The JSON.</param>
    /// <param name="type">The type.</param>
    /// <param name="replace">The replacement; null: none.</param>
    /// <param name="shared">The replacement of a provenance text; null: <paramref name="replace"/> is asked for each person of its list.</param>
    public static object? Deserialize(string json, Type type, Func<PersonalText, string?>? replace, Func<SharedPersonalText, string?>? shared)
    {
        ArgumentNullException.ThrowIfNull(type);
        if (replace is null || !PersonalDataInventory.Holds(type))
        {
            return JsonSerializer.Deserialize(json, type, KernelJson.Options);
        }

        var node = System.Text.Json.Nodes.JsonNode.Parse(json);
        if (shared is null)
        {
            PersonalDataInventory.Walk(node, type, replace);
        }
        else
        {
            PersonalDataInventory.Walk(node, type, replace, shared);
        }

        return node.Deserialize(type, KernelJson.Options);
    }
}
