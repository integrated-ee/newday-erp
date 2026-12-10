using CsCheck;
using static NewDay.Modules.Finance.Tests.ChartOfAccountsGiven;
using static NewDay.Modules.Finance.Tests.TestData;

namespace NewDay.Modules.Finance.Tests;

/// <summary>
/// Spec chart-of-accounts A20: for random balanced postings over the chart, every account's balance is the same
/// number wherever it is shown: the list row, the record, the sum of its journal lines over every page, explain,
/// and the sum the test itself kept of what it posted.
/// </summary>
public sealed class ChartOfAccountsPropertyTests
{
    private static readonly DateOnly FirstDay = new(2026, 1, 1);

    /// <summary>One entry: a posting date in Jan–Oct 2026, up to four lines, balanced by a last line on a random account.</summary>
    private static readonly Gen<(int Day, (string Account, decimal Amount)[] Lines, string Balancing)> Entry =
        Gen.Select(
            Gen.Int[0, 300],
            Gen.Select(Gen.OneOf(Chart), Gen.Int[1, 1_000_000], Gen.Bool, (account, cents, credit) => (account, (credit ? -cents : cents) / 100m)).Array[1, 4],
            Gen.OneOf(Chart));

    [Fact]
    public Task A20_list_balance_equals_record_balance_equals_the_sum_of_the_journal_lines_equals_explain() =>
        Check.SampleAsync(
            Entry.Array[1, 8],
            async entries =>
            {
                var kernel = NewKernel();
                var posted = Chart.ToDictionary(a => a, _ => 0m, StringComparer.Ordinal);
                for (var i = 0; i < entries.Length; i++)
                {
                    var (day, lines, balancing) = entries[i];
                    var balance = -lines.Sum(l => l.Amount);
                    (string, decimal)[] all = balance == 0m ? [.. lines] : [.. lines, (balancing, balance)];
                    Post(kernel, FirstDay.AddDays(day), "D" + (i + 1), all);
                    foreach (var (account, amount) in all)
                    {
                        posted[account] += amount;
                    }
                }

                var list = await AllRowsAsync(kernel, FinanceReadNames.AccountList, limit: 3);
                Assert.Equal(Chart, list.Select(r => Text(r, "no")).ToArray());
                foreach (var account in Chart)
                {
                    var (_, record) = await AccountRecordAsync(kernel, account);
                    var journal = await LinesOfAsync(kernel, account, limit: 2);

                    Assert.Equal(posted[account], Amount(Row(list, account), "balance"));
                    Assert.Equal(posted[account], Amount(record, "balance"));
                    Assert.Equal(posted[account], journal.Sum(Net));
                    Assert.Equal(posted[account], await ExplainedBalanceAsync(kernel, account));
                }

                Assert.Equal(0m, posted.Values.Sum());
            },
            iter: 40,
            threads: 1);
}
