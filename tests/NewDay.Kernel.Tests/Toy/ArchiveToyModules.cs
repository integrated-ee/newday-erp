using NewDay.Kernel.Testing;

namespace NewDay.Kernel.Tests.Toy;

// The toy module of docs/specs/company-archive.md (#699), "Test data": one company-scoped command, toy.note (text),
// which emits toy.noted into the company's own notes stream. Shared with the PostgreSQL kernel tests.

/// <summary>A note in the company of the command context.</summary>
[ContractName("toy.note")]
public sealed record ToyNote(Guid CommandId, string Text) : Command(CommandId);

/// <summary>A note was taken.</summary>
[ContractName("toy.noted")]
public sealed record ToyNoted(string Text) : Event;

/// <summary>The notes of one company: the last text and how many.</summary>
public sealed record ToyNoteState(string LastText, int Count);

/// <summary>Asks whether another company is archived (a handler reading <see cref="CompanyArchive.IsArchived"/>).</summary>
[ContractName("toy.probe-archive")]
public sealed record ProbeArchive(Guid CommandId, Guid Company) : Command(CommandId);

/// <summary>What a probe saw.</summary>
[ContractName("toy.archive-probed")]
public sealed record ArchiveProbed(Guid Company, bool Archived) : Event;

/// <summary>Companies A, B and C of the test tenant and their contexts.</summary>
public static class ArchiveToys
{
    /// <summary>The stream category of the notes.</summary>
    public const string NotesCategory = "toy-note";

    /// <summary>Company A: the company of <see cref="TestContexts.Default"/>.</summary>
    public static CompanyId A { get; } = TestContexts.Default.Company;

    /// <summary>Company B.</summary>
    public static CompanyId B { get; } = new(new Guid("00000000-0000-0000-0000-0000000000c2"));

    /// <summary>Company C.</summary>
    public static CompanyId C { get; } = new(new Guid("00000000-0000-0000-0000-0000000000c3"));

    /// <summary>The notes stream of a company.</summary>
    public static StreamId Notes(CompanyId company) => StreamId.For(NotesCategory, company.Value);

    /// <summary>The probes stream.</summary>
    public static StreamId Probes { get; } = StreamId.For("toy-archive-probe", "probes");

    /// <summary>
    /// The default person (with the shared reason) in a company, signed in: only a person signed in now may unarchive one
    /// (#859), however long ago they signed in.
    /// </summary>
    public static CommandContext PersonIn(CompanyId company) =>
        TestContexts.SignedIn(new DateTimeOffset(2026, 1, 1, 8, 0, 0, TimeSpan.Zero)) with { Company = company };

    /// <summary>An agent acting for the default person, with the shared reason, in a company.</summary>
    public static CommandContext AgentIn(CompanyId company) => TestContexts.AgentForUser with { Company = company };

    /// <summary>A plugin with the shared reason in a company.</summary>
    public static CommandContext PluginIn(CompanyId company) => TestContexts.Default with { Company = company, Actor = new Actor("plugin-1", ActorKind.Plugin) };

    /// <summary>The system actor in a company.</summary>
    public static CommandContext SystemIn(CompanyId company) => TestContexts.Default with { Company = company, Actor = new Actor("system", ActorKind.System) };

    /// <summary>A context of the given kind in a company: person, agent, agent-for-admin, plugin or system.</summary>
    public static CommandContext Of(string kind, CompanyId company) => kind switch
    {
        "person" => PersonIn(company),
        "agent" => AgentIn(company),
        "agent-for-admin" => AgentIn(company) with { OnBehalfOf = new Actor("admin-1", ActorKind.Person) },
        "plugin" => PluginIn(company),
        "system" => SystemIn(company),
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };
}

/// <summary>The toy module of the archive spec: <c>toy.note</c> and the probe.</summary>
public sealed class ArchiveToyModule : IModule
{
    public string Name => "archive-toy";

    public void Register(IModuleBuilder builder) => builder
        .Event<ToyNoted>()
        .Event<ArchiveProbed>()
        .Projection<ToyNoteState>(ArchiveToys.NotesCategory, (state, e) => e is ToyNoted n ? new ToyNoteState(n.Text, (state?.Count ?? 0) + 1) : state)
        .Projection<ArchiveProbed>("toy-archive-probe", (_, e) => e as ArchiveProbed)
        .Handle<ToyNote>((c, reads) => Decision.Emit(ArchiveToys.Notes(reads.Context.Company), new ToyNoted(c.Text)))
        .Handle<ProbeArchive>((c, reads) => Decision.Emit(ArchiveToys.Probes, new ArchiveProbed(c.Company, CompanyArchive.IsArchived(reads, new CompanyId(c.Company)))));
}

/// <summary>Counts the hook calls of <see cref="ArchiveToyHooksModule"/>.</summary>
public sealed class ArchiveHookSpy
{
    private int _defaulted;
    private int _validated;

    public int Defaulted => Volatile.Read(ref _defaulted);

    public int Validated => Volatile.Read(ref _validated);

    public void Default() => Interlocked.Increment(ref _defaulted);

    public void Validate() => Interlocked.Increment(ref _validated);
}

/// <summary>
/// A defaulter and a validator on <c>toy.note</c> (CA15): the defaulter counts its calls and changes the text, the
/// validator refuses every note with its own error <c>toy.note-refused</c>.
/// </summary>
public sealed class ArchiveToyHooksModule(ArchiveHookSpy spy) : IModule
{
    public const string RefusedCode = "toy.note-refused";

    public string Name => "archive-toy-hooks";

    public void Register(IModuleBuilder builder) => builder
        .Default<ToyNote>(new Defaulter(spy))
        .Validate<ToyNote>(new Validator(spy));

    private sealed class Defaulter(ArchiveHookSpy spy) : ICommandDefaulter<ToyNote>
    {
        public ToyNote Default(ToyNote command, IReadContext reads)
        {
            spy.Default();
            return command with { Text = command.Text + " (defaulted)" };
        }
    }

    private sealed class Validator(ArchiveHookSpy spy) : ICommandValidator<ToyNote>
    {
        public IEnumerable<TypedError> Validate(ToyNote command, IReadContext reads)
        {
            spy.Validate();
            return [new TypedError(RefusedCode, "The toy validator refuses every note.", "text", "toy-refuses")];
        }
    }
}

/// <summary>A module command that claims the archive exemption: the catalog must refuse it (CA26).</summary>
[ContractName("toy.exempt-note")]
[AllowedInArchivedCompany]
public sealed record ExemptToyNote(Guid CommandId, string Text) : Command(CommandId);

/// <summary>A module that handles <see cref="ExemptToyNote"/>.</summary>
public sealed class ExemptToyModule : IModule
{
    public string Name => "exempt-toy";

    public void Register(IModuleBuilder builder) => builder
        .Event<ExemptToyNoted>()
        .Projection<ExemptToyNoted>("toy-exempt-note", (_, e) => e as ExemptToyNoted)
        .Handle<ExemptToyNote>((c, reads) => Decision.Emit(StreamId.For("toy-exempt-note", reads.Context.Company.Value), new ExemptToyNoted(c.Text)));
}

/// <summary>The event of <see cref="ExemptToyNote"/>.</summary>
[ContractName("toy.exempt-noted")]
public sealed record ExemptToyNoted(string Text) : Event;
