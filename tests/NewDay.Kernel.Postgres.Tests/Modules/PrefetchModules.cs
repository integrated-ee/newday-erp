using NewDay.Kernel.Tests.Toy;

namespace NewDay.Kernel.Postgres.Tests;

// Toy modules for the prefetch hint and the period calendar (#786, docs/adr/0047-prefetch-hint.md): a reader of the sealed
// cards of PdCardModule that may name them ahead, and a contributor that posts for a command whose handler posts nothing.

/// <summary>Names some people's cards ahead, then reads some.</summary>
[ContractName("pd-peek.peek-cards")]
public sealed record PeekCards(Guid CommandId, IReadOnlyList<Guid> Named, IReadOnlyList<Guid> Read) : Command(CommandId);

[ContractName("pd-peek.cards-peeked")]
public sealed record CardsPeeked(IReadOnlyList<CardPeek> Cards) : Event;

/// <summary>What a card's read answered, without its personal text: null meetings when there is no card.</summary>
public sealed record CardPeek(Guid PersonId, int? Meetings, bool Erased);

public sealed record PdPeeks(int Cards);

/// <summary>Reads cards; install next to <see cref="PdModule"/> and <see cref="PdCardModule"/>.</summary>
/// <param name="hints">False: the cards are not named ahead.</param>
public sealed class PdPeekModule(bool hints) : IModule
{
    public string Name => "pd-peek";

    public void Register(IModuleBuilder builder) => builder
        .Event<CardsPeeked>()
        .Projection<PdPeeks>("pd-peek.peeks", (state, e) => e is CardsPeeked p ? new PdPeeks(p.Cards.Count) : state)
        .Handle<PeekCards>((c, reads) =>
        {
            if (hints)
            {
                reads.Prefetch([.. c.Named.Select(PdCardModule.Card)]);
            }

            return Decision.Emit(
                StreamId.For("pd-peek.peeks", c.CommandId),
                new CardsPeeked([.. c.Read.Select(p => reads.Get<PdCard>(PdCardModule.Card(p)) is { } card
                    ? new CardPeek(p, card.Meetings, card.Name == ErasedPersonalData.Placeholder)
                    : new CardPeek(p, null, false))]));
        });
}

/// <summary>
/// Posts for <see cref="SetFee"/>, whose own handler posts nothing: debit 1000, credit 4000, on 5 Nov 2026 (the toy module's
/// posting date), so the plan's only entry comes from a contributor.
/// </summary>
public sealed class FeePostingModule : IModule
{
    public string Name => "fee-posting";

    public void Register(IModuleBuilder builder) => builder.Contribute(new PostFee());

    private sealed class PostFee : IContributor<SetFee>
    {
        public Contribution Contribute(SetFee command, Decision decision, IReadContext reads) => Contribution.None with
        {
            JournalEntries =
            [
                new JournalEntryBuilder(new DateOnly(2026, 11, 5), ToyModule.Eur).Debit("1000", command.Fee).Credit("4000", command.Fee).Build(),
            ],
        };
    }
}
