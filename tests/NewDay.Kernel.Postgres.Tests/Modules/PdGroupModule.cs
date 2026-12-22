namespace NewDay.Kernel.Postgres.Tests;

// The toy command of docs/specs/provenance-shared-key.md, "Scenarios": pd-test.post-group(billed[], noted[]) posts one
// entry with two opposite lines per billed person as their party (so nobody is left with a balance) and saves a personal
// note (master data) for each noted person. A step's provenance is so sealed with the document key of each billed person
// (the journal party exception, PV103) and the master key of each noted one. A module of its own, beside PdModule (whose
// file is an approved test), installed together with it.

/// <summary>A personal note about a person: master data of the person, saved by <see cref="PostGroup"/>.</summary>
/// <param name="PersonId">The person.</param>
/// <param name="Note">The note.</param>
/// <param name="Count">How many group commands noted the person.</param>
public sealed record PdGroupNote(Guid PersonId, [PersonalData(PdModule.PersonKind, nameof(PersonId))] string Note, int Count);

/// <summary>The toy command of the spec: billed people as journal parties, a note about each noted person.</summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="Billed">The people billed: two opposite lines each, on 1200 with the person as party.</param>
/// <param name="Noted">The people a note is saved for.</param>
[ContractName("pd-test.post-group")]
public sealed record PostGroup(Guid CommandId, IReadOnlyList<Guid> Billed, IReadOnlyList<Guid> Noted) : Command(CommandId);

/// <summary>
/// As <see cref="PostGroup"/>, and also reads the subject streams of <see cref="Watched"/> without sealing anything of
/// them: they are candidates of the audit record only (PSK10, PSK30 (b)).
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="Billed">The people billed.</param>
/// <param name="Noted">The people a note is saved for.</param>
/// <param name="Watched">The people whose subject stream is only read.</param>
[ContractName("pd-test.post-group-watching")]
public sealed record PostGroupWatching(Guid CommandId, IReadOnlyList<Guid> Billed, IReadOnlyList<Guid> Noted, IReadOnlyList<Guid> Watched) : Command(CommandId);

/// <summary>What a group command did; names nobody.</summary>
/// <param name="Billed">How many people it billed.</param>
/// <param name="Noted">How many it noted.</param>
[ContractName("pd-test.group-posted")]
public sealed record GroupPosted(int Billed, int Noted) : Event;

/// <summary>The group toy module of spec provenance-shared-key.</summary>
public sealed class PdGroupModule : IModule
{
    public const string NoteCategory = "pd-group.note";

    public const string GroupCategory = "pd-group.group";

    public string Name => "pd-group";

    public static StreamId Note(Guid person) => StreamId.For(NoteCategory, person);

    public static StreamId Group(Guid commandId) => StreamId.For(GroupCategory, commandId);

    /// <summary>The modules the shared-key scenarios install: the personal-data toy module and this one.</summary>
    public static IModule[] WithPeople() => [new PdModule(), new PdGroupModule()];

    public void Register(IModuleBuilder builder) => builder
        .Event<GroupPosted>()
        .Record<PdGroupNote>(NoteCategory)
        .Projection<GroupPosted>(GroupCategory, (state, e) => e as GroupPosted ?? state)
        .Handle<PostGroup>((c, reads) => Post(c.CommandId, c.Billed, c.Noted, [], reads))
        .Handle<PostGroupWatching>((c, reads) => Post(c.CommandId, c.Billed, c.Noted, c.Watched, reads));

    private static Decision Post(Guid commandId, IReadOnlyList<Guid> billed, IReadOnlyList<Guid> noted, IReadOnlyList<Guid> watched, IReadContext reads)
    {
        foreach (var person in watched)
        {
            _ = reads.Get<PersonalDataSubjectState>(PdModule.Subject(person).Stream);
        }

        var decision = Decision.Emit(Group(commandId), new GroupPosted(billed.Count, noted.Count));
        if (billed.Count > 0)
        {
            JournalLine[] lines =
            [
                .. billed.SelectMany(person => new[]
                {
                    new JournalLine("1200", new Money(1.00m, PdModule.Eur), Dimensions.None, Description: "GROUP", Party: PdModule.Party(person)),
                    new JournalLine("1200", new Money(-1.00m, PdModule.Eur), Dimensions.None, Description: "GROUP", Party: PdModule.Party(person)),
                }),
            ];
            decision = decision.AndPost(new JournalEntry(PdData.S1Date, lines, "GROUP-" + commandId.ToString("N")[..8]));
        }

        foreach (var person in noted)
        {
            var count = (reads.Get<PdGroupNote>(Note(person))?.Count ?? 0) + 1;
            decision = decision.AndSave(Note(person), new PdGroupNote(person, $"Noted in a group, time {count}", count));
        }

        return decision;
    }
}
