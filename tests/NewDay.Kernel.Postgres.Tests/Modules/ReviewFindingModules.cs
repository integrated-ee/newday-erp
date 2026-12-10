using System.Security.Cryptography;
using System.Text;
using NewDay.Kernel.Tests.Toy;

namespace NewDay.Kernel.Postgres.Tests;

// Toy modules for the kernel part 2 review findings: a sync projection keyed by caller-supplied text
// (so a key can be invalid), blind folds versus folds the deciding command read, and a read model
// whose fold can be made to throw.

// ---- tags: a sync projection keyed by event text -----------------------------------------------------

/// <summary>Appends a tag event into the source's stream; does not read the tag's count row (a blind fold).</summary>
[ContractName("toy-tags.apply")]
public sealed record ApplyTag(Guid CommandId, string Source, string Tag) : Command(CommandId);

/// <summary>Asks for a tag; a sync reactor follows up with <see cref="ApplyTag"/> in the same plan.</summary>
[ContractName("toy-tags.request")]
public sealed record RequestTag(Guid CommandId, string Source, string Tag) : Command(CommandId);

/// <summary>Reads the tag's count row and records what it saw.</summary>
[ContractName("toy-tags.check")]
public sealed record CheckTag(Guid CommandId, string Source, string Tag) : Command(CommandId);

[ContractName("toy-tags.applied")]
public sealed record TagApplied(string Source, string Tag) : Event;

[ContractName("toy-tags.requested")]
public sealed record TagRequested(string Source, string Tag) : Event;

[ContractName("toy-tags.checked")]
public sealed record TagChecked(string Source, string Tag, int Count) : Event;

/// <summary>How many tag events a source appended.</summary>
public sealed record ToyTagSource(int Events);

/// <summary>How many times a tag was applied (sync projection row <c>toy-tags.count/{tag}</c>).</summary>
public sealed record ToyTagCount(int Count);

/// <summary>
/// Tags: <see cref="TagApplied"/> folds into the sync row <c>toy-tags.count/{tag}</c>, keyed by the tag
/// text as given (the tag "skip" returns a null key and is not counted). Sources are separate streams,
/// so two plans on different sources share only the count row.
/// </summary>
public sealed class ToyTagsModule : IModule
{
    public const string SourceCategory = "toy-tags.source";

    public const string CountCategory = "toy-tags.count";

    public const string SkippedTag = "skip";

    public string Name => "toy-tags";

    public static StreamId Source(string source) => StreamId.For(SourceCategory, source);

    public static StreamId Count(string tag) => StreamId.For(CountCategory, tag);

    /// <summary>The follow-up id the reactor derives from a request.</summary>
    public static Guid FollowUpId(string source, string tag) =>
        new(SHA256.HashData(Encoding.UTF8.GetBytes("toy-tags/" + source + "/" + tag)).AsSpan(0, 16));

    public void Register(IModuleBuilder builder) => builder
        .Event<TagApplied>()
        .Event<TagRequested>()
        .Event<TagChecked>()
        .Projection<ToyTagSource>(SourceCategory, (state, _) => new ToyTagSource((state?.Events ?? 0) + 1))
        .SyncProjection<TagApplied, ToyTagCount>(CountCategory, e => e.Tag == SkippedTag ? null : e.Tag, (row, _) => new ToyTagCount((row?.Count ?? 0) + 1))
        .Handle<ApplyTag>((c, _) => Decision.Emit(Source(c.Source), new TagApplied(c.Source, c.Tag)))
        .Handle<RequestTag>((c, _) => Decision.Emit(Source(c.Source), new TagRequested(c.Source, c.Tag)))
        .Handle<CheckTag>((c, reads) =>
            Decision.Emit(Source(c.Source), new TagChecked(c.Source, c.Tag, reads.Get<ToyTagCount>(Count(c.Tag))?.Count ?? 0)))
        .React(new FollowUp());

    private sealed class FollowUp : ISyncReactor<TagRequested>
    {
        public IEnumerable<Command> React(TagRequested @event, IReadContext reads) =>
            [new ApplyTag(FollowUpId(@event.Source, @event.Tag), @event.Source, @event.Tag)];
    }
}

// ---- a read model whose fold can throw -------------------------------------------------------------------

/// <summary>Whether <see cref="ToyFragileModule"/>'s fold throws on an unlucky deposit; models "a bug, then a fixed definition".</summary>
public sealed class FragileSwitch
{
    public bool Broken { get; set; } = true;
}

/// <summary>
/// Read model <see cref="Model"/>: deposits per account and a counter of every event (key
/// <see cref="ToyBalancesModule.CounterKey"/>). While its switch is broken, the fold throws on a
/// deposit of exactly <see cref="Unlucky"/>.
/// </summary>
/// <param name="fragile">The switch; null for a fold that never throws.</param>
public sealed class ToyFragileModule(FragileSwitch? fragile = null) : IModule
{
    public const string Model = "toy-fragile.deposits";

    public const decimal Unlucky = 13m;

    public string Name => "toy-fragile";

    public void Register(IModuleBuilder builder) => builder.ReadModel<ToyBalanceRow>(Model, 1, (recorded, rows) =>
    {
        if (recorded.Event is Deposited { Amount: Unlucky } && fragile is { Broken: true })
        {
            throw new InvalidOperationException("The fragile fold does not like 13.");
        }

        var counter = rows.Get(ToyBalancesModule.CounterKey);
        rows.Put(ToyBalancesModule.CounterKey, new ToyBalanceRow(0m, (counter?.Movements ?? 0) + 1));
        if (recorded.Event is Deposited d)
        {
            var row = rows.Get(d.AccountNo) ?? new ToyBalanceRow(0m, 0);
            rows.Put(d.AccountNo, new ToyBalanceRow(row.Balance + d.Amount, row.Movements + 1));
        }
    });
}
