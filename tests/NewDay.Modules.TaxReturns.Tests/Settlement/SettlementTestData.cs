using System.Globalization;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;
using static NewDay.Modules.TaxReturns.Tests.TaxReturnTestData;

namespace NewDay.Modules.TaxReturns.Tests.Settlement;

/// <summary>
/// Test definition TSET of spec slice-4/vat-settlement §4 (V30–V33) and test settlement setups, written as a localization
/// would write them: data only. TSET declares the output tax (charged sales tax and self-assessed tax) and the input tax
/// (charged and self-assessed) as lines boxes, and PAY / REF as the positive / negative part of OUT − IN.
/// </summary>
public sealed class SettlementTestModule(bool offerTset, params (string ReturnCode, TaxSettlementSetup Setup)[] setups) : IModule
{
    public const string Code = "TSET";

    /// <summary>The authority account of the core test setups: an existing pack account (the core test is country-neutral).</summary>
    public const string Authority = "1300";

    private static Dictionary<string, string> Labels(string en, string et) => new(StringComparer.Ordinal) { ["en"] = en, ["et"] = et };

    public static TaxReturnDefinition Definition { get; } = new(
        Code,
        Labels("Settlement test return", "Tasaarvelduse testdeklaratsioon"),
        1,
        new DateOnly(2026, 1, 1),
        TestReturnModule.FormatCode,
        [
            new("OUT", Labels("Output tax", "Väljundmaks"),
            [
                new TaxReturnLineRule(TaxDirection.Sales, TaxReturnMeasure.Tax, [TaxTreatment.Normal]),
                new TaxReturnLineRule(TaxDirection.Purchase, TaxReturnMeasure.Tax, [TaxTreatment.ReverseCharge]),
            ]),
            new("IN", Labels("Input tax", "Sisendmaks"),
                [new TaxReturnLineRule(TaxDirection.Purchase, TaxReturnMeasure.Tax, [TaxTreatment.Normal, TaxTreatment.ReverseCharge])]),
            new("PAY", Labels("Payable", "Tasumisele"), Formula: [new TaxReturnTerm("OUT", 1m), new TaxReturnTerm("IN", -1m)], Clamp: TaxReturnClamp.PositivePart),
            new("REF", Labels("Refundable", "Tagastamisele"), Formula: [new TaxReturnTerm("OUT", 1m), new TaxReturnTerm("IN", -1m)], Clamp: TaxReturnClamp.NegativePart),
        ],
        []);

    /// <summary>TSET's setup: authority 1300, rounding 4900, payable PAY − REF.</summary>
    public static TaxSettlementSetup TsetSetup(string authority = Authority) =>
        new(authority, EstonianAccounts.Rounding, [new TaxReturnTerm("PAY", 1m), new TaxReturnTerm("REF", -1m)]);

    public string Name => "test-settlement";

    public void Register(IModuleBuilder builder)
    {
        if (offerTset)
        {
            builder.Provide(TaxReturnSlots.Definitions, new Definitions());
        }

        builder.Provide(TaxReturnSlots.Settlement, new Setups(setups));
    }

    private sealed class Definitions : IChainedProvider<TaxReturnDefinitionRequest, IReadOnlyList<TaxReturnDefinition>>
    {
        public IReadOnlyList<TaxReturnDefinition> Provide(TaxReturnDefinitionRequest request, IReadOnlyList<TaxReturnDefinition> previous, IReadContext reads) =>
            [.. previous, Definition];
    }

    private sealed class Setups((string ReturnCode, TaxSettlementSetup Setup)[] setups) : IChainedProvider<TaxSettlementRequest, TaxSettlementSetup?>
    {
        public TaxSettlementSetup? Provide(TaxSettlementRequest request, TaxSettlementSetup? previous, IReadContext reads)
        {
            foreach (var (code, setup) in setups)
            {
                if (code == request.ReturnCode)
                {
                    return setup;
                }
            }

            return previous;
        }
    }
}

/// <summary>Asks the settlement slot (spec V9) and records the answer.</summary>
[ContractName("probe.settlement-setup")]
public sealed record ProbeSettlement(Guid CommandId, string Country, string ReturnCode) : Command(CommandId);

/// <summary>The settlement slot's answer: the accounts and the payable terms as <c>box:factor</c>, or nulls for none.</summary>
[ContractName("probe.settlement-setup-answered")]
public sealed record SettlementAnswered(string? Authority, string? Rounding, IReadOnlyList<string>? Payable) : Event;

public sealed record ProbeSettlementState(int Count);

public sealed class SettlementProbeModule : IModule
{
    public string Name => "probe-settlement";

    public void Register(IModuleBuilder builder) => builder
        .Event<SettlementAnswered>()
        .Projection<ProbeSettlementState>("probe-settlement.answers", (s, _) => new ProbeSettlementState((s?.Count ?? 0) + 1))
        .Handle<ProbeSettlement>((c, reads) =>
        {
            var setup = reads.Provide(TaxReturnSlots.Settlement, new TaxSettlementRequest(reads.Context.Company, c.Country, c.ReturnCode));
            return Decision.Emit(
                StreamId.For("probe-settlement.answers", c.CommandId),
                new SettlementAnswered(
                    setup?.AuthorityAccount,
                    setup?.RoundingAccount,
                    setup is null ? null : [.. setup.Payable.Select(t => string.Create(CultureInfo.InvariantCulture, $"{t.Box}:{t.Factor:0.##}"))]));
        });
}

/// <summary>Helpers of the settlement tests.</summary>
public static class SettlementTestData
{
    public const string Authority = EstonianAccounts.TaxAuthority;

    public const string Input = EstonianAccounts.VatDeductible;

    public const string Output = EstonianAccounts.VatPayable;

    public const string SelfAssessed = EstonianAccounts.ReverseChargeVatPayable;

    public const string Rounding = EstonianAccounts.Rounding;

    /// <summary>The tax accounts of the Estonian pack.</summary>
    public static readonly string[] TaxAccounts = [Input, Output, SelfAssessed];

    /// <summary>The modules of a company that files KMD (no test definition).</summary>
    public static IModule[] EstonianModules(params IModule[] more) => TaxReturnTestData.Modules(more);

    public static InMemoryKernel EstonianKernel(params Command[] more) => NewKernel(EstonianModules(), more);

    public static InMemoryKernel KmdNovember(params Command[] more) => EstonianKernel([.. NovemberDocuments(), .. more]);

    /// <summary>V1's settlement lines of KMD November, in the specified order.</summary>
    public static TaxSettlementLine[] NovemberLines(string authority = Authority) =>
        [L(Input, -609.60m), L(Output, 585.00m), L(SelfAssessed, 312.00m), L(authority, -287.40m)];

    public static TaxSettlementLine L(string account, decimal amount) => new(account, amount);

    public static TaxSettlementLine[] Negated(IEnumerable<TaxSettlementLine> lines) => [.. lines.Select(l => l with { Amount = -l.Amount })];

    /// <summary>The one <c>vat.return-settled</c> of a result.</summary>
    public static TaxReturnSettled Settled(ExecutionResult result) => OneEvent<TaxReturnSettled>(result);

    /// <summary>The one <c>vat.settlement-reversed</c> of a result.</summary>
    public static TaxSettlementReversed Reversed(ExecutionResult result) => OneEvent<TaxSettlementReversed>(result);

    public static IEnumerable<Event> EventsOf(ExecutionResult result) => result.Events.Select(e => e.Event);

    /// <summary>The ledger balance of an account over every committed entry (0 when it has none).</summary>
    public static decimal Balance(InMemoryKernel kernel, string account) => LedgerAssert.TrialBalance(kernel).GetValueOrDefault(account);

    /// <summary>The balances of the tax accounts and the authority account.</summary>
    public static (decimal Input, decimal Output, decimal SelfAssessed, decimal Authority) Balances(InMemoryKernel kernel) =>
        (Balance(kernel, Input), Balance(kernel, Output), Balance(kernel, SelfAssessed), Balance(kernel, Authority));

    /// <summary>The lines of a journal entry as settlement lines (account, amount), in order.</summary>
    public static TaxSettlementLine[] LinesOf(JournalEntry entry) => [.. entry.Lines.Select(l => new TaxSettlementLine(l.Account, l.Amount.Amount))];

    /// <summary>Fails unless <paramref name="result"/> posted exactly one entry: on <paramref name="date"/>, numbered <paramref name="documentNo"/>, with <paramref name="lines"/> in order.</summary>
    public static void OneEntry(ExecutionResult result, DateOnly date, string documentNo, IReadOnlyList<TaxSettlementLine> lines)
    {
        var entry = Assert.Single(result.JournalEntries);
        Assert.Equal((date, documentNo), (entry.PostingDate, entry.DocumentNo));
        Assert.Equal(Json(lines), Json(LinesOf(entry)));
    }

    /// <summary>The contract names of a result's events, in order.</summary>
    public static string[] Names(ExecutionResult result) => [.. result.Events.Select(e => ContractNameAttribute.Of(e.Event.GetType()) ?? e.Event.GetType().Name)];

    public static string Text2(decimal amount) => amount.ToString("0.00", CultureInfo.InvariantCulture);

    public static PostSalesInvoice SaleToD(DateOnly date, decimal price) => Sale(CustomerD, date, Services(1m, price));

    public static PostPurchaseInvoice PurchaseFromV(string number, DateOnly documentDate, DateOnly postingDate, decimal price) =>
        Purchase(VendorV, number, documentDate, postingDate, Bought(1m, price));
}
