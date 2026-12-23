namespace NewDay.Kernel;

/// <summary>
/// Text whose content comes from outside the company (a bank file, an e-mail, an e-invoice, a mailed PDF) and is shown
/// only to readers that see untrusted text (spec docs/specs/agent-redaction.md decision 1).
/// </summary>
/// <param name="source">Where the text comes from, e.g. "a bank file: the counterparty as the bank names it".</param>
[AttributeUsage(AttributeTargets.Parameter | AttributeTargets.Property, AllowMultiple = false, Inherited = false)]
public sealed class UntrustedTextAttribute(string source) : Attribute
{
    /// <summary>Where the text comes from.</summary>
    public string Source { get; } = source;
}

/// <summary>
/// A member (or every text member of a type) that looks like free text or a name but is shown to every permitted reader,
/// agents included: master data a principal entered, text the system builds, a typed and validated code (spec
/// docs/specs/agent-redaction.md decision 3).
/// </summary>
/// <param name="reason">Why agents may see it.</param>
[AttributeUsage(AttributeTargets.Parameter | AttributeTargets.Property | AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class AgentVisibleAttribute(string reason) : Attribute
{
    /// <summary>Why agents may see it.</summary>
    public string Reason { get; } = reason;
}

/// <summary>
/// Marks a JSON member, or a text member that holds such JSON as text, with the fields of a command as they were typed, whose contract
/// name is in a text member of the same type (<see cref="ScheduledStep.Arguments"/>). A reader that does not see untrusted text gets
/// them without the untrusted members of that command, and gets none of them when no installed module registers the command or when
/// they do not read as it (spec
/// docs/specs/agent-redaction.md decision 6). It says nothing about personal data, unlike <see cref="PersonalDataCommandAttribute"/>:
/// the member is stored as it is.
/// </summary>
/// <param name="commandMember">The name of the text member of the same type that holds the command's contract name.</param>
[AttributeUsage(AttributeTargets.Parameter | AttributeTargets.Property, AllowMultiple = false, Inherited = false)]
public sealed class StoredArgumentsAttribute(string commandMember) : Attribute
{
    /// <summary>The name of the member that holds the command's contract name.</summary>
    public string CommandMember { get; } = commandMember;
}

/// <summary>Errors raised while reading an outside file (spec docs/specs/agent-redaction.md decision 8).</summary>
public static class UntrustedErrors
{
    /// <summary>
    /// The error with a marker the JSON never shows: its message quotes text from an outside file, so the Contracts error
    /// writers replace it with the code's catalog message for a reader that does not see untrusted text.
    /// </summary>
    /// <param name="error">The error.</param>
    public static TypedError QuotesOutsideText(this TypedError error)
    {
        ArgumentNullException.ThrowIfNull(error);
        return error with { QuotesOutside = true };
    }
}

/// <summary>Reasons <see cref="AgentVisibleAttribute"/> gives often (spec docs/specs/agent-redaction.md decision 8).</summary>
public static class TrustReasons
{
    /// <summary>Text of the company itself: master data, a reason or note a principal typed, or text the system builds.</summary>
    public const string CompanyText = "company text: entered by a principal of the company or built by the system, never read from an outside file";
}
