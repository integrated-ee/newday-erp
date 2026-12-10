using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.EInvoicing.Tests.EInvoicingTestData;

namespace NewDay.Modules.EInvoicing.Tests;

/// <summary>
/// Spec docs/specs/slice-4/period-close.md §5 (PC53–PC55): a received e-invoice dated in the period that is neither
/// converted to a purchase invoice nor discarded is a close <b>warning</b> (<c>e-invoice.not-posted</c>). Givens:
/// e-invoicing N37, D1 (vendor V's A-1001, issued 3 Nov) received.
/// </summary>
public sealed class PeriodCloseInboundTests
{
    private static ClosePeriod Close(int month) => new(Id(), new DateOnly(2026, month, 1));

    private static IReadOnlyList<TypedError>? Warnings(ScenarioResult result, int month)
    {
        var closed = Assert.Single(result.Executed.Events.Select(e => e.Event).OfType<PeriodClosed>());
        Assert.Equal(new DateOnly(2026, month, 1), closed.Start);
        return closed.Warnings;
    }

    [Fact]
    public void PC53_a_received_e_invoice_not_booked_is_a_warning_and_the_close_commits()
    {
        // [SCENARIO] PC53
        var result = WithCompany().GivenExecuted(SetUp(), Receive(D1(), D1Id, VendorV)).When(Close(11));

        var warning = Assert.Single(Warnings(result, 11)!);
        Assert.Equal((EInvoiceErrors.NotPosted, "start", "purchase.post-invoice"), (warning.Code, warning.Field, warning.Suggestion?.Command));
        Assert.Equal(
            Json(new Dictionary<string, string> { ["date"] = "2026-11-03", ["inboundId"] = D1Id.ToString("D"), ["number"] = "A-1001" }),
            Json(warning.Args));
    }

    [Fact]
    public void PC53_an_unmatched_e_invoice_is_a_warning_too()
    {
        // [SCENARIO] PC53: no vendor matched yet; it is still not booked.
        var result = WithCompany().GivenExecuted(SetUp(), Receive(D1(), D1Id)).When(Close(11));

        Assert.Equal(EInvoiceErrors.NotPosted, Assert.Single(Warnings(result, 11)!).Code);
    }

    [Fact]
    public void PC54_a_converted_e_invoice_gives_no_warning()
    {
        // [SCENARIO] PC54 / N51
        Assert.Null(Warnings(WithCompany().GivenExecuted(SetUp(), Receive(D1(), D1Id, VendorV), BookD1(D1Id)).When(Close(11)), 11));
    }

    [Fact]
    public void PC54_a_discarded_e_invoice_gives_no_warning()
    {
        // [SCENARIO] PC54
        Assert.Null(Warnings(
            WithCompany().GivenExecuted(SetUp(), Receive(D1(), D1Id, VendorV), new DiscardInboundEInvoice(Id(), D1Id, "Wrong file")).When(Close(11)),
            11));
    }

    [Fact]
    public void PC55_an_e_invoice_dated_in_November_does_not_concern_October()
    {
        // [SCENARIO] PC55
        Assert.Null(Warnings(WithCompany().GivenExecuted(SetUp(), Receive(D1(), D1Id, VendorV)).When(Close(10)), 10));
    }

    [Fact]
    public void PC53_two_received_e_invoices_are_two_warnings_ordered_by_inbound_id()
    {
        // [SCENARIO] PC53: one warning per inbound record, sorted by subject (the inbound id).
        var low = new Guid("00000000-0000-4000-8000-0000000ed000");
        var result = WithCompany()
            .GivenExecuted(SetUp(), Receive(D1(), D1Id, VendorV), Receive(D1("A-1002"), low, VendorV, messageId: "m-2"))
            .When(Close(11));

        var warnings = Warnings(result, 11)!;
        Assert.Equal([low.ToString("D"), D1Id.ToString("D")], warnings.Select(w => w.Args!["inboundId"]));
        Assert.Equal(["A-1002", "A-1001"], warnings.Select(w => w.Args!["number"]));
    }
}
