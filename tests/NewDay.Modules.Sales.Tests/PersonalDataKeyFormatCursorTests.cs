using NewDay.Kernel;
using NewDay.Kernel.Testing;

namespace NewDay.Modules.Sales.Tests;

/// <summary>
/// docs/specs/slice-4/personal-data.md "Added for #752", PD99 (decision 13, review m2): a scan cursor holds a sort key, so
/// one made before the key format changed would continue from a key the rebuilt index no longer holds. The scan cursor's
/// prefix moves from <c>s1.</c> to <c>s2.</c>, so such a cursor is refused as invalid paging (LU27) instead of paging from a
/// wrong position.
/// </summary>
public sealed class PersonalDataKeyFormatCursorTests
{
    [Fact]
    public async Task PD99_a_scan_cursor_of_the_old_key_format_is_refused()
    {
        // [SCENARIO] PD99 (review m2).
        var kernel = ListExamples.Kernel();
        var store = new CountingStateStore(kernel);
        var first = ListReads.Request(2, sort: "customerName");
        var page = await ListReads.PageAsync(kernel, store, SalesReadNames.InvoiceList, first);
        Assert.NotNull(page.Next);
        Assert.StartsWith("s2.", page.Next, StringComparison.Ordinal);

        var old = "s1." + page.Next["s2.".Length..];
        await Assert.ThrowsAsync<FormatException>(() => ListReads.PageAsync(kernel, store, SalesReadNames.InvoiceList, first with { After = old }));
    }
}
