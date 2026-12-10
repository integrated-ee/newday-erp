using System.Globalization;

namespace NewDay.Kernel.Testing;

/// <summary>
/// The warning fixture's codes (spec <c>docs/specs/command-warnings.md</c>, "Test data"): two warnings and two refusals,
/// each with en/et texts so the texts invariant holds for them.
/// </summary>
public static class WarningFixtureErrors
{
    /// <summary>A deposit (or opening) above 1 000. Field <c>amount</c>, rule <c>large-amount</c>; args <c>amount</c> and, with a receipt, <c>receipt</c>.</summary>
    [Text("en", "A large deposit of {amount:amount}[ (receipt {receipt})].")]
    [Text("et", "Suur sissemakse {amount:amount}[ (kviitung {receipt})].")]
    public const string LargeDeposit = "warnfx.large-deposit";

    /// <summary>A deposit (or opening) above 10 000. Field <c>amount</c>, rule <c>very-large</c>; no args.</summary>
    [Text("en", "A very large deposit.")]
    [Text("et", "Väga suur sissemakse.")]
    public const string VeryLarge = "warnfx.very-large";

    /// <summary>A refusal: the account does not exist. Field <c>accountNo</c>, rule <c>account-exists</c>; arg <c>accountNo</c>.</summary>
    [Text("en", "Account {accountNo} does not exist.")]
    [Text("et", "Kontot {accountNo} pole.")]
    public const string AccountNotFound = "warnfx.account-not-found";

    /// <summary>A refusal: the account exists already. Field <c>accountNo</c>, rule <c>account-unique</c>; arg <c>accountNo</c>.</summary>
    [Text("en", "Account {accountNo} already exists.")]
    [Text("et", "Konto {accountNo} on juba olemas.")]
    public const string AccountExists = "warnfx.account-exists";
}

/// <summary>Opens a fixture account with an opening deposit; warns like a deposit on <paramref name="Opening"/>.</summary>
/// <param name="CommandId">The command id.</param>
/// <param name="AccountNo">The account number.</param>
/// <param name="Opening">The opening deposit.</param>
[ContractName("warnfx.open-account")]
public sealed record WarnOpenAccount(Guid CommandId, string AccountNo, decimal Opening = 0) : Command(CommandId);

/// <summary>
/// A deposit to a fixture account: warns above 1 000 and again above 10 000; draws a receipt of series
/// <see cref="WarningFixture.Series"/> when <paramref name="Receipt"/> is set (the warning names it); with
/// <paramref name="FollowUp"/> a sync reactor answers it with a follow-up deposit of that amount (derived id).
/// </summary>
/// <param name="CommandId">The command id.</param>
/// <param name="AccountNo">The account number.</param>
/// <param name="Amount">The amount.</param>
/// <param name="Receipt">Draw a receipt number.</param>
/// <param name="FollowUp">The amount of a follow-up deposit, or null for none.</param>
[ContractName("warnfx.deposit")]
public sealed record WarnDeposit(Guid CommandId, string AccountNo, decimal Amount, bool Receipt = false, decimal? FollowUp = null) : Command(CommandId);

/// <summary>A fixture account was opened.</summary>
/// <param name="AccountNo">The account number.</param>
/// <param name="Opening">The opening deposit.</param>
[ContractName("warnfx.account-opened")]
public sealed record WarnAccountOpened(string AccountNo, decimal Opening) : Event;

/// <summary>A deposit was made to a fixture account.</summary>
/// <param name="AccountNo">The account number.</param>
/// <param name="Amount">The amount.</param>
/// <param name="Receipt">The receipt number drawn, or null.</param>
/// <param name="DepositId">The deposit's command id (the follow-up's id derives from it).</param>
/// <param name="FollowUp">The follow-up amount, or null.</param>
[ContractName("warnfx.deposited")]
public sealed record WarnDeposited(string AccountNo, decimal Amount, string? Receipt, Guid DepositId, decimal? FollowUp) : Event;

/// <summary>A fixture account's state.</summary>
/// <param name="AccountNo">The account number.</param>
/// <param name="Balance">The balance.</param>
public sealed record WarnAccount(string AccountNo, decimal Balance);

/// <summary>The warning fixture's names and its own warning table.</summary>
public static class WarningFixture
{
    /// <summary>The receipt number series (prefix <c>R-</c>).</summary>
    public const string Series = "WR";

    /// <summary>The account stream category.</summary>
    public const string Category = "warn-account";

    /// <summary>The stream of an account: <c>warn-account/{accountNo}</c>.</summary>
    /// <param name="accountNo">The account number.</param>
    public static StreamId Account(string accountNo) => StreamId.For(Category, accountNo);

    /// <summary>The command that defines the receipt series <see cref="Series"/> with prefix <c>R-</c>.</summary>
    public static DefineNumberSeries DefineSeries() => new(Guid.NewGuid(), Series, "R-", 0);

    /// <summary>The fixture's own warning table: the shipped table and the fixture's two warnings.</summary>
    public static IReadOnlyList<WarningRule> Warnings { get; } =
    [
        .. ShippedWarnings.All,
        new WarningRule(WarningFixtureErrors.LargeDeposit, [new WarningArg("amount", WarningArgKind.Amount), new WarningArg("receipt", WarningArgKind.Number)]),
        new WarningRule(WarningFixtureErrors.VeryLarge, []),
    ];
}

/// <summary>
/// The warning fixture module <c>warnfx</c> (spec <c>docs/specs/command-warnings.md</c>, "Test data"), self-contained: its
/// own account stream <c>warn-account/{accountNo}</c>, the receipt series <see cref="WarningFixture.Series"/>, and a sync
/// reactor for follow-up deposits. Shared by the kernel, PostgreSQL and host tests.
/// </summary>
public sealed class WarningFixtureModule : IModule, ISyncReactor<WarnDeposited>
{
    /// <inheritdoc />
    public string Name => "warnfx";

    /// <inheritdoc />
    public void Register(IModuleBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder
            .Event<WarnAccountOpened>()
            .Event<WarnDeposited>()
            .Projection<WarnAccount>(WarningFixture.Category, (state, e) => e switch
            {
                WarnAccountOpened o => new WarnAccount(o.AccountNo, o.Opening),
                WarnDeposited d => state! with { Balance = state.Balance + d.Amount },
                _ => state,
            })
            .Handle<WarnOpenAccount>(Open)
            .Handle<WarnDeposit>(Deposit)
            .React(this);
    }

    /// <inheritdoc />
    public IEnumerable<Command> React(WarnDeposited @event, IReadContext reads)
    {
        ArgumentNullException.ThrowIfNull(@event);
        ArgumentNullException.ThrowIfNull(reads);
        return @event.FollowUp is { } amount
            ? [new WarnDeposit(DerivedIds.For(reads.Context.Tenant, "warnfx-follow-up", @event.DepositId.ToString("N")), @event.AccountNo, amount)]
            : [];
    }

    private static Decision Open(WarnOpenAccount c, IReadContext reads)
    {
        if (reads.Get<WarnAccount>(WarningFixture.Account(c.AccountNo)) is not null)
        {
            return Decision.Refuse(new TypedError(
                WarningFixtureErrors.AccountExists, $"Account {c.AccountNo} already exists.", "accountNo", "account-unique", args: ErrorArgs.Of(("accountNo", c.AccountNo))));
        }

        return Warn(Decision.Emit(WarningFixture.Account(c.AccountNo), new WarnAccountOpened(c.AccountNo, c.Opening)), c.Opening, null);
    }

    private static Decision Deposit(WarnDeposit c, IReadContext reads)
    {
        if (reads.Get<WarnAccount>(WarningFixture.Account(c.AccountNo)) is null)
        {
            return Decision.Refuse(new TypedError(
                WarningFixtureErrors.AccountNotFound, $"Account {c.AccountNo} does not exist.", "accountNo", "account-exists", args: ErrorArgs.Of(("accountNo", c.AccountNo))));
        }

        Decision Make(string? receipt) =>
            Warn(Decision.Emit(WarningFixture.Account(c.AccountNo), new WarnDeposited(c.AccountNo, c.Amount, receipt, c.CommandId, c.FollowUp)), c.Amount, receipt);

        return c.Receipt ? Decision.WithNumber(WarningFixture.Series, no => Make(no.Value)) : Make(null);
    }

    private static Decision Warn(Decision decision, decimal amount, string? receipt)
    {
        if (amount > 1000m)
        {
            var text = amount.ToString(CultureInfo.InvariantCulture);
            decision = decision.AndWarn(new TypedError(
                WarningFixtureErrors.LargeDeposit,
                receipt is null ? $"A large deposit of {text}." : $"A large deposit of {text} (receipt {receipt}).",
                "amount",
                "large-amount",
                args: ErrorArgs.Of(("amount", text), ("receipt", receipt))));
        }

        if (amount > 10000m)
        {
            decision = decision.AndWarn(new TypedError(WarningFixtureErrors.VeryLarge, "A very large deposit.", "amount", "very-large"));
        }

        return decision;
    }
}
