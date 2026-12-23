using System.Text.Json;
using System.Text.RegularExpressions;
using NewDay.Kernel;

namespace NewDay.Contracts;

/// <summary>
/// The errors of schedule runs stored before #741, as a reader may see them (spec docs/specs/slice-2/currencies.md §8, erratum #958).
/// They were stored with their text. Where <see cref="IReadAccessPolicy.MayReadErrorText"/> says no, an error is shown by its codes,
/// and a text that joins several is left out whole. What is stored stays as it is. A reader that sees no untrusted text gets none of
/// these texts anyway, so nothing changes for it.
/// </summary>
internal static partial class OldRunErrors
{
    /// <summary>The field of a run's state that lists its errors, by its JSON name.</summary>
    private static readonly string ErrorsField = JsonNamingPolicy.CamelCase.ConvertName(nameof(ScheduleRunState.LastErrors));

    /// <summary>A schedule's view, a row of its runs or their state as the caller may see it; anything else as it is.</summary>
    internal static object Shown(object value, Caller caller, IReadAccessPolicy policy)
    {
        bool InError(ScheduleRunError e) => (e.Message is not null || e.Suggestion is not null) && !policy.MayReadErrorText(caller, e.Code);
        bool InText(string? text) => text is not null && ErrorWithMessage().Matches(text).Any(m => !policy.MayReadErrorText(caller, m.Groups["code"].Value));

        // A schedule gives the codes beside the text, so they decide wherever the text has a message.
        bool InView(ScheduleView s) => InText(s.LastErrors)
            || (s.LastErrors?.Contains(": ", StringComparison.Ordinal) == true && s.LastStoredErrors?.Any(e => !policy.MayReadErrorText(caller, e.Code)) == true);

        return !caller.SeesUntrustedText ? value : value switch
        {
            ScheduleView schedule when InView(schedule) => schedule with { LastErrors = null },
            ScheduleRunRow row when InText(row.Errors) => row with { Errors = null },
            ScheduleRunState runs when runs.LastErrors.Any(InError) => runs with { LastErrors = [.. runs.LastErrors.Select(e => InError(e) ? ByCodes(e) : e)] },
            _ => value,
        };
    }

    /// <summary>A history whose states, and the field that changed between them, are as the caller may see them.</summary>
    internal static RecordHistory Shown(RecordHistory history, Caller caller, IReadAccessPolicy policy)
    {
        return history.Record.Category == Schedules.RunCategory ? history with { Changes = [.. history.Changes.Select(Change)] } : history;

        RecordChange Change(RecordChange change)
        {
            var before = change.Before is null ? null : Shown(change.Before, caller, policy);
            var after = change.After is null ? null : Shown(change.After, caller, policy);
            return ReferenceEquals(before, change.Before) && ReferenceEquals(after, change.After)
                ? change
                : change with
                {
                    Before = before,
                    After = after,

                    // A history gives a list that changed as one value, its canonical JSON.
                    Fields = [.. change.Fields.Select(f => f.Field == ErrorsField ? f with { Before = Errors(before), After = Errors(after) } : f)],
                };
        }
    }

    private static ScheduleRunError ByCodes(ScheduleRunError e) => e with { SuggestedCommand = e.Stored.SuggestedCommand, Message = null, Suggestion = null };

    private static string? Errors(object? state) => state is ScheduleRunState runs ? KernelJson.Canonical(runs.LastErrors) : null;

    /// <summary>One error of a joined text that has a message: <c>{code} ({field}): {message}</c>, the first or after <c>; </c>.</summary>
    [GeneratedRegex(@"(?:^|; )(?<code>[a-z][a-z0-9-]*(?:\.[a-z0-9-]+)+)(?: \([^)]*\))?: ", RegexOptions.CultureInvariant)]
    private static partial Regex ErrorWithMessage();
}
