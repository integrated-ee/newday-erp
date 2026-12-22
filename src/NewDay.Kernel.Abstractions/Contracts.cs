using System.Text.RegularExpressions;

namespace NewDay.Kernel;

/// <summary>
/// Base of every command. A command is a typed request to change state; it is the only way state
/// changes (design rule 1). Modules declare commands as <c>sealed record</c>s that derive from this
/// type and carry a <see cref="ContractNameAttribute"/>, for example:
/// <code>
/// [ContractName("sales.post-invoice")]
/// public sealed record PostSalesInvoice(Guid CommandId, Guid CustomerId, ...) : Command(CommandId);
/// </code>
/// REST, MCP tools, UI metadata and JSON Schemas are generated from these records (design rule 5),
/// so a command record is the one definition of its contract.
/// </summary>
/// <param name="CommandId">
/// The idempotency key. Executing a command whose id has already committed (alone, inside a plan, or
/// as a reactor follow-up) returns the stored result instead of running it again; reusing an id with
/// a different payload is refused with
/// <see cref="KernelErrorCodes.CommandIdReused"/>. Callers generate it once per intent and reuse it on retries.
/// </param>
public abstract record Command(Guid CommandId);

/// <summary>
/// Base of every event: a fact the kernel has committed. Modules declare events as
/// <c>sealed record</c>s with a <see cref="ContractNameAttribute"/>. Events are immutable and are the
/// source of truth: replaying them rebuilds every projection. Events carry business data only;
/// stream, version, position and commit time travel in <see cref="RecordedEvent"/>.
/// </summary>
public abstract record Event;

/// <summary>
/// The stable, public name of a command or event contract, e.g. <c>sales.post-invoice</c> or
/// <c>sales.invoice-posted</c>: lowercase, dot-separated segments of letters, digits and hyphens,
/// starting with the owning module's name. It names the REST route, the MCP tool, the JSON Schema and
/// the stored event type, so it must never change once shipped. The C# type name may change freely.
/// </summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed partial class ContractNameAttribute : Attribute
{
    /// <summary>Declares the contract name.</summary>
    /// <param name="name">The stable name; see the class summary for its format.</param>
    /// <exception cref="ArgumentException">The name does not have the required format.</exception>
    public ContractNameAttribute(string name)
    {
        if (!IsValid(name))
        {
            throw new ArgumentException(
                $"Contract name '{name}' must be lowercase dot-separated segments of letters, digits and hyphens, e.g. 'sales.post-invoice'.",
                nameof(name));
        }

        Name = name;
    }

    /// <summary>The stable contract name.</summary>
    public string Name { get; }

    /// <summary>True when <paramref name="name"/> is a well-formed contract name (at least two segments).</summary>
    /// <param name="name">The candidate name.</param>
    public static bool IsValid(string? name) => name is not null && Pattern().IsMatch(name);

    /// <summary>The contract name declared on <paramref name="type"/>, or null when it has none.</summary>
    /// <param name="type">A command or event type.</param>
    public static string? Of(Type type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return ((ContractNameAttribute?)GetCustomAttribute(type, typeof(ContractNameAttribute), inherit: false))?.Name;
    }

    [GeneratedRegex("^[a-z][a-z0-9-]*(\\.[a-z][a-z0-9-]*)+$", RegexOptions.CultureInvariant)]
    private static partial Regex Pattern();
}

/// <summary>
/// Marks a command the platform issues itself and no REST or MCP caller may send (e.g. the token service
/// accepting an invitation at sign-in). It is a module command like any other (simulated, audited, replayed),
/// but the UI metadata and the MCP tools leave it out, and the access policy refuses it with
/// <see cref="AccessErrorCodes.InternalCommand"/>.
/// </summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class InternalCommandAttribute : Attribute
{
    /// <summary>
    /// The route operation a person needs to approve the command when a policy makes it wait for an approval, for a
    /// command that a route runs for its caller: the operation of that route. A person approves only what they may do
    /// themselves, and nobody sends an internal command, so without this nobody can approve it (the default).
    /// </summary>
    public string? ApproverOperation { get; init; }

    /// <summary>The <see cref="ApproverOperation"/> declared on <paramref name="commandType"/>, or null when it has none.</summary>
    /// <param name="commandType">A command type.</param>
    public static string? ApproverOperationOf(Type commandType)
    {
        ArgumentNullException.ThrowIfNull(commandType);
        return ((InternalCommandAttribute?)GetCustomAttribute(commandType, typeof(InternalCommandAttribute), inherit: false))?.ApproverOperation;
    }

    /// <summary>Whether <paramref name="commandType"/> carries this attribute.</summary>
    /// <param name="commandType">A command type.</param>
    public static bool IsOn(Type commandType)
    {
        ArgumentNullException.ThrowIfNull(commandType);
        return commandType.IsDefined(typeof(InternalCommandAttribute), inherit: false);
    }
}
