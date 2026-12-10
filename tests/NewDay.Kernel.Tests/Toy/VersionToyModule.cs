namespace NewDay.Kernel.Tests.Toy;

// #640: a toy module that reads with IReadContext.GetWithVersion, so the kernel tests can see the version a handler saw
// (it carries it in an event) and whether a stale expected version is refused. It reads ToyModule's event-stream
// accounts and its own versioned record, a card, so both meanings of "version" (events held, saves made) are covered.

/// <summary>Reads toy account <paramref name="AccountNo"/> with GetWithVersion; refuses when <paramref name="ExpectedVersion"/> is set and differs.</summary>
[ContractName("toy-version.read-account")]
public sealed record ReadAccountVersion(Guid CommandId, string AccountNo, long? ExpectedVersion = null) : Command(CommandId);

/// <summary>Reads card <paramref name="CardNo"/> (a versioned record) with GetWithVersion.</summary>
[ContractName("toy-version.read-card")]
public sealed record ReadCardVersion(Guid CommandId, string CardNo) : Command(CommandId);

/// <summary>Saves a new version of card <paramref name="CardNo"/>.</summary>
[ContractName("toy-version.save-card")]
public sealed record SaveVersionCard(Guid CommandId, string CardNo, string Text) : Command(CommandId);

/// <summary>Reads toy account <paramref name="AccountNo"/> twice in one handler, with Get and with GetWithVersion.</summary>
[ContractName("toy-version.read-account-both")]
public sealed record ReadAccountBothWays(Guid CommandId, string AccountNo) : Command(CommandId);

/// <summary>Reads a toy account's stream asking for the card state type: a handler bug the kernel must not hide.</summary>
[ContractName("toy-version.read-account-as-card")]
public sealed record ReadAccountAsCard(Guid CommandId, string AccountNo) : Command(CommandId);

/// <summary>What <see cref="ReadAccountVersion"/> saw: the account's version and balance (null when it does not exist).</summary>
[ContractName("toy-version.account-version-seen")]
public sealed record AccountVersionSeen(string AccountNo, long Version, decimal? Balance) : Event;

/// <summary>What <see cref="ReadCardVersion"/> saw: the card's version and text (null when it does not exist).</summary>
[ContractName("toy-version.card-version-seen")]
public sealed record CardVersionSeen(string CardNo, long Version, string? Text) : Event;

/// <summary>A versioned toy card.</summary>
public sealed record VersionCard(string Text);

/// <summary>The last version a read command saw for one key.</summary>
public sealed record VersionSeenLog(long LastVersion, int Reads);

public sealed class VersionToyModule : IModule
{
    public const string CardCategory = "toy-version.card";

    public const string SeenCategory = "toy-version.seen";

    public const string Stale = "toy-version.stale";

    public string Name => "toy-version";

    public static StreamId Card(string no) => StreamId.For(CardCategory, no);

    public static StreamId Seen(string no) => StreamId.For(SeenCategory, no);

    public static TypedError StaleError(string no, long expected, long actual) =>
        new(Stale, FormattableString.Invariant($"Account {no} is at version {actual}, not {expected}."), "expectedVersion", "version-current",
            new SuggestedCommand("toy-version.read-account", "Read the account again."));

    public void Register(IModuleBuilder builder) => builder
        .Event<AccountVersionSeen>()
        .Event<CardVersionSeen>()
        .Record<VersionCard>(CardCategory)
        .Projection<VersionSeenLog>(SeenCategory, (state, e) => e switch
        {
            AccountVersionSeen a => new VersionSeenLog(a.Version, (state?.Reads ?? 0) + 1),
            CardVersionSeen c => new VersionSeenLog(c.Version, (state?.Reads ?? 0) + 1),
            _ => state,
        })
        .Handle<ReadAccountVersion>(ReadAccount)
        .Handle<ReadCardVersion>((c, reads) =>
        {
            var (card, version) = reads.GetWithVersion<VersionCard>(Card(c.CardNo));
            return Decision.Emit(Seen("card:" + c.CardNo), new CardVersionSeen(c.CardNo, version, card?.Text));
        })
        .Handle<SaveVersionCard>((c, _) => Decision.Save(Card(c.CardNo), new VersionCard(c.Text)))
        .Handle<ReadAccountBothWays>((c, reads) =>
        {
            var account = reads.Get<ToyAccount>(ToyModule.Account(c.AccountNo));
            var (_, version) = reads.GetWithVersion<ToyAccount>(ToyModule.Account(c.AccountNo));
            return Decision.Emit(Seen(c.AccountNo), new AccountVersionSeen(c.AccountNo, version, account?.Balance));
        })
        .Handle<ReadAccountAsCard>((c, reads) =>
        {
            var (_, version) = reads.GetWithVersion<VersionCard>(ToyModule.Account(c.AccountNo));
            return Decision.Emit(Seen(c.AccountNo), new AccountVersionSeen(c.AccountNo, version, null));
        });

    private static Decision ReadAccount(ReadAccountVersion c, IReadContext reads)
    {
        var (account, version) = reads.GetWithVersion<ToyAccount>(ToyModule.Account(c.AccountNo));
        return c.ExpectedVersion is { } expected && expected != version
            ? Decision.Refuse(StaleError(c.AccountNo, expected, version))
            : Decision.Emit(Seen(c.AccountNo), new AccountVersionSeen(c.AccountNo, version, account?.Balance));
    }
}
