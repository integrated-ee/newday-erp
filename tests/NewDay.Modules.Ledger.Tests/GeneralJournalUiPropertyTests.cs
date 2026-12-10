using System.Text.Json;
using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Ledger.Tests.LedgerTestData;

namespace NewDay.Modules.Ledger.Tests;

/// <summary>
/// docs/specs/general-journal-ui.md GJU12 (property, in memory): after random journals (some reversing themselves),
/// reversals and recurring postings, <c>journal.list</c> with any search, status, posting date range, sort and limit,
/// followed through every cursor, returns exactly the journals that satisfy every condition, in the requested order, each
/// once; and the replayed kernel reads the same pages. The model is built from the event log, not from the list.
/// </summary>
public sealed class GeneralJournalUiPropertyTests
{
    private static readonly string[] Words = ["Rent", "rent", "Office", "accrual", "Parent", "bonus", "Fuel"];

    private static Gen<DateOnly> Day(int from, int to) => Gen.Int[from, to].Select(d => new DateOnly(2026, 11, 1).AddDays(d - 1));

    private static readonly Gen<string> Description =
        Gen.Select(Gen.OneOf(Words), Gen.OneOf(Words), (a, b) => $"{a} {b}");

    private static readonly Gen<Command> PostGen =
        Gen.Select(Gen.Guid, Day(1, 30), Description, Gen.Int[1, 9_999], Gen.Int[0, 3], (id, day, text, cents, reverse) =>
            (Command)new PostJournal(id, day, text, [L(Expenses, cents / 100m), L(Loans, -cents / 100m)], reverse == 0 ? null : day.AddDays(reverse)));

    private static readonly Gen<Command> ReverseGen =
        Gen.Select(Gen.Guid, Gen.Int[1, 12], Day(1, 40), (id, n, day) => (Command)new ReverseJournal(id, $"GJ-{n}", day));

    private static readonly Gen<Command> RecurringGen =
        Gen.Select(Gen.Guid, Day(20, 31), (id, day) => (Command)PostRent(day, id));

    private static readonly Gen<Command> Commands = Gen.OneOf(PostGen, PostGen, PostGen, PostGen, ReverseGen, RecurringGen);

    private sealed record Query(string? Q, string? Status, DateOnly? From, DateOnly? To, string? Sort, int Limit);

    /// <summary>
    /// A spread of the combinations (every 7th of search × status × sort × range × limit), so each sequence is read with
    /// searches, filters, ranges and sorts alone and together, in small pages.
    /// </summary>
    private static readonly Query[] Queries =
    [
        .. (from q in new string?[] { null, "rent", "gj-1", "ACCRUAL", "zz" }
            from status in new string?[] { null, "posted", "reversed" }
            from sort in new string?[] { null, "number", "-number", "postingDate" }
            from range in new (DateOnly? From, DateOnly? To)[] { (null, null), (new DateOnly(2026, 11, 10), new DateOnly(2026, 11, 20)), (new DateOnly(2026, 11, 15), null) }
            from limit in new[] { 1, 3 }
            select new Query(q, status, range.From, range.To, sort, limit))
            .Where((_, i) => i % 7 == 0),
    ];

    private sealed record Model(string No, DateOnly Date, string Description, bool Reversed);

    /// <summary>The journals as the log has them.</summary>
    private static List<Model> Journals(InMemoryKernel kernel)
    {
        var reversed = kernel.Log.Select(e => e.Event).OfType<JournalReversed>().Select(r => r.No).ToHashSet(StringComparer.Ordinal);
        return [.. kernel.Log.Select(e => e.Event).OfType<JournalPosted>().Select(p => new Model(p.No, p.PostingDate, p.Description, reversed.Contains(p.No)))];
    }

    /// <summary>The spec's answer: word-start search on number and description, the filters, the order (ties by number in number order).</summary>
    private static string[] Expected(List<Model> journals, Query query)
    {
        var q = ListKeys.SearchText(query.Q ?? string.Empty);
        var rows = journals.Where(j =>
            (q.Length == 0 || ListKeys.Matches(new LookupOption(j.No, j.No), query.Q!) || ListKeys.Matches(new LookupOption(j.Description, j.Description), query.Q!))
            && (query.Status is null || (query.Status == "reversed") == j.Reversed)
            && (query.From is null || j.Date >= query.From)
            && (query.To is null || j.Date <= query.To));
        var field = query.Sort?.TrimStart('-') ?? "postingDate";
        var descending = query.Sort is null || query.Sort.StartsWith('-');
        var ascending = field == "number"
            ? rows.OrderBy(j => JournalReads.NumberOf(j.No))
            : rows.OrderBy(j => j.Date).ThenBy(j => JournalReads.NumberOf(j.No));
        var list = ascending.Select(j => j.No).ToList();
        if (descending)
        {
            list.Reverse();
        }

        return [.. list];
    }

    private static string[] Read(InMemoryKernel kernel, Query query) =>
        JournalReads.Numbers(JournalReads.AllAsync(
            kernel,
            JournalReads.List,
            JournalReads.Request(limit: query.Limit, q: query.Q, sort: query.Sort, status: query.Status, from: query.From, to: query.To)).GetAwaiter().GetResult());

    [Fact]
    public void GJU12_any_search_status_range_sort_and_limit_lists_exactly_the_matching_journals_once_in_order_and_replay_reads_the_same()
    {
        KernelProperties.Check(
            () => NewKernel(RentTemplate()),
            Commands,
            kernel =>
            {
                var journals = Journals(kernel);
                var replay = kernel.Replay();
                foreach (var query in Queries)
                {
                    var read = Read(kernel, query);
                    Assert.Equal(Expected(journals, query), read);
                    Assert.Equal(read.Length, read.Distinct(StringComparer.Ordinal).Count());
                    Assert.Equal(JsonSerializer.Serialize(read), JsonSerializer.Serialize(Read(replay, query)));
                }
            },
            iterations: 25,
            maxLength: 10);
    }
}
