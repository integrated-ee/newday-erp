using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using NewDay.Kernel;

namespace NewDay.Contracts;

/// <summary>
/// Leaves the server-filled members of a command (<see cref="ServerFilledMembers"/>, spec
/// <c>docs/specs/platform-hooks-invites.md</c> Q4/Q5) out of its generated schema, so of every contract made from it. Only a
/// command's own members may be server-filled; a nested one is a generation problem.
/// </summary>
internal static class ServerFilledSchema
{
    /// <summary>
    /// Removes the server-filled members from a command's root schema; a member without a default is a problem
    /// (a client could never send a valid payload).
    /// </summary>
    internal static JsonObject Strip(JsonObject schema, Type commandType, string contractName, List<string> problems)
    {
        foreach (var member in ServerFilledMembers.Of(commandType))
        {
            if (!member.HasDefault)
            {
                problems.Add($"Command '{contractName}' has the server-filled member '{member.JsonName}' without a default; a server-filled member must be optional.");
            }

            (schema["properties"] as JsonObject)?.Remove(member.JsonName);
            if (schema["required"] is JsonArray required)
            {
                foreach (var item in required.Where(r => r?.GetValue<string>() == member.JsonName).ToArray())
                {
                    required.Remove(item);
                }
            }
        }

        foreach (var nested in NestedServerFilled(commandType))
        {
            problems.Add($"Command '{contractName}' marks the nested member '{nested}' server-filled; only a command's own members may be, so the reader can refuse them.");
        }

        return schema;
    }

    /// <summary>The paths (<c>lines[].secret</c>) of server-filled members below a command's own members.</summary>
    private static IEnumerable<string> NestedServerFilled(Type commandType)
    {
        var seen = new HashSet<Type> { commandType };
        foreach (var property in ContractJson.Options.GetTypeInfo(commandType).Properties)
        {
            foreach (var path in Walk(property.PropertyType, property.Name, seen))
            {
                yield return path;
            }
        }
    }

    private static IEnumerable<string> Walk(Type type, string path, HashSet<Type> seen)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (type.IsPrimitive || type == typeof(string) || !seen.Add(type))
        {
            yield break;
        }

        var info = ContractJson.Options.GetTypeInfo(type);
        switch (info.Kind)
        {
            case JsonTypeInfoKind.Object:
                foreach (var property in info.Properties)
                {
                    var here = path + "." + property.Name;
                    if (ServerFilledMembers.IsServerFilled(property))
                    {
                        yield return here;
                    }

                    foreach (var below in Walk(property.PropertyType, here, seen))
                    {
                        yield return below;
                    }
                }

                break;
            case JsonTypeInfoKind.Enumerable or JsonTypeInfoKind.Dictionary when info.ElementType is { } element:
                foreach (var below in Walk(element, path + "[]", seen))
                {
                    yield return below;
                }

                break;
            default:
                // A member with its own converter (Optional<T>, ...): look into its type arguments.
                foreach (var argument in type.IsGenericType ? type.GetGenericArguments() : [])
                {
                    foreach (var below in Walk(argument, path, seen))
                    {
                        yield return below;
                    }
                }

                break;
        }
    }
}
