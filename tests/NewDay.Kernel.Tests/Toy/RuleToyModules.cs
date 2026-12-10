using System.Collections.Concurrent;

namespace NewDay.Kernel.Tests.Toy;

/// <summary>
/// G-TOY of docs/specs/rule-bindings.md (#549): the decision rule <c>toy.discount</c> declared by <c>toy.pricing</c>, the
/// named providers of <c>toy.loyalty</c> and <c>toy.flat</c>, the plain chained slot <c>toy.region</c>, and the extra
/// modules single scenarios add (refinements, statutory refinements, misbehaving providers). Every provider counts its
/// calls in a <see cref="RuleSpy"/>. Shared as source with the PostgreSQL, contracts and host test projects.
/// </summary>
public static class RuleToys
{
    /// <summary>The check's problem text (G-TOY).</summary>
    public const string Problem = "A discount is 0 to 100 percent.";

    /// <summary>The decision rule's slot name.</summary>
    public const string DiscountSlot = "toy.discount";

    /// <summary>The decision rule (G-TOY): built-in 0, checked to 0..100.</summary>
    public static readonly ProviderSlot<DiscountRequest, DiscountResult> Discount = ProviderSlot.Chained<DiscountRequest, DiscountResult>(
        DiscountSlot,
        _ => new(0m),
        (_, r) => r.Percent is < 0m or > 100m ? Problem : null);

    /// <summary>A chained slot that is not a rule (G-TOY <c>toy.region</c>).</summary>
    public static readonly ProviderSlot<DiscountRequest, DiscountResult> Region =
        ProviderSlot.Chained<DiscountRequest, DiscountResult>("toy.region", _ => new(0m));

    /// <summary>An exclusive slot nobody fills (RB45).</summary>
    public static readonly ProviderSlot<DiscountRequest, DiscountResult> None =
        ProviderSlot.Exclusive<DiscountRequest, DiscountResult>("toy.none");

    /// <summary>An exclusive slot for the catalog checks (RB2).</summary>
    public static readonly ProviderSlot<DiscountRequest, DiscountResult> ExclusiveDiscount =
        ProviderSlot.Exclusive<DiscountRequest, DiscountResult>("toy.exclusive-discount");

    /// <summary>Company A of G-CO: the test context's company.</summary>
    public static readonly CompanyId A = new(new Guid("00000000-0000-0000-0000-0000000000c1"));

    /// <summary>Company B of G-CO, same tenant.</summary>
    public static readonly CompanyId B = new(new Guid("00000000-0000-0000-0000-0000000000c2"));

    /// <summary>The value of the region record the region refinement adds (RB66).</summary>
    public const decimal RegionPercent = 3m;

    /// <summary><c>en</c> and <c>et</c> texts.</summary>
    public static IReadOnlyDictionary<string, string> T(string en, string et) => ModuleTexts.Of(en, et);

    /// <summary><c>toy-loyalty/{company}:{customer}</c>.</summary>
    public static StreamId Loyalty(CompanyId company, string customer) => StreamId.For("toy-loyalty", company.Value.ToString("D") + ":" + customer);

    /// <summary><c>toy-region/{company}</c>.</summary>
    public static StreamId RegionRecord(CompanyId company) => StreamId.For("toy-region", company.Value.ToString("D"));

    /// <summary>The binding record of <c>toy.discount</c> in a company.</summary>
    public static StreamId Binding(CompanyId company) => RuleBindings.RecordOf(company, DiscountSlot);

    /// <summary>G-TOY in its registration order (<c>toy.pricing</c>, <c>toy.loyalty</c>, <c>toy.flat</c>, <c>toy.region</c>), then <paramref name="more"/>.</summary>
    public static IModule[] Modules(RuleSpy spy, params IModule[] more) =>
        [new PricingToyModule(spy), new LoyaltyToyModule(spy), new FlatToyModule(spy), new RegionToyModule(spy), .. more];
}

/// <summary>Counts provider calls by provider name (named providers) or module name (refinements).</summary>
public sealed class RuleSpy
{
    private readonly ConcurrentDictionary<string, int> _calls = new(StringComparer.Ordinal);

    /// <summary>The names of the G-TOY named providers.</summary>
    public static readonly string[] Named = ["toy.loyalty", "toy.flat-five", "toy.plus-five"];

    /// <summary>Records a call.</summary>
    public void Hit(string name) => _calls.AddOrUpdate(name, 1, (_, n) => n + 1);

    /// <summary>Calls of one provider.</summary>
    public int this[string name] => _calls.GetValueOrDefault(name);

    /// <summary>Calls of the G-TOY named providers together.</summary>
    public int NamedCalls => Named.Sum(n => this[n]);

    /// <summary>Forgets every call.</summary>
    public void Reset() => _calls.Clear();
}

[ContractName("toy.discount-request")]
public sealed record DiscountRequest(CompanyId Company, string Customer) : IRuleRequest;

[ContractName("toy.discount-result")]
public sealed record DiscountResult(decimal Percent);

/// <summary>
/// <c>toy.quote(customer)</c>: asks <c>toy.discount</c> for the context's company (or <paramref name="AskCompany"/>,
/// RB13), or <c>toy.region</c> when <paramref name="AskRegion"/> (RB12), and emits <c>toy.quoted(percent)</c>.
/// </summary>
[ContractName("toy.quote")]
public sealed record QuoteDiscount(Guid CommandId, string Customer, Guid? AskCompany = null, bool AskRegion = false) : Command(CommandId);

[ContractName("toy.quoted")]
public sealed record DiscountQuoted(decimal Percent) : Event;

/// <summary><c>toy.describe-slot(slot)</c>: emits what <see cref="IReadContext.DescribeSlot"/> answers (decision 16).</summary>
[ContractName("toy.describe-slot")]
public sealed record DescribeToySlot(Guid CommandId, string Slot) : Command(CommandId);

[ContractName("toy.slot-described")]
public sealed record ToySlotDescribed(string Slot, bool Known, bool IsRule, string Providers) : Event;

[ContractName("toy.set-loyalty")]
public sealed record SetLoyalty(Guid CommandId, string Customer, decimal Percent) : Command(CommandId);

public sealed record LoyaltyState(decimal Percent);

[ContractName("toy.set-region")]
public sealed record SetRegion(Guid CommandId, decimal Percent) : Command(CommandId);

public sealed record RegionState(decimal Percent);

/// <summary><c>toy.pricing</c>: declares the rule and asks it in <c>toy.quote</c>.</summary>
public sealed class PricingToyModule(RuleSpy spy) : IModule
{
    public RuleSpy Spy { get; } = spy;

    public string Name => "toy.pricing";

    public void Register(IModuleBuilder builder) => builder
        .DecisionRule(RuleToys.Discount, RuleToys.T("Customer discount", "Kliendi allahindlus"), RuleToys.T("The discount a quote gives the customer.", "Allahindlus, mille pakkumine kliendile annab."))
        .Event<DiscountQuoted>()
        .Event<ToySlotDescribed>()
        .Projection<DiscountQuoted>("toy-quote", (_, e) => e as DiscountQuoted)
        .Projection<ToySlotDescribed>("toy-slot", (_, e) => e as ToySlotDescribed)
        .Handle<QuoteDiscount>((c, reads) =>
        {
            var company = c.AskCompany is { } other ? new CompanyId(other) : reads.Context.Company;
            var slot = c.AskRegion ? RuleToys.Region : RuleToys.Discount;
            var result = reads.Provide(slot, new DiscountRequest(company, c.Customer));
            return Decision.Emit(StreamId.For("toy-quote", c.CommandId), new DiscountQuoted(result.Percent));
        })
        .Handle<DescribeToySlot>((c, reads) =>
        {
            var d = reads.DescribeSlot(c.Slot);
            return Decision.Emit(
                StreamId.For("toy-slot", c.CommandId),
                new ToySlotDescribed(c.Slot, d is not null, d?.IsRule ?? false, string.Join(",", (d?.RuleProviders ?? []).Order(StringComparer.Ordinal))));
        });
}

/// <summary><c>toy.loyalty</c>: rule provider <c>toy.loyalty</c>, the percent in <c>toy-loyalty/{company}:{customer}</c> or <c>previous</c>.</summary>
public sealed class LoyaltyToyModule(RuleSpy spy, bool prefetch = false) : IModule
{
    public string Name => "toy.loyalty";

    public void Register(IModuleBuilder builder) => builder
        .Record<LoyaltyState>("toy-loyalty")
        .Handle<SetLoyalty>((c, reads) => Decision.Save(RuleToys.Loyalty(reads.Context.Company, c.Customer), new LoyaltyState(c.Percent)))
        .Rule(
            RuleToys.Discount,
            new RuleProviderDefinition("toy.loyalty", RuleToys.T("Loyalty discount", "Püsikliendi allahindlus"), RuleToys.T("The customer's loyalty percent.", "Kliendi püsikliendi protsent.")),
            prefetch ? new PrefetchingLoyalty(spy) : new Loyalty(spy));

    private class Loyalty(RuleSpy spy) : IChainedProvider<DiscountRequest, DiscountResult>
    {
        public DiscountResult Provide(DiscountRequest request, DiscountResult previous, IReadContext reads)
        {
            spy.Hit("toy.loyalty");
            return reads.Get<LoyaltyState>(RuleToys.Loyalty(request.Company, request.Customer)) is { } state ? new DiscountResult(state.Percent) : previous;
        }
    }

    private sealed class PrefetchingLoyalty(RuleSpy spy) : Loyalty(spy), IRulePrefetch<DiscountRequest>
    {
        public IReadOnlyList<StreamId> Prefetch(DiscountRequest request) => [RuleToys.Loyalty(request.Company, request.Customer)];
    }
}

/// <summary><c>toy.flat</c>: rule providers <c>toy.flat-five</c> (5) and <c>toy.plus-five</c> (previous + 5), in that order.</summary>
public sealed class FlatToyModule(RuleSpy spy, string? providesTitle = null) : IModule
{
    public string Name => "toy.flat";

    public void Register(IModuleBuilder builder)
    {
        if (providesTitle is not null)
        {
            builder.Provides(new ExtensionPointProvision(RuleToys.DiscountSlot, new Dictionary<string, string>(StringComparer.Ordinal) { ["en"] = providesTitle }));
        }

        builder
            .Rule(RuleToys.Discount, new RuleProviderDefinition("toy.flat-five", RuleToys.T("Flat 5 %", "Kindel 5 %"), RuleToys.T("Always 5 percent.", "Alati 5 protsenti.")), new RuleStep(spy, "toy.flat-five", _ => 5m))
            .Rule(RuleToys.Discount, new RuleProviderDefinition("toy.plus-five", RuleToys.T("5 % on top", "5 % peale"), RuleToys.T("Five points more.", "Viis punkti rohkem.")), new RuleStep(spy, "toy.plus-five", p => p + 5m));
    }
}

/// <summary><c>toy.region</c>: an unnamed provider on the plain chained slot <c>toy.region</c> (answers 7).</summary>
public sealed class RegionToyModule(RuleSpy spy) : IModule
{
    public const decimal Answer = 7m;

    public string Name => "toy.region";

    public void Register(IModuleBuilder builder) => builder.Provide(RuleToys.Region, new RuleStep(spy, "toy.region", _ => Answer));
}

/// <summary><c>toy.round</c>: an ordinary refinement of <c>toy.discount</c>, previous + 1 (RB11, RB25).</summary>
public sealed class RoundToyModule(RuleSpy spy) : IModule
{
    public string Name => "toy.round";

    public void Register(IModuleBuilder builder) => builder.Provide(RuleToys.Discount, new RuleStep(spy, "toy.round", p => p + 1m));
}

/// <summary><c>toy.law</c>: the statutory refinement <c>toy.cap</c>, capping at 10 (RB27).</summary>
public sealed class LawToyModule(RuleSpy spy) : IModule
{
    public string Name => "toy.law";

    public void Register(IModuleBuilder builder) => builder.Provide(RuleToys.Discount, new RuleStep(spy, "toy.cap", p => Math.Min(p, 10m)), Refinement.Statutory);
}

/// <summary><c>toy.negative</c>: an ordinary refinement returning -1 (RB44).</summary>
public sealed class NegativeToyModule(RuleSpy spy) : IModule
{
    public string Name => "toy.negative";

    public void Register(IModuleBuilder builder) => builder.Provide(RuleToys.Discount, new RuleStep(spy, "toy.negative", _ => -1m));
}

/// <summary>
/// <c>toy.region-adjust</c>: an unnamed ordinary refinement that adds the percent of <c>toy-region/{company}</c> (RB66);
/// owns that record and <c>toy.set-region</c>.
/// </summary>
public sealed class RegionAdjustToyModule(RuleSpy spy, bool prefetch = false) : IModule
{
    public string Name => "toy.region-adjust";

    public void Register(IModuleBuilder builder) => builder
        .Record<RegionState>("toy-region")
        .Handle<SetRegion>((c, reads) => Decision.Save(RuleToys.RegionRecord(reads.Context.Company), new RegionState(c.Percent)))
        .Provide(RuleToys.Discount, prefetch ? new PrefetchingAdjust(spy) : new Adjust(spy));

    private class Adjust(RuleSpy spy) : IChainedProvider<DiscountRequest, DiscountResult>
    {
        public DiscountResult Provide(DiscountRequest request, DiscountResult previous, IReadContext reads)
        {
            spy.Hit("toy.region-adjust");
            var region = reads.Get<RegionState>(RuleToys.RegionRecord(request.Company));
            return new DiscountResult(previous.Percent + (region?.Percent ?? 0m));
        }
    }

    private sealed class PrefetchingAdjust(RuleSpy spy) : Adjust(spy), IRulePrefetch<DiscountRequest>
    {
        public IReadOnlyList<StreamId> Prefetch(DiscountRequest request) => [RuleToys.RegionRecord(request.Company)];
    }
}

/// <summary>
/// <c>toy.bad</c>: named providers that misbehave (RB42, RB43, RB45, decision 11): <c>toy.over</c> answers 150,
/// <c>toy.throws</c> throws <see cref="InvalidOperationException"/>, <c>toy.asks-none</c> asks the empty exclusive slot
/// <c>toy.none</c>, <c>toy.asks-other</c> asks <c>toy.discount</c> again for company B, <c>toy.cancels</c> throws
/// <see cref="OperationCanceledException"/>.
/// </summary>
public sealed class BadToyModule(RuleSpy spy) : IModule
{
    /// <summary>The exception text <c>toy.throws</c> throws; it must never reach the caller.</summary>
    public const string Secret = "secret provider detail 7f3a";

    public string Name => "toy.bad";

    private static RuleProviderDefinition Def(string name) => new(name, RuleToys.T(name, name), RuleToys.T(name, name));

    public void Register(IModuleBuilder builder) => builder
        .Rule(RuleToys.Discount, Def("toy.over"), new RuleStep(spy, "toy.over", _ => 150m))
        .Rule(RuleToys.Discount, Def("toy.throws"), new RuleStep(spy, "toy.throws", _ => throw new InvalidOperationException(Secret)))
        .Rule(RuleToys.Discount, Def("toy.asks-none"), new Asking(spy, "toy.asks-none", (r, reads) => reads.Provide(RuleToys.None, r)))
        .Rule(RuleToys.Discount, Def("toy.asks-other"), new Asking(spy, "toy.asks-other", (r, reads) => reads.Provide(RuleToys.Discount, r with { Company = RuleToys.B })))
        .Rule(RuleToys.Discount, Def("toy.cancels"), new RuleStep(spy, "toy.cancels", _ => throw new OperationCanceledException()));

    private sealed class Asking(RuleSpy spy, string name, Func<DiscountRequest, IReadContext, DiscountResult> ask) : IChainedProvider<DiscountRequest, DiscountResult>
    {
        public DiscountResult Provide(DiscountRequest request, DiscountResult previous, IReadContext reads)
        {
            spy.Hit(name);
            return ask(request, reads);
        }
    }
}

/// <summary>
/// <c>toy.wide</c>: rule provider <c>toy.wide-reader</c>, which reads <paramref name="streams"/> distinct streams
/// <c>toy-loyalty/{company}:W{i}</c> without a prefetch and answers <c>previous</c> (RB68).
/// </summary>
public sealed class WideToyModule(RuleSpy spy, int streams) : IModule
{
    public string Name => "toy.wide";

    public void Register(IModuleBuilder builder) => builder.Rule(
        RuleToys.Discount,
        new RuleProviderDefinition("toy.wide-reader", RuleToys.T("Wide reader", "Lai lugeja"), RuleToys.T("Reads many streams.", "Loeb palju vooge.")),
        new Wide(spy, streams));

    private sealed class Wide(RuleSpy spy, int streams) : IChainedProvider<DiscountRequest, DiscountResult>
    {
        public DiscountResult Provide(DiscountRequest request, DiscountResult previous, IReadContext reads)
        {
            spy.Hit("toy.wide-reader");
            for (var i = 0; i < streams; i++)
            {
                _ = reads.Get<LoyaltyState>(RuleToys.Loyalty(request.Company, "W" + i.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            }

            return previous;
        }
    }
}

/// <summary>A chained step that counts its calls under <paramref name="name"/> and maps the previous percent.</summary>
internal sealed class RuleStep(RuleSpy spy, string name, Func<decimal, decimal> map) : IChainedProvider<DiscountRequest, DiscountResult>
{
    public DiscountResult Provide(DiscountRequest request, DiscountResult previous, IReadContext reads)
    {
        spy.Hit(name);
        return new DiscountResult(map(previous.Percent));
    }
}
