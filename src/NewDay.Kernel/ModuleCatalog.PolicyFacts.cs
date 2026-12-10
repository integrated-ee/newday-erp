using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;

namespace NewDay.Kernel;

/// <summary>
/// A declaration of derived policy facts on a command (spec docs/specs/policy-order-totals.md decision 1), as the catalog
/// holds it.
/// </summary>
/// <param name="Module">The module that declared it.</param>
/// <param name="CommandType">The command type.</param>
/// <param name="FactsType">The facts record.</param>
/// <param name="ContractName">The facts record's contract name.</param>
/// <param name="Members">The facts' JSON member names, in declaration order.</param>
public sealed record RegisteredPolicyFacts(string Module, Type CommandType, Type FactsType, string ContractName, IReadOnlyList<string> Members)
{
    /// <summary>Derives the facts of a decided command; pure, reads through the context.</summary>
    internal Func<Command, IReadContext, object> Derive { get; init; } = (_, _) => throw new InvalidOperationException("No derivation.");
}

/// <summary>
/// Derived policy facts (spec docs/specs/policy-order-totals.md, #566): a module declares, per command, a typed record of
/// facts computed by a pure function from the decided command; policy conditions read them as <c>derived.&lt;name&gt;</c>.
/// The catalog checks each declaration when it is built (decision 1, POT5) and keeps them for the policy engine.
/// </summary>
public sealed partial class ModuleCatalog
{
    private static readonly Type[] FactScalars = [typeof(decimal), typeof(int), typeof(bool), typeof(DateOnly), typeof(string)];

    private readonly Dictionary<Type, List<RegisteredPolicyFacts>> _policyFacts = [];
    private readonly Dictionary<string, Type> _factsTypes = new(StringComparer.Ordinal);

    /// <summary>Every declaration of derived policy facts, by command type, in registration order.</summary>
    public IReadOnlyList<RegisteredPolicyFacts> PolicyFactsDeclarations => [.. _policyFacts.Values.SelectMany(l => l)];

    /// <summary>The declarations of derived policy facts on a command type, in registration order; empty when it has none.</summary>
    /// <param name="commandType">The command type.</param>
    public IReadOnlyList<RegisteredPolicyFacts> PolicyFacts(Type commandType) =>
        _policyFacts.TryGetValue(commandType, out var list) ? list : [];

    private void AddPolicyFacts<TCommand, TFacts>(string module, IPolicyFacts<TCommand, TFacts> facts)
        where TCommand : Command
        where TFacts : class
    {
        ArgumentNullException.ThrowIfNull(facts);
        var type = typeof(TFacts);
        var command = ContractNameAttribute.Of(typeof(TCommand)) ?? typeof(TCommand).Name;
        var what = $"Policy facts {type.FullName} of module '{module}' on '{command}'";
        var problems = new List<string>();
        var name = ContractNameAttribute.Of(type);
        if (name is null)
        {
            problems.Add($"{what} have no [ContractName].");
        }

        if (!type.IsSealed || type.GetMethod("<Clone>$") is null)
        {
            problems.Add($"{what} must be a sealed record.");
        }

        if (!HasEnAndEt(type.GetCustomAttributes<LabelAttribute>()))
        {
            problems.Add($"{what} need an en and an et [Label].");
        }

        var members = FactMembers(type, what, problems);
        if (name is not null && _factsTypes.TryGetValue(name, out var other) && other != type)
        {
            problems.Add($"Contract name '{name}' is used by two policy facts records ({other.FullName} and {type.FullName}).");
        }

        var declared = _policyFacts.TryGetValue(typeof(TCommand), out var list) ? list : [];
        foreach (var clash in members.Where(m => declared.Any(d => d.Members.Contains(m, StringComparer.Ordinal))))
        {
            var first = declared.First(d => d.Members.Contains(clash, StringComparer.Ordinal));
            problems.Add($"{what} declare the fact '{clash}', which {first.ContractName} of module '{first.Module}' already declares on that command; fact names are unique per command.");
        }

        HookCommand(module, "policy facts declaration", typeof(TCommand));
        if (problems.Count > 0)
        {
            _problems.AddRange(problems);
            return;
        }

        _factsTypes[name!] = type;
        if (!_policyFacts.TryGetValue(typeof(TCommand), out list))
        {
            _policyFacts[typeof(TCommand)] = list = [];
        }

        list.Add(new RegisteredPolicyFacts(module, typeof(TCommand), type, name!, members)
        {
            Derive = (c, reads) => facts.Derive((TCommand)c, reads),
        });
    }

    /// <summary>
    /// Every declaration of policy facts names a command some installed module handles (review m2): facts on a command
    /// nobody handles would never be derived, so the catalog refuses to build.
    /// </summary>
    private void CheckPolicyFacts()
    {
        foreach (var declaration in _policyFacts.Values.SelectMany(l => l).Where(d => !_handlers.ContainsKey(d.CommandType)))
        {
            _problems.Add($"Policy facts {declaration.ContractName} of module '{declaration.Module}' are declared on '{ContractNameAttribute.Of(declaration.CommandType) ?? declaration.CommandType.Name}', a command no installed module handles.");
        }
    }

    /// <summary>The JSON member names of a facts record in declaration order; each member's problems are added.</summary>
    private static List<string> FactMembers(Type type, string what, List<string> problems)
    {
        var constructors = type.GetConstructors().Where(c => c.GetParameters().Length > 0).ToArray();
        if (constructors.Length != 1)
        {
            problems.Add($"{what} must be a positional record with one public constructor.");
            return [];
        }

        JsonTypeInfo info;
        try
        {
            info = KernelJson.Options.GetTypeInfo(type);
        }
        catch (Exception e) when (e is NotSupportedException or InvalidOperationException or ArgumentException)
        {
            problems.Add($"{what} cannot be written as JSON: {e.Message}");
            return [];
        }

        var parameters = constructors[0].GetParameters();
        var names = new List<string>();
        foreach (var parameter in parameters)
        {
            var member = $"{what}, member {parameter.Name}";
            var json = info.Properties.FirstOrDefault(p => string.Equals(p.Name, parameter.Name, StringComparison.OrdinalIgnoreCase))?.Name;
            if (json is null)
            {
                problems.Add($"{member} is not written as JSON.");
                continue;
            }

            names.Add(json);
            var scalar = Nullable.GetUnderlyingType(parameter.ParameterType) ?? parameter.ParameterType;
            if (!FactScalars.Contains(scalar))
            {
                problems.Add($"{member} is a {parameter.ParameterType.Name}; a fact is a decimal, int, bool, DateOnly or string (or nullable): no list, no object, no double.");
            }

            if (!HasEnAndEt(parameter.GetCustomAttributes<LabelAttribute>()))
            {
                problems.Add($"{member} needs an en and an et [Label].");
            }

            if (scalar == typeof(string) && parameter.GetCustomAttribute<ReferenceAttribute>() is null && !parameter.GetCustomAttributes<OptionAttribute>().Any())
            {
                problems.Add($"{member} is a string without [Reference] or [Option]; a string fact is a code, never free text.");
            }

            if (parameter.GetCustomAttribute<MoneyAttribute>() is { } money
                && (money.CurrencyField is null || !parameters.Any(p => string.Equals(p.Name, money.CurrencyField, StringComparison.OrdinalIgnoreCase))))
            {
                problems.Add($"{member} is [Money] without naming its currency member.");
            }

            if (parameter.GetCustomAttributes().Any(a => a is PersonalDataAttribute or UnattributedPersonalDataAttribute or PersonalDataCommandAttribute))
            {
                problems.Add($"{member} holds personal data; facts are stored in the clear in approvals.");
            }
        }

        return names;
    }

    private static bool HasEnAndEt(IEnumerable<LabelAttribute> labels)
    {
        var languages = labels.Select(l => l.Language).ToHashSet(StringComparer.Ordinal);
        return languages.Contains("en") && languages.Contains("et");
    }

    /// <summary>The facts as stored: every member in declaration order, null ones as <c>null</c>.</summary>
    internal static JsonElement FactsJson(object facts) => JsonSerializer.SerializeToElement(facts, facts.GetType(), KernelJson.Options);
}
