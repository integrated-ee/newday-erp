namespace NewDay.Kernel.Postgres.Tests;

// A test module for the posting engine: documents that post on a date the caller chooses (the toy
// module always posts on 2026-11-05), a compensating command that reverses a posted document into
// the first open period, a command that posts two entries on two dates, and a handler with a bug
// that builds an unbalanced entry. Accounts: 1200 receivables, 3000 revenue.

/// <summary>Posts a document: debit 1200, credit 3000, on <paramref name="PostingDate"/>.</summary>
[ContractName("ledger-test.post-document")]
public sealed record PostDocument(Guid CommandId, string DocumentId, DateOnly PostingDate, decimal Amount, DateOnly? TaxDate = null) : Command(CommandId);

/// <summary>Reverses a posted document on the first open date on or after its posting date.</summary>
[ContractName("ledger-test.reverse-document")]
public sealed record ReverseDocument(Guid CommandId, string DocumentId) : Command(CommandId);

/// <summary>Posts two entries, one on each date, and emits nothing.</summary>
[ContractName("ledger-test.post-split")]
public sealed record PostSplit(Guid CommandId, string DocumentId, DateOnly FirstDate, DateOnly SecondDate, decimal Amount) : Command(CommandId);

/// <summary>A buggy posting rule: its handler builds an entry whose lines sum to 0.01.</summary>
[ContractName("ledger-test.post-unbalanced")]
public sealed record PostUnbalanced(Guid CommandId, DateOnly PostingDate) : Command(CommandId);

[ContractName("ledger-test.document-posted")]
public sealed record DocumentPosted(string DocumentId, DateOnly PostingDate, decimal Amount, DateOnly? TaxDate) : Event;

[ContractName("ledger-test.document-reversed")]
public sealed record DocumentReversed(string DocumentId, DateOnly ReversalDate) : Event;

/// <summary>A posted document; <paramref name="ReversedOn"/> is the reversal's posting date once reversed.</summary>
public sealed record LedgerDocument(string DocumentId, DateOnly PostingDate, decimal Amount, DateOnly? TaxDate, DateOnly? ReversedOn);

public sealed class LedgerModule : IModule
{
    public const string Category = "ledger-test.document";

    public const string PostDocumentName = "ledger-test.post-document";

    public const string ReverseDocumentName = "ledger-test.reverse-document";

    public const string PostSplitName = "ledger-test.post-split";

    public static readonly Currency Eur = new("EUR", 2);

    public static readonly Currency Usd = new("USD", 2);

    public string Name => "ledger-test";

    public static StreamId Document(string documentId) => StreamId.For(Category, documentId);

    /// <summary>
    /// The entry of a document: debit receivables with a USD source amount and a dimension, credit
    /// revenue with a line text. Both lines carry <paramref name="taxDate"/>.
    /// </summary>
    public static JournalEntry EntryOf(string documentId, DateOnly postingDate, decimal amount, DateOnly? taxDate) =>
        new JournalEntryBuilder(postingDate, Eur)
            .DocumentNo(documentId)
            .Description("Document " + documentId)
            .Debit("1200", amount, new Dimensions(Global1: documentId), taxDate, new Money(amount, Usd))
            .Line(new JournalLine("3000", new Money(-amount, Eur), Dimensions.None, taxDate, Description: "Revenue"))
            .Build();

    public void Register(IModuleBuilder builder) => builder
        .Event<DocumentPosted>()
        .Event<DocumentReversed>()
        .Projection<LedgerDocument>(Category, (state, e) => e switch
        {
            DocumentPosted p => new LedgerDocument(p.DocumentId, p.PostingDate, p.Amount, p.TaxDate, null),
            DocumentReversed r => state! with { ReversedOn = r.ReversalDate },
            _ => state,
        })
        .Handle<PostDocument>(Post)
        .Handle<ReverseDocument>(Reverse)
        .Handle<PostSplit>((c, _) => Decision
            .Post(EntryOf(c.DocumentId + "-1", c.FirstDate, c.Amount, null))
            .AndPost(EntryOf(c.DocumentId + "-2", c.SecondDate, c.Amount, null)))
        .Handle<PostUnbalanced>((c, _) => Decision.Post(new JournalEntry(
            c.PostingDate,
            [
                new JournalLine("1200", new Money(100.01m, Eur), Dimensions.None),
                new JournalLine("3000", new Money(-100.00m, Eur), Dimensions.None),
            ])));

    private static Decision Post(PostDocument c, IReadContext reads)
    {
        if (reads.Get<LedgerDocument>(Document(c.DocumentId)) is not null)
        {
            return Decision.Refuse(new TypedError("ledger-test.document-exists", $"Document {c.DocumentId} is already posted.", "documentId", "document-unique"));
        }

        return Decision
            .Emit(Document(c.DocumentId), new DocumentPosted(c.DocumentId, c.PostingDate, c.Amount, c.TaxDate))
            .AndPost(EntryOf(c.DocumentId, c.PostingDate, c.Amount, c.TaxDate));
    }

    private static Decision Reverse(ReverseDocument c, IReadContext reads)
    {
        var document = reads.Get<LedgerDocument>(Document(c.DocumentId));
        if (document is null)
        {
            return Decision.Refuse(new TypedError("ledger-test.document-not-found", $"Document {c.DocumentId} is not posted.", "documentId", "document-exists"));
        }

        if (document.ReversedOn is not null)
        {
            return Decision.Refuse(new TypedError("ledger-test.already-reversed", $"Document {c.DocumentId} is already reversed.", "documentId", "reverse-once"));
        }

        var postingDate = document.PostingDate;
        var date = reads.Use<PeriodCalendar, DateOnly?>(
            Periods.Calendar(reads.Context.Company),
            calendar => PeriodCalendar.FirstOpenOnOrAfter(calendar, postingDate));
        if (date is not { } reversalDate)
        {
            return Decision.Refuse(new TypedError("ledger-test.no-open-period", "No open period to post the reversal in.", "documentId", "period-open"));
        }

        var original = EntryOf(document.DocumentId, document.PostingDate, document.Amount, document.TaxDate);
        return Decision
            .Emit(Document(c.DocumentId), new DocumentReversed(c.DocumentId, reversalDate))
            .AndPost(original.Reverse(reversalDate, "R-" + c.DocumentId));
    }
}
