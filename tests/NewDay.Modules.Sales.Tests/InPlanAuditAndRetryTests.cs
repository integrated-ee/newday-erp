using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using static NewDay.Modules.Sales.Tests.SalesTestData;

namespace NewDay.Modules.Sales.Tests;

/// <summary>
/// Spec docs/specs/kernel-ids-audit.md K13 (#252) and K23 (#259) with the real modules, on the in-memory kernel and on
/// PostgreSQL (Testcontainers, needs Docker): an invoice posted after a customer change in the same plan is audited at
/// the customer version its snapshot came from; a retried posting returns the account names of its first execution.
/// </summary>
public sealed class InPlanAuditAndRetryTests(SalesPostgres postgres) : IClassFixture<SalesPostgres>
{
    private static readonly StreamId CustomerStream = SalesStreams.Customer(Company, CustomerC);

    private async Task<IKernel[]> KernelsAsync() =>
    [
        new InMemoryKernel(ModuleCatalog.Build(AllModules())),
        await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), AllModules(), new PostgresKernelOptions(), Ct),
    ];

    private static async Task<ExecutionResult> CommitAsync(IKernel kernel, CommandPlan plan)
    {
        var result = await kernel.ExecuteAsync(TestContexts.Default, plan, Ct);
        Assert.True(result.Committed && result.Succeeded, Json(result.Errors));
        return result;
    }

    private static async Task GivenAsync(IKernel kernel, params Command[] commands)
    {
        foreach (var command in commands)
        {
            await CommitAsync(kernel, CommandPlan.Of(command));
        }
    }

    private static async ValueTask DisposeAllAsync(IKernel[] kernels)
    {
        foreach (var kernel in kernels.OfType<IAsyncDisposable>())
        {
            await kernel.DisposeAsync();
        }
    }

    [Fact]
    public async Task K13_an_invoice_after_a_customer_change_in_the_same_plan_is_audited_at_the_new_version_from_step_0()
    {
        // [SCENARIO] K13 / #252: customer C at version 1. Plan [customer.update C (v2), sales.post-invoice to C]. The
        // invoice's snapshot is v2; the audit used to say v1. Now it says v2, from step 0 of this plan, and the read set
        // still holds the committed v1 so a concurrent change to C is still detected.
        var kernels = await KernelsAsync();
        try
        {
            var outcomes = new List<string>();
            foreach (var kernel in kernels)
            {
                await GivenAsync(kernel, NewCompany(), ApplyPack(), NewCustomer());
                var invoice = V1Invoice();
                var result = await CommitAsync(kernel, CommandPlan.Of(new UpdateCustomer(Id(), CustomerC, Name: "Acme Group OÜ"), invoice));

                var posted = Assert.Single(result.Steps[1].Events.Select(e => e.Event).OfType<SalesInvoicePosted>());
                Assert.Equal(2, posted.Customer!.Version);
                var readSet = Assert.Single(result.Steps[1].Reads.OfType<VersionRead>(), r => r.Stream == CustomerStream);
                Assert.Equal((1L, 2L, (int?)0), (readSet.Version, readSet.ObservedVersion, readSet.PlanStep));

                var history = Assert.IsAssignableFrom<IKernelHistory>(kernel);
                var audit = Assert.Single(await history.FindAuditAsync(TestContexts.Default.Tenant, [invoice.CommandId], Ct));
                var read = Assert.Single(audit.Reads, r => r.Kind == AuditReadKind.Version && r.Stream == CustomerStream);
                Assert.Equal((2L, 0), (read.Version, read.PlanStep));
                outcomes.Add(Json(audit.Reads));
            }

            Assert.Equal(outcomes[0], outcomes[1]);
        }
        finally
        {
            await DisposeAllAsync(kernels);
        }
    }

    [Fact]
    public async Task K23_a_retried_invoice_posting_returns_the_estonian_account_names_of_its_first_execution()
    {
        // [SCENARIO] K23 / #259: SI-1 posts to 1200, 3000 and 2410; then 1200 is renamed; the posting is retried. The
        // retry (on PostgreSQL rebuilt from the logs) names the accounts as the first execution did, never today's name.
        var kernels = await KernelsAsync();
        try
        {
            var outcomes = new List<string>();
            foreach (var kernel in kernels)
            {
                await GivenAsync(kernel, NewCompany(), ApplyPack(), NewCustomer());
                var invoice = V1Invoice();
                var first = await CommitAsync(kernel, CommandPlan.Of(invoice));
                await GivenAsync(kernel, new UpdateAccount(Id(), EstonianAccounts.Receivables, Name: "Renamed after posting"));

                var retry = await kernel.ExecuteAsync(TestContexts.Default, CommandPlan.Of(invoice), Ct);

                Assert.True(retry.Duplicate);
                var names = first.Steps[0].AccountNames;
                Assert.Equal(
                    [EstonianAccounts.Receivables, EstonianAccounts.VatPayable, EstonianAccounts.Revenue],
                    names.Keys.Order(StringComparer.Ordinal).ToArray());
                Assert.DoesNotContain("Renamed after posting", names.Values);
                Assert.Equal(Json(names.OrderBy(n => n.Key, StringComparer.Ordinal)), Json(retry.Steps[0].AccountNames.OrderBy(n => n.Key, StringComparer.Ordinal)));
                outcomes.Add(Json(retry.Steps[0].AccountNames.OrderBy(n => n.Key, StringComparer.Ordinal)));
            }

            Assert.Equal(outcomes[0], outcomes[1]);
        }
        finally
        {
            await DisposeAllAsync(kernels);
        }
    }
}
