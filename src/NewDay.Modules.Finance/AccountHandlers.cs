using NewDay.Kernel;

namespace NewDay.Modules.Finance;

/// <summary>Handlers and projection of G/L accounts.</summary>
internal static class AccountHandlers
{
    public static Decision Create(CreateAccount c, IReadContext reads)
    {
        if (!Rules.CompanyExists(reads))
        {
            return Decision.Refuse(Rules.CompanyNotFound());
        }

        var errors = new List<TypedError>();
        if (!Rules.IsCode(c.No))
        {
            errors.Add(new TypedError(FinanceErrors.AccountNoInvalid, $"'{c.No}' is not a valid account number: 1–20 characters, A–Z, 0–9, '.', '-' or '_'.", "no", "code-format"));
        }

        if (Rules.IsBlank(c.Name))
        {
            errors.Add(new TypedError(FinanceErrors.AccountNameRequired, "The account needs a name.", "name", "name-required"));
        }

        if (!Enum.IsDefined(c.Category))
        {
            errors.Add(CategoryInvalid());
        }
        else if (c.Cash && c.Category != AccountCategory.Asset)
        {
            errors.Add(CashNotAsset("cash"));
        }

        if (Rules.RefuseIfAny(errors) is { } refusal)
        {
            return refusal;
        }

        var stream = FinanceStreams.Account(reads.Context.Company, c.No);
        if (reads.Get<AccountState>(stream) is not null)
        {
            return Decision.Refuse(new TypedError(
                FinanceErrors.AccountDuplicate,
                $"Account {c.No} already exists.",
                "no",
                "account-unique",
                new SuggestedCommand(Rules.Name<UpdateAccount>(), "Change the existing account instead.")));
        }

        return Decision.Emit(stream, new AccountCreated(c.No, c.Name, c.Category, c.DirectPosting) { Cash = c.Cash });
    }

    public static Decision Update(UpdateAccount c, IReadContext reads)
    {
        if (!Rules.CompanyExists(reads))
        {
            return Decision.Refuse(Rules.CompanyNotFound());
        }

        var stream = Rules.IsCode(c.No) ? FinanceStreams.Account(reads.Context.Company, c.No) : default;
        var state = Rules.IsCode(c.No) ? reads.Get<AccountState>(stream) : null;
        if (state is null)
        {
            return Decision.Refuse(Rules.AccountNotFound(c.No, "no"));
        }

        var errors = new List<TypedError>();
        if (c.Name is not null && Rules.IsBlank(c.Name))
        {
            errors.Add(new TypedError(FinanceErrors.AccountNameRequired, "The account needs a name.", "name", "name-required"));
        }

        if (c.Category is { } category && !Enum.IsDefined(category))
        {
            errors.Add(CategoryInvalid());
        }

        if (c.ExpectedVersion is { } expected && expected != state.Version)
        {
            errors.Add(new TypedError(
                FinanceErrors.AccountVersionConflict,
                FormattableString.Invariant($"Account {c.No} is at version {state.Version}, not {expected}; reload it and apply the change again."),
                "expectedVersion",
                "version-current"));
        }

        // The cash mark (spec home-key-figures HK2, HK3): left out keeps it, given as true marks, false or null unmarks.
        // Only an asset account can be a cash account: marking another refuses on cash, moving a marked one out of the
        // assets on category.
        var cash = c.Cash is { } given ? given.Value == true : state.Cash;
        var nextCategory = c.Category ?? state.Category;
        if (cash && Enum.IsDefined(nextCategory) && nextCategory != AccountCategory.Asset)
        {
            errors.Add(CashNotAsset(c.Cash is { Value: true } && (c.Category is null || !state.Cash) ? "cash" : "category"));
        }

        // An account a use holds only its own postings on (an inventory account) stays without direct posting (spec
        // inventory INV32): Finance never names the use, the slot's NoDirectPosting flag does.
        if (c.DirectPosting == true && !state.DirectPosting
            && reads.Provide(FinanceSlots.AccountUses, reads.Context.Company)
                .FirstOrDefault(u => u.NoDirectPosting && string.Equals(u.Account, state.No, StringComparison.Ordinal)) is { } protecting)
        {
            errors.Add(AccountUses.InUse(protecting, "directPosting"));
        }

        if (Rules.RefuseIfAny(errors) is { } refusal)
        {
            return refusal;
        }

        var next = state with
        {
            Name = c.Name ?? state.Name,
            Category = nextCategory,
            DirectPosting = c.DirectPosting ?? state.DirectPosting,
            Blocked = c.Blocked ?? state.Blocked,
            Cash = cash,
        };

        return next == state
            ? Decision.None
            : Decision.Emit(stream, new AccountUpdated(state.No, state.Version + 1, next.Name, next.Category, next.DirectPosting, next.Blocked) { Cash = next.Cash });
    }

    private static TypedError CashNotAsset(string field) =>
        new(FinanceErrors.AccountCashNotAsset, "Only an asset account can be a cash account.", field, "cash-account-is-asset");

    private static TypedError CategoryInvalid() =>
        new(FinanceErrors.AccountCategoryInvalid, "The category must be asset, liability, equity, income or expense.", "category", "category-defined");

    public static AccountState? Apply(AccountState? state, Event e) => e switch
    {
        AccountCreated c => new AccountState(c.No, c.Name, c.Category, c.DirectPosting, false, 1) { Cash = c.Cash },
        AccountUpdated u => new AccountState(u.No, u.Name, u.Category, u.DirectPosting, u.Blocked, u.Version) { Cash = u.Cash },
        _ => state,
    };
}
