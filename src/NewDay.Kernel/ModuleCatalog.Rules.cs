using System.Reflection;

namespace NewDay.Kernel;

/// <summary>A decision rule as the catalog holds it (docs/specs/rule-bindings.md decisions 1 and 2).</summary>
/// <param name="Module">The module that declared the rule.</param>
/// <param name="Point">The rule's extension point: code = the slot's name, with its title and description.</param>
/// <param name="RequestType">The slot's request type.</param>
/// <param name="ResultType">The slot's result type.</param>
/// <param name="Providers">The slot's named rule providers, in module order and then registration order.</param>
public sealed record RegisteredDecisionRule(
    string Module, ExtensionPointDefinition Point, Type RequestType, Type ResultType, IReadOnlyList<RegisteredRuleProvider> Providers);

/// <summary>A named rule provider with its module.</summary>
/// <param name="Module">The module that registered it.</param>
/// <param name="Definition">Its name, title and description.</param>
public sealed record RegisteredRuleProvider(string Module, RuleProviderDefinition Definition);

/// <summary>
/// The steps of one decision rule as <c>reads.Provide</c> runs them (docs/specs/rule-bindings.md decision 6): the ordinary
/// refinements, the named providers by name and the statutory refinements, each with its module.
/// </summary>
/// <param name="Slot">The slot name.</param>
/// <param name="Title">The rule's English title, for messages.</param>
/// <param name="Ordinary">The ordinary (unnamed) refinements, in registration order.</param>
/// <param name="Named">The named rule providers by name.</param>
/// <param name="Statutory">The statutory refinements, in registration order.</param>
internal sealed record RuleSteps(
    string Slot,
    string Title,
    IReadOnlyList<(string Module, object Provider)> Ordinary,
    IReadOnlyDictionary<string, (string Module, object Provider)> Named,
    IReadOnlyList<(string Module, object Provider)> Statutory);

/// <summary>
/// Decision rules (docs/specs/rule-bindings.md, ADR 0041, #549): a module declares a chained slot a rule, other modules
/// register named providers and refinements on it, and the catalog checks the declarations (§1) and keeps the steps
/// <see cref="RecordingReadContext"/> runs (§2).
/// </summary>
public sealed partial class ModuleCatalog
{
    private readonly List<string> _ruleOrder = [];
    private readonly Dictionary<string, RuleSteps> _rules = new(StringComparer.Ordinal);
    private List<RegisteredDecisionRule> _decisionRules = [];

    /// <summary>The decision rules of the installed modules, in catalog (registration) order.</summary>
    public IReadOnlyList<RegisteredDecisionRule> DecisionRules => _decisionRules;

    /// <summary>
    /// The slot as the catalog knows it (docs/specs/rule-bindings.md decision 16): known when a module declares it a rule or
    /// registers any provider on it; null otherwise. The rule providers are listed only for a decision rule.
    /// </summary>
    /// <param name="name">The slot name.</param>
    public SlotDescription? DescribeSlot(string name)
    {
        if (name is null || !_slots.TryGetValue(name, out var slot))
        {
            return null;
        }

        var isRule = slot.Rule is not null;
        return new SlotDescription(
            name,
            slot.Mode,
            isRule,
            isRule ? [.. slot.Named.Select(n => n.Definition.Name)] : [],
            isRule ? slot.Named.ToDictionary(n => n.Definition.Name, n => n.Definition.Title, StringComparer.Ordinal) : null);
    }

    /// <summary>The steps of a decision rule, or null when no installed module declares the slot a rule.</summary>
    /// <param name="slot">The slot name.</param>
    internal RuleSteps? RuleOf(string slot) => _rules.GetValueOrDefault(slot);

    /// <summary>The chained slot a rule declaration or registration names; a problem (and null) for an exclusive slot or a type clash.</summary>
    private SlotRegistration? RuleSlot<TRequest, TResult>(string module, ProviderSlot<TRequest, TResult> slot, string what)
    {
        if (slot.Mode != SlotMode.Chained)
        {
            _problems.Add($"Module '{module}' {what} slot '{slot.Name}', which is exclusive; only a chained slot can be a decision rule.");
            return null;
        }

        if (!_slots.TryGetValue(slot.Name, out var registration))
        {
            _slots[slot.Name] = registration = new(SlotMode.Chained, typeof(TRequest), typeof(TResult), []);
        }
        else if (registration.Mode != SlotMode.Chained || registration.RequestType != typeof(TRequest) || registration.ResultType != typeof(TResult))
        {
            _problems.Add($"Slot '{slot.Name}' is declared twice with different types or modes (module '{module}').");
            return null;
        }

        return registration;
    }

    private void DeclareRule<TRequest, TResult>(
        string module, ProviderSlot<TRequest, TResult> slot, IReadOnlyDictionary<string, string> title, IReadOnlyDictionary<string, string> description)
    {
        if (RuleSlot(module, slot, "declares a decision rule on") is not { } registration)
        {
            return;
        }

        if (registration.Rule is { } existing)
        {
            _problems.Add($"Module '{module}' declares slot '{slot.Name}' a decision rule, which module '{existing.Module}' already declares.");
            return;
        }

        if (slot.KeepsEarlierAnswers)
        {
            // A rule's bound provider replaces the answer, and the rule engine does not ask CheckKept (period-close erratum #909).
            _problems.Add($"Module '{module}' declares slot '{slot.Name}' a decision rule, but its providers must keep the earlier answers; a slot is one or the other.");
            return;
        }

        var problems = new List<string>();
        CheckRuleType(typeof(TRequest), "request", problems);
        CheckRuleType(typeof(TResult), "result", problems);
        foreach (var problem in problems)
        {
            _problems.Add($"Module '{module}' declares decision rule '{slot.Name}': {problem}");
        }

        var point = new ExtensionPointDefinition(slot.Name, title, description);
        DeclareExtensionPoint(module, point);
        registration.Rule = (module, point);
        _ruleOrder.Add(slot.Name);
    }

    private void AddRuleProvider<TRequest, TResult>(string module, ProviderSlot<TRequest, TResult> slot, RuleProviderDefinition definition, object provider)
    {
        if (RuleSlot(module, slot, $"registers rule provider '{definition.Name}' on") is not { } registration)
        {
            return;
        }

        if (string.Equals(definition.Name, RuleBindings.BuiltIn, StringComparison.Ordinal) || !ContractNameAttribute.IsValid(definition.Name))
        {
            _problems.Add($"Module '{module}' registers rule provider '{definition.Name}' on slot '{slot.Name}': a provider name looks like a contract name (e.g. 'acme.cheapest-vendor') and is never '{RuleBindings.BuiltIn}'.");
            return;
        }

        if (registration.Named.FirstOrDefault(n => string.Equals(n.Definition.Name, definition.Name, StringComparison.Ordinal)) is { Module: { } other })
        {
            _problems.Add($"Module '{module}' registers rule provider '{definition.Name}' on slot '{slot.Name}', which module '{other}' already registers there.");
            return;
        }

        if (!HasEnglish(definition.Title))
        {
            _problems.Add($"Module '{module}' registers rule provider '{definition.Name}' on slot '{slot.Name}' without a non-blank 'en' title.");
        }

        registration.Named.Add((module, definition, provider));
    }

    /// <summary>
    /// After every module registered: the rule steps, the decision rules in declaration order, one provision per module and
    /// rule slot (decision 3, erratum RBE15), and a notice for named providers and statutory refinements of a slot no
    /// installed module declares a rule (they never run).
    /// </summary>
    private void BuildRules()
    {
        foreach (var (name, slot) in _slots.Where(s => s.Value.Rule is null && (s.Value.Named.Count > 0 || s.Value.Statutory.Count > 0)))
        {
            foreach (var module in slot.Named.Select(n => n.Module).Concat(slot.Statutory.Select(s => s.Module)).Distinct(StringComparer.Ordinal))
            {
                _notices.Add($"Module '{module}' registers rule providers or statutory refinements on slot '{name}', which no installed module declares a decision rule; they never run and the module's provision is left out.");
            }
        }

        var rules = new List<RegisteredDecisionRule>();
        foreach (var name in _ruleOrder)
        {
            var slot = _slots[name];
            var (owner, point) = slot.Rule!.Value;
            _rules[name] = new RuleSteps(
                name,
                point.Title.GetValueOrDefault("en") ?? name,
                [.. slot.Providers.Zip(slot.ProviderModules, (p, m) => (m, p))],
                slot.Named.ToDictionary(n => n.Definition.Name, n => (n.Module, n.Provider), StringComparer.Ordinal),
                [.. slot.Statutory]);
            rules.Add(new RegisteredDecisionRule(owner, point, slot.RequestType, slot.ResultType, [.. slot.Named.Select(n => new RegisteredRuleProvider(n.Module, n.Definition))]));
            foreach (var module in _modules)
            {
                AddRuleProvision(name, slot, module);
            }
        }

        _decisionRules = rules;
    }

    /// <summary>Decision 3 and RBE15: the module's one provision of a rule slot, titled by its providers (or its own title).</summary>
    private void AddRuleProvision(string name, SlotRegistration slot, string module)
    {
        var titles = slot.Named.Where(n => n.Module == module).Select(n => n.Definition.Title).ToList();
        var refines = slot.ProviderModules.Contains(module, StringComparer.Ordinal) || slot.Statutory.Any(s => s.Module == module);
        if (titles.Count == 0 && !refines)
        {
            return;
        }

        var index = _provisions.FindIndex(p => p.Module == module && string.Equals(p.Provision.Point, name, StringComparison.Ordinal));
        if (titles.Count == 0)
        {
            if (index >= 0)
            {
                return; // an explicit provision of a refinement-only module stands as declared
            }

            // Erratum RBE15 ruling 3: a refinement has no title of its own; its module's title stands for it.
            titles.Add(_abouts.GetValueOrDefault(module)?.Title ?? new Dictionary<string, string>(StringComparer.Ordinal) { ["en"] = module });
        }

        if (index >= 0)
        {
            titles.Insert(0, _provisions[index].Provision.Title);
        }

        var provision = new ExtensionPointProvision(name, JoinTitles(titles));
        if (index >= 0)
        {
            _provisions[index] = (module, provision);
        }
        else
        {
            _provisions.Add((module, provision));
        }
    }

    /// <summary>Titles joined with ", " per language, in order; a title without the language gives its English text.</summary>
    private static Dictionary<string, string> JoinTitles(IReadOnlyList<IReadOnlyDictionary<string, string>> titles)
    {
        var languages = titles.SelectMany(t => t.Keys).Distinct(StringComparer.Ordinal).ToArray();
        return languages.ToDictionary(
            l => l,
            l => string.Join(", ", titles.Select(t => t.TryGetValue(l, out var text) ? text : t.GetValueOrDefault("en") ?? string.Empty).Where(t => t.Length > 0)),
            StringComparer.Ordinal);
    }

    /// <summary>
    /// Decision 17: a rule's request or result type is a sealed record with a contract name, and contains at no depth an
    /// interface other than <see cref="IReadOnlyList{T}"/> or <see cref="IReadOnlyDictionary{TKey, TValue}"/> with string
    /// keys, a delegate, <see cref="object"/>, <see cref="double"/> or <see cref="float"/>.
    /// </summary>
    private static void CheckRuleType(Type type, string role, List<string> problems)
    {
        if (!type.IsSealed || type.GetMethod("PrintMembers", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance) is null)
        {
            problems.Add($"the {role} type {type.Name} must be a sealed record.");
        }

        if (ContractNameAttribute.Of(type) is null)
        {
            problems.Add($"the {role} type {type.Name} has no [ContractName] (name it '{{slot}}-{role}').");
        }

        CheckMembers(type, type.Name, role, problems, []);
    }

    private static void CheckMembers(Type type, string root, string role, List<string> problems, HashSet<Type> seen)
    {
        if (!seen.Add(type))
        {
            return;
        }

        foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.GetIndexParameters().Length == 0))
        {
            CheckMemberType(property.PropertyType, root, property.Name, role, problems, seen);
        }
    }

    private static void CheckMemberType(Type type, string root, string member, string role, List<string> problems, HashSet<Type> seen)
    {
        type = Nullable.GetUnderlyingType(type) ?? type;
        var reason = type == typeof(double) || type == typeof(float) ? $"is {type.Name}; use decimal"
            : type == typeof(object) ? "is object; give a concrete type"
            : typeof(Delegate).IsAssignableFrom(type) ? "is a delegate; a rule's data is plain data"
            : type.IsInterface && !IsAllowedInterface(type) ? $"is the interface {type.Name}; use IReadOnlyList<T> or IReadOnlyDictionary<string, T>"
            : null;
        if (reason is not null)
        {
            problems.Add($"member {member} of the {role} type {root} {reason}.");
            return;
        }

        if (type.IsArray)
        {
            CheckMemberType(type.GetElementType()!, root, member, role, problems, seen);
            return;
        }

        if (type.IsGenericType)
        {
            foreach (var argument in type.GetGenericArguments())
            {
                CheckMemberType(argument, root, member, role, problems, seen);
            }
        }

        if (type.IsPrimitive || type.IsEnum || type.IsInterface || type.Namespace?.StartsWith("System", StringComparison.Ordinal) == true)
        {
            return;
        }

        CheckMembers(type, root, role, problems, seen);
    }

    private static bool IsAllowedInterface(Type type)
    {
        if (!type.IsGenericType)
        {
            return false;
        }

        var definition = type.GetGenericTypeDefinition();
        return definition == typeof(IReadOnlyList<>)
            || (definition == typeof(IReadOnlyDictionary<,>) && type.GetGenericArguments()[0] == typeof(string));
    }
}
