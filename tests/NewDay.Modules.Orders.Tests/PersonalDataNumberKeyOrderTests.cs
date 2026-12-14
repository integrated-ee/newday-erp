using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Purchasing;
using static NewDay.Modules.Orders.Tests.OrdersTestData;

namespace NewDay.Modules.Orders.Tests;

/// <summary>
/// Spec docs/specs/slice-4/personal-data.md "Added for #752", PD91 and PD98: a vendor with postal code 0150 gets purchase order
/// PO-150 (order states hold no sealed text, so the list index check does not run on them: a guard) and purchase invoice
/// PI-150 (the invoice holds the vendor's snapshot, so its zero-padded number key <c>PI-␁0000000000000000150</c> is checked),
/// on both kernels. PD98: purchase invoice PI-10115 of a vendor with postal code 10115 posts and the purchase invoice
/// lookup, whose id key keeps the number whole, finds it by its first digits and whole.
/// </summary>
public sealed class PersonalDataNumberKeyOrderTests(OrdersPostgres postgres) : IClassFixture<OrdersPostgres>
{
    private static readonly Guid Kask = new("00000000-0000-4000-8000-000000000752");

    private static Command[] Givens(string postalCode, long last) =>
    [
        NewCompany(),
        new DefineNumberSeries(Id(), OrderNumberSeries.PurchaseOrder, "PO-", 0, last),
        new DefineNumberSeries(Id(), PurchaseNumberSeries.Invoice, "PI-", 0, last),
        .. OrdersTestData.Givens().Skip(1),
        new CreateVendor(Id(), Kask, "Kask Tarne OÜ", EstonianPostingGroups.Domestic, 14, VatTreatment: PartyVatTreatment.Domestic, PostalCode: postalCode),
    ];

    private sealed record Books(Func<Command, Task<ExecutionResult>> Execute, ReadScope Scope, ModuleCatalog Catalog, IAsyncDisposable? Owner);

    private async Task<Books> StartAsync(string kernel, string postalCode = "0150", long last = 149)
    {
        if (kernel == "memory")
        {
            var memory = EmptyKernel();
            foreach (var command in Givens(postalCode, last))
            {
                Run(memory, command);
            }

            return new Books(
                c => Task.FromResult(memory.Execute(TestContexts.Default, CommandPlan.Of(c))),
                new ReadScope(TestContexts.Default.Tenant, Company, memory, memory, memory.Explainer()),
                memory.Catalog,
                null);
        }

        var pg = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), TestModules(), new PostgresKernelOptions(), Ct);
        foreach (var command in Givens(postalCode, last))
        {
            var result = await pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(command), Ct);
            Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())} must commit, but got {Json(result.Errors)}");
        }

        return new Books(
            c => pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(c), Ct),
            new ReadScope(TestContexts.Default.Tenant, Company, pg, pg.ReadModels, new ExplainService(pg.Catalog, pg)),
            pg.Catalog,
            pg);
    }

    [Theory]
    [InlineData("memory")]
    [InlineData("postgres")]
    public async Task PD91_a_purchase_order_and_a_purchase_invoice_post_when_their_numbers_hold_the_vendors_postal_code(string kernel)
    {
        // [SCENARIO] PD91; PD100 and PD98 for the purchase order lookup.
        var books = await StartAsync(kernel);
        await using var _ = books.Owner;

        var order = await books.Execute(CreatePo(Kask, Nov(1), Shop, PoLine(W, 1m, 10.00m)));
        Assert.True(order.Committed && order.Succeeded, $"PO-150 must commit, but got {Json(order.Errors)}");
        Assert.Equal("PO-150", No(order));

        // PD100 (review M1): the purchase order lookup's option shows the order date in plain ISO, not as a key.
        var options = await books.Catalog.Lookups.Single(l => l.Entity == OrderReadNames.PurchaseOrder)
            .SearchAsync(books.Scope, new LookupRequest("PO-150", 20, new Dictionary<string, string>()), Ct);
        var option = Assert.Single(options, o => o.Id == "PO-150");
        Assert.DoesNotContain(new[] { option.Id, option.Label, option.Detail ?? "" }, t => t.Any(c => c < '\u0020'));
        Assert.Contains("2026-11-01", option.Detail ?? "", StringComparison.Ordinal);

        // PD98 (round 2 minor 4): a lookup over no personal data finds PO-150 by the prefix PO-1 (SearchKeys PO-␃150␃,
        // LookupPrefix PO-␃1).
        Assert.Contains("PO-150", (await books.Catalog.Lookups.Single(l => l.Entity == OrderReadNames.PurchaseOrder)
            .SearchAsync(books.Scope, new LookupRequest("PO-1", 20, new Dictionary<string, string>()), Ct)).Select(o => o.Id));

        var invoice = await books.Execute(Invoice(Kask, "K-1", Nov(5), Unmatched("Services", 1m, 10.00m, OtherExpense)));
        Assert.True(invoice.Committed && invoice.Succeeded, $"PI-150 must post, but got {Json(invoice.Errors)}");
        Assert.Contains("PI-150", Json(invoice.Events));
    }

    [Theory]
    [InlineData("memory")]
    [InlineData("postgres")]
    public async Task PD98_the_purchase_invoice_lookup_finds_PI_10115_by_its_first_digits_and_whole(string kernel)
    {
        // [SCENARIO] PD98 (review B1).
        var books = await StartAsync(kernel, postalCode: "10115", last: 10114);
        await using var _ = books.Owner;

        var invoice = await books.Execute(Invoice(Kask, "K-1", Nov(5), Unmatched("Services", 1m, 10.00m, OtherExpense)));
        Assert.True(invoice.Committed && invoice.Succeeded, $"PI-10115 must post, but got {Json(invoice.Errors)}");

        var lookup = books.Catalog.Lookups.Single(l => l.Entity == PurchaseReadNames.Invoice);
        foreach (var text in new[] { "PI-101", "pi-10115", "PI-10115" })
        {
            var found = await lookup.SearchAsync(books.Scope, new LookupRequest(text, 20, new Dictionary<string, string>()), Ct);
            Assert.Contains("PI-10115", found.Select(o => o.Label));
        }
    }
}
