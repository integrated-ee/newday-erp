namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// Spec docs/specs/policy-order-totals.md (#566) decision 1, review of #574 (m2): a facts declaration on a command no
/// installed module handles would never be derived, so the catalog refuses to build; on a handled command it builds.
/// </summary>
public sealed class PolicyFactsUnhandledCommandTests
{
    [Fact]
    public void Facts_declared_on_a_command_no_module_handles_are_refused_at_catalog_build()
    {
        var refused = Assert.Throws<ModuleCatalogException>(() => ModuleCatalog.Build([new PayTestModule(), new OrphanFactsModule()]));

        Assert.Contains(refused.Problems, p => p.Contains("facts-orphan.facts", StringComparison.Ordinal)
            && p.Contains("facts-orphan.unhandled", StringComparison.Ordinal)
            && p.Contains("no installed module handles", StringComparison.Ordinal));
    }

    [Fact]
    public void Facts_declared_on_a_handled_command_build()
    {
        var catalog = ModuleCatalog.Build([new PayTestModule(), new HandledFactsModule()]);

        Assert.Contains(catalog.PolicyFacts(typeof(Pay)), d => d.ContractName == "facts-orphan.facts");
    }

    /// <summary>Declares facts on <see cref="UnhandledCommand"/>, which no module handles.</summary>
    private sealed class OrphanFactsModule : IModule
    {
        public string Name => "facts-orphan";

        public void Register(IModuleBuilder builder) => builder.PolicyFacts(new Facts());

        private sealed class Facts : IPolicyFacts<UnhandledCommand, OrphanFacts>
        {
            public OrphanFacts Derive(UnhandledCommand decided, IReadContext reads) => new(decided.Amount);
        }
    }

    /// <summary>Declares the same facts record on <c>pay-test.pay</c>, which <see cref="PayTestModule"/> handles.</summary>
    private sealed class HandledFactsModule : IModule
    {
        public string Name => "facts-orphan";

        public void Register(IModuleBuilder builder) => builder.PolicyFacts(new Facts());

        private sealed class Facts : IPolicyFacts<Pay, OrphanFacts>
        {
            public OrphanFacts Derive(Pay decided, IReadContext reads) => new(decided.Amount);
        }
    }
}

/// <summary>A command no test module handles.</summary>
[ContractName("facts-orphan.unhandled")]
public sealed record UnhandledCommand(Guid CommandId, decimal Amount) : Command(CommandId);

/// <summary>A facts record for <see cref="PolicyFactsUnhandledCommandTests"/>.</summary>
[ContractName("facts-orphan.facts")]
[Label("en", "Orphan facts")]
[Label("et", "Orvud faktid")]
public sealed record OrphanFacts([Label("en", "Orphan amount"), Label("et", "Orbsumma")] decimal OrphanAmount);
