namespace NewDay.Kernel;

/// <summary>
/// Marks a command member only the server fills, never a client (e.g. the hash of an invite link key the
/// server generated; spec <c>docs/specs/platform-hooks-invites.md</c>, Q4/Q5). It is left out of every generated
/// contract (JSON Schema, OpenAPI, MCP tool input, UI metadata), and the command reader refuses a payload that
/// names it with <c>contract.invalid-payload</c>, the member's field and the rule <see cref="Rule"/>. The member
/// must have a default value.
/// </summary>
[AttributeUsage(AttributeTargets.Parameter | AttributeTargets.Property, AllowMultiple = false, Inherited = false)]
public sealed class ServerFilledAttribute : Attribute
{
    /// <summary>The rule of the reader's refusal when a payload names a server-filled member.</summary>
    public const string Rule = "server-filled";
}
