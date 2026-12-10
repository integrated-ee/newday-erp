using System.Collections.Concurrent;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Modules.Sales;
using static NewDay.Modules.TaxReturns.Tests.Settlement.SettlementTestData;
using static NewDay.Modules.TaxReturns.Tests.TaxReturnTestData;

namespace NewDay.Modules.TaxReturns.Tests.Settlement;

/// <summary>
/// Spec slice-4/vat-settlement V42 on the PostgreSQL kernel (needs Docker): two people file KMD November at the same
/// time while six writers post November documents. One filing and one settlement entry win; the tax accounts keep
/// exactly the tax of the documents that came late.
/// </summary>
public sealed class SettlementPostgresTests(TaxReturnsPostgres postgres) : IClassFixture<TaxReturnsPostgres>
{
    private static readonly TenantId Tenant = TestContexts.Default.Tenant;

    private static async Task<ExecutionResult> ExecAsync(PostgresKernel kernel, Command command)
    {
        var result = await kernel.ExecuteAsync(TestContexts.Default, CommandPlan.Of(command), Ct);
        Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())} must commit, but got {Json(result.Errors)}");
        return result;
    }

    [Fact]
    public async Task V42_two_people_filing_at_once_while_documents_post_give_one_filing_and_one_settlement()
    {
        await using var pg = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), EstonianModules(), new PostgresKernelOptions(), Ct);
        foreach (var command in new Command[] { NewCompany(), ApplyPack() }.Concat(Parties()))
        {
            await ExecAsync(pg, command);
        }

        var postings = new ConcurrentBag<ExecutionResult>();
        var started = new TaskCompletionSource();
        var writers = Enumerable.Range(0, 6).Select(w => Task.Run(async () =>
        {
            for (var k = 0; k < 4; k++)
            {
                Command command = k % 2 == 0
                    ? SaleDated(CustomerC, Nov(25), Nov(1 + w + k), Services(1m, 100.00m + w + k))
                    : Purchase(VendorV, FormattableString.Invariant($"W{w}-{k}"), Nov(1 + w + k), Nov(25), Bought(1m, 50.15m + w + k));
                postings.Add(await ExecAsync(pg, command));
                if (postings.Count >= 6)
                {
                    started.TrySetResult();
                }
            }
        }, Ct)).ToArray();
        await started.Task.WaitAsync(TimeSpan.FromMinutes(2), Ct);
        var filings = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => Task.Run(() => pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(File(Kmd, November)), Ct), Ct)));
        await Task.WhenAll(writers);

        var won = Assert.Single(filings, f => f.Committed && f.Succeeded);
        var lost = Assert.Single(filings, f => !f.Succeeded);
        Assert.Contains(lost.Errors, e => e.Code == TaxReturnErrors.AlreadyFiled);
        var filed = Filed(won);
        var settled = Settled(won);
        Assert.Equal((1, "KMD-2026-11-1"), (settled.FilingNo, settled.DocumentNo));
        Assert.Equal(Box(filed.Return, "12") - Box(filed.Return, "13"), settled.Payable);

        Assert.Single(await pg.FindEntriesAsync(Tenant, Company, new EntryQuery(DocumentNo: "KMD-2026-11-1"), 100, null, Ct));

        // The documents the filing did not cover came late (each raised vat.amendment-due); only their tax stays booked.
        var late = postings.Where(p => p.Events.Any(e => e.Event is TaxReturnAmendmentDue)).ToArray();
        var lateOutput = late.SelectMany(p => p.Events.Select(e => e.Event).OfType<SalesInvoicePosted>()).SelectMany(i => i.TaxLines).Sum(t => t.AmountAccounting);
        var lateInput = late.SelectMany(p => p.Events.Select(e => e.Event).OfType<Purchasing.PurchaseInvoicePosted>()).SelectMany(i => i.TaxLines).Sum(t => t.AmountAccounting);
        var balances = await pg.SummarizeAccountBalancesAsync(Tenant, Company, [Input, Output, Authority], null, Ct);
        Assert.Equal(
            (lateInput, -lateOutput, -settled.Payable),
            (balances.GetValueOrDefault(Input), balances.GetValueOrDefault(Output), balances.GetValueOrDefault(Authority)));
    }
}
