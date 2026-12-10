using System.Globalization;
using NewDay.Kernel;
using NewDay.Modules.Finance;

namespace NewDay.Modules.Inventory;

/// <summary>Shared checks and texts of the inventory handlers. Pure.</summary>
internal static class InventoryRules
{
    /// <summary>The most lines of one stock document.</summary>
    public const int MaxLines = 500;

    /// <summary>The most decimals of a quantity and a unit cost.</summary>
    public const int QuantityDecimals = 6;

    /// <summary>The contract name of a command type, for suggestions.</summary>
    public static string Name<TCommand>()
        where TCommand : Command => ContractNameAttribute.Of(typeof(TCommand))!;

    /// <summary>A code of the item alphabet: 1–<paramref name="max"/> uppercase letters, digits, '.', '-' or '_'.</summary>
    public static bool IsCode(string? value, int max = 20) => FinanceCodes.IsValid(value) && value!.Length <= max;

    /// <summary>The company's state, or null when it has not been created (a value read of what postings use).</summary>
    public static Currency? AccountingCurrency(IReadContext reads) =>
        reads.Use<CompanyState, (string Code, int Decimals)?>(FinanceStreams.Company(reads.Context.Company), s => s is null ? null : (s.BaseCurrency, s.BaseCurrencyDecimals)) is { } c
            ? new Currency(c.Code, c.Decimals)
            : null;

    /// <summary>True when the company of the context exists.</summary>
    public static bool CompanyExists(IReadContext reads) =>
        reads.Use<CompanyState, bool>(FinanceStreams.Company(reads.Context.Company), s => s is not null);

    /// <summary>The refusal of a command whose company does not exist.</summary>
    public static TypedError CompanyNotFound() => new(
        FinanceErrors.CompanyNotFound,
        "The company of this context has not been created.",
        rule: "company-exists",
        suggestion: new SuggestedCommand(ContractNameAttribute.Of(typeof(CreateCompany))!, "Create the company first."));

    /// <summary>True when the product posting group exists.</summary>
    public static bool ProductGroupExists(CompanyId company, string? group, IReadContext reads) =>
        FinanceCodes.IsValid(group) && reads.Use<ProductPostingGroupState, bool>(FinanceStreams.ProductPostingGroup(company, group!), s => s is not null);

    /// <summary>The refusal of an unknown product posting group.</summary>
    public static TypedError ProductGroupNotFound(string? group, string field) => new(
        FinanceErrors.PostingGroupNotFound,
        $"Product posting group '{group}' does not exist.",
        field,
        "product-group-exists",
        new SuggestedCommand(ContractNameAttribute.Of(typeof(CreateProductPostingGroup))!, "Create the product posting group first."),
        ErrorArgs.Of(("group", group)));

    /// <summary>True when the quantity is above 0 with at most 6 decimals (and whole when <paramref name="whole"/>).</summary>
    public static bool QuantityValid(decimal quantity, bool whole) =>
        quantity > 0 && Decimals(quantity) <= QuantityDecimals && (!whole || quantity == decimal.Truncate(quantity));

    /// <summary>The number of significant decimals of a value (trailing zeros do not count).</summary>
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

    /// <summary>Rounds to the currency's precision, half away from zero.</summary>
    public static decimal Round(decimal amount, Currency currency) => decimal.Round(amount, currency.Decimals, MidpointRounding.AwayFromZero);

    /// <summary>A number as invariant text, for error args.</summary>
    public static string Number(decimal value) => value.ToString(CultureInfo.InvariantCulture);

    /// <summary>A date as yyyy-MM-dd, for error args.</summary>
    public static string Day(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>The kebab-case wire value of an enum member, e.g. <c>lot-and-serial</c>.</summary>
    public static string Wire<TEnum>(TEnum value)
        where TEnum : struct, Enum
    {
        var name = value.ToString();
        var text = new System.Text.StringBuilder(name.Length + 4);
        for (var i = 0; i < name.Length; i++)
        {
            var c = name[i];
            if (char.IsUpper(c))
            {
                if (i > 0)
                {
                    text.Append('-');
                }

                text.Append(char.ToLowerInvariant(c));
            }
            else
            {
                text.Append(c);
            }
        }

        return text.ToString();
    }

    /// <summary>The period refusal of a posting date, or null when the period is open.</summary>
    public static TypedError? CheckPeriod(CompanyId company, DateOnly date, string commandName, IReadContext reads)
    {
        var verdict = reads.Use<PeriodCalendar, PeriodVerdict>(Periods.Calendar(company), c => PeriodCalendar.Check(c, date, commandName));
        return verdict.Allowed ? null : PeriodRefusals.Of(date, verdict, reads.PeriodOpenerCommand);
    }

    /// <summary>The refusal of an unknown item.</summary>
    public static TypedError ItemNotFound(string? item, string field) => new(
        InventoryErrors.ItemNotFound,
        $"There is no item '{item}'.",
        field,
        "item-exists",
        new SuggestedCommand(Name<CreateItem>(), "Create the item first."),
        ErrorArgs.Of(("item", item)));

    /// <summary>The refusal of an unknown location.</summary>
    public static TypedError LocationNotFound(string? location, string field) => new(
        InventoryErrors.LocationNotFound,
        $"There is no location '{location}'.",
        field,
        "location-exists",
        new SuggestedCommand(Name<CreateLocation>(), "Create the location first."),
        ErrorArgs.Of(("location", location)));

    /// <summary>The item record, read for what a posting uses (a value read).</summary>
    public static ItemState? Item(CompanyId company, string? no, IReadContext reads) =>
        IsCode(no) ? reads.Use<ItemState, ItemState?>(InventoryStreams.Item(company, no!), s => s) : null;

    /// <summary>The location record with its bins (a version read: the bins are a list).</summary>
    public static LocationState? Location(CompanyId company, string? code, IReadContext reads) =>
        IsCode(code) ? reads.Get<LocationState>(InventoryStreams.Location(company, code!)) : null;

    /// <summary>The inventory posting setup of a product group (a value read).</summary>
    public static InventoryPostingSetupState? Setup(CompanyId company, string group, IReadContext reads) =>
        FinanceCodes.IsValid(group) ? reads.Use<InventoryPostingSetupState, InventoryPostingSetupState?>(InventoryStreams.PostingSetup(company, group), s => s) : null;

    /// <summary>The accounts named as inventory accounts by any setup of the company (a version read of one row).</summary>
    public static IReadOnlyList<string> InventoryAccounts(CompanyId company, IReadContext reads) =>
        reads.Get<InventoryAccountUsesRow>(InventoryStreams.AccountUses(company))?.Accounts ?? [];

    /// <summary>The name of an account, or its number.</summary>
    public static string AccountName(CompanyId company, string account, IReadContext reads) => PostingSetup.AccountName(company, account, reads);
}
