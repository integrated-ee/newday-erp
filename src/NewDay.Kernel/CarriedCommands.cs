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
    /// The contract names of the commands <paramref name="shown"/> carries, none when it carries none. Null when they
    /// cannot be told: a type this class does not know, a step without a command, or a stored schedule command that no
    /// longer reads. A reader's right cannot be judged then, so null is no permission.
    /// </summary>
    /// <param name="shown">A state of an approval or a schedule, or the view of its record.</param>
    public static IReadOnlySet<string>? Of(object shown)
    {
        ArgumentNullException.ThrowIfNull(shown);
        if (StepsOf(shown) is not { } steps)
        {
            return null;
        }

        var names = new HashSet<string>(StringComparer.Ordinal);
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

    /// <summary>The steps of a value that carries commands, each with its stored input; null for any other value.</summary>
    private static IEnumerable<(string? Command, JsonElement Input)>? StepsOf(object shown) => shown switch
    {
        // An approval stored before follow-ups were recorded has none to show.
        ApprovalState { Steps: { } steps } approval => steps.Concat(approval.FollowUps ?? []).Select(s => (s?.Command, s?.Input ?? default)),
        ScheduleState { Steps: { } steps } => Stored(steps),
        CreateSchedule { Steps: { } steps } => Stored(steps),
        UpdateSchedule { Steps: { } steps } => Stored(steps),

        // The view has the arguments as text. No schedule may hold a schedule command, so they are not read.
        ScheduleView { Steps: { } steps } => steps.Select(s => (s?.Command, default(JsonElement))),
        _ => null,
    };

    private static IEnumerable<(string? Command, JsonElement Input)> Stored(IReadOnlyList<ScheduledStep> steps) =>
        steps.Select(s => (s?.Command, s?.Arguments ?? default));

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
