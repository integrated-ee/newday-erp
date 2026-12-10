namespace NewDay.Kernel.Postgres.Tests;

/// <summary>A correction of the reason test module: marked <see cref="RequiresReasonAttribute"/> without a reason member.</summary>
[ContractName("reason-test.correct")]
[RequiresReason]
public sealed record CorrectThing(Guid CommandId, string Key) : Command(CommandId);

/// <summary>A credit of the reason test module whose own <see cref="Reason"/> member counts as the reason (spec PV46).</summary>
[ContractName("reason-test.credit")]
[RequiresReason(Member = nameof(Reason))]
public sealed record CreditThing(Guid CommandId, string Key, string? Reason = null) : Command(CommandId);

/// <summary>An ordinary command of the reason test module.</summary>
[ContractName("reason-test.note")]
public sealed record NoteThing(Guid CommandId, string Key) : Command(CommandId);

/// <summary>An ordinary command whose event a sync reactor answers with <see cref="CorrectThing"/> (spec PV48).</summary>
[ContractName("reason-test.trigger")]
public sealed record TriggerCorrection(Guid CommandId, string Key) : Command(CommandId);

/// <summary>
/// A marked command with its own reason member whose event a sync reactor answers with <see cref="CorrectThing"/> (also
/// marked): the follow-up is audited with the trigger's reason (year-end-close YE50, YEE26 "The follow-up's reason"; #547 m6).
/// </summary>
[ContractName("reason-test.credit-and-correct")]
[RequiresReason(Member = nameof(Reason))]
public sealed record CreditAndCorrect(Guid CommandId, string Key, string? Reason = null) : Command(CommandId);

[ContractName("reason-test.done")]
public sealed record ThingDone(string Key, string What, string? Reason) : Event;

/// <summary>
/// The reason test module: each command appends one <see cref="ThingDone"/> to <c>reason-test.thing/{key}</c>; the
/// handlers accept every actor and never look at provenance, so a refusal can only come from the kernel's reason check.
/// </summary>
public sealed class ReasonTestModule : IModule, ISyncReactor<ThingDone>
{
    public const string Category = "reason-test.thing";

    public string Name => "reason-test";

    public static StreamId Thing(string key) => StreamId.For(Category, key);

    public void Register(IModuleBuilder builder) => builder
        .Event<ThingDone>()
        .Projection<ThingDone>(Category, (_, e) => e as ThingDone)
        .Handle<CorrectThing>((c, _) => Decision.Emit(Thing(c.Key), new ThingDone(c.Key, "corrected", null)))
        .Handle<CreditThing>((c, _) => Decision.Emit(Thing(c.Key), new ThingDone(c.Key, "credited", c.Reason)))
        .Handle<NoteThing>((c, _) => Decision.Emit(Thing(c.Key), new ThingDone(c.Key, "noted", null)))
        .Handle<TriggerCorrection>((c, _) => Decision.Emit(Thing(c.Key), new ThingDone(c.Key, "trigger", null)))
        .Handle<CreditAndCorrect>((c, _) => Decision.Emit(Thing(c.Key), new ThingDone(c.Key, "credit-trigger", c.Reason)))
        .React(this);

    public IEnumerable<Command> React(ThingDone @event, IReadContext reads) => @event.What switch
    {
        "trigger" => [new CorrectThing(DerivedIds.For(reads.Context.Tenant, "reason-test", @event.Key), @event.Key + "-follow-up")],
        "credit-trigger" => [new CorrectThing(DerivedIds.For(reads.Context.Tenant, "reason-test-credit", @event.Key), @event.Key + "-follow-up")],
        _ => [],
    };
}

/// <summary>A command whose <see cref="RequiresReasonAttribute.Member"/> names no member (spec PV42).</summary>
[ContractName("reason-bad.missing-member")]
[RequiresReason(Member = "Missing")]
public sealed record MissingReasonMember(Guid CommandId, string Key) : Command(CommandId);

/// <summary>A command whose <see cref="RequiresReasonAttribute.Member"/> names a member that is not text (spec PV42).</summary>
[ContractName("reason-bad.int-member")]
[RequiresReason(Member = nameof(Count))]
public sealed record IntReasonMember(Guid CommandId, int Count) : Command(CommandId);

[ContractName("reason-bad.done")]
public sealed record BadDone(string Key) : Event;

public sealed class MissingReasonMemberModule : IModule
{
    public string Name => "reason-bad";

    public void Register(IModuleBuilder builder) => builder
        .Event<BadDone>()
        .Handle<MissingReasonMember>((c, _) => Decision.Emit(StreamId.For("reason-bad.thing", c.Key), new BadDone(c.Key)));
}

public sealed class IntReasonMemberModule : IModule
{
    public string Name => "reason-bad";

    public void Register(IModuleBuilder builder) => builder
        .Event<BadDone>()
        .Handle<IntReasonMember>((c, _) => Decision.Emit(StreamId.For("reason-bad.thing", "k"), new BadDone("k")));
}
