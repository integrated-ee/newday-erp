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
}

/// <summary><c>toy.fault-quote</c>: asks <c>toy.discount</c> and emits <c>toy.fault-quoted(percent)</c>.</summary>
[ContractName("toy.fault-quote")]
public sealed record QuoteWithFault(Guid CommandId) : Command(CommandId);

[ContractName("toy.fault-quoted")]
public sealed record FaultQuoted(decimal Percent) : Event;

/// <summary>
/// <c>toy.fault</c> (docs/specs/rule-bindings.md RB46 to RB48, #1044): one command whose handler, bound provider
/// <c>toy.faulty</c> or refinement meets what <paramref name="meets"/> gives; null: nothing, and it answers.
/// </summary>
public sealed class FaultToyModule(FaultPlace place, Func<Exception?> meets) : IModule
{
    public const string Provider = "toy.faulty";

    public string Name => "toy.fault";

    public void Register(IModuleBuilder builder)
    {
        builder
            .Event<FaultQuoted>()
            .Projection<FaultQuoted>("toy-fault-quote", (_, e) => e as FaultQuoted)
            .Handle<QuoteWithFault>((c, reads) =>
            {
                MeetIn(FaultPlace.Handler);
                var result = reads.Provide(RuleToys.Discount, new DiscountRequest(reads.Context.Company, "C1"));
                return Decision.Emit(StreamId.For("toy-fault-quote", c.CommandId), new FaultQuoted(result.Percent));
            })
            .Rule(RuleToys.Discount, new RuleProviderDefinition(Provider, RuleToys.T(Provider, Provider), RuleToys.T(Provider, Provider)), new Step(this, FaultPlace.BoundProvider));
        if (place == FaultPlace.Refinement)
        {
            builder.Provide(RuleToys.Discount, new Step(this, FaultPlace.Refinement));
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
