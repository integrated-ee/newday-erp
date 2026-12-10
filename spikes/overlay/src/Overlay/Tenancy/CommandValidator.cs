using System.Collections;
using System.Collections.Concurrent;
using System.Reflection;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using Overlay.Contracts;
using Overlay.Fields;

namespace Overlay.Tenancy;

/// <summary>The custom-field outcome of a command: errors, and the <c>custom</c> objects to store (defaults applied), by JSON path.</summary>
public sealed record CustomValidation(IReadOnlyList<CommandError> Errors, IReadOnlyDictionary<string, JsonObject?> Custom)
{
    public bool IsValid => Errors.Count == 0;
}

/// <summary>
/// Validates every <c>custom</c> object in a command against a tenant overlay. Where the slots are
/// comes from the same <see cref="CustomFieldsAttribute"/> and serializer metadata the schema is
/// exported from, worked out once per command type. Pure.
/// </summary>
public static class CommandValidator
{
    private static readonly ConcurrentDictionary<Type, Plan> Plans = new();

    public static CustomValidation Validate(object command, TenantOverlay overlay)
    {
        ArgumentNullException.ThrowIfNull(command);
        var plan = Plans.GetOrAdd(command.GetType(), Build);
        var errors = new List<CommandError>();
        var custom = new Dictionary<string, JsonObject?>(StringComparer.Ordinal);
        plan.Run(command, "", overlay, errors, custom);
        return new CustomValidation(errors, custom);
    }

    private sealed record Slot(string JsonName, string Entity, Func<object, object?> Get);
    private sealed record ListSlot(string JsonName, Func<object, object?> Get, Plan Element);

    private sealed record Plan(Slot[] Slots, ListSlot[] Lists)
    {
        public void Run(object value, string prefix, TenantOverlay overlay, List<CommandError> errors, Dictionary<string, JsonObject?> custom)
        {
            foreach (var s in Slots)
            {
                var path = prefix.Length == 0 ? s.JsonName : $"{prefix}.{s.JsonName}";
                custom[path] = overlay.Entity(s.Entity).Validate(s.Get(value) as JsonObject, path, errors);
            }
            foreach (var l in Lists)
            {
                if (l.Get(value) is not IEnumerable items) continue;
                var i = 0;
                foreach (var item in items)
                {
                    if (item is not null)
                        l.Element.Run(item, $"{(prefix.Length == 0 ? "" : prefix + ".")}{l.JsonName}[{i}]", overlay, errors, custom);
                    i++;
                }
            }
        }
    }

    private static Plan Build(Type type)
    {
        var info = StaticSchemas.Json.GetTypeInfo(type);
        var slots = new List<Slot>();
        var lists = new List<ListSlot>();
        foreach (JsonPropertyInfo p in info.Properties)
        {
            if (p.Get is null) continue;
            var attr = p.AttributeProvider?.GetCustomAttributes(typeof(CustomFieldsAttribute), false)
                .OfType<CustomFieldsAttribute>().FirstOrDefault();
            if (attr is not null)
            {
                slots.Add(new Slot(p.Name, attr.Entity, p.Get));
                continue;
            }
            var element = ElementType(p.PropertyType);
            if (element is not null && Build(element) is { } inner && (inner.Slots.Length > 0 || inner.Lists.Length > 0))
                lists.Add(new ListSlot(p.Name, p.Get, inner));
        }
        return new Plan([.. slots], [.. lists]);
    }

    private static Type? ElementType(Type t)
    {
        if (t == typeof(string) || !typeof(IEnumerable).IsAssignableFrom(t)) return null;
        var e = t.IsArray ? t.GetElementType() : t.GetInterfaces().Append(t)
            .FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEnumerable<>))?.GetGenericArguments()[0];
        return e is not null && e.GetCustomAttribute<CommandAttribute>() is null && e.IsClass && e != typeof(string)
               && e.Namespace?.StartsWith("Overlay", StringComparison.Ordinal) == true ? e : null;
    }
}
