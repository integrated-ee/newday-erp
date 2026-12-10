using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.EInvoicing.Tests.EInvoicingTestData;

namespace NewDay.Modules.EInvoicing.Tests;

/// <summary>
/// docs/specs/agent-redaction.md (#576) AR8 for <c>e-invoice.inbound-list</c>: a redacted reader's <c>q</c> skips the seller
/// as the document names it and still matches the invoice number (decision 7).
/// </summary>
public sealed class InboundRedactedSearchTests
{
    private static readonly Guid A1001 = new("00000000-0000-4000-8000-000000576e01");

    private static InMemoryKernel World()
    {
        var kernel = NewKernel(new TestClock(new DateTimeOffset(2026, 11, 5, 10, 0, 0, TimeSpan.Zero)), SetUp());
        Given(kernel, Person, Receive(D1("A-1001"), A1001, VendorV, messageId: "m-1"));
        return kernel;
    }

    [Fact]
    public void AR8_the_seller_is_not_searched_for_a_redacted_reader_and_the_number_is()
    {
        // [SCENARIO] AR8 / AR102: "kontori" matches only the seller (Kontoritarbed OÜ); "a-1001" the number.
        var kernel = World();

        Assert.Equal([A1001], InboundListReads.All(kernel, InboundListReads.Request(1, q: "kontori")));
        Assert.Empty(InboundListReads.All(kernel, InboundListReads.Request(1, q: "kontori", person: false)));
        Assert.Equal([A1001], InboundListReads.All(kernel, InboundListReads.Request(1, q: "a-1001", person: false)));
    }
}
