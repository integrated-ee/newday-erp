using NewDay.Kernel;
using NewDay.Localization.EE;
using NewDay.Modules.Crm;
using NewDay.Modules.Orders;
using NewDay.Modules.Payments;
using NewDay.Modules.Sales;
using static NewDay.Modules.SalesAssistant.Tests.RuleKit;
using static NewDay.Modules.SalesAssistant.Tests.SaKit;

namespace NewDay.Modules.SalesAssistant.Tests;

/// <summary>
/// docs/specs/sales-assistant.md sections 3 and 4 on the books: the facts the module gathers from CRM, Orders, Sales and
/// Payments (decisions 5, 6, 8, 9, 10, 14), read through <c>follow-up.preview</c> ("<c>follow-up.preview</c> and the
/// scheduled input give the same signals", SA91). Each test builds its givens with commands.
/// </summary>
public sealed class SignalGatheringTests
{
    private static FollowUpFacts Sq12Facts(DateOnly? lastContact = null) => new(QuoteId: Sq12, QuoteNo: "SQ-12", QuoteDate: Dec(1), ValidUntil: Dec(31), LastContactOn: lastContact);

    // ---- quotes ------------------------------------------------------------------------------------------------------

    [Fact]
    public void SA14_an_issued_quote_of_12_days_with_no_contact_is_a_quote_follow_up_55_for_Anna()
    {
        var w = SaWorld.Create();
        Assert.Equal("SQ-12", w.Sq12());

        Same([Signal(K, FollowUpKind.QuoteFollowUp, Sq12, null, Anna, 55, Sq12Facts())], w.Signals(Dec(13), K, FollowUpKind.QuoteFollowUp));
        Assert.DoesNotContain(w.Preview(Dec(13)).Signals, s => s.Signal.Target.Id == K && s.Signal.Kind != FollowUpKind.QuoteFollowUp);
    }

    [Fact]
    public void SA15_a_call_with_a_person_of_Ks_company_contact_restarts_the_count()
    {
        var w = SaWorld.Create();
        w.Sq12();
        w.Interaction(InteractionKind.Call, Utc(Dec(8), 10), MariKask);

        Assert.Empty(w.Signals(Dec(13), K, FollowUpKind.QuoteFollowUp));
        Same([Signal(K, FollowUpKind.QuoteFollowUp, Sq12, null, Anna, 50, Sq12Facts(Dec(8)))], w.Signals(Dec(15), K, FollowUpKind.QuoteFollowUp));
    }

    [Fact]
    public void Decision_10_the_interaction_date_is_occurredAt_in_the_companys_zone()
    {
        // 7 Dec 23:30 UTC is 8 Dec 01:30 in Tallinn.
        var w = SaWorld.Create();
        w.Sq12();
        w.Interaction(InteractionKind.Call, Utc(Dec(7), 23, 30), KaskContact);

        Same([Signal(K, FollowUpKind.QuoteFollowUp, Sq12, null, Anna, 50, Sq12Facts(Dec(8)))], w.Signals(Dec(15), K, FollowUpKind.QuoteFollowUp));
    }

    [Fact]
    public void Decision_10_tasks_contacts_of_other_customers_and_contacts_before_the_quote_date_are_not_contact_since()
    {
        var w = SaWorld.Create();
        w.Sq12();
        w.Interaction(InteractionKind.Task, Utc(Dec(12), 10), MariKask, subject: "Prepare");
        w.Interaction(InteractionKind.Call, Utc(Dec(12), 10), TammContact);
        w.Interaction(InteractionKind.Meeting, Utc(Nov(25), 10), KaskContact);

        Same([Signal(K, FollowUpKind.QuoteFollowUp, Sq12, null, Anna, 55, Sq12Facts())], w.Signals(Dec(13), K, FollowUpKind.QuoteFollowUp));
    }

    [Fact]
    public void Decision_10_a_link_made_after_the_interaction_applies_when_evaluating()
    {
        var w = SaWorld.Create();
        w.Sq12();
        var newContact = Id();
        w.Run(new CreateContact(Id(), newContact, ContactKind.Company, "Kask Ehitus"));
        w.Interaction(InteractionKind.Email, Utc(Dec(9), 10), newContact);
        Assert.Equal(55, Assert.Single(w.Signals(Dec(13), K, FollowUpKind.QuoteFollowUp)).Score);

        w.Run(new LinkContactParty(Id(), newContact, CrmPartyKinds.Customer, K));

        Assert.Empty(w.Signals(Dec(13), K, FollowUpKind.QuoteFollowUp));
        Assert.Equal(Dec(9), Assert.Single(w.Signals(Dec(16), K, FollowUpKind.QuoteFollowUp)).Facts.LastContactOn);
    }

    public static TheoryData<string> ClosedQuotes() => ["accepted", "declined", "expired", "draft", "valid until 12 Dec"];

    [Theory]
    [MemberData(nameof(ClosedQuotes))]
    public void SA16_an_accepted_declined_expired_draft_or_lapsed_quote_gives_no_quote_signal(string @case)
    {
        var w = SaWorld.Create();
        switch (@case)
        {
            case "accepted":
                w.Sq12();
                w.Run(new AcceptSalesQuote(Id(), Sq12, Dec(5)));
                break;
            case "declined":
                w.Sq12();
                w.Run(new DeclineSalesQuote(Id(), Sq12, Dec(5)));
                break;
            case "expired":
                w.Quote(Sq12, K, Dec(1), Dec(12), KaskContact);
                w.Run(new ExpireSalesQuote(Id(), Sq12, Dec(13)));
                break;
            case "draft":
                w.Run(new CreateSalesQuote(Id(), Sq12, K, Dec(1), Dec(31), [SaWorld.Line(1000m)], ContactId: KaskContact));
                break;
            default:
                w.Quote(Sq12, K, Dec(1), Dec(12), KaskContact);
                break;
        }

        Assert.DoesNotContain(w.Preview(Dec(13)).Signals, s => s.Signal.SubjectId == Sq12);
    }

    [Fact]
    public void SA17_a_quote_valid_two_more_days_is_quote_expiring_61_and_gone_on_16_Dec()
    {
        var w = SaWorld.Create();
        Assert.Equal("SQ-12", w.Sq13());

        Same(
            [Signal(K, FollowUpKind.QuoteExpiring, Sq13, null, Anna, 61, new FollowUpFacts(QuoteId: Sq13, QuoteNo: "SQ-12", ValidUntil: Dec(15)))],
            [.. w.Preview(Dec(13)).Signals.Select(s => s.Signal).Where(s => s.SubjectId == Sq13)]);
        Assert.DoesNotContain(w.Preview(Dec(16)).Signals, s => s.Signal.SubjectId == Sq13);
    }

    [Fact]
    public void Decision_3_a_quote_of_an_opportunity_is_on_the_opportunity_owners_list()
    {
        var w = SaWorld.Create();
        w.Opportunity(O1, O1Name, KaskContact, Mart, Day(2027, 3, 1), Utc(Dec(10), 9));
        w.Quote(Sq12, K, Dec(1), Dec(31), KaskContact, O1);

        Assert.Equal(Mart, Assert.Single(w.Signals(Dec(13), K, FollowUpKind.QuoteFollowUp)).OwnerId);
    }

    [Fact]
    public void Decision_9_a_quote_is_sent_on_the_issued_revisions_quote_date()
    {
        // A quote dated 1 Dec but issued (committed) on 12 Dec counts from 1 Dec: 12 days, late 5.
        var w = SaWorld.Create(start: Utc(Dec(12), 9));
        w.Sq12();

        Assert.Equal((Dec(1), 55), Assert.Single(w.Signals(Dec(13), K, FollowUpKind.QuoteFollowUp)) is var s ? (s.Facts.QuoteDate!.Value, s.Score) : default);
    }

    // ---- opportunities -----------------------------------------------------------------------------------------------

    [Fact]
    public void SA18_an_overdue_opportunity_on_contact_Kask_is_on_K_and_on_Marts_list_52()
    {
        var w = SaWorld.Create();
        w.O1();

        Same(
            [Signal(K, FollowUpKind.OpportunityOverdue, O1, null, Mart, 52, new FollowUpFacts(OpportunityId: O1, ExpectedCloseDate: Dec(1)))],
            w.Signals(Dec(13), K, FollowUpKind.OpportunityOverdue));
    }

    [Fact]
    public void SA18_an_opportunity_on_a_person_of_a_company_contact_is_about_the_companys_customer_and_a_won_one_is_not_open()
    {
        var w = SaWorld.Create();
        w.Opportunity(O1, O1Name, MariKask, Mart, Dec(1), Utc(Dec(10), 9));

        Assert.Equal(K, Assert.Single(w.Signals(Dec(13), K, FollowUpKind.OpportunityOverdue)).Target.Id);

        w.Run(new WinOpportunity(Id(), O1, Dec(12)));
        Assert.Empty(w.Signals(Dec(13), K, FollowUpKind.OpportunityOverdue));
    }

    [Fact]
    public void SA19_an_idle_opportunity_of_a_prospect_is_about_the_contact_created_on_its_commit_day_39()
    {
        var w = SaWorld.Create();
        w.O2();

        Same(
            [Signal(UusEhitus, FollowUpKind.OpportunityIdle, O2, null, Mart, 39, new FollowUpFacts(OpportunityId: O2, CreatedOn: Nov(20), LastContactOn: null), TargetKind.Contact)],
            [.. w.Preview(Dec(13)).Signals.Select(s => s.Signal).Where(s => s.SubjectId == O2)]);
    }

    [Fact]
    public void Decision_9_the_creation_commit_instant_becomes_a_date_in_the_companys_zone()
    {
        // 19 Nov 22:30 UTC is 20 Nov 00:30 in Tallinn.
        var w = SaWorld.Create();
        w.Opportunity(O2, O2Name, UusEhitus, Mart, Day(2027, 1, 31), Utc(Nov(19), 22, 30));

        var signal = Assert.Single(w.Preview(Dec(13)).Signals, s => s.Signal.SubjectId == O2).Signal;
        Assert.Equal((Nov(20), 39), (signal.Facts.CreatedOn!.Value, signal.Score));
    }

    [Fact]
    public void SA20_a_meeting_logged_on_O2_alone_means_it_is_not_idle()
    {
        var w = SaWorld.Create();
        w.O2();
        w.Interaction(InteractionKind.Meeting, Utc(Dec(10), 9), opportunity: O2);

        Assert.DoesNotContain(w.Preview(Dec(13)).Signals, s => s.Signal.SubjectId == O2 && s.Signal.Kind == FollowUpKind.OpportunityIdle);
    }

    [Fact]
    public void Decision_10_a_prospect_linked_to_a_customer_later_moves_the_opportunity_to_that_customer()
    {
        var w = SaWorld.Create();
        w.O2();
        w.Run(new LinkContactParty(Id(), UusEhitus, CrmPartyKinds.Customer, L));

        var signal = Assert.Single(w.Preview(Dec(13)).Signals, s => s.Signal.SubjectId == O2).Signal;
        Assert.Equal((new FollowUpTarget(TargetKind.Customer, L), (string?)Mart), (signal.Target, signal.OwnerId));
    }

    // ---- order rhythm ------------------------------------------------------------------------------------------------

    private static FollowUpFacts TRhythm(RhythmBasis basis = RhythmBasis.Orders) => new(LastOrderOn: Nov(19), UsualIntervalDays: 9, Basis: basis);

    [Fact]
    public void SA21_Ts_sales_orders_give_order_rhythm_51_on_13_Dec_and_nothing_on_6_Dec()
    {
        var w = SaWorld.Create();
        w.TOrders();

        Same([Signal(T, FollowUpKind.OrderRhythm, null, null, Anna, 51, TRhythm())], w.Signals(Dec(13), T, FollowUpKind.OrderRhythm));
        Assert.Empty(w.Signals(Dec(6), T, FollowUpKind.OrderRhythm));
    }

    [Fact]
    public void Decision_6_a_cancelled_order_is_not_a_date()
    {
        var w = SaWorld.Create();
        w.TOrders();
        var cancelled = w.Order(T, Dec(1));
        w.Run(new CancelSalesOrder(Id(), cancelled));

        Same([Signal(T, FollowUpKind.OrderRhythm, null, null, Anna, 51, TRhythm())], w.Signals(Dec(13), T, FollowUpKind.OrderRhythm));
    }

    [Fact]
    public void SA22_three_orders_in_the_year_give_no_rhythm_and_no_error()
    {
        var w = SaWorld.Create();
        w.Order(L, Oct(8));
        w.Order(L, Oct(17));
        w.Order(L, Oct(26));

        var preview = w.Preview(Dec(13));

        Assert.DoesNotContain(preview.Signals, s => s.Signal.Target.Id == L);
    }

    [Fact]
    public void SA22_orders_a_year_earlier_give_no_rhythm()
    {
        var w = SaWorld.Create();
        foreach (var date in TOrderDates())
        {
            w.Order(T, date.AddYears(-1));
        }

        Assert.Empty(w.Signals(Dec(13), T, FollowUpKind.OrderRhythm));
    }

    private static void SInvoices(SaWorld w)
    {
        foreach (var date in new[] { Day(2026, 6, 3), Day(2026, 7, 3), Day(2026, 8, 2), Day(2026, 9, 1), Day(2026, 10, 1) })
        {
            w.Invoice(S, date, 100m);
        }
    }

    [Fact]
    public void SA23_a_customer_without_orders_takes_its_rhythm_from_its_invoices_58_for_Mart()
    {
        var w = SaWorld.Create();
        SInvoices(w);

        Same(
            [Signal(S, FollowUpKind.OrderRhythm, null, null, Mart, 58, new FollowUpFacts(LastOrderOn: Oct(1), UsualIntervalDays: 30, Basis: RhythmBasis.Invoices))],
            w.Signals(Dec(13), S, FollowUpKind.OrderRhythm));
    }

    [Fact]
    public void SA24_basis_invoices_reads_invoice_dates_only_and_a_credit_memo_is_not_a_date()
    {
        var w = SaWorld.Create();
        w.TOrders();
        var invoices = TOrderDates().Select(d => w.Invoice(T, d, 100m)).ToArray();
        w.Run(new PostSalesCreditMemo(Id(), invoices[^1], Dec(10), Reason: "Returned"));
        w.Order(T, Dec(1));
        var settings = Defaults() with { RhythmBasis = RhythmBasis.Invoices };

        Same([Signal(T, FollowUpKind.OrderRhythm, null, null, Anna, 51, TRhythm(RhythmBasis.Invoices))], w.Signals(Dec(13), T, FollowUpKind.OrderRhythm, settings));
    }

    // ---- turnover and product groups ---------------------------------------------------------------------------------

    [Fact]
    public void SA25_turnover_is_invoices_minus_credit_memos_by_quarter_a_40_percent_drop_is_45()
    {
        var w = SaWorld.Create();
        w.Invoice(K, Day(2025, 8, 14), 10_000.00m);
        w.Invoice(K, Day(2026, 8, 14), 7_000.00m);
        w.Run(new PostStandaloneSalesCreditMemo(Id(), K, Day(2026, 9, 10), "EXT-1", [SaWorld.Line(1_000.00m)]));

        Same(
            [Signal(K, FollowUpKind.TurnoverDrop, null, null, Anna, 45, new FollowUpFacts(QuarterStart: Day(2026, 7, 1), NetNow: 6000.00m, NetYearBefore: 10000.00m, DropPercent: 40.0m))],
            w.Signals(Dec(13), K, FollowUpKind.TurnoverDrop));
    }

    [Fact]
    public void Decision_8_a_credit_memo_counts_in_its_own_posting_quarter_and_a_partial_one_by_its_lines()
    {
        // Q3 2026: invoice 7 × 1 000; a partial credit memo of 1 unit posted 2 Oct counts in Q4, so Q3 is 7 000 (30 %).
        var w = SaWorld.Create();
        w.Invoice(K, Day(2025, 8, 14), 10_000.00m);
        var no = w.Run(new PostSalesInvoice(Id(), K, Day(2026, 8, 14), [new SalesLine("Work", 7m, 1_000m, Services, EstonianTaxCategories.Standard)], DueDate: FarDue)).Numbers.First(n => n.Series == "SI").Value;
        w.Run(new PostSalesCreditMemo(Id(), no, Day(2026, 10, 2), Reason: "One unit", Lines: [new SalesCreditMemoLine(1, 1m)]));

        var signal = Assert.Single(w.Signals(Dec(13), K, FollowUpKind.TurnoverDrop));
        Assert.Equal((7000.00m, 30.0m, 35), (signal.Facts.NetNow!.Value, signal.Facts.DropPercent!.Value, signal.Score));

        // In Q3 the credit memo of 2 units brings the quarter to 5 000 (50 %).
        w.Run(new PostSalesCreditMemo(Id(), no, Day(2026, 9, 30), Reason: "Two units", Lines: [new SalesCreditMemoLine(1, 2m)]));
        Assert.Equal(5000.00m, Assert.Single(w.Signals(Dec(13), K, FollowUpKind.TurnoverDrop)).Facts.NetNow);
    }

    [Fact]
    public void SA26_a_25_percent_drop_gives_no_turnover_drop()
    {
        var w = SaWorld.Create();
        w.Invoice(K, Day(2025, 8, 14), 10_000.00m);
        w.Invoice(K, Day(2026, 8, 14), 7_500.00m);

        Assert.Empty(w.Signals(Dec(13), K, FollowUpKind.TurnoverDrop));
        Assert.Empty(w.Signals(Dec(13), K, FollowUpKind.TurnoverDrop, Defaults() with { TurnoverDropPercent = 26 }));
        Assert.Single(w.Signals(Dec(13), K, FollowUpKind.TurnoverDrop, Defaults() with { TurnoverDropPercent = 25 }));
    }

    [Fact]
    public void SA27_a_product_posting_group_bought_in_3_of_4_quarters_and_not_in_the_last_is_product_group_lost()
    {
        // The EE pack's groups are SERVICES and GOODS; the spec's SERVICE stands for the first.
        var w = SaWorld.Create();
        foreach (var date in new[] { Day(2025, 8, 10), Day(2025, 11, 10), Day(2026, 3, 20) })
        {
            w.Invoice(K, date, 500m, Services);
        }

        foreach (var date in new[] { Day(2025, 8, 11), Day(2025, 11, 11), Day(2026, 2, 11), Day(2026, 5, 11), Day(2026, 8, 11) })
        {
            w.Invoice(K, date, 1_000m, Goods);
        }

        Same(
            [Signal(K, FollowUpKind.ProductGroupLost, null, Services, Anna, 25, new FollowUpFacts(ProductGroup: Services, LastInvoicedOn: Day(2026, 3, 20)))],
            w.Signals(Dec(13), K, FollowUpKind.ProductGroupLost));
    }

    // ---- key customers -----------------------------------------------------------------------------------------------

    [Fact]
    public void SA28_SA29_a_key_customer_with_its_last_meeting_on_1_Sep_and_a_later_call_is_90_with_the_meeting_date()
    {
        var w = SaWorld.Create();
        w.Run(new SetSalesAccount(Id(), K, Key: true), JuhanCtx);
        Same([Signal(K, FollowUpKind.KeyCustomerNoMeeting, null, null, Anna, 90, new FollowUpFacts(LastContactOn: null))], w.Signals(Dec(13), K, FollowUpKind.KeyCustomerNoMeeting));

        w.Interaction(InteractionKind.Meeting, Utc(Day(2026, 9, 1), 9), MariKask, subject: "Review");
        w.Interaction(InteractionKind.Call, Utc(Dec(10), 9), MariKask);

        Same([Signal(K, FollowUpKind.KeyCustomerNoMeeting, null, null, Anna, 90, new FollowUpFacts(LastContactOn: Day(2026, 9, 1)))], w.Signals(Dec(13), K, FollowUpKind.KeyCustomerNoMeeting));
    }

    [Fact]
    public void SA30_keyCustomerTopN_1_makes_the_customer_with_the_highest_net_of_the_four_quarters_key()
    {
        var w = SaWorld.Create();
        w.Invoice(T, Day(2026, 2, 10), 5_000m);
        w.Invoice(K, Day(2026, 3, 10), 1_000m);
        w.Invoice(K, Day(2025, 8, 1), 100_000m);
        w.Sq12();
        var settings = Defaults() with { KeyCustomerTopN = 1 };

        Assert.Equal(90, Assert.Single(w.Signals(Dec(13), T, FollowUpKind.KeyCustomerNoMeeting, settings)).Score);
        Assert.Empty(w.Signals(Dec(13), K, FollowUpKind.KeyCustomerNoMeeting, settings));
        Assert.Equal(55, Assert.Single(w.Signals(Dec(13), K, FollowUpKind.QuoteFollowUp, settings)).Score);
    }

    [Fact]
    public void Decision_5_top_N_ties_go_to_the_lower_customer_id_and_a_flag_or_the_top_N_both_make_a_key_customer()
    {
        var w = SaWorld.Create();
        w.Invoice(T, Day(2026, 2, 10), 2_000m);
        w.Invoice(K, Day(2026, 3, 10), 2_000m);
        w.Run(new SetSalesAccount(Id(), S, Key: true), JuhanCtx);
        var settings = Defaults() with { KeyCustomerTopN = 1 };

        var keyTargets = w.Preview(Dec(13), settings: settings).Signals.Where(s => s.Signal.Kind == FollowUpKind.KeyCustomerNoMeeting).Select(s => s.Signal.Target.Id).Order();

        Assert.Equal([K, S], keyTargets);
    }

    [Fact]
    public void Decision_5_a_customer_with_no_turnover_is_never_key_by_top_N()
    {
        var w = SaWorld.Create();
        w.Invoice(T, Day(2026, 2, 10), 2_000m);

        var keyTargets = w.Preview(Dec(13), settings: Defaults() with { KeyCustomerTopN = 3 }).Signals.Where(s => s.Signal.Kind == FollowUpKind.KeyCustomerNoMeeting).Select(s => s.Signal.Target.Id);

        Assert.Equal([T], keyTargets);
    }

    // ---- seasonal ----------------------------------------------------------------------------------------------------

    [Fact]
    public void SA31_SA32_seasonal_reminders_reach_key_customers_or_every_customer_with_an_owner()
    {
        var w = SaWorld.Create();
        w.Run(new SetSalesAccount(Id(), K, Key: true), JuhanCtx);
        w.Interaction(InteractionKind.Meeting, Utc(Dec(1), 9), MariKask);
        var reminder = new SeasonalReminder("Q4", "Plan next year's meetings", 1, 1, 21, true);
        var keyOnly = Defaults() with { Seasonal = [reminder] };
        var everyone = Defaults() with { Seasonal = [reminder with { KeyCustomersOnly = false }] };

        string[] Seasonal(DateOnly day, FollowUpSettings settings) =>
            [.. w.Preview(day, settings: settings).Signals.Select(s => s.Signal).Where(s => s.Kind == FollowUpKind.Seasonal).Select(s => $"{s.Target.Id:D} {s.SubjectKey} {s.Score}").Order(StringComparer.Ordinal)];

        Assert.Empty(Seasonal(Dec(10), keyOnly));
        Assert.Equal([$"{K:D} Q4:2027 40"], Seasonal(Dec(11), keyOnly));
        Assert.Equal([$"{K:D} Q4:2027 42"], Seasonal(Dec(13), keyOnly));
        Assert.Equal([$"{K:D} Q4:2027 42", $"{T:D} Q4:2027 22", $"{S:D} Q4:2027 22"], Seasonal(Dec(13), everyone));
    }

    // ---- switches, blocked, overdue ----------------------------------------------------------------------------------

    [Fact]
    public void SA33_a_kind_switched_off_leaves_the_others_unchanged()
    {
        var w = SaWorld.Create().Sa43Givens();

        var all = w.SignalLines(Dec(13));
        var withoutRhythm = w.SignalLines(Dec(13), Defaults() with { OrderRhythm = false });

        Assert.Equal(2, all.Length);
        Assert.Equal(all.Where(l => !l.Contains(" order-rhythm ", StringComparison.Ordinal)).Order(StringComparer.Ordinal), withoutRhythm.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void SA34_a_blocked_customer_gets_no_signals()
    {
        var w = SaWorld.Create().Sa43Givens();
        w.Run(new UpdateCustomer(Id(), K, Blocked: true));

        var preview = w.Preview(Dec(13));

        Assert.DoesNotContain(preview.Signals, s => s.Signal.Target.Id == K);
        Assert.Contains(preview.Signals, s => s.Signal.Target.Id == T);
    }

    private static string OverdueInvoice(SaWorld w, DateOnly due, decimal remaining)
    {
        // 1 000.00 net + 24 % VAT = 1 240.00 gross; pay all but the remaining amount.
        var no = w.Invoice(K, Day(2026, 10, 20), 1_000.00m, due: due);
        if (remaining < 1_240.00m)
        {
            var paid = 1_240.00m - remaining;
            w.Run(new RecordReceivedPayment(Id(), K, Dec(1), EstonianAccounts.Bank, paid, Applications: [new PaymentApplication(no, paid)]));
        }

        return no;
    }

    [Fact]
    public void SA36_an_open_item_23_days_overdue_suppresses_every_signal_of_the_customer()
    {
        var w = SaWorld.Create();
        w.Sq12();
        OverdueInvoice(w, Nov(20), 100.00m);

        Assert.DoesNotContain(w.Preview(Dec(13)).Signals, s => s.Signal.Target.Id == K);
    }

    public static TheoryData<int, decimal, bool> OverdueCases() => new()
    {
        { 30, 100.00m, false },  // SA37: 13 days
        { 20, 0.00m, false },    // SA37: fully paid
        { 28, 100.00m, true },   // 15 days: at least overdueSuppressDays
        { 29, 100.00m, false },  // 14 days
    };

    [Theory]
    [MemberData(nameof(OverdueCases))]
    public void SA37_only_an_open_item_with_a_remaining_amount_due_at_least_15_days_before_suppresses(int dueDay, decimal remaining, bool suppressed)
    {
        var w = SaWorld.Create();
        w.Sq12();
        OverdueInvoice(w, Nov(dueDay), remaining);

        var signals = w.Signals(Dec(13), K, FollowUpKind.QuoteFollowUp);

        Assert.Equal(suppressed ? 0 : 1, signals.Length);
    }

    [Fact]
    public void SA37_overdueSuppressDays_tunes_the_suppressor()
    {
        var w = SaWorld.Create();
        w.Sq12();
        OverdueInvoice(w, Nov(20), 100.00m);

        Assert.Single(w.Signals(Dec(13), K, FollowUpKind.QuoteFollowUp, Defaults() with { OverdueSuppressDays = 24 }));
        Assert.Empty(w.Signals(Dec(13), K, FollowUpKind.QuoteFollowUp, Defaults() with { OverdueSuppressDays = 23 }));
    }

    [Fact]
    public void SA38_the_prospects_opportunity_is_unaffected_by_Ks_overdue_invoice()
    {
        var w = SaWorld.Create();
        w.Sq12();
        w.O2();
        OverdueInvoice(w, Nov(20), 100.00m);

        var preview = w.Preview(Dec(13));

        Assert.DoesNotContain(preview.Signals, s => s.Signal.Target.Id == K);
        Assert.Equal(39, Assert.Single(preview.Signals, s => s.Signal.SubjectId == O2).Signal.Score);
    }

    // ---- preview and settings ----------------------------------------------------------------------------------------

    [Fact]
    public void SA81_while_the_feature_is_off_preview_with_unsaved_settings_gives_their_signals()
    {
        var w = SaWorld.Create(enabled: false).Sa43Givens();

        var preview = w.Preview(Dec(13), person: Eva, settings: Defaults() with { QuoteFollowUpDays = 14, Enabled = false });

        Assert.Equal([$"{T:D} {Name(FollowUpKind.OrderRhythm)} 51"], preview.Signals.Select(s => $"{s.Signal.Target.Id:D} {Name(s.Signal.Kind)} {s.Signal.Score}"));
        Assert.Equal(2, w.Preview(Dec(13), person: Eva).Signals.Count);
        Assert.Empty(Log<FollowUpOpened>(w.Kernel));
    }

    [Fact]
    public async Task Preview_asOf_defaults_to_the_reads_today()
    {
        var w = SaWorld.Create().Sa43Givens();

        var preview = await FollowUpReads.PreviewAsync(w.Scope(Dec(15), Juhan), SaWorld.Reader(Juhan, true), new FollowUpPreviewRequest(null, null), Ct);

        Assert.Equal(Dec(15), preview.AsOf);
        Assert.Equal(57, Assert.Single(preview.Signals, s => s.Signal.Kind == FollowUpKind.QuoteFollowUp).Signal.Score);
    }
}
