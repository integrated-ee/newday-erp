using NewDay.Kernel;

namespace NewDay.Contracts.Tests.Toy;

// Toy modules of the feature flag spec (docs/specs/slice-4/feature-flags.md) for the contract surfaces: "preview" has
// one flagged command and one unflagged one; "beta" is flagged as a whole module.

[ContractName("preview.note")]
[Feature(FeatureToys.Preview)]
[Label("en", "Preview note"), Label("et", "Eelvaate märge")]
public sealed record PreviewNote(
    Guid CommandId,
    [Label("en", "Note"), Label("et", "Märge")] string NoteId,
    [Label("en", "Text"), Label("et", "Tekst")] string Text) : Command(CommandId);

[ContractName("preview.plain-note")]
[Label("en", "Plain note"), Label("et", "Tavaline märge")]
public sealed record PlainNote(
    Guid CommandId,
    [Label("en", "Note"), Label("et", "Märge")] string NoteId,
    [Label("en", "Text"), Label("et", "Tekst")] string Text) : Command(CommandId);

[ContractName("preview.noted")]
[Label("en", "Noted"), Label("et", "Märgitud")]
public sealed record PreviewNoted(string Text) : Event;

public sealed record PreviewNoteState(string Text, int Count);

[ContractName("beta.ping")]
[Label("en", "Ping"), Label("et", "Ping")]
public sealed record BetaPing(
    Guid CommandId,
    [Label("en", "Text"), Label("et", "Tekst")] string Text) : Command(CommandId);

[ContractName("beta.pinged")]
[Label("en", "Pinged"), Label("et", "Pingitud")]
public sealed record BetaPinged(string Text) : Event;

public sealed record BetaPingState(int Count);

public static class FeatureToys
{
    public const string Preview = "toy-preview";

    public const string Beta = "toy-beta";

    public static StreamId Note(string id) => StreamId.For("preview.note", id);

    public static StreamId Pings { get; } = StreamId.For("beta.ping", "pings");
}

public sealed class PreviewToyModule : IModule
{
    public string Name => "preview";

    public void Register(IModuleBuilder builder) => builder
        .Event<PreviewNoted>()
        .Projection<PreviewNoteState>("preview.note", (state, e) => e is PreviewNoted n ? new PreviewNoteState(n.Text, (state?.Count ?? 0) + 1) : state)
        .Handle<PreviewNote>((c, reads) => Decision.Emit(FeatureToys.Note(c.NoteId), new PreviewNoted(c.Text)))
        .Handle<PlainNote>((c, reads) => Decision.Emit(FeatureToys.Note(c.NoteId), new PreviewNoted(c.Text)));
}

[Feature(FeatureToys.Beta)]
public sealed class BetaToyModule : IModule
{
    public string Name => "beta";

    public void Register(IModuleBuilder builder) => builder
        .Event<BetaPinged>()
        .Projection<BetaPingState>("beta.ping", (state, e) => e is BetaPinged ? new BetaPingState((state?.Count ?? 0) + 1) : state)
        .Handle<BetaPing>((c, reads) => Decision.Emit(FeatureToys.Pings, new BetaPinged(c.Text)));
}
