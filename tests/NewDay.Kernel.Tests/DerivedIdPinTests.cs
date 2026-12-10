namespace NewDay.Kernel.Tests;

/// <summary>
/// #254 review m1 and m5: derived ids are idempotency keys already stored (schedule occurrences), so the encoding is
/// pinned to values computed with the schedule derivation on <c>main</c> before the shared helper existed; and text
/// that UTF-8 cannot encode faithfully (an unpaired surrogate) is refused rather than replaced.
/// </summary>
public sealed class DerivedIdPinTests
{
    private static readonly TenantId T1 = new(new Guid("00000000-0000-0000-0000-0000000000a1"));
    private static readonly CompanyId C = new(new Guid("00000000-0000-0000-0000-0000000000c1"));

    [Fact]
    public void A_schedule_plan_id_is_the_value_main_derived_before_the_helper()
    {
        // Computed with origin/main's Schedules.Derive (pre-#254), verbatim.
        Assert.Equal(
            new Guid("fd176f85-9c91-88ee-bcc0-7a9f3b117233"),
            Schedules.PlanId(T1, C, "ecb-rates", new DateTimeOffset(2026, 11, 9, 16, 0, 0, TimeSpan.Zero)));
    }

    [Fact]
    public void A_derived_id_is_pinned()
    {
        // SHA-256 of "k\n{T1}\na\nb", first 16 bytes, version 8 and RFC 9562 variant bits set.
        Assert.Equal(new Guid("b61a434a-8f59-8d74-bc7f-725df7684c94"), DerivedIds.For(T1, "k", "a", "b"));
    }

    [Fact]
    public void An_unpaired_surrogate_in_the_kind_or_a_part_is_refused()
    {
        // Lenient UTF-8 would encode a lone high and a lone low surrogate both as U+FFFD, so they would share an id.
        var loneHigh = new string((char)0xD800, 1);
        var loneLow = "a" + (char)0xDC00 + "b";
        foreach (var text in new[] { loneHigh, loneLow })
        {
            Assert.Throws<ArgumentException>(() => DerivedIds.For(T1, "k", text));
            Assert.Throws<ArgumentException>(() => DerivedIds.For(T1, "k" + text, "a"));
        }
    }

    [Fact]
    public void A_paired_surrogate_is_valid_text()
    {
        var emoji = char.ConvertFromUtf32(0x1F600);
        Assert.Equal(8, DerivedIds.For(T1, "k", emoji).Version);
    }
}
