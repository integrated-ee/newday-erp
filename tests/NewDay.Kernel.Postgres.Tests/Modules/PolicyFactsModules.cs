using System.Collections.Concurrent;

namespace NewDay.Kernel.Postgres.Tests;

// G-PAY of spec docs/specs/policy-order-totals.md (#566), "Givens": the pay-test module extended with a fee record per
// account, pay-test.set-fee, and a test-only facts declaration on pay-test.pay: PayTestFacts (pay-test.facts) with
// total = amount + the account's fee (0 without a fee record; the read of an absent record is recorded at version 0) and
// tier = the reference's first three characters (null without a reference). Deriving for account BOOM, or with a
// negative fee, throws. Registered only when PayTestModule is built with fees or facts, so every other policy test keeps
// exactly its module.
//
// Beyond the spec: DeriveCalls counts each Derive per command id, so a test can prove that facts were not derived at all
// for a command (decision 3 "Not wanted, not computed"). Counting by the test's own fresh command ids keeps parallel
// tests apart.

/// <summary>Sets (saves) an account's payment fee.</summary>
[ContractName("pay-test.set-fee")]
public sealed record SetPayFee(Guid CommandId, string Account, decimal Fee) : Command(CommandId);

/// <summary>An account's fee (record <c>pay-test.fee/{account}</c>).</summary>
public sealed record FeeState(decimal Fee);

/// <summary>The policy facts of <c>pay-test.pay</c> (G-PAY).</summary>
/// <param name="Total">The amount plus the account's fee.</param>
/// <param name="Tier">The reference's first three characters; null without a reference.</param>
[ContractName("pay-test.facts")]
[Label("en", "Payment figures")]
[Label("et", "Makse näitajad")]
public sealed record PayTestFacts(
    [Label("en", "Total"), Label("et", "Kokku")] decimal Total,
    [Label("en", "Tier"), Label("et", "Tase"), Option("INV", "en", "Invoice"), Option("INV", "et", "Arve"), Option("ORD", "en", "Order"), Option("ORD", "et", "Tellimus")] string? Tier);

/// <summary>The fee and facts parts of the pay-test module (policy-order-totals G-PAY).</summary>
public static class PayFacts
{
    public const string FeeCategory = "pay-test.fee";

    /// <summary>The account whose facts cannot be derived (POT53).</summary>
    public const string Boom = "BOOM";

    /// <summary>How often <see cref="Deriver.Derive"/> ran per command id (test probe, not part of the spec).</summary>
    public static ConcurrentDictionary<Guid, int> DeriveCalls { get; } = new();

    public static StreamId Fee(string account) => StreamId.For(FeeCategory, account);

    /// <summary>How often the facts of this command were derived so far.</summary>
    public static int Derived(Guid commandId) => DeriveCalls.GetValueOrDefault(commandId);

    public static void RegisterFees(IModuleBuilder builder) => builder
        .Record<FeeState>(FeeCategory)
        .Handle<SetPayFee>((c, _) => Decision.Save(Fee(c.Account), new FeeState(c.Fee)));

    public static void RegisterFacts(IModuleBuilder builder) => builder.PolicyFacts(new Deriver());

    public static void RegisterFactsV2(IModuleBuilder builder) => builder.PolicyFacts(new DeriverV2());

    /// <summary>The account whose payments the opt-in sync reactor refuses (POTE11, POT9 variant).</summary>
    public const string Refused = "REFUSE";

    /// <summary>The refusal the opt-in sync reactor raises.</summary>
    public const string ReactorRefusedCode = "pay-test.reactor-refused";

    public const string ReactorRefusedRule = "reactor-allows";

    /// <summary>
    /// Registers a sync reactor on <c>pay-test.paid</c> that, for account <see cref="Refused"/>, throws a
    /// <see cref="RuleRefusedException"/> (as a nested rule ask would) and otherwise returns no follow-ups.
    /// </summary>
    public static void RegisterRefusingReactor(IModuleBuilder builder) => builder.React<Paid>(new RefusingReactor());

    private sealed class RefusingReactor : ISyncReactor<Paid>
    {
        public IEnumerable<Command> React(Paid @event, IReadContext reads) =>
            @event.Account == Refused
                ? throw new RuleRefusedException(new TypedError(ReactorRefusedCode, $"Payments from {Refused} are refused by the reactor.", "account", ReactorRefusedRule))
                : [];
    }

    /// <summary>The facts the spec gives for a payment and a fee (the expected values, computed independently).</summary>
    public static PayTestFacts Expected(decimal amount, decimal fee, string? reference) =>
        new(amount + fee, reference is null ? null : reference[..Math.Min(3, reference.Length)]);

    /// <summary>The G-PAY derivation.</summary>
    public sealed class Deriver : IPolicyFacts<Pay, PayTestFacts>
    {
        public PayTestFacts Derive(Pay decided, IReadContext reads)
        {
            DeriveCalls.AddOrUpdate(decided.CommandId, 1, (_, n) => n + 1);
            if (decided.Account == Boom)
            {
                throw new InvalidOperationException("pay-test.facts cannot be derived for account BOOM.");
            }

            var fee = reads.Get<FeeState>(Fee(decided.Account))?.Fee ?? 0m;
            if (fee < 0m)
            {
                throw new InvalidOperationException("pay-test.facts cannot be derived with a negative fee.");
            }

            return new PayTestFacts(decided.Amount + fee, decided.Reference is { } r ? r[..Math.Min(3, r.Length)] : null);
        }
    }
}

/// <summary>An upgraded <c>pay-test.facts</c> with a further member <c>fee</c> (POT58: "another member set").</summary>
[ContractName("pay-test.facts")]
[Label("en", "Payment figures")]
[Label("et", "Makse näitajad")]
public sealed record PayTestFactsV2(
    [Label("en", "Total"), Label("et", "Kokku")] decimal Total,
    [Label("en", "Tier"), Label("et", "Tase"), Option("INV", "en", "Invoice"), Option("INV", "et", "Arve"), Option("ORD", "en", "Order"), Option("ORD", "et", "Tellimus")] string? Tier,
    [Label("en", "Fee"), Label("et", "Tasu")] decimal Fee);

/// <summary>The upgraded derivation: the same total and tier, and the fee.</summary>
public sealed class DeriverV2 : IPolicyFacts<Pay, PayTestFactsV2>
{
    public PayTestFactsV2 Derive(Pay decided, IReadContext reads)
    {
        var fee = reads.Get<FeeState>(PayFacts.Fee(decided.Account))?.Fee ?? 0m;
        return new PayTestFactsV2(decided.Amount + fee, decided.Reference is { } r ? r[..Math.Min(3, r.Length)] : null, fee);
    }
}

// ---- POT5: facts declarations the catalog must refuse, and ones it must accept --------------------------------------------

/// <summary>A facts record with a list member (refused: scalars only).</summary>
[ContractName("facts-bad.list")]
[Label("en", "List facts")]
[Label("et", "Loendi näitajad")]
public sealed record ListFacts([Label("en", "Amounts"), Label("et", "Summad")] List<decimal> Amounts);

/// <summary>A facts record with a free-text string member (refused: a string fact is a code).</summary>
[ContractName("facts-bad.text")]
[Label("en", "Text facts")]
[Label("et", "Teksti näitajad")]
public sealed record FreeTextFacts([Label("en", "Note"), Label("et", "Märkus")] string Note);

/// <summary>A facts record with a double member (refused: money is decimal).</summary>
[ContractName("facts-bad.double")]
[Label("en", "Double facts")]
[Label("et", "Double näitajad")]
public sealed record DoubleFacts([Label("en", "Ratio"), Label("et", "Suhe")] double Ratio);

/// <summary>A nested record, for <see cref="NestedFacts"/>.</summary>
public sealed record FactsPart(decimal Value);

/// <summary>A facts record with a nested object member (refused: scalars only).</summary>
[ContractName("facts-bad.nested")]
[Label("en", "Nested facts")]
[Label("et", "Pesastatud näitajad")]
public sealed record NestedFacts([Label("en", "Part"), Label("et", "Osa")] FactsPart Part);

/// <summary>A facts record whose member has no labels (refused: en and et labels on every member).</summary>
[ContractName("facts-bad.unlabelled")]
[Label("en", "Unlabelled facts")]
[Label("et", "Sildita näitajad")]
public sealed record UnlabelledFacts(decimal Value);

/// <summary>A facts record without a contract name (refused).</summary>
[Label("en", "Nameless facts")]
[Label("et", "Nimetu näitajad")]
public sealed record NamelessFacts([Label("en", "Value"), Label("et", "Väärtus")] decimal Value);

/// <summary>Module A's facts on <c>pay-test.pay</c> with a member <c>netTotal</c>.</summary>
[ContractName("facts-a.facts")]
[Label("en", "A facts")]
[Label("et", "A näitajad")]
public sealed record FactsA([Label("en", "Net total"), Label("et", "Netosumma")] decimal NetTotal);

/// <summary>Module B's facts on <c>pay-test.pay</c>, also with a member <c>netTotal</c> (refused: a clash).</summary>
[ContractName("facts-b.facts")]
[Label("en", "B facts")]
[Label("et", "B näitajad")]
public sealed record FactsB([Label("en", "Net total"), Label("et", "Netosumma")] decimal NetTotal);

/// <summary>
/// A facts record with every allowed kind of member, one of which (<c>amount</c>) shares its name with a member of
/// <c>pay-test.pay</c>: accepted (decision 1, review B1).
/// </summary>
[ContractName("facts-ok.facts")]
[Label("en", "Allowed facts")]
[Label("et", "Lubatud näitajad")]
public sealed record AllowedFacts(
    [Label("en", "Amount"), Label("et", "Summa"), Money("currency")] decimal Amount,
    [Label("en", "Currency"), Label("et", "Valuuta"), Option("EUR", "en", "Euro"), Option("EUR", "et", "Euro")] string Currency,
    [Label("en", "Base amount"), Label("et", "Põhisumma"), Money("currency")] decimal? BaseAmount,
    [Label("en", "Lines"), Label("et", "Ridu")] int Lines,
    [Label("en", "Any line"), Label("et", "Mõni rida")] int? AnyLines,
    [Label("en", "Large"), Label("et", "Suur")] bool Large,
    [Label("en", "Known"), Label("et", "Teada")] bool? Known,
    [Label("en", "Date"), Label("et", "Kuupäev")] DateOnly Date,
    [Label("en", "Due"), Label("et", "Tähtaeg")] DateOnly? Due,
    [Label("en", "Kind"), Label("et", "Liik"), Option("a", "en", "A"), Option("a", "et", "A")] string? Kind);

/// <summary>A test module that declares one facts record on <c>pay-test.pay</c>, whatever its shape.</summary>
/// <typeparam name="TFacts">The facts record.</typeparam>
/// <param name="name">The module name (the facts record's contract name starts with it).</param>
/// <param name="derive">The derivation.</param>
public sealed class FactsDeclaringModule<TFacts>(string name, Func<Pay, TFacts> derive) : IModule
    where TFacts : class
{
    public string Name => name;

    public void Register(IModuleBuilder builder) => builder.PolicyFacts(new Facts(derive));

    private sealed class Facts(Func<Pay, TFacts> derive) : IPolicyFacts<Pay, TFacts>
    {
        public TFacts Derive(Pay decided, IReadContext reads) => derive(decided);
    }
}
