namespace NewDay.Kernel.Postgres.Tests;

/// <summary>An ordinary command whose sync reactor turns the second person off (spec docs/specs/second-person-setting.md SP3).</summary>
[ContractName("second-person-test.trigger")]
public sealed record TriggerSecondPersonOff(Guid CommandId) : Command(CommandId);

[ContractName("second-person-test.triggered")]
public sealed record SecondPersonOffTriggered(Guid Id) : Event;

/// <summary>The <c>second-person-test</c> module.</summary>
public sealed class SecondPersonTestModule : IModule, ISyncReactor<SecondPersonOffTriggered>
{
    private const string Category = "second-person-test.trigger";

    public string Name => "second-person-test";

    public void Register(IModuleBuilder builder) => builder
        .Event<SecondPersonOffTriggered>()
        .Projection<SecondPersonOffTriggered>(Category, (_, e) => e as SecondPersonOffTriggered)
        .Handle<TriggerSecondPersonOff>((c, _) => Decision.Emit(StreamId.For(Category, c.CommandId), new SecondPersonOffTriggered(c.CommandId)))
        .React(this);

    public IEnumerable<Command> React(SecondPersonOffTriggered @event, IReadContext reads) =>
        [new SetSecondPerson(DerivedIds.For(reads.Context.Tenant, "second-person-test", @event.Id.ToString("D")), false)];
}
