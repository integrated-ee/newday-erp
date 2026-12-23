using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using NewDay.Kernel;

namespace NewDay.Contracts;

/// <summary>
/// Every contract of the installed modules, generated from the command and event records registered
/// in the <see cref="ModuleCatalog"/> (design rule 5: one contract, never a second hand-written
/// definition). From it come the JSON Schemas, the OpenAPI document, the MCP tools and the UI metadata.
/// Generated once at startup; immutable and thread-safe.
/// </summary>
public sealed partial class ContractSet
{
    /// <summary>The language every label exists in; the fallback for the others.</summary>
    public const string DefaultLanguage = "en";

    private readonly Dictionary<string, CommandContract> _byName;

    private readonly string? _queries;
    private readonly string? _records;
    private readonly string? _lookups;
    private readonly DeclaredEndpoints? _endpoints;
    private readonly IReadOnlyDictionary<string, string> _scopes;
    private readonly string _messages;
    private readonly IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>> _scopeLabels;
    private readonly TenantFeatures? _tenant;
    private readonly IReadOnlyList<string> _sourceKinds;
    private readonly string _rules;
    private readonly string _facts;

    private ContractSet(
        IReadOnlyList<CommandContract> commands,
        IReadOnlyList<EventContract> events,
        string version,
        string? queries,
        string? records,
        string? lookups,
        string messages,
        DeclaredEndpoints? endpoints,
        IReadOnlyDictionary<string, string>? scopes = null,
        IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>>? scopeLabels = null,
        TenantFeatures? tenant = null,
        IReadOnlyList<string>? sourceKinds = null,
        string? rules = null,
        string? facts = null)
    {
        _rules = rules ?? RuleContracts.Empty;
        _facts = facts ?? PolicyFactsContracts.Empty;
        _tenant = tenant;
        _sourceKinds = sourceKinds ?? [];
        Commands = commands;
        Events = events;
        Version = version;
        _queries = queries;
        _records = records;
        _lookups = lookups;
        _scopes = scopes ?? new Dictionary<string, string>(StringComparer.Ordinal);
        _messages = messages;
        _endpoints = endpoints;
        _scopeLabels = scopeLabels ?? new Dictionary<string, IReadOnlyDictionary<string, string>>(StringComparer.Ordinal);
        _byName = new Dictionary<string, CommandContract>(StringComparer.Ordinal);
        foreach (var command in commands)
        {
            _byName[command.Name] = command;
            _byName.TryAdd(command.ToolName, command);
        }
    }

    /// <summary>A fingerprint of every schema: <c>sha256:</c> and 16 hex digits. Changes whenever any contract changes.</summary>
    public string Version { get; }

    /// <summary>The command contracts, by name.</summary>
    public IReadOnlyList<CommandContract> Commands { get; }

    /// <summary>The event contracts, by name.</summary>
    public IReadOnlyList<EventContract> Events { get; }

    /// <summary>
    /// The kinds of source a caller may name in a command's provenance (spec provenance-and-activity-log section 1): the
    /// record entities and the modules' source kinds, ordinal; the enum of the envelope's source kind.
    /// </summary>
    public IReadOnlyList<string> SourceKinds => _sourceKinds;

    /// <summary>Each lookup's entity and filters, in registration order (the UI metadata's <c>lookups</c>, the OpenAPI lookup description).</summary>
    internal IReadOnlyList<(string Entity, IReadOnlyList<string> Filters)> LookupFilters =>
        _lookups is null
            ? []
            : [.. JsonNode.Parse(_lookups)!.AsArray().Select(l => (
                l!["entity"]!.GetValue<string>(),
                (IReadOnlyList<string>)[.. l["filters"]!.AsArray().Select(f => f!.GetValue<string>())]))];

    /// <summary>
    /// The declared endpoints' OpenAPI operations and record schemas (<c>{ "paths": ..., "schemas": ... }</c>, compact
    /// JSON), or null when no module declares one.
    /// </summary>
    internal string? EndpointsJson => _endpoints?.Json;

    /// <summary>The decision rules (docs/specs/rule-bindings.md decision 17, RBE7): <c>{ "rules": [...], "schemas": {...} }</c>, compact JSON.</summary>
    internal string RulesJson => _rules;

    /// <summary>The derived policy facts (docs/specs/policy-order-totals.md decision 1): <c>{ "policyFacts": [...], "schemas": {...} }</c>, compact JSON.</summary>
    internal string FactsJson => _facts;

    /// <summary>The MCP read tools of the agent-readable declared endpoints, in catalog order (spec generated-module-routes GR6–GR8).</summary>
    internal IReadOnlyList<EndpointTool> EndpointTools => _endpoints?.Tools ?? [];

    /// <summary>The scope a declared endpoint's route operation needs, as <see cref="WithCommandScopes"/> learned it; null when unknown.</summary>
    /// <param name="operation">The route operation, e.g. <c>reporting.read</c>.</param>
    internal string? OperationScope(string operation) => _scopes.GetValueOrDefault(operation);

    /// <summary>Generates the contracts of every command and event in <paramref name="catalog"/>.</summary>
    /// <param name="catalog">The installed modules.</param>
    /// <exception cref="ContractGenerationException">Two contracts map to one tool name, a tool name is too long, or metadata is misused.</exception>
    public static ContractSet Generate(ModuleCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        var problems = new List<string>();
        var nestedMoney = new NestedMoney();
        var clrCommands = catalog.Commands
            .Concat(catalog.SurfacedKernelCommands)
            .Select(c => new CommandContract(
                c.Value,
                ModuleOf(c.Key, c.Value, catalog),
                c.Key,
                SchemaGenerator.TypeLabels(c.Key),
                SchemaGenerator.TypeHints(c.Key),
                Root(CommandUiHints.Apply(ServerFilledMembers.Strip(SchemaGenerator.Generate(c.Key, problems), c.Key, c.Value, problems), c.Key, nestedMoney, problems), c.Key, c.Value, ModuleOf(c.Key, c.Value, catalog), catalog.FeatureOf(c.Key)),
                catalog.FeatureOf(c.Key)));
        var partnerCommands = catalog.PartnerCommands
            .Select(c => new CommandContract(
                c.Name,
                c.Module,
                typeof(PartnerCommand),
                c.Labels,
                c.Hints,
                PartnerContractSchema.CommandSchema(c),
                requiresReason: c.RequiresReason));
        var commands = clrCommands
            .Concat(partnerCommands)
            .OrderBy(c => c.Name, StringComparer.Ordinal)
            .ToArray();
        nestedMoney.Report(problems);

        // The envelope member is reserved, as commandId is (spec provenance-and-activity-log PV3).
        foreach (var command in commands.Where(c => c.CommandType != typeof(PartnerCommand) && ReservesProvenance(c.CommandType)))
        {
            problems.Add($"Command '{command.Name}' has a member named '{ProvenanceEnvelope.Member}', which every request reserves for its provenance; rename the member.");
        }

        var clrEvents = catalog.Events
            .Select(e => new EventContract(
                e.Value,
                ModuleOf(e.Key, e.Value, catalog),
                e.Key,
                SchemaGenerator.TypeLabels(e.Key),
                SchemaGenerator.TypeHints(e.Key),
                Root(SchemaGenerator.Generate(e.Key, problems), e.Key, e.Value, ModuleOf(e.Key, e.Value, catalog))));
        var partnerEvents = catalog.PartnerEvents
            .Select(e => new EventContract(
                e.Name,
                e.Module,
                typeof(PartnerEvent),
                e.Labels,
                e.Hints,
                PartnerContractSchema.EventSchema(e)));
        var events = clrEvents
            .Concat(partnerEvents)
            .OrderBy(e => e.Name, StringComparer.Ordinal)
            .ToArray();

        foreach (var command in commands.Where(c => c.ToolName.Length > McpToolSchema.MaxToolNameLength || !ToolNamePattern().IsMatch(c.ToolName)))
        {
            problems.Add(FormattableString.Invariant(
                $"Command '{command.Name}' has the tool name '{command.ToolName}'; tool names must be at most {McpToolSchema.MaxToolNameLength} characters of a-z, 0-9 and '_'."));
        }

        foreach (var clash in commands.GroupBy(c => c.ToolName, StringComparer.Ordinal).Where(g => g.Count() > 1))
        {
            problems.Add($"Commands {string.Join(" and ", clash.Select(c => $"'{c.Name}'"))} map to the same tool name '{clash.Key}'; rename one contract.");
        }

        // The fixed and generic read tools have no module prefix, so a command tool can never take their names (spec
        // mcp-parity decision 10); checked all the same.
        foreach (var command in commands.Where(c => ReadTools.FixedToolNames.Contains(c.ToolName)))
        {
            problems.Add($"Command '{command.Name}' has the tool name '{command.ToolName}', which is a fixed or generic read tool's; rename the contract.");
        }

        var queries = ReadMetadata.Queries(catalog, problems);
        var records = ReadMetadata.Records(catalog, problems);
        var lookups = ReadMetadata.Lookups(catalog);
        var texts = MessageCatalog.Build(CodeAssemblies(catalog), problems);
        texts["commands"] = MessageCatalog.Labels(NamedOnly(catalog, commands));
        texts["events"] = MessageCatalog.Labels(LabelsOf(catalog.KernelEvents));
        texts["records"] = MessageCatalog.Labels(LabelsOf(NamedRecords(catalog)));
        var messages = texts.ToJsonString();
        var rules = RuleContracts.Build(catalog, problems);
        var facts = PolicyFactsContracts.Build(catalog, problems);
        if (problems.Count > 0)
        {
            throw new ContractGenerationException(problems);
        }

        var sourceKinds = ProvenanceEnvelope.Kinds(catalog);

        // Read metadata only when a module registers reads, so contracts without any keep their shape.
        var queriesJson = queries.Count > 0 ? queries.ToJsonString() : null;
        var recordsJson = records.Count > 0 ? records.ToJsonString() : null;
        var lookupsJson = lookups.Count > 0 ? lookups.ToJsonString() : null;

        // Declared endpoints are checked against the generic surface as it is generated (its paths and operation ids)
        // and against every command's tool name, so the two cannot drift apart (spec Q37, open question 31).
        DeclaredEndpoints? endpoints = null;
        if (catalog.Endpoints.Count > 0)
        {
            var generic = OpenApiDocument.Build(new ContractSet(commands, events, "", queriesJson, recordsJson, lookupsJson, messages, null, sourceKinds: sourceKinds));
            endpoints = EndpointOperations.Build(catalog.Endpoints, generic, commands.Select(c => c.ToolName), problems);
            if (problems.Count > 0)
            {
                throw new ContractGenerationException(problems);
            }
        }

        return new ContractSet(
            commands,
            events,
            Fingerprint(commands, events, queriesJson, recordsJson, lookupsJson, messages, endpoints, sourceKinds, rules, facts),
            queriesJson,
            recordsJson,
            lookupsJson,
            messages,
            endpoints,
            sourceKinds: sourceKinds,
            rules: rules,
            facts: facts);
    }

    /// <summary>
    /// The commands no surface offers but a person meets by name (#1022): the internal ones and the kernel's that no module
    /// offers. A record's history, an approval and a notice name them, so the UI metadata has their labels
    /// (<c>messages.commands</c>; the kernel's events are in <c>messages.events</c>) and nothing else of them. A preview
    /// feature's command is left out, as it is from the command options of a list.
    /// </summary>
    private static IEnumerable<KeyValuePair<Type, string>> NamedCommands(ModuleCatalog catalog)
    {
        var surfaced = catalog.SurfacedKernelCommands;
        return catalog.Commands.Concat(catalog.KernelCommands)
            .Where(c => InternalCommandAttribute.IsOn(c.Key) || (catalog.ModuleOf(c.Key) is null && !surfaced.ContainsKey(c.Key)))
            .Where(c => catalog.FeatureOf(c.Key) is null);
    }

    /// <summary>
    /// The record categories that are no kind of record of their own (#1027), so <c>records</c> does not describe them, but an
    /// approval names: company settings, indexes, internal rows. Only those whose state type says what it is called.
    /// </summary>
    private static IEnumerable<KeyValuePair<Type, string>> NamedRecords(ModuleCatalog catalog)
    {
        var described = catalog.RecordReads.Select(r => r.Category).ToHashSet(StringComparer.Ordinal);
        return catalog.Records
            .Where(r => !described.Contains(r.Key) && Attribute.IsDefined(r.Value, typeof(LabelAttribute), inherit: false))
            .Select(r => KeyValuePair.Create(r.Value, r.Key));
    }

    /// <summary>The labels of <see cref="NamedCommands"/>, and of what a person approves and the operation that is the right to it.</summary>
    private static Dictionary<string, IReadOnlyDictionary<string, string>> NamedOnly(ModuleCatalog catalog, IEnumerable<CommandContract> commands)
    {
        var labels = ApproverLabels(commands, catalog.Endpoints);
        foreach (var (name, said) in LabelsOf(NamedCommands(catalog)))
        {
            labels.TryAdd(name, said);
        }

        return labels;
    }

    private static Dictionary<string, IReadOnlyDictionary<string, string>> LabelsOf(IEnumerable<KeyValuePair<Type, string>> contracts) =>
        contracts.ToDictionary(c => c.Value, c => SchemaGenerator.TypeLabels(c.Key), StringComparer.Ordinal);

    /// <summary>
    /// A tenant's view of these contracts, for an <see cref="ITenantContractOverlay"/>: each command whose
    /// <paramref name="schemaFor"/> returns a schema gets that schema (e.g. the static one plus the tenant's
    /// custom fields), every other command and event is kept. The result is used for the tool list, the UI
    /// metadata and for reading commands, so all of them see the same contract.
    /// </summary>
    /// <param name="tenantVersion">The tenant's schema version; appended to <see cref="Version"/>.</param>
    /// <param name="schemaFor">The new full schema of a command, or null to keep it.</param>
    public ContractSet WithCommandSchemas(string tenantVersion, Func<CommandContract, JsonObject?> schemaFor)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(tenantVersion);
        ArgumentNullException.ThrowIfNull(schemaFor);
        var commands = Commands
            .Select(c => schemaFor(c) is { } schema
                ? new CommandContract(c.Name, c.Module, c.CommandType, c.Labels, c.Hints, schema, c.Feature, c.RequiresReason)
                : c)
            .ToArray();
        return new ContractSet(commands, Events, Version + "+" + tenantVersion, _queries, _records, _lookups, _messages, _endpoints, _scopes, _scopeLabels, _tenant, _sourceKinds, _rules, _facts);
    }

    /// <summary>
    /// A tenant's view of these contracts by its preview features (spec <c>docs/specs/slice-4/feature-flags.md</c>,
    /// FF26-FF29): the commands whose feature is not in <paramref name="enabledFeatures"/> are left out (of the command
    /// list, <see cref="FindCommand"/>, the MCP tools and the UI metadata); every event is kept. The UI metadata gains
    /// the tenant's <c>features</c> (sorted) and <c>releaseRing</c>. A view that hides a command has its own
    /// <see cref="Version"/>, the same for every tenant with the same hidden commands.
    /// </summary>
    /// <param name="enabledFeatures">The tenant's enabled feature names.</param>
    /// <param name="ring">The tenant's release ring.</param>
    public ContractSet ForTenant(IReadOnlyCollection<string> enabledFeatures, ReleaseRing ring)
    {
        ArgumentNullException.ThrowIfNull(enabledFeatures);
        var enabled = FeatureFlags.Normalize(enabledFeatures);
        var on = enabled.ToHashSet(StringComparer.Ordinal);
        var hidden = Commands.Where(c => c.Feature is { } f && !on.Contains(f)).Select(c => c.Name).ToArray();
        var commands = hidden.Length == 0 ? Commands : [.. Commands.Where(c => c.Feature is null || on.Contains(c.Feature))];

        // Open question 8: the global version plus a suffix of the hidden commands, so tenants with the same set share it.
        var version = hidden.Length == 0
            ? Version
            : Version + "~" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join(' ', hidden.Order(StringComparer.Ordinal)))))[..16];
        return new ContractSet(commands, Events, version, _queries, _records, _lookups, _messages, _endpoints, _scopes, _scopeLabels, new TenantFeatures(enabled, ring), _sourceKinds, _rules, _facts);
    }

    /// <summary>
    /// These contracts without the source kind <paramref name="kind"/> (e.g. <c>demo</c> on a server that takes no demo
    /// data, docs/specs/demo-data.md 1.3): left out of the provenance envelope's enum everywhere it is generated. The
    /// view has its own <see cref="Version"/> (the global one with a <c>~without-{kind}</c> suffix).
    /// </summary>
    /// <param name="kind">The source kind to leave out.</param>
    public ContractSet WithoutSourceKind(string kind) =>
        !_sourceKinds.Contains(kind, StringComparer.Ordinal)
            ? this
            : new ContractSet(Commands, Events, Version + "~without-" + kind, _queries, _records, _lookups, _messages, _endpoints, _scopes, _scopeLabels, _tenant,
                [.. _sourceKinds.Where(k => !string.Equals(k, kind, StringComparison.Ordinal))], _rules, _facts);

    /// <summary>
    /// Overlays company-level record UI extensions (#553, spec <c>docs/specs/ui-extensions.md</c> UIX7) onto the
    /// generated <c>records</c> metadata: adds actions, related lists, named sections, field order and hidden fields
    /// deterministically, updating <see cref="Version"/> with a <c>~ui:&lt;hash&gt;</c> suffix when any record changes.
    /// </summary>
    /// <param name="recordExtensions">Company-level record extensions keyed by entity name.</param>
    public ContractSet WithUiExtensions(IReadOnlyDictionary<string, RecordExtension> recordExtensions)
    {
        ArgumentNullException.ThrowIfNull(recordExtensions);
        if (recordExtensions.Count == 0 || string.IsNullOrEmpty(_records))
        {
            return this;
        }

        var records = JsonNode.Parse(_records)!.AsArray();
        var changed = false;
        foreach (var node in records.OfType<JsonObject>())
        {
            var entity = node["entity"]?.GetValue<string>();
            if (entity is null || !recordExtensions.TryGetValue(entity, out var ext) || ext is null)
            {
                continue;
            }

            var protectedFields = new HashSet<string>(StringComparer.Ordinal);
            if (node["titleField"]?.GetValue<string>() is { } tf)
            {
                protectedFields.Add(tf);
            }

            if (node["numberField"]?.GetValue<string>() is { } nf)
            {
                protectedFields.Add(nf);
            }

            if (node["statusField"]?.GetValue<string>() is { } sf)
            {
                protectedFields.Add(sf);
            }

            if ((ext.Actions?.Count ?? 0) > 0)
            {
                var actions = node["actions"] as JsonArray ?? new JsonArray();
                var existing = actions.OfType<JsonObject>()
                    .Select(a => a["command"] is JsonValue cv && cv.TryGetValue<string>(out var s) ? s : null)
                    .Where(c => !string.IsNullOrWhiteSpace(c))
                    .ToHashSet(StringComparer.Ordinal);
                foreach (var a in ext.Actions!)
                {
                    if (a is null || string.IsNullOrWhiteSpace(a.Command) || !existing.Add(a.Command))
                    {
                        continue;
                    }

                    // Fail closed for redacted/agent readers: any company-overlaid action prefilling a record field
                    // other than safe tokens ($self, $version, $today) must be personOnly (spec agent-redaction AR5).
                    var prefill = a.Prefill ?? new Dictionary<string, string>(StringComparer.Ordinal);
                    var prefillsRecordField = prefill.Values.Any(v =>
                        !string.IsNullOrWhiteSpace(v) && v is not "$self" and not "$version" and not "$today");
                    var normalized = prefillsRecordField && !a.PersonOnly ? a with { PersonOnly = true } : a;
                    actions.Add(ReadMetadata.Action(normalized));
                    changed = true;
                }

                node["actions"] = actions;
            }

            if ((ext.Related?.Count ?? 0) > 0)
            {
                var related = node["related"] as JsonArray ?? new JsonArray();
                var existing = related.OfType<JsonObject>()
                    .Select(r => r["id"] is JsonValue iv && iv.TryGetValue<string>(out var s) ? s : null)
                    .Where(id => !string.IsNullOrWhiteSpace(id))
                    .ToHashSet(StringComparer.Ordinal);
                foreach (var r in ext.Related!)
                {
                    if (r is null || string.IsNullOrWhiteSpace(r.Id) || string.IsNullOrWhiteSpace(r.Query) || string.IsNullOrWhiteSpace(r.Filter)
                        || r.Labels is null || !existing.Add(r.Id))
                    {
                        continue;
                    }

                    var relObj = new JsonObject
                    {
                        ["id"] = r.Id,
                        ["label"] = SortedMap(r.Labels),
                        ["query"] = r.Query,
                        ["filter"] = r.Filter,
                    };
                    if (r.Columns is not null)
                    {
                        relObj["columns"] = new JsonArray(r.Columns.Select(c => (JsonNode)c).ToArray());
                    }

                    related.Add(relObj);
                    changed = true;
                }

                node["related"] = related;
            }

            if ((ext.Sections?.Count ?? 0) > 0)
            {
                var sections = node["sections"] as JsonArray ?? new JsonArray();
                var existing = sections.OfType<JsonObject>()
                    .Select(s => s["id"] is JsonValue iv && iv.TryGetValue<string>(out var id) ? id : null)
                    .Where(id => !string.IsNullOrWhiteSpace(id))
                    .ToHashSet(StringComparer.Ordinal);
                var items = sections.OfType<JsonObject>()
                    .Select((o, idx) => (Obj: o.DeepClone().AsObject(), Order: o["order"] is JsonValue ov && ov.TryGetValue<int>(out var ord) ? ord : idx * 10, Index: idx))
                    .ToList();
                var nextIdx = items.Count;
                foreach (var s in ext.Sections!)
                {
                    if (s is null || string.IsNullOrWhiteSpace(s.Id) || s.Labels is null || s.Fields is null || s.Fields.Count == 0 || !existing.Add(s.Id))
                    {
                        continue;
                    }

                    var secObj = new JsonObject
                    {
                        ["id"] = s.Id,
                        ["label"] = SortedMap(s.Labels),
                        ["fields"] = new JsonArray(s.Fields.Where(f => !string.IsNullOrWhiteSpace(f)).Select(f => (JsonNode)f).ToArray()),
                        ["order"] = s.Order,
                    };
                    if (s.Collapsed)
                    {
                        secObj["collapsed"] = true;
                    }

                    items.Add((secObj, s.Order, nextIdx++));
                    changed = true;
                }

                var sorted = new JsonArray();
                foreach (var item in items.OrderBy(i => i.Order).ThenBy(i => i.Index))
                {
                    sorted.Add(item.Obj);
                }

                node["sections"] = sorted;
            }

            if ((ext.FieldOrder?.Count ?? 0) > 0)
            {
                var existingOrder = (node["fieldOrder"] as JsonArray)?
                    .Select(x => x is JsonValue v && v.TryGetValue<string>(out var s) ? s : null)
                    .Where(x => !string.IsNullOrWhiteSpace(x))
                    .Cast<string>()
                    .ToList() ?? [];
                // Company-level FieldOrder takes priority ahead of module-level FieldOrder, while preserving remaining fields.
                var nextOrder = ext.FieldOrder!
                    .Where(f => !string.IsNullOrWhiteSpace(f))
                    .Concat(existingOrder)
                    .Distinct(StringComparer.Ordinal)
                    .ToList();
                if (!nextOrder.SequenceEqual(existingOrder, StringComparer.Ordinal))
                {
                    node["fieldOrder"] = new JsonArray(nextOrder.Select(f => (JsonNode)f).ToArray());
                    changed = true;
                }
            }

            if ((ext.HiddenFields?.Count ?? 0) > 0)
            {
                var currentHidden = (node["hiddenFields"] as JsonArray)?
                    .Select(x => x is JsonValue v && v.TryGetValue<string>(out var s) ? s : null)
                    .Where(x => !string.IsNullOrWhiteSpace(x))
                    .Cast<string>()
                    .ToList() ?? [];
                foreach (var f in ext.HiddenFields!)
                {
                    if (!string.IsNullOrWhiteSpace(f) && !protectedFields.Contains(f) && !currentHidden.Contains(f, StringComparer.Ordinal))
                    {
                        currentHidden.Add(f);
                        changed = true;
                    }
                }

                if (currentHidden.Count > 0)
                {
                    node["hiddenFields"] = new JsonArray(currentHidden.Select(f => (JsonNode)f).ToArray());
                }
            }
        }

        if (!changed)
        {
            return this;
        }

        var updatedRecords = records.ToJsonString();
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(updatedRecords)))[..16];
        return new ContractSet(Commands, Events, Version + "~ui:" + hash, _queries, updatedRecords, _lookups, _messages, _endpoints, _scopes, _scopeLabels, _tenant, _sourceKinds, _rules, _facts);

        static JsonObject SortedMap(IReadOnlyDictionary<string, string> map)
        {
            var obj = new JsonObject();
            foreach (var (k, v) in map.OrderBy(kv => kv.Key, StringComparer.Ordinal))
            {
                obj[k] = v;
            }

            return obj;
        }
    }

    /// <summary>The tenant's enabled features and release ring, for the UI metadata of a tenant's view.</summary>
    private sealed record TenantFeatures(IReadOnlyList<string> Enabled, ReleaseRing Ring);

    /// <summary>
    /// A company's view of these contracts (spec <c>docs/specs/slice-4/custom-fields.md</c> CF48-CF53): every command
    /// with a custom field slot for an entity of <paramref name="fieldSets"/> gets the static schema with that entity's
    /// active fields merged into its <c>custom</c> object (typed, labelled, in placement order; required ones listed on
    /// full slots), so the UI metadata, the MCP tool schemas and the company's OpenAPI document all show them. Removed
    /// fields are left out. <see cref="Version"/> gets a suffix that changes whenever a field set changes; with no
    /// active field at all the contracts are returned unchanged. Pure: the same sets give the same contracts.
    /// </summary>
    /// <param name="fieldSets">The company's field sets, one per entity.</param>
    public ContractSet WithCustomFields(IReadOnlyCollection<CustomFieldSet> fieldSets)
    {
        ArgumentNullException.ThrowIfNull(fieldSets);
        var active = CustomFieldContracts.Active(fieldSets);
        return CustomFieldContracts.VersionOf(active) is { } version
            ? WithCommandSchemas(version, c => CustomFieldContracts.Merge(c, active))
            : this;
    }

    /// <summary>
    /// These contracts with the scope each command needs, as the server authorizes it (e.g. the identity
    /// module's scope catalog), so the UI metadata can say which commands a user may run (#221). The scope
    /// is not part of the schema, so <see cref="Version"/> is unchanged. Commands for which
    /// <paramref name="scopeFor"/> returns null carry no scope in the metadata.
    /// </summary>
    /// <param name="scopeFor">The scope of a command's contract name, or null.</param>
    /// <param name="scopeLabels">
    /// What each scope allows, in words a person understands, by language (e.g. <c>setup.admin</c> → Company setup),
    /// for the <c>messages.scopes</c> of the UI metadata, so a missing permission is named in plain words (spec
    /// <c>docs/specs/explain-palette-et.md</c> decision 11); null for none.
    /// </param>
    public ContractSet WithCommandScopes(Func<string, string?> scopeFor, IReadOnlyDictionary<string, IReadOnlyDictionary<string, string>>? scopeLabels = null)
    {
        ArgumentNullException.ThrowIfNull(scopeFor);
        var scopes = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var command in Commands)
        {
            if (scopeFor(command.Name) is { Length: > 0 } scope)
            {
                scopes[command.Name] = scope;
            }
        }

        // Declared endpoints are authorized by their route operation, which the same catalog scopes (x-scope).
        foreach (var operation in _endpoints?.Operations ?? [])
        {
            if (scopeFor(operation) is { Length: > 0 } scope)
            {
                scopes[operation] = scope;
            }
        }

        return new ContractSet(Commands, Events, Version, _queries, _records, _lookups, _messages, _endpoints, scopes, scopeLabels ?? _scopeLabels, _tenant, _sourceKinds, _rules, _facts);
    }

    /// <summary>The command with this contract name or tool name, or null.</summary>
    /// <param name="nameOrToolName">A contract name (<c>toy.deposit</c>) or tool name (<c>toy_deposit</c>).</param>
    public CommandContract? FindCommand(string nameOrToolName) =>
        nameOrToolName is null ? null : _byName.GetValueOrDefault(nameOrToolName);

    /// <summary>The OpenAPI 3.1 document of the REST surface (internal commands left out: REST refuses them); a fresh copy.</summary>
    public JsonObject ToOpenApi() => OpenApiDocument.Build(this);

    /// <summary>
    /// Every MCP tool (<c>{ "tools": [...] }</c>): one per command but the internal ones, then simulate and explain, then
    /// the read tools of the agent-readable declared endpoints in catalog order; a fresh copy.
    /// </summary>
    public JsonObject ToMcpTools() => new()
    {
        ["tools"] = new JsonArray(McpTools.All([.. Commands.Where(c => !c.Internal)], _sourceKinds)
            .Concat(EndpointTools.Select(t => t.Definition))
            .Concat(ReadTools.All(this))
            .Select(t => (JsonNode)t.ToJson())
            .ToArray()),
    };

    /// <summary>Names already parsed from a metadata list (the same string is shared by every view of one generation).</summary>
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<string, IReadOnlyList<string>> ParsedNames = [];

    /// <summary>The searchable entities already parsed from a record list.</summary>
    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<string, IReadOnlyList<string>> SearchableNames = [];

    /// <summary>
    /// The names a generic read tool's target takes (spec mcp-parity decision 2), in the UI metadata's order: the queries'
    /// names, the records' or the lookups' entities; empty when there are none.
    /// </summary>
    /// <param name="target">What the target names.</param>
    internal IReadOnlyList<string> ReadNames(ReadTarget target)
    {
        var (json, key) = target switch
        {
            ReadTarget.Query => (_queries, "name"),
            ReadTarget.Record => (_records, "entity"),
            ReadTarget.Lookup => (_lookups, "entity"),
            _ => (null, ""),
        };
        return json is null
            ? []
            : ParsedNames.GetValue(json, j => [.. JsonNode.Parse(j)!.AsArray().Select(e => e?[key]?.GetValue<string>()).OfType<string>().Distinct(StringComparer.Ordinal)]);
    }

    /// <summary>The entities of the records the global search finds (<c>searchable</c>), in the UI metadata's order.</summary>
    internal IReadOnlyList<string> SearchableRecords => _records is null
        ? []
        : SearchableNames.GetValue(_records, j => [.. JsonNode.Parse(j)!.AsArray().Where(r => r?["searchable"]?.GetValue<bool>() == true).Select(r => r!["entity"]!.GetValue<string>())]);

    /// <summary>
    /// The read part of the UI metadata (<c>queries</c>, <c>records</c>, <c>lookups</c>, each an empty list when there are
    /// none), exactly as <see cref="ToUiMetadata"/> has it; <c>describe_read</c> answers one entry of it (spec mcp-parity
    /// decision 3). A fresh copy.
    /// </summary>
    internal JsonObject ToReadMetadata() => new()
    {
        ["queries"] = _queries is null ? new JsonArray() : JsonNode.Parse(_queries),
        ["records"] = _records is null ? new JsonArray() : JsonNode.Parse(_records),
        ["lookups"] = _lookups is null ? new JsonArray() : JsonNode.Parse(_lookups),
    };

    /// <summary>The UI metadata: labels, hints, fields and schemas of every command (but the internal ones) and event; a fresh copy.</summary>
    public JsonObject ToUiMetadata()
    {
        var languages = Commands.SelectMany(c => c.Labels.Keys.Concat(c.Hints.Keys).Concat(c.Fields.SelectMany(f => f.Labels.Keys.Concat(f.Hints.Keys))))
            .Concat(Events.SelectMany(e => e.Labels.Keys.Concat(e.Hints.Keys)))
            .Append(DefaultLanguage)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(l => l == DefaultLanguage ? 0 : 1)
            .ThenBy(l => l, StringComparer.Ordinal);
        var metadata = new JsonObject
        {
            ["version"] = Version,
            ["languages"] = new JsonArray(languages.Select(l => (JsonNode)l).ToArray()),
            ["commands"] = new JsonArray(Commands.Where(c => !c.Internal).Select(c => (JsonNode)WithPartner(c.CommandType, new JsonObject
            {
                ["name"] = c.Name,
                ["module"] = c.Module,
                ["tool"] = c.ToolName,
                ["labels"] = SchemaGenerator.ToJson(c.Labels),
                ["hints"] = SchemaGenerator.ToJson(c.Hints),
                ["schema"] = c.Schema(),
                ["fields"] = new JsonArray(c.Fields.Select(f => (JsonNode)f.ToJson()).ToArray()),
            })).Select(WithFeature).Select(WithGroups).Select(WithScopes).Select(WithKeywords).Select(WithReason).Select(WithPersonOnly).ToArray()),
            ["events"] = new JsonArray(Events.Select(e => (JsonNode)WithPartner(e.EventType, new JsonObject
            {
                ["name"] = e.Name,
                ["module"] = e.Module,
                ["labels"] = SchemaGenerator.ToJson(e.Labels),
                ["hints"] = SchemaGenerator.ToJson(e.Hints),
                ["schema"] = e.Schema(),
            })).ToArray()),
        };
        metadata["rules"] = JsonNode.Parse(_rules)!["rules"]!.DeepClone();

        // Only when a module declares policy facts, so contracts without any keep their shape.
        if (!string.Equals(_facts, PolicyFactsContracts.Empty, StringComparison.Ordinal))
        {
            metadata["policyFacts"] = JsonNode.Parse(_facts)!["policyFacts"]!.DeepClone();
        }
        if (_queries is not null)
        {
            metadata["queries"] = JsonNode.Parse(_queries);
        }

        if (_records is not null)
        {
            metadata["records"] = JsonNode.Parse(_records);
        }

        if (_lookups is not null)
        {
            metadata["lookups"] = JsonNode.Parse(_lookups);
        }

        var messages = JsonNode.Parse(_messages)!.AsObject();
        messages["scopes"] = MessageCatalog.Labels(_scopeLabels);
        metadata["messages"] = messages;
        if (_tenant is { } tenant)
        {
            // Only a tenant's view names features and a ring; the global metadata belongs to no tenant (FF25).
            metadata["features"] = new JsonArray(tenant.Enabled.Select(f => (JsonNode)f).ToArray());
            metadata["releaseRing"] = JsonNamingPolicy.KebabCaseLower.ConvertName(tenant.Ring.ToString());
        }

        // The plan limit (docs/specs/operations-web.md OW58, OW59): the default here; GET /contracts states the running
        // kernel's own number in its place.
        metadata["limits"] = new JsonObject { ["planMaxSteps"] = CommandPlan.DefaultMaxSteps };
        return metadata;
    }

    /// <summary>
    /// Adds <c>"partner": true</c> to the UI metadata of a command or an event that a partner module declares (spec
    /// approval-review-card RVA9): its labels are that module's words, which a client may say but not lend to the product's own.
    /// </summary>
    private static JsonObject WithPartner(Type type, JsonObject contract)
    {
        if (type == typeof(PartnerCommand) || type == typeof(PartnerEvent))
        {
            contract["partner"] = true;
        }

        return contract;
    }

    /// <summary>Adds <c>"feature"</c> to a command's UI metadata when it belongs to a preview feature.</summary>
    private JsonNode WithFeature(JsonNode command)
    {
        if (FindCommand((string)command["name"]!)?.Feature is { } feature)
        {
            command["feature"] = feature;
        }

        return command;
    }

    /// <summary>
    /// Adds <c>"requiresReason": true</c> to a command marked <see cref="RequiresReasonAttribute"/>, and <c>"reasonField"</c>
    /// when its own member holds the reason (spec provenance-and-activity-log PV41): its form asks for the reason.
    /// </summary>
    private JsonNode WithReason(JsonNode command)
    {
        if (FindCommand((string)command["name"]!) is { RequiresReason: true } contract)
        {
            command["requiresReason"] = true;
            if (contract.CommandType != typeof(PartnerCommand) && ReasonRules.ReasonMemberField(contract.CommandType) is { } field)
            {
                command["reasonField"] = field;
            }
        }

        return command;
    }

    /// <summary>
    /// Adds <c>"personOnly": true</c> to a command only a person signed in now may run (<see cref="RequiresSignedInPersonAttribute"/>,
    /// #813), so a client knows before it calls that an agent, a plugin or a schedule cannot run it.
    /// </summary>
    private JsonNode WithPersonOnly(JsonNode command)
    {
        if (FindCommand((string)command["name"]!) is { PersonOnly: true })
        {
            command["personOnly"] = true;
        }

        return command;
    }

    /// <summary>True when a command type has a member whose JSON name is the reserved <c>provenance</c>.</summary>
    private static bool ReservesProvenance(Type type) =>
        type.GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance).Any(p =>
            string.Equals(
                p.GetCustomAttributes(typeof(System.Text.Json.Serialization.JsonPropertyNameAttribute), inherit: true)
                    .OfType<System.Text.Json.Serialization.JsonPropertyNameAttribute>().FirstOrDefault()?.Name
                    ?? JsonNamingPolicy.CamelCase.ConvertName(p.Name),
                ProvenanceEnvelope.Member,
                StringComparison.Ordinal));

    /// <summary>Adds <c>"groups"</c> (the form's field groups, the schema's <c>x-groups</c>) to a command's UI metadata when it declares any.</summary>
    private static JsonNode WithGroups(JsonNode command)
    {
        if (command["schema"]?[CommandUiHints.Groups] is JsonArray groups)
        {
            command["groups"] = groups.DeepClone();
        }

        return command;
    }

    /// <summary>Adds <c>"keywords"</c> (palette words per language, from <see cref="KeywordsAttribute"/>) to a command's UI metadata.</summary>
    private JsonNode WithKeywords(JsonNode command)
    {
        var type = FindCommand((string)command["name"]!)?.CommandType;
        var keywords = type?.GetCustomAttributes(typeof(KeywordsAttribute), inherit: false).Cast<KeywordsAttribute>()
            .GroupBy(k => k.Language, StringComparer.Ordinal)
            .OrderBy(g => g.Key == DefaultLanguage ? 0 : 1)
            .ThenBy(g => g.Key, StringComparer.Ordinal)
            .ToArray() ?? [];
        if (keywords.Length > 0)
        {
            var json = new JsonObject();
            foreach (var language in keywords)
            {
                json[language.Key] = new JsonArray(language.SelectMany(k => k.Words).Select(w => (JsonNode)w).ToArray());
            }

            command["keywords"] = json;
        }

        return command;
    }

    /// <summary>The assemblies whose constants may declare error and fact codes: the kernel's, the surfaces' and every installed module's.</summary>
    internal static IEnumerable<System.Reflection.Assembly> CodeAssemblies(ModuleCatalog catalog) =>
        new[] { typeof(TypedError).Assembly, typeof(ModuleCatalog).Assembly, typeof(ContractSet).Assembly }
            .Concat(catalog.ModuleAssemblies)
            .Concat(catalog.Commands.Keys.Concat(catalog.Events.Keys).Select(t => t.Assembly))
            .Distinct();

    /// <summary>Adds <c>"scopes"</c> to a command's UI metadata when a scope is known for it.</summary>
    private JsonNode WithScopes(JsonNode command)
    {
        if (_scopes.TryGetValue((string)command["name"]!, out var scope))
        {
            command["scopes"] = new JsonArray(scope);
        }

        return command;
    }

    /// <summary>
    /// The module that registered the contract (its owner, e.g. <c>crm</c> for <c>sales.issue-quote</c>); else the
    /// longest installed module name that prefixes the contract name; else its first segment.
    /// </summary>
    private static string ModuleOf(Type type, string contractName, ModuleCatalog catalog) =>
        catalog.ModuleOf(type)
        ?? catalog.Modules.Where(m => contractName.StartsWith(m + ".", StringComparison.Ordinal)).MaxBy(m => m.Length)
        ?? contractName[..contractName.IndexOf('.', StringComparison.Ordinal)];

    /// <summary>Puts the record's own metadata at the top of its schema.</summary>
    internal static JsonObject Root(JsonObject schema, Type type, string name, string module, string? feature = null)
    {
        var labels = SchemaGenerator.TypeLabels(type);
        var hints = SchemaGenerator.TypeHints(type);
        var root = new JsonObject { ["title"] = labels[DefaultLanguage] };
        if (hints.TryGetValue(DefaultLanguage, out var description))
        {
            root["description"] = description;
        }

        root[SchemaGenerator.Contract] = name;
        root[SchemaGenerator.Module] = module;
        if (feature is not null)
        {
            root[SchemaGenerator.Feature] = feature;
        }

        var entries = schema.ToList();
        schema.Clear();
        foreach (var (key, value) in entries.Where(e => e.Key is not "title" and not "description"))
        {
            root[key] = value;
        }

        root[SchemaGenerator.Labels] = SchemaGenerator.ToJson(labels);
        if (hints.Count > 0)
        {
            root[SchemaGenerator.Hints] = SchemaGenerator.ToJson(hints);
        }

        return root;
    }

    /// <summary>
    /// What a text can name though no client can send it: the internal commands that a person approves, and the route operations
    /// that say what they are called (spec docs/specs/approval-review-card.md RVA37).
    /// </summary>
    private static Dictionary<string, IReadOnlyDictionary<string, string>> ApproverLabels(IEnumerable<CommandContract> commands, IEnumerable<RegisteredEndpoint> endpoints)
    {
        var labels = commands.Where(c => c.ApproverOperation is not null).ToDictionary(c => c.Name, c => c.Labels, StringComparer.Ordinal);
        foreach (var (_, route) in endpoints)
        {
            if (route is { Operation: { } operation, OperationLabels: { } said })
            {
                labels.TryAdd(operation, said);
            }
        }

        return labels;
    }

    private static string Fingerprint(IReadOnlyList<CommandContract> commands, IReadOnlyList<EventContract> events, string? queries, string? records, string? lookups, string messages, DeclaredEndpoints? endpoints, IReadOnlyList<string> sourceKinds, string rules, string facts)
    {
        // The wire records (results, plans, errors) are part of the contract too, as is the provenance envelope's kinds.
        var text = new StringBuilder("wire ").Append(OpenApiDocument.WireSchemasJson).Append('\n');
        text.Append("provenance ").Append(string.Join(' ', sourceKinds)).Append('\n');
        foreach (var command in commands)
        {
            text.Append("command ").Append(command.Name).Append(' ').Append(command.Schema().ToJsonString()).Append('\n');
        }

        foreach (var @event in events)
        {
            text.Append("event ").Append(@event.Name).Append(' ').Append(@event.Schema().ToJsonString()).Append('\n');
        }

        if (queries is not null)
        {
            text.Append("queries ").Append(queries).Append('\n');
        }

        if (records is not null)
        {
            text.Append("records ").Append(records).Append('\n');
        }

        if (lookups is not null)
        {
            text.Append("lookups ").Append(lookups).Append('\n');
        }

        text.Append("messages ").Append(messages).Append('\n');

        // Only when a module declares a decision rule, so contracts without any keep their version.
        if (!string.Equals(rules, RuleContracts.Empty, StringComparison.Ordinal))
        {
            text.Append("rules ").Append(rules).Append('\n');
        }

        // Only when a module declares policy facts, so contracts without any keep their version.
        if (!string.Equals(facts, PolicyFactsContracts.Empty, StringComparison.Ordinal))
        {
            text.Append("policy-facts ").Append(facts).Append('\n');
        }

        // Only when a module declares an endpoint, so contracts without any keep their version.
        if (endpoints is not null)
        {
            text.Append("endpoints ").Append(endpoints.Json).Append('\n');
            foreach (var tool in endpoints.Tools)
            {
                text.Append("endpoint-tool ").Append(tool.Definition.ToJson().ToJsonString()).Append('\n');
            }
        }

        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString()));
        return "sha256:" + Convert.ToHexStringLower(hash)[..16];
    }

    [GeneratedRegex("^[a-z0-9_]+\\z", RegexOptions.CultureInvariant)]
    private static partial Regex ToolNamePattern();
}

/// <summary>Thrown when the installed modules' records cannot be turned into contracts.</summary>
public sealed class ContractGenerationException : Exception
{
    /// <summary>Creates the exception.</summary>
    public ContractGenerationException()
    {
    }

    /// <summary>Creates the exception with a message.</summary>
    /// <param name="message">The message.</param>
    public ContractGenerationException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception with a message and an inner exception.</summary>
    /// <param name="message">The message.</param>
    /// <param name="innerException">The cause.</param>
    public ContractGenerationException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>Creates the exception listing every problem.</summary>
    /// <param name="problems">The problems.</param>
    public ContractGenerationException(IReadOnlyList<string> problems)
        : base("Contracts cannot be generated:" + Environment.NewLine + string.Join(Environment.NewLine, (problems ?? []).Select(p => " - " + p))) =>
        Problems = problems ?? [];

    /// <summary>Every problem found.</summary>
    public IReadOnlyList<string> Problems { get; } = [];
}
