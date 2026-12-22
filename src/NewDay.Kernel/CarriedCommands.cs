using System.Text.Json;

namespace NewDay.Kernel;

/// <summary>
/// The commands an approval or a schedule carries, by contract name (spec docs/specs/slice-2/identity.md, I61): an
/// approval's steps and follow-ups, a schedule's steps, and the steps of the schedule that a carried <c>schedule.create</c>
/// or <c>schedule.update</c> saves. Pure: it says what is carried, never who may read it.
/// </summary>
public static class CarriedCommands
{
    /// <summary>True for a category whose records carry commands: approvals and schedules.</summary>
    /// <param name="category">The category of a stream.</param>
    public static bool AreIn(string category) => category is Approvals.Category or Schedules.Category;

    /// <summary>
    /// The contract names of the commands <paramref name="shown"/> carries, none when it carries none. One step of an
    /// approval, and a command, count themselves. Null when they cannot be told: a type this class does not know, a step
    /// or a command without a name, or a stored schedule command that no longer reads. A reader's right cannot be judged
    /// then, so null is no permission.
    /// </summary>
    /// <param name="shown">
    /// A state of an approval or a schedule, the view of its record, one stored step or follow-up (a
    /// <see cref="ProposedStep"/>), a command or an event.
    /// </param>
    public static IReadOnlySet<string>? Of(object shown)
    {
        ArgumentNullException.ThrowIfNull(shown);
        if (StepsOf(shown) is not { } steps)
        {
            return null;
        }

        var names = new HashSet<string>(StringComparer.Ordinal);
        if (shown is Command itself)
        {
            if (NameOf(itself) is not { } name)
            {
                return null;
            }

            names.Add(name);
        }

        foreach (var (command, input) in steps)
        {
            if (command is null)
            {
                return null;
            }

            names.Add(command);
            if (ScheduleCommand(command) is { } type)
            {
                if (Read(input, type) is not { } schedule || Of(schedule) is not { } inner)
                {
                    return null;
                }

                names.UnionWith(inner);
            }
        }

        return names;
    }

    /// <summary>The steps of a value that carries commands, each with its stored input; null when they are missing or for a value nobody knows.</summary>
    private static IEnumerable<(string? Command, JsonElement Input)>? StepsOf(object shown) => shown switch
    {
        ProposedStep step => Stored([step], null),
        ApprovalState approval => Stored(approval.Steps, approval.FollowUps),
        ApprovalRequested requested => Stored(requested.Steps, requested.FollowUps),
        RequestApproval request => Stored(request.Steps, request.FollowUps),
        ScheduleState schedule => Stored(schedule.Steps),
        CreateSchedule create => Stored(create.Steps),
        UpdateSchedule update => Stored(update.Steps),

        // The view has the arguments as text. No schedule may hold a schedule command, so they are not read.
        ScheduleView view => view.Steps?.Select(s => (s?.Command, default(JsonElement))),

        // No other command and no other event stores a command (GuardedCommandTests finds every type that does).
        Command or Event => [],
        _ => null,
    };

    /// <summary>An approval's steps and follow-ups; one stored before follow-ups were recorded has none to show.</summary>
    private static IEnumerable<(string? Command, JsonElement Input)>? Stored(IReadOnlyList<ProposedStep>? steps, IReadOnlyList<ProposedStep>? followUps) =>
        steps?.Concat(followUps ?? []).Select(s => (s?.Command, s?.Input ?? default));

    private static IEnumerable<(string? Command, JsonElement Input)>? Stored(IReadOnlyList<ScheduledStep>? steps) =>
        steps?.Select(s => (s?.Command, s?.Arguments ?? default));

    /// <summary>A command's contract name: a partner module's command has it in its envelope, any other on its type.</summary>
    private static string? NameOf(Command command) =>
        command is PartnerCommand partner ? partner.ContractName : ContractNameAttribute.Of(command.GetType());

    /// <summary>The type of a command that saves a schedule's steps; null for any other command.</summary>
    private static Type? ScheduleCommand(string command) =>
        command == ContractNameAttribute.Of(typeof(CreateSchedule)) ? typeof(CreateSchedule)
        : command == ContractNameAttribute.Of(typeof(UpdateSchedule)) ? typeof(UpdateSchedule)
        : null;

    /// <summary>A stored command as its type, as the kernel reads it when the approval runs; null when it does not read.</summary>
    private static object? Read(JsonElement input, Type type)
    {
        try
        {
            return input.Deserialize(type, KernelJson.Options);
        }
        catch (Exception e) when (e is JsonException or NotSupportedException or InvalidOperationException or ArgumentException or FormatException)
        {
            return null;
        }
    }
}
