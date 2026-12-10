using NewDay.Kernel;
using static NewDay.Modules.Orders.Tests.OrdersTestData;

namespace NewDay.Modules.Orders.Tests.NumberingRules;

/// <summary>
/// docs/specs/reservation-due-date-numbering-rules.md Model §3 on the slot itself, no kernel: its name, the built-in rule
/// (<c>slot.Initial</c> = <c>DefaultSeries</c>) and the check (<c>slot.Check</c>): the default, or the default + "." + 1–20
/// characters of <c>[A-Za-z0-9_-]</c>; anything else, the empty and the null series included, fails (review m2). A null
/// result never reaches the check (RBE16).
/// </summary>
public sealed class NumberingSlotTests
{
    private static NumberSeriesRequest Request(string defaultSeries = "SI") =>
        new(Company, "sales.invoice", defaultSeries, "sales.post-invoice", Nov(5), Nov(5), null, null, "EUR");

    private static string? Problem(string? series, string defaultSeries = "SI") =>
        PendingNumbering.Slot.Check(Request(defaultSeries), new NumberSeriesResult(series!));

    [Fact]
    public void The_slot_is_named_numbering_series()
    {
        Assert.Equal("numbering.series", PendingNumbering.Slot.Name);
    }

    [Theory]
    [InlineData("SI")]
    [InlineData("SO")]
    [InlineData("PLN")]
    public void Built_in_is_the_default_series_and_passes_the_check(string defaultSeries)
    {
        var request = Request(defaultSeries);

        var answer = PendingNumbering.Slot.Initial(request);

        Assert.Equal(defaultSeries, answer.Series);
        Assert.Null(PendingNumbering.Slot.Check(request, answer));
    }

    [Theory]
    [InlineData("SI")]
    [InlineData("SI.2026")]
    [InlineData("SI.SHOP")]
    [InlineData("SI.a-b_C9")]
    [InlineData("SI.abcdefghijklmnopqrst")]
    public void The_default_and_its_well_formed_members_pass(string series)
    {
        Assert.Null(Problem(series));
    }

    [Theory]
    [InlineData("PM")]
    [InlineData("SO.2026")]
    [InlineData("SIX")]
    [InlineData("SI.")]
    [InlineData("SI.a b")]
    [InlineData("SI.a.b")]
    [InlineData("SI.abcdefghijklmnopqrstu")]
    [InlineData("SI.ä")]
    [InlineData("si.2026")]
    [InlineData(".2026")]
    [InlineData("")]
    [InlineData(null)]
    public void Anything_else_fails_the_check_with_its_text_and_never_throws(string? series)
    {
        // "si.2026": the default is compared as it is (ordinal), as series codes are everywhere else.
        var problem = Problem(series);

        Assert.NotNull(problem);
        Assert.StartsWith(PendingNumbering.FamilyCheck, problem, StringComparison.Ordinal);
    }
}
