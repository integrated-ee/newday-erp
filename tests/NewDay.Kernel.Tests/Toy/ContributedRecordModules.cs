using NewDay.Kernel.Testing;

namespace NewDay.Kernel.Tests.Toy;

// Toy modules for Contribution.Records (#523 review finding M3): a contributor that saves versions of its own
// module's records after the handler's decision, and misuse contributors that save into a category that is not a
// record category or into a record the kernel owns.

/// <summary>How many deposits were made and their total: a record the contributing module owns.</summary>
public sealed record ToyTally(int Deposits, decimal Total);

/// <summary>The account of the last deposit: a record saved blind (without reading it first).</summary>
public sealed record ToyStamp(string LastAccountNo);

/// <summary>
/// Counts every <see cref="Deposit"/> in its own record <see cref="Tally"/>: the contributor reads the tally and saves
/// the next version, the way Manufacturing saves its production movement row of a subcontract receipt.
/// </summary>
public sealed class ToyTallyModule : IModule
{
    public const string Category = "toy-tally";

    public string Name => "toy-tally";

    public static StreamId Tally => StreamId.For(Category, "all");

    public void Register(IModuleBuilder builder) => builder
        .Record<ToyTally>(Category)
        .Contribute(new CountDeposit());

    private sealed class CountDeposit : IContributor<Deposit>
    {
        public Contribution Contribute(Deposit command, Decision decision, IReadContext reads)
        {
            var tally = reads.Get<ToyTally>(Tally);
            return Contribution.None with
            {
                Records = [new RecordWrite(Tally, new ToyTally((tally?.Deposits ?? 0) + 1, (tally?.Total ?? 0m) + command.Amount))],
            };
        }
    }
}

/// <summary>Saves <see cref="Stamp"/> on every deposit without reading it: a blind whole-state save.</summary>
public sealed class ToyStampModule : IModule
{
    public const string Category = "toy-stamp";

    public string Name => "toy-stamp";

    public static StreamId Stamp => StreamId.For(Category, "last");

    public void Register(IModuleBuilder builder) => builder
        .Record<ToyStamp>(Category)
        .Contribute(new StampDeposit());

    private sealed class StampDeposit : IContributor<Deposit>
    {
        public Contribution Contribute(Deposit command, Decision decision, IReadContext reads) =>
            Contribution.None with { Records = [new RecordWrite(Stamp, new ToyStamp(command.AccountNo))] };
    }
}

/// <summary>Where <see cref="ToyRecordTrespassModule"/> saves its contributed record.</summary>
public enum RecordTrespass
{
    /// <summary>Into a category no module registered at all.</summary>
    UnregisteredCategory,

    /// <summary>Into the toy account's event stream (an event category, not a record category).</summary>
    EventStream,

    /// <summary>Into the tenant's feature set record, which the kernel owns.</summary>
    KernelFeatureSet,

    /// <summary>Into the tenant's release ring record, which the kernel owns.</summary>
    KernelReleaseRing,
}

/// <summary>
/// A module whose contributors misuse <see cref="Contribution.Records"/>, on a module's command (<see cref="Deposit"/>)
/// and on a kernel command (<see cref="EnableFeature"/>). It registers a record category of its own, so a refusal is
/// about where it saved, not about the module having no records.
/// </summary>
/// <param name="where">Where the contributors save.</param>
public sealed class ToyRecordTrespassModule(RecordTrespass where) : IModule
{
    public const string OwnCategory = "toy-trespass";

    public const string NowhereCategory = "toy-nowhere";

    public string Name => "toy-trespass";

    public static RecordWrite WriteFor(RecordTrespass where, string accountNo) => where switch
    {
        RecordTrespass.UnregisteredCategory => new RecordWrite(StreamId.For(NowhereCategory, "x"), new ToyTally(1, 1m)),
        RecordTrespass.EventStream => new RecordWrite(ToyModule.Account(accountNo), new ToyAccount(accountNo, "Hijacked", 1_000_000m)),
        RecordTrespass.KernelFeatureSet => new RecordWrite(FeatureFlags.RecordOf(TestContexts.Default.Tenant), new FeatureSetState(["toy.smuggled"])),
        _ => new RecordWrite(FeatureFlags.RingRecordOf(TestContexts.Default.Tenant), new ReleaseRingState(ReleaseRing.Canary)),
    };

    public void Register(IModuleBuilder builder) => builder
        .Record<ToyTally>(OwnCategory)
        .Contribute(new OnDeposit(where))
        .Contribute(new OnEnableFeature(where));

    private sealed class OnDeposit(RecordTrespass where) : IContributor<Deposit>
    {
        public Contribution Contribute(Deposit command, Decision decision, IReadContext reads) =>
            Contribution.None with { Records = [WriteFor(where, command.AccountNo)] };
    }

    private sealed class OnEnableFeature(RecordTrespass where) : IContributor<EnableFeature>
    {
        public Contribution Contribute(EnableFeature command, Decision decision, IReadContext reads) =>
            Contribution.None with { Records = [WriteFor(where, "A1")] };
    }
}
