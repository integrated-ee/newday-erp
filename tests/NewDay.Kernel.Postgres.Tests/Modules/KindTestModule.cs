namespace NewDay.Kernel.Postgres.Tests;

// The test module of docs/specs/slice-2/payments.md §6 "The entry says what kind it is" (#277, ADR 0044) at the kernel:
// kind-test.post posts one entry per input, each with the kind it is given (null for none), so a scenario controls every
// entry's kind and proves the kernel stores, returns, simulates and explains exactly that. Each entry is 1020 +amount /
// 1200 -amount for customer K; with Reverse it posts the entry's JournalEntry.Reverse instead, a day later; with Built it
// builds the entry with JournalEntryBuilder.Kind.

/// <summary>Posts one entry per input, in the order given, in one command.</summary>
[ContractName("kind-test.post")]
public sealed record PostKindEntries(Guid CommandId, IReadOnlyList<KindEntryInput> Entries) : Command(CommandId);

/// <summary>One entry of <see cref="PostKindEntries"/>.</summary>
/// <param name="DocumentNo">Its document number.</param>
/// <param name="Kind">Its kind; null for none.</param>
/// <param name="Amount">The amount debited to 1020 and credited to 1200.</param>
/// <param name="Reverse">Post the entry's reversal, dated a day later, instead.</param>
/// <param name="Built">Build it with <see cref="JournalEntryBuilder"/> (and <see cref="JournalEntryBuilder.Kind"/> when it has a kind).</param>
public sealed record KindEntryInput(string DocumentNo, string? Kind, decimal Amount, bool Reverse = false, bool Built = false);

[ContractName("kind-test.posted")]
public sealed record KindEntriesPosted(int Entries) : Event;

public sealed record KindPosting(int Entries);

public sealed class KindTestModule : IModule
{
    public const string Category = "kind-test.posting";

    public const string Bank = "1020";

    public const string Receivables = "1200";

    public static readonly Currency Eur = new("EUR", 2);

    public static readonly DateOnly Nov20 = new(2026, 11, 20);

    public static readonly PartyRef K = new("customer", "k");

    public string Name => "kind-test";

    /// <summary>The entry <see cref="PostKindEntries"/> posts for <paramref name="input"/>.</summary>
    public static JournalEntry EntryOf(KindEntryInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        JournalEntry entry;
        if (input.Built)
        {
            var builder = new JournalEntryBuilder(Nov20, Eur)
                .DocumentNo(input.DocumentNo)
                .Description("Kind " + input.DocumentNo)
                .Debit(Bank, input.Amount);
            if (input.Kind is not null)
            {
                builder = builder.Kind(input.Kind);
            }

            entry = builder.Credit(Receivables, input.Amount, party: K).Build();
        }
        else
        {
            entry = new JournalEntry(
                Nov20,
                [
                    new JournalLine(Bank, new Money(input.Amount, Eur), Dimensions.None, Description: input.DocumentNo),
                    new JournalLine(Receivables, new Money(-input.Amount, Eur), Dimensions.None, Description: input.DocumentNo, Party: K),
                ],
                input.DocumentNo,
                "Kind " + input.DocumentNo,
                kind: input.Kind);
        }

        return input.Reverse ? entry.Reverse(Nov20.AddDays(1)) : entry;
    }

    public void Register(IModuleBuilder builder) => builder
        .Event<KindEntriesPosted>()
        .Projection<KindPosting>(Category, (state, e) => e is KindEntriesPosted p ? new KindPosting((state?.Entries ?? 0) + p.Entries) : state)
        .Handle<PostKindEntries>((c, _) =>
        {
            var decision = Decision.Emit(StreamId.For(Category, c.CommandId.ToString("D")), new KindEntriesPosted(c.Entries.Count));
            foreach (var input in c.Entries)
            {
                decision = decision.AndPost(EntryOf(input));
            }

            return decision;
        });
}
