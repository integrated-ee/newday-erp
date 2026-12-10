using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;
using static NewDay.Modules.Payments.Tests.PaymentsTestData;

namespace NewDay.Modules.Payments.Tests;

/// <summary>
/// Review m5 of #364: the kernel's personal-data check of list index partitions (spec personal-data decision 3) compares a
/// person's texts with the partitions with their fixed labels (<c>|kind:</c>, <c>|status:</c>, <c>|sort:partyName</c>,
/// <c>|sort:postingDate</c>) and declared option values (<c>open</c>, <c>sales-invoice</c>, <c>payment</c>) masked, so a
/// private customer whose name or address is one of those words is invoiced, pays and is listed like anyone else.
/// </summary>
public sealed class PersonalDataPartitionLabelTests
{
    [Theory]
    [InlineData("Payment")]
    [InlineData("Open")]
    [InlineData("Sales")]
    [InlineData("Party")]
    [InlineData("Posting")]
    [InlineData("Status")]
    [InlineData("Number")]
    public void A_private_customer_named_like_a_partition_label_is_invoiced_and_listed(string name)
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
            Receive(50.00m, customerId: customer));

        var rows = OpenItemReads.All(kernel, OpenItemReads.Filters(customer));
        Assert.Equal(2, rows.Count);
        Assert.All(rows, r => Assert.Equal(name, r.PartyName));
    }
}
