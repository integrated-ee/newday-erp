using System.Text.Json;
using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using static NewDay.Modules.Ledger.Tests.LedgerTestData;

namespace NewDay.Modules.Ledger.Tests;

/// <summary>
/// docs/specs/recurring-journal-ui.md, properties (in memory): after random creates and changes of templates (some
/// refused), (RJ9) <c>journal.recurring-list</c> with any search, sort and limit, followed through every cursor, lists
/// exactly the saved templates that match, in order, each once, and the replayed kernel reads the same pages; (RJ51)
/// every template's record, its lines copied by name, gives back exactly the template's lines, debit − credit is the
/// amount on every line and the total is the sum of the debits. The model is the kernel's record states, not the list.
/// </summary>
public sealed class RecurringJournalUiPropertyTests
{
    private static readonly string[] Codes = ["RENT", "DEPR", "INS", "A-1", "Z9", "PARENT"];

    private static readonly string[] Words = ["Rent", "office", "Parent", "accrual", "Insurance", "fuel", "Depreciation"];

    private static readonly string[] Accounts = [Expenses, Loans, Bank];

    private static readonly Gen<string> Description = Gen.Select(Gen.OneOf(Words), Gen.OneOf(Words), (a, b) => $"{a} {b}");

    private static readonly Gen<string?> LineText = Gen.OneOf(Gen.Const((string?)null), Gen.OneOf(Words).Select(w => (string?)w));

    private static readonly Gen<DimensionValueRef[]?> LineDimensions =
        Gen.Int[0, 2].Select(n => n == 0 ? null : new[] { TemplateExamples.Sales });

    /// <summary>Two to four lines: random non-zero amounts, the last one balancing them (zero sums are refused, as they should be).</summary>
    private static readonly Gen<JournalLineInput[]> Lines =
        Gen.Select(Gen.Int[-99_999, 99_999].Array[1, 3], Gen.OneOf(Accounts).Array[4], LineText.Array[4], LineDimensions.Array[4], (cents, accounts, texts, dimensions) =>
        {
            var amounts = cents.Select(c => (c == 0 ? 1 : c) / 100m).ToList();
            amounts.Add(-amounts.Sum());
            return amounts.Select((a, i) => new JournalLineInput(accounts[i], a, texts[i], dimensions[i])).ToArray();
        });

    private static readonly Gen<Command> CreateGen =
        Gen.Select(Gen.Guid, Gen.OneOf(Codes), Description, Lines, Gen.Bool, (id, code, text, lines, reverse) =>
            (Command)new CreateRecurringJournal(id, code, text, lines, reverse));

    private static readonly Gen<Command> UpdateGen =
        Gen.Select(Gen.Guid, Gen.OneOf(Codes), Gen.OneOf(Description.Select(d => (string?)d), Gen.Const((string?)null)), Gen.OneOf(Lines.Select(l => (JournalLineInput[]?)l), Gen.Const((JournalLineInput[]?)null)), (id, code, text, lines) =>
            (Command)new UpdateRecurringJournal(id, code, text, lines));

    private static readonly Gen<Command> Commands = Gen.OneOf(CreateGen, CreateGen, UpdateGen);

    private sealed record Query(string? Q, string? Sort, int Limit);

    private static readonly Query[] Queries =
    [
        .. from q in new string?[] { null, "rent", "PAR", "a", "office", "zz" }
           from sort in new string?[] { null, "code", "-code" }
           from limit in new[] { 1, 2, 5 }
           select new Query(q, sort, limit),
    ];

    private static List<RecurringJournalState> Saved(InMemoryKernel kernel) =>
        [.. Codes.Select(c => kernel.State<RecurringJournalState>(LedgerStreams.RecurringJournal(Company, c))).OfType<RecurringJournalState>()];

    private static string[] Expected(List<RecurringJournalState> templates, Query query)
    {
        var codes = templates
            .Where(t => string.IsNullOrEmpty(query.Q) || ListKeys.Matches(new LookupOption(t.Code, t.Code, t.Description), query.Q))
            .Select(t => t.Code)
            .Order(StringComparer.Ordinal)
            .ToList();
        if (query.Sort == "-code")
        {
            codes.Reverse();
        }

        return [.. codes];
    }

    private static string[] Read(InMemoryKernel kernel, Query query) =>
        TemplateReads.Codes(TemplateReads.AllAsync(kernel, TemplateReads.Request(limit: query.Limit, q: query.Q, sort: query.Sort)).GetAwaiter().GetResult());

    private static InMemoryKernel Given() => NewKernel(TemplateExamples.Departments());

    [Fact]
    public void RJ9_any_search_sort_and_limit_lists_exactly_the_saved_templates_once_in_code_order_and_replay_reads_the_same()
    {
        KernelProperties.Check(
            Given,
            Commands,
            kernel =>
            {
                var saved = Saved(kernel);
                var replay = kernel.Replay();
                foreach (var query in Queries)
                {
                    var read = Read(kernel, query);
                    Assert.Equal(Expected(saved, query), read);
                    Assert.Equal(read.Length, read.Distinct(StringComparer.Ordinal).Count());
                    Assert.Equal(JsonSerializer.Serialize(read), JsonSerializer.Serialize(Read(replay, query)));
                }
            },
            iterations: 25,
            maxLength: 10);
    }

    [Fact]
    public void RJ51_every_templates_record_gives_back_its_lines_by_name_with_debit_credit_and_total_consistent()
    {
        KernelProperties.Check(
            Given,
            Commands,
            kernel =>
            {
                foreach (var template in Saved(kernel))
                {
                    var record = TemplateReads.ReadAsync(kernel, template.Code).GetAwaiter().GetResult();
                    var lines = TemplateReads.Lines(record);

                    Assert.Equal(Json(template.Lines), Json(lines.Select(TemplateReads.AsCommandLine).ToArray()));
                    Assert.Equal(template.Description, JournalReads.Text(record, "description"));
                    Assert.Equal(template.ReverseNextDay, JournalReads.Member(record, "reverseNextDay").GetBoolean());
                    Assert.Equal(template.Lines.Where(l => l.Amount > 0).Sum(l => l.Amount), JournalReads.Amount(record, "total"));
                    foreach (var line in lines)
                    {
                        var debit = JournalReads.Amount(line, "debit");
                        var credit = JournalReads.Amount(line, "credit");
                        Assert.True(debit >= 0 && credit >= 0 && (debit == 0 || credit == 0), $"one of debit and credit, never negative: {line}");
                        Assert.Equal(JournalReads.Amount(line, "amount"), debit - credit);
                    }
                }
            },
            iterations: 25,
            maxLength: 10);
    }
}
