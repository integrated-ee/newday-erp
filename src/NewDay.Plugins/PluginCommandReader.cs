using System.Text.Json;
using NewDay.Kernel;

namespace NewDay.Plugins;

/// <summary>
/// Reads a command a plugin sends as one from outside is read (spec <c>docs/specs/wasm-plugin-host.md</c> erratum #854,
/// WPH33–WPH36). A plugin is partner code: it sends no internal command, gives no member only the server fills and claims
/// no id the server derives, and a member the command does not have is not dropped without a word.
/// </summary>
internal static class PluginCommandReader
{
    /// <summary>Reads <paramref name="input"/> as the command <paramref name="name"/>.</summary>
    /// <param name="catalog">The installed commands.</param>
    /// <param name="name">The command's contract name.</param>
    /// <param name="input">The command's JSON.</param>
    /// <returns>The command and null, or null and what is wrong with it.</returns>
    internal static (Command? Command, PluginCommandProblem? Problem) Read(ICatalogTypeLookup? catalog, string name, JsonElement input)
    {
        var (command, problem) = catalog?.PartnerCommandOf(name) is { } partner ? ReadPartner(partner, input)
            : catalog?.CommandType(name) is { } type ? ReadTyped(type, input)
            : (null, new PluginCommandProblem("plugin-output-valid", "is not registered."));
        return command is null ? (null, problem)
            : command.CommandId == Guid.Empty ? (null, new("command-id-required", "requires a valid non-empty UUID 'commandId'."))
            : DerivedIds.IsReserved(command.CommandId) ? (null, new("client-ids-not-version-8", "has a version 8 'commandId'; those are for ids the server derives."))
            : (command, null);
    }

    private static (Command? Command, PluginCommandProblem? Problem) ReadTyped(Type type, JsonElement input)
    {
        if (InternalCommandAttribute.IsOn(type))
        {
            return (null, new("internal-command", "is sent only by the platform itself."));
        }

        if (ServerFilledMembers.NamedIn(type, input) is { } serverFilled)
        {
            return (null, new(ServerFilledAttribute.Rule, $"names '{serverFilled}', which the server fills; leave it out.", serverFilled));
        }

        try
        {
            return input.Deserialize(type, PluginJson.CommandOptions) is Command command ? (command, null) : (null, NotItsSchema("the input is empty."));
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or ArgumentException or FormatException or NotSupportedException)
        {
            return (null, NotItsSchema(e.Message));
        }
    }

    /// <summary>A partner command's fields are its manifest's; their kinds are its own handler's to check, as before.</summary>
    private static (Command? Command, PluginCommandProblem? Problem) ReadPartner(PartnerCommandDefinition definition, JsonElement input)
    {
        if (input.ValueKind != JsonValueKind.Object)
        {
            return (null, NotItsSchema("the input must be a JSON object."));
        }

        var id = Guid.Empty;
        foreach (var member in input.EnumerateObject())
        {
            if (member.NameEquals("commandId"))
            {
                _ = member.Value.ValueKind == JsonValueKind.String && Guid.TryParse(member.Value.GetString(), out id);
            }
            else if (!definition.Fields.Any(f => member.NameEquals(f.Name)))
            {
                return (null, NotItsSchema($"it has no member '{member.Name}'.", member.Name));
            }
        }

        return (new PartnerCommand(id, definition.Name, input.Clone()), null);
    }

    private static PluginCommandProblem NotItsSchema(string reason, string? member = null) => new("schema", "does not match its schema: " + reason, member);
}

/// <summary>Why a plugin's command is not read.</summary>
/// <param name="Rule">The rule it breaks, as for a command from outside.</param>
/// <param name="Detail">What is wrong, in English, to follow the command's name.</param>
/// <param name="Member">The member it is about, by its JSON name; null when it is about the command.</param>
internal sealed record PluginCommandProblem(string Rule, string Detail, string? Member = null);
