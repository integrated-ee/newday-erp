using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Modules.Inventory;

/// <summary>
/// The inventory posting setup (<c>inventory.set-posting-setup</c>) and the protection of inventory accounts through
/// finance's <see cref="FinanceSlots.AccountUses"/> slot (docs/specs/inventory.md, "Protected inventory accounts").
/// </summary>
internal static class PostingSetupHandlers
{
    /// <summary>The use of an inventory account in <see cref="FinanceSlots.AccountUses"/>.</summary>
    public const string InventoryUse = "inventory";

    public static Decision Set(SetInventoryPostingSetup c, IReadContext reads)
    {
        if (!InventoryRules.CompanyExists(reads))
        {
            return Decision.Refuse(InventoryRules.CompanyNotFound());
        }

        var company = reads.Context.Company;
        var errors = new List<TypedError>();
        if (!InventoryRules.ProductGroupExists(company, c.ProductGroup, reads))
        {
            errors.Add(InventoryRules.ProductGroupNotFound(c.ProductGroup, "productGroup"));
        }

        var stream = FinanceCodes.IsValid(c.ProductGroup) ? InventoryStreams.PostingSetup(company, c.ProductGroup) : (StreamId?)null;
        var existing = stream is { } s ? reads.Get<InventoryPostingSetupState>(s) : null;
        CheckInventoryAccount(company, c.InventoryAccount, existing, reads, errors);
        CheckAdjustmentAccount(company, c.AdjustmentAccount, c.InventoryAccount, reads, errors);
        foreach (var (account, field) in new[] { (c.PurchasePriceVarianceAccount, "purchasePriceVarianceAccount"), (c.StandardRevaluationAccount, "standardRevaluationAccount"), (c.ProductionConsumptionAccount, "productionConsumptionAccount") })
        {
            if (account is not null)
            {
                CheckAdjustmentAccount(company, account, c.InventoryAccount, reads, errors, field);
            }
        }

        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        return Decision.Save(stream!.Value, new InventoryPostingSetupState(c.ProductGroup, c.InventoryAccount, c.AdjustmentAccount, c.PurchasePriceVarianceAccount, c.StandardRevaluationAccount, c.ProductionConsumptionAccount));
    }

    private static void CheckInventoryAccount(CompanyId company, string account, InventoryPostingSetupState? existing, IReadContext reads, List<TypedError> errors)
    {
        const string field = "inventoryAccount";
        if (existing is not null && existing.InventoryAccount != account)
        {
            errors.Add(new TypedError(
                InventoryErrors.AccountLocked,
                $"The inventory account of {existing.ProductGroup} is {existing.InventoryAccount} and cannot change.",
                field,
                "inventory-account-fixed",
                args: ErrorArgs.Of(("productGroup", existing.ProductGroup), ("account", existing.InventoryAccount))));
            return;
        }

        var state = FinanceCodes.IsValid(account) ? reads.Use<AccountState, AccountState?>(FinanceStreams.Account(company, account), a => a) : null;
        if (state is null)
        {
            errors.Add(AccountNotFound(account, field));
            return;
        }

        if (state.Blocked)
        {
            errors.Add(AccountBlocked(account, field));
            return;
        }

        if (state.DirectPosting)
        {
            errors.Add(new TypedError(
                InventoryErrors.AccountAllowsDirectPosting,
                $"Inventory account {account} allows direct posting; only stock documents may post to it.",
                field,
                "inventory-account-no-direct-posting",
                new SuggestedCommand(ContractNameAttribute.Of(typeof(UpdateAccount))!, $"Turn direct posting off on account {account}."),
                ErrorArgs.Of(("account", account))));
        }

        // Any other use refuses, whoever holds it; the same account as inventory account of another group is one use.
        var other = reads.Provide(FinanceSlots.AccountUses, company)
            .FirstOrDefault(u => u.Account == account && !(u.Owner == InventoryModule.ModuleName && u.Use == InventoryUse));
        if (other is not null)
        {
            errors.Add(new TypedError(
                FinanceErrors.AccountInUse,
                $"Account {account} is already used as {other.Use} by {other.Owner}.",
                field,
                "account-one-use",
                args: ErrorArgs.Of(("account", account), ("use", other.Use), ("owner", other.Owner))));
        }
    }

    private static void CheckAdjustmentAccount(CompanyId company, string account, string inventoryAccount, IReadContext reads, List<TypedError> errors, string field = "adjustmentAccount")
    {
        if (account == inventoryAccount || InventoryRules.InventoryAccounts(company, reads).Contains(account, StringComparer.Ordinal))
        {
            errors.Add(new TypedError(InventoryErrors.AdjustmentIsInventory, $"Account {account} is an inventory account.", field, "adjustment-not-inventory", args: ErrorArgs.Of(("account", account))));
            return;
        }

        if (PostingSetup.DirectPostingAccount(company, account, field, reads) is { Error: { } error })
        {
            errors.Add(error);
        }
    }

    private static TypedError AccountNotFound(string account, string field) => new(
        FinanceErrors.AccountNotFound,
        $"Account '{account}' does not exist.",
        field,
        "account-exists",
        new SuggestedCommand(ContractNameAttribute.Of(typeof(CreateAccount))!, "Create the account first."),
        ErrorArgs.Of(("account", account)));

    private static TypedError AccountBlocked(string account, string field) => new(
        FinanceErrors.AccountBlocked,
        $"Account {account} is blocked.",
        field,
        "account-not-blocked",
        args: ErrorArgs.Of(("account", account)));

    /// <summary>
    /// The account-uses row's fold (a record projection of the setups): every inventory account a setup names, in the
    /// order first named, never removed.
    /// </summary>
    public static IReadOnlyList<string> UsesKeys(StreamId record, InventoryPostingSetupState? before, InventoryPostingSetupState after) =>
        [InventoryStreams.CompanyOf(record)];

    public static InventoryAccountUsesRow? ApplyUses(string key, InventoryAccountUsesRow? row, StreamId record, InventoryPostingSetupState? before, InventoryPostingSetupState after)
    {
        var accounts = row?.Accounts ?? [];
        return accounts.Contains(after.InventoryAccount, StringComparer.Ordinal)
            ? row ?? new InventoryAccountUsesRow(accounts)
            : new InventoryAccountUsesRow([.. accounts, after.InventoryAccount]);
    }

    /// <summary>Lists every account a setup has named as inventory account: use <c>inventory</c>, no direct posting.</summary>
    internal sealed class AccountUsesProvider : IChainedProvider<CompanyId, IReadOnlyList<AccountUse>>
    {
        public IReadOnlyList<AccountUse> Provide(CompanyId request, IReadOnlyList<AccountUse> previous, IReadContext reads)
        {
            ArgumentNullException.ThrowIfNull(previous);
            ArgumentNullException.ThrowIfNull(reads);
            var accounts = reads.Get<InventoryAccountUsesRow>(InventoryStreams.AccountUses(request))?.Accounts ?? [];
            return accounts.Count == 0
                ? previous
                : [.. previous, .. accounts.Select(a => new AccountUse(a, InventoryUse, InventoryModule.ModuleName, NoDirectPosting: true))];
        }
    }
}
