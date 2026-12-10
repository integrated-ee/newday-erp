using System.Text.Json;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using static NewDay.Modules.Orders.Tests.OrdersTestData;
using static NewDay.Modules.Orders.Tests.PolicyFacts.OrderFactsKit;
using static NewDay.Modules.Orders.Tests.SalesOrdersTestData;

namespace NewDay.Modules.Orders.Tests.PolicyFacts;

/// <summary>
/// Spec docs/specs/policy-order-totals.md (#566) sections 1–4 on the Orders module: saving rules over order facts
/// (POT1–POT3), purchase orders (POT9–POT19), change, issue and sales (POT20–POT29), and approving (POT30–POT37). Every
/// plan goes through <see cref="OrderFactsKit.Submit"/>: simulated first, writing nothing, with the same decision and
/// steps as the execution (POT57).
/// </summary>
public sealed class OrderFactsTests
{
    private static string PoNo(int n) => "PO-" + n.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static PurchaseOrderState? PoState(InMemoryKernel kernel, string no) => kernel.State<PurchaseOrderState>(OrderStreams.PurchaseOrder(Company, no));

    /// <summary>A purchase order made by the default person (no agent rule applies), with its number.</summary>
    private static string GivenPo(InMemoryKernel kernel, CreatePurchaseOrder order) => No(Run(kernel, order));

    // ==== 1. Saving rules ===================================================================================================

    [Fact]
    public void POT1_rules_over_order_facts_are_saved()
    {
        // [SCENARIO] POT1
        var kernel = GOrd();
        PolicyRule[] rules =
        [
            PoBig,
            Rule("pc-grow", ActorKind.Person, ChangePurchase, AutonomyLevel.ApprovalRequired, "derived.netTotalBase > 10000.0 && derived.netTotalChange > 0.0"),
            Rule("po-unknown", ActorKind.Agent, CreatePurchase, AutonomyLevel.ApprovalRequired, "derived.netTotalBase == null || derived.netTotalBase > 10000.0"),
            Rule("so-usd", ActorKind.Agent, ReleaseSales, AutonomyLevel.ApprovalRequired, "derived.currency == 'USD' && derived.netTotal > 5000.0"),
        ];

        foreach (var rule in rules)
        {
            var result = kernel.Execute(Ann, CommandPlan.Of(new UpdatePolicy(Id(), [rule])));
            Assert.True(result.Committed && result.Succeeded, $"{rule.Code}: {Json(result.Errors)}");
        }
    }

    [Theory]
    [InlineData(CreatePurchase, "derived.netTotl > 1.0")] // an unknown fact
    [InlineData(CreatePurchase, "derived.currency > 1.0")] // a string fact compared with a number
    [InlineData(CreatePurchase, "derived.netTotal")] // not a bool
    [InlineData(CreatePurchase, "derived.previousNetTotal > 1.0")] // a change fact on a create
    [InlineData(IssuePurchase, "derived.netTotalChange > 1.0")] // a change fact on an issue
    [InlineData("purchase.cancel-order", "derived.netTotal > 1.0")] // cancel carries no facts (decision 10)
    [InlineData("sales.close-order", "derived.netTotal > 1.0")] // close carries no facts
    public void POT2_a_condition_on_an_unknown_or_mistyped_fact_is_condition_invalid_and_nothing_is_saved(string command, string condition)
    {
        // [SCENARIO] POT2
        var kernel = GOrd();
        var before = Footprint(kernel);

        var result = kernel.Execute(Ann, CommandPlan.Of(new UpdatePolicy(Id(), [Rule("bad", ActorKind.Agent, command, AutonomyLevel.ApprovalRequired, condition)])));

        Assert.False(result.Committed);
        var error = Assert.Single(result.Errors);
        Assert.Equal((ConditionInvalid, "rules[0].condition"), (error.Code, error.Field));
        Assert.Equal(before, Footprint(kernel));
        Assert.Null(kernel.State<PolicyState>(Policies.Record(Company)));
    }

    [Theory]
    [InlineData(CreatePurchase)]
    [InlineData(ChangePurchase)]
    [InlineData(IssuePurchase)]
    [InlineData(CreateSales)]
    [InlineData(ChangeSales)]
    [InlineData(ReleaseSales)]
    public void POT2_each_of_the_six_commands_accepts_the_order_total_facts(string command)
    {
        // [SCENARIO] Decision 10: OrderTotalFacts' four members on all six commands.
        var kernel = GOrd();

        var result = kernel.Execute(Ann, CommandPlan.Of(new UpdatePolicy(Id(), [Rule("ok", ActorKind.Agent, command, AutonomyLevel.ApprovalRequired, "derived.netTotal > 1.0 && derived.currency == 'EUR' && (derived.netTotalBase == null || derived.netTotalBase > 1.0) && derived.baseCurrency == 'EUR'")])));

        Assert.True(result.Committed, Json(result.Errors));
    }

    [Theory]
    [InlineData(ChangePurchase)]
    [InlineData(ChangeSales)]
    public void POT2_the_change_commands_accept_the_change_facts(string command)
    {
        // [SCENARIO] Decision 10: OrderChangeFacts on the two change commands.
        var kernel = GOrd();

        var result = kernel.Execute(Ann, CommandPlan.Of(new UpdatePolicy(Id(), [Rule("ok", ActorKind.Agent, command, AutonomyLevel.ApprovalRequired, "derived.previousNetTotal > 1.0 && derived.previousCurrency == 'EUR' && derived.netTotalChange > 0.0")])));

        Assert.True(result.Committed, Json(result.Errors));
    }

    [Fact]
    public void POT3_a_derived_condition_on_a_pattern_is_condition_needs_command()
    {
        // [SCENARIO] POT3
        var kernel = GOrd();

        var result = kernel.Execute(Ann, CommandPlan.Of(new UpdatePolicy(Id(), [Rule("pat", ActorKind.Agent, "purchase.*", AutonomyLevel.ApprovalRequired, "derived.netTotal > 1.0")])));

        Assert.False(result.Committed);
        var error = Assert.Single(result.Errors);
        Assert.Equal((ConditionNeedsCommand, "rules[0].condition"), (error.Code, error.Field));
    }

    // ==== 2. Purchase orders ================================================================================================

    [Fact]
    public void POT9_a_refused_order_has_no_facts_so_po_big_is_not_a_candidate()
    {
        // [SCENARIO] POT9
        var kernel = GOrd([PoBig]);

        var error = Refused(kernel, Bot, Po(PoLine("X", 1m, 1m), PoLine(W, 1000m, 12.50m)));
        var result = kernel.Simulate(Bot, CommandPlan.Of(Po(PoLine("X", 1m, 1m), PoLine(W, 1000m, 12.50m))));

        Assert.Equal("item.not-found", error.Code);
        Assert.Null(result.Policy);
        Assert.DoesNotContain(kernel.Log, e => e.Event is ApprovalRequested);
    }

    [Fact]
    public void POT10_an_order_of_exactly_the_limit_commits()
    {
        // [SCENARIO] POT10
        var kernel = GOrd([PoBig]);

        var result = Commits(kernel, Bot, Po(PoLine(W, 800m, 12.50m)));

        var created = Assert.Single(Emitted<PurchaseOrderCreated>(result));
        Assert.Equal(("PO-1", 10000.00m), (created.No, created.NetTotal));
    }

    [Fact]
    public void POT11_an_order_over_the_limit_waits_for_approval_and_the_approval_stores_its_facts()
    {
        // [SCENARIO] POT11, POT57
        var kernel = GOrd([PoBig]);
        var order = Po(PoLine(W, 800m, 12.51m));

        var (result, approvalId) = Held(kernel, "po-big", Bot, order);

        Assert.Null(result.Policy?.FollowUp);
        var requested = Requested(kernel, approvalId);
        var step = Assert.Single(requested.Steps);
        Assert.Equal((CreatePurchase, order.CommandId), (step.Command, step.Input.GetProperty("commandId").GetGuid()));
        AssertTotals(Assert.Single(StoredFacts(kernel, approvalId)), order.CommandId, CreatePurchase, TotalFacts, "10008 EUR 10008 EUR");
        Assert.Equal(Json(FactsOf(requested)), Json(FactsOf(Approval(kernel, approvalId))));
        Assert.Equal(0L, kernel.LastSequence(Company, OrderSeries));
        Assert.DoesNotContain(kernel.Log, e => e.Event is PurchaseOrderCreated);
    }

    [Fact]
    public void POT11_the_facts_have_exactly_the_four_members_of_order_total_facts()
    {
        // [SCENARIO] Decision 10: OrderTotalFacts is netTotal, currency, netTotalBase, baseCurrency.
        var kernel = GOrd([PoBig]);

        var (_, approvalId) = Held(kernel, "po-big", Bot, Po(PoLine(W, 800m, 12.51m)));

        var entry = Assert.Single(StoredFacts(kernel, approvalId));
        Assert.Equal(["baseCurrency", "currency", "netTotal", "netTotalBase"], entry.Values.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal).ToArray());
    }

    [Fact]
    public void POT12_the_defaulted_price_counts_but_the_stored_step_is_the_order_as_submitted()
    {
        // [SCENARIO] POT12
        var kernel = GOrd([PoBig]);
        var order = Po(PoLine(W, 900m, null));

        var (result, approvalId) = Held(kernel, "po-big", Bot, order);

        var decided = Assert.IsType<CreatePurchaseOrder>(Assert.Single(result.Steps).Command);
        Assert.Equal(12.500000m, Assert.Single(decided.Lines).UnitPrice);
        AssertTotals(Assert.Single(StoredFacts(kernel, approvalId)), order.CommandId, CreatePurchase, TotalFacts, "11250 EUR 11250 EUR");
        var stored = Assert.Single(Requested(kernel, approvalId).Steps).Input.GetProperty("lines")[0];
        Assert.True(!stored.TryGetProperty("unitPrice", out var price) || price.ValueKind == JsonValueKind.Null, $"The stored step must be the order as submitted, without a price: {stored}");
    }

    [Fact]
    public void POT13_a_foreign_currency_order_is_judged_on_its_base_currency_total()
    {
        // [SCENARIO] POT13, POT57
        var kernel = GOrd([PoBig]);
        var first = PoIn(Usd, PoLine(W, 12000m, 1.00m));

        var (_, approvalId) = Held(kernel, "po-big", Bot, first);
        var second = Commits(kernel, Bot, PoIn(Usd, PoLine(W, 11000m, 1.00m)));

        AssertTotals(Assert.Single(StoredFacts(kernel, approvalId)), first.CommandId, CreatePurchase, TotalFacts, "12000 USD 10800 EUR");
        Assert.Equal((Usd, 11000.00m), (Assert.Single(Emitted<PurchaseOrderCreated>(second)).Currency, Assert.Single(Emitted<PurchaseOrderCreated>(second)).NetTotal));
    }

    [Fact]
    public void POT14_without_a_usable_rate_a_base_currency_condition_denies_and_nothing_is_written()
    {
        // [SCENARIO] POT14
        var kernel = GOrdWithoutUsdRate(PoBig);

        var error = Refused(kernel, Bot, PoIn(Usd, PoLine(W, 100m, 1.00m)));

        Assert.Equal((ConditionFailed, "po-big"), (error.Code, error.Rule));
        Assert.Equal(0L, kernel.LastSequence(Company, OrderSeries));
    }

    [Fact]
    public void POT14_the_same_order_with_no_policy_record_commits()
    {
        // [SCENARIO] POT14: a purchase order with explicit prices needs no rate.
        var kernel = GOrdWithoutUsdRate();

        var result = Commits(kernel, Bot, PoIn(Usd, PoLine(W, 100m, 1.00m)));

        Assert.Equal(100.00m, Assert.Single(Emitted<PurchaseOrderCreated>(result)).NetTotal);
    }

    [Fact]
    public void POT14b_a_rule_that_tests_for_null_sends_an_unknown_base_total_to_approval()
    {
        // [SCENARIO] POT14b
        var kernel = GOrdWithoutUsdRate(Rule("po-unknown", ActorKind.Agent, CreatePurchase, AutonomyLevel.ApprovalRequired, "derived.netTotalBase == null || derived.netTotalBase > 10000.0"));
        var order = PoIn(Usd, PoLine(W, 100m, 1.00m));

        var (_, approvalId) = Held(kernel, "po-unknown", Bot, order);

        var entry = Assert.Single(StoredFacts(kernel, approvalId));
        AssertTotals(entry, order.CommandId, CreatePurchase, TotalFacts, "100 USD null EUR");
        Assert.True(entry.Values.TryGetProperty("netTotalBase", out var b) && b.ValueKind == JsonValueKind.Null, "netTotalBase must be stored as null.");
    }

    [Fact]
    public void POT14c_the_base_total_uses_the_rate_on_the_order_date_not_a_later_one()
    {
        // [SCENARIO] POT14c
        var kernel = GOrd([PoBig], [(Nov(1), 0.90m), (Nov(20), 0.95m)]);
        var order = PoIn(Usd, PoLine(W, 11500m, 1.00m));

        var (_, approvalId) = Held(kernel, "po-big", Bot, order);

        AssertTotals(Assert.Single(StoredFacts(kernel, approvalId)), order.CommandId, CreatePurchase, TotalFacts, "11500 USD 10350 EUR");
    }

    [Fact]
    public void POT14c_a_rate_valid_from_the_order_date_itself_applies()
    {
        // [SCENARIO] Decision 5: "the last rate valid on or before the order date".
        var kernel = GOrd([PoBig], [(Nov(1), 0.80m), (Nov(12), 0.90m)]);
        var order = PoIn(Usd, PoLine(W, 11500m, 1.00m));

        var (_, approvalId) = Held(kernel, "po-big", Bot, order);

        AssertTotals(Assert.Single(StoredFacts(kernel, approvalId)), order.CommandId, CreatePurchase, TotalFacts, "11500 USD 10350 EUR");
    }

    [Fact]
    public void POT14c_the_base_total_is_the_converted_total_rounded_half_away_from_zero()
    {
        // [SCENARIO] Decision 5: netTotalBase = Round(netTotal × rate, base decimals), the total converted, not each line.
        // Two lines of 0.05 USD at 0.90: per line 0.045 → 0.05 each (0.10); the total 0.10 × 0.90 = 0.09.
        var kernel = GOrd([Rule("show", ActorKind.Agent, CreatePurchase, AutonomyLevel.ApprovalRequired, "derived.netTotal >= 0.0")]);
        var order = PoIn(Usd, PoLine(W, 1m, 0.05m), PoLine(W, 1m, 0.05m));

        var (_, approvalId) = Held(kernel, "show", Bot, order);

        AssertTotals(Assert.Single(StoredFacts(kernel, approvalId)), order.CommandId, CreatePurchase, TotalFacts, "0.1 USD 0.09 EUR");
    }

    [Fact]
    public void POT15_without_a_facts_rule_the_read_set_is_the_one_without_this_change()
    {
        // [SCENARIO] POT15, [INVARIANT] POT-P2: no record; a record with a payload rule only. The same order (same ids) on
        // both kernels reads the same streams and versions, the policy record's own read aside.
        var none = GOrd();
        var payloadOnly = GOrd([Rule("v2", ActorKind.Agent, CreatePurchase, AutonomyLevel.ApprovalRequired, $"payload.vendorId == '{V2:D}'")]);
        var order = PoIn(Usd, PoLine(W, 20000m, 1.00m));

        var a = Commits(none, Bot, order);
        var b = Commits(payloadOnly, Bot, order);

        Assert.Equal(ReadsWithoutPolicy(Assert.Single(a.Steps)), ReadsWithoutPolicy(Assert.Single(b.Steps)));
        Assert.Equal(Json(a.Steps.Select(s => s.Events)), Json(b.Steps.Select(s => s.Events)));
    }

    [Fact]
    public void POT16_a_facts_rule_for_persons_only_derives_no_facts_for_an_agent()
    {
        // [SCENARIO] POT16
        var none = GOrd();
        var personsOnly = GOrd([Rule("pb", ActorKind.Person, CreatePurchase, AutonomyLevel.ApprovalRequired, "derived.netTotalBase > 10000.0")]);
        var order = Po(PoLine(W, 900m, 12.50m));

        var a = Commits(none, Bot, order);
        var b = Commits(personsOnly, Bot, order);

        Assert.Equal(ReadsWithoutPolicy(Assert.Single(a.Steps)), ReadsWithoutPolicy(Assert.Single(b.Steps)));
    }

    [Fact]
    public void POT17_a_per_currency_condition_holds_the_usd_order_and_not_the_eur_one()
    {
        // [SCENARIO] POT17
        var kernel = GOrd([Rule("usd-big", ActorKind.Agent, CreatePurchase, AutonomyLevel.ApprovalRequired, "derived.currency == 'USD' && derived.netTotal > 5000.0")]);

        Held(kernel, "usd-big", Bot, PoIn(Usd, PoLine(W, 6000m, 1.00m)));
        Commits(kernel, Bot, Po(PoLine(W, 6000m, 1.00m)));
    }

    [Fact]
    public void POT18_a_suggest_only_facts_rule_above_po_big_refuses_and_the_levels_ladder_by_total()
    {
        // [SCENARIO] POT18
        var kernel = GOrd([PoBig]);
        SetPolicy(kernel, PoBig, Rule("po-huge", ActorKind.Agent, CreatePurchase, AutonomyLevel.SuggestOnly, "derived.netTotalBase > 50000.0"));

        var huge = Refused(kernel, Bot, Po(PoLine(W, 60000m, 1.00m)));
        Held(kernel, "po-big", Bot, Po(PoLine(W, 20000m, 1.00m)));
        Commits(kernel, Bot, Po(PoLine(W, 9000m, 1.00m)));

        Assert.Equal((SuggestOnly, "po-huge"), (huge.Code, huge.Rule));
    }

    [Fact]
    public void POT19_the_facts_net_total_rounds_each_line_and_equals_the_events_net_total()
    {
        // [SCENARIO] POT19, [INVARIANT] POT-P1
        var kernel = GOrd([PoBig]);
        var order = Po(PoLine(W, 3m, 0.333333m), PoLine(W, 1m, 10000.00m));

        var (result, approvalId) = Held(kernel, "po-big", Bot, order);

        var created = Assert.Single(StepEvents<PurchaseOrderCreated>(result));
        Assert.Equal(10001.00m, created.NetTotal);
        Assert.Equal([1.00m, 10000.00m], created.Lines.Select(l => l.Amount).ToArray());
        AssertTotals(Assert.Single(StoredFacts(kernel, approvalId)), order.CommandId, CreatePurchase, TotalFacts, "10001 EUR 10001 EUR");
    }

    // ==== 3. Change, issue, sales ===========================================================================================

    [Fact]
    public void POT20_a_change_over_the_limit_that_grows_waits_with_the_change_facts()
    {
        // [SCENARIO] POT20, POT57
        var kernel = GOrd([Pc]);
        var no = GivenPo(kernel, Po(PoLine(W, 720m, 12.50m)));
        var change = Change(no, PoLine(W, 720m, 12.50m, lineNo: 1), PoLine(W, 120m, 12.50m));

        var (_, approvalId) = Held(kernel, "pc", Bot, change);

        var entry = Assert.Single(StoredFacts(kernel, approvalId));
        AssertTotals(entry, change.CommandId, ChangePurchase, ChangeFacts, "10500 EUR 10500 EUR");
        Assert.Equal("9000 EUR 1500", entry.Change);
        Assert.Equal(
            ["baseCurrency", "currency", "netTotal", "netTotalBase", "netTotalChange", "previousCurrency", "previousNetTotal"],
            entry.Values.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(9000.00m, PoState(kernel, no)?.NetTotal);
    }

    [Fact]
    public void POT21_a_change_that_shrinks_commits()
    {
        // [SCENARIO] POT21
        var kernel = GOrd([Pc]);
        var no = GivenPo(kernel, Po(PoLine(W, 960m, 12.50m)));

        var result = Commits(kernel, Bot, Change(no, PoLine(W, 880m, 12.50m, lineNo: 1)));

        Assert.Equal(11000.00m, Assert.Single(Emitted<PurchaseOrderChanged>(result)).NetTotal);
    }

    [Fact]
    public void POT22_a_currency_switch_counts_the_whole_new_total_as_the_change()
    {
        // [SCENARIO] POT22
        var kernel = GOrd([Rule("pc-3000", ActorKind.Agent, ChangePurchase, AutonomyLevel.ApprovalRequired, "derived.netTotalChange > 3000.0")]);
        var no = GivenPo(kernel, Po(PoLine(W, 320m, 12.50m)));
        var change = Change(no, PoLine(W, 320m, 12.50m, lineNo: 1)) with { Currency = Usd };

        var (_, approvalId) = Held(kernel, "pc-3000", Bot, change);

        var entry = Assert.Single(StoredFacts(kernel, approvalId));
        AssertTotals(entry, change.CommandId, ChangePurchase, ChangeFacts, "4000 USD 3600 EUR");
        Assert.Equal("4000 EUR 4000", entry.Change);
    }

    [Fact]
    public void POT22_a_change_of_the_order_date_converts_at_the_new_dates_rate()
    {
        // [SCENARIO] Decision 5: "the change's orderDate when it gives one, otherwise the stored one".
        var kernel = GOrd([Rule("show", ActorKind.Agent, ChangePurchase, AutonomyLevel.ApprovalRequired, "derived.netTotal >= 0.0")], [(Nov(1), 0.90m), (Nov(20), 0.95m)]);
        var no = GivenPo(kernel, PoIn(Usd, PoLine(W, 1000m, 1.00m)));
        var change = Change(no, PoLine(W, 1000m, 1.00m, lineNo: 1)) with { OrderDate = Nov(21) };

        var (_, approvalId) = Held(kernel, "show", Bot, change);

        var entry = Assert.Single(StoredFacts(kernel, approvalId));
        AssertTotals(entry, change.CommandId, ChangePurchase, ChangeFacts, "1000 USD 950 EUR");
        Assert.Equal("1000 USD 0", entry.Change);
    }

    [Fact]
    public void POT23_issuing_reads_the_total_from_the_stored_order()
    {
        // [SCENARIO] POT23
        var kernel = GOrd([Rule("issue-big", ActorKind.Agent, IssuePurchase, AutonomyLevel.ApprovalRequired, "derived.netTotalBase > 10000.0")]);
        var big = GivenPo(kernel, Po(PoLine(W, 960m, 12.50m)));
        var small = GivenPo(kernel, Po(PoLine(W, 720m, 12.50m)));
        var issue = Issue(big);

        var (_, approvalId) = Held(kernel, "issue-big", Bot, issue);
        Commits(kernel, Bot, Issue(small));

        AssertTotals(Assert.Single(StoredFacts(kernel, approvalId)), issue.CommandId, IssuePurchase, TotalFacts, "12000 EUR 12000 EUR");
        Assert.Equal(PurchaseOrderStatus.Issued, PoState(kernel, small)?.Status);
        Assert.NotEqual(PurchaseOrderStatus.Issued, PoState(kernel, big)?.Status);
    }

    [Fact]
    public void POT24_a_sales_order_over_the_limit_waits_and_one_under_commits()
    {
        // [SCENARIO] POT24
        var kernel = GOrd([Rule("so-big", ActorKind.Agent, CreateSales, AutonomyLevel.ApprovalRequired, "derived.netTotalBase > 10000.0")]);
        var big = So(SoLine(W, 8m, 1300.00m));

        var (_, approvalId) = Held(kernel, "so-big", Bot, big);
        Commits(kernel, Bot, So(SoLine(W, 8m, 1250.00m)));

        AssertTotals(Assert.Single(StoredFacts(kernel, approvalId)), big.CommandId, CreateSales, TotalFacts, "10400 EUR 10400 EUR");
    }

    [Fact]
    public void POT25_sales_facts_are_net_of_tax()
    {
        // [SCENARIO] POT25 (24% standard rate: 11,160.00 gross)
        var kernel = GOrd([Rule("so-big", ActorKind.Agent, CreateSales, AutonomyLevel.ApprovalRequired, "derived.netTotalBase > 10000.0")]);

        var result = Commits(kernel, Bot, So(SoLine(W, 1m, 9000.00m, taxCategory: EstonianTaxCategories.Standard)));

        Assert.Equal(9000.00m, Assert.Single(Emitted<SalesOrderCreated>(result)).NetTotal);
    }

    [Fact]
    public void POT26_releasing_reads_the_total_from_the_stored_order()
    {
        // [SCENARIO] POT26
        var kernel = GOrd([Rule("rel-big", ActorKind.Agent, ReleaseSales, AutonomyLevel.ApprovalRequired, "derived.netTotalBase > 10000.0")]);
        var no = No(Run(kernel, So(SoLine(W, 8m, 1300.00m))));
        var release = Release(no);

        var (_, approvalId) = Held(kernel, "rel-big", Bot, release);

        AssertTotals(Assert.Single(StoredFacts(kernel, approvalId)), release.CommandId, ReleaseSales, TotalFacts, "10400 EUR 10400 EUR");
    }

    [Fact]
    public void POT26_a_sales_change_carries_the_change_facts()
    {
        // [SCENARIO] Decision 10 on sales.change-order (POT20's shape on sales).
        var kernel = GOrd([Rule("sc", ActorKind.Agent, ChangeSales, AutonomyLevel.ApprovalRequired, "derived.netTotalBase > 10000.0 && derived.netTotalChange > 0.0")]);
        var no = No(Run(kernel, So(SoLine(W, 8m, 1000.00m))));
        var change = ChangeSo(no, SoLine(W, 8m, 1000.00m, lineNo: 1), SoLine(W, 3m, 1000.00m));

        var (_, approvalId) = Held(kernel, "sc", Bot, change);

        var entry = Assert.Single(StoredFacts(kernel, approvalId));
        AssertTotals(entry, change.CommandId, ChangeSales, ChangeFacts, "11000 EUR 11000 EUR");
        Assert.Equal("8000 EUR 3000", entry.Change);
    }

    [Fact]
    public void POT26b_a_usd_sales_order_without_a_rate_is_refused_condition_failed()
    {
        // [SCENARIO] POT26b
        var kernel = GOrdWithoutUsdRate(Rule("so-big", ActorKind.Agent, CreateSales, AutonomyLevel.ApprovalRequired, "derived.netTotalBase > 10000.0"));

        var error = Refused(kernel, Bot, CreateSoIn(Usd, C1, OrderDate, Main, SoLine(W, 1m, 100.00m)));

        Assert.Equal((ConditionFailed, "so-big"), (error.Code, error.Rule));
    }

    [Fact]
    public void POT27_a_create_only_rule_lets_an_order_grow_by_a_change_in_the_same_plan()
    {
        // [SCENARIO] POT27 (pins the limit of a create-only rule, decision 10)
        var kernel = GOrd([PoBig]);

        var result = Commits(kernel, Bot, Po(PoLine(W, 1m, 1.00m)), Change("PO-1", PoLine(W, 1600m, 12.50m, lineNo: 1)));

        Assert.Equal(20000.00m, PoState(kernel, "PO-1")?.NetTotal);
        Assert.Equal(2, result.Steps.Count);
    }

    [Fact]
    public void POT28_a_create_rule_plus_a_change_rule_holds_the_plan_and_stores_both_facts()
    {
        // [SCENARIO] POT28
        var kernel = GOrd([PoBig, PcBig]);
        var create = Po(PoLine(W, 1m, 1.00m));
        var change = Change("PO-1", PoLine(W, 1600m, 12.50m, lineNo: 1));

        var (_, approvalId) = Held(kernel, "pc-big", Bot, create, change);

        var facts = StoredFacts(kernel, approvalId);
        Assert.Equal(2, facts.Length);
        AssertTotals(facts[0], create.CommandId, CreatePurchase, TotalFacts, "1 EUR 1 EUR");
        AssertTotals(facts[1], change.CommandId, ChangePurchase, ChangeFacts, "20000 EUR 20000 EUR");
        Assert.Equal("1 EUR 19999", facts[1].Change);
        Assert.Null(PoState(kernel, "PO-1"));
    }

    [Fact]
    public void POT29_an_issue_rule_alone_is_not_an_approval_point()
    {
        // [SCENARIO] POT29 (documents decision 10, review M1)
        var kernel = GOrd([Rule("issue-big", ActorKind.Agent, IssuePurchase, AutonomyLevel.ApprovalRequired, "derived.netTotalBase > 10000.0")]);
        var no = GivenPo(kernel, Po(PoLine(W, 720m, 12.50m)));

        Commits(kernel, Bot, Issue(no));
        Commits(kernel, Bot, Change(no, PoLine(W, 1600m, 12.50m, lineNo: 1)));
        Commits(kernel, Bot, Receive(no, Nov(13), RcLine(1, 10m, A01)));

        var state = PoState(kernel, no);
        Assert.Equal((PurchaseOrderStatus.Issued, true, 20000.00m), (state?.Status, state?.ChangedSinceIssue, state?.NetTotal));
    }

    // ==== 4. Approving =========================================================================================================

    [Fact]
    public async Task POT30_approving_unchanged_facts_creates_the_order_with_its_original_id()
    {
        // [SCENARIO] POT30
        var kernel = GOrd([PoBig]);
        var order = Po(PoLine(W, 800m, 12.51m));
        var (_, approvalId) = Held(kernel, "po-big", Bot, order);

        var result = Approve(kernel, approvalId);

        Assert.True(result.Committed, Json(result.Errors));
        Assert.Contains(result.Steps.SelectMany(s => s.Events), e => e.Event is ApprovalApproved);
        var created = Assert.Single(kernel.Log, e => e.Event is PurchaseOrderCreated);
        Assert.Equal(order.CommandId, created.CommandId);
        Assert.Equal(("PO-1", 10008.00m), (((PurchaseOrderCreated)created.Event).No, ((PurchaseOrderCreated)created.Event).NetTotal));
        var audit = Assert.Single(await kernel.FindAuditAsync(TestContexts.Default.Tenant, [order.CommandId], Ct));
        var decision = Assert.Single(audit.PolicyDecisions);
        Assert.Equal(("po-big", PolicyOutcome.RequireApproval, (Actor?)BenActor), (decision.Policy, decision.Outcome, decision.Approver));
    }

    [Fact]
    public void POT31_a_repriced_total_at_approval_is_refused_facts_changed()
    {
        // [SCENARIO] POT31
        var kernel = GOrd([PoBig]);
        var (_, approvalId) = Held(kernel, "po-big", Bot, Po(PoLine(W, 900m, null)));
        Run(kernel, StockIn(OrderDate, Main, W, 10m, 14.50m, A01));

        var result = Approve(kernel, approvalId);

        AssertFactsChanged(kernel, result, approvalId, CreatePurchase, "netTotal");
        Assert.Equal(0L, kernel.LastSequence(Company, OrderSeries));
        Assert.DoesNotContain(kernel.Log, e => e.Event is PurchaseOrderCreated);
    }

    [Fact]
    public void POT32_a_new_rate_on_the_order_date_is_refused_facts_changed_on_the_base_total()
    {
        // [SCENARIO] POT32 (explicit prices: the decided command is the same, only the rate changed)
        var kernel = GOrd([PoBig]);
        var (_, approvalId) = Held(kernel, "po-big", Bot, PoIn(Usd, PoLine(W, 12000m, 1.00m)));
        Run(kernel, new SetExchangeRate(Id(), Usd, OrderDate, 0.92m), Ann);

        var result = Approve(kernel, approvalId);

        AssertFactsChanged(kernel, result, approvalId, CreatePurchase, "netTotalBase");
        Assert.DoesNotContain(result.Errors, e => e.Code == FollowUpsChanged);
    }

    [Fact]
    public void POT33_a_rate_valid_after_the_order_date_leaves_the_facts_equal()
    {
        // [SCENARIO] POT33
        var kernel = GOrd([PoBig]);
        var order = PoIn(Usd, PoLine(W, 12000m, 1.00m));
        var (_, approvalId) = Held(kernel, "po-big", Bot, order);
        Run(kernel, new SetExchangeRate(Id(), Usd, Nov(20), 0.95m), Ann);

        var result = Approve(kernel, approvalId);

        Assert.True(result.Committed, Json(result.Errors));
        Assert.Equal(order.CommandId, Assert.Single(kernel.Log, e => e.Event is PurchaseOrderCreated).CommandId);
    }

    [Fact]
    public void POT34_an_approval_stored_before_this_change_is_not_compared()
    {
        // [SCENARIO] POT34: seeded without the facts member; the default price changed since, which a comparison refuses
        // (POT31). Without a comparison the order commits at the new default price.
        var source = GOrd([PoBig]);
        var order = Po(PoLine(W, 900m, null));
        var (_, approvalId) = Held(source, "po-big", Bot, order);
        var requested = Requested(source, approvalId);
        var legacy = new ApprovalRequested(
            requested.ApprovalId, requested.PlanId, requested.Steps, requested.RequestedBy, requested.OnBehalfOf, requested.CorrelationId,
            requested.Provenance, requested.Decision, requested.Scopes, requested.ProvenanceSealedFor, requested.FollowUps);
        Assert.Null(FactsOf(legacy));

        var kernel = GOrd([PoBig]);
        kernel.Seed(Approvals.Stream(Company, approvalId), legacy);
        Assert.Null(FactsOf(Approval(kernel, approvalId)));
        Run(kernel, StockIn(OrderDate, Main, W, 10m, 14.50m, A01));

        var result = Approve(kernel, approvalId);

        Assert.True(result.Committed, Json(result.Errors));
        Assert.Equal(12150.00m, ((PurchaseOrderCreated)Assert.Single(kernel.Log, e => e.Event is PurchaseOrderCreated).Event).NetTotal);
    }

    [Fact]
    public void POT35_an_unconditional_rule_stores_no_facts_and_a_repriced_order_commits_as_today()
    {
        // [SCENARIO] POT35 (price-rules Known limits)
        var kernel = GOrd([Rule("po-all", ActorKind.Agent, CreatePurchase, AutonomyLevel.ApprovalRequired)]);
        var (_, approvalId) = Held(kernel, "po-all", Bot, Po(PoLine(W, 900m, null)));

        Assert.Empty(StoredFacts(kernel, approvalId));
        Run(kernel, StockIn(OrderDate, Main, W, 10m, 14.50m, A01));

        var result = Approve(kernel, approvalId);

        Assert.True(result.Committed, Json(result.Errors));
        Assert.Equal(12150.00m, ((PurchaseOrderCreated)Assert.Single(kernel.Log, e => e.Event is PurchaseOrderCreated).Event).NetTotal);
    }

    [Fact]
    public void POT36_simulating_an_approval_shows_the_run_or_facts_changed_and_writes_nothing()
    {
        // [SCENARIO] POT36
        var kernel = GOrd([PoBig]);
        var (_, unchanged) = Held(kernel, "po-big", Bot, Po(PoLine(W, 800m, 12.51m)));
        var (_, repriced) = Held(kernel, "po-big", Bot, Po(PoLine(W, 900m, null)));
        Run(kernel, StockIn(OrderDate, Main, W, 10m, 14.50m, A01));
        var before = Footprint(kernel);

        var ok = kernel.Simulate(Ben, CommandPlan.Of(new ApproveApproval(Id(), unchanged)));
        var refused = kernel.Simulate(Ben, CommandPlan.Of(new ApproveApproval(Id(), repriced)));

        Assert.Equal(before, Footprint(kernel));
        Assert.True(ok.Succeeded, Json(ok.Errors));
        Assert.Equal("PO-1", Assert.Single(ok.Steps.SelectMany(s => s.Numbers)).Value);
        var error = Assert.Single(refused.Errors);
        Assert.Equal((FactsChanged, "netTotal"), (error.Code, Arg(error, "fact")));
    }

    [Fact]
    public void POT37_a_retry_returns_the_stored_decision_and_stores_nothing_again()
    {
        // [SCENARIO] POT37: POT11 retried; POT13's first approval retried after a new rate on 12 Nov.
        var kernel = GOrd([PoBig]);
        var eur = Po(PoLine(W, 800m, 12.51m));
        var usd = PoIn(Usd, PoLine(W, 12000m, 1.00m));
        var (_, eurApproval) = Held(kernel, "po-big", Bot, eur);
        var (_, usdApproval) = Held(kernel, "po-big", Bot, usd);
        Run(kernel, new SetExchangeRate(Id(), Usd, OrderDate, 0.92m), Ann);
        var log = kernel.Log.Count;

        var eurRetry = kernel.Execute(Bot, CommandPlan.Of(eur));
        var usdRetry = kernel.Execute(Bot, CommandPlan.Of(usd));

        Assert.Equal((eurApproval, usdApproval), (eurRetry.Policy?.ApprovalId, usdRetry.Policy?.ApprovalId));
        Assert.Equal(log, kernel.Log.Count);
        Assert.Equal(2, kernel.Log.Count(e => e.Event is ApprovalRequested));
        AssertTotals(Assert.Single(StoredFacts(kernel, usdApproval)), usd.CommandId, CreatePurchase, TotalFacts, "12000 USD 10800 EUR");
        Assert.Equal(ApprovalStatus.Pending, Approval(kernel, usdApproval).Status);
    }
}
