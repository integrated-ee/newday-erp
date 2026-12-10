namespace NewDay.Kernel.Postgres.Tests;

// Test modules of spec docs/specs/slice-4/personal-data.md PD80 (decision 12 (z)). Two modules register the command name
// pd-ambiguous.register for different types; a catalog of each is built in the same process, so the registry the kernel
// resolves an approval's stored command with cannot map the name to exactly one type. The names are used by these
// modules only, so the ambiguity they leave in the process touches no other test.

/// <summary>Registers a person by name: the name is personal data of the person (the type the kernel under test installs).</summary>
[ContractName(PdAmbiguousModule.RegisterName)]
public sealed record AmbiguousRegisterPerson(
    Guid CommandId,
    Guid PersonId,
    [PersonalData(PdModule.PersonKind, nameof(PersonId))] string Name) : Command(CommandId);

/// <summary>Registers a person by name under a contract name no other type uses (the control of PD80).</summary>
[ContractName(PdAmbiguousModule.RegisterUniqueName)]
public sealed record UniqueRegisterPerson(
    Guid CommandId,
    Guid PersonId,
    [PersonalData(PdModule.PersonKind, nameof(PersonId))] string Name) : Command(CommandId);

/// <summary>The same contract name as <see cref="AmbiguousRegisterPerson"/>, another type: its text is not personal data.</summary>
[ContractName(PdAmbiguousModule.RegisterName)]
public sealed record AmbiguousRegisterLabel(Guid CommandId, Guid PersonId, string Label) : Command(CommandId);

/// <summary>A person was registered (names no one).</summary>
[ContractName("pd-ambiguous.registered")]
public sealed record AmbiguousPersonRegistered(Guid PersonId) : Event;

/// <summary>A label was registered (names no one).</summary>
[ContractName("pd-ambiguous-other.registered")]
public sealed record AmbiguousLabelRegistered(Guid PersonId, string Label) : Event;

/// <summary>The module the kernel under test installs: <see cref="AmbiguousRegisterPerson"/> and <see cref="UniqueRegisterPerson"/>.</summary>
public sealed class PdAmbiguousModule : IModule
{
    public const string RegisterName = "pd-ambiguous.register";

    public const string RegisterUniqueName = "pd-ambiguous.register-unique";

    public const string Category = "pd-ambiguous.person";

    public string Name => "pd-ambiguous";

    public static StreamId Person(Guid id) => StreamId.For(Category, id);

    public void Register(IModuleBuilder builder) => builder
        .Event<AmbiguousPersonRegistered>()
        .Projection<AmbiguousPersonRegistered>(Category, (state, e) => e as AmbiguousPersonRegistered ?? state)
        .Handle<AmbiguousRegisterPerson>((c, _) => Decision.Emit(Person(c.PersonId), new AmbiguousPersonRegistered(c.PersonId)))
        .Handle<UniqueRegisterPerson>((c, _) => Decision.Emit(Person(c.PersonId), new AmbiguousPersonRegistered(c.PersonId)));
}

/// <summary>Another module registering <see cref="PdAmbiguousModule.RegisterName"/> for <see cref="AmbiguousRegisterLabel"/>; only its catalog is built.</summary>
public sealed class PdAmbiguousOtherModule : IModule
{
    public const string Category = "pd-ambiguous-other.label";

    public string Name => "pd-ambiguous-other";

    public void Register(IModuleBuilder builder) => builder
        .Event<AmbiguousLabelRegistered>()
        .Projection<AmbiguousLabelRegistered>(Category, (state, e) => e as AmbiguousLabelRegistered ?? state)
        .Handle<AmbiguousRegisterLabel>((c, _) => Decision.Emit(StreamId.For(Category, c.PersonId), new AmbiguousLabelRegistered(c.PersonId, c.Label)));
}
