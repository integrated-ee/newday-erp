namespace NewDay.Kernel;

/// <summary>
/// Named hook resolution, advisory validators, defaulter field conflict checks and <see cref="ICatalogTypeLookup"/>
/// (spec <c>docs/specs/wasm-plugin-host.md</c>, #35 and #34).
/// </summary>
public sealed partial class ModuleCatalog : ICatalogTypeLookup
{
    private readonly Dictionary<Type, List<Func<Command, IReadContext, IEnumerable<TypedError>>>> _advisoryValidators = [];
    private readonly Dictionary<(Type CommandType, string Field), string> _defaulterFields = new(DefaulterFieldComparer.Instance);
    private readonly List<PendingNamedHook> _pendingNamedHooks = [];
    private readonly List<Action<ICatalogTypeLookup>> _onCatalogBuilt = [];

    /// <inheritdoc />
    public bool HasExclusiveProvider(string slotName) =>
        slotName is not null && _slots.TryGetValue(slotName, out var slot) && slot.Mode == SlotMode.Exclusive && slot.Providers.Count > 0;

    /// <inheritdoc />
    public bool HasDefaulterFieldClaim(string commandName, string field) =>
        !string.IsNullOrWhiteSpace(commandName)
        && !string.IsNullOrWhiteSpace(field)
        && CommandType(commandName) is { } cmdType
        && _defaulterFields.ContainsKey((cmdType, field.Trim()));

    /// <inheritdoc />
    public (SlotMode Mode, Type RequestType, Type ResultType)? SlotTypes(string slotName) =>
        slotName is not null && _slots.TryGetValue(slotName, out var slot)
            ? (slot.Mode, slot.RequestType, slot.ResultType)
            : null;

    internal IReadOnlyList<Func<Command, IReadContext, IEnumerable<TypedError>>> AdvisoryValidators(Type commandType) =>
        _advisoryValidators.TryGetValue(commandType, out var list) ? list : [];

    /// <summary>Claims <paramref name="fields"/> on <paramref name="commandType"/> for <paramref name="module"/>; duplicate claims are startup/install conflicts.</summary>
    private void ClaimDefaulterFields(string module, Type commandType, string commandName, IReadOnlyList<string>? fields)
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

            if (_defaulterFields.TryGetValue((commandType, field), out var existing))
            {
                _problems.Add($"Defaulter field conflict on '{commandName}.{field}': both '{existing}' and '{module}' claim it.");
            }
            else
            {
                _defaulterFields[(commandType, field)] = module;
            }
        }
    }

    /// <summary>Resolves every by-name hook registered by dynamic/Wasm modules against the catalog's registered commands, events and slots.</summary>
    private void ResolveNamedHooks()
    {
        foreach (var hook in _pendingNamedHooks)
        {
            switch (hook)
            {
                case PendingValidator v:
                    if (CommandType(v.CommandName) is not { } vcType)
                    {
                        _problems.Add($"Module '{v.Module}' registers a validator for unknown command '{v.CommandName}'.");
                    }
                    else
                    {
                        var target = v.Mode == ValidatorMode.Advisory ? _advisoryValidators : _validators;
                        AddEntry(target, vcType, v.Validator);
                        HookCommand(v.Module, "validator", vcType);
                    }

                    break;

                case PendingDefaulter d:
                    if (CommandType(d.CommandName) is not { } dcType)
                    {
                        _problems.Add($"Module '{d.Module}' registers a defaulter for unknown command '{d.CommandName}'.");
                    }
                    else
                    {
                        ClaimDefaulterFields(d.Module, dcType, d.CommandName, d.Fields);
                        AddEntry(_defaulters, dcType, d.Defaulter);
                        HookCommand(d.Module, "defaulter", dcType);
                    }

                    break;

                case PendingContributor c:
                    if (CommandType(c.CommandName) is not { } ccType)
                    {
                        _problems.Add($"Module '{c.Module}' registers a contributor for unknown command '{c.CommandName}'.");
                    }
                    else
                    {
                        AddEntry(_contributors, ccType, c.Contributor);
                        HookCommand(c.Module, "contributor", ccType);
                    }

                    break;

                case PendingProvider p:
                    ResolveNamedProvider(p);
                    break;

                case PendingRuleProvider r:
                    ResolveNamedRuleProvider(r);
                    break;

                case PendingSyncReactor s:
                    if (EventType(s.EventName) is not { } evType)
                    {
                        _problems.Add($"Module '{s.Module}' registers a sync reactor for unknown event '{s.EventName}'.");
                    }
                    else
                    {
                        AddEntry(_syncReactors, evType, s.Reactor);
                        HookEvent(s.Module, "reactor", evType);
                    }

                    break;
            }
        }
    }

    private void ResolveNamedProvider(PendingProvider p)
    {
        if (!_slots.TryGetValue(p.SlotName, out var slot))
        {
            _problems.Add($"Module '{p.Module}' registers a provider for undeclared slot '{p.SlotName}'.");
            return;
        }

        if (slot.Mode != p.Mode)
        {
            _problems.Add($"Module '{p.Module}' registered a {p.Mode} provider for {slot.Mode} slot '{p.SlotName}'.");
            return;
        }

        if (p.Mode == SlotMode.Exclusive && slot.Providers.Count > 0)
        {
            _problems.Add($"Exclusive slot '{p.SlotName}' has more than one provider (second from module '{p.Module}').");
            return;
        }

        var adapterType = (p.Mode == SlotMode.Exclusive ? typeof(UntypedExclusiveProvider<,>) : typeof(UntypedChainedProvider<,>))
            .MakeGenericType(slot.RequestType, slot.ResultType);
        var adapter = Activator.CreateInstance(adapterType, p.Provider)!;
        slot.Providers.Add(adapter);
        slot.ProviderModules.Add(p.Module);
        _hooks.Add((p.Module, $"a provider of slot '{p.SlotName}', which other modules' commands call", () => false));
    }

    private void ResolveNamedRuleProvider(PendingRuleProvider r)
    {
        if (!_slots.TryGetValue(r.SlotName, out var slot))
        {
            _problems.Add($"Module '{r.Module}' registers rule provider '{r.Definition.Name}' for undeclared slot '{r.SlotName}'.");
            return;
        }

        if (slot.Mode != SlotMode.Chained)
        {
            _problems.Add($"Module '{r.Module}' registers rule provider '{r.Definition.Name}' on slot '{r.SlotName}', which is exclusive; only a chained slot can be a decision rule.");
            return;
        }

        if (string.Equals(r.Definition.Name, RuleBindings.BuiltIn, StringComparison.Ordinal) || !ContractNameAttribute.IsValid(r.Definition.Name))
        {
            _problems.Add($"Module '{r.Module}' registers rule provider '{r.Definition.Name}' on slot '{r.SlotName}': a provider name looks like a contract name (e.g. 'acme.cheapest-vendor') and is never '{RuleBindings.BuiltIn}'.");
            return;
        }

        if (slot.Named.FirstOrDefault(n => string.Equals(n.Definition.Name, r.Definition.Name, StringComparison.Ordinal)) is { Module: { } other })
        {
            _problems.Add($"Module '{r.Module}' registers rule provider '{r.Definition.Name}' on slot '{r.SlotName}', which module '{other}' already registers there.");
            return;
        }

        if (!HasEnglish(r.Definition.Title))
        {
            _problems.Add($"Module '{r.Module}' registers rule provider '{r.Definition.Name}' on slot '{r.SlotName}' without a non-blank 'en' title.");
        }

        var adapterType = typeof(UntypedChainedProvider<,>).MakeGenericType(slot.RequestType, slot.ResultType);
        var adapter = Activator.CreateInstance(adapterType, r.Provider)!;
        slot.Named.Add((r.Module, r.Definition, adapter));
        _hooks.Add((r.Module, $"rule provider '{r.Definition.Name}' on slot '{r.SlotName}', which other modules' commands call", () => false));
    }

    private void NotifyCatalogBuilt()
    {
        foreach (var callback in _onCatalogBuilt)
        {
            callback(this);
        }
    }

    private static void AddEntry<TKey, T>(Dictionary<TKey, List<T>> map, TKey key, T value)
        where TKey : notnull
    {
        if (!map.TryGetValue(key, out var list))
        {
            map[key] = list = [];
        }

        list.Add(value);
    }

    private sealed class DefaulterFieldComparer : IEqualityComparer<(Type CommandType, string Field)>
    {
        public static DefaulterFieldComparer Instance { get; } = new();

        public bool Equals((Type CommandType, string Field) x, (Type CommandType, string Field) y) =>
            x.CommandType == y.CommandType && string.Equals(x.Field, y.Field, StringComparison.OrdinalIgnoreCase);

        public int GetHashCode((Type CommandType, string Field) obj) =>
            HashCode.Combine(obj.CommandType, StringComparer.OrdinalIgnoreCase.GetHashCode(obj.Field));
    }

    private abstract record PendingNamedHook(string Module);

    private sealed record PendingValidator(string Module, string CommandName, Func<Command, IReadContext, IEnumerable<TypedError>> Validator, ValidatorMode Mode)
        : PendingNamedHook(Module);

    private sealed record PendingDefaulter(string Module, string CommandName, Func<Command, IReadContext, Command> Defaulter, IReadOnlyList<string>? Fields)
        : PendingNamedHook(Module);

    private sealed record PendingContributor(string Module, string CommandName, Func<Command, Decision, IReadContext, Contribution> Contributor)
        : PendingNamedHook(Module);

    private sealed record PendingProvider(string Module, string SlotName, SlotMode Mode, Func<object, object?, IReadContext, object> Provider)
        : PendingNamedHook(Module);

    private sealed record PendingRuleProvider(string Module, string SlotName, RuleProviderDefinition Definition, Func<object, object?, IReadContext, object> Provider)
        : PendingNamedHook(Module);

    private sealed record PendingSyncReactor(string Module, string EventName, Func<Event, IReadContext, IEnumerable<Command>> Reactor)
        : PendingNamedHook(Module);

    private sealed class UntypedExclusiveProvider<TRequest, TResult>(Func<object, object?, IReadContext, object> fn)
        : IProvider<TRequest, TResult>
    {
        public TResult Provide(TRequest request, IReadContext reads) => (TResult)fn(request!, null, reads);
    }

    private sealed class UntypedChainedProvider<TRequest, TResult>(Func<object, object?, IReadContext, object> fn)
        : IChainedProvider<TRequest, TResult>
    {
        public TResult Provide(TRequest request, TResult previous, IReadContext reads) => (TResult)fn(request!, previous, reads);
    }
}
