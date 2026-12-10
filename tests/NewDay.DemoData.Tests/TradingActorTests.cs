using NewDay.Kernel;

namespace NewDay.DemoData.Tests;

/// <summary>
/// DD86 on <c>memory</c> and the stock rows of the actor table (docs/specs/demo-data.md 1.4, 2.5, decision 24): costing only
/// by the system actor <c>inventory.costing</c>, never a demo actor; no close while costing is pending; the owner and the
/// accountant rows of D2; stock work only in the serial stage 2b. The agent's seven order commands (decision 23, pending
/// Villem's approval) are in <see cref="Decision23AgentOrderCommandsTests"/>.
/// </summary>
[Collection(TradingRunGroup.Name)]
public sealed class TradingActorTests(TradingRunFixture fixture)
{
    private RecordedRun Run => fixture.Run.AssertComplete();

    [Fact]
    public void DD86_every_cost_adjust_is_the_worker_s_as_inventory_costing_and_no_demo_actor_sends_one()
    {
        // [SCENARIO] DD86.
        Assert.DoesNotContain(Run.Plans.SelectMany(p => p.Plan.Commands), c => Trading.SystemCommands.Contains(Demo.ContractName(c)));
        var adjusts = Run.Kernel.Audit.Where(a => a.Company == Run.Report.Company && a.CommandName == "cost.adjust").ToArray();
        Assert.NotEmpty(adjusts);
        var planIds = Run.PlanIds;
        Assert.All(adjusts, a =>
        {
            Assert.Equal(new Actor(Trading.CostingActor, ActorKind.System), a.Actor);
            Assert.Null(a.OnBehalfOf);
            Assert.DoesNotContain(a.PlanId, planIds);
            Assert.DoesNotContain(a.Provenance.Sources, s => s.Kind == "demo");
        });

        // The worker derives its ids from what a batch covers, so the same run on another kernel gives the same ids
        // (proved across --parallel in TradingDeterminismTests); here: no two batches share an id.
        Assert.Equal(adjusts.Length, adjusts.Select(a => a.CommandId).Distinct().Count());
    }

    [Fact]
    public void DD86_no_period_close_while_costing_is_pending_and_every_close_committed()
    {
        // [SCENARIO] DD86: at the commit of every period.close, everything moved so far has been costed (no cost.pending).
        var log = Run.Kernel.Log;
        var closes = Run.EventsWithLog("period.closed").Where(e => e.Json.Date("start") >= Trading.Start).ToArray();
        Assert.NotEmpty(closes);
        foreach (var (close, _) in closes)
        {
            var before = log.Where(e => e.Position < close.Position).ToArray();
            var newest = before.Where(e => e.ContractName == "stock.movement-posted").Select(e => Demo.Json(e.Event))
                .GroupBy(m => (m.Str("itemNo"), m.Str("locationCode"))).ToDictionary(g => g.Key, g => g.Max(m => m.Get("version").GetInt64()));
            var costed = before.Where(e => e.ContractName == "cost.applied").Select(e => Demo.Json(e.Event))
                .GroupBy(c => (c.Str("itemNo"), c.Str("locationCode"))).ToDictionary(g => g.Key, g => g.Max(c => c.Get("toVersion").GetInt64()));
            Assert.All(newest, n => Assert.True(costed.TryGetValue(n.Key, out var to) && to >= n.Value, $"{n.Key} was pending when a period closed at position {close.Position}."));
        }

        var closePlans = Run.Executions.Where(s => s.Plan.Plan.Commands.Any(c => Demo.ContractName(c) == "period.close")).ToArray();
        Assert.All(closePlans, s => Assert.True(s.Result.Committed, $"period.close plan {s.Plan.Key} was refused: {Demo.Canonical(s.Result.Steps.SelectMany(st => st.Errors))}"));
    }

    [Fact]
    public void DD86_V9_passes_with_the_system_actors_exempt()
    {
        var v9 = Assert.Single(fixture.Verify.Checks, c => c.Id == "V9");
        Assert.True(v9.Passed, string.Join("; ", v9.Findings));
    }

    [Fact]
    public void The_owner_and_the_accountant_send_their_D2_rows_of_the_actor_table()
    {
        // 1.4: owner: items, locations and every stock document; accountant: returns and their credits.
        var sent = Run.Commands.ToArray();
        foreach (var command in Trading.OwnerCommands)
        {
            Assert.Contains(sent, c => c.Name == command);
            Assert.All(sent.Where(c => c.Name == command), c => Assert.Equal(DemoActorRole.Owner, c.Plan.Actor));
        }

        foreach (var command in Trading.AccountantCommands)
        {
            Assert.Contains(sent, c => c.Name == command);
            Assert.All(sent.Where(c => c.Name == command), c => Assert.Equal(DemoActorRole.Accountant, c.Plan.Actor));
        }

        // The audit trail records the same actors.
        var audit = Run.Audit.ToArray();
        Assert.All(audit.Where(a => Trading.OwnerCommands.Contains(a.CommandName)), a => Assert.Equal(DemoActors.Owner, a.Actor));
        Assert.All(audit.Where(a => Trading.AccountantCommands.Contains(a.CommandName)), a => Assert.Equal(DemoActors.Accountant, a.Actor));
    }

    [Fact]
    public void Stock_work_runs_only_in_the_serial_stock_stage_and_expense_invoices_stay_in_purchases()
    {
        // 2.5, decision 36: every command that moves stock or writes an order, receipt, shipment, return or stock document,
        // and every matched invoice or credit memo, is in lane stock (stage 2b); the setup's opening stock is setup's.
        foreach (var (plan, _, name, json) in Run.Commands)
        {
            var stockWork = Trading.StockOnlyCommands.Contains(name)
                || (name is "purchase.post-invoice" or "sales.post-invoice" or "purchase.post-standalone-credit-memo" or "sales.post-credit-memo" && Trading.IsMatched(json));
            if (plan.Stage == DemoStage.Setup)
            {
                continue;
            }

            if (stockWork)
            {
                Assert.True(plan.Lane == Trading.StockLane, $"{name} in plan {plan.Key} is in lane {plan.Lane}, not {Trading.StockLane}.");
                Assert.Equal(Trading.StockStage, plan.Stage);
            }
            else if (name == "purchase.post-invoice")
            {
                Assert.Equal("purchases", plan.Lane);
            }
        }

        Assert.All(Trading.StockPlans(Run.Plans), p =>
        {
            Assert.Equal(Trading.StockStage, p.Stage);
            Assert.Equal(Trading.Module, p.Module);
            Assert.InRange(p.Plan.Commands.Count, 1, 250);
            Assert.Single(p.Plan.Commands.Select(_ => p.Actor).Distinct());
        });

        // Stock stage plans of a day come after its stage-2 plans and before its bank plans (2.5).
        var order = Run.Committed.Select(s => s.Plan).ToArray();
        foreach (var day in order.GroupBy(p => p.BusinessDate).Where(g => g.Any(p => p.Lane == Trading.StockLane)))
        {
            var plans = day.ToArray();
            var firstStock = Array.FindIndex(plans, p => p.Lane == Trading.StockLane);
            var lastStock = Array.FindLastIndex(plans, p => p.Lane == Trading.StockLane);
            Assert.DoesNotContain(plans[(lastStock + 1)..], p => p.Stage is DemoStage.People or DemoStage.Approvals or DemoStage.Business);
            Assert.DoesNotContain(plans[..firstStock], p => p.Stage is DemoStage.Bank or DemoStage.Close);
            Assert.All(plans[firstStock..(lastStock + 1)], p => Assert.Equal(Trading.StockLane, p.Lane));
        }
    }
}
