using System.Text.Json.Serialization;

namespace NewDay.Kernel;

/// <summary>
/// An error as it is stored: its code, field, rule, args and the suggested command's name, without the message or the
/// suggestion's reason (spec currencies §8.1 decision 1). Its text is the catalogue's text of the code, filled from the
/// args. Content equality: every member equal, the args compared by content (null and empty alike).
/// </summary>
/// <param name="Code">The stable error code.</param>
/// <param name="Field">The field, or null.</param>
/// <param name="Rule">The rule, or null.</param>
/// <param name="Args">The args by name as invariant text, sorted ordinally; null when none.</param>
/// <param name="SuggestedCommand">The contract name of the suggested command, or null.</param>
[Label("en", "Error")]
[Label("et", "Viga")]
public sealed record StoredError(
    [NotPersonalData("codes, fields, rules, typed args and command names only")] [Label("en", "Code"), Label("et", "Kood")] string Code,
    [NotPersonalData("codes, fields, rules, typed args and command names only")] [Label("en", "Field"), Label("et", "Väli")] string? Field,
    [NotPersonalData("codes, fields, rules, typed args and command names only")] [Label("en", "Rule"), Label("et", "Reegel")] string? Rule,
    [NotPersonalData("codes, fields, rules, typed args and command names only")] [Label("en", "Arguments"), Label("et", "Argumendid")] IReadOnlyDictionary<string, string>? Args,
    [NotPersonalData("codes, fields, rules, typed args and command names only")] [Label("en", "Suggested command"), Label("et", "Soovitatud käsk")] string? SuggestedCommand)
{
    /// <summary>The stored form of a typed error: code, field, rule, args and <c>suggestion.command</c>; no message, no reason.</summary>
    /// <param name="error">The typed error.</param>
    public static StoredError Of(TypedError error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return new StoredError(error.Code, error.Field, error.Rule, StoredErrorArgs.Sorted(error.Args), error.Suggestion?.Command);
    }

    /// <summary>Equal when every member is, the args compared by content.</summary>
    /// <param name="other">The other error.</param>
    public bool Equals(StoredError? other) =>
        other is not null
        && Code == other.Code
        && Field == other.Field
        && Rule == other.Rule
        && SuggestedCommand == other.SuggestedCommand
        && StoredErrorArgs.Equal(Args, other.Args);

    /// <inheritdoc />
    public override int GetHashCode() => StoredErrorArgs.Hash(HashCode.Combine(Code, Field, Rule, SuggestedCommand), Args);
}

/// <summary>
/// An error of a schedule's run record (<see cref="RecordScheduleRun"/>, <see cref="ScheduleRunRecorded"/>,
/// <see cref="ScheduleRunState"/>): the five members of a <see cref="StoredError"/>, plus <see cref="Message"/> and
/// <see cref="Suggestion"/>, which only records stored before #741 have (spec currencies §8.1 decisions 1 and 2). An error
/// stored before #741 (a whole <see cref="TypedError"/> as JSON) reads into this type unchanged.
/// </summary>
/// <param name="Code">The stable error code.</param>
/// <param name="Field">The field, or null.</param>
/// <param name="Rule">The rule, or null.</param>
/// <param name="Args">The args by name as invariant text, or null.</param>
/// <param name="SuggestedCommand">The contract name of the suggested command, or null.</param>
/// <param name="Message">The message of a record stored before #741; null (and left out of the JSON) otherwise.</param>
/// <param name="Suggestion">The suggestion of a record stored before #741; null (and left out of the JSON) otherwise.</param>
public sealed record ScheduleRunError(
    [NotPersonalData("codes, fields, rules, typed args and command names only")] string Code,
    [NotPersonalData("codes, fields, rules, typed args and command names only")] string? Field = null,
    [NotPersonalData("codes, fields, rules, typed args and command names only")] string? Rule = null,
    [NotPersonalData("codes, fields, rules, typed args and command names only")] IReadOnlyDictionary<string, string>? Args = null,
    [NotPersonalData("codes, fields, rules, typed args and command names only")] string? SuggestedCommand = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] [UnattributedPersonalData("the message of an occurrence refused before #741: it may name a party")] [UntrustedText("stored before #741; may name a party or quote a remote answer")] string? Message = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] [UnattributedPersonalData("the message of an occurrence refused before #741: it may name a party")] [UntrustedText("stored before #741; may name a party or quote a remote answer")] SuggestedCommand? Suggestion = null)
{
    /// <summary>The run error of a typed error: its first five members (<see cref="StoredError.Of"/>); no message, no suggestion.</summary>
    /// <param name="error">The typed error.</param>
    public static ScheduleRunError Of(TypedError error)
    {
        var stored = StoredError.Of(error);
        return new ScheduleRunError(stored.Code, stored.Field, stored.Rule, stored.Args, stored.SuggestedCommand);
    }

    /// <summary>The stored error: the code, field, rule, args and <c>SuggestedCommand ?? Suggestion?.Command</c>. Derived; never serialized.</summary>
    [JsonIgnore]
    public StoredError Stored => new(Code, Field, Rule, StoredErrorArgs.Sorted(Args), SuggestedCommand ?? Suggestion?.Command);

    /// <summary>Equal when every member is, the args compared by content.</summary>
    /// <param name="other">The other error.</param>
    public bool Equals(ScheduleRunError? other) =>
        other is not null
        && Code == other.Code
        && Field == other.Field
        && Rule == other.Rule
        && SuggestedCommand == other.SuggestedCommand
        && Message == other.Message
        && Equals(Suggestion, other.Suggestion)
        && StoredErrorArgs.Equal(Args, other.Args);

    /// <inheritdoc />
    public override int GetHashCode() => StoredErrorArgs.Hash(HashCode.Combine(Code, Field, Rule, SuggestedCommand, Message, Suggestion), Args);
}

/// <summary>The args of a stored error: sorted ordinally, null when none, compared by content.</summary>
internal static class StoredErrorArgs
{
    /// <summary>The args sorted ordinally; null when there are none.</summary>
    public static IReadOnlyDictionary<string, string>? Sorted(IReadOnlyDictionary<string, string>? args) =>
        args is { Count: > 0 } ? new SortedDictionary<string, string>(args.ToDictionary(), StringComparer.Ordinal) : null;

    /// <summary>True when both name the same values; null and empty alike.</summary>
    public static bool Equal(IReadOnlyDictionary<string, string>? a, IReadOnlyDictionary<string, string>? b) =>
        Ordered(a).SequenceEqual(Ordered(b));

    /// <summary>Combines <paramref name="hash"/> with the args in ordinal order.</summary>
    public static int Hash(int hash, IReadOnlyDictionary<string, string>? args)
    {
        foreach (var (name, value) in Ordered(args))
        {
            hash = HashCode.Combine(hash, name, value);
        }

        return hash;
    }

    private static IEnumerable<KeyValuePair<string, string>> Ordered(IReadOnlyDictionary<string, string>? args) =>
        args is null ? [] : args.OrderBy(a => a.Key, StringComparer.Ordinal);
}
