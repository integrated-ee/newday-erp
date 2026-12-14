using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.EInvoicing.Tests.EInvoicingTestData;

namespace NewDay.Modules.EInvoicing.Tests;

/// <summary>
/// docs/specs/slice-4/personal-data.md "Added for #752", PD100 (decision 13, implementation review M1): the key helpers are
/// for list index keys only, which the key format version rebuilds. A read model's rows are rebuilt only when its own
/// model version rises, so the inbound e-invoice order model keys its rows with plain digits (<c>UtcTicks</c> as
/// <c>D19</c>), never with <c>ListKeys.Moment</c>: no key of it holds the mark or any C0 character but the separator.
/// </summary>
public sealed class PersonalDataReadModelKeyTests
{
    [Fact]
    public async Task PD100_the_inbound_order_models_keys_hold_no_mark()
    {
        // [SCENARIO] PD100 (implementation review M1).
        var clock = new TestClock(new DateTimeOffset(2026, 11, 5, 10, 0, 0, TimeSpan.Zero));
        var kernel = NewKernel(clock, SetUp());
        RunOk(kernel, Receive(D1(), new Guid("00000000-0000-4000-8000-000000752e01"), VendorV, messageId: "m-1"));

        var rows = await kernel.ListAsync<InboundOrderRow>(EInvoicingReadNames.InboundOrderModel, null, 100, Ct);

        Assert.True(rows.Count >= 3, $"expected the id row and the order rows, got {rows.Count}");
        Assert.DoesNotContain(rows, r => r.Key.Any(c => c < ' ' && c != ListKeys.Separator));
        var moment = new DateTimeOffset(2026, 11, 5, 10, 0, 0, TimeSpan.Zero).UtcTicks.ToString("D19", System.Globalization.CultureInfo.InvariantCulture);
        Assert.Contains(rows, r => r.Key.Contains("a|" + moment + ListKeys.Separator, StringComparison.Ordinal));
    }
}
