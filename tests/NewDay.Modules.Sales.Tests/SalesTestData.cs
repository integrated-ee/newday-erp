using System.Globalization;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Localization.EU;
using NewDay.Modules.Finance;

namespace NewDay.Modules.Sales.Tests;

/// <summary>
/// Shared givens for the sales scenarios: company EE (fiscal year from 1 Jan 2026, created in its own
/// context so the 2026 periods are open), the Estonian pack applied (accounts 1200/3000/2410, VAT
/// categories, posting groups DOMESTIC/SERVICES/GOODS, series SI and SC), and customer C in DOMESTIC
/// with 14 days' payment terms. Every command runs in <see cref="TestContexts.Default"/>.
/// </summary>
public static class SalesTestData
{
    /// <summary>The company of the default test context.</summary>
    public static readonly CompanyId Company = TestContexts.Default.Company;

    /// <summary>Customer C of the slice spec.</summary>
    public static readonly Guid CustomerC = new("00000000-0000-4000-8000-00000000c0c1");

    /// <summary>A second customer, for tests that need two.</summary>
    public static readonly Guid CustomerD = new("00000000-0000-4000-8000-00000000c0d1");

    /// <summary>Customer C's name.</summary>
    public const string CustomerName = "Acme OÜ";

    /// <summary>The posting date of spec V1: 5 Nov 2026.</summary>
    public static readonly DateOnly Nov5 = new(2026, 11, 5);

    /// <summary>The date the Estonian standard rate of 24% is valid from.</summary>
    public static readonly DateOnly StandardRateFrom = new(2025, 7, 1);

    public const string Eur = "EUR";

    public const string Usd = "USD";

    /// <summary>The modules of a sales company: finance, sales and the country packs, in hook order.</summary>
    public static IModule[] AllModules() => [new FinanceModule(), new SalesModule(), new EuLocalizationModule(), new EstonianLocalizationModule()];

    public static Guid Id() => Guid.NewGuid();

    public static DateOnly Day(string iso) => DateOnly.ParseExact(iso, "yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static decimal Dec(string text) => decimal.Parse(text, NumberStyles.Number, CultureInfo.InvariantCulture);

    /// <summary>The company EE, EUR with 2 decimals, fiscal year from 1 Jan 2026.</summary>
    public static CreateCompany NewCompany(Guid? commandId = null) =>
        new(commandId ?? Id(), Company.Value, "Demo OÜ", "12345678", Eur, "EE", new DateOnly(2026, 1, 1));

    public static ApplyCountryPack ApplyPack(Guid? commandId = null) => new(commandId ?? Id(), EstonianLocalizationModule.PackCode);

    /// <summary>Customer C (or another id) in DOMESTIC with 14 days' payment terms and every optional text set.</summary>
    public static CreateCustomer NewCustomer(Guid? customerId = null, string postingGroup = EstonianPostingGroups.Domestic, int paymentTermsDays = 14, string name = CustomerName, Guid? commandId = null) =>
        new(commandId ?? Id(), customerId ?? CustomerC, name, postingGroup, paymentTermsDays, "10000001", "EE100000001", "Tartu mnt 1, Tallinn", VatTreatment: global::NewDay.Modules.Finance.PartyVatTreatment.Domestic);

    /// <summary>A line of <paramref name="quantity"/> × <paramref name="unitPrice"/>, SERVICES at STANDARD unless given.</summary>
    public static SalesLine Line(decimal quantity, decimal unitPrice, string description = "Consulting", string productGroup = EstonianPostingGroups.Services, string taxCategory = EstonianTaxCategories.Standard, IReadOnlyList<DimensionValueRef>? dimensions = null) =>
        new(description, quantity, unitPrice, productGroup, taxCategory, dimensions);

    /// <summary>An invoice to customer C (unless given) posting on 5 Nov 2026 (unless given).</summary>
    public static PostSalesInvoice Invoice(params SalesLine[] lines) => new(Id(), CustomerC, Nov5, lines);

    /// <summary>Spec V1: 3 × 100.00 and 1 × 50.00 at 24%.</summary>
    public static PostSalesInvoice V1Invoice(Guid? commandId = null) =>
        new(commandId ?? Id(), CustomerC, Nov5, [Line(3m, 100.00m, "Consulting"), Line(1m, 50.00m, "Travel")]);

    public static PostSalesCreditMemo CreditMemo(string invoiceNo, DateOnly postingDate, Guid? commandId = null) =>
        new(commandId ?? Id(), invoiceNo, postingDate);

    public static CreateCurrency CreateUsd(Guid? commandId = null) => new(commandId ?? Id(), Usd, "US dollar", 2);

    public static SetExchangeRate UsdRate(DateOnly validFrom, decimal rate, Guid? commandId = null) => new(commandId ?? Id(), Usd, validFrom, rate);

    /// <summary>A scenario with the sales modules and company EE with the Estonian pack applied, but no customer.</summary>
    public static Scenario WithPack() => Scenario.For(AllModules()).GivenExecuted(NewCompany(), ApplyPack());

    /// <summary>A scenario with the pack applied and customer C (DOMESTIC, 14 days).</summary>
    public static Scenario WithCustomer() => WithPack().GivenExecuted(NewCustomer());

    /// <summary>A kernel with company EE and the pack applied, then <paramref name="more"/> executed each as its own plan.</summary>
    /// <param name="time">The kernel's clock for commit times; null for the system clock.</param>
    /// <param name="more">Further givens.</param>
    public static InMemoryKernel NewKernel(TimeProvider? time, params Command[] more)
    {
        var kernel = new InMemoryKernel(ModuleCatalog.Build(AllModules()), time);
        Given(kernel, TestContexts.Default, [NewCompany(), ApplyPack(), .. more]);
        return kernel;
    }

    /// <summary>Executes each command as its own plan; fails the test unless each commits.</summary>
    public static void Given(InMemoryKernel kernel, CommandContext context, params Command[] commands)
    {
        foreach (var command in commands)
        {
            var result = kernel.Execute(context, CommandPlan.Of(command));
            Assert.True(
                result.Committed && result.Succeeded,
                $"Test setup: {ContractNameAttribute.Of(command.GetType())} must commit, but got {KernelJson.Canonical(result.Errors)}");
        }
    }

    /// <summary>Executes one command as a plan; fails the test unless it commits.</summary>
    public static ExecutionResult Run(InMemoryKernel kernel, CommandContext context, Command command)
    {
        var result = kernel.Execute(context, CommandPlan.Of(command));
        Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())} must commit, but got {KernelJson.Canonical(result.Errors)}");
        return result;
    }

    /// <summary>The one committed entry with this document number.</summary>
    public static PostedEntry Entry(InMemoryKernel kernel, string documentNo) =>
        Assert.Single(kernel.Journal, e => string.Equals(e.Entry.DocumentNo, documentNo, StringComparison.Ordinal));

    /// <summary>The one error of the plan with this code.</summary>
    public static TypedError Error(ScenarioResult result, string code) => Assert.Single(result.Executed.Errors, e => e.Code == code);

    /// <summary>Canonical JSON, the comparison the scenario DSL uses (decimals normalized).</summary>
    public static string Json(object? value) => KernelJson.Canonical(value);

    /// <summary>Account and amount of every line of an entry, in order.</summary>
    public static (string Account, decimal Amount)[] AccountsAndAmounts(JournalEntry entry) =>
        [.. entry.Lines.Select(l => (l.Account, l.Amount.Amount))];

    public static CancellationToken Ct => TestContext.Current.CancellationToken;
}

/// <summary>A clock the test moves by hand, for commit times in history and explain.</summary>
/// <param name="start">The first time.</param>
public sealed class TestClock(DateTimeOffset start) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = start;

    public override DateTimeOffset GetUtcNow() => Now;
}
