using System.Text.RegularExpressions;
using NewDay.Modules.Finance;

namespace NewDay.Modules.Reporting;

/// <summary>An account of the chart as reports pick it: its number and category.</summary>
/// <param name="No">The account number.</param>
/// <param name="Category">The account category.</param>
public sealed record ChartAccount(string No, AccountCategory Category);

/// <summary>
/// A parsed account selector (spec "Account selector"): comma-separated items, each an account (<c>2410</c>), an
/// inclusive ordinal range (<c>1000..1999</c>), a prefix (<c>24*</c>), a category (<c>category:Asset</c>,
/// case-insensitive) or <c>*</c>. Pure.
/// </summary>
internal sealed partial class AccountSelector
{
    private readonly IReadOnlyList<Func<ChartAccount, bool>> _items;

    private AccountSelector(IReadOnlyList<Func<ChartAccount, bool>> items) => _items = items;

    /// <summary>Parses a selector; null when it is missing or malformed.</summary>
    /// <param name="text">The selector.</param>
    public static AccountSelector? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        var items = new List<Func<ChartAccount, bool>>();
        foreach (var raw in text.Split(','))
        {
            var item = raw.Trim();
            if (item.Length == 0)
            {
                return null;
            }

            if (item == "*")
            {
                items.Add(_ => true);
            }
            else if (item.StartsWith("category:", StringComparison.OrdinalIgnoreCase))
            {
                var name = item["category:".Length..];
                var category = Enum.GetValues<AccountCategory>().Where(c => string.Equals(c.ToString(), name, StringComparison.OrdinalIgnoreCase)).Select(c => (AccountCategory?)c).FirstOrDefault();
                if (category is not { } picked)
                {
                    return null;
                }

                items.Add(a => a.Category == picked);
            }
            else if (item.Contains("..", StringComparison.Ordinal))
            {
                var split = item.IndexOf("..", StringComparison.Ordinal);
                var low = item[..split];
                var high = item[(split + 2)..];
                if (!IsAccount(low) || !IsAccount(high) || string.CompareOrdinal(low, high) > 0)
                {
                    return null;
                }

                items.Add(a => string.CompareOrdinal(a.No, low) >= 0 && string.CompareOrdinal(a.No, high) <= 0);
            }
            else if (item.EndsWith('*'))
            {
                var prefix = item[..^1];
                if (!IsAccount(prefix))
                {
                    return null;
                }

                items.Add(a => a.No.StartsWith(prefix, StringComparison.Ordinal));
            }
            else if (IsAccount(item))
            {
                items.Add(a => string.Equals(a.No, item, StringComparison.Ordinal));
            }
            else
            {
                return null;
            }
        }

        return new AccountSelector(items);
    }

    /// <summary>True when the selector picks the account.</summary>
    /// <param name="account">An account of the chart.</param>
    public bool Picks(ChartAccount account) => _items.Any(item => item(account));

    /// <summary>The accounts of <paramref name="chart"/> the selector picks, in ordinal order.</summary>
    /// <param name="chart">The chart.</param>
    public IReadOnlyList<ChartAccount> Pick(IEnumerable<ChartAccount> chart) =>
        [.. chart.Where(Picks).OrderBy(a => a.No, StringComparer.Ordinal)];

    private static bool IsAccount(string text) => AccountPattern().IsMatch(text);

    [GeneratedRegex(@"^[A-Z0-9][A-Z0-9._-]{0,19}\z", RegexOptions.CultureInvariant)]
    private static partial Regex AccountPattern();
}
