using System.Globalization;
using System.Text.Json;
using NewDay.Kernel;
using NewDay.Modules.Planning;

namespace NewDay.DemoData.Tests;

/// <summary>
/// DD101 and DD117 (V18) on the small manufacturing run (docs/specs/demo-data.md 1.2, 1.4, 4b.5 M2, 4b.6): the weekly MRP
/// run is read, saved as <c>MRP-{date}</c> with its basis and accepted in the same plan by the owner; the acceptance's
/// follow-ups create the draft orders in that plan as the owner; the agent issues the new purchase orders in the next plan.
/// </summary>
[Collection(ManufacturingRunGroup.Name)]
public sealed class ManufacturingPlanningTests(ManufacturingRunFixture fixture)
{
    private RecordedRun Run => fixture.Run.AssertComplete();

    private IReadOnlyList<DemoPlan> MrpPlans =>
        Run.Plans.Where(p => p.Plan.Commands.Any(c => Demo.ContractName(c) == "planning.save-proposals")).ToArray();

    [Fact]
    public void DD101_fourteen_MRP_days_each_with_proposals_saved_one_set_MRP_date_and_accepted_it_in_the_same_plan_by_the_owner()
    {
        // [SCENARIO] DD101: Tue 1 Sep and the 13 Mondays 7 Sep … 30 Nov 2026; 12–14 sets (4b.9 small).
        Assert.Equal(14, Manufacturing.SmallMrpDays.Count);
        Assert.All(Manufacturing.SmallMrpDays.Skip(1), d => Assert.Equal(DayOfWeek.Monday, d.DayOfWeek));
        var plans = MrpPlans;
        Assert.InRange(plans.Count, 12, 14);
        Assert.Equal(plans.Count, plans.Select(p => p.BusinessDate).Distinct().Count());
        Assert.All(plans, p => Assert.Contains(p.BusinessDate, Manufacturing.SmallMrpDays));

        var products = Manufacturing.Products(small: true).Order(StringComparer.Ordinal).ToArray();
        foreach (var plan in plans)
        {
            Assert.Equal(DemoActorRole.Owner, plan.Actor);
            Assert.Equal(Trading.StockLane, plan.Lane);
            Assert.Equal(Manufacturing.Module, plan.Module);
            var names = plan.Plan.Commands.Select(Demo.ContractName).ToArray();
            var save = Array.IndexOf(names, "planning.save-proposals");
            Assert.Equal("planning.accept-proposals", names[save + 1]);
            Assert.Single(names, n => n == "planning.save-proposals");
            Assert.DoesNotContain("production.create-order", names);
            Assert.True(plan.Plan.Commands.Count <= 250);

            var saved = Demo.Json(plan.Plan.Commands[save]);
            var day = plan.BusinessDate;
            Assert.Equal(Manufacturing.SetId(day), saved.Str("setId"));
            Assert.Equal(Manufacturing.Plant, saved.Str("locationCode"));
            Assert.Equal(day, saved.Date("asOf"));
            var scope = saved.Get("scope");
            Assert.Equal(products, scope.Strs("itemNo"));
            Assert.Equal(28, scope.Get("horizonDays").GetInt32());
            Assert.False(string.IsNullOrWhiteSpace(saved.StrOrNull("basis")), $"{saved.Str("setId")} has no basis.");
            // The note in the invariant culture, e.g. "Weekly plan 7 September 2026" (erratum DME6).
            Assert.Equal("Weekly plan " + day.ToString("d MMMM yyyy", CultureInfo.InvariantCulture), saved.Str("note"));

            // The proposals, field for field: production with start and due dates, purchase with a vendor, EUR price and dates.
            var proposals = saved.Arr("proposals");
            Assert.NotEmpty(proposals);
            Assert.Equal(proposals.Count, proposals.Select(p => p.Str("id")).Distinct(StringComparer.Ordinal).Count());
            Assert.All(proposals, p =>
            {
                Assert.True(p.Dec("quantity") > 0m);
                Assert.True(p.Date("dueDate") >= day);
                if (p.Str("kind") == "production")
                {
                    Assert.Contains(p.Str("itemNo"), Manufacturing.MadeItems(small: true));
                    Assert.True(p.Has("startDate"));
                    Assert.True(p.Date("startDate") <= p.Date("dueDate"));
                }
                else
                {
                    Assert.Equal("purchase", p.Str("kind"));
                    Assert.True(p.Has("vendorId") && p.Has("orderDate") && p.Has("unitPrice"));
                    Assert.Equal("EUR", p.Str("currency"));
                }
            });

            var accept = Demo.Json(plan.Plan.Commands[save + 1]);
            Assert.Equal(Manufacturing.SetId(day), accept.Str("setId"));
            Assert.True(
                accept.Arr("proposalIds").Count == 0 || accept.Strs("proposalIds").Order(StringComparer.Ordinal).SequenceEqual(proposals.Select(p => p.Str("id")).Order(StringComparer.Ordinal)),
                "The acceptance does not take every proposal of the set.");
            Assert.Equal("Weekly plan accepted", accept.StrOrNull("reason") ?? plan.Provenance.Reason);
        }
    }

    [Fact]
    public void DD101_DD117_V18_every_set_is_saved_without_skips_and_accepted_in_full_by_the_owner()
    {
        // [SCENARIO] DD117, V18: every saved set accepted in full; every component has a sourcing, so nothing is skipped.
        var saved = Run.Events("planning.proposals-saved").ToDictionary(e => e.Str("setId"));
        var accepted = Run.Events("planning.proposals-accepted").ToDictionary(e => e.Str("setId"));
        Assert.Equal(MrpPlans.Select(p => Manufacturing.SetId(p.BusinessDate)).Order(StringComparer.Ordinal), saved.Keys.Order(StringComparer.Ordinal));
        Assert.Equal(saved.Keys.Order(StringComparer.Ordinal), accepted.Keys.Order(StringComparer.Ordinal));
        foreach (var (set, s) in saved)
        {
            Assert.Empty(s.Arr("skipped"));
            var a = accepted[set];
            Assert.Equal(s.Arr("proposals").Select(p => p.Str("id")).Order(StringComparer.Ordinal), a.Strs("accepted").Order(StringComparer.Ordinal));
            Assert.Empty(a.Strs("declined"));
            Assert.Equal(DemoActors.Owner.Id, a.Get("acceptedBy").Str("id"));
        }

        var check = Assert.Single(fixture.Verify.Checks, c => c.Id == "V18");
        Assert.True(check.Passed, string.Join("; ", check.Findings));
    }

    [Fact]
    public async Task DD117_V18_every_accepted_proposal_has_its_order_in_the_set_s_created_orders_with_the_proposal_s_item_quantity_and_due_date()
    {
        // [SCENARIO] DD117, V18 from the kernel's own log: the follow-ups ran in the acceptance's plan, as the owner, and
        // created one draft production order per production proposal and one purchase order per vendor, currency and
        // order date. The engine never sends production.create-order itself (1.4). Each order is linked to its set through
        // the set record's created orders (the read model planning.accepted-orders that feeds it, keyed by the follow-up);
        // every order's sourceRef (production and purchase) also names the set (erratum DME16).
        Assert.Empty(Run.CommandsNamed("production.create-order"));
        var created = Run.EventsWithLog("production.order-created").ToDictionary(e => e.Recorded.CommandId, e => e.Json);
        var purchases = Run.EventsWithLog("purchase.order-created").ToDictionary(e => e.Recorded.CommandId, e => e.Json);
        var audit = Run.Kernel.Audit.ToDictionary(a => a.CommandId);
        var saved = Run.Events("planning.proposals-saved").ToDictionary(e => e.Str("setId"));
        var productionOrders = 0;

        foreach (var acceptance in Run.EventsWithLog("planning.proposals-accepted"))
        {
            var set = acceptance.Json.Str("setId");
            var proposals = saved[set].Arr("proposals").ToDictionary(p => p.Str("id"), StringComparer.Ordinal);
            var acceptPlan = audit[acceptance.Recorded.CommandId].PlanId;
            var followUps = acceptance.Json.Arr("followUps");
            Assert.Equal(
                proposals.Keys.Order(StringComparer.Ordinal),
                followUps.SelectMany(f => f.Strs("proposalIds")).Order(StringComparer.Ordinal));

            foreach (var followUp in followUps)
            {
                var id = followUp.Id("commandId");
                var record = audit[id];
                Assert.Equal(acceptPlan, record.PlanId);
                Assert.Equal(DemoActors.Owner, record.Actor);
                var ids = followUp.Strs("proposalIds");
                var row = await Run.Kernel.GetAsync<AcceptedOrderRow>(PlanningReadNames.AcceptedOrders, id.ToString("D"), Demo.Ct);
                Assert.True(row is not null, $"Set {set}: follow-up {id} is not in the set's created orders.");
                Assert.Equal(set, row.SetId);
                Assert.Equal(ids.Order(StringComparer.Ordinal), row.ProposalIds.Order(StringComparer.Ordinal));
                if (followUp.Str("kind") == "production")
                {
                    Assert.Equal("production.create-order", record.CommandName);
                    var order = created[id];
                    var proposal = proposals[Assert.Single(ids)];
                    Assert.Equal(proposal.Str("itemNo"), order.Str("itemNo"));
                    Assert.Equal(proposal.Dec("quantity"), order.Dec("quantity"));
                    Assert.Equal(proposal.Date("dueDate"), order.Date("dueDate"));
                    Assert.Equal(proposal.Date("startDate"), order.Date("startDate"));
                    Assert.Equal(Manufacturing.Plant, order.Str("locationCode"));
                    Assert.Equal("V1", order.Str("bomVersion"));
                    Assert.Equal(ProposalKind.Production, row.Kind);
                    Assert.Equal(order.Str("orderNo"), row.OrderNo);
                    var sourceRef = order.Str("sourceRef");
                    Assert.True(sourceRef.Contains(set, StringComparison.Ordinal) || sourceRef.Contains(saved[set].Str("no"), StringComparison.Ordinal), $"sourceRef '{sourceRef}' does not name set {set}.");
                    productionOrders++;
                }
                else
                {
                    Assert.Equal("purchase.create-order", record.CommandName);
                    var order = purchases[id];
                    var lines = order.Arr("lines");
                    Assert.Equal(ids.Count, lines.Count);
                    var batch = ids.Select(p => proposals[p]).ToArray();
                    Assert.Single(batch.Select(p => (p.Id("vendorId"), p.Str("currency"), p.Date("orderDate"))).Distinct());
                    Assert.Equal(batch[0].Id("vendorId"), order.Id("vendorId"));
                    Assert.Equal("EUR", order.Str("currency"));
                    Assert.Equal(batch[0].Date("orderDate"), order.Date("orderDate"));
                    Assert.Equal(Manufacturing.Plant, order.Str("locationCode"));
                    Assert.Equal(batch.Select(p => (p.Str("itemNo"), p.Dec("quantity"))).Order(), lines.Select(l => (l.Str("itemNo"), l.Dec("quantity"))).Order());
                    Assert.Equal(ProposalKind.Purchase, row.Kind);
                    Assert.Equal(order.Str("no"), row.OrderNo);
                    var sourceRef = order.StrOrNull("sourceRef") ?? "";
                    Assert.True(sourceRef.Contains(set, StringComparison.Ordinal) || sourceRef.Contains(saved[set].Str("no"), StringComparison.Ordinal), $"sourceRef '{sourceRef}' does not name set {set}.");
                }
            }
        }

        // Every production order of the run came from an acceptance (DD102, first clause).
        Assert.Equal(created.Count, productionOrders);
    }

    [Fact]
    public void DD101_each_purchase_order_an_acceptance_created_is_issued_by_the_agent_in_the_next_plan()
    {
        // [SCENARIO] DD101, last clause (4b.6 step 5).
        var plans = Run.Plans.ToList();
        var audit = Run.Kernel.Audit;
        var issued = Run.Commands.Where(c => c.Name == "purchase.issue-order").ToDictionary(c => c.Json.Str("orderNo"), c => c.Plan);
        var checkedOrders = 0;
        foreach (var plan in MrpPlans)
        {
            var followUpOrders = audit.Where(a => a.PlanId == plan.Plan.PlanId && a.CommandName == "purchase.create-order").Select(a => a.CommandId).ToHashSet();
            var numbers = Run.EventsWithLog("purchase.order-created").Where(e => followUpOrders.Contains(e.Recorded.CommandId)).Select(e => e.Json.Str("no")).ToArray();
            foreach (var no in numbers)
            {
                Assert.True(issued.TryGetValue(no, out var issue), $"Purchase order {no} of {Manufacturing.SetId(plan.BusinessDate)} was never issued.");
                Assert.Equal(DemoActorRole.Agent, issue!.Actor);
                Assert.Equal(plans.IndexOf(plan) + 1, plans.IndexOf(issue));
                checkedOrders++;
            }
        }

        Assert.True(checkedOrders >= 1, "No acceptance created a purchase order.");

        // Components are planned, never reordered by trading's T12 rule (4b.5): every purchase order the engine creates
        // itself is for accessories at MAIN, and every follow-up order for components at PLANT.
        var items = ManufacturingItems.Of(Run.Log);
        Assert.All(Run.CommandsNamed("purchase.create-order"), o =>
        {
            Assert.Equal("MAIN", o.Str("locationCode"));
            Assert.All(o.Arr("lines"), l => Assert.Contains(l.Str("itemNo"), items.Accessories));
        });
        var followUps = audit.Where(a => a.Company == Run.Report.Company && a.CommandName == "purchase.create-order" && !Run.PlanIds.Contains(a.PlanId)).ToArray();
        Assert.Empty(followUps);
        var fromAcceptances = audit.Where(a => a.CommandName == "purchase.create-order" && MrpPlans.Any(p => p.Plan.PlanId == a.PlanId)).Select(a => Demo.Json(a.Command)).ToArray();
        Assert.NotEmpty(fromAcceptances);
        Assert.All(fromAcceptances, o => Assert.All(o.Arr("lines"), l => Assert.Contains(l.Str("itemNo"), items.Components)));
    }

    [Fact]
    public void The_production_costing_worker_commits_at_14_00_of_a_stock_day_and_never_in_an_engine_plan()
    {
        // 2.3 and 2.5: every command of the costing pass after a stock stage commits at 14:00 of the day.
        var stockDays = Trading.StockPlans(Run.Plans).Select(p => p.BusinessDate).ToHashSet();
        var costing = Manufacturing.CostingAudit(Run);
        Assert.NotEmpty(costing);
        Assert.All(costing, a =>
        {
            var day = Demo.TallinnDate(a.CommittedAt);
            Assert.Contains(day, stockDays);
            Assert.Equal(Demo.Tallinn(day, 14), a.CommittedAt);
            Assert.DoesNotContain(a.PlanId, Run.PlanIds);
            Assert.Equal(new Actor(Manufacturing.CostingActor, ActorKind.System), a.Actor);
        });
    }
}
