using System.Reflection;

namespace NewDay.Kernel;

/// <summary>
/// Marks a command that only a person who is signed in now may run (#813): <see cref="CommandContext.Actor"/> is a
/// <see cref="ActorKind.Person"/>, <see cref="CommandContext.SignedInAt"/> is known (however long ago: unlike step-up,
/// <see cref="RequiresRecentSignInAttribute"/>, there is no window), and the step is not a sync reactor's follow-up. The
/// kernel refuses any other step with <see cref="Code"/>, <see cref="Rule"/> and <see cref="Field"/> (no arguments, no
/// suggestion), in simulate and execute, after the step-up check and before the reason checks and the step's hooks; a
/// follow-up at any depth is refused with <see cref="KernelErrorCodes.PersonOnlyInFollowUp"/>. A command an approval
/// runs passes only when a person signed in asked for it (<see cref="ApprovalRequested.RequestedBySignedInPerson"/>) and
/// a person signed in approves it. Schedules never run such a command: saving, updating or resuming a schedule with one
/// is refused, and a schedule saved before the declaration is refused when it runs. A retry of a committed command (same
/// id) returns its stored result whatever the context.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false, AllowMultiple = false)]
public sealed class RequiresSignedInPersonAttribute : Attribute
{
    /// <summary>The rule of the kernel's default refusal, and of a schedule step that names a declared command.</summary>
    public const string DefaultRule = "signed-in-person";

    /// <summary>The rule of the refusal of a declared command as a sync reactor's follow-up.</summary>
    public const string FollowUpRule = "person-only-not-follow-up";

    /// <summary>Declares the command with the kernel's default refusal (<see cref="KernelErrorCodes.SignedInPersonRequired"/>, rule <see cref="DefaultRule"/>).</summary>
    public RequiresSignedInPersonAttribute()
        : this(KernelErrorCodes.SignedInPersonRequired, DefaultRule)
    {
    }

    /// <summary>Declares the command with its own refusal: the command keeps its existing error code and rule.</summary>
    /// <param name="code">The error code of the refusal, e.g. <c>vat.person-required</c>.</param>
    /// <param name="rule">The rule of the refusal, e.g. <c>file-by-person</c>.</param>
    public RequiresSignedInPersonAttribute(string code, string rule)
    {
        Code = code;
        Rule = rule;
    }

    /// <summary>The error code a step that is not run by a person signed in now is refused with.</summary>
    public string Code { get; }

    /// <summary>The rule of that refusal.</summary>
    public string Rule { get; }

    /// <summary>
    /// The field the refusal names (e.g. <c>start</c> of the year-end commands), or null when it names none. The refusal
    /// carries no arguments, so the code's texts must not name any.
    /// </summary>
    public string? Field { get; set; }

    /// <summary>True when <paramref name="commandType"/> is declared.</summary>
    /// <param name="commandType">A command type.</param>
    public static bool IsOn(Type commandType)
    {
        ArgumentNullException.ThrowIfNull(commandType);
        return Attribute.IsDefined(commandType, typeof(RequiresSignedInPersonAttribute), inherit: false);
    }

    /// <summary>The declaration on <paramref name="commandType"/>, or null when it has none.</summary>
    /// <param name="commandType">A command type.</param>
    public static RequiresSignedInPersonAttribute? Of(Type commandType)
    {
        ArgumentNullException.ThrowIfNull(commandType);
        return commandType.GetCustomAttribute<RequiresSignedInPersonAttribute>(inherit: false);
    }

    /// <summary>
    /// True when <paramref name="context"/> is a person signed in now: a <see cref="ActorKind.Person"/> whose
    /// <see cref="CommandContext.SignedInAt"/> is known. Whether the step is a follow-up is the kernel's to check.
    /// </summary>
    /// <param name="context">The command context.</param>
    public static bool IsSignedInPerson(CommandContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.Actor.Kind == ActorKind.Person && context.SignedInAt is not null;
    }

    /// <summary>The refusal of a step of the declared command that is not run by a person signed in now: <see cref="Code"/>, <see cref="Field"/>, <see cref="Rule"/>.</summary>
    /// <param name="commandName">The command's contract name.</param>
    public TypedError Refusal(string commandName) =>
        new(Code, $"Only a person who is signed in can run {commandName}.", Field, Rule);

    /// <summary>The refusal of a declared command as a sync reactor's follow-up (<see cref="KernelErrorCodes.PersonOnlyInFollowUp"/>, rule <see cref="FollowUpRule"/>).</summary>
    /// <param name="commandName">The command's contract name.</param>
    public static TypedError FollowUpRefusal(string commandName) =>
        new(
            KernelErrorCodes.PersonOnlyInFollowUp,
            $"Only a person who is signed in can run {commandName}, and only when they ask for it, never as a follow-up of another command. Nothing of the plan was saved.",
            rule: FollowUpRule);
}
