using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EU;
using NewDay.Modules.Finance;

namespace NewDay.Localization.EE.Tests;

/// <summary>
/// docs/specs/list-usability-2.md section 7 (#327), LV96: the company's collation comes from the pack of its country
/// (slot <c>company.collation</c>), never from the core. One installation with the Estonian pack: the Estonian company's
/// chart sorts by name in the Estonian alphabet; a company of another country keeps today's order (upper-cased ordinal).
/// </summary>
public sealed class EstonianCollationListTests
{
    private static readonly CompanyId Estonian = TestContexts.Default.Company;

    private static readonly CompanyId Latvian = new(new Guid("00000000-0000-4000-8000-0000003270c2"));

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>The accounts of LV96, the same in both companies.</summary>
    private static Command[] Chart() =>
    [
        new CreateAccount(Guid.NewGuid(), "1000", "Arveldusarve", AccountCategory.Asset),
        new CreateAccount(Guid.NewGuid(), "3000", "Tulud", AccountCategory.Income),
        new CreateAccount(Guid.NewGuid(), "3100", "Šokolaadimüük", AccountCategory.Income),
        new CreateAccount(Guid.NewGuid(), "3200", "Žiroarved", AccountCategory.Income),
        new CreateAccount(Guid.NewGuid(), "6000", "Ümardused", AccountCategory.Expense),
        new CreateAccount(Guid.NewGuid(), "6100", "Õigusabi", AccountCategory.Expense),
        new CreateAccount(Guid.NewGuid(), "6200", "Ärikulud", AccountCategory.Expense),
        new CreateAccount(Guid.NewGuid(), "6300", "Ööpäevarahad", AccountCategory.Expense),
    ];

    private static InMemoryKernel Kernel()
    {
        var kernel = new InMemoryKernel(new FinanceModule(), new EuLocalizationModule(), new EstonianLocalizationModule());
        Given(kernel, Estonian, new CreateCompany(Guid.NewGuid(), Estonian.Value, "Demo OÜ", "12345678", "EUR", EstonianLocalizationModule.PackCode, new DateOnly(2026, 1, 1)));
        Given(kernel, Estonian, Chart());
        Given(kernel, Latvian, new CreateCompany(Guid.NewGuid(), Latvian.Value, "Demo SIA", "40000000000", "EUR", "LV", new DateOnly(2026, 1, 1)));
        Given(kernel, Latvian, Chart());
        return kernel;
    }

    private static void Given(InMemoryKernel kernel, CompanyId company, params Command[] commands)
    {
        foreach (var command in commands)
        {
            var result = kernel.Execute(TestContexts.Default with { Company = company }, CommandPlan.Of(command));
            Assert.True(result.Committed && result.Succeeded, $"Test setup: {ContractNameAttribute.Of(command.GetType())} must commit, but got {KernelJson.Canonical(result.Errors)}");
        }
    }

    private static string[] Numbers(InMemoryKernel kernel, CompanyId company, string sort, int limit)
    {
        var query = Assert.Single(kernel.Catalog.Queries, q => q.Name == FinanceReadNames.AccountList);
        var scope = new ReadScope(TestContexts.Default.Tenant, company, kernel, kernel, kernel.Explainer()) { Committed = kernel };
        var request = new QueryRequest(new Dictionary<string, string>(), null, limit) { Sort = new QuerySort(sort.TrimStart('-'), sort.StartsWith('-')) };
        var numbers = new List<string>();
        for (var guard = 0; guard < 100; guard++)
        {
            var page = query.Read(scope, request, Ct).GetAwaiter().GetResult();
            numbers.AddRange(page.Rows.Cast<AccountListRow>().Select(r => r.No));
            if (page.Next is null)
            {
                return [.. numbers];
            }

            request = request with { After = page.Next };
        }

        throw new InvalidOperationException("account.list did not end.");
    }

    [Fact]
    public void LV96_the_Estonian_company_sorts_account_names_in_the_Estonian_alphabet()
    {
        // [SCENARIO] LV96: Arveldusarve, Šokolaadimüük, Žiroarved, Tulud, Õigusabi, Ärikulud, Ööpäevarahad, Ümardused.
        var kernel = Kernel();
        string[] estonian = ["1000", "3100", "3200", "3000", "6100", "6200", "6300", "6000"];

        Assert.Equal(estonian, Numbers(kernel, Estonian, "name", 3));
        Assert.Equal(estonian, Numbers(kernel, Estonian, "name", 100));
        Assert.Equal(estonian.Reverse(), Numbers(kernel, Estonian, "-name", 3));
    }

    [Fact]
    public void LV96_a_company_of_another_country_in_the_same_installation_keeps_todays_order()
    {
        // [SCENARIO] LV96: the Estonian pack answers only for its country; the core's default is the invariant order
        // (Ä, Õ, Ö, Ü after T by code point, then Š, Ž).
        var kernel = Kernel();
        string[] invariant = ["1000", "3000", "6200", "6100", "6300", "6000", "3100", "3200"];

        Assert.Equal(invariant, Numbers(kernel, Latvian, "name", 3));
        Assert.Equal(invariant.Reverse(), Numbers(kernel, Latvian, "-name", 3));
    }

    [Fact]
    public void LV96_the_replayed_kernel_reads_the_same_orders()
    {
        // Replay = state: the keys are computed again from the committed states and give the same pages.
        var kernel = Kernel();
        var replay = kernel.Replay();

        Assert.Equal(Numbers(kernel, Estonian, "name", 2), Numbers(replay, Estonian, "name", 2));
        Assert.Equal(Numbers(kernel, Latvian, "name", 2), Numbers(replay, Latvian, "name", 2));
        Assert.Equal(["1000", "3100", "3200", "3000", "6100", "6200", "6300", "6000"], Numbers(replay, Estonian, "name", 2));
    }
}
