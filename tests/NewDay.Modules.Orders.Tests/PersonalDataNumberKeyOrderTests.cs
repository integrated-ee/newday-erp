using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Purchasing;
using static NewDay.Modules.Orders.Tests.OrdersTestData;

namespace NewDay.Modules.Orders.Tests;

/// <summary>
/// Spec docs/specs/slice-4/personal-data.md "Added for #752", PD91: a vendor with postal code 0150 gets purchase order
/// PO-150 (order states hold no sealed text, so the list index check does not run on them: a guard) and purchase invoice
/// PI-150 (the invoice holds the vendor's snapshot, so its zero-padded number key <c>PI-␁0000000000000000150</c> is checked),
/// on both kernels.
/// </summary>
public sealed class PersonalDataNumberKeyOrderTests(OrdersPostgres postgres) : IClassFixture<OrdersPostgres>
{
    private static readonly Guid Kask = new("00000000-0000-4000-8000-000000000752");

    private static Command[] Givens() =>
    [
        NewCompany(),
        new DefineNumberSeries(Id(), OrderNumberSeries.PurchaseOrder, "PO-", 0, 149),
        new DefineNumberSeries(Id(), PurchaseNumberSeries.Invoice, "PI-", 0, 149),
        .. OrdersTestData.Givens().Skip(1),
        new CreateVendor(Id(), Kask, "Kask Tarne OÜ", EstonianPostingGroups.Domestic, 14, VatTreatment: PartyVatTreatment.Domestic, PostalCode: "0150"),
    ];

    private async Task<(Func<Command, Task<ExecutionResult>> Execute, IAsyncDisposable? Owner)> StartAsync(string kernel)
    {
        if (kernel == "memory")
        {
            var memory = EmptyKernel();
            foreach (var command in Givens())
            {
                Run(memory, command);
            }

            return (c => Task.FromResult(memory.Execute(TestContexts.Default, CommandPlan.Of(c))), null);
        }

        var pg = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), TestModules(), new PostgresKernelOptions(), Ct);
        foreach (var command in Givens())
        {
            var result = await pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(command), Ct);
            Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())} must commit, but got {Json(result.Errors)}");
        }

        return (c => pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(c), Ct), pg);
    }

    [Theory]
    [InlineData("memory")]
    [InlineData("postgres")]
    public async Task PD91_a_purchase_order_and_a_purchase_invoice_post_when_their_numbers_hold_the_vendors_postal_code(string kernel)
    {
        // [SCENARIO] PD91.
        var (execute, owner) = await StartAsync(kernel);
        await using var _ = owner;

        var order = await execute(CreatePo(Kask, Nov(1), Shop, PoLine(W, 1m, 10.00m)));
        Assert.True(order.Committed && order.Succeeded, $"PO-150 must commit, but got {Json(order.Errors)}");
        Assert.Equal("PO-150", No(order));

        var invoice = await execute(Invoice(Kask, "K-1", Nov(5), Unmatched("Services", 1m, 10.00m, OtherExpense)));
        Assert.True(invoice.Committed && invoice.Succeeded, $"PI-150 must post, but got {Json(invoice.Errors)}");
        Assert.Contains("PI-150", Json(invoice.Events));
    }
}
