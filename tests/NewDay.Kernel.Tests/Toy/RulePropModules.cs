using System.Collections.Concurrent;
using System.Globalization;

namespace NewDay.Kernel.Tests.Toy;

/// <summary>
/// Random toy catalogs for the invariants of docs/specs/rule-bindings.md (RB100–RB107): one decision rule
/// <c>prop.discount</c> with a random initial value and an optional random check, 0–3 ordinary and 0–2 statutory
/// refinements, 0–4 named providers, each a random step (add, set, or add a value read from <c>prop-data</c>) with or
/// without a prefetch. <see cref="Expect"/> is the model of decision 6 and 7 the kernel is checked against.
/// </summary>
public static class RuleProps
{
    public const string Slot = "prop.discount";

    public const string Unknown = "prop.unknown";

    public static StreamId Data(CompanyId company, string customer) => StreamId.For("prop-data", company.Value.ToString("D") + ":" + customer);

    public static string Named(int n) => "prop.p" + n.ToString(CultureInfo.InvariantCulture);

    public static string OrdinaryModule(int i) => "prop.ref" + i.ToString(CultureInfo.InvariantCulture);

    public static string StatutoryModule(int j) => "prop.stat" + j.ToString(CultureInfo.InvariantCulture);

    /// <summary>The modules of <paramref name="spec"/>; <paramref name="prefetch"/> false drops every prefetch (RB107).</summary>
    public static IModule[] Modules(PropCatalog spec, PropSpy spy, bool prefetch = true)
    {
        var slot = ProviderSlot.Chained<PropRequest, PropResult>(
            Slot,
            _ => new(spec.Initial),
            spec.CheckMax is { } max ? (_, r) => r.Percent > max ? "Over " + max.ToString(CultureInfo.InvariantCulture) + "." : null : null);
        var modules = new List<IModule> { new PropOwnerModule(slot) };
        modules.AddRange(spec.Ordinary.Select((s, i) => (IModule)new PropStepModule(OrdinaryModule(i), b => b.Provide(slot, PropStep.Of(spy, OrdinaryModule(i), s, prefetch)))));
        modules.AddRange(spec.Named.Select((s, n) => (IModule)new PropStepModule(
            "prop.named" + n.ToString(CultureInfo.InvariantCulture),
            b => b.Rule(slot, new RuleProviderDefinition(Named(n), ModuleTexts.Of("P" + n, "P" + n), ModuleTexts.Of("P", "P")), PropStep.Of(spy, Named(n), s, prefetch)))));
        modules.AddRange(spec.Statutory.Select((s, j) => (IModule)new PropStepModule(StatutoryModule(j), b => b.Provide(slot, PropStep.Of(spy, StatutoryModule(j), s, prefetch), Refinement.Statutory))));
        return [.. modules];
    }

    /// <summary>
    /// The model (decisions 6 and 7): initial, ordinary refinements, the bound provider (when not built-in), statutory
    /// refinements; the first step whose result fails the check refuses, naming the provider (or the refinement's module).
    /// </summary>
    public static (decimal? Value, string? Failed) Expect(PropCatalog spec, string binding, decimal? data)
    {
        decimal value = spec.Initial;
        IEnumerable<(string Name, PropStepSpec Step)> steps = spec.Ordinary.Select((s, i) => (OrdinaryModule(i), s));
        if (binding != RuleBindings.BuiltIn)
        {
            var n = int.Parse(binding["prop.p".Length..], CultureInfo.InvariantCulture);
            steps = steps.Append((binding, spec.Named[n]));
        }

        steps = steps.Concat(spec.Statutory.Select((s, j) => (StatutoryModule(j), s)));
        foreach (var (name, step) in steps)
        {
            value = step.Apply(value, data);
            if (spec.CheckMax is { } max && value > max)
            {
                return (null, name);
            }
        }

        return (value, null);
    }
}

/// <summary>One random step: kind 0 adds <paramref name="K"/>, 1 sets it, 2 adds the customer's <c>prop-data</c> value.</summary>
public sealed record PropStepSpec(int Kind, int K, bool Prefetch)
{
    public decimal Apply(decimal previous, decimal? data) => Kind switch
    {
        0 => previous + K,
        1 => K,
        _ => previous + (data ?? 0m),
    };

    public override string ToString() => Kind switch { 0 => "+" + K, 1 => "=" + K, _ => "+data" + (Prefetch ? "(prefetch)" : "") };
}

/// <summary>A random catalog: the rule's initial value and check, and its steps.</summary>
public sealed record PropCatalog(PropStepSpec[] Ordinary, PropStepSpec[] Statutory, PropStepSpec[] Named, int Initial, int? CheckMax)
{
    public override string ToString() =>
        $"initial {Initial}, check {(CheckMax is { } m ? "<= " + m : "none")}, ordinary [{string.Join(", ", Ordinary.AsEnumerable())}], named [{string.Join(", ", Named.AsEnumerable())}], statutory [{string.Join(", ", Statutory.AsEnumerable())}]";
}

/// <summary>Counts calls per provider name or refinement module.</summary>
public sealed class PropSpy
{
    private readonly ConcurrentDictionary<string, int> _calls = new(StringComparer.Ordinal);

    public void Hit(string name) => _calls.AddOrUpdate(name, 1, (_, n) => n + 1);

    public int this[string name] => _calls.GetValueOrDefault(name);

    public void Reset() => _calls.Clear();
}

[ContractName("prop.discount-request")]
public sealed record PropRequest(CompanyId Company, string Customer) : IRuleRequest;

[ContractName("prop.discount-result")]
public sealed record PropResult(decimal Percent);

[ContractName("prop.quote")]
public sealed record PropQuote(Guid CommandId, string Customer) : Command(CommandId);

[ContractName("prop.quoted")]
public sealed record PropQuoted(decimal Percent) : Event;

[ContractName("prop.set-data")]
public sealed record SetPropData(Guid CommandId, string Customer, decimal Value) : Command(CommandId);

public sealed record PropData(decimal Value);

/// <summary><c>prop.owner</c>: declares the rule, owns <c>prop-data</c>, and asks the rule in <c>prop.quote</c>.</summary>
public sealed class PropOwnerModule(ProviderSlot<PropRequest, PropResult> slot) : IModule
{
    public ProviderSlot<PropRequest, PropResult> Slot { get; } = slot;

    public string Name => "prop.owner";

    public void Register(IModuleBuilder builder) => builder
        .DecisionRule(Slot, ModuleTexts.Of("Random discount", "Juhuslik allahindlus"), ModuleTexts.Of("A random rule.", "Juhuslik reegel."))
        .Record<PropData>("prop-data")
        .Event<PropQuoted>()
        .Projection<PropQuoted>("prop-quote", (_, e) => e as PropQuoted)
        .Handle<SetPropData>((c, reads) => Decision.Save(RuleProps.Data(reads.Context.Company, c.Customer), new PropData(c.Value)))
        .Handle<PropQuote>((c, reads) => Decision.Emit(
            StreamId.For("prop-quote", c.CommandId),
            new PropQuoted(reads.Provide(Slot, new PropRequest(reads.Context.Company, c.Customer)).Percent)));
}

internal sealed class PropStepModule(string name, Action<IModuleBuilder> register) : IModule
{
    public string Name => name;

    public void Register(IModuleBuilder builder) => register(builder);
}

internal class PropStep(PropSpy spy, string name, PropStepSpec spec) : IChainedProvider<PropRequest, PropResult>
{
    public static PropStep Of(PropSpy spy, string name, PropStepSpec spec, bool prefetch) =>
        prefetch && spec.Prefetch && spec.Kind == 2 ? new PrefetchingPropStep(spy, name, spec) : new PropStep(spy, name, spec);

    public PropResult Provide(PropRequest request, PropResult previous, IReadContext reads)
    {
        spy.Hit(name);
        decimal? data = spec.Kind == 2 ? reads.Get<PropData>(RuleProps.Data(request.Company, request.Customer))?.Value : null;
        return new PropResult(spec.Apply(previous.Percent, data));
    }
}

internal sealed class PrefetchingPropStep(PropSpy spy, string name, PropStepSpec spec) : PropStep(spy, name, spec), IRulePrefetch<PropRequest>
{
    public IReadOnlyList<StreamId> Prefetch(PropRequest request) => [RuleProps.Data(request.Company, request.Customer)];
}
