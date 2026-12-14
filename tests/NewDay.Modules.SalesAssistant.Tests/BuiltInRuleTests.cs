using static NewDay.Modules.SalesAssistant.Tests.RuleKit;
using static NewDay.Modules.SalesAssistant.Tests.SaKit;

namespace NewDay.Modules.SalesAssistant.Tests;

/// <summary>
/// docs/specs/sales-assistant.md section 3 (SA14–SA33) and the feedback mutes of section 4 (SA39–SA42, decision 13), on
/// the built-in rule <see cref="FollowUpRules.BuiltIn"/> alone: a request in, signals out. The score is
/// <c>(base + min(late, 30) + (key ? 20 : 0)) &gt;&gt; d</c>. Each test asserts every signal of the request, so a rule
/// that emits an extra kind fails too.
/// </summary>
public sealed class BuiltInRuleTests
{
    // ---- quote-follow-up and quote-expiring --------------------------------------------------------------------------

    [Fact]
    public void SA14_a_quote_sent_12_days_ago_with_no_contact_since_is_a_quote_follow_up_of_55()
    {
        var signals = Evaluate(Request(Dec(13), quotes: [Sq12Fact()]));

        Same(
            [Signal(K, FollowUpKind.QuoteFollowUp, Sq12, null, Anna, 55, new FollowUpFacts(QuoteId: Sq12, QuoteNo: "SQ-12", QuoteDate: Dec(1), ValidUntil: Dec(31), LastContactOn: null))],
            signals);
    }

    [Fact]
    public void SA15_a_call_on_8_Dec_restarts_the_count_nothing_on_13_Dec_and_score_50_on_15_Dec()
    {
        Assert.Empty(Evaluate(Request(Dec(13), quotes: [Sq12Fact(lastContact: Dec(8))])));

        Same(
            [Signal(K, FollowUpKind.QuoteFollowUp, Sq12, null, Anna, 50, new FollowUpFacts(QuoteId: Sq12, QuoteNo: "SQ-12", QuoteDate: Dec(1), ValidUntil: Dec(31), LastContactOn: Dec(8)))],
            Evaluate(Request(Dec(15), quotes: [Sq12Fact(lastContact: Dec(8))])));
    }

    [Fact]
    public void SA16_a_sent_quote_past_its_validity_gives_no_quote_signal()
    {
        Assert.Empty(Evaluate(Request(Dec(13), quotes: [Sq12Fact(validUntil: Dec(12))])));
    }

    [Fact]
    public void SA17_a_quote_valid_two_more_days_is_quote_expiring_61_and_not_a_follow_up_after_3_days()
    {
        Same(
            [Signal(K, FollowUpKind.QuoteExpiring, Sq13, null, Anna, 61, new FollowUpFacts(QuoteId: Sq13, QuoteNo: "SQ-13", ValidUntil: Dec(15)))],
            Evaluate(Request(Dec(13), quotes: [Sq13Fact()])));

        Assert.Empty(Evaluate(Request(Dec(16), quotes: [Sq13Fact()])));
    }

    [Fact]
    public void Quote_expiring_on_its_last_valid_day_has_late_equal_to_the_setting()
    {
        // 0 ≤ valid until − asOf: on 15 Dec the difference is 0, late = 3 − 0.
        var signals = Evaluate(Request(Dec(15), quotes: [Sq13Fact()]), FollowUpKind.QuoteExpiring);

        Assert.Equal(63, Assert.Single(signals).Score);
    }

    [Fact]
    public void A_quote_can_have_both_quote_kinds_at_once_as_two_signals_of_one_subject()
    {
        var quote = new QuoteFact(Sq12, "SQ-12", Dec(1), Dec(15), null, null);

        var signals = Evaluate(Request(Dec(13), quotes: [quote]));

        Same(
            [
                Signal(K, FollowUpKind.QuoteFollowUp, Sq12, null, Anna, 55, new FollowUpFacts(QuoteId: Sq12, QuoteNo: "SQ-12", QuoteDate: Dec(1), ValidUntil: Dec(15))),
                Signal(K, FollowUpKind.QuoteExpiring, Sq12, null, Anna, 61, new FollowUpFacts(QuoteId: Sq12, QuoteNo: "SQ-12", ValidUntil: Dec(15))),
            ],
            signals);
    }

    [Fact]
    public void Decision_3_a_quote_of_an_opportunity_is_on_the_opportunity_owners_list_not_the_account_owners()
    {
        var signal = Assert.Single(Evaluate(Request(Dec(13), quotes: [Sq12Fact(opportunityOwner: Mart)])));

        Assert.Equal(Mart, signal.OwnerId);
    }

    [Fact]
    public void Decision_3_a_customer_with_no_sales_account_and_a_quote_without_opportunity_is_unassigned()
    {
        var signal = Assert.Single(Evaluate(Request(Dec(13), target: L, owner: null, quotes: [Sq12Fact()])));

        Assert.Null(signal.OwnerId);
    }

    [Fact]
    public void The_lateness_term_stops_growing_after_30_days()
    {
        // Quote date 1 Dec, valid until 31 Jan 2027; on 25 Jan: 55 days, late 48 → capped 30.
        var quote = new QuoteFact(Sq12, "SQ-12", Dec(1), Day(2027, 1, 31), null, null);

        var signal = Assert.Single(Evaluate(Request(Day(2027, 1, 25), quotes: [quote]), FollowUpKind.QuoteFollowUp));

        Assert.Equal(80, signal.Score);
    }

    // ---- opportunities -----------------------------------------------------------------------------------------------

    [Fact]
    public void SA18_an_open_opportunity_past_its_expected_close_date_is_overdue_52_on_the_opportunity_owners_list()
    {
        var o1 = new OpportunityFact(O1, Mart, Dec(1), Dec(10), null);

        var signals = Evaluate(Request(Dec(13), opportunities: [o1]));

        Same(
            [Signal(K, FollowUpKind.OpportunityOverdue, O1, null, Mart, 52, new FollowUpFacts(OpportunityId: O1, ExpectedCloseDate: Dec(1)))],
            signals);
    }

    [Fact]
    public void An_opportunity_expected_to_close_today_is_not_overdue()
    {
        var o1 = new OpportunityFact(O1, Mart, Dec(13), Dec(10), null);

        Assert.Empty(Evaluate(Request(Dec(13), opportunities: [o1])));
    }

    [Fact]
    public void SA19_an_opportunity_of_a_prospect_with_no_contact_for_23_days_is_idle_39_on_the_contact()
    {
        var o2 = new OpportunityFact(O2, Mart, Day(2027, 1, 31), Nov(20), null);

        var signals = Evaluate(Request(Dec(13), target: UusEhitus, targetKind: TargetKind.Contact, owner: null, opportunities: [o2]));

        Same(
            [Signal(UusEhitus, FollowUpKind.OpportunityIdle, O2, null, Mart, 39, new FollowUpFacts(OpportunityId: O2, CreatedOn: Nov(20), LastContactOn: null), TargetKind.Contact)],
            signals);
    }

    [Fact]
    public void SA20_a_meeting_on_10_Dec_on_the_opportunity_means_it_is_not_idle()
    {
        var o2 = new OpportunityFact(O2, Mart, Day(2027, 1, 31), Nov(20), Dec(10));

        Assert.Empty(Evaluate(Request(Dec(13), target: UusEhitus, targetKind: TargetKind.Contact, owner: null, opportunities: [o2])));
    }

    [Fact]
    public void Opportunity_idle_counts_from_the_later_of_creation_and_last_contact_and_reports_the_contact()
    {
        // Last contact 25 Nov: 18 days ≥ 14, late 4 → 34; the facts carry both dates.
        var o2 = new OpportunityFact(O2, Mart, Day(2027, 1, 31), Nov(20), Nov(25));

        var signal = Assert.Single(Evaluate(Request(Dec(13), target: UusEhitus, targetKind: TargetKind.Contact, owner: null, opportunities: [o2])));

        Assert.Equal((34, Nov(20), (DateOnly?)Nov(25)), (signal.Score, signal.Facts.CreatedOn!.Value, signal.Facts.LastContactOn));
    }

    // ---- order rhythm ------------------------------------------------------------------------------------------------

    [Fact]
    public void SA21_orders_every_9_days_and_silent_24_days_is_order_rhythm_51_and_nothing_on_6_Dec()
    {
        var history = History(orders: TOrderDates());

        Same(
            [Signal(T, FollowUpKind.OrderRhythm, null, null, Anna, 51, new FollowUpFacts(LastOrderOn: Nov(19), UsualIntervalDays: 9, Basis: RhythmBasis.Orders))],
            Evaluate(Request(Dec(13), target: T, history: history)));

        Assert.Empty(Evaluate(Request(Dec(6), target: T, history: history)));
    }

    [Fact]
    public void SA21_the_threshold_day_itself_gives_the_signal_with_late_0()
    {
        // Threshold 18: 19 Nov + 18 = 7 Dec.
        var signal = Assert.Single(Evaluate(Request(Dec(7), target: T, history: History(orders: TOrderDates()))));

        Assert.Equal(45, signal.Score);
    }

    [Fact]
    public void SA22_fewer_than_4_dates_or_a_last_date_outside_the_365_days_gives_no_rhythm_and_no_error()
    {
        var three = History(orders: [Oct(8), Oct(17), Oct(26)]);
        var yearEarlier = History(orders: [.. TOrderDates().Select(d => d.AddYears(-1))]);

        Assert.Empty(Evaluate(Request(Dec(13), target: L, owner: null, history: three)));
        Assert.Empty(Evaluate(Request(Dec(13), target: T, history: yearEarlier)));
        Assert.Empty(Evaluate(Request(Dec(13), target: T, settings: Defaults() with { RhythmBasis = RhythmBasis.Orders }, history: yearEarlier)));
    }

    [Fact]
    public void Decision_6_the_365_day_window_excludes_asOf_minus_365_and_includes_the_day_after()
    {
        var orders = Defaults() with { RhythmBasis = RhythmBasis.Orders };
        var outside = History(orders: [Day(2025, 11, 13), Day(2025, 11, 23), Day(2025, 12, 3), Day(2025, 12, 13)]);
        var inside = History(orders: [Day(2025, 11, 14), Day(2025, 11, 24), Day(2025, 12, 4), Day(2025, 12, 14)]);

        Assert.Empty(Evaluate(Request(Dec(13), target: T, settings: orders, history: outside)));
        var signal = Assert.Single(Evaluate(Request(Dec(13), target: T, settings: orders, history: inside)));
        Assert.Equal((Day(2025, 12, 14), 10, 75), (signal.Facts.LastOrderOn!.Value, signal.Facts.UsualIntervalDays!.Value, signal.Score));
    }

    [Fact]
    public void SA23_a_customer_with_no_orders_takes_its_rhythm_from_invoices_on_auto()
    {
        var history = History(invoices: [Day(2026, 6, 3), Day(2026, 7, 3), Day(2026, 8, 2), Day(2026, 9, 1), Day(2026, 10, 1)]);

        Same(
            [Signal(S, FollowUpKind.OrderRhythm, null, null, Mart, 58, new FollowUpFacts(LastOrderOn: Oct(1), UsualIntervalDays: 30, Basis: RhythmBasis.Invoices))],
            Evaluate(Request(Dec(13), target: S, owner: Mart, history: history)));
    }

    [Fact]
    public void SA24_basis_invoices_reads_only_invoice_dates_and_never_mixes_them_with_orders()
    {
        // Orders say silent 24 days; a later invoice on 10 Dec would say 3 days. With basis invoices and the same dates
        // as invoices, the signal is SA21's with basis invoices.
        var settings = Defaults() with { RhythmBasis = RhythmBasis.Invoices };

        Same(
            [Signal(T, FollowUpKind.OrderRhythm, null, null, Anna, 51, new FollowUpFacts(LastOrderOn: Nov(19), UsualIntervalDays: 9, Basis: RhythmBasis.Invoices))],
            Evaluate(Request(Dec(13), target: T, settings: settings, history: History(orders: [.. TOrderDates(), Dec(10)], invoices: TOrderDates()))));
    }

    [Fact]
    public void Decision_6_auto_takes_orders_when_there_is_one_in_the_year_even_if_too_few_for_a_rhythm()
    {
        // Two orders in the year → basis orders → fewer than 4 dates → no rhythm; the invoices are not a fallback.
        var history = History(orders: [Nov(1), Nov(10)], invoices: [Day(2026, 6, 3), Day(2026, 7, 3), Day(2026, 8, 2), Day(2026, 9, 1), Day(2026, 10, 1)]);

        Assert.Empty(Evaluate(Request(Dec(13), target: S, owner: Mart, history: history)));
    }

    [Fact]
    public void Decision_6_an_even_number_of_intervals_takes_the_mean_of_the_middle_two_rounded_up()
    {
        // Intervals 5, 6, 9, 10: middle 6 and 9, mean 7.5 → 8. Threshold max(7, 16) = 16; 20 Dec is 19 days after 1 Dec.
        var history = History(orders: [Nov(1), Nov(6), Nov(12), Nov(21), Dec(1)]);

        var signal = Assert.Single(Evaluate(Request(Dec(20), target: T, history: history)));

        Assert.Equal((8, 48), (signal.Facts.UsualIntervalDays!.Value, signal.Score));
    }

    [Fact]
    public void Decision_7_a_short_rhythm_waits_at_least_rhythmMinDays()
    {
        // Every 2 days: ceil(2 × 2.0) = 4 < 7, so the threshold is 7: nothing on day 6, the signal (late 0) on day 7.
        var history = History(orders: [Nov(30), Dec(2), Dec(4), Dec(6)]);

        Assert.Empty(Evaluate(Request(Dec(12), target: T, history: history)));
        Assert.Equal(45, Assert.Single(Evaluate(Request(Dec(13), target: T, history: history))).Score);
    }

    [Fact]
    public void Decision_7_the_factor_multiplies_the_usual_interval_and_rounds_up()
    {
        // Every 9 days, factor 1.5: ceil(13.5) = 14; 19 Nov + 14 = 3 Dec gives late 0 → 45; 2 Dec nothing.
        var settings = Defaults() with { RhythmFactor = 1.5m };
        var history = History(orders: TOrderDates());

        Assert.Empty(Evaluate(Request(Dec(2), target: T, settings: settings, history: history)));
        Assert.Equal(45, Assert.Single(Evaluate(Request(Dec(3), target: T, settings: settings, history: history))).Score);
    }

    [Fact]
    public void A_lower_rhythmMinDates_lets_three_dates_make_a_rhythm()
    {
        var signal = Assert.Single(Evaluate(Request(Dec(13), target: L, owner: null, settings: Defaults() with { RhythmMinDates = 3 }, history: History(orders: [Oct(8), Oct(17), Oct(26)]))));

        // Intervals 9, 9: usual 9, threshold 18, 48 days since 26 Oct → late 30 (capped).
        Assert.Equal((9, 75, (string?)null), (signal.Facts.UsualIntervalDays!.Value, signal.Score, signal.OwnerId));
    }

    // ---- turnover ----------------------------------------------------------------------------------------------------

    [Fact]
    public void SA25_a_40_percent_drop_on_the_same_quarter_a_year_earlier_is_turnover_drop_45()
    {
        var history = History(quarters: Quarters((Q(2025, 3), 10_000.00m), (Q(2026, 3), 6_000.00m)));

        Same(
            [Signal(K, FollowUpKind.TurnoverDrop, null, null, Anna, 45, new FollowUpFacts(QuarterStart: Day(2026, 7, 1), NetNow: 6000.00m, NetYearBefore: 10000.00m, DropPercent: 40.0m))],
            Evaluate(Request(Dec(13), history: history)));
    }

    [Fact]
    public void SA26_a_25_percent_drop_an_earlier_quarter_not_above_the_minimum_or_an_earlier_quarter_of_0_gives_nothing()
    {
        Assert.Empty(Evaluate(Request(Dec(13), history: History(quarters: Quarters((Q(2025, 3), 10_000m), (Q(2026, 3), 7_500m))))));
        Assert.Empty(Evaluate(Request(Dec(13), settings: Defaults() with { TurnoverMinPrevious = 20_000m }, history: History(quarters: Quarters((Q(2025, 3), 10_000m), (Q(2026, 3), 6_000m))))));
        Assert.Empty(Evaluate(Request(Dec(13), history: History(quarters: Quarters((Q(2026, 3), 6_000m))))));
    }

    [Fact]
    public void Decision_8_an_earlier_quarter_equal_to_the_minimum_is_not_above_it()
    {
        Assert.Empty(Evaluate(Request(Dec(13), settings: Defaults() with { TurnoverMinPrevious = 10_000m }, history: History(quarters: Quarters((Q(2025, 3), 10_000m), (Q(2026, 3), 6_000m))))));
    }

    [Fact]
    public void Decision_8_a_drop_of_exactly_the_setting_is_a_signal_with_late_0()
    {
        var signal = Assert.Single(Evaluate(Request(Dec(13), history: History(quarters: Quarters((Q(2025, 3), 8_000m), (Q(2026, 3), 5_600m))))));

        Assert.Equal((30.0m, 35), (signal.Facts.DropPercent!.Value, signal.Score));
    }

    [Fact]
    public void Decision_8_dropPercent_rounds_half_away_from_zero_to_one_decimal()
    {
        // (8000 − 5596) / 8000 × 100 = 30.05 → 30.1 (banker's rounding would give 30.0); late floor(30.1) − 30 = 0.
        var signal = Assert.Single(Evaluate(Request(Dec(13), history: History(quarters: Quarters((Q(2025, 3), 8_000m), (Q(2026, 3), 5_596m))))));

        Assert.Equal((30.1m, 35), (signal.Facts.DropPercent!.Value, signal.Score));
    }

    [Fact]
    public void Decision_8_late_is_the_floor_of_the_drop_minus_the_setting()
    {
        // 33.3 % → floor 33 → late 3 → 38.
        var signal = Assert.Single(Evaluate(Request(Dec(13), history: History(quarters: Quarters((Q(2025, 3), 3_000m), (Q(2026, 3), 2_000m))))));

        Assert.Equal((33.3m, 38), (signal.Facts.DropPercent!.Value, signal.Score));
    }

    [Fact]
    public void Decision_8_on_30_Sep_the_last_complete_quarter_is_Q2()
    {
        var quarters = new[] { Q(2024, 3), Q(2024, 4), Q(2025, 1), Q(2025, 2), Q(2025, 3), Q(2025, 4), Q(2026, 1), Q(2026, 2) }
            .Select(q => new QuarterNet(q, q == Q(2025, 2) ? 10_000m : q == Q(2026, 2) ? 5_000m : 0m))
            .ToArray();

        var signal = Assert.Single(Evaluate(Request(Day(2026, 9, 30), history: History(quarters: quarters))));

        Assert.Equal((Day(2026, 4, 1), 50.0m, 55), (signal.Facts.QuarterStart!.Value, signal.Facts.DropPercent!.Value, signal.Score));
    }

    [Fact]
    public void Growth_is_not_a_drop()
    {
        Assert.Empty(Evaluate(Request(Dec(13), history: History(quarters: Quarters((Q(2025, 3), 6_000m), (Q(2026, 3), 10_000m))))));
    }

    // ---- product groups ----------------------------------------------------------------------------------------------

    private static ProductGroupQuarter[] Sa27Groups(decimal serviceInLastQuarter = 0m)
    {
        var quarters = new[] { Q(2025, 3), Q(2025, 4), Q(2026, 1), Q(2026, 2), Q(2026, 3) };
        var service = new[]
        {
            new ProductGroupQuarter("SERVICE", Q(2025, 3), 500m, Day(2026, 3, 20)),
            new ProductGroupQuarter("SERVICE", Q(2025, 4), 700m, Day(2026, 3, 20)),
            new ProductGroupQuarter("SERVICE", Q(2026, 1), 400m, Day(2026, 3, 20)),
        };
        var lastService = serviceInLastQuarter != 0m ? [new ProductGroupQuarter("SERVICE", Q(2026, 3), serviceInLastQuarter, Day(2026, 3, 20))] : Array.Empty<ProductGroupQuarter>();
        return [.. service, .. lastService, .. quarters.Select(q => new ProductGroupQuarter("GOODS", q, 1_000m, Day(2026, 9, 28)))];
    }

    [Fact]
    public void SA27_a_group_bought_in_3_of_the_4_quarters_before_the_last_and_not_in_it_is_product_group_lost_25()
    {
        Same(
            [Signal(K, FollowUpKind.ProductGroupLost, null, "SERVICE", Anna, 25, new FollowUpFacts(ProductGroup: "SERVICE", LastInvoicedOn: Day(2026, 3, 20)))],
            Evaluate(Request(Dec(13), history: History(groups: Sa27Groups()))));
    }

    [Fact]
    public void Product_group_lost_needs_3_of_the_4_quarters()
    {
        var groups = Sa27Groups().Where(g => !(g.ProductGroup == "SERVICE" && g.QuarterStart == Q(2025, 4))).ToArray();

        Assert.Empty(Evaluate(Request(Dec(13), history: History(groups: groups))));
    }

    [Fact]
    public void Product_group_lost_counts_a_last_quarter_with_net_not_above_0_as_not_bought()
    {
        // Only a credit memo in Q3 2026: net −100 is not "invoiced (net above 0)".
        Assert.Single(Evaluate(Request(Dec(13), history: History(groups: Sa27Groups(serviceInLastQuarter: -100m))), FollowUpKind.ProductGroupLost));
        Assert.Empty(Evaluate(Request(Dec(13), history: History(groups: Sa27Groups(serviceInLastQuarter: 50m))), FollowUpKind.ProductGroupLost));
    }

    // ---- key customers -----------------------------------------------------------------------------------------------

    [Fact]
    public void SA28_a_key_customer_whose_last_meeting_was_103_days_ago_is_key_customer_no_meeting_90()
    {
        Same(
            [Signal(K, FollowUpKind.KeyCustomerNoMeeting, null, null, Anna, 90, new FollowUpFacts(LastContactOn: Day(2026, 9, 1)))],
            Evaluate(Request(Dec(13), key: true, history: History(lastMeeting: Day(2026, 9, 1), lastContact: Day(2026, 9, 1)))));
    }

    [Fact]
    public void SA29_no_meeting_on_record_scores_90_and_a_later_call_does_not_count_as_a_meeting()
    {
        Same(
            [Signal(K, FollowUpKind.KeyCustomerNoMeeting, null, null, Anna, 90, new FollowUpFacts(LastContactOn: null))],
            Evaluate(Request(Dec(13), key: true)));

        Same(
            [Signal(K, FollowUpKind.KeyCustomerNoMeeting, null, null, Anna, 90, new FollowUpFacts(LastContactOn: Day(2026, 9, 1)))],
            Evaluate(Request(Dec(13), key: true, history: History(lastMeeting: Day(2026, 9, 1), lastContact: Dec(10)))));
    }

    [Fact]
    public void Key_customer_no_meeting_starts_on_day_60_and_never_for_a_customer_that_is_not_key()
    {
        Assert.Empty(Evaluate(Request(Dec(13), key: true, history: History(lastMeeting: Oct(15)))));
        Assert.Equal(60, Assert.Single(Evaluate(Request(Dec(13), key: true, history: History(lastMeeting: Oct(14))))).Score);
        Assert.Empty(Evaluate(Request(Dec(13), key: false)));
    }

    [Fact]
    public void SA30_a_key_customer_gets_20_more_on_every_signal()
    {
        var signals = Evaluate(Request(Dec(13), key: true, quotes: [Sq12Fact()], history: History(lastMeeting: Dec(1))));

        Assert.Equal(75, Assert.Single(signals, s => s.Kind == FollowUpKind.QuoteFollowUp).Score);
    }

    // ---- seasonal ----------------------------------------------------------------------------------------------------

    private static FollowUpSettings Q4Reminder(bool keyOnly) => Defaults() with { Seasonal = [new SeasonalReminder("Q4", "Plan next year's meetings", 1, 1, 21, keyOnly)] };

    [Fact]
    public void SA31_a_key_customers_only_reminder_appears_21_days_ahead_with_the_year_in_its_subject_key()
    {
        var settings = Q4Reminder(keyOnly: true);
        var facts = new FollowUpFacts(ReminderCode: "Q4", DueOn: Day(2027, 1, 1));

        Assert.Empty(Evaluate(Request(Dec(10), key: true, settings: settings, history: History(lastMeeting: Dec(1)))));
        Same([Signal(K, FollowUpKind.Seasonal, null, "Q4:2027", Anna, 40, facts)], Evaluate(Request(Dec(11), key: true, settings: settings, history: History(lastMeeting: Dec(1)))));
        Same([Signal(K, FollowUpKind.Seasonal, null, "Q4:2027", Anna, 42, facts)], Evaluate(Request(Dec(13), key: true, settings: settings, history: History(lastMeeting: Dec(1)))));
        Assert.Empty(Evaluate(Request(Dec(13), target: T, key: false, settings: settings)));
    }

    [Fact]
    public void SA32_a_reminder_for_everyone_reaches_customers_with_a_salesperson_but_not_one_without()
    {
        var settings = Q4Reminder(keyOnly: false);

        Assert.Equal(42, Assert.Single(Evaluate(Request(Dec(13), key: true, settings: settings, history: History(lastMeeting: Dec(1))))).Score);
        Assert.Equal((22, Anna), Assert.Single(Evaluate(Request(Dec(13), target: T, settings: settings))) is var t ? (t.Score, t.OwnerId) : default);
        Assert.Equal((22, Mart), Assert.Single(Evaluate(Request(Dec(13), target: S, owner: Mart, settings: settings))) is var s ? (s.Score, s.OwnerId) : default);
        Assert.Empty(Evaluate(Request(Dec(13), target: L, owner: null, settings: settings)));
    }

    [Fact]
    public void A_reminder_due_today_has_late_equal_to_its_lead_and_the_next_one_is_a_year_away()
    {
        var settings = Q4Reminder(keyOnly: false);

        var due = Assert.Single(Evaluate(Request(Day(2027, 1, 1), target: T, settings: settings)));
        Assert.Equal(("Q4:2027", 41), (due.SubjectKey, due.Score));
        Assert.Empty(Evaluate(Request(Day(2027, 1, 2), target: T, settings: settings)));
    }

    // ---- switches ----------------------------------------------------------------------------------------------------

    [Fact]
    public void SA33_a_kind_switched_off_gives_no_signal_and_leaves_the_others_unchanged()
    {
        var request = Request(Dec(13), target: T, quotes: [Sq12Fact()], history: History(orders: TOrderDates()));
        var all = Evaluate(request);

        var withoutRhythm = Evaluate(request with { Settings = Defaults() with { OrderRhythm = false } });
        var withoutQuotes = Evaluate(request with { Settings = Defaults() with { QuoteFollowUp = false } });

        Same(all.Where(s => s.Kind != FollowUpKind.OrderRhythm), withoutRhythm);
        Same(all.Where(s => s.Kind != FollowUpKind.QuoteFollowUp), withoutQuotes);
        Assert.Equal(2, all.Length);
    }

    [Fact]
    public void SA33_every_switch_turns_off_its_own_kind()
    {
        var request = Request(
            Dec(13),
            key: true,
            settings: Q4Reminder(keyOnly: true),
            history: History(orders: TOrderDates(), quarters: Quarters((Q(2025, 3), 10_000m), (Q(2026, 3), 6_000m)), groups: Sa27Groups()),
            quotes: [new QuoteFact(Sq12, "SQ-12", Dec(1), Dec(15), null, null)],
            opportunities: [new OpportunityFact(O1, Mart, Dec(1), Nov(1), null)]);
        var switches = new (FollowUpKind Kind, Func<FollowUpSettings, FollowUpSettings> Off)[]
        {
            (FollowUpKind.QuoteFollowUp, s => s with { QuoteFollowUp = false }),
            (FollowUpKind.QuoteExpiring, s => s with { QuoteExpiring = false }),
            (FollowUpKind.OpportunityOverdue, s => s with { OpportunityOverdue = false }),
            (FollowUpKind.OpportunityIdle, s => s with { OpportunityIdle = false }),
            (FollowUpKind.OrderRhythm, s => s with { OrderRhythm = false }),
            (FollowUpKind.TurnoverDrop, s => s with { TurnoverDrop = false }),
            (FollowUpKind.ProductGroupLost, s => s with { ProductGroupLost = false }),
            (FollowUpKind.KeyCustomerNoMeeting, s => s with { KeyCustomerNoMeeting = false }),
        };
        var all = Evaluate(request);
        Assert.Equal(Enum.GetValues<FollowUpKind>().Order(), all.Select(s => s.Kind).Distinct().Order());

        foreach (var (kind, off) in switches)
        {
            Same(all.Where(s => s.Kind != kind), Evaluate(request with { Settings = off(request.Settings) }));
        }
    }

    // ---- feedback (section 4, decision 13) ---------------------------------------------------------------------------

    [Fact]
    public void SA39_done_on_14_Dec_mutes_the_same_quote_until_28_Dec_then_it_comes_back()
    {
        var feedback = new[] { Done(FollowUpKind.QuoteFollowUp, Dec(14), Sq12) };
        var quote = Sq12Fact(lastContact: Dec(14));

        Assert.Empty(Evaluate(Request(Dec(20), quotes: [quote], feedback: feedback)));
        Assert.Empty(Evaluate(Request(Dec(21), quotes: [quote], feedback: feedback)));
        Assert.Empty(Evaluate(Request(Dec(27), quotes: [quote], feedback: feedback), FollowUpKind.QuoteFollowUp));

        Same(
            [
                Signal(K, FollowUpKind.QuoteFollowUp, Sq12, null, Anna, 57, new FollowUpFacts(QuoteId: Sq12, QuoteNo: "SQ-12", QuoteDate: Dec(1), ValidUntil: Dec(31), LastContactOn: Dec(14))),
                Signal(K, FollowUpKind.QuoteExpiring, Sq12, null, Anna, 60, new FollowUpFacts(QuoteId: Sq12, QuoteNo: "SQ-12", ValidUntil: Dec(31))),
            ],
            Evaluate(Request(Dec(28), quotes: [quote], feedback: feedback)));
    }

    [Fact]
    public void Decision_13_done_mutes_only_its_own_kind_and_subject_and_never_halves()
    {
        var feedback = new[] { Done(FollowUpKind.QuoteFollowUp, Dec(12), Sq12), Done(FollowUpKind.QuoteFollowUp, Dec(12), Sq12), Done(FollowUpKind.QuoteFollowUp, Dec(12), Sq12) };
        var other = new QuoteFact(Sq13, "SQ-13", Dec(1), Dec(31), null, null);

        var signals = Evaluate(Request(Dec(13), quotes: [Sq12Fact(), other], feedback: feedback));

        Assert.Equal(55, Assert.Single(signals, s => s.SubjectId == Sq13).Score);
        Assert.DoesNotContain(signals, s => s.SubjectId == Sq12);
    }

    [Fact]
    public void SA40_a_dismissed_rhythm_is_muted_for_90_days_then_returns_with_its_score_halved_once()
    {
        var history = History(orders: TOrderDates());
        var feedback = new[] { Dismissed(FollowUpKind.OrderRhythm, Dec(13)) };

        Assert.Empty(Evaluate(Request(Dec(14), target: T, history: history, feedback: feedback)));
        Assert.Empty(Evaluate(Request(Day(2027, 3, 12), target: T, history: history, feedback: feedback)));

        // 114 days since 19 Nov, late 96 → 30: (45 + 30) >> 1 = 37.
        var signal = Assert.Single(Evaluate(Request(Day(2027, 3, 13), target: T, history: history, feedback: feedback)));
        Assert.Equal(37, signal.Score);
    }

    [Fact]
    public void SA41_three_not_relevants_in_the_window_mute_the_kind_and_two_left_halve_it_twice()
    {
        DateOnly[] orders = [.. TOrderDates(), Day(2027, 11, 1)];
        TargetHistory Upto(DateOnly day) => History(orders: [.. orders.Where(d => d <= day)]);
        var feedback = new[] { Dismissed(FollowUpKind.OrderRhythm, Dec(13)), Dismissed(FollowUpKind.OrderRhythm, Day(2027, 3, 13)), Dismissed(FollowUpKind.OrderRhythm, Day(2027, 6, 11)) };

        foreach (var day in new[] { Day(2027, 6, 11), Day(2027, 9, 9), Day(2027, 9, 10), Day(2027, 12, 1), Day(2027, 12, 12) })
        {
            Assert.Empty(Evaluate(Request(day, target: T, history: Upto(day), feedback: Window(feedback, day))));
        }

        // On 13 Dec 2027 the dismissal of 13 Dec 2026 is outside the window (asOf − 365 < d): two left, >> 2.
        Assert.Equal(2, Window(feedback, Day(2027, 12, 13)).Length);
        Same(
            [Signal(T, FollowUpKind.OrderRhythm, null, null, Anna, 17, new FollowUpFacts(LastOrderOn: Day(2027, 11, 1), UsualIntervalDays: 9, Basis: RhythmBasis.Orders))],
            Evaluate(Request(Day(2027, 12, 13), target: T, history: Upto(Day(2027, 12, 13)), feedback: Window(feedback, Day(2027, 12, 13)))));
    }

    /// <summary>The request carries the closes "in the 365 days up to asOf" (spec, the rule's request): asOf − 365 &lt; d ≤ asOf.</summary>
    private static FeedbackFact[] Window(FeedbackFact[] feedback, DateOnly asOf) => [.. feedback.Where(f => f.ClosedOn > asOf.AddDays(-365) && f.ClosedOn <= asOf)];

    [Fact]
    public void Decision_13_halving_counts_only_not_relevants_of_the_same_kind()
    {
        var feedback = new[] { Dismissed(FollowUpKind.OrderRhythm, Dec(1)) };

        var signals = Evaluate(Request(Dec(13), quotes: [Sq12Fact()], feedback: feedback));

        Assert.Equal(55, Assert.Single(signals).Score);
    }

    [Fact]
    public void Decision_13_with_dismissDays_0_a_dismissed_subject_returns_the_same_day_halved()
    {
        var settings = Defaults() with { DismissDays = 0 };

        var signal = Assert.Single(Evaluate(Request(Dec(13), target: T, settings: settings, history: History(orders: TOrderDates()), feedback: [Dismissed(FollowUpKind.OrderRhythm, Dec(13))])));

        Assert.Equal(51 >> 1, signal.Score);
    }

    [Fact]
    public void Decision_13_a_dismissal_of_one_quote_mutes_that_quote_and_halves_the_kind_for_the_others()
    {
        var other = new QuoteFact(Sq13, "SQ-13", Dec(1), Dec(31), null, null);

        var signals = Evaluate(Request(Dec(13), quotes: [Sq12Fact(), other], feedback: [Dismissed(FollowUpKind.QuoteFollowUp, Dec(10), Sq12)]));

        Assert.Equal((Sq13, 27), Assert.Single(signals) is var s ? (s.SubjectId!.Value, s.Score) : default);
    }

    // ---- determinism (SA88 at rule level) ----------------------------------------------------------------------------

    [Fact]
    public void SA88_the_same_request_twice_gives_the_same_signals_in_the_same_order()
    {
        var request = Request(Dec(13), key: true, settings: Q4Reminder(keyOnly: false), history: History(orders: TOrderDates(), groups: Sa27Groups()), quotes: [Sq12Fact(), Sq13Fact()], opportunities: [new OpportunityFact(O1, Mart, Dec(1), Nov(1), null)]);

        Assert.Equal(Evaluate(request).Select(SaKit.Line), Evaluate(request).Select(SaKit.Line));
    }
}
