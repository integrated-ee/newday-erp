using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using NewDay.Kernel;

namespace NewDay.Plugins;

/// <summary>
/// Reads a command a plugin sends, and what its defaulter makes of one, as strictly as a command from outside is read (spec
/// <c>docs/specs/wasm-plugin-host.md</c> erratum #854, WPH33–WPH41). A plugin is partner code: it sends only what the server
/// offers and nothing of the reserved families, gives no member only the server fills, claims no id the server derives, and a
/// member or a value the command does not take is neither dropped nor rounded without a word.
/// </summary>
internal static class PluginCommandReader
{
    /// <summary>The rule of a change to a member the defaulter does not claim.</summary>
    internal const string UnclaimedRule = "defaulter-field-claimed";

    // What follows a command's own member in a path: lines[0].unitPrice, address.city.
    private static readonly char[] Inside = ['.', '['];

    /// <summary>Reads <paramref name="input"/> as the command <paramref name="name"/>.</summary>
    /// <param name="catalog">The installed commands.</param>
    /// <param name="name">The command's contract name.</param>
    /// <param name="input">The command's JSON.</param>
    /// <returns>The command and null, or null and what is wrong with it.</returns>
    internal static (Command? Command, PluginCommandProblem? Problem) Read(ICatalogTypeLookup? catalog, string name, JsonElement input)
    {
        if (ReservedCommands.Contains(name))
        {
            return (null, new(ReservedCommands.Rule, "is one no extension sends."));
        }

        var (command, problem) = catalog?.PartnerCommandOf(name) is { } partner ? ReadPartner(partner, input)
            : catalog?.CommandType(name) is not { } type ? (null, new PluginCommandProblem("plugin-output-valid", "is not registered."))
            : InternalCommandAttribute.IsOn(type) ? (null, new("internal-command", "is sent only by the platform itself."))
            : !catalog.IsOffered(name) ? (null, new("command-offered", "is not one this server offers."))
            : ReadTyped(type, input);
        return command is null ? (null, problem)
            : command.CommandId == Guid.Empty ? (null, new("command-id-required", "requires a valid non-empty UUID 'commandId'."))
            : DerivedIds.IsReserved(command.CommandId) ? (null, new("client-ids-not-version-8", "has a version 8 'commandId'; those are for ids the server derives."))
            : (command, null);
    }

    /// <summary>
    /// Reads what a plugin's defaulter made of <paramref name="command"/>: changed only in the members it claims, in none the
    /// server fills, and with values the command takes. What it left as it was is not its to answer for.
    /// </summary>
    /// <param name="catalog">The installed commands.</param>
    /// <param name="command">The command the defaulter was given.</param>
    /// <param name="output">The whole command as the defaulter left it, with the id it had.</param>
    /// <param name="claimed">The members the defaulter claims (<see cref="ExtensionHookDeclaration.Fields"/>).</param>
    /// <returns>The command and null, or null and what is wrong with it.</returns>
    internal static (Command? Command, PluginCommandProblem? Problem) ReadDefaulted(ICatalogTypeLookup? catalog, Command command, JsonElement output, IReadOnlyList<string>? claimed)
    {
        Command? updated;
        PluginCommandProblem? problem;
        if (command is PartnerCommand partner)
        {
            if (catalog?.PartnerCommandOf(partner.ContractName) is not { } definition)
            {
                return (null, new("plugin-output-valid", "is not registered."));
            }

            var payload = NumbersFromText(definition, output);
            updated = partner with { Payload = payload };
            problem = NotDeclared(definition, payload) ?? definition.Fields
                .Where(f => Differs(partner.Payload, payload, f.Name))
                .Select(f => Claimed(f.Name) ? WrongValue(f, payload) : NotClaimed(f.Name))
                .FirstOrDefault(p => p is not null);
        }
        else
        {
            var type = command.GetType();
            (updated, problem) = Deserialize(type, output);
            if (updated is not null)
            {
                // Compared by value: the output names every member, also those the platform or the caller filled before. A member the
                // command computes from others changes with them.
                var (before, after) = (Canonical(command), Canonical(updated));
                problem = PluginJson.CommandOptions.GetTypeInfo(type).Properties
                    .Where(p => (p.Set is not null || p.AssociatedParameter is not null) && Differs(before, after, p.Name))
                    .Select(p => ServerFilledMembers.IsServerFilled(p) ? new(ServerFilledAttribute.Rule, $"changes '{p.Name}', which the server fills.", p.Name)
                        : Claimed(p.Name) ? TooPrecise(type, output).FirstOrDefault(n => n.Member!.Split(Inside)[0] == p.Name)
                        : NotClaimed(p.Name))
                    .FirstOrDefault(p => p is not null);
            }
        }

        return problem is null ? (updated, null) : (null, problem);

        bool Claimed(string member) => claimed?.Any(c => string.Equals(c?.Trim(), member, StringComparison.OrdinalIgnoreCase)) == true;

        static PluginCommandProblem NotClaimed(string member) => new(UnclaimedRule, $"changes '{member}', which its manifest does not claim.", member);
    }

    /// <summary>The numbers in <paramref name="input"/> with more decimals than their member takes (<see cref="ScaleAttribute"/>), written as a number or as text.</summary>
    /// <param name="type">The command's type.</param>
    /// <param name="input">The command's JSON.</param>
    internal static IEnumerable<PluginCommandProblem> TooPrecise(Type type, JsonElement input)
    {
        foreach (var found in TypedJson.Walk(type, input))
        {
            if (ScaleOf(found.Member) is { } scale
                && found.Value.ValueKind is JsonValueKind.Number or JsonValueKind.String
                && CommandInputChecks.DecimalPlaces(found.Value.ToString()) > scale)
            {
                yield return new(CommandInputChecks.ScaleRule, "has a value it does not take: " + CommandInputChecks.TooManyDecimals(found.Path, scale), found.Path);
            }
        }
    }

    private static int? ScaleOf(JsonPropertyInfo? member) =>
        new[] { member?.AttributeProvider, member?.AssociatedParameter?.AttributeProvider }
            .SelectMany(a => a?.GetCustomAttributes(typeof(ScaleAttribute), inherit: false) ?? [])
            .OfType<ScaleAttribute>().FirstOrDefault()?.Decimals;

    private static (Command? Command, PluginCommandProblem? Problem) ReadTyped(Type type, JsonElement input)
    {
        if (ServerFilledMembers.NamedIn(type, input) is { } serverFilled)
        {
            return (null, new(ServerFilledAttribute.Rule, $"names '{serverFilled}', which the server fills; leave it out.", serverFilled));
        }

        var (command, problem) = Deserialize(type, input);
        problem ??= TooPrecise(type, input).FirstOrDefault();
        return problem is null ? (command, null) : (null, problem);
    }

    private static (Command? Command, PluginCommandProblem? Problem) Deserialize(Type type, JsonElement input)
    {
        try
        {
            return input.Deserialize(type, PluginJson.CommandOptions) is Command command ? (command, null) : (null, NotItsSchema("the input is empty."));
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or ArgumentException or FormatException or NotSupportedException)
        {
            return (null, NotItsSchema(e.Message));
        }
    }

    /// <summary>A partner command, whose fields are its manifest's.</summary>
    private static (Command? Command, PluginCommandProblem? Problem) ReadPartner(PartnerCommandDefinition definition, JsonElement input)
    {
        if (input.ValueKind != JsonValueKind.Object)
        {
            return (null, NotItsSchema("the input must be a JSON object."));
        }

        if (NotDeclared(definition, input) is { } undeclared)
        {
            return (null, undeclared);
        }

        var payload = NumbersFromText(definition, input);
        var id = payload.TryGetProperty("commandId", out var given) && given.ValueKind == JsonValueKind.String && Guid.TryParse(given.GetString(), out var parsed) ? parsed : Guid.Empty;
        return definition.Fields.Select(f => WrongValue(f, payload)).FirstOrDefault(p => p is not null) is { } wrong
            ? (null, wrong)
            : (new PartnerCommand(id, definition.Name, payload), null);
    }

    /// <summary>The first member that is not one of the command's, or is written twice.</summary>
    private static PluginCommandProblem? NotDeclared(PartnerCommandDefinition definition, JsonElement input)
    {
        var expected = definition.Fields.Select(f => f.Name).Append("commandId").ToHashSet(StringComparer.Ordinal);
        return input.EnumerateObject().Select(m => m.Name).FirstOrDefault(name => !expected.Remove(name)) is { } member
            ? NotItsSchema(member == "commandId" || definition.Fields.Any(f => f.Name == member) ? $"it has '{member}' twice." : $"it has no member '{member}'.", member)
            : null;
    }

    /// <summary>What is wrong with one field of a partner command, as the reader of the API says it.</summary>
    private static PluginCommandProblem? WrongValue(PartnerFieldDefinition field, JsonElement input)
    {
        var given = input.TryGetProperty(field.Name, out var value);
        if (given && value.ValueKind != JsonValueKind.Null)
        {
            return CommandInputChecks.PartnerValue(value, field.Name, field.Kind, field.Scale, field.Options) is { } wrong
                ? new(wrong.Rule, "has a value it does not take: " + wrong.Message, field.Name)
                : null;
        }

        return field.Nullable || (!given && !field.Required) ? null : new("required", $"needs a value for '{field.Name}'.", field.Name);
    }

    /// <summary>
    /// A partner command's input with its numbers as numbers: a plugin gets them as text and may send them so
    /// (<see cref="PluginJson"/>). Text that is no JSON number stays, and is refused as such.
    /// </summary>
    private static JsonElement NumbersFromText(PartnerCommandDefinition definition, JsonElement input)
    {
        var numbers = definition.Fields
            .Where(f => f.Kind is "integer" or "number" && input.TryGetProperty(f.Name, out var value) && value.ValueKind == JsonValueKind.String)
            .Select(f => (f.Name, Number: NumberIn(input.GetProperty(f.Name).GetString()!)))
            .Where(n => n.Number is not null)
            .ToArray();
        if (numbers.Length == 0)
        {
            return input.Clone();
        }

        var payload = JsonObject.Create(input)!;
        foreach (var (name, number) in numbers)
        {
            payload[name] = JsonValue.Create(number!.Value);
        }

        return JsonSerializer.SerializeToElement(payload);
    }

    private static JsonElement? NumberIn(string text)
    {
        try
        {
            return JsonElement.Parse(text) is { ValueKind: JsonValueKind.Number } number && number.GetRawText() == text ? number : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>The command as JSON for comparing values: 1.50 and 1.5 are one.</summary>
    private static JsonElement Canonical(Command command) => JsonSerializer.SerializeToElement(command, command.GetType(), KernelJson.CanonicalOptions);

    /// <summary>Whether a member differs; one left out is not one given as null.</summary>
    private static bool Differs(JsonElement before, JsonElement after, string member) =>
        before.TryGetProperty(member, out var old) != after.TryGetProperty(member, out var now)
        || (old.ValueKind != JsonValueKind.Undefined && KernelJson.Canonical(old) != KernelJson.Canonical(now));

    private static PluginCommandProblem NotItsSchema(string reason, string? member = null) => new("schema", "does not match its schema: " + reason, member);
}

/// <summary>Why a plugin's command is not read.</summary>
/// <param name="Rule">The rule it breaks, as for a command from outside.</param>
/// <param name="Detail">What is wrong, in English, to follow the command's name.</param>
/// <param name="Member">The member it is about, by its JSON name; null when it is about the command.</param>
internal sealed record PluginCommandProblem(string Rule, string Detail, string? Member = null);
