using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using static NewDay.Modules.TaxReturns.Tests.Reconciliation.ReconciliationKit;
using static NewDay.Modules.TaxReturns.Tests.TaxReturnTestData;

namespace NewDay.Modules.TaxReturns.Tests.Reconciliation;

/// <summary>
/// Test returns whose rules change (docs/specs/standard-reports.md SRE9, SRE10), next to those of
/// <see cref="ReconciliationReturnsModule"/> and on the same accounts. The versions of three of them have different period
/// lengths, which the conformance check of a pack refuses (vat-returns-history decision 3) and the core reads all the same.
/// Each return but <see cref="Unreconciled"/> has the check <c>out</c>.
/// </summary>
public sealed class ChangingReturnsModule : IModule
{
    /// <summary>Monthly from 1 January 2026, and quarterly from 1 August, where no quarter starts.</summary>
    public const string OffBoundary = "TOFF";

    /// <summary>Monthly from 1 January 2026, and quarterly from 1 July, where one does.</summary>
    public const string OnBoundary = "TBND";

    /// <summary>Quarterly from 1 January 2026, and monthly from 1 August, inside a quarter.</summary>
    public const string Shorter = "TSHO";

    /// <summary>Monthly from 1 January 2026. Its box NOTE, which no check counts, shows the 24 % sales once <see cref="Noted"/> is set.</summary>
    public const string Rewritten = "TNEW";

    /// <summary>Monthly from 1 January 2026, with a settlement setup that has no checks.</summary>
    public const string Unreconciled = "TSET";

    /// <summary>Set after a filing, it stands for an update of the pack that declares more in the same period.</summary>
    public bool Noted { get; set; }

    public string Name => "changing-returns";

    /// <summary>The company of <see cref="NeutralBooks"/> with these returns too, after <paramref name="more"/>.</summary>
    public static async Task<InMemoryKernel> KernelAsync(ChangingReturnsModule returns, params Command[] more)
    {
        var kernel = new InMemoryKernel(ModuleCatalog.Build([.. NeutralBooks.Modules(), returns]));
        await GivenAsync(kernel, Company, [.. NeutralBooks.Setup(), .. more]);
        return kernel;
    }

    private static Dictionary<string, string> Labels(string text) => new(StringComparer.Ordinal) { ["en"] = text, ["et"] = text };

    private static TaxReturnBox Sales(string code, decimal rate) =>
        new(code, Labels(code), [new TaxReturnLineRule(TaxDirection.Sales, TaxReturnMeasure.Base, [TaxTreatment.Normal], Rate: rate)]);

    private static TaxReturnDefinition Definition(string code, int months, DateOnly from, bool noted = false) => new(
        code,
        Labels("Test return " + code),
        months,
        from,
        TestReturnModule.FormatCode,
        [
            Sales("BASE", 24m),
            Sales("NOTE", noted ? 24m : 99m), // nothing is sold at 99 %
            new TaxReturnBox("OUT", Labels("OUT"), Formula: [new TaxReturnTerm("BASE", 0.24m)], Clamp: TaxReturnClamp.None),
        ],
        []);

    public void Register(IModuleBuilder builder) => builder
        .Provide(TaxReturnSlots.Definitions, new Definitions(this))
        .Provide(TaxReturnSlots.Settlement, new Setups());

    private sealed class Definitions(ChangingReturnsModule returns) : IChainedProvider<TaxReturnDefinitionRequest, IReadOnlyList<TaxReturnDefinition>>
    {
        private static readonly DateOnly January = new(2026, 1, 1);

        private static readonly DateOnly July = new(2026, 7, 1);

        private static readonly DateOnly August = new(2026, 8, 1);

        public IReadOnlyList<TaxReturnDefinition> Provide(TaxReturnDefinitionRequest request, IReadOnlyList<TaxReturnDefinition> previous, IReadContext reads) =>
        [
            .. previous,
            Definition(OffBoundary, 1, January), Definition(OffBoundary, 3, August),
            Definition(OnBoundary, 1, January), Definition(OnBoundary, 3, July),
            Definition(Shorter, 3, January), Definition(Shorter, 1, August),
            Definition(Rewritten, 1, January, returns.Noted),
            Definition(Unreconciled, 1, January),
        ];
    }

    private sealed class Setups : IChainedProvider<TaxSettlementRequest, TaxSettlementSetup?>
    {
        private static readonly TaxReturnTerm[] OutputBox = [new TaxReturnTerm("OUT", 1m)];

        private static readonly TaxReconciliationRule Check =
            new(ReconciliationReturnsModule.Out, Labels("Output tax"), OutputBox, [NeutralBooks.OutputTax, NeutralBooks.SelfAssessedTax], -1m);

        public TaxSettlementSetup? Provide(TaxSettlementRequest request, TaxSettlementSetup? previous, IReadContext reads) => request.ReturnCode switch
        {
            OffBoundary or OnBoundary or Shorter or Rewritten => new TaxSettlementSetup(NeutralBooks.Authority, NeutralBooks.Rounding, OutputBox, [Check]),
            Unreconciled => new TaxSettlementSetup(NeutralBooks.Authority, NeutralBooks.Rounding, OutputBox, []),
            _ => previous,
        };
    }
}
