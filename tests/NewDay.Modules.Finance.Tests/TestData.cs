using System.Globalization;
using NewDay.Kernel;
using NewDay.Kernel.Testing;

namespace NewDay.Modules.Finance.Tests;

/// <summary>
/// Shared givens for finance scenarios. Every command runs in <see cref="TestContexts.Default"/>,
/// so the company is that context's company; commands never carry a company id.
/// </summary>
public static class TestData
{
    /// <summary>The company of the default test context (…c1).</summary>
    public static readonly CompanyId Company = TestContexts.Default.Company;

    /// <summary>A fictional country: the finance core must work for any country, so its tests name none (<see cref="MadeUpCountries"/>).</summary>
    public const string Country = "XX";

    /// <summary>The currency every finance scenario books in.</summary>
    public static readonly Currency Eur = new("EUR", 2);

    /// <summary>A fresh command id.</summary>
    public static Guid Id() => Guid.NewGuid();

    /// <summary>A date from its ISO form, for theory data.</summary>
    /// <param name="iso">yyyy-MM-dd.</param>
    public static DateOnly Day(string iso) => DateOnly.ParseExact(iso, "yyyy-MM-dd", CultureInfo.InvariantCulture);

    /// <summary>A decimal from its invariant text form, for theory data.</summary>
    /// <param name="text">The number.</param>
    public static decimal Dec(string text) => decimal.Parse(text, NumberStyles.Number, CultureInfo.InvariantCulture);

    /// <summary>The tenant-level context identity uses for company.create: no company yet.</summary>
    public static readonly CommandContext TenantLevel = TestContexts.Default with { Company = new CompanyId(Guid.Empty) };

    /// <summary>
    /// The standard company <see cref="Company"/>: "Demo Ltd", EUR with 2 decimals, fiscal year from
    /// 1 Jan 2026. Run in the company's own context it also opens the 2026 periods.
    /// </summary>
    /// <param name="country">The company's country.</param>
    public static CreateCompany NewCompany(string country = Country) =>
        new(Id(), Company.Value, "Demo Ltd", "12345678", "EUR", country, new DateOnly(2026, 1, 1));

    /// <summary>An account with a generated name.</summary>
    /// <param name="no">The number.</param>
    /// <param name="category">The category.</param>
    public static CreateAccount NewAccount(string no, AccountCategory category = AccountCategory.Asset) =>
        new(Id(), no, "Account " + no, category);

    /// <summary>A scenario with the finance module, the made-up countries and any extra modules installed.</summary>
    /// <param name="more">Further modules, after finance.</param>
    public static Scenario FinanceScenario(params IModule[] more) => Scenario.For([new FinanceModule(), new MadeUpCountries(), .. more]);

    /// <summary>A scenario whose context company already exists.</summary>
    /// <param name="more">Further modules, after finance.</param>
    public static Scenario WithCompany(params IModule[] more) => FinanceScenario(more).GivenExecuted(NewCompany());

    /// <summary>The one error of the plan with this code.</summary>
    /// <param name="result">The scenario result.</param>
    /// <param name="code">The error code.</param>
    public static TypedError Error(ScenarioResult result, string code) => Assert.Single(result.Executed.Errors, e => e.Code == code);

    /// <summary>Canonical JSON, the same comparison the scenario DSL uses (decimals normalized, lists in order).</summary>
    /// <param name="value">The value.</param>
    public static string Json(object? value) => KernelJson.Canonical(value);
}
