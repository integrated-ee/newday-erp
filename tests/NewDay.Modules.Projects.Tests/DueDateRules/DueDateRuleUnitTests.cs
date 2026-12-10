using NewDay.Modules.Finance;
using static NewDay.Modules.Projects.Tests.DueDateRules.DueDateKit;
using static NewDay.Modules.Projects.Tests.ProjectsTestData;

namespace NewDay.Modules.Projects.Tests.DueDateRules;

/// <summary>
/// docs/specs/reservation-due-date-numbering-rules.md Model §2 on the slot itself, no kernel: the slot's name, the built-in
/// rule (<c>slot.Initial</c> = DocumentDate + PaymentTermsDays) and the two checks (<c>slot.Check</c>), including the null
/// and <c>default(DateOnly)</c> answers of review m2. Requests are built by hand.
/// </summary>
public sealed class DueDateRuleUnitTests
{
    private static DueDateRequest Request(DateOnly document, int terms = 14, DueDateSide side = DueDateSide.Receivable, DateOnly? posting = null) =>
        new(Company, side, side == DueDateSide.Receivable ? C : V, document, posting ?? document, "EUR", terms,
            side == DueDateSide.Receivable ? "sales.post-invoice" : "purchase.post-invoice");

    private static string? Problem(DueDateRequest request, DueDateResult? result) => PendingDueDate.Slot.Check(request, result!);

    [Fact]
    public void The_slot_is_named_finance_due_date()
    {
        Assert.Equal("finance.due-date", PendingDueDate.Slot.Name);
    }

    [Theory]
    [InlineData(2026, 11, 5, 14, 2026, 11, 19)]
    [InlineData(2026, 11, 3, 14, 2026, 11, 17)]
    [InlineData(2026, 12, 20, 30, 2027, 1, 19)]
    [InlineData(2028, 2, 15, 14, 2028, 2, 29)]
    [InlineData(2026, 11, 5, 0, 2026, 11, 5)]
    [InlineData(2026, 11, 5, 999, 2029, 7, 31)]
    public void Built_in_is_the_document_date_plus_the_payment_terms(int y, int m, int d, int terms, int ey, int em, int ed)
    {
        var request = Request(new DateOnly(y, m, d), terms, posting: new DateOnly(2027, 6, 1));

        Assert.Equal(new DateOnly(ey, em, ed), PendingDueDate.Slot.Initial(request).DueDate);
    }

    [Fact]
    public void Built_in_counts_from_the_document_date_not_the_posting_date_on_both_sides()
    {
        // P21: invoice dated 3 Nov, posted 5 Nov, 14 days: due 17 Nov, not 19 Nov.
        Assert.Equal(Nov17, PendingDueDate.Slot.Initial(Request(Nov3, side: DueDateSide.Payable, posting: Nov5)).DueDate);
        Assert.Equal(Nov19, PendingDueDate.Slot.Initial(Request(Nov5, side: DueDateSide.Receivable, posting: Nov3)).DueDate);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(14)]
    [InlineData(999)]
    public void Every_built_in_answer_passes_the_check(int terms)
    {
        var request = Request(Nov5, terms);

        Assert.Null(Problem(request, PendingDueDate.Slot.Initial(request)));
    }

    [Fact]
    public void Check_1_refuses_a_date_before_the_document_date_and_accepts_the_document_date_itself()
    {
        var request = Request(Nov5, posting: Nov3);

        Assert.Equal(CheckText[1], Problem(request, new DueDateResult(Nov5.AddDays(-1))));
        Assert.Null(Problem(request, new DueDateResult(Nov5)));
    }

    [Fact]
    public void Check_1_compares_with_the_document_date_not_the_posting_date()
    {
        // Document 5 Nov, posted 3 Nov: 4 Nov is after the posting date but before the document date.
        var request = Request(Nov5, posting: Nov3);

        Assert.Equal(CheckText[1], Problem(request, new DueDateResult(new DateOnly(2026, 11, 4))));
    }

    [Fact]
    public void Check_2_allows_exactly_999_days_and_refuses_1000()
    {
        var request = Request(Nov5);

        Assert.Null(Problem(request, new DueDateResult(Nov5.AddDays(999))));
        Assert.Equal(CheckText[2], Problem(request, new DueDateResult(Nov5.AddDays(1000))));
    }

    [Fact]
    public void Check_2_counts_from_the_document_date_not_the_posting_date()
    {
        // Document 3 Nov, posted 5 Nov: 999 days after the posting date is 1001 days after the document date.
        var request = Request(Nov3, posting: Nov5);

        Assert.Equal(CheckText[2], Problem(request, new DueDateResult(Nov5.AddDays(999))));
    }

    [Fact]
    public void Default_DateOnly_fails_check_1_and_does_not_throw()
    {
        // A null result never reaches the check (RBE16, RDN62); default(DateOnly) does.
        var request = Request(Nov5);

        Assert.Equal(CheckText[1], Problem(request, new DueDateResult(default)));
    }

    [Fact]
    public void A_date_far_in_the_future_fails_check_2_without_overflow()
    {
        var request = Request(Nov5);

        Assert.Equal(CheckText[2], Problem(request, new DueDateResult(DateOnly.MaxValue)));
    }
}
