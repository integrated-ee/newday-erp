using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Sales;
using static NewDay.Modules.Payments.Tests.PaymentsTestData;

namespace NewDay.Modules.Payments.Tests;

/// <summary>
/// docs/specs/slice-4/personal-data.md "Added for #752", PD98 (decision 13, review B1), on both kernels: the open item of
/// invoice SI-10115 of a customer whose postal code is 10115 is indexed in the open item lookups, whose id key keeps the
/// number whole (<c>ListKeys.PersonalLookup</c>); marked, the key is not personal data, so the invoice posts, and the open
/// item lookup finds the item by its first digits and whole.
/// </summary>
public sealed class PersonalDataNumberKeyPaymentTests(PaymentsPostgres postgres) : IClassFixture<PaymentsPostgres>
{
    private static Command[] Givens() =>
    [
        NewCompany(),
        new DefineNumberSeries(Id(), SalesNumberSeries.Invoice, "SI-", 0, 10114),
        ApplyPack(),
        new CreateCustomer(Id(), CustomerC, CustomerName, EstonianPostingGroups.Domestic, 14, "10000001", "EE100000001", "Tartu mnt 1", PostalCode: "10115", City: "Tallinn", CountryCode: "EE", VatTreatment: global::NewDay.Modules.Finance.PartyVatTreatment.Domestic),
    ];

    [Theory]
    [InlineData("memory")]
    [InlineData("postgres")]
    public async Task PD98_the_open_item_lookup_finds_SI_10115_by_its_first_digits_and_whole(string kernel)
    {
        // [SCENARIO] PD98 (review B1).
        Func<Command, Task<ExecutionResult>> execute;
        ReadScope scope;
        ModuleCatalog catalog;
        PostgresKernel? pg = null;
        if (kernel == "memory")
        {
            var memory = new InMemoryKernel(ModuleCatalog.Build(AllModules()));
            execute = c => Task.FromResult(memory.Execute(TestContexts.Default, CommandPlan.Of(c)));
            scope = new ReadScope(TestContexts.Default.Tenant, Company, memory, memory, memory.Explainer());
            catalog = memory.Catalog;
        }
        else
        {
            pg = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), AllModules(), new PostgresKernelOptions(), Ct);
            var started = pg;
            execute = c => started.ExecuteAsync(TestContexts.Default, CommandPlan.Of(c), Ct);
            scope = new ReadScope(TestContexts.Default.Tenant, Company, pg, pg.ReadModels, new ExplainService(pg.Catalog, pg));
            catalog = pg.Catalog;
        }

        await using var _ = pg;
        foreach (var command in Givens().Append(V1Invoice()))
        {
            var result = await execute(command);
            Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())} must commit, but got {KernelJson.Canonical(result.Errors)}");
        }

        var lookup = catalog.Lookups.Single(l => l.Entity == PaymentReadNames.OpenItem);
        foreach (var text in new[] { "SI-101", "si-10115", "SI-10115" })
        {
            var found = await lookup.SearchAsync(scope, new LookupRequest(text, 20, new Dictionary<string, string>()), Ct);
            Assert.Contains("SI-10115", found.Select(o => o.Label));
        }
    }
}
