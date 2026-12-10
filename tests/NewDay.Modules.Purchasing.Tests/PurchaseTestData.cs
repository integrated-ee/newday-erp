using System.Globalization;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Localization.EU;
using NewDay.Modules.Finance;

namespace NewDay.Modules.Purchasing.Tests;

/// <summary>
/// Shared givens for the purchase scenarios (docs/specs/slice-2/purchases.md): company EE (fiscal year from 1 Jan
/// 2026, created in its own context so the 2026 periods are open), the Estonian pack applied (accounts 2100, 4000,
/// 4100, 1310, 2411, VAT categories, vendor posting groups DOMESTIC/EU/FOREIGN, series PI and PC), vendor V
/// "Kontoritarbed OÜ" (DOMESTIC, 14 days) and vendor W "Cloudware Ltd" (EU, 30 days). Every command runs in
/// <see cref="TestContexts.Default"/> (a person) unless a test says otherwise.
/// </summary>
public static class PurchaseTestData
{
    /// <summary>The company of the default test context.</summary>
    public static readonly CompanyId Company = TestContexts.Default.Company;

    /// <summary>Vendor V of the spec: a domestic office supplier.</summary>
    public static readonly Guid VendorV = new("00000000-0000-4000-8000-00000000f0f1");

    /// <summary>Vendor W of the spec: an EU software vendor (reverse charge).</summary>
    public static readonly Guid VendorW = new("00000000-0000-4000-8000-00000000f0f2");

    public const string VendorVName = "Kontoritarbed OÜ";

    public const string VendorWName = "Cloudware Ltd";

    public const string VendorVReg = "10000002";

    public const string VendorVVat = "EE100000002";

    public const string VendorVAddress = "Pärnu mnt 10, Tallinn";

    /// <summary>Account 4100 Mitmesugused tegevuskulud (other operating expenses) of the Estonian pack.</summary>
    public const string OtherExpenses = "4100";

    /// <summary>The names the Estonian pack gives the expense accounts; the expense lines are named after them.</summary>
    public const string PurchasesName = "Kaubad, materjal ja teenused";

    public const string OtherExpensesName = "Mitmesugused tegevuskulud";

    /// <summary>Valid IBANs (ISO 13616 check digits) and one with a wrong check digit.</summary>
    public const string IbanA = "EE382200221020145685";

    public const string IbanB = "EE471000001020145685";

    public const string IbanForeign = "DE89370400440532013000";

    public const string IbanBadCheckDigit = "EE382200221020145684";

    /// <summary>The posting date of the main scenario: 5 Nov 2026.</summary>
    public static readonly DateOnly Nov5 = new(2026, 11, 5);

    /// <summary>The vendor's invoice date in the main scenario: 3 Nov 2026.</summary>
    public static readonly DateOnly Nov3 = new(2026, 11, 3);

    /// <summary>The date the Estonian standard rate of 24% is valid from.</summary>
    public static readonly DateOnly StandardRateFrom = new(2025, 7, 1);

    public const string Eur = "EUR";

    public const string Usd = "USD";

    /// <summary>The modules of a purchasing company: finance, purchasing and the country packs, in hook order.</summary>
    public static IModule[] AllModules() => [new FinanceModule(), new PurchasingModule(), new EuLocalizationModule(), new EstonianLocalizationModule()];

    public static Guid Id() => Guid.NewGuid();

    public static DateOnly Day(string iso) => DateOnly.ParseExact(iso, "yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static decimal Dec(string text) => decimal.Parse(text, NumberStyles.Number, CultureInfo.InvariantCulture);

    /// <summary>The company EE, EUR with 2 decimals, fiscal year from 1 Jan 2026.</summary>
    public static CreateCompany NewCompany(Guid? commandId = null) =>
        new(commandId ?? Id(), Company.Value, "Demo OÜ", "12345678", Eur, "EE", new DateOnly(2026, 1, 1));

    public static ApplyCountryPack ApplyPack(Guid? commandId = null) => new(commandId ?? Id(), EstonianLocalizationModule.PackCode);

    /// <summary>Vendor V (or another id) in DOMESTIC with 14 days' payment terms, every optional text set and no bank account.</summary>
    public static CreateVendor NewVendor(
        Guid? vendorId = null,
        string postingGroup = EstonianPostingGroups.Domestic,
        int? paymentTermsDays = 14,
        string name = VendorVName,
        IReadOnlyList<VendorBankAccount>? bankAccounts = null,
        Guid? commandId = null) =>
        new(commandId ?? Id(), vendorId ?? VendorV, name, postingGroup, paymentTermsDays, VendorVReg, VendorVVat, VendorVAddress, bankAccounts, VatTreatment: global::NewDay.Modules.Finance.PartyVatTreatment.Domestic);

    /// <summary>Vendor W: Cloudware Ltd, EU posting group, 30 days, no registration number.</summary>
    public static CreateVendor NewVendorW(Guid? commandId = null) =>
        new(commandId ?? Id(), VendorW, VendorWName, EstonianPostingGroups.EuropeanUnion, 30, null, "IE6388047V", "1 Dock Road, Dublin", VatTreatment: global::NewDay.Modules.Finance.PartyVatTreatment.Eu);

    /// <summary>A line of <paramref name="quantity"/> × <paramref name="unitPrice"/> to 4000 at STANDARD unless given.</summary>
    public static PurchaseLine Line(
        decimal quantity,
        decimal unitPrice,
        string description = "Paper",
        string account = EstonianAccounts.Purchases,
        string taxCategory = EstonianTaxCategories.Standard,
        IReadOnlyList<DimensionValueRef>? dimensions = null) =>
        new(description, quantity, unitPrice, account, taxCategory, dimensions);

    /// <summary>An invoice of vendor V (A-1001 dated 3 Nov 2026) posting on 5 Nov 2026 with these lines.</summary>
    public static PostPurchaseInvoice Invoice(params PurchaseLine[] lines) => new(Id(), VendorV, "A-1001", Nov3, Nov5, lines);

    /// <summary>Spec P21: vendor V's invoice A-1001 dated 3 Nov, posted 5 Nov: 2 × 150.00 to 4000 and 1 × 40.00 to 4100, both STANDARD.</summary>
    public static PostPurchaseInvoice P21Invoice(Guid? commandId = null, string vendorInvoiceNo = "A-1001") =>
        new(commandId ?? Id(), VendorV, vendorInvoiceNo, Nov3, Nov5, [Line(2m, 150.00m, "Paper"), Line(1m, 40.00m, "Courier", OtherExpenses)]);

    /// <summary>Spec P27: vendor W's invoice IE-77 dated 2 Nov, posted 5 Nov: 1 × 200.00 to 4100 at RC-PURCHASE.</summary>
    public static PostPurchaseInvoice P27Invoice(Guid? commandId = null) =>
        new(commandId ?? Id(), VendorW, "IE-77", new DateOnly(2026, 11, 2), Nov5, [Line(1m, 200.00m, "Hosting", OtherExpenses, EstonianTaxCategories.ReverseChargePurchase)]);

    public static PostPurchaseCreditMemo CreditMemo(string invoiceNo, DateOnly postingDate, string? vendorCreditMemoNo = null, Guid? commandId = null) =>
        new(commandId ?? Id(), invoiceNo, postingDate, VendorCreditMemoNo: vendorCreditMemoNo);

    public static CreateCurrency CreateUsd(Guid? commandId = null) => new(commandId ?? Id(), Usd, "US dollar", 2);

    public static SetExchangeRate UsdRate(DateOnly validFrom, decimal rate, Guid? commandId = null) => new(commandId ?? Id(), Usd, validFrom, rate);

    /// <summary>A scenario with the purchasing modules and company EE with the Estonian pack applied, but no vendor.</summary>
    public static Scenario WithPack() => Scenario.For(AllModules()).GivenExecuted(NewCompany(), ApplyPack());

    /// <summary>A scenario with the pack applied and vendor V (DOMESTIC, 14 days).</summary>
    public static Scenario WithVendor() => WithPack().GivenExecuted(NewVendor());

    /// <summary>A scenario with the pack applied and vendors V and W.</summary>
    public static Scenario WithVendors() => WithPack().GivenExecuted(NewVendor(), NewVendorW());

    /// <summary>A kernel with company EE and the pack applied, then <paramref name="more"/> executed each as its own plan by a person.</summary>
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

    /// <summary>A context of another kind of actor in the default tenant and company (an agent, a plugin, the system).</summary>
    public static CommandContext As(ActorKind kind) => TestContexts.Default with { Actor = new Actor("test-" + kind.ToString().ToLowerInvariant(), kind), OnBehalfOf = null };

    /// <summary>The one committed entry with this document number.</summary>
    public static PostedEntry Entry(InMemoryKernel kernel, string documentNo) =>
        Assert.Single(kernel.Journal, e => string.Equals(e.Entry.DocumentNo, documentNo, StringComparison.Ordinal));

    /// <summary>The one error of the plan with this code.</summary>
    public static TypedError Error(ScenarioResult result, string code) => Assert.Single(result.Executed.Errors, e => e.Code == code);

    /// <summary>The one posted invoice event of a plan.</summary>
    public static PurchaseInvoicePosted PostedInvoice(ScenarioResult result) =>
        Assert.Single(result.Executed.Events.Select(e => e.Event).OfType<PurchaseInvoicePosted>());

    /// <summary>The one posted credit memo event of a plan.</summary>
    public static PurchaseCreditMemoPosted PostedCreditMemo(ScenarioResult result) =>
        Assert.Single(result.Executed.Events.Select(e => e.Event).OfType<PurchaseCreditMemoPosted>());

    /// <summary>Canonical JSON, the comparison the scenario DSL uses (decimals normalized).</summary>
    public static string Json(object? value) => KernelJson.Canonical(value);

    /// <summary>Account and amount of every line of an entry, in order.</summary>
    public static (string Account, decimal Amount)[] AccountsAndAmounts(JournalEntry entry) =>
        [.. entry.Lines.Select(l => (l.Account, l.Amount.Amount))];

    /// <summary>A vendor's balance on an account over every committed entry (debit positive).</summary>
    public static decimal Balance(InMemoryKernel kernel, string account, Guid vendor) =>
        kernel.Journal.SelectMany(e => e.Entry.Lines).Where(l => l.Account == account && l.Party == PurchaseStreams.Party(vendor)).Sum(l => l.Amount.Amount);

    public static CancellationToken Ct => TestContext.Current.CancellationToken;
}

/// <summary>A clock the test moves by hand, for commit times in history and explain.</summary>
/// <param name="start">The first time.</param>
public sealed class TestClock(DateTimeOffset start) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = start;

    public override DateTimeOffset GetUtcNow() => Now;
}
