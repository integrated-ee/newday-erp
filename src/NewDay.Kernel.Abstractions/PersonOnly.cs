namespace NewDay.Kernel;

// stub for tests (#813): the declaration's public shape only; the kernel does not enforce it yet.

/// <summary>
/// Marks a command that only a person who is signed in now may run (#813): <see cref="CommandContext.Actor"/> is a
/// <see cref="ActorKind.Person"/>, <see cref="CommandContext.SignedInAt"/> is known, and the step is not a sync reactor's
/// follow-up. The kernel refuses any other step with <see cref="Code"/> and <see cref="Rule"/>, in simulate and execute,
/// after the step-up check and before the reason checks and the step's hooks; a follow-up at any depth is refused with
/// <see cref="KernelErrorCodes.PersonOnlyInFollowUp"/>. Schedules never run such a command.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false, AllowMultiple = false)]
public sealed class RequiresSignedInPersonAttribute : Attribute
{
    /// <summary>The rule of the kernel's default refusal.</summary>
    public const string DefaultRule = "signed-in-person";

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
}
