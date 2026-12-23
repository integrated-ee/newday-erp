namespace NewDay.Kernel.Tests.Toy;

/// <summary>Where a <see cref="FaultToyModule"/> meets its fault.</summary>
public enum FaultPlace
{
    /// <summary>In the command's own handler.</summary>
    Handler,

    /// <summary>In the provider the company bound to <c>toy.discount</c>.</summary>
    BoundProvider,

    /// <summary>In an ordinary refinement of <c>toy.discount</c>.</summary>
    Refinement,

    /// <summary>In a statutory refinement of <c>toy.discount</c>, which runs after the bound provider.</summary>
    Statutory,

    /// <summary>In the check a rule runs on each step's result (the rule <c>toy.fault-checked</c>).</summary>
    Check,
}

/// <summary><c>toy.fault-quote</c>: asks <c>toy.discount</c> and emits <c>toy.fault-quoted(percent)</c>.</summary>
[ContractName("toy.fault-quote")]
public sealed record QuoteWithFault(Guid CommandId) : Command(CommandId);

[ContractName("toy.fault-quoted")]
public sealed record FaultQuoted(decimal Percent) : Event;

/// <summary>
/// <c>toy.fault</c> (docs/specs/rule-bindings.md RB46 to RB48, #1044): one command whose handler, bound provider
/// <c>toy.faulty</c>, refinement or result check meets what <paramref name="meets"/> gives; null: nothing, and it answers.
/// </summary>
public sealed class FaultToyModule(FaultPlace place, Func<Exception?> meets) : IModule
{
    public const string Provider = "toy.faulty";

    public string Name => "toy.fault";

    public void Register(IModuleBuilder builder)
    {
        var checkedRule = ProviderSlot.Chained<DiscountRequest, DiscountResult>(
            "toy.fault-checked",
            _ => new(0m),
            (_, _) =>
            {
                MeetIn(FaultPlace.Check);
                return null;
            });
        builder
            .Event<FaultQuoted>()
            .Projection<FaultQuoted>("toy-fault-quote", (_, e) => e as FaultQuoted)
            .Handle<QuoteWithFault>((c, reads) =>
            {
                MeetIn(FaultPlace.Handler);
                var result = reads.Provide(place == FaultPlace.Check ? checkedRule : RuleToys.Discount, new DiscountRequest(reads.Context.Company, "C1"));
                return Decision.Emit(StreamId.For("toy-fault-quote", c.CommandId), new FaultQuoted(result.Percent));
            })
            .Rule(RuleToys.Discount, new RuleProviderDefinition(Provider, RuleToys.T(Provider, Provider), RuleToys.T(Provider, Provider)), new Step(this, FaultPlace.BoundProvider));
        switch (place)
        {
            case FaultPlace.Refinement:
                builder.Provide(RuleToys.Discount, new Step(this, place));
                break;
            case FaultPlace.Statutory:
                builder.Provide(RuleToys.Discount, new Step(this, place), Refinement.Statutory);
                break;
            case FaultPlace.Check:
                builder
                    .DecisionRule(checkedRule, RuleToys.T("Checked", "Kontrollitud"), RuleToys.T("Its check may fail.", "Selle kontroll võib tõrkuda."))
                    .Provide(checkedRule, new Step(this, FaultPlace.Refinement));
                break;
            default:
                break;
        }
    }

    private void MeetIn(FaultPlace here)
    {
        if (here == place && meets() is { } fault)
        {
            throw fault;
        }
    }

    private sealed class Step(FaultToyModule module, FaultPlace here) : IChainedProvider<DiscountRequest, DiscountResult>
    {
        public DiscountResult Provide(DiscountRequest request, DiscountResult previous, IReadContext reads)
        {
            module.MeetIn(here);
            return previous;
        }
    }
}
