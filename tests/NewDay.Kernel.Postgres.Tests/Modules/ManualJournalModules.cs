namespace NewDay.Kernel.Postgres.Tests;

/// <summary>A command of the class manual-journal (spec docs/specs/agent-journals.md, #1105): draws <c>MJ-n</c> and emits <see cref="ManualPosted"/>.</summary>
[ContractName("manual-test.post")]
[ConsequenceClass(ConsequenceClass.ManualJournal)]
public sealed record PostManual(Guid CommandId, string Text) : Command(CommandId);

/// <summary>An ordinary command whose sync reactor adds a <see cref="PostManual"/>.</summary>
[ContractName("manual-test.trigger")]
public sealed record TriggerManual(Guid CommandId) : Command(CommandId);

[ContractName("manual-test.posted")]
public sealed record ManualPosted(string No, string Text) : Event;

[ContractName("manual-test.triggered")]
public sealed record ManualTriggered(Guid Id) : Event;

/// <summary>The <c>manual-test</c> module. Its handlers accept every actor, so only the kernel holds a command.</summary>
public sealed class ManualJournalTestModule : IModule, ISyncReactor<ManualTriggered>
{
    public const string Series = "manual-test";

    public string Name => "manual-test";

    public void Register(IModuleBuilder builder) => builder
        .Event<ManualPosted>()
        .Event<ManualTriggered>()
        .Projection<ManualPosted>("manual-test.journal", (_, e) => e as ManualPosted)
        .Projection<ManualTriggered>("manual-test.trigger", (_, e) => e as ManualTriggered)
        .Handle<PostManual>((c, _) => Decision.WithNumber(Series, no => Decision.Emit(StreamId.For("manual-test.journal", no.Value), new ManualPosted(no.Value, c.Text))))
        .Handle<TriggerManual>((c, _) => Decision.Emit(StreamId.For("manual-test.trigger", c.CommandId), new ManualTriggered(c.CommandId)))
        .React(this);

    public IEnumerable<Command> React(ManualTriggered @event, IReadContext reads) =>
        [new PostManual(DerivedIds.For(reads.Context.Tenant, "manual-test", @event.Id.ToString("D")), "follow-up")];
}
