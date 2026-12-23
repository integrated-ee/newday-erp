using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using NewDay.Kernel;

namespace NewDay.Contracts;

/// <summary>
/// Reads a command from caller input with <see cref="ContractJson.Options"/>, the options its schema was
/// exported from. Every malformed input becomes one typed error <see cref="ContractErrorCodes.InvalidPayload"/>
/// naming the field, never an exception.
/// </summary>
public static partial class CommandReader
{
    /// <summary>Reads <paramref name="input"/> as a command of <paramref name="contract"/>'s type.</summary>
    /// <param name="contract">The command contract.</param>
    /// <param name="input">The JSON input; must be an object.</param>
    /// <param name="fieldPrefix">Prefixed to the field of an error, e.g. <c>steps[0].input</c>.</param>
    public static CommandReadResult Read(CommandContract contract, JsonElement input, string? fieldPrefix = null)
    {
        ArgumentNullException.ThrowIfNull(contract);
        if (input.ValueKind != JsonValueKind.Object)
        {
            return Refused(contract, $"The input of {contract.Name} must be a JSON object.", null, fieldPrefix);
        }

        if (contract.CommandType == typeof(PartnerCommand))
        {
            return ReadPartnerCommand(contract, input, fieldPrefix);
        }

        // A member only the server fills (an invite link key hash, ...) is refused when named at all, even as null.
        if (ServerFilledMembers.NamedIn(contract.CommandType, input) is { } serverFilled)
        {
            return new CommandReadResult(null, [new TypedError(
                ContractErrorCodes.InvalidPayload,
                $"{serverFilled} is filled by the server; leave it out of the input of {contract.Name}.",
                Prefixed(fieldPrefix, serverFilled),
                ServerFilledAttribute.Rule)]);
        }

        Command? command;
        try
        {
            command = input.Deserialize(contract.CommandType, ContractJson.Options) as Command;
        }
        catch (JsonException e)
        {
            // "Required" only for a member the contract declares; an unknown member (even one sent as null)
            // keeps the serializer's "could not be mapped" refusal, which names the real mistake.
            var field = FieldOf(e);
            return field is not null && !UnmappedMember().IsMatch(e.Message) && IsDeclared(contract, field) && IsMissing(input, field)
                ? Required(field, fieldPrefix)
                : Refused(contract, e.Message, field, fieldPrefix);
        }
        catch (Exception e) when (e is ArgumentException or FormatException or NotSupportedException or InvalidOperationException)
        {
            // A value type or record constructor refused a value (e.g. a malformed currency code).
            return Refused(contract, e.Message, null, fieldPrefix);
        }

        if (command is null)
        {
            return Refused(contract, $"The input of {contract.Name} is empty.", null, fieldPrefix);
        }

        if (command.CommandId == Guid.Empty)
        {
            return new CommandReadResult(null, [new TypedError(
                ContractErrorCodes.InvalidPayload,
                "commandId must be a new UUID for each intent (reuse it only to retry the same command).",
                Prefixed(fieldPrefix, "commandId"),
                "command-id-required")]);
        }

        // The schema says multipleOf 10^-scale for [Scale] decimals; refuse more decimals here too, on the
        // JSON token, so rounding is always a decision of the posting rule, never of the reader.
        var tooPrecise = contract.Fields
            // A custom field's decimals are the kernel's check, with its own typed error (schema.value-too-many-decimals).
            .Where(f => f.Scale is not null && f.Custom is null)
            .SelectMany(f => Numbers(input, f.Path.Split('.'), 0, "").Select(n => (Field: f, n.Path, n.Raw)))
            .FirstOrDefault(n => CommandInputChecks.DecimalPlaces(n.Raw) > n.Field.Scale!.Value);
        if (tooPrecise.Field is not null)
        {
            return new CommandReadResult(null, [new TypedError(
                ContractErrorCodes.InvalidPayload,
                CommandInputChecks.TooManyDecimals(tooPrecise.Path, tooPrecise.Field.Scale!.Value),
                Prefixed(fieldPrefix, tooPrecise.Path),
                CommandInputChecks.ScaleRule)]);
        }

        return new CommandReadResult(command, []);
    }

    /// <summary>Validates JSON input for a partner-manifest command against <paramref name="contract"/>'s generated fields (#552).</summary>
    private static CommandReadResult ReadPartnerCommand(CommandContract contract, JsonElement input, string? fieldPrefix)
    {
        if (!input.TryGetProperty("commandId", out var idProp)
            || idProp.ValueKind != JsonValueKind.String
            || !Guid.TryParse(idProp.GetString(), out var commandId)
            || commandId == Guid.Empty)
        {
            return new CommandReadResult(null, [new TypedError(
                ContractErrorCodes.InvalidPayload,
                "commandId must be a new UUID for each intent (reuse it only to retry the same command).",
                Prefixed(fieldPrefix, "commandId"),
                "command-id-required")]);
        }

        var byName = contract.Fields.ToDictionary(f => f.Path, StringComparer.Ordinal);
        foreach (var prop in input.EnumerateObject())
        {
            if (string.Equals(prop.Name, "commandId", StringComparison.Ordinal))
            {
                continue;
            }

            if (!byName.ContainsKey(prop.Name))
            {
                return Refused(contract, $"Unknown property '{prop.Name}' on {contract.Name}.", prop.Name, fieldPrefix);
            }
        }

        foreach (var field in contract.Fields)
        {
            if (!input.TryGetProperty(field.Path, out var value))
            {
                if (field.Required && !field.Nullable)
                {
                    return Required(field.Path, fieldPrefix);
                }

                continue;
            }

            if (value.ValueKind == JsonValueKind.Null)
            {
                if (!field.Nullable)
                {
                    return Required(field.Path, fieldPrefix);
                }

                continue;
            }

            if (CommandInputChecks.PartnerValue(value, field.Path, field.Kind, field.Scale, field.Options) is { } failure)
            {
                return new CommandReadResult(null, [new TypedError(
                    ContractErrorCodes.InvalidPayload,
                    failure.Message,
                    Prefixed(fieldPrefix, field.Path),
                    failure.Rule)]);
            }
        }

        return new CommandReadResult(new PartnerCommand(commandId, contract.Name, input.Clone()), []);
    }

    /// <summary>The decimal values at <paramref name="path"/> (segments; <c>name[]</c> walks array items), with their concrete paths.</summary>
    private static IEnumerable<(string Path, string Raw)> Numbers(JsonElement element, string[] path, int index, string at)
    {
        if (element.ValueKind != JsonValueKind.Object)
        {
            yield break;
        }

        var segment = path[index];
        var isArray = segment.EndsWith("[]", StringComparison.Ordinal);
        var name = isArray ? segment[..^2] : segment;
        if (!element.TryGetProperty(name, out var value))
        {
            yield break;
        }

        var here = at.Length == 0 ? name : at + "." + name;
        if (isArray)
        {
            if (value.ValueKind != JsonValueKind.Array)
            {
                yield break;
            }

            var i = 0;
            foreach (var item in value.EnumerateArray())
            {
                foreach (var found in Numbers(item, path, index + 1, string.Create(CultureInfo.InvariantCulture, $"{here}[{i}]")))
                {
                    yield return found;
                }

                i++;
            }
        }
        else if (index + 1 < path.Length)
        {
            foreach (var found in Numbers(value, path, index + 1, here))
            {
                yield return found;
            }
        }
        else if (value.ValueKind == JsonValueKind.Number)
        {
            yield return (here, value.GetRawText());
        }
    }

    /// <summary>
    /// Reads the JSON body of a declared endpoint (<see cref="EndpointContract.Request"/>) as its record, with the
    /// contract options, and answers as a command's input is answered (spec <c>docs/specs/platform-hooks-invites.md</c>
    /// Q35): an unknown member is <see cref="ContractErrorCodes.InvalidPayload"/> with rule <c>schema</c> and the member
    /// as field, a left-out or null member rule <c>required</c>.
    /// </summary>
    /// <typeparam name="T">The request record.</typeparam>
    /// <param name="input">The parsed body.</param>
    /// <returns>The record and null, or null and the refusal.</returns>
    public static (T? Value, TypedError? Error) ReadBody<T>(JsonElement input)
        where T : class
    {
        var name = typeof(T).Name;
        if (input.ValueKind != JsonValueKind.Object)
        {
            return (null, BodyRefused(name, "the body must be a JSON object.", null));
        }

        try
        {
            return input.Deserialize<T>(ContractJson.Options) is { } value
                ? (value, null)
                : (null, BodyRefused(name, "the body is empty.", null));
        }
        catch (JsonException e)
        {
            var field = FieldOf(e);
            return field is not null && !UnmappedMember().IsMatch(e.Message) && IsMissing(input, field)
                ? (null, Required(field, null).Errors[0])
                : (null, BodyRefused(name, e.Message, field));
        }
        catch (Exception e) when (e is ArgumentException or FormatException or NotSupportedException or InvalidOperationException)
        {
            return (null, BodyRefused(name, e.Message, null));
        }
    }

    /// <summary>
    /// Why <paramref name="commandId"/> cannot be a client's command id, or null: the empty UUID
    /// (<c>command-id-required</c>) and a version 8 UUID (<see cref="KernelErrorCodes.ReservedId"/>), as the command
    /// surface refuses them.
    /// </summary>
    /// <param name="commandId">The command id the client sent.</param>
    /// <param name="field">The field it was sent in.</param>
    public static TypedError? CommandIdError(Guid commandId, string field = "commandId") =>
        commandId == Guid.Empty
            ? new TypedError(
                ContractErrorCodes.InvalidPayload,
                "commandId must be a new UUID for each intent (reuse it only to retry the same command).",
                field,
                "command-id-required")
            : CommandGateway.IsReserved(commandId)
                ? CommandGateway.Reserved(field)
                : null;

    private static TypedError BodyRefused(string record, string reason, string? field) =>
        new(ContractErrorCodes.InvalidPayload, $"The body does not match {record}: {reason}", field, "schema");

    private static CommandReadResult Refused(CommandContract contract, string reason, string? field, string? prefix) =>
        new(null, [new TypedError(
            ContractErrorCodes.InvalidPayload,
            $"The input does not match the {contract.Name} schema: {reason}",
            Prefixed(prefix, field),
            "schema")]);

    /// <summary>
    /// A value the command needs is null or left out (ADR 0009 item 7): said in words a person and an agent
    /// can act on, without the serializer's type names and positions.
    /// </summary>
    private static CommandReadResult Required(string field, string? prefix)
    {
        var path = Prefixed(prefix, field)!;
        return new(null, [new TypedError(ContractErrorCodes.InvalidPayload, path + " is required.", path, "required")]);
    }

    /// <summary>True when <paramref name="path"/> (<c>lines[0].quantity</c>) is a field of the contract (<c>lines[].quantity</c>).</summary>
    private static bool IsDeclared(CommandContract contract, string path)
    {
        var shape = ArrayIndex().Replace(path, "[]");
        return contract.Fields.Any(f => string.Equals(f.Path, shape, StringComparison.Ordinal));
    }

    /// <summary>True when the member at <paramref name="path"/> (<c>a.b[1].c</c>) is JSON null or absent in <paramref name="input"/>.</summary>
    private static bool IsMissing(JsonElement input, string path)
    {
        var current = input;
        foreach (Match segment in PathSegment().Matches(path))
        {
            if (segment.Groups["index"].Success)
            {
                var index = int.Parse(segment.Groups["index"].Value, NumberStyles.None, CultureInfo.InvariantCulture);
                if (current.ValueKind != JsonValueKind.Array || index >= current.GetArrayLength())
                {
                    return false;
                }

                current = current[index];
            }
            else
            {
                if (current.ValueKind != JsonValueKind.Object)
                {
                    return false;
                }

                // Member names are matched exactly, as the contract options read them (case-sensitive).
                if (!current.TryGetProperty(segment.Groups["name"].Value, out current))
                {
                    return true;
                }
            }
        }

        return current.ValueKind == JsonValueKind.Null;
    }

    private static string? Prefixed(string? prefix, string? field) =>
        prefix is null ? field : field is null ? prefix : prefix + "." + field;

    /// <summary>The member a <see cref="JsonException"/> is about: its path without <c>$.</c>, or a missing required member.</summary>
    private static string? FieldOf(JsonException e)
    {
        var path = e.Path;
        // A left-out member is reported on the object that lacks it ("$.lines[1]"); name the member itself.
        if (MissingMember().Match(e.Message) is { Success: true } absent && path is not null && path.StartsWith('$'))
        {
            var at = path.StartsWith("$.", StringComparison.Ordinal) ? path[2..] : path[1..];
            return at.Length == 0 ? absent.Groups["name"].Value : at + "." + absent.Groups["name"].Value;
        }

        if (path is not null && path.StartsWith("$.", StringComparison.Ordinal))
        {
            return path[2..];
        }

        if (path is not null && path.StartsWith("$[", StringComparison.Ordinal))
        {
            return path[1..];
        }

        if (MissingMember().Match(e.Message) is { Success: true } missing)
        {
            return missing.Groups["name"].Value;
        }

        return UnmappedMember().Match(e.Message) is { Success: true } unmapped ? unmapped.Groups["name"].Value : null;
    }

    [GeneratedRegex(@"(?<name>[^.\[\]]+)|\[(?<index>\d+)\]", RegexOptions.CultureInvariant)]
    private static partial Regex PathSegment();

    [GeneratedRegex(@"\[\d+\]", RegexOptions.CultureInvariant)]
    private static partial Regex ArrayIndex();

    [GeneratedRegex("missing required properties including: '(?<name>[^']+)'", RegexOptions.CultureInvariant)]
    private static partial Regex MissingMember();

    [GeneratedRegex("The JSON property '(?<name>[^']+)' could not be mapped", RegexOptions.CultureInvariant)]
    private static partial Regex UnmappedMember();
}

/// <summary>A command read from input, or why it could not be read.</summary>
/// <param name="Command">The command, or null when refused.</param>
/// <param name="Errors">The errors; empty when the command was read.</param>
public sealed record CommandReadResult(Command? Command, IReadOnlyList<TypedError> Errors)
{
    /// <summary>True when the command was read.</summary>
    public bool Succeeded => Command is not null && Errors.Count == 0;
}
