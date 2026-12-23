using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace NewDay.Kernel;

/// <summary>
/// The <see cref="ServerFilledAttribute"/> members of a command (spec <c>docs/specs/platform-hooks-invites.md</c> Q4/Q5).
/// Whoever reads a command that comes from outside refuses one that names such a member: the reader of the API and the
/// plugin host (spec <c>docs/specs/wasm-plugin-host.md</c>, WPH34).
/// </summary>
public static class ServerFilledMembers
{
    private static readonly ConcurrentDictionary<Type, IReadOnlyList<ServerFilledMember>> Cache = new();

    /// <summary>The server-filled members of <paramref name="commandType"/>.</summary>
    /// <param name="commandType">The command type.</param>
    public static IReadOnlyList<ServerFilledMember> Of(Type commandType) =>
        Cache.GetOrAdd(commandType, static type => [.. KernelJson.Options.GetTypeInfo(type).Properties
            .Where(IsServerFilled)
            .Select(p => new ServerFilledMember(p.Name, p.AssociatedParameter is { } parameter ? parameter.HasDefaultValue : !p.IsRequired))]);

    /// <summary>The first server-filled member <paramref name="input"/> names, even as null or in another casing; or null.</summary>
    /// <param name="commandType">The command type.</param>
    /// <param name="input">The command's JSON.</param>
    /// <param name="allowed">Members that may be named; none when left out.</param>
    public static string? NamedIn(Type commandType, JsonElement input, IReadOnlySet<string>? allowed = null) =>
        input.ValueKind == JsonValueKind.Object
            ? Of(commandType)
                .Where(m => allowed?.Contains(m.JsonName) != true)
                .FirstOrDefault(m => input.EnumerateObject().Any(p => string.Equals(p.Name, m.JsonName, StringComparison.OrdinalIgnoreCase)))?.JsonName
            : null;

    /// <summary>Whether the server fills <paramref name="property"/>.</summary>
    /// <param name="property">A member of a command, or of a type inside it.</param>
    public static bool IsServerFilled(JsonPropertyInfo property)
    {
        ArgumentNullException.ThrowIfNull(property);
        return property.AttributeProvider?.IsDefined(typeof(ServerFilledAttribute), inherit: false) == true
            || property.AssociatedParameter?.AttributeProvider?.IsDefined(typeof(ServerFilledAttribute), inherit: false) == true;
    }
}

/// <summary>A server-filled member.</summary>
/// <param name="JsonName">Its name in the command's JSON.</param>
/// <param name="HasDefault">True when the JSON may leave it out.</param>
public sealed record ServerFilledMember(string JsonName, bool HasDefault);
