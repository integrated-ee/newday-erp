namespace NewDay.Kernel;

/// <summary>
/// Marks a sensitive command that a person may only run shortly after signing in (step-up; design doc Platform:
/// "Sensitive commands need a sign-in within the last 15 minutes: bank accounts, roles, policies, payment files and
/// API keys"). The kernel, which has a clock, refuses such a command run by an <see cref="ActorKind.Person"/> whose
/// <see cref="CommandContext.SignedInAt"/> is unknown or more than <see cref="Window"/> before its clock with
/// <see cref="KernelErrorCodes.RecentSignInRequired"/>, in simulations too, before any hook runs; and it refuses the
/// command as a sync reactor's follow-up with <see cref="KernelErrorCodes.StepUpInFollowUp"/>. Commands run by
/// non-persons are not checked here: such commands refuse them by their own rules. A retry of a committed command
/// (same id) returns its stored result whatever the sign-in time. Spec docs/specs/slice-3/bank.md, open question 8.
/// </summary>
[AttributeUsage(AttributeTargets.Class, Inherited = false, AllowMultiple = false)]
public sealed class RequiresRecentSignInAttribute : Attribute
{
    /// <summary>How recent the sign-in must be: 15 minutes, inclusive.</summary>
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(15);

    /// <summary>How far a sign-in time may be ahead of the kernel's clock (clock skew) and still count as now.</summary>
    public static readonly TimeSpan MaxClockSkew = TimeSpan.FromMinutes(5);

    /// <summary>
    /// True when <paramref name="context"/> is a person who signed in at most <see cref="Window"/> before
    /// <paramref name="now"/> (a sign-in up to <see cref="MaxClockSkew"/> ahead counts as now).
    /// </summary>
    /// <param name="context">The command context.</param>
    /// <param name="now">The kernel's clock.</param>
    public static bool IsRecent(CommandContext context, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(context);
        return context.Actor.Kind == ActorKind.Person
            && context.SignedInAt is { } signedIn
            && signedIn - now <= MaxClockSkew
            && now - (signedIn > now ? now : signedIn) <= Window;
    }

    /// <summary>The step-up refusal (<see cref="KernelErrorCodes.RecentSignInRequired"/>, rule <c>recent-sign-in</c>) of a command.</summary>
    /// <param name="commandName">The command's contract name.</param>
    /// <param name="context">The command context (whether its sign-in time is known).</param>
    public static TypedError Refusal(string commandName, CommandContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var minutes = Window.TotalMinutes.ToString("0", System.Globalization.CultureInfo.InvariantCulture);
        return new TypedError(
            KernelErrorCodes.RecentSignInRequired,
            context.SignedInAt is null
                ? $"{commandName} needs a sign-in within the last {minutes} minutes and the sign-in time is not known; sign in again and retry."
                : $"{commandName} needs a sign-in within the last {minutes} minutes; sign in again and retry.",
            rule: "recent-sign-in");
    }

    /// <summary>True when <paramref name="commandType"/> is marked.</summary>
    /// <param name="commandType">A command type.</param>
    public static bool IsOn(Type commandType)
    {
        ArgumentNullException.ThrowIfNull(commandType);
        return Attribute.IsDefined(commandType, typeof(RequiresRecentSignInAttribute), inherit: false);
    }
}
