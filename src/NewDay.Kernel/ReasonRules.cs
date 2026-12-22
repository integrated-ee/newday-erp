using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json;

namespace NewDay.Kernel;

/// <summary>
/// The reason rules of spec docs/specs/provenance-and-activity-log.md sections 2 and 3 (#368): an agent always gives a
/// reason (rule <c>agent-reason</c>), and a command marked <see cref="RequiresReasonAttribute"/> needs one from persons
/// and services (rule <c>requires-reason</c>; the system is not checked). Pure: they read the context and the command,
/// never state. The reason is <see cref="CommandContext.Provenance"/>'s <see cref="Provenance.Reason"/>, or for a marked
/// command with a reason member the member's non-blank text.
/// </summary>
public static class ReasonRules
{
    /// <summary>The rule of the refusal of an agent's command without a reason.</summary>
    public const string AgentRule = "agent-reason";

    /// <summary>The rule of the refusal of a marked command without a reason.</summary>
    public const string MarkedRule = "requires-reason";

    /// <summary>The wire path of the reason in the request envelope.</summary>
    public const string ReasonField = "provenance.reason";

    private static readonly ConcurrentDictionary<Type, Marking?> Markings = new();

    /// <summary>
    /// The refusal (execute) or warning (simulate) of an agent's plan without a reason, about its first command; null
    /// when the actor is not an agent or the context carries a reason.
    /// </summary>
    /// <param name="context">The plan's context, provenance included.</param>
    /// <param name="first">The plan's first command.</param>
    public static TypedError? AgentWithoutReason(CommandContext context, Command first)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(first);
        return context.Actor.Kind == ActorKind.Agent && !HasText(context.Provenance?.Reason)
            ? Error(AgentRule, first is PartnerCommand pc ? pc.ContractName : NameOf(first.GetType()), ReasonField)
            : null;
    }

    /// <summary>
    /// The refusal (execute) or warning (simulate) of a marked command a person or a service runs without a reason;
    /// null when the command is not marked, the actor is the system or an agent (the agent rule covers it), or a reason
    /// is given in the context or in the command's reason member.
    /// </summary>
    /// <param name="context">The step's context, provenance included.</param>
    /// <param name="command">The command as submitted.</param>
    /// <param name="commandType">
    /// The command type of a contract name, for a schedule's steps: a schedule that runs a marked command needs a reason
    /// when it is saved (review M3 of #368); null to skip that check.
    /// </param>
    /// <param name="partnerRequiresReason">Optional predicate returning true for partner commands declared <c>requiresReason: true</c> (#552).</param>
    public static TypedError? MarkedWithoutReason(
        CommandContext context,
        Command command,
        Func<string, Type?>? commandType = null,
        Func<string, bool>? partnerRequiresReason = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(command);
        if (context.Actor.Kind is ActorKind.System or ActorKind.Agent)
        {
            return null;
        }

        if (ScheduleOf(command) is { } schedule)
        {
            return (commandType is not null || partnerRequiresReason is not null)
                && schedule.Steps.Any(s => s?.Command is { } name
                    && ((commandType?.Invoke(name) is { } type && IsMarked(type)) || (partnerRequiresReason?.Invoke(name) == true)))
                && !HasText(context.Provenance?.Reason)
                && !HasText(schedule.Reason)
                    ? Error(MarkedRule, NameOf(command.GetType()), ReasonField)
                    : null;
        }

        if (command is PartnerCommand partnerCommand)
        {
            return partnerRequiresReason?.Invoke(partnerCommand.ContractName) == true && !HasText(context.Provenance?.Reason)
                ? Error(MarkedRule, partnerCommand.ContractName, ReasonField)
                : null;
        }

        if (MarkingOf(command.GetType()) is not { } marking)
        {
            return null;
        }

        if (HasText(context.Provenance?.Reason) || (marking.Member is { } member && HasText(member.GetValue(command) as string)))
        {
            return null;
        }

        return Error(MarkedRule, NameOf(command.GetType()), marking.Field ?? ReasonField);
    }

    /// <summary>
    /// The trimmed text of a marked command's reason member, or null when the command has none or it is blank: what the
    /// audit record keeps as the reason when the context gave none (PV46).
    /// </summary>
    /// <param name="command">The command.</param>
    public static string? MemberReason(Command command)
    {
        ArgumentNullException.ThrowIfNull(command);
        return MarkingOf(command.GetType())?.Member?.GetValue(command) is string text && HasText(text) ? text.Trim() : null;
    }

    /// <summary>
    /// The refusal of a marked command's reason member that the rules of <c>provenance.reason</c> do not take
    /// (<see cref="TextProblem"/>: <c>max-length</c> or <c>plain-text</c>, a U+0000 included), at the member's field; null
    /// when the command has no reason member, it is blank, or it can be kept. Checked in execute and simulate before the
    /// step's hooks, since the member becomes the audit's reason (PV46) and a provenance cannot hold U+0000 (#201).
    /// </summary>
    /// <param name="command">The command as submitted or decided.</param>
    public static TypedError? MemberReasonProblem(Command command)
    {
        ArgumentNullException.ThrowIfNull(command);
        return MarkingOf(command.GetType()) is { Field: { } field } && MemberReason(command) is { } reason && TextProblem(reason) is { } problem
            ? new TypedError(
                KernelErrorCodes.ReasonInvalid,
                problem.Message,
                field,
                problem.Rule,
                args: problem.Rule == "max-length"
                    ? new Dictionary<string, string>(StringComparer.Ordinal) { ["max"] = MaxLength.ToString(System.Globalization.CultureInfo.InvariantCulture) }
                    : null)
            : null;
    }

    /// <summary>
    /// A schedule command whose own reason is blank, with the context's reason kept in it (trimmed), so every occurrence is
    /// audited with the saver's reason (review M3 of #368); null when the command is no schedule command, has its own
    /// reason, or the context gives none. The copy is the schedule's own reason from then on, so the schedule's handler
    /// checks it with <see cref="TextProblem"/> like a reason the caller typed: a context reason with a sealed form (an
    /// in-process caller's; the surfaces refuse one) is refused as <c>provenance.invalid-reason</c>, rule
    /// <c>plain-text</c>, at <c>reason</c> (spec provenance-shared-key decision 3).
    /// </summary>
    /// <param name="context">The step's context, provenance included.</param>
    /// <param name="command">The command.</param>
    public static Command? WithScheduleReason(CommandContext context, Command command)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(command);
        if (ScheduleOf(command) is not { } schedule || HasText(schedule.Reason) || context.Provenance?.Reason is not { } reason || !HasText(reason))
        {
            return null;
        }

        return command switch
        {
            CreateSchedule create => create with { Reason = reason.Trim() },
            UpdateSchedule update => update with { Reason = reason.Trim() },
            _ => null,
        };
    }

    private static (IReadOnlyList<ScheduledStep> Steps, string? Reason)? ScheduleOf(Command command) => command switch
    {
        CreateSchedule create => (create.Steps ?? [], create.Reason),
        UpdateSchedule update => (update.Steps ?? [], update.Reason),
        _ => null,
    };

    /// <summary>True when the command type carries <see cref="RequiresReasonAttribute"/>.</summary>
    /// <param name="commandType">The command type.</param>
    public static bool IsMarked(Type commandType) => MarkingOf(commandType) is not null;

    /// <summary>The JSON name of a marked command's reason member (e.g. <c>reason</c>), or null.</summary>
    /// <param name="commandType">The command type.</param>
    public static string? ReasonMemberField(Type commandType) => MarkingOf(commandType)?.Field;

    /// <summary>
    /// Why a command type's <see cref="RequiresReasonAttribute.Member"/> cannot hold a reason (no such public property, or
    /// not text), naming the command and the member; null when it is fine or not set (PV42).
    /// </summary>
    /// <param name="commandType">The command type.</param>
    /// <param name="contractName">The command's contract name.</param>
    public static string? MemberProblem(Type commandType, string contractName)
    {
        ArgumentNullException.ThrowIfNull(commandType);
        var attribute = commandType.GetCustomAttribute<RequiresReasonAttribute>(inherit: false);
        if (attribute?.Member is not { } name)
        {
            return null;
        }

        var property = commandType.GetProperty(name, BindingFlags.Public | BindingFlags.Instance);
        return property is null
            ? $"Command '{contractName}' names the reason member '{name}' in [RequiresReason], but it has no public member '{name}'."
            : property.PropertyType != typeof(string)
                ? $"Command '{contractName}' names the reason member '{name}' in [RequiresReason], but '{name}' is {property.PropertyType.Name}, not text."
                : null;
    }

    private static Marking? MarkingOf(Type type) => Markings.GetOrAdd(type, static t =>
    {
        var attribute = t.GetCustomAttribute<RequiresReasonAttribute>(inherit: false);
        if (attribute is null)
        {
            return null;
        }

        var member = attribute.Member is { } name ? t.GetProperty(name, BindingFlags.Public | BindingFlags.Instance) : null;
        return member is not null && member.PropertyType == typeof(string)
            ? new Marking(member, JsonNamingPolicy.CamelCase.ConvertName(member.Name))
            : new Marking(null, null);
    });

    /// <summary>The most characters of a reason, after trimming.</summary>
    public const int MaxLength = 1000;

    /// <summary>
    /// A reason as kept: trimmed, and null when it is only white space and invisible characters (U+200B-U+200D, U+2060,
    /// U+FEFF), which is no reason (PV98). The one rule for the request envelope, schedules and uploads.
    /// </summary>
    /// <param name="text">The text given, or null.</param>
    public static string? Normalize(string? text)
    {
        var trimmed = text?.Trim();
        return trimmed is { Length: > 0 } && trimmed.Any(c => !char.IsWhiteSpace(c) && !IsInvisible(c)) ? trimmed : null;
    }

    /// <summary>
    /// Why a normalized reason cannot be kept, as a rule and a message: <c>plain-text</c> when the whole reason has a sealed
    /// form (<c>pd1:</c> or <c>pd2:</c>, spec provenance-shared-key decision 3: the kernel would otherwise hold a copied
    /// ciphertext as a reason); <c>max-length</c> (over <see cref="MaxLength"/> characters); or <c>plain-text</c> (control
    /// characters but line breaks and tabs, text direction controls, or no letter or digit at all); null when it can. A
    /// text that only starts like a form ("pd2: see the note") is plain text.
    /// </summary>
    /// <param name="reason">The reason, normalized.</param>
    public static (string Rule, string Message)? TextProblem(string reason)
    {
        ArgumentNullException.ThrowIfNull(reason);
        if (ProvenanceSealing.HasSealedForm(reason))
        {
            return ("plain-text", "The reason must be plain text, not a sealed personal-data value (pd1: or pd2:): say why in your own words.");
        }

        if (reason.Length > MaxLength)
        {
            return ("max-length", string.Create(System.Globalization.CultureInfo.InvariantCulture, $"The reason has {reason.Length} characters; give at most {MaxLength}."));
        }

        if (reason.Any(c => (char.IsControl(c) && c is not '\n' and not '\r' and not '\t') || IsBidiControl(c)))
        {
            return ("plain-text", "The reason must be plain text: line breaks and tabs are fine, other control characters and text direction controls are not.");
        }

        return reason.Any(char.IsLetterOrDigit) ? null : ("plain-text", "The reason must say something: give at least one letter or digit.");
    }

    private static bool IsInvisible(char c) => c is (>= '\u200B' and <= '\u200D') or '\u2060' or '\uFEFF';

    /// <summary>The formatting characters that reorder how text reads (bidi embeddings, overrides, isolates and marks).</summary>
    private static bool IsBidiControl(char c) => c is '\u061C' or '\u200E' or '\u200F' or (>= '\u202A' and <= '\u202E') or (>= '\u2066' and <= '\u2069');

    /// <summary>A reason says something: at least one letter or digit (whitespace or punctuation alone is no reason).</summary>
    private static bool HasText(string? text) => text is not null && text.Any(char.IsLetterOrDigit);

    private static string NameOf(Type type) => ContractNameAttribute.Of(type) ?? type.Name;

    private static TypedError Error(string rule, string command, string field) => new(
        KernelErrorCodes.ReasonRequired,
        rule == AgentRule
            ? $"{command} is run by an agent, and an agent always says why: give a reason in {ReasonField}."
            : $"{command} needs a reason: say why this is done in {field}.",
        field,
        rule,
        new SuggestedCommand(command, $"Run it again with a reason ({field})."));

    private sealed record Marking(PropertyInfo? Member, string? Field);
}
