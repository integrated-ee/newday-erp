using System.Security.Cryptography;
using System.Text;

namespace NewDay.Kernel.Tests.Toy;

/// <summary>A second module that hooks into the toy module's commands, the way a localization would.</summary>
public sealed class ToyPolicyModule : IModule
{
    public const decimal LargeDeposit = 10_000m;

    public string Name => "toy-policy";

    public void Register(IModuleBuilder builder) => builder
        .Event<LargeDepositFlagged>()
        .Projection<FlagLog>("toy-policy.flags", (state, e) => e is LargeDepositFlagged f
            ? new FlagLog([.. state?.Accounts ?? [], f.AccountNo])
            : state)
        .Validate(new PositiveAmount())
        .Default(new DefaultName())
        .Contribute(new FlagLargeDeposits());

    private sealed class PositiveAmount : ICommandValidator<Deposit>
    {
        public IEnumerable<TypedError> Validate(Deposit command, IReadContext reads)
        {
            if (command.Amount <= 0)
            {
                yield return new TypedError("toy-policy.amount-not-positive", "Deposit a positive amount.", "amount", "amount-positive");
            }
        }
    }

    private sealed class DefaultName : ICommandDefaulter<OpenAccount>
    {
        public OpenAccount Default(OpenAccount command, IReadContext reads) =>
            string.IsNullOrWhiteSpace(command.Name) ? command with { Name = "Account " + command.AccountNo } : command;
    }

    private sealed class FlagLargeDeposits : IContributor<Deposit>
    {
        public Contribution Contribute(Deposit command, Decision decision, IReadContext reads) =>
            command.Amount >= LargeDeposit
                ? Contribution.None with { Events = [new EmittedEvent(StreamId.For("toy-policy.flags", "all"), new LargeDepositFlagged(command.AccountNo, command.Amount))] }
                : Contribution.None;
    }
}

[ContractName("toy-policy.large-deposit-flagged")]
public sealed record LargeDepositFlagged(string AccountNo, decimal Amount) : Event;

public sealed record FlagLog(IReadOnlyList<string> Accounts);

/// <summary>Sync reactor: every new account gets a welcome bonus deposit in the same transaction.</summary>
public sealed class WelcomeBonusModule : IModule
{
    public const decimal Bonus = 5m;

    public string Name => "toy-bonus";

    public void Register(IModuleBuilder builder) => builder.React(new GiveBonus());

    /// <summary>A command id derived from the event, so a redelivery could be recognised as a duplicate.</summary>
    public static Guid BonusId(string accountNo) =>
        new(SHA256.HashData(Encoding.UTF8.GetBytes("toy-bonus/" + accountNo)).AsSpan(0, 16));

    private sealed class GiveBonus : ISyncReactor<AccountOpened>
    {
        public IEnumerable<Command> React(AccountOpened @event, IReadContext reads) =>
            [new Deposit(BonusId(@event.AccountNo), @event.AccountNo, Bonus)];
    }
}

/// <summary>Provider slots: the core declares them, other modules fill them.</summary>
public sealed class QuoteModule : IModule
{
    public static readonly ProviderSlot<decimal, decimal> FeeSlot = ProviderSlot.Exclusive<decimal, decimal>("quote.fee");

    public static readonly ProviderSlot<decimal, string> LabelSlot = ProviderSlot.Chained<decimal, string>("quote.label", _ => "base");

    public string Name => "quote";

    public void Register(IModuleBuilder builder) => builder
        .Event<Quoted>()
        .Projection<Quoted>("quote", (_, e) => e as Quoted)
        .Handle<Quote>((c, reads) => Decision.Emit(
            StreamId.For("quote", c.CommandId),
            new Quoted(c.Amount, reads.Provide(FeeSlot, c.Amount), reads.Provide(LabelSlot, c.Amount))));
}

[ContractName("quote.quote")]
public sealed record Quote(Guid CommandId, decimal Amount) : Command(CommandId);

[ContractName("quote.quoted")]
public sealed record Quoted(decimal Amount, decimal Fee, string Label) : Event;

/// <summary>Fills the quote slots, the way a country pack fills a core slot.</summary>
public sealed class QuoteProviderModule(string suffix) : IModule
{
    public string Name => "quote-provider-" + suffix;

    public void Register(IModuleBuilder builder) => builder
        .Provide(QuoteModule.FeeSlot, new PercentFee())
        .Provide(QuoteModule.LabelSlot, new Suffix(suffix));

    private sealed class PercentFee : IProvider<decimal, decimal>
    {
        public decimal Provide(decimal request, IReadContext reads) => decimal.Round(request * 0.01m, 2);
    }

    private sealed class Suffix(string text) : IChainedProvider<decimal, string>
    {
        public string Provide(decimal request, string previous, IReadContext reads) => previous + "+" + text;
    }
}

/// <summary>Fills only the chained slot, so the exclusive one stays empty.</summary>
public sealed class LabelOnlyModule : IModule
{
    public string Name => "label-only";

    public void Register(IModuleBuilder builder) => builder.Provide(QuoteModule.LabelSlot, new Exclaim());

    private sealed class Exclaim : IChainedProvider<decimal, string>
    {
        public string Provide(decimal request, string previous, IReadContext reads) => previous + "!";
    }
}
