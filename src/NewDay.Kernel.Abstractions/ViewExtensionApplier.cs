using System.Text.Json;
using System.Text.Json.Nodes;

namespace NewDay.Kernel;

/// <summary>
/// Pure, deterministic view-JSON merger for <see cref="ViewExtension"/>s (#553, spec <c>docs/specs/ui-extensions.md</c>).
/// Shared by <c>ModuleCatalog</c> (for in-process and Wasm partner extensions) and company-level layout overlays.
/// Emits canonical <c>{ "field": "..." }</c> shapes matching <c>web/src/views/validateView.ts</c>.
/// </summary>
public static class ViewExtensionApplier
{
    /// <summary>
    /// Applies <paramref name="extensions"/> in order onto <paramref name="viewJson"/> and returns the merged view JSON
    /// along with any validation problems encountered.
    /// </summary>
    /// <param name="viewJson">Base view JSON object (grid or form).</param>
    /// <param name="extensions">Ordered extensions targeting this view.</param>
    /// <param name="ownerLabel">Diagnostic prefix (module or company name).</param>
    public static (string ViewJson, IReadOnlyList<string> Problems) Apply(
        string viewJson,
        IReadOnlyList<ViewExtension> extensions,
        string ownerLabel = "ui-extension")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(viewJson);
        ArgumentNullException.ThrowIfNull(extensions);
        if (extensions.Count == 0)
        {
            return (viewJson, []);
        }

        var problems = new List<string>();
        var root = JsonNode.Parse(viewJson) as JsonObject;
        if (root is null)
        {
            return (viewJson, [$"View JSON for '{ownerLabel}' is not a JSON object."]);
        }

        var kind = root["kind"] is JsonValue kv && kv.TryGetValue<string>(out var k) ? k : "";
        var viewId = root["id"] is JsonValue iv && iv.TryGetValue<string>(out var id) ? id : "";

        foreach (var ext in extensions)
        {
            if (ext is null)
            {
                continue;
            }

            if (kind == "grid")
            {
                ApplyGridExtension(root, viewId, ext, ownerLabel, problems);
            }
            else if (kind == "form")
            {
                ApplyFormExtension(root, viewId, ext, ownerLabel, problems);
            }
            else if ((ext.AddColumns?.Count ?? 0) > 0 || (ext.HideColumns?.Count ?? 0) > 0 || (ext.ColumnOrder?.Count ?? 0) > 0
                || (ext.AddListActions?.Count ?? 0) > 0 || (ext.AddFilters?.Count ?? 0) > 0 || (ext.AddFormSections?.Count ?? 0) > 0)
            {
                problems.Add($"View extension from '{ownerLabel}' cannot modify view '{viewId}' of kind '{kind}'.");
            }
        }

        return (root.ToJsonString(), problems);
    }

    private static void ApplyGridExtension(JsonObject root, string viewId, ViewExtension ext, string ownerLabel, List<string> problems)
    {
        var addColumns = ext.AddColumns ?? [];
        var hideColumns = ext.HideColumns ?? [];
        var columnOrder = ext.ColumnOrder ?? [];
        var addListActions = ext.AddListActions ?? [];
        var addFilters = ext.AddFilters ?? [];

        if ((ext.AddFormSections?.Count ?? 0) > 0)
        {
            problems.Add($"View extension from '{ownerLabel}' adds form sections to grid view '{viewId}'.");
        }

        if (addColumns.Count > 0 || hideColumns.Count > 0 || columnOrder.Count > 0)
        {
            if (root["columns"] is not JsonArray existingColumns)
            {
                problems.Add($"View extension from '{ownerLabel}' modifies columns of grid view '{viewId}', which has no explicit 'columns' array.");
            }
            else
            {
                var columns = ReadGridColumns(existingColumns);

                foreach (var add in addColumns)
                {
                    if (add is null || string.IsNullOrWhiteSpace(add.Field))
                    {
                        problems.Add($"View extension from '{ownerLabel}' on '{viewId}' declares a blank column field.");
                        continue;
                    }

                    if (add.Labels is not null && (!add.Labels.TryGetValue("en", out var en) || string.IsNullOrWhiteSpace(en)))
                    {
                        problems.Add($"View extension from '{ownerLabel}' on '{viewId}' column '{add.Field}' declares labels without a non-blank 'en' entry.");
                        continue;
                    }

                    var existingIdx = columns.FindIndex(c => string.Equals(ColumnFieldName(c), add.Field, StringComparison.Ordinal));
                    if (existingIdx >= 0)
                    {
                        // Relabel in place while preserving any existing properties (such as widget/width).
                        if (add.Labels is not null)
                        {
                            var updated = columns[existingIdx] is JsonObject existingObj
                                ? existingObj.DeepClone().AsObject()
                                : new JsonObject { ["field"] = add.Field };
                            updated["label"] = ToJsonMap(add.Labels);
                            columns[existingIdx] = updated;
                        }
                    }
                    else
                    {
                        var newNode = BuildColumnObject(add.Field, add.Labels);
                        if (!string.IsNullOrWhiteSpace(add.AfterField))
                        {
                            var afterIdx = columns.FindIndex(c => string.Equals(ColumnFieldName(c), add.AfterField, StringComparison.Ordinal));
                            if (afterIdx >= 0)
                            {
                                columns.Insert(afterIdx + 1, newNode);
                            }
                            else
                            {
                                columns.Add(newNode);
                            }
                        }
                        else
                        {
                            columns.Add(newNode);
                        }
                    }
                }

                if (hideColumns.Count > 0)
                {
                    var hidden = hideColumns.Where(c => !string.IsNullOrWhiteSpace(c)).ToHashSet(StringComparer.Ordinal);
                    columns.RemoveAll(c => hidden.Contains(ColumnFieldName(c)));
                }

                if (columnOrder.Count > 0)
                {
                    var orderMap = new Dictionary<string, int>(StringComparer.Ordinal);
                    for (var i = 0; i < columnOrder.Count; i++)
                    {
                        var col = columnOrder[i];
                        if (!string.IsNullOrWhiteSpace(col) && !orderMap.ContainsKey(col))
                        {
                            orderMap[col] = i;
                        }
                    }

                    columns =
                    [
                        .. columns
                            .Select((node, idx) => (Node: node, Rank: orderMap.TryGetValue(ColumnFieldName(node), out var r) ? r : int.MaxValue, Index: idx))
                            .OrderBy(x => x.Rank)
                            .ThenBy(x => x.Index)
                            .Select(x => x.Node),
                    ];
                }

                var arr = new JsonArray();
                foreach (var c in columns)
                {
                    arr.Add(c.DeepClone());
                }

                root["columns"] = arr;
            }
        }

        if (addListActions.Count > 0)
        {
            var actions = root["listActions"] as JsonArray ?? new JsonArray();
            var existingCmds = actions.OfType<JsonObject>()
                .Select(o => o["command"] is JsonValue cv && cv.TryGetValue<string>(out var s) ? s : null)
                .Where(c => !string.IsNullOrWhiteSpace(c))
                .ToHashSet(StringComparer.Ordinal);
            foreach (var action in addListActions)
            {
                if (action is null || string.IsNullOrWhiteSpace(action.Command))
                {
                    problems.Add($"View extension from '{ownerLabel}' on '{viewId}' declares a list action without a command.");
                    continue;
                }

                if (action.Labels is null || !action.Labels.TryGetValue("en", out var en) || string.IsNullOrWhiteSpace(en))
                {
                    problems.Add($"View extension from '{ownerLabel}' on '{viewId}' list action '{action.Command}' requires a non-blank 'en' label.");
                    continue;
                }

                if (action.Prefill.ValueKind != JsonValueKind.Object)
                {
                    problems.Add($"View extension from '{ownerLabel}' on '{viewId}' list action '{action.Command}' prefill must be a JSON object.");
                    continue;
                }

                if (!existingCmds.Add(action.Command))
                {
                    problems.Add($"View extension from '{ownerLabel}' adds duplicate list action '{action.Command}' to view '{viewId}'.");
                    continue;
                }

                actions.Add(new JsonObject
                {
                    ["command"] = action.Command,
                    ["label"] = ToJsonMap(action.Labels),
                    ["prefill"] = JsonNode.Parse(action.Prefill.GetRawText())!,
                });
            }

            root["listActions"] = actions;
        }

        if (addFilters.Count > 0)
        {
            var filters = root["filters"] as JsonArray ?? new JsonArray();
            var existingFilters = filters.OfType<JsonObject>()
                .Select(o => o["field"] is JsonValue fv && fv.TryGetValue<string>(out var s) ? s : null)
                .Where(f => !string.IsNullOrWhiteSpace(f))
                .ToHashSet(StringComparer.Ordinal);
            foreach (var field in addFilters)
            {
                if (string.IsNullOrWhiteSpace(field))
                {
                    problems.Add($"View extension from '{ownerLabel}' on '{viewId}' declares a blank filter field.");
                    continue;
                }

                if (existingFilters.Add(field))
                {
                    filters.Add(new JsonObject { ["field"] = field });
                }
            }

            root["filters"] = filters;
        }
    }

    private static void ApplyFormExtension(JsonObject root, string viewId, ViewExtension ext, string ownerLabel, List<string> problems)
    {
        if ((ext.AddColumns?.Count ?? 0) > 0 || (ext.HideColumns?.Count ?? 0) > 0 || (ext.ColumnOrder?.Count ?? 0) > 0
            || (ext.AddListActions?.Count ?? 0) > 0 || (ext.AddFilters?.Count ?? 0) > 0)
        {
            problems.Add($"View extension from '{ownerLabel}' applies grid-only changes to form view '{viewId}'.");
        }

        var addSections = ext.AddFormSections ?? [];
        if (addSections.Count == 0)
        {
            return;
        }

        if (root["sections"] is not JsonArray sections)
        {
            problems.Add($"View extension from '{ownerLabel}' cannot add sections to auto-laid-out form view '{viewId}' (which declares no 'sections' array).");
            return;
        }

        var existingIds = new HashSet<string>(StringComparer.Ordinal);
        var seenFields = new HashSet<string>(StringComparer.Ordinal);
        var entries = new List<(JsonObject Obj, int Order, int Index)>();
        var idx = 0;
        foreach (var obj in sections.OfType<JsonObject>())
        {
            if (obj["id"] is JsonValue idVal && idVal.TryGetValue<string>(out var existingId) && !string.IsNullOrWhiteSpace(existingId))
            {
                existingIds.Add(existingId);
            }

            if (obj["fields"] is JsonArray existingFields)
            {
                foreach (var f in existingFields)
                {
                    var name = ColumnFieldName(f);
                    if (!string.IsNullOrWhiteSpace(name))
                    {
                        seenFields.Add(name);
                    }
                }
            }

            var ord = TryGetInt(obj["order"]) ?? idx * 10;
            entries.Add((obj.DeepClone().AsObject(), ord, idx));
            idx++;
        }

        var nextIndex = entries.Count;
        foreach (var sec in addSections)
        {
            if (sec is null || string.IsNullOrWhiteSpace(sec.Id))
            {
                problems.Add($"View extension from '{ownerLabel}' on form '{viewId}' declares a section without an id.");
                continue;
            }

            if (sec.Title is null || !sec.Title.TryGetValue("en", out var en) || string.IsNullOrWhiteSpace(en))
            {
                problems.Add($"View extension from '{ownerLabel}' on form '{viewId}' section '{sec.Id}' requires a non-blank 'en' title.");
                continue;
            }

            if (sec.Fields is null || sec.Fields.Count == 0 || sec.Fields.Any(string.IsNullOrWhiteSpace))
            {
                problems.Add($"View extension from '{ownerLabel}' on form '{viewId}' section '{sec.Id}' requires at least one non-blank field.");
                continue;
            }

            if (!existingIds.Add(sec.Id))
            {
                problems.Add($"View extension from '{ownerLabel}' adds duplicate section '{sec.Id}' to form '{viewId}'.");
                continue;
            }

            var hasDupField = false;
            foreach (var f in sec.Fields)
            {
                if (!seenFields.Add(f))
                {
                    problems.Add($"View extension from '{ownerLabel}' places duplicate field '{f}' in form '{viewId}' section '{sec.Id}'.");
                    hasDupField = true;
                }
            }

            if (hasDupField)
            {
                continue;
            }

            var secObj = new JsonObject
            {
                ["id"] = sec.Id,
                ["title"] = ToJsonMap(sec.Title),
                ["fields"] = new JsonArray(sec.Fields.Select(f => (JsonNode)new JsonObject { ["field"] = f }).ToArray()),
                ["order"] = sec.Order,
            };
            entries.Add((secObj, sec.Order, nextIndex++));
        }

        var sorted = new JsonArray();
        foreach (var entry in entries.OrderBy(e => e.Order).ThenBy(e => e.Index))
        {
            sorted.Add(entry.Obj);
        }

        root["sections"] = sorted;
    }

    private static List<JsonNode> ReadGridColumns(JsonArray arr)
    {
        var list = new List<JsonNode>();
        foreach (var item in arr)
        {
            if (item is JsonValue v && v.TryGetValue<string>(out var fieldName) && !string.IsNullOrWhiteSpace(fieldName))
            {
                list.Add(new JsonObject { ["field"] = fieldName });
            }
            else if (item is not null)
            {
                list.Add(item.DeepClone());
            }
        }

        return list;
    }

    private static string ColumnFieldName(JsonNode? node) => node switch
    {
        JsonValue v when v.TryGetValue<string>(out var s) => s,
        JsonObject o when o["field"] is JsonValue fv && fv.TryGetValue<string>(out var f) => f,
        _ => string.Empty,
    };

    private static JsonObject BuildColumnObject(string field, IReadOnlyDictionary<string, string>? labels)
    {
        var obj = new JsonObject { ["field"] = field };
        if (labels is not null)
        {
            obj["label"] = ToJsonMap(labels);
        }

        return obj;
    }

    private static int? TryGetInt(JsonNode? node) =>
        node is JsonValue v && v.TryGetValue<int>(out var n) ? n : null;

    private static JsonObject ToJsonMap(IReadOnlyDictionary<string, string> map)
    {
        var obj = new JsonObject();
        foreach (var (k, v) in map.OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            obj[k] = v;
        }

        return obj;
    }
}
