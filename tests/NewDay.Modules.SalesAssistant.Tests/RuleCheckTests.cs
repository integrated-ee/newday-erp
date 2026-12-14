using static NewDay.Modules.SalesAssistant.Tests.RuleKit;
using static NewDay.Modules.SalesAssistant.Tests.SaKit;

namespace NewDay.Modules.SalesAssistant.Tests;

/// <summary>
/// The check of slot <c>follow-up.signals</c> (decision 11, SA35): every signal's target is the request's target; kinds
/// known; the subject present and of the request's quotes, opportunities, product groups or reminders as the kind
/// requires; only the kind's facts members filled, each equal to the value the built-in rule derives; owner null or a
/// candidate; score 0 to 1000. Only the score and the choice of signals are the provider's. <see cref="FollowUpRules.Check"/>
/// answers null when the result passes, else the first failure's text.
/// </summary>
public sealed class RuleCheckTests
{
    /// <summary>A request with one signal of every kind (as in SA33) and its built-in answer.</summary>
    private static (FollowUpSignalsRequest Request, FollowUpSignal[] Signals) Rich()
    {
        var groups = new[] { Q(2025, 3), Q(2025, 4), Q(2026, 1) }.Select(q => new ProductGroupQuarter("SERVICE", q, 500m, Day(2026, 3, 20))).ToArray();
        var request = Request(
            Dec(13),
            key: true,
            settings: Defaults() with { Seasonal = [new SeasonalReminder("Q4", "Plan next year's meetings", 1, 1, 21, false)] },
            history: History(orders: TOrderDates(), quarters: Quarters((Q(2025, 3), 10_000m), (Q(2026, 3), 6_000m)), groups: groups),
            quotes: [new QuoteFact(Sq12, "SQ-12", Dec(1), Dec(15), null, null)],
            opportunities: [new OpportunityFact(O1, Mart, Dec(1), Nov(1), null)]);
        var signals = Evaluate(request);
        Assert.Equal(Enum.GetValues<FollowUpKind>().Length, signals.Select(s => s.Kind).Distinct().Count());
        return (request, signals);
    }

    private static string? Check(FollowUpSignalsRequest request, params FollowUpSignal[] signals) => FollowUpRules.Check(request, new FollowUpSignalsResult(signals));

    private static string? CheckOne(Func<FollowUpSignal, bool> pick, Func<FollowUpSignal, FollowUpSignal> change)
    {
        var (request, signals) = Rich();
        return Check(request, [.. signals.Select(s => pick(s) ? change(s) : s)]);
    }

    [Fact]
    public void The_built_in_answer_passes_the_check()
    {
        var (request, signals) = Rich();

        Assert.Null(Check(request, signals));
    }

    [Fact]
    public void SA35a_another_score_from_0_to_1000_and_a_subset_of_the_signals_pass_the_choice_is_the_providers()
    {
        var (request, signals) = Rich();

        Assert.Null(Check(request, [.. signals.Select(s => s with { Score = 80 })]));
        Assert.Null(Check(request, [.. signals.Select(s => s with { Score = 0 })]));
        Assert.Null(Check(request, [.. signals.Select(s => s with { Score = 1000 })]));
        Assert.Null(Check(request, signals[0]));
        Assert.Null(Check(request));
    }

    [Fact]
    public void SA35_a_score_of_1500_or_below_0_fails()
    {
        Assert.NotNull(CheckOne(_ => true, s => s with { Score = 1500 }));
        Assert.NotNull(CheckOne(s => s.Kind == FollowUpKind.OrderRhythm, s => s with { Score = 1001 }));
        Assert.NotNull(CheckOne(s => s.Kind == FollowUpKind.OrderRhythm, s => s with { Score = -1 }));
    }

    [Fact]
    public void SA35_a_signal_for_another_target_fails()
    {
        Assert.NotNull(CheckOne(s => s.Kind == FollowUpKind.QuoteFollowUp, s => s with { Target = new FollowUpTarget(TargetKind.Customer, T) }));
        Assert.NotNull(CheckOne(s => s.Kind == FollowUpKind.QuoteFollowUp, s => s with { Target = new FollowUpTarget(TargetKind.Contact, K) }));
    }

    [Fact]
    public void SA35_a_quote_number_that_is_not_the_quotes_fails()
    {
        Assert.NotNull(CheckOne(s => s.Kind == FollowUpKind.QuoteFollowUp, s => s with { Facts = s.Facts with { QuoteNo = "SQ-99" } }));
        Assert.NotNull(CheckOne(s => s.Kind == FollowUpKind.QuoteExpiring, s => s with { Facts = s.Facts with { QuoteNo = "SQ-12\nCall me" } }));
    }

    [Fact]
    public void An_unknown_kind_fails()
    {
        Assert.NotNull(CheckOne(s => s.Kind == FollowUpKind.OrderRhythm, s => s with { Kind = (FollowUpKind)99 }));
    }

    [Fact]
    public void A_subject_missing_or_not_of_the_request_fails()
    {
        Assert.NotNull(CheckOne(s => s.Kind == FollowUpKind.QuoteFollowUp, s => s with { SubjectId = null }));
        Assert.NotNull(CheckOne(s => s.Kind == FollowUpKind.QuoteFollowUp, s => s with { SubjectId = Sq13, Facts = s.Facts with { QuoteId = Sq13 } }));
        Assert.NotNull(CheckOne(s => s.Kind == FollowUpKind.OpportunityOverdue, s => s with { SubjectId = O2, Facts = s.Facts with { OpportunityId = O2 } }));
        Assert.NotNull(CheckOne(s => s.Kind == FollowUpKind.ProductGroupLost, s => s with { SubjectKey = "GOODS", Facts = s.Facts with { ProductGroup = "GOODS" } }));
        Assert.NotNull(CheckOne(s => s.Kind == FollowUpKind.Seasonal, s => s with { SubjectKey = "XMAS:2027", Facts = s.Facts with { ReminderCode = "XMAS" } }));
        Assert.NotNull(CheckOne(s => s.Kind == FollowUpKind.OrderRhythm, s => s with { SubjectId = Sq12 }));
        Assert.NotNull(CheckOne(s => s.Kind == FollowUpKind.TurnoverDrop, s => s with { SubjectKey = "SERVICE" }));
    }

    [Fact]
    public void Facts_of_another_kind_filled_fail()
    {
        Assert.NotNull(CheckOne(s => s.Kind == FollowUpKind.QuoteFollowUp, s => s with { Facts = s.Facts with { UsualIntervalDays = 9 } }));
        Assert.NotNull(CheckOne(s => s.Kind == FollowUpKind.QuoteExpiring, s => s with { Facts = s.Facts with { QuoteDate = Dec(1) } }));
        Assert.NotNull(CheckOne(s => s.Kind == FollowUpKind.OrderRhythm, s => s with { Facts = s.Facts with { ProductGroup = "SERVICE" } }));
    }

    [Fact]
    public void Facts_that_differ_from_what_the_built_in_rule_derives_fail_dates_numbers_and_percentages_are_facts()
    {
        Assert.NotNull(CheckOne(s => s.Kind == FollowUpKind.QuoteFollowUp, s => s with { Facts = s.Facts with { QuoteDate = Dec(2) } }));
        Assert.NotNull(CheckOne(s => s.Kind == FollowUpKind.QuoteExpiring, s => s with { Facts = s.Facts with { ValidUntil = Dec(20) } }));
        Assert.NotNull(CheckOne(s => s.Kind == FollowUpKind.OpportunityOverdue, s => s with { Facts = s.Facts with { ExpectedCloseDate = Nov(30) } }));
        Assert.NotNull(CheckOne(s => s.Kind == FollowUpKind.OrderRhythm, s => s with { Facts = s.Facts with { UsualIntervalDays = 10 } }));
        Assert.NotNull(CheckOne(s => s.Kind == FollowUpKind.OrderRhythm, s => s with { Facts = s.Facts with { Basis = RhythmBasis.Invoices } }));
        Assert.NotNull(CheckOne(s => s.Kind == FollowUpKind.TurnoverDrop, s => s with { Facts = s.Facts with { DropPercent = 41.0m } }));
        Assert.NotNull(CheckOne(s => s.Kind == FollowUpKind.TurnoverDrop, s => s with { Facts = s.Facts with { NetNow = 5_999.99m } }));
        Assert.NotNull(CheckOne(s => s.Kind == FollowUpKind.ProductGroupLost, s => s with { Facts = s.Facts with { LastInvoicedOn = Day(2026, 3, 21) } }));
        Assert.NotNull(CheckOne(s => s.Kind == FollowUpKind.KeyCustomerNoMeeting, s => s with { Facts = s.Facts with { LastContactOn = Dec(1) } }));
        Assert.NotNull(CheckOne(s => s.Kind == FollowUpKind.Seasonal, s => s with { Facts = s.Facts with { DueOn = Day(2027, 1, 2) } }));
    }

    [Fact]
    public void The_owner_must_be_null_or_a_candidate_the_account_owner_or_a_quotes_or_opportunitys_owner()
    {
        Assert.Null(CheckOne(s => s.Kind == FollowUpKind.OrderRhythm, s => s with { OwnerId = null }));
        Assert.Null(CheckOne(s => s.Kind == FollowUpKind.OrderRhythm, s => s with { OwnerId = Mart }));
        Assert.NotNull(CheckOne(s => s.Kind == FollowUpKind.OrderRhythm, s => s with { OwnerId = Juhan }));
        Assert.NotNull(CheckOne(s => s.Kind == FollowUpKind.QuoteFollowUp, s => s with { OwnerId = Nobody }));
    }
}
