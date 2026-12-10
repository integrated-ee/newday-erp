using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Sales.Tests.SalesTestData;

namespace NewDay.Modules.Sales.Tests;

/// <summary>
/// Review m7 on PR #271 (docs/specs/paged-read-models.md L22; ADR 0015 item 7): an id filter is a partition, and the
/// partition held the id lower-cased as text, so <c>?customerId={…}</c> or the hyphen-less form of the same GUID
/// listed nothing. Any GUID notation of the customer finds its rows, on the partition and on the second filter a list
/// checks row by row.
/// </summary>
public sealed class PagedListIdFilterReviewTests
{
    [Theory]
    [InlineData("D")]
    [InlineData("N")]
    [InlineData("B")]
    [InlineData("P")]
    public async Task m7_a_customer_filter_in_any_GUID_notation_lists_that_customers_documents(string format)
    {
        var kernel = NewKernel(null, NewCustomer(), NewCustomer(CustomerD, name: "Delta AS"), V1Invoice(), new PostSalesInvoice(Guid.NewGuid(), CustomerD, Nov5, [Line(1m, 10m)]));
        Run(kernel, TestContexts.Default, CreditMemo("SI-1", Nov5.AddDays(2)));
        var customer = CustomerC.ToString(format).ToUpperInvariant();

        var invoices = await PagedReads.AllAsync<SalesInvoiceListRow>(kernel, SalesReadNames.InvoiceList, new Dictionary<string, string> { ["customerId"] = customer }, 10);
        var memos = await PagedReads.AllAsync<SalesCreditMemoListRow>(kernel, SalesReadNames.CreditMemoList, new Dictionary<string, string> { ["customerId"] = customer }, 10);
        var memosOfInvoice = await PagedReads.AllAsync<SalesCreditMemoListRow>(
            kernel, SalesReadNames.CreditMemoList, new Dictionary<string, string> { ["invoiceNo"] = "SI-1", ["customerId"] = customer }, 10);

        Assert.Equal(["SI-1"], invoices.Select(r => r.Number));
        Assert.Equal(["SC-1"], memos.Select(r => r.Number));
        Assert.Equal(["SC-1"], memosOfInvoice.Select(r => r.Number));
    }
}
