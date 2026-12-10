using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Finance.Tests.ChartOfAccountsGiven;

namespace NewDay.Modules.Finance.Tests;

/// <summary>
/// The chart of <see cref="ChartOfAccountsGiven"/> plus 5100 accounts 90000..95099 and 5100 currencies; seeded once. The
/// extra accounts are named with letters ("Account AAA", "Account AAB", ...) so no name word starts with a digit: a
/// number search ("24", "9509") can only match by account number.
/// </summary>
public sealed class ManyAccountsAndCurrencies
{
    public const int Extra = 5100;

    public ManyAccountsAndCurrencies()
    {
        Kernel = NewKernel();
        Given(Kernel, [.. Enumerable.Range(0, Extra).Select(i => (Command)new CreateAccount(Guid.NewGuid(), FormattableString.Invariant($"9{i:D4}"), "Account " + Code(i), AccountCategory.Expense))]);
        Codes = [.. Enumerable.Range(0, 26 * 26 * 26).Select(Code).Where(c => c is not "EUR").Take(Extra)];
        Given(Kernel, [.. Codes.Select(c => (Command)new CreateCurrency(Guid.NewGuid(), c, "Currency " + c, 2))]);
    }

    public InMemoryKernel Kernel { get; }

    public IReadOnlyList<string> Codes { get; }

    private static string Code(int i) => new([(char)('A' + (i / 676)), (char)('A' + (i / 26 % 26)), (char)('A' + (i % 26))]);
}

/// <summary>
/// docs/specs/paged-read-models.md L20, L21, L24 for finance (#256): the chart of accounts and the currency list past the
/// old 5000 cap, each page O(page), in number and code order; the account lookup by prefix (A17's examples still hold).
/// </summary>
public sealed class PagedFinanceListTests(ManyAccountsAndCurrencies data) : IClassFixture<ManyAccountsAndCurrencies>
{
    [Fact]
    public async Task L20_L21_the_chart_of_accounts_pages_through_5108_accounts_in_number_order()
    {
        var rows = await PagedReadProbe.AllAsync<AccountListRow>(data.Kernel, FinanceReadNames.AccountList, null, QueryDefinition.MaxLimit, Ct);

        var expected = Chart.Concat(Enumerable.Range(0, ManyAccountsAndCurrencies.Extra).Select(i => FormattableString.Invariant($"9{i:D4}"))).Order(StringComparer.Ordinal);
        Assert.Equal(expected, rows.Select(r => r.No));
        Assert.DoesNotContain(rows, r => r.No == "0500");
    }

    [Fact]
    public async Task L20_L21_the_currency_list_pages_through_5100_currencies_in_code_order()
    {
        var rows = await PagedReadProbe.AllAsync<CurrencyListRow>(data.Kernel, FinanceReadNames.CurrencyList, null, QueryDefinition.MaxLimit, Ct);

        Assert.Equal(data.Codes.Order(StringComparer.Ordinal), rows.Select(r => r.Code).Where(c => c != "EUR"));
        Assert.Equal(rows.Count, rows.Select(r => r.Code).Distinct(StringComparer.Ordinal).Count());
    }

    [Fact]
    public async Task L24_the_account_lookups_search_by_number_prefix_or_name_word_reading_only_the_options()
    {
        // [SCENARIO] L24 with A17: "RECEIV" is a word start of "Receivables" and "Doubtful receivables"; "24" a number
        // prefix and only 2410 has it (90024, 92410, ... contain "24" but do not start with it); "eivables" starts no
        // word; "9509" finds 95090..95099 past the old cap. O(limit) states each.
        var (receiv, read) = await PagedReadProbe.LookupAsync(data.Kernel, FinanceReadNames.Account, "RECEIV", LookupDefinition.DefaultLimit, Ct);
        var (number, _) = await PagedReadProbe.LookupAsync(data.Kernel, FinanceReadNames.Account, "24", LookupDefinition.DefaultLimit, Ct);
        var (inside, _) = await PagedReadProbe.LookupAsync(data.Kernel, FinanceReadNames.Account, "eivables", LookupDefinition.DefaultLimit, Ct);
        var (late, lateRead) = await PagedReadProbe.LookupAsync(data.Kernel, FinanceReadNames.PostingAccount, "9509", LookupDefinition.DefaultLimit, Ct);

        Assert.Equal(["1200", "1210"], receiv.Select(o => o.Id).Order(StringComparer.Ordinal));
        Assert.Equal(["2410"], number.Select(o => o.Id));
        Assert.Empty(inside);
        Assert.Equal(Enumerable.Range(95090, 10).Select(n => n.ToString(System.Globalization.CultureInfo.InvariantCulture)), late.Select(o => o.Id).Order(StringComparer.Ordinal));
        Assert.True(read <= PagedReadProbe.Bound(LookupDefinition.DefaultLimit), $"read {read} states");
        Assert.True(lateRead <= PagedReadProbe.Bound(LookupDefinition.DefaultLimit), $"read {lateRead} states");
    }
}
