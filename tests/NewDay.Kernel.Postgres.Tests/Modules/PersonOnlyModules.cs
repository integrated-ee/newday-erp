using System.Globalization;

namespace NewDay.Kernel.Postgres.Tests;

// The test module of issue #813 (person-only commands). Every handler but RefusedThing's accepts every actor, so a
// refusal can only come from the kernel's checks (person-only, step-up, reason) or from the rule a test names.

/// <summary>Declared with its own code and rule, as <c>vat.file-return</c> is (<c>vat.person-required</c>, <c>file-by-person</c>).</summary>
[ContractName("person-only-test.file")]
[RequiresSignedInPerson(PersonOnlyTestModule.PersonRequired, PersonOnlyTestModule.PersonRule)]
public sealed record FileThing(Guid CommandId, string Key) : Command(CommandId);

/// <summary>Declared without arguments: the kernel's default refusal.</summary>
[ContractName("person-only-test.default")]
[RequiresSignedInPerson]
public sealed record DefaultThing(Guid CommandId, string Key) : Command(CommandId);

/// <summary>Not declared: anyone may run it.</summary>
[ContractName("person-only-test.ordinary")]
public sealed record OrdinaryThing(Guid CommandId, string Key) : Command(CommandId);

/// <summary>Declared and a step-up command, as <c>year-end.hard-close</c> is.</summary>
[ContractName("person-only-test.final")]
[RequiresRecentSignIn]
[RequiresSignedInPerson(PersonOnlyTestModule.PersonRequired, PersonOnlyTestModule.PersonRule)]
public sealed record FinalThing(Guid CommandId, string Key) : Command(CommandId);

/// <summary>Declared and needing a reason, as <c>year-end.reopen</c> is.</summary>
[ContractName("person-only-test.reasoned")]
[RequiresReason]
[RequiresSignedInPerson(PersonOnlyTestModule.PersonRequired, PersonOnlyTestModule.PersonRule)]
public sealed record ReasonedThing(Guid CommandId, string Key) : Command(CommandId);

/// <summary>Declared; its handler refuses every call, so a person-only refusal of it shows the check ran before the handler.</summary>
[ContractName("person-only-test.refused")]
[RequiresSignedInPerson(PersonOnlyTestModule.PersonRequired, PersonOnlyTestModule.PersonRule)]
public sealed record RefusedThing(Guid CommandId, string Key) : Command(CommandId);

/// <summary>
/// An ordinary command whose event a sync reactor answers: at <paramref name="Depth"/> 1 with the command named by
/// <paramref name="Then"/> (<see cref="PersonOnlyTestModule.Follow"/>), at a greater depth with another trigger one level
/// lower. So a trigger of depth 2 adds the named command as a follow-up of a follow-up.
/// </summary>
[ContractName("person-only-test.trigger")]
public sealed record TriggerThing(Guid CommandId, string Key, int Depth, string Then) : Command(CommandId);

/// <summary>What a command of the test module did, in <c>person-only-test.thing/{key}</c>.</summary>
[ContractName("person-only-test.done")]
public sealed record PersonOnlyThingDone(string Key, string What, int Depth, string Then) : Event;

/// <summary>The <c>person-only-test</c> module.</summary>
public sealed class PersonOnlyTestModule : IModule, ISyncReactor<PersonOnlyThingDone>
{
    public const string Category = "person-only-test.thing";

    /// <summary>The module's own code of the declared commands, as a localization's <c>vat.person-required</c>.</summary>
    public const string PersonRequired = "person-only-test.person-required";

    public const string PersonRule = "file-by-person";

    public const string HandlerRefused = "person-only-test.handler-refused";

    /// <summary>The follow-ups a trigger can end in, by <see cref="TriggerThing.Then"/>.</summary>
    public static class Follow
    {
        public const string File = "file";
        public const string Default = "default";
        public const string Ordinary = "ordinary";
        public const string Final = "final";
    }

    public string Name => "person-only-test";

    public static StreamId Thing(string key) => StreamId.For(Category, key);

    /// <summary>The key of the follow-up a trigger with <paramref name="key"/> ends in.</summary>
    public static string FollowUpKey(string key) => key + "-follow-up";

    public void Register(IModuleBuilder builder) => builder
        .Event<PersonOnlyThingDone>()
        .Projection<PersonOnlyThingDone>(Category, (_, e) => e as PersonOnlyThingDone)
        .Handle<FileThing>((c, _) => Decision.Emit(Thing(c.Key), new PersonOnlyThingDone(c.Key, Follow.File, 0, "")))
        .Handle<DefaultThing>((c, _) => Decision.Emit(Thing(c.Key), new PersonOnlyThingDone(c.Key, Follow.Default, 0, "")))
        .Handle<OrdinaryThing>((c, _) => Decision.Emit(Thing(c.Key), new PersonOnlyThingDone(c.Key, Follow.Ordinary, 0, "")))
        .Handle<FinalThing>((c, _) => Decision.Emit(Thing(c.Key), new PersonOnlyThingDone(c.Key, Follow.Final, 0, "")))
        .Handle<ReasonedThing>((c, _) => Decision.Emit(Thing(c.Key), new PersonOnlyThingDone(c.Key, "reasoned", 0, "")))
        .Handle<RefusedThing>((_, _) => Decision.Refuse(new TypedError(HandlerRefused, "The test handler refuses every call.", rule: "handler")))
        .Handle<TriggerThing>((c, _) => Decision.Emit(Thing(c.Key), new PersonOnlyThingDone(c.Key, "trigger", c.Depth, c.Then)))
        .React(this);

    public IEnumerable<Command> React(PersonOnlyThingDone @event, IReadContext reads)
    {
        if (@event.What != "trigger")
        {
            return [];
        }

        var id = DerivedIds.For(reads.Context.Tenant, "person-only-test", @event.Key, @event.Depth.ToString(CultureInfo.InvariantCulture));
        if (@event.Depth > 1)
        {
            // The hop keeps the key (its event is the trigger stream's next one), so every depth ends in FollowUpKey(key).
            return [new TriggerThing(id, @event.Key, @event.Depth - 1, @event.Then)];
        }

        var key = FollowUpKey(@event.Key);
        return @event.Then switch
        {
            Follow.File => [new FileThing(id, key)],
            Follow.Default => [new DefaultThing(id, key)],
            Follow.Final => [new FinalThing(id, key)],
            _ => [new OrdinaryThing(id, key)],
        };
    }
}
