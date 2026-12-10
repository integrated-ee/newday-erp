namespace NewDay.Kernel.Tests.Toy;

// Toy modules of the feature flag spec (docs/specs/slice-4/feature-flags.md). No shipped command is flagged yet, so
// these carry the scenarios: "preview" has one flagged command, one unflagged command whose handler reads a flag
// itself, and "beta" is flagged as a whole module.

/// <summary>A note that belongs to the preview feature <c>toy-preview</c>.</summary>
[ContractName("preview.note")]
[Feature(FeatureToys.Preview)]
public sealed record PreviewNote(Guid CommandId, string NoteId, string Text) : Command(CommandId);

/// <summary>A note of the same module that is not flagged; it is "rich" when <c>toy-rich-notes</c> is enabled.</summary>
[ContractName("preview.plain-note")]
public sealed record PlainNote(Guid CommandId, string NoteId, string Text) : Command(CommandId);

[ContractName("preview.noted")]
public sealed record PreviewNoted(string Text, bool Rich) : Event;

public sealed record PreviewNoteState(string Text, bool Rich, int Count);

/// <summary>A ping of the module <c>beta</c>, which is flagged <c>toy-beta</c> as a whole.</summary>
[ContractName("beta.ping")]
public sealed record BetaPing(Guid CommandId, string Text) : Command(CommandId);

[ContractName("beta.pinged")]
public sealed record BetaPinged(string Text) : Event;

public sealed record BetaPingState(string LastText, int Count);

public static class FeatureToys
{
    public const string Preview = "toy-preview";

    public const string Beta = "toy-beta";

    public const string RichNotes = "toy-rich-notes";

    public static StreamId Note(string id) => StreamId.For("preview.note", id);

    public static StreamId Pings { get; } = StreamId.For("beta.ping", "pings");
}

public sealed class PreviewToyModule : IModule
{
    public string Name => "preview";

    public void Register(IModuleBuilder builder) => builder
        .Event<PreviewNoted>()
        .Projection<PreviewNoteState>("preview.note", (state, e) => e is PreviewNoted n ? new PreviewNoteState(n.Text, n.Rich, (state?.Count ?? 0) + 1) : state)
        .Handle<PreviewNote>((c, reads) => Decision.Emit(FeatureToys.Note(c.NoteId), new PreviewNoted(c.Text, false)))
        .Handle<PlainNote>((c, reads) => Decision.Emit(FeatureToys.Note(c.NoteId), new PreviewNoted(c.Text, FeatureFlags.IsEnabled(reads, FeatureToys.RichNotes))));
}

[Feature(FeatureToys.Beta)]
public sealed class BetaToyModule : IModule
{
    public string Name => "beta";

    public void Register(IModuleBuilder builder) => builder
        .Event<BetaPinged>()
        .Projection<BetaPingState>("beta.ping", (state, e) => e is BetaPinged p ? new BetaPingState(p.Text, (state?.Count ?? 0) + 1) : state)
        .Handle<BetaPing>((c, reads) => Decision.Emit(FeatureToys.Pings, new BetaPinged(c.Text)));
}
