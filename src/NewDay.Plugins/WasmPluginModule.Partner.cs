using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using NewDay.Kernel;

namespace NewDay.Plugins;

/// <summary>
/// Partner module registration for <see cref="WasmPluginModule"/> (#552, spec <c>docs/specs/wasm-partner-modules.md</c>):
/// mounts manifest-declared partner records, migrations, commands, events, read-surface queries/record reads and
/// generated grid views directly into <see cref="ModuleCatalog"/>.
/// </summary>
public sealed partial class WasmPluginModule
{
    /// <summary>The category of the stream the package's own events go to.</summary>
    private string LogCategory => $"{_package.Manifest.Id}.log";

    private void RegisterPartnerObjects(IModuleBuilder builder)
    {
        var manifest = _package.Manifest;
        var recordsByCategory = new Dictionary<string, PartnerRecordDefinition>(StringComparer.Ordinal);

        foreach (var rec in manifest.Records ?? [])
        {
            var definition = new PartnerRecordDefinition(
                manifest.Id,
                rec.Category,
                rec.Entity,
                rec.SchemaVersion,
                rec.Labels,
                rec.Fields,
                rec.Migrations ?? []);
            recordsByCategory[rec.Category] = definition;

            builder.PartnerRecord(definition);
            builder.RecordDirectory($"{rec.Category}.directory", rec.Category, CompanyGroupOf);
            builder.RecordRead(BuildPartnerRecordRead(rec, definition));

            if (rec.List is { } list)
            {
                builder.Query(BuildPartnerQuery(rec, definition, list));
                if (!string.IsNullOrWhiteSpace(list.NavSection))
                {
                    builder.View(BuildPartnerGridView(rec, list));
                }
            }
        }

        if ((manifest.Events ?? []).Count > 0)
        {
            var logCategory = LogCategory;
            builder.Projection<PartnerRecordState>(logCategory, (state, ev) =>
                ev is PartnerEvent pe ? new PartnerRecordState(logCategory, pe.SchemaVersion, pe.Payload) : state);
        }

        foreach (var ev in manifest.Events ?? [])
        {
            builder.PartnerEvent(new PartnerEventDefinition(
                manifest.Id,
                ev.Name,
                ev.SchemaVersion,
                ev.Labels,
                ev.Hints ?? new Dictionary<string, string>(StringComparer.Ordinal),
                ev.Fields));
        }

        foreach (var cmd in manifest.Commands ?? [])
        {
            var cmdDef = new PartnerCommandDefinition(
                manifest.Id,
                cmd.Name,
                cmd.Labels,
                cmd.Hints ?? new Dictionary<string, string>(StringComparer.Ordinal),
                cmd.Fields,
                cmd.RequiresReason);
            builder.PartnerCommand(cmdDef, (command, reads) => RunPartnerCommandHandler(cmd, command, reads, recordsByCategory));
        }

        foreach (var viewJson in manifest.Views ?? [])
        {
            builder.View(viewJson);
        }

        foreach (var recExt in manifest.RecordExtensions ?? [])
        {
            if (recExt is not null)
            {
                builder.ExtendRecord(recExt.Entity, recExt.ToRecordExtension());
            }
        }

        foreach (var viewExt in manifest.ViewExtensions ?? [])
        {
            if (viewExt is not null)
            {
                builder.ExtendView(viewExt);
            }
        }
    }

    private Decision RunPartnerCommandHandler(
        PartnerCommandManifest commandManifest,
        PartnerCommand command,
        IReadContext reads,
        Dictionary<string, PartnerRecordDefinition> ownRecords)
    {
        var input = PluginJson.Serialize(new ValidatorInput(command.ContractName, NumbersAsStrings(command.Payload)));
        var call = _host.Call(commandManifest.Function, input, reads, _catalog, determinism: WasmCallDeterminism.FromCommand(reads.Context, command));
        if (!call.Succeeded)
        {
            return Decision.Refuse(call.Error!);
        }

        try
        {
            var response = JsonSerializer.Deserialize<PartnerDecisionResponseDto>(call.Output!, PluginJson.Options);
            if (response is null)
            {
                return Decision.Refuse(InvalidOutput(commandManifest.Function, "Partner command handler returned null."));
            }

            var errors = new List<TypedError>();
            foreach (var err in response.Errors ?? [])
            {
                if (err is null || string.IsNullOrWhiteSpace(err.Code) || string.IsNullOrWhiteSpace(err.Message))
                {
                    return Decision.Refuse(InvalidOutput(commandManifest.Function, "Every handler error requires non-empty 'code' and 'message'."));
                }

                errors.Add(ToTypedError(err));
            }

            if (errors.Count > 0)
            {
                return Decision.Refuse([.. errors]);
            }

            var companyPrefix = $"{reads.Context.Company.Value:D}:";
            var decision = Decision.None;
            foreach (var rec in response.Records ?? [])
            {
                if (rec is null
                    || string.IsNullOrWhiteSpace(rec.Category)
                    || string.IsNullOrWhiteSpace(rec.Key)
                    || rec.Data.ValueKind != JsonValueKind.Object)
                {
                    return Decision.Refuse(InvalidOutput(commandManifest.Function, "Every saved record requires non-empty 'category', 'key' and JSON object 'data'."));
                }

                if (!rec.Key.StartsWith(companyPrefix, StringComparison.Ordinal) || rec.Key.Length <= companyPrefix.Length)
                {
                    return Decision.Refuse(new TypedError(
                        KernelErrorCodes.ReservedStream,
                        $"Partner record key '{rec.Key}' must belong to the active company '{companyPrefix}'.",
                        rule: "partner-company-isolation"));
                }

                var schemaVersion = ownRecords.TryGetValue(rec.Category, out var def) ? def.SchemaVersion : 1;
                var stream = StreamId.For(rec.Category, rec.Key);
                decision = decision.AndSave(stream, new PartnerRecordState(rec.Category, schemaVersion, rec.Data.Clone()));
            }

            foreach (var ev in response.Events ?? [])
            {
                if (ev is null
                    || string.IsNullOrWhiteSpace(ev.EventType)
                    || string.IsNullOrWhiteSpace(ev.Stream.Category)
                    || string.IsNullOrWhiteSpace(ev.Stream.Key)
                    || ev.Payload.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
                {
                    return Decision.Refuse(InvalidOutput(commandManifest.Function, "Every emitted event requires valid 'stream', 'eventType' and non-null 'payload'."));
                }

                if (!ev.Stream.Key.StartsWith(companyPrefix, StringComparison.Ordinal) || ev.Stream.Key.Length <= companyPrefix.Length)
                {
                    return Decision.Refuse(new TypedError(
                        KernelErrorCodes.ReservedStream,
                        $"Partner event stream key '{ev.Stream.Key}' must belong to the active company '{companyPrefix}'.",
                        rule: "partner-company-isolation"));
                }

                var version = ev.SchemaVersion is { } v and > 0 ? v : 1;
                decision = decision.AndEmit(ev.Stream, new PartnerEvent(ev.EventType, version, ev.Payload.Clone()));
            }

            return decision;
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException or FormatException or NotSupportedException)
        {
            return Decision.Refuse(InvalidOutput(commandManifest.Function, ex.Message));
        }
    }

    private static RecordReadDefinition BuildPartnerRecordRead(PartnerRecordManifest rec, PartnerRecordDefinition definition)
    {
        var actions = (rec.Actions ?? [])
            .Select(a => new RecordAction(
                a.Command,
                a.Prefill ?? new Dictionary<string, string>(StringComparer.Ordinal),
                a.Labels,
                WhenField: a.WhenStatus is { Count: > 0 } && !string.IsNullOrWhiteSpace(rec.StatusField) ? rec.StatusField : null,
                WhenEquals: a.WhenStatus is { Count: > 0 } ? a.WhenStatus[0] : null))
            .ToArray();

        return RecordReadDefinition.ForPartner(
            rec.Entity,
            rec.Category,
            rec.Labels,
            rec.Fields,
            async (scope, id, ct) =>
            {
                var stream = StreamId.For(rec.Category, $"{scope.Company.Value:D}:{id}");
                var row = await scope.State.GetStateAsync(scope.Tenant, stream, ct).ConfigureAwait(false);
                if (row?.State is not PartnerRecordState state)
                {
                    return null;
                }

                var upcast = definition.Upcast(state);
                var obj = JsonNode.Parse(upcast.Data.GetRawText())!.AsObject();
                return new RecordSnapshot(stream, row.Version, obj);
            }) with
        {
            TitleField = rec.TitleField,
            NumberField = rec.NumberField,
            StatusField = rec.StatusField,
            Actions = actions,
        };
    }

    private static QueryDefinition BuildPartnerQuery(PartnerRecordManifest rec, PartnerRecordDefinition definition, PartnerListManifest list)
    {
        QuerySort? defaultSort = !string.IsNullOrWhiteSpace(list.DefaultSort) ? QuerySort.Parse(list.DefaultSort) : null;
        var fieldsByName = rec.Fields.ToDictionary(f => f.Name, StringComparer.Ordinal);
        var searchableFields = rec.Fields.Where(f => f.Searchable).Select(f => f.Name).ToArray();

        return QueryDefinition.ForPartner(
            list.QueryName,
            rec.Entity,
            rec.Labels,
            rec.Fields,
            defaultSort,
            async (scope, request, ct) =>
            {
                var prefix = $"{scope.Company.Value:D}:";
                var rows = await scope.AllStatesAsync(rec.Category, prefix, max: 10_000, ct).ConfigureAwait(false);
                var items = new List<PartnerQueryRow>();
                foreach (var row in rows)
                {
                    if (row.State is not PartnerRecordState raw)
                    {
                        continue;
                    }

                    var upcast = definition.Upcast(raw);
                    var data = upcast.Data;
                    if (!MatchesFilters(data, request.Filters)
                        || !MatchesRanges(data, request.Ranges)
                        || !MatchesAmountRanges(data, request.AmountRanges))
                    {
                        continue;
                    }

                    if (!MatchesSearch(data, searchableFields, request.Search))
                    {
                        continue;
                    }

                    var keyId = row.Stream.Key.StartsWith(prefix, StringComparison.Ordinal)
                        ? row.Stream.Key[prefix.Length..]
                        : row.Stream.Key;
                    var obj = JsonNode.Parse(data.GetRawText())!.AsObject();
                    if (!obj.ContainsKey("id"))
                    {
                        obj["id"] = keyId;
                    }

                    items.Add(new PartnerQueryRow(keyId, data, obj));
                }

                var sort = request.Sort ?? defaultSort;
                var sortField = sort is not null && fieldsByName.TryGetValue(sort.Field, out var sf) ? sf : null;
                var page = QueryPaging.Page(
                    items,
                    item => sortField is not null
                        ? $"{PartnerRecordDefinition.SortValue(item.Data, sortField)}\0{item.Id}"
                        : item.Id,
                    request,
                    descending: sort?.Descending == true);
                return new QueryPage([.. page.Rows.Cast<PartnerQueryRow>().Select(x => (object)x.Obj)], page.Next);
            });
    }

    private static string BuildPartnerGridView(PartnerRecordManifest rec, PartnerListManifest list)
    {
        var sectionTitle = list.NavSectionTitle is { Count: > 0 } st
            ? st
            : new Dictionary<string, string>(StringComparer.Ordinal) { ["en"] = list.NavSection! };
        var view = new JsonObject
        {
            ["id"] = list.QueryName,
            ["version"] = 1,
            ["kind"] = "grid",
            ["title"] = ToJsonObject(rec.Labels),
            ["query"] = list.QueryName,
            ["section"] = new JsonObject
            {
                ["id"] = list.NavSection,
                ["title"] = ToJsonObject(sectionTitle),
                ["order"] = list.NavSectionOrder,
            },
            ["navOrder"] = list.NavOrder,
            ["columns"] = new JsonArray(rec.Fields.Select(f => (JsonNode)f.Name).ToArray()),
        };
        if (!string.IsNullOrWhiteSpace(list.CreateCommand))
        {
            view["primaryAction"] = list.CreateCommand;
        }

        return view.ToJsonString();
    }

    private static JsonObject ToJsonObject(IReadOnlyDictionary<string, string> map)
    {
        var obj = new JsonObject();
        foreach (var (k, v) in map)
        {
            obj[k] = v;
        }

        return obj;
    }

    private static bool MatchesFilters(JsonElement data, IReadOnlyDictionary<string, string> filters)
    {
        foreach (var (field, expected) in filters)
        {
            var actual = PartnerRecordDefinition.FieldString(data, field);
            if (!string.Equals(actual, expected, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return true;
    }

    private static bool MatchesRanges(JsonElement data, IReadOnlyDictionary<string, QueryRange> ranges)
    {
        foreach (var (field, range) in ranges)
        {
            var raw = PartnerRecordDefinition.FieldString(data, field);
            if (raw is null || !DateOnly.TryParseExact(raw, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var value))
            {
                return false;
            }

            if (range.From is { } from && value < from)
            {
                return false;
            }

            if (range.To is { } to && value > to)
            {
                return false;
            }
        }

        return true;
    }

    private static bool MatchesAmountRanges(JsonElement data, IReadOnlyDictionary<string, QueryAmountRange> ranges)
    {
        foreach (var (field, range) in ranges)
        {
            var raw = PartnerRecordDefinition.FieldString(data, field);
            if (raw is null || !decimal.TryParse(raw, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent, CultureInfo.InvariantCulture, out var value))
            {
                return false;
            }

            if (range.From is { } from && value < from)
            {
                return false;
            }

            if (range.To is { } to && value > to)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>Rewrites JSON number tokens in a partner payload to exact decimal strings so Wasm never parses numbers through binary float (#552).</summary>
    internal static JsonElement NumbersAsStrings(JsonElement element)
    {
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            WriteNormalized(writer, element);
        }

        using var doc = JsonDocument.Parse(buffer.ToArray());
        return doc.RootElement.Clone();

        static void WriteNormalized(Utf8JsonWriter w, JsonElement el)
        {
            switch (el.ValueKind)
            {
                case JsonValueKind.Object:
                    w.WriteStartObject();
                    foreach (var prop in el.EnumerateObject())
                    {
                        w.WritePropertyName(prop.Name);
                        WriteNormalized(w, prop.Value);
                    }

                    w.WriteEndObject();
                    break;
                case JsonValueKind.Array:
                    w.WriteStartArray();
                    foreach (var item in el.EnumerateArray())
                    {
                        WriteNormalized(w, item);
                    }

                    w.WriteEndArray();
                    break;
                case JsonValueKind.Number when el.TryGetDecimal(out var dec):
                    w.WriteStringValue(dec.ToString(CultureInfo.InvariantCulture));
                    break;
                default:
                    el.WriteTo(w);
                    break;
            }
        }
    }

    private static bool MatchesSearch(JsonElement data, string[] searchableFields, string? search)
    {
        if (string.IsNullOrWhiteSpace(search) || searchableFields.Length == 0)
        {
            return true;
        }

        var needle = search.Trim();
        foreach (var field in searchableFields)
        {
            var value = PartnerRecordDefinition.FieldString(data, field);
            if (value is not null && value.Contains(needle, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static string? CompanyGroupOf(StreamId stream)
    {
        var colon = stream.Key.IndexOf(':', StringComparison.Ordinal);
        return colon > 0 ? stream.Key[..colon] : null;
    }

    private sealed record PartnerQueryRow(string Id, JsonElement Data, JsonObject Obj);

    private sealed record PartnerRecordWriteDto(string Category, string Key, JsonElement Data);

    private sealed record PartnerEventEmitDto(StreamId Stream, string EventType, int? SchemaVersion, JsonElement Payload);

    private sealed record PartnerDecisionResponseDto(
        IReadOnlyList<PartnerRecordWriteDto>? Records,
        IReadOnlyList<PartnerEventEmitDto>? Events,
        IReadOnlyList<PluginTypedErrorDto>? Errors);
}
