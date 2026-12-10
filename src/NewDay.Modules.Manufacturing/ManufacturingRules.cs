using System.Globalization;
using NewDay.Kernel;
using NewDay.Modules.Finance;
using NewDay.Modules.Inventory;

namespace NewDay.Modules.Manufacturing;

/// <summary>Shared checks and reads of the manufacturing handlers. Pure.</summary>
internal static class ManufacturingRules
{
    /// <summary>The most decimals of a quantity, hour, rate or price.</summary>
    public const int Decimals6 = 6;

    public static bool IsCode(string? value) => FinanceCodes.IsValid(value);

    public static bool CompanyExists(IReadContext reads) =>
        reads.Use<CompanyState, bool>(FinanceStreams.Company(reads.Context.Company), s => s is not null);

    public static TypedError CompanyNotFound() => new(
        FinanceErrors.CompanyNotFound,
        "The company of this context has not been created.",
        rule: "company-exists",
        suggestion: new SuggestedCommand(ContractNameAttribute.Of(typeof(CreateCompany))!, "Create the company first."));

    public static string Name<TCommand>()
        where TCommand : Command => ContractNameAttribute.Of(typeof(TCommand))!;

    public static int Decimals(decimal value)
    {
        var scaled = value;
        var decimals = 0;
        while (scaled != decimal.Truncate(scaled) && decimals < 29)
        {
            scaled *= 10;
            decimals++;
        }

        return decimals;
    }

    /// <summary>At least 0 with at most 6 decimals.</summary>
    public static bool NonNegative6(decimal value) => value >= 0 && Decimals(value) <= Decimals6;

    /// <summary>Above 0 with at most 6 decimals.</summary>
    public static bool Positive6(decimal value) => value > 0 && Decimals(value) <= Decimals6;

    public static string At(string list, int i, string? member = null) =>
        string.Create(CultureInfo.InvariantCulture, $"{list}[{i}]") + (member is null ? "" : "." + member);

    public static string Day(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static string Number(decimal value) => value.ToString(CultureInfo.InvariantCulture);

    /// <summary>An item, by a value read; null when it does not exist.</summary>
    public static ItemState? Item(CompanyId company, string? no, IReadContext reads) =>
        IsCode(no) ? reads.Use<ItemState, ItemState?>(InventoryStreams.Item(company, no!), s => s) : null;

    /// <summary>The costing method of an item, by a value read; null when it does not exist.</summary>
    public static CostingMethod? Method(CompanyId company, string no, IReadContext reads) =>
        IsCode(no) ? reads.Use<ItemState, CostingMethod?>(InventoryStreams.Item(company, no), s => s?.CostingMethod) : null;

    public static TypedError ItemNotFound(string? item, string field) => new(
        InventoryErrors.ItemNotFound,
        $"There is no item '{item}'.",
        field,
        "item-exists",
        new SuggestedCommand(ContractNameAttribute.Of(typeof(CreateItem))!, "Create the item first."),
        ErrorArgs.Of(("item", item)));

    /// <summary>The period refusal of a posting date, or null when the period is open.</summary>
    public static TypedError? CheckPeriod(CompanyId company, DateOnly date, string commandName, IReadContext reads)
    {
        var verdict = reads.Use<PeriodCalendar, PeriodVerdict>(Periods.Calendar(company), c => PeriodCalendar.Check(c, date, commandName));
        return verdict.Allowed ? null : PeriodRefusals.Of(date, verdict, reads.PeriodOpenerCommand);
    }

    /// <summary>The accounting currency, by a value read of the company.</summary>
    public static Currency AccountingCurrency(IReadContext reads) =>
        reads.Use<CompanyState, (string Code, int Decimals)?>(FinanceStreams.Company(reads.Context.Company), s => s is null ? null : (s.BaseCurrency, s.BaseCurrencyDecimals)) is { } c
            ? new Currency(c.Code, c.Decimals)
            : new Currency("EUR", 2);

    /// <summary>Rounds to the currency's precision, half away from zero.</summary>
    public static decimal Round(decimal amount, int decimals = 2) => decimal.Round(amount, decimals, MidpointRounding.AwayFromZero);

    /// <summary>The account uses other modules report, by a provider read.</summary>
    public static AccountUse? OtherUse(CompanyId company, string account, Func<AccountUse, bool> mine, IReadContext reads) =>
        reads.Provide(FinanceSlots.AccountUses, company).FirstOrDefault(u => u.Account == account && !mine(u));

    public static TypedError InUse(AccountUse use, string field) => new(
        FinanceErrors.AccountInUse,
        $"Account {use.Account} is already used as {use.Use} by {use.Owner}.",
        field,
        "account-one-use",
        args: ErrorArgs.Of(("account", use.Account), ("use", use.Use), ("owner", use.Owner)));

    /// <summary>An existing, unblocked account that allows direct posting; adds the refusal and returns false otherwise.</summary>
    public static bool DirectPostingAccount(CompanyId company, string? account, string field, IReadContext reads, List<TypedError> errors)
    {
        if (account is null || !IsCode(account))
        {
            errors.Add(new TypedError(FinanceErrors.AccountNotFound, $"Account '{account}' does not exist.", field, "account-exists", args: ErrorArgs.Of(("account", account))));
            return false;
        }

        if (PostingSetup.DirectPostingAccount(company, account, field, reads) is { Error: { } error })
        {
            errors.Add(error);
            return false;
        }

        return true;
    }
}
