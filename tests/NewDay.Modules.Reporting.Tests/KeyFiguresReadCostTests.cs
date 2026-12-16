using System.Globalization;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Banking;
using NewDay.Modules.Sales;
using static NewDay.Modules.Reporting.Tests.KeyFiguresTestData;

namespace NewDay.Modules.Reporting.Tests;

/// <summary>
/// The books of docs/specs/home-key-figures.md HK60 and HK61 (#403): two companies alike but for volume. Both have
/// HK-data's accounts and bank accounts, the same 24 months (January 2025 to December 2026), the same tax periods and
/// the same 20 due dates; the large one has ten times the open invoices, the unmatched bank entries and the postings
/// per month. <c>asOf</c> is 15 Dec 2026, so December 2026 and December 2025 are the partial months; both companies
/// post exactly the same there.
/// </summary>
public static class KeyFiguresVolume
{
    public static readonly DateOnly AsOf = new(2026, 12, 15);

    /// <summary>The commands of a company with <paramref name="factor"/> times the base volume (1 small, 10 large).</summary>
    public static IReadOnlyList<Command> Commands(int factor)
    {
        var commands = new List<Command>(Setup())
        {
            BankAccount(LhvEur, LhvEurIban, LhvEurGl, name: "LHV EUR arveldus"),
            BankAccount(LhvUsd, LhvUsdIban, LhvUsdGl, Usd, "LHV USD arveldus"),
        };

        // Postings in every whole month: 2 × factor a month (an income and an expense), never in the partial months.
        for (var month = new DateOnly(2025, 1, 1); month < new DateOnly(2026, 12, 1); month = month.AddMonths(1))
        {
            if (month == new DateOnly(2025, 12, 1))
            {
                continue;
            }

            for (var i = 0; i < factor; i++)
            {
                var day = month.AddDays(2 + (i % 20));
                commands.Add(Journal(day, Invariant($"I{month:yyyyMM}-{i}"), new(Loans, 10.00m), new(OtherIncome, -10.00m)));
                commands.Add(Journal(day, Invariant($"E{month:yyyyMM}-{i}"), new(OtherExpenses, 4.00m), new(LhvEurGl, -4.00m)));
            }
        }

        // The partial months: the same in both companies.
        commands.Add(Journal(new DateOnly(2025, 12, 5), "P2025", new(Loans, 7.00m), new(OtherIncome, -7.00m)));
        commands.Add(Journal(new DateOnly(2026, 12, 5), "P2026", new(Kassa, 3.00m), new(OtherIncome, -3.00m)));

        // Open invoices: 40 × factor, posted January to October 2026, due on one of 20 dates (1–20 Dec 2026).
        for (var i = 0; i < 40 * factor; i++)
        {
            var posted = new DateOnly(2026, 1 + (i % 10), 10);
            var due = new DateOnly(2026, 12, 1 + (i % 20));
            commands.Add(Sale(i % 2 == 0 ? CustomerC : CustomerD, posted, due, 10.00m));
        }

        // Unmatched bank entries: 150 × factor on one October statement of LHV-EUR.
        var lines = Enumerable.Range(1, 150 * factor)
            .Select(i => new BankStatementLine(new DateOnly(2026, 10, 15), 1.00m, new DateOnly(2026, 10, 15), Invariant($"V{i}")))
            .ToArray();
        // #787 (bank.md decision 28): one import takes at most 500 lines, so the statement is split by the helper; at factor
        // 10 (1,500 lines) that is three part imports S-10~1 … S-10~3, at factor 1 the statement itself.
        var statement = new BankStatementData(LhvEurIban, "S-10", new DateOnly(2026, 10, 1), new DateOnly(2026, 10, 31), "EUR", 0m, lines.Length, lines);
        var split = BankStatementParts.Split(statement, 2);
        Assert.Empty(split.Errors);
        Assert.Equal((lines.Length + 499) / 500, split.Parts.Count);
        foreach (var part in split.Parts)
        {
            commands.Add(new ImportBankStatement(Id(), LhvEur, part.Iban, part.StatementId, part.FromDate, part.ToDate, part.Currency, part.OpeningBalance, part.ClosingBalance, part.Lines));
        }
        return commands;
    }

    private static string Invariant(FormattableString text) => text.ToString(CultureInfo.InvariantCulture);

    /// <summary>True for a posting date in a partial month of the read (December 2026 or December 2025).</summary>
    public static bool InPartialMonth(DateOnly date) => (date.Year, date.Month) is (2026, 12) or (2025, 12);
}

/// <summary>
/// docs/specs/home-key-figures.md HK60 (#403): in memory, the key figures read of the large company takes no more states
/// than the small one's plus a little, and reads journal entries only of its partial months (counted with
/// <see cref="CountingStateStore"/> and <see cref="CountingKernelHistory"/>, the measures of paged-read-models and
/// balance-projection).
/// </summary>
public sealed class KeyFiguresReadCostTests
{
    /// <summary>Slack for the journal position a ledger batch may read (balance-projection BP15).</summary>
    private const int PositionSlack = 16;

    private sealed record Measured(int States, int ProjectionRows, IReadOnlyList<PostedEntry> Entries);

    private static async Task<Measured> MeasureAsync(int factor)
    {
        var kernel = new InMemoryKernel(ModuleCatalog.Build(AllModules()));
        Given(kernel, [.. KeyFiguresVolume.Commands(factor)]);
        var states = new CountingStateStore(kernel);
        var history = new CountingKernelHistory(kernel);
        var scope = Scope(kernel, KeyFiguresVolume.AsOf, state: states, explain: new ExplainService(kernel.Catalog, history));

        _ = await new KeyFiguresService(kernel.Catalog, scope).ReadAsync(new KeyFiguresRequest(KeyFiguresVolume.AsOf), ReportingTestData.Ct);

        return new Measured(states.StatesRead, history.ProjectionRows, history.EntriesRead);
    }

    [Fact]
    public async Task HK60_the_read_does_not_grow_with_invoices_bank_entries_or_postings()
    {
        // [SCENARIO] HK60: ten times the open invoices (on the same 20 due dates), the unmatched entries and the postings
        // a month: at most 20 more states, the same projection rows (± 8), and journal entries only of December 2026 and
        // December 2025 (plus the journal position's 16).
        var small = await MeasureAsync(1);
        var large = await MeasureAsync(10);

        Assert.True(large.States <= small.States + 20, $"The read took {small.States} states over the small company but {large.States} over the large one: it grows with items or entries.");
        Assert.True(large.ProjectionRows <= small.ProjectionRows + 8, $"Projection rows {small.ProjectionRows} → {large.ProjectionRows}: balances must come from monthly rows.");
        foreach (var (name, measured) in new[] { ("small", small), ("large", large) })
        {
            var outside = measured.Entries.Where(e => !KeyFiguresVolume.InPartialMonth(e.Entry.PostingDate)).ToArray();
            Assert.True(
                outside.Length <= PositionSlack,
                $"The {name} read touched {outside.Length} journal entries outside its partial months (e.g. {string.Join(", ", outside.Take(5).Select(e => e.Entry.PostingDate))}); at most {PositionSlack}.");
        }
    }
}
