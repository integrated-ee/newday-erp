using NewDay.Kernel;

namespace NewDay.Host.Tests.AdditionalModules;

[ContractName("toy-notes.write")]
[Label("en", "Write note"), Label("et", "Kirjuta märge")]
public sealed record WriteToyNote(
    Guid CommandId,
    [Label("en", "Note"), Label("et", "Märge")] string NoteId,
    [Label("en", "Text"), Label("et", "Tekst")] string Text) : Command(CommandId);

[ContractName("toy-notes.written")]
[Label("en", "Note written"), Label("et", "Märge kirjutatud")]
public sealed record ToyNoteWritten(string NoteId, string Text) : Event;

public sealed record ToyNoteState(string NoteId, string Text);

public sealed record ToyNoteCount(int Count);

/// <summary>The record <c>toy-note</c> as it is read.</summary>
public sealed record ToyNoteView(
    [Label("en", "Note"), Label("et", "Märge")] string Name,
    [Label("en", "Text"), Label("et", "Tekst")] string Text);

/// <summary>A row of <c>toy-notes.list</c>.</summary>
public sealed record ToyNoteRow(
    [Hidden] string Id,
    [Label("en", "Text"), Label("et", "Tekst")] string Text);

/// <summary>
/// An additional module with a command, a record, a list and a synchronous projection of its own, and no server edge:
/// "ordinary modules: the same hooks" (docs/specs/e-invoice-channel-seams.md decision 35).
/// </summary>
internal sealed class ToyNotesModule : IModule
{
    public const string ModuleName = "toy-notes";
    public const string WriteCommand = "toy-notes.write";
    public const string ListQuery = "toy-notes.list";
    public const string Entity = "toy-note";
    public const string NoteCategory = "toy-notes.note";

    /// <summary>A projection the server builds and records, so the projection modes know it only with this module.</summary>
    public const string CountCategory = "toy-notes.count";

    public string Name => ModuleName;

    public static StreamId Note(CompanyId company, string noteId) => StreamId.For(NoteCategory, $"{company.Value:D}:{noteId}");

    public void Register(IModuleBuilder builder) => builder
        .Event<ToyNoteWritten>()
        .Projection<ToyNoteState>(NoteCategory, (state, e) => e is ToyNoteWritten n ? new ToyNoteState(n.NoteId, n.Text) : state)
        .SyncProjection<ToyNoteWritten, ToyNoteCount>(CountCategory, (stream, _) => stream.Key, (state, _) => new ToyNoteCount((state?.Count ?? 0) + 1))
        .Handle<WriteToyNote>((c, reads) => Decision.Emit(Note(reads.Context.Company, c.NoteId), new ToyNoteWritten(c.NoteId, c.Text)))
        .RecordRead(RecordReadDefinition.For<ToyNoteView>(Entity, NoteCategory, async (scope, id, ct) =>
            await scope.State.GetStateAsync(scope.Tenant, Note(scope.Company, id), ct) is { State: ToyNoteState note } found
                ? new RecordSnapshot(Note(scope.Company, id), found.Version, new ToyNoteView(note.NoteId, note.Text))
                : null))
        .Query(QueryDefinition.For<ToyNoteRow>(ListQuery, Entity, async (scope, request, ct) =>
            QueryPaging.Page(
                (await scope.AllStatesAsync(NoteCategory, scope.CompanyPrefix, 1000, ct)).Select(r => (ToyNoteState)r.State).Select(n => new ToyNoteRow(n.NoteId, n.Text)),
                r => r.Id,
                request)));
}
