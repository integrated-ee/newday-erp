using NewDay.Kernel;

namespace NewDay.Modules.Finance;

/// <summary>
/// One use of a G/L account by a setup (docs/specs/inventory.md, "Protected accounts", ADR 0032 item 4): e.g. 1200 as
/// the receivables account of a customer posting group (owner <c>finance</c>), 1500 as an inventory account (owner
/// <c>inventory</c>), 6890 as the write-off losses account (owner <c>payments</c>).
/// </summary>
/// <param name="Account">The account number.</param>
/// <param name="Use">What the account is used as, e.g. <c>receivables</c>, <c>inventory</c>, <c>write-off-losses</c>.</param>
/// <param name="Owner">The module that names the account in its setup, e.g. <c>finance</c>.</param>
/// <param name="NoDirectPosting">
/// True when the use holds only values its own postings make (an inventory account), so the account may not be turned
/// back to direct posting while the use lists it: <c>account.update</c> refuses with <see cref="FinanceErrors.AccountInUse"/>.
/// </param>
public sealed record AccountUse(string Account, string Use, string Owner, bool NoDirectPosting = false);

/// <summary>The provider slots Finance declares for other modules' accounts.</summary>
public static partial class FinanceSlots
{
    /// <summary>
    /// The accounts the setups of a company name, with their use and owner: chained, starting from none. Finance lists the
    /// accounts of its posting groups, general posting setup and tax categories; other modules append theirs (Payments its
    /// payment setup, Inventory its inventory accounts). Finance refuses <c>account.update</c> turning direct posting back
    /// on for a <see cref="AccountUse.NoDirectPosting"/> use, and its setups refuse an account another module lists, both
    /// with <see cref="FinanceErrors.AccountInUse"/>. Providers read one row each, never every setup. A later provider keeps
    /// every use (account, use, owner) and its <see cref="AccountUse.NoDirectPosting"/> (spec period-close erratum #909).
    /// </summary>
    public static readonly ProviderSlot<CompanyId, IReadOnlyList<AccountUse>> AccountUses =
        ProviderSlot.Chained<CompanyId, IReadOnlyList<AccountUse>>(
            "account.uses",
            _ => [],
            keeps: uses => uses.Select(u => new KeptAnswer($"account {u.Account} as {u.Use} of {u.Owner}", u.NoDirectPosting ? 1 : 0)));
}

/// <summary>One account a Finance setup names: the setup's stream, the account and its use.</summary>
/// <param name="Source">The setup's stream, <c>{category}/{key}</c>.</param>
/// <param name="Account">The account.</param>
/// <param name="Use">The use, e.g. <c>receivables</c>.</param>
public sealed record FinanceAccountUseEntry(string Source, string Account, string Use);

/// <summary>
/// The synchronous row <c>finance.account-uses/{company}</c>: every account Finance's own setups name, kept by the fold of
/// their events (ADR 0032, consequences), so the <see cref="FinanceSlots.AccountUses"/> provider reads one row.
/// </summary>
/// <param name="Entries">The entries, by source then use (ordinal).</param>
public sealed record FinanceAccountUsesRow(IReadOnlyList<FinanceAccountUseEntry> Entries);

/// <summary>Finance's side of the account-uses slot: the row's fold, the provider and the checks.</summary>
internal static class AccountUses
{
    /// <summary>The category of the company's row.</summary>
    public const string Category = "finance.account-uses";

    /// <summary>The events of the setups that name accounts.</summary>
    public static readonly IReadOnlyCollection<Type> Events =
    [
        typeof(CustomerPostingGroupCreated),
        typeof(CustomerPostingGroupUpdated),
        typeof(VendorPostingGroupCreated),
        typeof(VendorPostingGroupUpdated),
        typeof(ResourcePostingGroupCreated),
        typeof(ResourcePostingGroupUpdated),
        typeof(GeneralPostingSetupSet),
        typeof(TaxCategoryCreated),
        typeof(TaxCategoryUpdated),
    ];

    /// <summary>The company's row.</summary>
    public static StreamId Row(CompanyId company) => StreamId.For(Category, company.Value.ToString("D"));

    /// <summary>The row key of an event: the company part of the setup's stream key.</summary>
    public static string? Key(StreamId stream, Event _)
    {
        var colon = stream.Key.IndexOf(':', StringComparison.Ordinal);
        return colon > 0 ? stream.Key[..colon] : null;
    }

    /// <summary>Replaces the source's entries with the accounts its state names now.</summary>
    public static FinanceAccountUsesRow? Apply(FinanceAccountUsesRow? row, SyncFoldInput input)
    {
        var source = input.Stream.Category + "/" + input.Stream.Key;
        var named = UsesOf(input.After)
            .Where(u => u.Account is not null)
            .Select(u => new FinanceAccountUseEntry(source, u.Account!, u.Use));
        var entries = (row?.Entries ?? [])
            .Where(e => !string.Equals(e.Source, source, StringComparison.Ordinal))
            .Concat(named)
            .OrderBy(e => e.Source, StringComparer.Ordinal)
            .ThenBy(e => e.Use, StringComparer.Ordinal)
            .ToArray();
        return new FinanceAccountUsesRow(entries);
    }

    private static IEnumerable<(string? Account, string Use)> UsesOf(object? state) => state switch
    {
        CustomerPostingGroupState c => [(c.ReceivablesAccount, "receivables")],
        VendorPostingGroupState v => [(v.PayablesAccount, "payables")],
        ResourcePostingGroupState r => [(r.CostAccount, "resource-cost")],
        GeneralPostingSetupState g => [(g.SalesAccount, "sales"), (g.PurchaseAccount, "purchases")],
        TaxCategoryState t => [(t.PayableAccount, "vat-payable"), (t.DeductibleAccount, "vat-deductible"), (t.ReverseChargePayableAccount, "vat-reverse-charge-payable")],
        _ => [],
    };

    /// <summary>
    /// Refuses with <see cref="FinanceErrors.AccountInUse"/> on <paramref name="field"/> when another module lists
    /// <paramref name="account"/> in the slot. Finance's own uses never refuse: one account may serve several of its setups.
    /// </summary>
    public static void CheckNotOtherModules(CompanyId company, string? account, string field, IReadContext reads, List<TypedError> errors)
    {
        if (account is null)
        {
            return;
        }

        var other = reads.Provide(FinanceSlots.AccountUses, company)
            .FirstOrDefault(u => string.Equals(u.Account, account, StringComparison.Ordinal) && !string.Equals(u.Owner, FinanceModule.ModuleName, StringComparison.Ordinal));
        if (other is not null)
        {
            errors.Add(InUse(other, field));
        }
    }

    /// <summary>The refusal of an account another use holds.</summary>
    /// <param name="use">The use that holds it.</param>
    /// <param name="field">The field that named it.</param>
    public static TypedError InUse(AccountUse use, string field) => new(
        FinanceErrors.AccountInUse,
        $"Account {use.Account} is already used as {use.Use} by {use.Owner}.",
        field,
        "account-one-use",
        args: ErrorArgs.Of(("account", use.Account), ("use", use.Use), ("owner", use.Owner)));

    /// <summary>Lists the accounts of Finance's own setups, from the company's row.</summary>
    internal sealed class Provider : IChainedProvider<CompanyId, IReadOnlyList<AccountUse>>
    {
        public IReadOnlyList<AccountUse> Provide(CompanyId request, IReadOnlyList<AccountUse> previous, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(previous);
            ArgumentNullException.ThrowIfNull(reads);
            var row = reads.Get<FinanceAccountUsesRow>(Row(request));
            if (row is null || row.Entries.Count == 0)
            {
                return previous;
            }

            var own = row.Entries
                .Select(e => new AccountUse(e.Account, e.Use, FinanceModule.ModuleName, false))
                .Distinct()
                .OrderBy(u => u.Account, StringComparer.Ordinal)
                .ThenBy(u => u.Use, StringComparer.Ordinal);
            return [.. previous, .. own];
        }
    }
}
