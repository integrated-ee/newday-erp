namespace NewDay.Kernel;

/// <summary>
/// Partner-declared commands, events, records and hooks (#552, spec <c>docs/specs/wasm-partner-modules.md</c>).
/// Enforces namespace ownership, migration chain validity and category isolation so partner modules run through the
/// exact same kernel pipeline and contract generator as in-process .NET modules.
/// </summary>
public sealed partial class ModuleCatalog
{
    private readonly Dictionary<string, PartnerCommandRegistration> _partnerCommands = new(StringComparer.Ordinal);
    private readonly Dictionary<string, PartnerEventDefinition> _partnerEvents = new(StringComparer.Ordinal);
    private readonly Dictionary<string, PartnerRecordDefinition> _partnerRecords = new(StringComparer.Ordinal);
    private readonly HashSet<string> _partnerModules = new(StringComparer.Ordinal);

    private readonly Dictionary<string, List<Func<Command, IReadContext, Command>>> _partnerDefaulters = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<Func<Command, IReadContext, IEnumerable<TypedError>>>> _partnerValidators = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<Func<Command, IReadContext, IEnumerable<TypedError>>>> _partnerAdvisoryValidators = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<RegisteredContributor>> _partnerContributors = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<Func<Event, IReadContext, IEnumerable<Command>>>> _partnerSyncReactors = new(StringComparer.Ordinal);
    private readonly Dictionary<(string CommandName, string Field), string> _partnerDefaulterFields = new(PartnerDefaulterFieldComparer.Instance);

    /// <summary>The partner-declared commands registered on this catalog, ordered by contract name.</summary>
    public IReadOnlyList<PartnerCommandDefinition> PartnerCommands =>
        [.. _partnerCommands.Values.Select(v => v.Definition).OrderBy(d => d.Name, StringComparer.Ordinal)];

    /// <summary>The partner-declared events registered on this catalog, ordered by contract name.</summary>
    public IReadOnlyList<PartnerEventDefinition> PartnerEvents =>
        [.. _partnerEvents.Values.OrderBy(d => d.Name, StringComparer.Ordinal)];

    /// <summary>The partner-declared record categories registered on this catalog, ordered by category.</summary>
    public IReadOnlyList<PartnerRecordDefinition> PartnerRecords =>
        [.. _partnerRecords.Values.OrderBy(d => d.Category, StringComparer.Ordinal)];

    /// <summary>The owning module of <paramref name="category"/>, or null when unregistered.</summary>
    /// <param name="category">The stream or record category.</param>
    public string? CategoryOwner(string category) =>
        category is not null ? _categoryModules.GetValueOrDefault(category) : null;

    /// <summary>The owning module of partner event <paramref name="eventName"/>, or null when not a partner event.</summary>
    /// <param name="eventName">The event contract name.</param>
    public string? EventOwner(string eventName) =>
        eventName is not null && _partnerEvents.TryGetValue(eventName, out var def) ? def.Module : null;

    /// <summary>The CLR type of a registered command or <see cref="PartnerCommand"/> for a partner command; null if unknown.</summary>
    /// <param name="contractName">The command contract name.</param>
    public Type? CommandTypeOrPartner(string contractName) =>
        CommandType(contractName) ?? (IsPartnerCommand(contractName) ? typeof(PartnerCommand) : null);

    /// <summary>The CLR type of a registered event or <see cref="PartnerEvent"/> for a partner event; null if unknown.</summary>
    /// <param name="contractName">The event contract name.</param>
    public Type? EventTypeOrPartner(string contractName) =>
        EventType(contractName) ?? (IsPartnerEvent(contractName) ? typeof(PartnerEvent) : null);

    /// <summary>True when <paramref name="contractName"/> is a registered partner command marked <c>requiresReason</c>.</summary>
    /// <param name="contractName">The command contract name.</param>
    public bool PartnerRequiresReason(string contractName) =>
        contractName is not null && _partnerCommands.TryGetValue(contractName, out var reg) && reg.Definition.RequiresReason;

    /// <summary>
    /// True when <paramref name="moduleName"/> is a partner's (<see cref="IPartnerModule"/>), whatever it registered, or registered any partner
    /// command, event or record.
    /// </summary>
    /// <param name="moduleName">The module name.</param>
    public bool IsPartnerModule(string moduleName) =>
        moduleName is not null && _partnerModules.Contains(moduleName);

    /// <inheritdoc />
    public PartnerRecordDefinition? PartnerRecordOf(string category) =>
        category is not null ? _partnerRecords.GetValueOrDefault(category) : null;

    /// <inheritdoc />
    public bool IsPartnerEvent(string eventName) =>
        eventName is not null && _partnerEvents.ContainsKey(eventName);

    /// <inheritdoc />
    public bool IsPartnerCommand(string commandName) => PartnerCommandOf(commandName) is not null;

    /// <inheritdoc />
    public PartnerCommandDefinition? PartnerCommandOf(string commandName) =>
        commandName is not null ? _partnerCommands.GetValueOrDefault(commandName)?.Definition : null;

    /// <summary>The contract name of a command instance (works for both CLR commands and <see cref="PartnerCommand"/>).</summary>
    /// <param name="command">The command instance.</param>
    public string? CommandNameOf(Command command) => command switch
    {
        PartnerCommand pc => _partnerCommands.ContainsKey(pc.ContractName) ? pc.ContractName : null,
        not null => CommandName(command.GetType()),
        null => null,
    };

    /// <summary>The contract name of an event instance (works for both CLR events and <see cref="PartnerEvent"/>).</summary>
    /// <param name="event">The event instance.</param>
    public string? EventNameOf(Event @event) => @event switch
    {
        PartnerEvent pe => _partnerEvents.ContainsKey(pe.EventType) ? pe.EventType : null,
        not null => EventName(@event.GetType()),
        null => null,
    };

    internal bool TryGetPartnerHandler(string contractName, out HandlerRegistration handler)
    {
        if (contractName is not null && _partnerCommands.TryGetValue(contractName, out var reg))
        {
            handler = reg.Handler;
            return true;
        }

        handler = null!;
        return false;
    }

    internal IReadOnlyList<Func<Command, IReadContext, Command>> PartnerDefaulters(string contractName) =>
        _partnerDefaulters.TryGetValue(contractName, out var l) ? l : [];

    internal IReadOnlyList<Func<Command, IReadContext, IEnumerable<TypedError>>> PartnerValidators(string contractName) =>
        _partnerValidators.TryGetValue(contractName, out var l) ? l : [];

    internal IReadOnlyList<Func<Command, IReadContext, IEnumerable<TypedError>>> PartnerAdvisoryValidators(string contractName) =>
        _partnerAdvisoryValidators.TryGetValue(contractName, out var l) ? l : [];

    internal IReadOnlyList<RegisteredContributor> PartnerContributors(string contractName) =>
        _partnerContributors.TryGetValue(contractName, out var l) ? l : [];

    internal IReadOnlyList<Func<Event, IReadContext, IEnumerable<Command>>> PartnerSyncReactors(string eventName) =>
        _partnerSyncReactors.TryGetValue(eventName, out var l) ? l : [];

    /// <summary>True when <paramref name="contractName"/> belongs to <paramref name="moduleName"/>'s namespace (<c>{moduleName}.*</c>).</summary>
    internal static bool InModuleNamespace(string moduleName, string contractName) =>
        !string.IsNullOrWhiteSpace(moduleName)
        && !string.IsNullOrWhiteSpace(contractName)
        && contractName.StartsWith(moduleName + ".", StringComparison.Ordinal);

    private void RegisterPartnerCommand(string moduleName, PartnerCommandDefinition definition, Func<PartnerCommand, IReadContext, Decision> handler)
    {
        _partnerModules.Add(moduleName);
        if (!ContractNameAttribute.IsValid(definition.Name))
        {
            _problems.Add($"Partner command '{definition.Name}' of module '{moduleName}' must be in contract-name format.");
            return;
        }

        if (!InModuleNamespace(moduleName, definition.Name))
        {
            _problems.Add($"Partner command '{definition.Name}' must start with module namespace '{moduleName}.'.");
            return;
        }

        if (_partnerCommands.ContainsKey(definition.Name) || CommandType(definition.Name) is not null)
        {
            _problems.Add($"Contract name '{definition.Name}' is already registered by another command.");
            return;
        }

        if (definition.Labels is null || !definition.Labels.TryGetValue("en", out var en) || string.IsNullOrWhiteSpace(en))
        {
            _problems.Add($"Partner command '{definition.Name}' requires a non-blank 'en' label.");
            return;
        }

        ValidatePartnerFields(definition.Name, definition.Fields);
        _partnerCommands[definition.Name] = new PartnerCommandRegistration(
            definition with { Module = moduleName },
            new HandlerRegistration(moduleName, definition.Name, (c, r) => handler((PartnerCommand)c, r)));
    }

    private void RegisterPartnerEvent(string moduleName, PartnerEventDefinition definition)
    {
        _partnerModules.Add(moduleName);
        if (!ContractNameAttribute.IsValid(definition.Name))
        {
            _problems.Add($"Partner event '{definition.Name}' of module '{moduleName}' must be in contract-name format.");
            return;
        }

        if (!InModuleNamespace(moduleName, definition.Name))
        {
            _problems.Add($"Partner event '{definition.Name}' must start with module namespace '{moduleName}.'.");
            return;
        }

        if (definition.SchemaVersion < 1)
        {
            _problems.Add($"Partner event '{definition.Name}' schemaVersion must be at least 1.");
            return;
        }

        if (_partnerEvents.ContainsKey(definition.Name) || _eventTypes.ContainsKey(definition.Name))
        {
            _problems.Add($"Contract name '{definition.Name}' is already registered by another event.");
            return;
        }

        if (definition.Labels is null || !definition.Labels.TryGetValue("en", out var en) || string.IsNullOrWhiteSpace(en))
        {
            _problems.Add($"Partner event '{definition.Name}' requires a non-blank 'en' label.");
            return;
        }

        ValidatePartnerFields(definition.Name, definition.Fields);
        _partnerEvents[definition.Name] = definition with { Module = moduleName };
    }

    private void RegisterPartnerRecord(string moduleName, PartnerRecordDefinition definition)
    {
        _partnerModules.Add(moduleName);
        if (!ContractNameAttribute.IsValid(definition.Category))
        {
            _problems.Add($"Partner record category '{definition.Category}' of module '{moduleName}' must be in contract-name format.");
            return;
        }

        if (!InModuleNamespace(moduleName, definition.Category))
        {
            _problems.Add($"Partner record category '{definition.Category}' must start with module namespace '{moduleName}.'.");
            return;
        }

        var migrationProblems = PartnerRecordMigrator.ValidateChain(definition.Category, definition.SchemaVersion, definition.Migrations);
        if (migrationProblems.Count > 0)
        {
            _problems.AddRange(migrationProblems);
            return;
        }

        ValidatePartnerFields(definition.Category, definition.Fields);
        if (ClaimCategory(definition.Category, moduleName))
        {
            _records[definition.Category] = typeof(PartnerRecordState);
            _partnerRecords[definition.Category] = definition with { Module = moduleName };
        }
    }

    private void ValidatePartnerFields(string owner, IReadOnlyList<PartnerFieldDefinition>? fields)
    {
        _problems.AddRange(PartnerRecordDefinition.ValidateFields(owner, fields));
    }

    private void ClaimPartnerDefaulterFields(string module, string commandName, IReadOnlyList<string>? fields)
    {
        if (fields is null || fields.Count == 0)
        {
            return;
        }

        var seenInHook = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var raw in fields)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                _problems.Add($"Module '{module}' registers a defaulter on '{commandName}' with a blank field name.");
                continue;
            }

            var field = raw.Trim();
            if (!seenInHook.Add(field))
            {
                continue;
            }

            if (_partnerDefaulterFields.TryGetValue((commandName, field), out var existing))
            {
                _problems.Add($"Defaulter field conflict on '{commandName}.{field}': both '{existing}' and '{module}' claim it.");
            }
            else
            {
                _partnerDefaulterFields[(commandName, field)] = module;
            }
        }
    }

    private sealed class PartnerDefaulterFieldComparer : IEqualityComparer<(string CommandName, string Field)>
    {
        public static readonly PartnerDefaulterFieldComparer Instance = new();

        public bool Equals((string CommandName, string Field) x, (string CommandName, string Field) y) =>
            string.Equals(x.CommandName, y.CommandName, StringComparison.Ordinal)
            && string.Equals(x.Field, y.Field, StringComparison.OrdinalIgnoreCase);

        public int GetHashCode((string CommandName, string Field) obj) =>
            HashCode.Combine(
                StringComparer.Ordinal.GetHashCode(obj.CommandName),
                StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Field));
    }

    private sealed record PartnerCommandRegistration(PartnerCommandDefinition Definition, HandlerRegistration Handler);

    internal sealed record RegisteredContributor(string Module, Func<Command, Decision, IReadContext, Contribution> Contribute);
}
