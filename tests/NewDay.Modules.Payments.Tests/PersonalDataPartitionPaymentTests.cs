using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;
using static NewDay.Modules.Payments.Tests.PaymentsTestData;

namespace NewDay.Modules.Payments.Tests;

/// <summary>
/// docs/specs/list-usability-2.md LV73 on the open items (re-review M1 of #364): a private customer whose name is one of
/// the words of the open item partitions (<c>|status:open</c>, <c>|kind:sales-invoice</c>, <c>|kind:payment</c>,
/// <c>|sort:partyName</c>, <c>|sort:postingDate</c>, <c>|sort:number</c>) is invoiced, pays and is listed; the kernel's
/// personal-data check masks only the fixed labels and GUIDs, and the name is never the partition's text.
/// </summary>
public sealed class PersonalDataPartitionPaymentTests
{
    [Theory]
    [InlineData("Status")]
    [InlineData("Number")]
    [InlineData("Posting")]
    [InlineData("Party")]
    [InlineData("Payment")]
    [InlineData("Open")]
    [InlineData("Sales invoiced")]
    public void LV73_a_private_customer_named_like_a_partition_word_is_invoiced_pays_and_is_listed(string name)
    {
        var customer = Guid.NewGuid();
        var kernel = new InMemoryKernel(ModuleCatalog.Build(AllModules()));
        Given(
            kernel,
            TestContexts.Default,
            NewCompany(),
            ApplyPack(),
            new CreateCustomer(Id(), customer, name, EstonianPostingGroups.Domestic, 14, null, null, name + " 1, Tartu", PartyVatTreatment.Domestic),
            new PostSalesInvoice(Id(), customer, Nov5, [Line(1m, 100.00m)]),
            Receive(30.00m, customerId: customer),
            Receive(124.00m, postingDate: Nov12, customerId: customer, applications: [Apply("SI-1")]));

        var open = OpenItemReads.All(kernel, OpenItemReads.Filters(customer));
        var closed = OpenItemReads.All(kernel, OpenItemReads.Filters(customer, OpenItemStatus.Closed));

        Assert.Equal(["PR-1"], open.Select(r => r.Number));
        Assert.Equal(["PR-2", "SI-1"], closed.Select(r => r.Number).Order(StringComparer.Ordinal));
        Assert.All(open.Concat(closed), r => Assert.Equal(name, r.PartyName));
    }
}
