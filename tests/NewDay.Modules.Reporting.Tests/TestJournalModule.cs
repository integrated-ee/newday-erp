using NewDay.Kernel;

namespace NewDay.Modules.Reporting.Tests;

// A stand-in for any posting module (general journals arrive with the month-end stream, #63): it posts exactly the
// balanced lines it is given, in EUR, so the reporting scenarios control every journal line, date, dimension and party.

/// <summary>One line of <see cref="PostTestEntry"/>: debit positive; <paramref name="Dept"/> goes to global dimension 1.</summary>
public sealed record TestLine(string Account, decimal Amount, string? Dept = null, PartyRef? Party = null, string? Description = null);

/// <summary>Posts one balanced entry with the given lines.</summary>
[ContractName("testjournal.post")]
public sealed record PostTestEntry(Guid CommandId, DateOnly PostingDate, string DocumentNo, IReadOnlyList<TestLine> Lines, string? Description = null) : Command(CommandId);

[ContractName("testjournal.posted")]
public sealed record TestEntryPosted(string DocumentNo, int Lines) : Event;

public sealed record TestEntryState(string DocumentNo);

public sealed class TestJournalModule : IModule
{
    public const string Category = "testjournal.entry";

    public static readonly Currency Eur = new("EUR", 2);

    public string Name => "testjournal";

    public void Register(IModuleBuilder builder) => builder
        .Event<TestEntryPosted>()
        .Projection<TestEntryState>(Category, (_, e) => e is TestEntryPosted p ? new TestEntryState(p.DocumentNo) : null)
        .Handle<PostTestEntry>(Post);

    private static Decision Post(PostTestEntry c, IReadContext reads)
    {
        var entry = new JournalEntry(
            c.PostingDate,
            c.Lines.Select(l => new JournalLine(
                l.Account,
                new Money(l.Amount, Eur),
                l.Dept is null ? Dimensions.None : new Dimensions(Global1: l.Dept),
                Description: l.Description,
                Party: l.Party)),
            c.DocumentNo,
            c.Description);
        return Decision.Emit(StreamId.For(Category, c.CommandId), new TestEntryPosted(c.DocumentNo, c.Lines.Count)).AndPost(entry);
    }
}
