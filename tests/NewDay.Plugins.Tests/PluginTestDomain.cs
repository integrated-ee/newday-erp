using NewDay.Kernel;

namespace NewDay.Plugins.Tests;

// Self-contained domain module for Wasm plugin host tests (mirrors ToyModule + VersionToyModule + QuoteModule + DecisionRule).

[ContractName("toy.open-account")]
public sealed record OpenAccount(Guid CommandId, string AccountNo, string Name) : Command(CommandId);

[ContractName("toy.deposit")]
public sealed record Deposit(Guid CommandId, string AccountNo, decimal Amount) : Command(CommandId);

[ContractName("toy.account-opened")]
public sealed record AccountOpened(string AccountNo, string Name) : Event;

[ContractName("toy.deposited")]
public sealed record Deposited(string AccountNo, decimal Amount) : Event;

[ContractName("toy-policy.large-deposit-flagged")]
public sealed record LargeDepositFlagged(string AccountNo, decimal Amount) : Event;

[ContractName("toy-version.read-account")]
public sealed record ReadAccountVersion(Guid CommandId, string AccountNo, long? ExpectedVersion = null) : Command(CommandId);

[ContractName("toy-version.save-card")]
public sealed record SaveVersionCard(Guid CommandId, string CardNo, string Text) : Command(CommandId);

[ContractName("toy-version.account-version-seen")]
public sealed record AccountVersionSeen(string AccountNo, long Version, decimal? Balance) : Event;

[ContractName("toy.amount-check")]
public sealed record AmountCheck(Guid CommandId, decimal Quantity, decimal UnitPrice, decimal ExpectedTotal) : Command(CommandId);

[ContractName("toy.amount-checked")]
public sealed record AmountChecked(decimal ExpectedTotal) : Event;

[ContractName("quote.make")]
public sealed record MakeQuote(Guid CommandId, decimal Amount) : Command(CommandId);

[ContractName("quote.made")]
public sealed record QuoteMade(decimal Amount, decimal Fee, string Label) : Event;

[ContractName("rule-test.apply")]
public sealed record ApplyRuleQuote(Guid CommandId, decimal Amount) : Command(CommandId);

[ContractName("rule-test.applied")]
public sealed record RuleQuoteApplied(decimal Fee, string Note) : Event;

[ContractName("rule-test.fee-request")]
public sealed record FeeRuleRequest(CompanyId Company, decimal Amount) : IRuleRequest;

[ContractName("rule-test.fee-result")]
public sealed record FeeRuleResult(decimal Fee, string Note);

public sealed record ToyAccount(string AccountNo, string Name, decimal Balance);

public sealed record ToySettings(decimal Fee);

public sealed record VersionCard(string Text);

public sealed record FlagLog(IReadOnlyList<string> Accounts);

/// <summary>Core test module exposing accounts, settings, cards, quotes, exclusive/chained slots and a decision rule.</summary>
public sealed class PluginTestDomainModule : IModule
{
    public const string AccountCategory = "toy.account";
    public const string SettingsCategory = "toy.settings";
    public const string CardCategory = "toy-version.card";
    public const string FlagsCategory = "toy-policy.flags";
    public const string SeenCategory = "toy-version.seen";
    public const string QuoteCategory = "quote.log";

    public static readonly ProviderSlot<decimal, decimal> FeeSlot = ProviderSlot.Exclusive<decimal, decimal>("quote.fee");
    public static readonly ProviderSlot<string, string> LabelSlot = ProviderSlot.Chained<string, string>("quote.label", _ => "base");
    public static readonly ProviderSlot<FeeRuleRequest, FeeRuleResult> PricingRuleSlot =
        ProviderSlot.Chained<FeeRuleRequest, FeeRuleResult>("rule-test.pricing", r => new FeeRuleResult(Math.Round(r.Amount * 0.01m, 2), "built-in"));

    public static StreamId Account(string no) => StreamId.For(AccountCategory, no);
    public static StreamId Settings() => StreamId.For(SettingsCategory, "default");
    public static StreamId Card(string no) => StreamId.For(CardCategory, no);
    public static StreamId Flags() => StreamId.For(FlagsCategory, "all");
    public static StreamId Seen(string no) => StreamId.For(SeenCategory, no);
    public static StreamId QuoteLog(string key) => StreamId.For(QuoteCategory, key);

    public string Name => "toy";

    public void Register(IModuleBuilder builder) => builder
        .Event<AccountOpened>()
        .Event<Deposited>()
        .Event<LargeDepositFlagged>()
        .Event<AccountVersionSeen>()
        .Event<AmountChecked>()
        .Event<QuoteMade>()
        .Event<RuleQuoteApplied>()
        .Projection<ToyAccount>(AccountCategory, (s, e) => e switch
        {
            AccountOpened o => new ToyAccount(o.AccountNo, o.Name, 0m),
            Deposited d => s is null ? null : s with { Balance = s.Balance + d.Amount },
            _ => s,
        })
        .Record<ToySettings>(SettingsCategory)
        .Record<VersionCard>(CardCategory)
        .Projection<FlagLog>(FlagsCategory, (s, e) => e is LargeDepositFlagged f
            ? new FlagLog([.. (s?.Accounts ?? []), f.AccountNo])
            : s)
        .Projection<AccountVersionSeen>(SeenCategory, (s, e) => e is AccountVersionSeen a ? a : s)
        .Projection<QuoteMade>(QuoteCategory, (s, e) => e is QuoteMade q ? q : s)
        .DeclareSlot(FeeSlot)
        .DeclareSlot(LabelSlot)
        .DecisionRule(
            PricingRuleSlot,
            ModuleTexts.Of("Pricing rule", "Hinnareegel"),
            ModuleTexts.Of("Computes quote fee.", "Arvutab pakkumise tasu."))
        .Handle<OpenAccount>((c, reads) =>
            reads.Get<ToyAccount>(Account(c.AccountNo)) is not null
                ? Decision.Refuse(new TypedError("toy.account-exists", "Account already exists.", "accountNo"))
                : Decision.Emit(Account(c.AccountNo), new AccountOpened(c.AccountNo, c.Name)))
        .Handle<Deposit>((c, reads) =>
            reads.Get<ToyAccount>(Account(c.AccountNo)) is null
                ? Decision.Refuse(new TypedError("toy.account-not-found", "Account not found.", "accountNo"))
                : Decision.Emit(Account(c.AccountNo), new Deposited(c.AccountNo, c.Amount)))
        .Handle<ReadAccountVersion>((c, reads) =>
        {
            var (acc, version) = reads.GetWithVersion<ToyAccount>(Account(c.AccountNo));
            return Decision.Emit(Seen(c.AccountNo), new AccountVersionSeen(c.AccountNo, version, acc?.Balance));
        })
        .Handle<SaveVersionCard>((c, _) => Decision.Save(Card(c.CardNo), new VersionCard(c.Text)))
        .Handle<AmountCheck>((c, _) => Decision.Emit(QuoteLog(c.CommandId.ToString("N")), new AmountChecked(c.ExpectedTotal)))
        .Handle<MakeQuote>((c, reads) =>
        {
            var fee = reads.Provide(FeeSlot, c.Amount);
            var label = reads.Provide(LabelSlot, c.Amount.ToString(System.Globalization.CultureInfo.InvariantCulture));
            return Decision.Emit(QuoteLog(c.CommandId.ToString("N")), new QuoteMade(c.Amount, fee, label));
        })
        .Handle<ApplyRuleQuote>((c, reads) =>
        {
            var result = reads.Provide(PricingRuleSlot, new FeeRuleRequest(reads.Context.Company, c.Amount));
            return Decision.Emit(QuoteLog(c.CommandId.ToString("N")), new RuleQuoteApplied(result.Fee, result.Note));
        });
}
