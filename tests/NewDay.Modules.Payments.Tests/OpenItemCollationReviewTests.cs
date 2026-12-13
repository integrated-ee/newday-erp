using NewDay.Kernel.Testing;
using NewDay.Modules.Sales;
using static NewDay.Modules.Payments.Tests.PaymentsTestData;

namespace NewDay.Modules.Payments.Tests;

/// <summary>
/// Review finding M2 on PR #736 (docs/specs/list-usability-2.md section 7, #327): open items sorted by party name follow
/// the company's collation. The test company is Estonian: Šokolaad, then Tamm, then Õun (today's ordinal order of the
/// prefixes put TAM before ÕUN before ŠOK).
/// </summary>
public sealed class OpenItemCollationReviewTests
{
    [Fact]
    public void M2_open_items_sort_by_party_name_in_the_Estonian_alphabet()
    {
        var oun = Guid.NewGuid();
        var sokolaad = Guid.NewGuid();
        var tamm = Guid.NewGuid();
        var kernel = NewKernel(
            NewCustomer(oun, "Õun OÜ"),
            NewCustomer(sokolaad, "Šokolaad OÜ"),
            NewCustomer(tamm, "Tamm AS"),
            new PostSalesInvoice(Id(), oun, Nov5, [Line(1m, 100.00m)]),
            new PostSalesInvoice(Id(), sokolaad, Nov5, [Line(1m, 100.00m)]),
            new PostSalesInvoice(Id(), tamm, Nov5, [Line(1m, 100.00m)]));

        var byParty = OpenItemListReads.All(kernel, OpenItemListReads.Request(1, null, "partyName", OpenItemListReads.Filters([]), null, null));

        Assert.Equal(["Šokolaad OÜ", "Tamm AS", "Õun OÜ"], byParty.Select(r => r.PartyName));
    }
}
