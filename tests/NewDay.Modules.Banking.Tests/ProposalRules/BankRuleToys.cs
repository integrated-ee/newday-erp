using System.Collections.Concurrent;
using NewDay.Kernel;
using NewDay.Modules.Payments;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;

namespace NewDay.Modules.Banking.Tests.ProposalRules;

/// <summary>One call of a toy bank provider: the provider, the request, the answer before it and its answer (null when it threw).</summary>
public sealed record BankAsk(string Provider, BankEntryProposalRequest Request, BankEntryProposalResult Previous, BankEntryProposalResult? Result);

/// <summary>Counts every call of the providers of <see cref="BankRuleToys"/> (G-TOY-BANK's spy).</summary>
public sealed class BankSpy
{
    private readonly ConcurrentQueue<BankAsk> _asks = new();

    public IReadOnlyList<BankAsk> Asks => [.. _asks];

    public int this[string provider] => _asks.Count(a => a.Provider == provider);

    public int AllCalls => _asks.Count;

    public void Hit(BankAsk ask) => _asks.Enqueue(ask);

    public void Reset() => _asks.Clear();
}

/// <summary><c>toy.set-bank-hint</c>: saves <c>toy-bank-hint/{company}:{bankReference}</c>.</summary>
[ContractName("toy.set-bank-hint")]
public sealed record SetToyBankHint(Guid CommandId, string BankReference, BankProposedMatch Match) : Command(CommandId);

/// <summary>The state of <c>toy-bank-hint/{company}:{bankReference}</c> (G-TOY-BANK).</summary>
public sealed record ToyBankHint(BankProposedMatch Match);

/// <summary>
/// G-TOY-BANK of docs/specs/bank-entry-rules.md: the test module <c>toy.bank-rules</c> with the rule providers the
/// scenarios name on <c>bank.entry-proposal</c>. Each records its calls in a <see cref="BankSpy"/>.
/// </summary>
public sealed class BankRuleToys(BankSpy spy) : IModule
{
    public const string ModuleName = "toy.bank-rules";

    public const string HintCategory = "toy-bank-hint";

    /// <summary>The text <c>toy.throws</c> throws; it must never reach a refusal (BER28).</summary>
    public const string ThrowSecret = "secret bank provider detail 4c9e";

    public const string Hint = "toy.hint";
    public const string Pass = "toy.pass";
    public const string None = "toy.none";
    public const string WrongDirection = "toy.wrong-direction";
    public const string OverApply = "toy.over-apply";
    public const string WriteOff = "toy.write-off";
    public const string ExternalRule = "toy.external-rule";
    public const string FreeRule = "toy.free-rule";
    public const string ClosedDoc = "toy.closed-doc";
    public const string Throws = "toy.throws";

    /// <summary>Customer C and vendor V of G-BANK (BankTestData's ids; this file is also compiled into the inbox tests).</summary>
    public static readonly Guid CustomerC = new("00000000-0000-4000-8000-00000000b0c1");

    public static readonly Guid VendorV = new("00000000-0000-4000-8000-00000000b0e1");

    /// <summary>The rule code <c>toy.free-rule</c> answers: provider-chosen text, here an IBAN (check 2, BER23).</summary>
    public const string FreeRuleCode = "ee471000001020145685";

    /// <summary>The providers with their English titles ("Toy hint", "Toy pass", and so on).</summary>
    public static readonly (string Name, string Title)[] Providers =
    [
        (Hint, "Toy hint"), (Pass, "Toy pass"), (None, "Toy none"), (WrongDirection, "Toy wrong direction"), (OverApply, "Toy over-apply"),
        (WriteOff, "Toy write-off"), (ExternalRule, "Toy external rule"), (FreeRule, "Toy free rule"), (ClosedDoc, "Toy closed doc"), (Throws, "Toy throws"),
    ];

    public static StreamId HintOf(CompanyId company, string bankReference) => StreamId.For(HintCategory, company.Value.ToString("D") + ":" + bankReference);

    public string Name => ModuleName;

    private static RuleProviderDefinition Def(string name)
    {
        var title = Providers.Single(p => p.Name == name).Title;
        return new(name, ModuleTexts.Of(title, title), ModuleTexts.Of(title + ".", title + "."));
    }

    private static PartyRef C(Guid id) => SalesStreams.Party(id);

    private static BankEntryProposalResult Map(BankEntryProposalResult previous, Func<BankProposedMatch, BankProposedMatch> change) =>
        previous.Match is { } match ? new BankEntryProposalResult(change(match)) : previous;

    public void Register(IModuleBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var slot = BankSlots.EntryProposal;
        builder
            .Record<ToyBankHint>(HintCategory)
            .Handle<SetToyBankHint>((c, reads) => Decision.Save(HintOf(reads.Context.Company, c.BankReference), new ToyBankHint(c.Match)))
            .Rule(slot, Def(Hint), new Toy(spy, Hint, (r, p, reads) =>
                r.BankReference is { } reference && reads.Get<ToyBankHint>(HintOf(r.Company, reference)) is { } hint ? new BankEntryProposalResult(hint.Match) : p))
            .Rule(slot, Def(Pass), new Toy(spy, Pass, (_, p, _) => p))
            .Rule(slot, Def(None), new Toy(spy, None, (_, _, _) => new BankEntryProposalResult(null)))
            .Rule(slot, Def(WrongDirection), new Toy(spy, WrongDirection, (_, _, _) =>
                new BankEntryProposalResult(new BankProposedMatch(BankProposalKind.RecordMade, PendingBank.Custom, PurchaseStreams.Party(VendorV), null, []))))
            // BERE2: each application fits the entry on its own (check 5 passes); together they exceed it by 1.00 (check 6).
            .Rule(slot, Def(OverApply), new Toy(spy, OverApply, (r, p, _) => r.Amount > 0
                ? new BankEntryProposalResult(new BankProposedMatch(BankProposalKind.RecordReceived, PendingBank.Custom, C(CustomerC), null, [new PaymentApplication("SI-1", r.Amount), new PaymentApplication("SI-2", 1.00m)]))
                : p))
            .Rule(slot, Def(WriteOff), new Toy(spy, WriteOff, (_, p, _) =>
                Map(p, m => m with { Applications = [.. m.Applications.Select(a => a with { WriteOffRemainder = true })] })))
            .Rule(slot, Def(ExternalRule), new Toy(spy, ExternalRule, (_, p, _) => Map(p, m => m with { Rule = PendingBank.External })))
            .Rule(slot, Def(FreeRule), new Toy(spy, FreeRule, (_, p, _) => Map(p, m => m with { Rule = FreeRuleCode })))
            .Rule(slot, Def(ClosedDoc), new Toy(spy, ClosedDoc, (r, p, _) => r.Amount > 0
                ? new BankEntryProposalResult(new BankProposedMatch(BankProposalKind.RecordReceived, PendingBank.Custom, C(CustomerC), null, [new PaymentApplication("SI-1", 0.01m)]))
                : p))
            .Rule(slot, Def(Throws), new Toy(spy, Throws, (_, _, _) => throw new InvalidOperationException(ThrowSecret)));
    }

    private sealed class Toy(BankSpy spy, string name, Func<BankEntryProposalRequest, BankEntryProposalResult, IReadContext, BankEntryProposalResult> answer)
        : IChainedProvider<BankEntryProposalRequest, BankEntryProposalResult>
    {
        public BankEntryProposalResult Provide(BankEntryProposalRequest request, BankEntryProposalResult previous, IReadContext reads)
        {
            BankEntryProposalResult? result = null;
            try
            {
                result = answer(request, previous, reads);
                return result;
            }
            finally
            {
                spy.Hit(new BankAsk(name, request, previous, result));
            }
        }
    }
}
