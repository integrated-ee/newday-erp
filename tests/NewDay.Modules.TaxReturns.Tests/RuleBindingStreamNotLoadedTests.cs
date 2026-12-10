using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.TaxReturns.Tests.TaxReturnTestData;

namespace NewDay.Modules.TaxReturns.Tests;

/// <summary>
/// docs/specs/rule-bindings.md RB71 and decision 11 (#549): the tax return reader's read-side view throws the shared
/// <see cref="StreamNotLoadedException"/> (its private exception is replaced) for a stream a provider reads that is not
/// loaded yet, loads it, and answers as today. A probe provider on the definitions slot reads a stream of its own and
/// records the exception type it sees on the way through. In memory.
/// </summary>
public sealed class RuleBindingStreamNotLoadedTests
{
    [Fact]
    public async Task RB71_a_provider_read_not_loaded_yet_surfaces_as_the_shared_exception_and_the_read_answers_as_today()
    {
        // [SCENARIO] RB71
        var probe = new ProbeModule();
        var kernel = NewKernel(TaxReturnTestData.Modules(new TestReturnModule(), probe), new SetProbeFlag(Id(), "on"));
        var reader = new TaxReturnReader(kernel.Catalog, new ReadScope(TestContexts.Default.Tenant, Company, kernel, kernel, kernel.Explainer()) { Today = Dec(20) });

        var periods = await reader.PeriodsAsync(Ct);

        Assert.Contains(periods, p => p.ReturnCode == TestReturnModule.Code && p.Start == December);
        Assert.Contains(ProbeModule.Flag(Company), probe.NotLoaded);
        Assert.True(probe.Answered > 0, "After the load the probe must have read its flag and answered.");
    }

    [Fact]
    public async Task RB71_the_answer_is_the_same_as_without_the_probe()
    {
        var plain = NewKernel(TaxReturnTestData.Modules(new TestReturnModule()));
        var probed = NewKernel(TaxReturnTestData.Modules(new TestReturnModule(), new ProbeModule()), new SetProbeFlag(Id(), "on"));
        static ReadScope Scope(InMemoryKernel k) => new(TestContexts.Default.Tenant, Company, k, k, k.Explainer()) { Today = Dec(20) };

        var expected = await new TaxReturnReader(plain.Catalog, Scope(plain)).PeriodsAsync(Ct);
        var actual = await new TaxReturnReader(probed.Catalog, Scope(probed)).PeriodsAsync(Ct);

        Assert.Equal(Json(expected), Json(actual));
    }

    [ContractName("probe.set-flag")]
    public sealed record SetProbeFlag(Guid CommandId, string Value) : Command(CommandId);

    public sealed record ProbeFlag(string Value);

    /// <summary>
    /// Reads <c>probe-flag/{company}</c> in the definitions provider and returns the definitions unchanged; records the
    /// streams it saw reported as not loaded through <see cref="StreamNotLoadedException"/>, then rethrows.
    /// </summary>
    private sealed class ProbeModule : IModule
    {
        private readonly List<StreamId> _notLoaded = [];

        public string Name => "probe";

        public IReadOnlyList<StreamId> NotLoaded
        {
            get
            {
                lock (_notLoaded)
                {
                    return [.. _notLoaded];
                }
            }
        }

        public int Answered { get; private set; }

        public static StreamId Flag(CompanyId company) => StreamId.For("probe-flag", company.Value);

        public void Register(IModuleBuilder builder) => builder
            .Record<ProbeFlag>("probe-flag")
            .Handle<SetProbeFlag>((c, reads) => Decision.Save(Flag(reads.Context.Company), new ProbeFlag(c.Value)))
            .Provide(TaxReturnSlots.Definitions, new Definitions(this));

        private sealed class Definitions(ProbeModule probe) : IChainedProvider<TaxReturnDefinitionRequest, IReadOnlyList<TaxReturnDefinition>>
        {
            public IReadOnlyList<TaxReturnDefinition> Provide(TaxReturnDefinitionRequest request, IReadOnlyList<TaxReturnDefinition> previous, IReadContext reads)
            {
                try
                {
                    _ = reads.Get<ProbeFlag>(Flag(request.Company));
                }
                catch (StreamNotLoadedException missing)
                {
                    lock (probe._notLoaded)
                    {
                        probe._notLoaded.Add(missing.Stream);
                    }

                    throw;
                }

                probe.Answered++;
                return previous;
            }
        }
    }
}
