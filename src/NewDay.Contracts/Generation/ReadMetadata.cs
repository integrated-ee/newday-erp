using System.Reflection;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization.Metadata;
using NewDay.Kernel;

namespace NewDay.Contracts;

/// <summary>
/// The UI metadata of the read surface (<c>queries</c> and <c>records</c> of <c>GET /contracts</c>),
/// generated from the view and row records the modules register (design rule 5): one field per public
/// property, typed from the CLR type and the read attributes (<see cref="ReferenceAttribute"/>,
/// <see cref="MoneyAttribute"/>, <see cref="OptionAttribute"/>, …), labelled from <see cref="LabelAttribute"/>.
/// The shape is the web app's <c>QueryMeta</c> and <c>RecordMeta</c> (web/src/contracts/types.ts).
/// </summary>
internal static class ReadMetadata
{
    /// <summary>The company-scoped queries (tenant-wide ones are not served by <c>/queries</c>), in registration order.</summary>
    internal static JsonArray Queries(ModuleCatalog catalog, List<string> problems) =>
        new(catalog.Queries.Concat(catalog.KernelQueries)
            .Where(q => q.Scope == ReadScopeKind.Company)
            .Select(q => (JsonNode)Query(q, catalog, problems))
            .ToArray());

    private static JsonObject Query(QueryDefinition q, ModuleCatalog catalog, List<string> problems)
    {
        var query = new JsonObject
        {
            ["name"] = q.Name,
            ["label"] = q.PartnerLabels is { } pLabels ? SchemaGenerator.ToJson(pLabels) : SchemaGenerator.ToJson(SchemaGenerator.TypeLabels(q.RowType)),
            ["entity"] = q.Entity,
            ["columns"] = q.PartnerColumns is { } pCols ? PartnerContractSchema.ReadFields(pCols) : Fields(q.RowType, problems, 0, catalog),
            ["filters"] = new JsonArray(q.Filters.Select(f => (JsonNode)f).ToArray()),

            // Search, sort and date ranges (docs/specs/slice-4/list-usability.md LU1): the search box, the sortable
            // headers and the range filters of the list screen.
            ["search"] = new JsonArray(q.Searchable.Select(f => (JsonNode)f).ToArray()),
            ["sortable"] = new JsonArray(q.Sortable.Select(f => (JsonNode)f).ToArray()),
            ["ranges"] = new JsonArray(q.Ranges.Select(f => (JsonNode)f).ToArray()),
        };

        // Absent when the query has no default order.
        if (q.DefaultSort is { } sort)
        {
            query["defaultSort"] = sort.ToParameter();
        }

        // A row that opens a record whose id is another member (docs/specs/operations-web.md "OpenField"): absent otherwise;
        // a member the row type lacks would make every row a dead link, so it fails generation (OW17a).
        if (q.OpenField is { } open)
        {
            if (ReadMembers.Of(q.RowType).Any(m => m.Name == open))
            {
                query["openField"] = open;
            }
            else
            {
                problems.Add($"Query '{q.Name}': its openField '{open}' is not a member of its row type {q.RowType.Name}.");
            }
        }

        // The reference filters and their lookups (docs/specs/filter-pickers.md FP3): always present, {} without any, so
        // the web app can tell "no pickers" from an older server. A picker over a lookup no module registers would answer
        // 404 on every search, so it fails generation instead (FP6), as does one over a lookup that takes filters (FP7).
        var filterLookups = new JsonObject();
        foreach (var filter in q.Filters)
        {
            if (!q.FilterLookups.TryGetValue(filter, out var lookup))
            {
                continue;
            }

            // The bar's picker asks its lookup with the typed text only (FP7): a lookup that takes filters would offer
            // unscoped what it is meant to offer only narrowed.
            var registered = catalog.Lookups.FirstOrDefault(l => string.Equals(l.Entity, lookup, StringComparison.Ordinal));
            if (registered is null)
            {
                problems.Add($"Query '{q.Name}': filter '{filter}' names the lookup '{lookup}', which no module registers.");
            }
            else if (registered.Filters.Count > 0)
            {
                problems.Add(
                    $"Query '{q.Name}': filter '{filter}' names the lookup '{lookup}', which takes the filters {string.Join(", ", registered.Filters)}; a filter bar picker asks a lookup without filters.");
            }

            filterLookups[filter] = lookup;
        }

        query["filterLookups"] = filterLookups;

        // The filters that take several values and those the query needs (docs/specs/filter-pickers.md FP70,
        // list-usability-2.md LV80), in the query's filter order; absent when the query has none.
        var filterAttributes = ReadMembers.Of(q.RowType)
            .Select(m => (m.Name, Filter: m.Get<FilterAttribute>()))
            .Where(m => m.Filter is not null)
            .ToDictionary(m => m.Name, m => m.Filter!, StringComparer.Ordinal);
        var multiple = q.Filters.Where(f => filterAttributes.TryGetValue(f, out var a) && a.Multiple).Select(f => (JsonNode)f).ToArray();
        var required = q.Filters.Where(f => filterAttributes.TryGetValue(f, out var a) && a.Required).Select(f => (JsonNode)f).ToArray();
        if (multiple.Length > 0)
        {
            query["filterMultiple"] = new JsonArray(multiple);
        }

        if (required.Length > 0)
        {
            query["filterRequired"] = new JsonArray(required);
        }
        return query;
    }

    /// <summary>
    /// The lookups (<c>GET /lookup/{entity}</c>) and their filters, in registration order (docs/specs/ui-polish.md U30,
    /// U39): a view's <c>lookupFilter</c> may name only these filters, and any other parameter but <c>q</c> and
    /// <c>limit</c> is refused with <c>query.unknown-filter</c>. A lookup of standard codes says what they are codes of
    /// (<see cref="LookupDefinition.CodesOf"/>).
    /// </summary>
    internal static JsonArray Lookups(ModuleCatalog catalog) =>
        new(catalog.Lookups
            .Select(l =>
            {
                var lookup = new JsonObject
                {
                    ["entity"] = l.Entity,
                    ["filters"] = new JsonArray(l.Filters.Select(f => (JsonNode)f).ToArray()),
                };
                if (l.CodesOf is { } codes)
                {
                    lookup["codesOf"] = codes;
                }

                return (JsonNode)lookup;
            })
            .ToArray());

    /// <summary>The record types, in registration order.</summary>
    internal static JsonArray Records(ModuleCatalog catalog, List<string> problems) =>
        new(catalog.RecordReads.Select(r => (JsonNode)Record(r, catalog, problems)).ToArray());

    private static JsonObject Record(RecordReadDefinition record, ModuleCatalog catalog, List<string> problems)
    {
        var fields = record.PartnerFields is { } pFields ? PartnerContractSchema.ReadFields(pFields) : Fields(record.ViewType, problems, 0);
        var names = fields.OfType<JsonObject>().Select(f => f["name"]!.GetValue<string>()).ToHashSet(StringComparer.Ordinal);
        foreach (var (what, field) in new[] { ("title", record.TitleField), ("number", record.NumberField), ("status", record.StatusField) })
        {
            if (field is not null && !names.Contains(field))
            {
                problems.Add($"Record '{record.Entity}': its {what} field '{field}' is not a field of {record.ViewType.Name}.");
            }
        }

        foreach (var related in record.Related.Where(r => !catalog.Queries.Concat(catalog.KernelQueries).Any(q => q.Name == r.Query && q.Filters.Contains(r.Filter, StringComparer.Ordinal))))
        {
            problems.Add($"Record '{record.Entity}': related list '{related.Id}' needs query '{related.Query}' with filter '{related.Filter}'.");
        }

        var json = new JsonObject
        {
            ["entity"] = record.Entity,
            ["label"] = record.PartnerLabels is { } pLabels ? SchemaGenerator.ToJson(pLabels) : SchemaGenerator.ToJson(SchemaGenerator.TypeLabels(record.ViewType)),
            ["stream"] = record.Category,
            ["titleField"] = record.TitleField,
        };
        if (record.NumberField is not null)
        {
            json["numberField"] = record.NumberField;
        }

        if (record.StatusField is not null)
        {
            json["statusField"] = record.StatusField;
        }

        // Whether the global search finds records of this type (docs/specs/global-search.md GS2); always present.
        json["searchable"] = catalog.Searches.Any(s => string.Equals(s.Entity, record.Entity, StringComparison.Ordinal));
        json["history"] = record.History;
        json["journal"] = record.Journal;

        if (record.DocumentType is not null)
        {
            json["document"] = record.DocumentType;
        }

        if (record.Attachments)
        {
            json["attachments"] = true;
        }

        json["fields"] = fields;
        json["related"] = new JsonArray(record.Related.Select(r =>
        {
            var related = new JsonObject
            {
                ["id"] = r.Id,
                ["label"] = Labels(r.Labels),
                ["query"] = r.Query,
                ["filter"] = r.Filter,
            };
            if (r.Columns is not null)
            {
                related["columns"] = new JsonArray(r.Columns.Select(c => (JsonNode)c).ToArray());
            }

            return (JsonNode)related;
        }).ToArray());
        foreach (var a in record.Actions.Where(a => a.Each is not null))
        {
            CheckEach(record.Entity, a, catalog, problems);
        }

        // An action whose prefill reads untrusted text runs a command an agent must not run pre-filled from it: it must be
        // marked PersonOnly, and is then left out of a redacted reader's metadata (spec agent-redaction decision 7, AR5).
        var untrusted = ReadRedaction.Paths(record.ViewType);
        foreach (var a in record.Actions.Where(a => !a.PersonOnly))
        {
            foreach (var source in a.Prefill.Values.Concat(a.Each?.RowPrefill.Values ?? []).Where(v => Reaches(v, untrusted)))
            {
                problems.Add($"Record '{record.Entity}': action {a.Command} prefills from '{source}', which reaches untrusted text; mark the action PersonOnly.");
            }
        }

        json["actions"] = new JsonArray(record.Actions.Select(a => (JsonNode)Action(a)).ToArray());
        if (record.Restore is not null)
        {
            json["restore"] = Action(record.Restore);
        }

        // Files the record offers to download (docs/specs/bank-web.md BW51); absent when none.
        if (record.Downloads.Count > 0)
        {
            foreach (var download in record.Downloads.Where(d => d.UnlessField is { } field && !names.Contains(field)))
            {
                problems.Add($"Record '{record.Entity}': download '{download.Id}' hides on '{download.UnlessField}', which is not a field of {record.ViewType.Name}.");
            }

            json["downloads"] = new JsonArray(record.Downloads.Select(d =>
            {
                var download = new JsonObject
                {
                    ["id"] = d.Id,
                    ["route"] = d.Route,
                    ["label"] = Labels(d.Labels),
                };
                if (d.UnlessField is not null)
                {
                    download["hideWhen"] = new JsonObject { ["field"] = d.UnlessField, ["equals"] = d.UnlessEquals };
                }

                return (JsonNode)download;
            }).ToArray());
        }

        // UI extensions on generated record views (#553): omitted when empty so unextended records keep their exact wire shape.
        if (record.Sections.Count > 0)
        {
            var sectionsArr = new JsonArray();
            var seenFields = new HashSet<string>(StringComparer.Ordinal);
            foreach (var section in record.Sections.OrderBy(s => s.Order))
            {
                foreach (var f in section.Fields)
                {
                    if (!names.Contains(f) && !f.StartsWith("custom.", StringComparison.Ordinal))
                    {
                        problems.Add($"Record '{record.Entity}': section '{section.Id}' references unknown field '{f}'.");
                    }
                    else if (!seenFields.Add(f))
                    {
                        problems.Add($"Record '{record.Entity}': field '{f}' appears in more than one section.");
                    }
                }

                var secObj = new JsonObject
                {
                    ["id"] = section.Id,
                    ["label"] = Labels(section.Labels),
                    ["fields"] = new JsonArray(section.Fields.Select(f => (JsonNode)f).ToArray()),
                    ["order"] = section.Order,
                };
                if (section.Collapsed)
                {
                    secObj["collapsed"] = true;
                }

                sectionsArr.Add(secObj);
            }

            json["sections"] = sectionsArr;
        }

        if (record.FieldOrder.Count > 0)
        {
            json["fieldOrder"] = new JsonArray(record.FieldOrder.Select(f => (JsonNode)f).ToArray());
        }

        if (record.HiddenFields.Count > 0)
        {
            foreach (var hidden in record.HiddenFields)
            {
                if (string.Equals(hidden, record.TitleField, StringComparison.Ordinal)
                    || string.Equals(hidden, record.NumberField, StringComparison.Ordinal)
                    || string.Equals(hidden, record.StatusField, StringComparison.Ordinal))
                {
                    problems.Add($"Record '{record.Entity}': hiddenFields cannot hide header field '{hidden}'.");
                }
            }

            json["hiddenFields"] = new JsonArray(record.HiddenFields.Select(f => (JsonNode)f).ToArray());
        }

        return json;
    }

    /// <summary>
    /// An Each (docs/specs/operations-web.md "Each (one plan from a list)") must name a query some module registers, only
    /// filters that query declares, and in <c>$row.&lt;member&gt;</c> only members of its rows; anything else would fail
    /// at the first click, so it fails generation (review of #512, m5).
    /// </summary>
    private static void CheckEach(string entity, RecordAction a, ModuleCatalog catalog, List<string> problems)
    {
        var each = a.Each!;
        var where = $"Record '{entity}', action '{a.Command}'";
        var query = catalog.Queries.Concat(catalog.KernelQueries).FirstOrDefault(q => q.Name == each.Query);
        if (query is null)
        {
            problems.Add($"{where}: its each names the query '{each.Query}', which no module registers.");
            return;
        }

        foreach (var filter in each.Filters.Keys.Where(f => !query.Filters.Contains(f)))
        {
            problems.Add($"{where}: its each filters '{each.Query}' by '{filter}', which that query does not declare.");
        }

        var members = ReadMembers.Of(query.RowType).Select(m => m.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var source in each.RowPrefill.Values.Where(v => v.StartsWith("$row.", StringComparison.Ordinal)))
        {
            var member = source["$row.".Length..];
            if (!members.Contains(member))
            {
                problems.Add($"{where}: its each prefills from '{source}', but the rows of '{each.Query}' have no member '{member}'.");
            }
        }
    }

    /// <summary>True when a prefill source (a field path such as <c>lines</c>) is an untrusted path or holds one.</summary>
    private static bool Reaches(string source, IReadOnlyList<string> untrusted) =>
        untrusted.Any(p => string.Equals(p, source, StringComparison.Ordinal)
            || p.StartsWith(source + ".", StringComparison.Ordinal)
            || p.StartsWith(source + "[].", StringComparison.Ordinal));

    internal static JsonObject Action(RecordAction a)
    {
        var action = new JsonObject { ["command"] = a.Command };
        if (a.PersonOnly)
        {
            action["personOnly"] = true;
        }

        if (a.Labels is not null)
        {
            action["label"] = Labels(a.Labels);
        }

        var prefill = new JsonObject();
        foreach (var (field, source) in (a.Prefill ?? new Dictionary<string, string>(StringComparer.Ordinal)).OrderBy(kv => kv.Key, StringComparer.Ordinal))
        {
            prefill[field] = source;
        }

        action["prefill"] = prefill;
        if (a.WhenField is not null)
        {
            action["when"] = new JsonObject { ["field"] = a.WhenField, ["equals"] = a.WhenEquals };
        }

        if (a.UnlessField is not null)
        {
            action["unless"] = new JsonObject { ["field"] = a.UnlessField };
        }

        if (a.WhenPresentField is not null)
        {
            action["whenPresent"] = new JsonObject { ["field"] = a.WhenPresentField };
        }

        // One plan of one command per row of a list (docs/specs/operations-web.md "Each").
        if (a.Each is { } each)
        {
            action["each"] = new JsonObject
            {
                ["query"] = each.Query,
                ["filters"] = Strings(each.Filters),
                ["rowPrefill"] = Strings(each.RowPrefill),
                ["asked"] = new JsonArray([.. each.Asked.Select(f => (JsonNode)f)]),
            };
        }

        return action;
    }

    private static JsonObject Strings(IReadOnlyDictionary<string, string> values)
    {
        var json = new JsonObject();
        foreach (var (key, value) in values)
        {
            json[key] = value;
        }

        return json;
    }

    private static JsonObject Labels(IReadOnlyDictionary<string, string> labels) =>
        SchemaGenerator.ToJson(SchemaGenerator.Texts(labels.Select(l => (l.Key, l.Value)), fallbackEnglish: labels.Values.FirstOrDefault() ?? ""));

    private static JsonArray Fields(Type type, List<string> problems, int depth, ModuleCatalog? catalog = null)
    {
        var members = ReadMembers.Of(type);
        var names = members.Select(m => m.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var member in members)
        {
            if (member.Get<LinkAttribute>() is { } link)
            {
                foreach (var linked in new[] { link.EntityField, link.IdField }.Where(f => !names.Contains(f)))
                {
                    problems.Add($"{type.Name}.{member.Property.Name}: [Link] names '{linked}', which is not a field of {type.Name}.");
                }
            }
        }

        return new(members.Select(m => (JsonNode)Field(type, m, problems, depth, catalog)).ToArray());
    }

    private static JsonObject Field(Type owner, ReadMember member, List<string> problems, int depth, ModuleCatalog? catalog)
    {
        var property = member.Property;
        var clr = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
        var reference = member.Get<ReferenceAttribute>();
        var money = member.Get<MoneyAttribute>();
        var options = member.All<OptionAttribute>().ToArray();

        // Custom field values (docs/specs/sales-invoice-drafts.md, Contracts): a type of their own, not lines of key and
        // value, and without fields. The web app shows none yet and only prefills a form from them, so the member must be
        // [Hidden].
        var custom = clr == typeof(CustomValues);
        if (custom && !member.Has<HiddenAttribute>())
        {
            problems.Add($"{owner.Name}.{property.Name} holds custom field values (CustomValues) but is not [Hidden]; the web app has no display for them.");
        }

        var itemType = custom ? null : ItemType(clr);
        var untrustedText = member.Has<UntrustedTextAttribute>();

        // A column of contract names (spec provenance-and-activity-log section 5): its options are the installed commands
        // with their labels, so a list shows a command's label and filters by it.
        if (member.Has<CommandOptionsAttribute>())
        {
            if (clr != typeof(string) || catalog is null)
            {
                problems.Add($"{owner.Name}.{property.Name} has [CommandOptions] but is not text of a query.");
            }
            else
            {
                // Not the commands no client surface offers (internal ones; but approval.request and schedule.record-run, whose
                // rows the log shows for every plan that waits for a person and every run of a schedule) nor those of preview
                // features, which a tenant's view hides: their rows show the contract name.
                options = [.. catalog.Commands.Concat(catalog.KernelCommands)
                    .Where(c => (!InternalCommandAttribute.IsOn(c.Key) || c.Key == typeof(RequestApproval) || c.Key == typeof(RecordScheduleRun)) && catalog.FeatureOf(c.Key) is null)
                    .OrderBy(c => c.Value, StringComparer.Ordinal)
                    .SelectMany(c => SchemaGenerator.TypeLabels(c.Key).Select(l => new OptionAttribute(c.Value, l.Key, l.Value)))];
            }
        }

        string type;
        if (custom)
        {
            type = "custom";
        }
        else if (reference is not null || clr == typeof(RecordRef))
        {
            type = "reference";
        }
        else if (options.Length > 0 || clr.IsEnum)
        {
            type = "enum";
        }
        else if (itemType is not null)
        {
            type = "lines";
        }
        else if (IsNestedRecord(clr))
        {
            // A record inside the view (a contract's billing problem, #748): its members as fields, like a line's.
            type = "object";
        }
        else if (clr == typeof(decimal))
        {
            type = money is not null ? "money" : "decimal";
        }
        else if (clr == typeof(int) || clr == typeof(long) || clr == typeof(short))
        {
            type = "integer";
        }
        else if (clr == typeof(DateOnly))
        {
            type = "date";
        }
        else if (clr == typeof(bool))
        {
            type = "boolean";
        }
        else
        {
            type = "text";
        }

        if (money is not null && clr != typeof(decimal))
        {
            problems.Add($"{owner.Name}.{property.Name} has [Money] but is not a decimal.");
        }

        var memberName = property.Name;
        var labels = SchemaGenerator.Texts(member.All<LabelAttribute>().Select(a => (a.Language, a.Text)), SchemaGenerator.Humanize(memberName));
        var field = new JsonObject
        {
            ["name"] = member.Name,
            ["type"] = type,
            ["required"] = IsRequired(property),
            ["label"] = SchemaGenerator.ToJson(labels),
        };

        if (member.Get<ScaleAttribute>() is { } scale)
        {
            field["scale"] = scale.Decimals;
        }

        if (money?.CurrencyField is { } currencyField)
        {
            field["currencyField"] = currencyField;
        }

        if (reference is not null)
        {
            field["reference"] = new JsonObject { ["entity"] = reference.Entity };
        }

        if (type == "enum")
        {
            var values = options.Length > 0
                ? options.Select(o => o.Value).Distinct(StringComparer.Ordinal)
                : Enum.GetNames(clr).Select(n => System.Text.Json.JsonNamingPolicy.KebabCaseLower.ConvertName(n));
            field["options"] = new JsonArray(values.Select(v => (JsonNode)new JsonObject
            {
                ["value"] = v,
                ["label"] = SchemaGenerator.ToJson(SchemaGenerator.Texts(
                    options.Where(o => o.Value == v).Select(o => (o.Language, o.Text)),
                    fallbackEnglish: v)),
            }).ToArray());
        }

        var warningList = member.Has<WarningsAttribute>();
        if (warningList && itemType != typeof(TypedError))
        {
            problems.Add($"{owner.Name}.{property.Name} has [Warnings] but is not a list of TypedError.");
        }

        var storedErrors = member.Has<StoredErrorsAttribute>();
        if (storedErrors && (itemType is null || !IsStoredError(itemType)))
        {
            problems.Add($"{owner.Name}.{property.Name} has [StoredErrors] but is not a list of stored errors (Code, Field, Rule, Args, SuggestedCommand).");
        }

        if (itemType is not null && !warningList)
        {
            if (depth > 4)
            {
                problems.Add($"{owner.Name}.{property.Name}: lines nest too deep.");
            }
            else
            {
                field["fields"] = Fields(itemType, problems, depth + 1);
            }
        }
        else if (type == "object")
        {
            if (depth > 4)
            {
                problems.Add($"{owner.Name}.{property.Name}: records nest too deep.");
            }
            else
            {
                field["fields"] = Fields(clr, problems, depth + 1);
            }
        }

        var hints = new JsonObject();
        if (member.Get<ImportanceAttribute>() is { } importance)
        {
            hints["importance"] = importance.Importance.ToString().ToLowerInvariant();
        }

        if (member.Get<ExplainBalanceAttribute>() is { } balance)
        {
            hints["explain"] = new JsonObject { ["kind"] = "balance", ["party"] = balance.PartyKind };
        }
        else if (member.Get<ExplainDocumentAttribute>() is { } document)
        {
            hints["explain"] = new JsonObject { ["kind"] = "document", ["numberField"] = document.NumberField };
        }

        if (member.Has<HiddenAttribute>())
        {
            hints["hidden"] = true;
        }

        // A column that links to another record whose entity comes from the row (docs/specs/general-journal-ui.md §4).
        if (member.Get<LinkAttribute>() is { } link)
        {
            hints["link"] = new JsonObject { ["entityField"] = link.EntityField, ["idField"] = link.IdField };
        }

        // The activity log's actor and record columns (spec provenance-and-activity-log PV79).
        if (member.Get<ActorKindFieldAttribute>() is { } actor)
        {
            hints["actor"] = new JsonObject { ["kindField"] = actor.KindField };
        }

        if (member.Has<RecordLinkAttribute>())
        {
            hints["recordLink"] = true;
        }

        // A list of warnings (spec command-warnings CW35): no fields, the client knows the error shape.
        if (warningList)
        {
            hints["warnings"] = true;
        }

        // A list of stored errors, shown by their catalogue texts (#748).
        if (storedErrors)
        {
            hints["storedErrors"] = true;
        }

        if (hints.Count > 0)
        {
            field["hints"] = hints;
        }

        // Text from outside the company, shown to persons only (spec agent-redaction decision 7).
        if (untrustedText)
        {
            field["untrusted"] = true;
        }

        return field;
    }

    /// <summary>True when <paramref name="type"/> has the members of a <see cref="StoredError"/>: a code and its field, rule, args and suggested command.</summary>
    private static bool IsStoredError(Type type)
    {
        var members = ReadMembers.Of(type).ToDictionary(m => m.Property.Name, m => m.Property.PropertyType, StringComparer.Ordinal);
        return members.TryGetValue(nameof(StoredError.Code), out var code) && code == typeof(string)
            && members.TryGetValue(nameof(StoredError.Field), out var field) && field == typeof(string)
            && members.TryGetValue(nameof(StoredError.Rule), out var rule) && rule == typeof(string)
            && members.TryGetValue(nameof(StoredError.Args), out var args) && typeof(IReadOnlyDictionary<string, string>).IsAssignableFrom(args)
            && members.TryGetValue(nameof(StoredError.SuggestedCommand), out var suggested) && suggested == typeof(string);
    }

    /// <summary>True for a record (an object with members, not text, a list or a reference) nested in a view or row.</summary>
    private static bool IsNestedRecord(Type type) =>
        type != typeof(string) && type != typeof(RecordRef) && ContractJson.Options.GetTypeInfo(type).Kind == JsonTypeInfoKind.Object;

    private static Type? ItemType(Type type)
    {
        if (type == typeof(string))
        {
            return null;
        }

        var enumerable = type.IsGenericType && type.GetGenericTypeDefinition() == typeof(IEnumerable<>)
            ? type
            : type.GetInterfaces().FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEnumerable<>));
        return enumerable?.GetGenericArguments()[0];
    }

    private static bool IsRequired(PropertyInfo property) =>
        property.PropertyType.IsValueType
            ? Nullable.GetUnderlyingType(property.PropertyType) is null
            : new NullabilityInfoContext().Create(property).ReadState == NullabilityState.NotNull;
}
