using System.Collections;
using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Kernel;

namespace NewDay.Contracts;

/// <summary>The read surface's one writer and the content refusal (spec docs/specs/agent-redaction.md decisions 4, 8, 9, 10).</summary>
public static partial class ContractEndpoints
{
    /// <summary>The response header that lists the paths of a list's row type hidden from this reader (spec agent-redaction decision 10).</summary>
    public const string RedactedFieldsHeader = "X-Redacted-Fields";

    /// <summary>
    /// The message a reader that does not see untrusted text gets in place of an error's that quotes an outside file
    /// (<see cref="UntrustedErrors.QuotesOutsideText"/>, spec agent-redaction decision 8).
    /// </summary>
    public const string OutsideTextHiddenMessage = "The file could not be read.";

    /// <summary>
    /// The message in place of an error's or a warning's of a command whose contents the caller may not read
    /// (<see cref="IReadAccessPolicy.CheckContents"/>, spec identity I61): the code, the field and the rule say what is wrong.
    /// </summary>
    public const string ContentsHiddenMessage = "You may not see what this command contains, so only the code is given.";

    private const string JsonContentType = "application/json; charset=utf-8";

    private static readonly ConcurrentDictionary<Type, bool> MayHoldErrors = new();

    /// <summary>
    /// Serializes a read answer with <see cref="ContractJson.Options"/> and, for a caller that does not see untrusted text,
    /// applies <see cref="ReadRedaction"/> and says what was hidden (<c>redacted</c> on an object answer,
    /// <c>X-Redacted-Fields</c> on a list).
    /// </summary>
    /// <param name="http">The request.</param>
    /// <param name="caller">The caller.</param>
    /// <param name="value">The answer.</param>
    /// <param name="type">The answer's type; null for <paramref name="value"/>'s runtime type.</param>
    public static IResult ReadJson(HttpContext http, Caller caller, object value, Type? type = null)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentNullException.ThrowIfNull(value);
        type ??= value.GetType();
        if (caller.SeesUntrustedText)
        {
            // Exactly today's bytes for a reader that sees untrusted text.
            return Results.Text(JsonSerializer.Serialize(value, type, ContractJson.Options), JsonContentType);
        }

        if (JsonSerializer.SerializeToNode(value, type, ContractJson.Options) is not { } node)
        {
            return Results.Text("null", JsonContentType);
        }

        var redacted = Redact(http.RequestServices, node, type, value);
        if (redacted.Count > 0)
        {
            if (node is JsonObject answer)
            {
                answer["redacted"] = Paths(redacted);
            }
            else
            {
                http.Response.Headers[RedactedFieldsHeader] = string.Join(',', redacted);
            }
        }

        return Results.Text(node.ToJsonString(ContractJson.Options), JsonContentType);
    }

    /// <summary>
    /// Null for a caller that sees untrusted text; otherwise the 403 <c>read.untrusted-content</c> refusal of a file that
    /// came from outside (spec agent-redaction decision 9).
    /// </summary>
    /// <param name="http">The request.</param>
    /// <param name="caller">The caller.</param>
    /// <param name="source">The inbox item's channel or the attachment's source, in lower case.</param>
    /// <param name="field">The route parameter that names the file (<c>itemId</c> for an inbox item, <c>id</c> for an attachment).</param>
    public static IResult? UntrustedContentRefusal(HttpContext http, Caller caller, string source, string? field = null)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(caller);
        ArgumentException.ThrowIfNullOrWhiteSpace(source);
        return caller.SeesUntrustedText
            ? null
            : Refusal(StatusCodes.Status403Forbidden, new TypedError(
                ContractErrorCodes.ReadUntrustedContent,
                $"This file came from outside ({source}) and is shown to people only. Work from the record's fields.",
                field,
                "content-shown-to-persons",
                args: ErrorArgs.Of(("source", source))));
    }

    /// <summary>
    /// The UI metadata as a reader that does not see untrusted text gets it (spec agent-redaction decision 7): its untrusted
    /// columns are not in a query's <c>search</c> or <c>sortable</c>, and person-only record actions are left out.
    /// </summary>
    /// <param name="metadata">The metadata of <c>GET /contracts</c>, changed in place.</param>
    internal static void ForRedactedReader(JsonObject metadata)
    {
        ArgumentNullException.ThrowIfNull(metadata);
        foreach (var query in (metadata["queries"] as JsonArray ?? []).OfType<JsonObject>())
        {
            var hidden = (query["columns"] as JsonArray ?? []).OfType<JsonObject>()
                .Where(c => c["untrusted"] is JsonValue v && v.TryGetValue<bool>(out var u) && u)
                .Select(c => (string?)c["field"] ?? (string?)c["name"])
                .OfType<string>()
                .ToHashSet(StringComparer.Ordinal);
            if (hidden.Count == 0)
            {
                continue;
            }

            foreach (var list in new[] { "search", "sortable" })
            {
                if (query[list] is JsonArray names)
                {
                    query[list] = Paths(names.Select(n => (string?)n).OfType<string>().Where(n => !hidden.Contains(n)).ToArray());
                }
            }
        }

        foreach (var record in (metadata["records"] as JsonArray ?? []).OfType<JsonObject>())
        {
            if (record["actions"] is JsonArray actions)
            {
                record["actions"] = new JsonArray([.. actions.OfType<JsonObject>()
                    .Where(a => !(a["personOnly"] is JsonValue v && v.TryGetValue<bool>(out var only) && only))
                    .Select(a => (JsonNode)a.DeepClone())]);
            }
        }
    }

    /// <summary>The paths as a JSON array.</summary>
    /// <param name="paths">The paths.</param>
    internal static JsonArray Paths(IEnumerable<string> paths) => [.. paths.Select(p => (JsonNode?)JsonValue.Create(p))];

    /// <summary>
    /// Redacts a serialized answer for a reader that does not see untrusted text: the untrusted paths of its type (stored
    /// commands by their own type), and the message of every error in it that quotes an outside file. Returns the paths.
    /// </summary>
    /// <param name="services">The request's services (the installed commands, for stored commands).</param>
    /// <param name="node">The serialized answer, changed in place.</param>
    /// <param name="type">Its type.</param>
    /// <param name="value">The answer itself, to find its marked errors; null when it has none.</param>
    internal static IReadOnlyList<string> Redact(IServiceProvider? services, JsonNode node, Type type, object? value)
    {
        var catalog = services?.GetService<ModuleCatalog>();
        var paths = ReadRedaction.Apply(node, type, catalog is null ? _ => null : catalog.CommandType);
        if (value is not null)
        {
            HideOutsideText(node, value);
        }

        return paths;
    }

    /// <summary>Replaces, at any depth of a serialized answer, the message of every error the answer marks as quoting an outside file.</summary>
    /// <param name="node">The serialized answer.</param>
    /// <param name="value">The answer.</param>
    internal static void HideOutsideText(JsonNode node, object value)
    {
        var marked = new List<TypedError>();
        Collect(value, marked, 0);
        if (marked.Count > 0)
        {
            Replace(node, [.. marked.Select(e => (e.Code, e.Message))]);
        }
    }

    private static void Collect(object? value, List<TypedError> marked, int depth)
    {
        if (value is null || depth > 32)
        {
            return;
        }

        if (value is TypedError error)
        {
            if (error.QuotesOutside)
            {
                marked.Add(error);
            }

            return;
        }

        var type = value.GetType();
        if (value is string || type.IsPrimitive || type.IsEnum || !MayHold(type))
        {
            return;
        }

        if (value is IEnumerable items)
        {
            if (value is not IDictionary)
            {
                foreach (var item in items)
                {
                    Collect(item, marked, depth + 1);
                }
            }

            return;
        }

        foreach (var property in type.GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance))
        {
            if (property.GetIndexParameters().Length == 0 && property.Name != "EqualityContract")
            {
                Collect(property.GetValue(value), marked, depth + 1);
            }
        }
    }

    /// <summary>True when a value of the type can hold a <see cref="TypedError"/> (cached per type).</summary>
    private static bool MayHold(Type type) => MayHoldErrors.GetOrAdd(type, static t => Reaches(t, []));

    private static bool Reaches(Type type, HashSet<Type> seen)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        if (type == typeof(TypedError) || type == typeof(object))
        {
            return true;
        }

        if (type == typeof(string) || type.IsPrimitive || type.IsEnum || !seen.Add(type))
        {
            return false;
        }

        if (type.IsArray)
        {
            return Reaches(type.GetElementType()!, seen);
        }

        if (type.IsGenericType && type.GetGenericArguments().Any(a => Reaches(a, seen)))
        {
            return true;
        }

        return type.Namespace?.StartsWith("NewDay", StringComparison.Ordinal) == true
            && type.GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)
                .Where(p => p.GetIndexParameters().Length == 0 && p.Name != "EqualityContract")
                .Any(p => Reaches(p.PropertyType, seen));
    }

    private static void Replace(JsonNode? node, HashSet<(string Code, string Message)> messages)
    {
        switch (node)
        {
            case JsonObject obj:
                if (obj["code"] is JsonValue code && code.TryGetValue<string>(out var c)
                    && obj["message"] is JsonValue message && message.TryGetValue<string>(out var m)
                    && messages.Contains((c, m)))
                {
                    obj["message"] = OutsideTextHiddenMessage;
                }

                foreach (var (_, child) in obj.ToArray())
                {
                    Replace(child, messages);
                }

                break;
            case JsonArray array:
                foreach (var item in array)
                {
                    Replace(item, messages);
                }

                break;
        }
    }

    /// <summary>
    /// A refusal whose error quotes an outside file: the caller is resolved when it is written, and a reader that does not
    /// see untrusted text gets <see cref="OutsideTextHiddenMessage"/> in its place (decision 8).
    /// </summary>
    private sealed class OutsideTextRefusal(int status, TypedError error) : IResult
    {
        public async Task ExecuteAsync(HttpContext httpContext)
        {
            var caller = await CallerAsync(httpContext).ConfigureAwait(false);
            var shown = caller is { SeesUntrustedText: true }
                ? error
                : new TypedError(error.Code, OutsideTextHiddenMessage, error.Field, error.Rule, error.Suggestion, error.Args);
            await ExplainEndpoints.Refused(status, shown).ExecuteAsync(httpContext).ConfigureAwait(false);
        }
    }
}
