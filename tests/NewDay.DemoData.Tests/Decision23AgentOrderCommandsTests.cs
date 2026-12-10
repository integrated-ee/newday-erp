using NewDay.Host.Identity;
using NewDay.Kernel;

namespace NewDay.DemoData.Tests;

/// <summary>
/// <b>Decision 23 (pending Villem's approval).</b> The demo agent's ceiling grows by the seven order commands
/// (docs/specs/demo-data.md 1.4, decision 23, DD91), so the routine order flow of the trading run is the agent's. This class
/// holds every generator-side test that depends on that decision, so it can be dropped or changed in one place if Villem
/// decides otherwise. The seed side of DD91 is <c>NewDay.Host.Tests.Identity.Decision23DemoAgentSeedTests</c>.
/// </summary>
[Collection(TradingRunGroup.Name)]
public sealed class Decision23AgentOrderCommandsTests(TradingRunFixture fixture)
{
    private RecordedRun Run => fixture.Run.AssertComplete();

    [Fact]
    public void Decision23_the_agent_sends_the_seven_order_commands_on_behalf_of_the_accountant()
    {
        var sent = Run.Commands.ToArray();
        foreach (var command in Trading.AgentOrderCommands)
        {
            Assert.Contains(sent, c => c.Name == command);
            Assert.All(sent.Where(c => c.Name == command), c => Assert.Equal(DemoActorRole.Agent, c.Plan.Actor));
        }

        Assert.All(
            Run.Audit.Where(a => Trading.AgentOrderCommands.Contains(a.CommandName)),
            a => Assert.Equal((DemoActors.Agent, (Actor?)DemoActors.Accountant), (a.Actor, a.OnBehalfOf)));
        Assert.Equal(DevTenant.DemoDataAgentId, DemoActors.AgentId);
    }

    [Fact]
    public void Decision23_no_item_location_or_stock_document_command_is_sent_as_the_agent()
    {
        // Item, location, stock-document, production and planning commands stay off the ceiling (decision 23).
        Assert.DoesNotContain(
            Run.Commands,
            c => c.Plan.Actor == DemoActorRole.Agent && (c.Name.StartsWith("item.", StringComparison.Ordinal) || c.Name.StartsWith("location.", StringComparison.Ordinal)
                || c.Name.StartsWith("stock.", StringComparison.Ordinal) || c.Name.StartsWith("production.", StringComparison.Ordinal) || c.Name.StartsWith("planning.", StringComparison.Ordinal)));
    }
}

/// <summary>
/// <b>Decision 23 (pending Villem's approval)</b>, DD91's last sentence: with the seed's new ceiling, the small trading run on
/// <c>local</c> passes the access check (no <c>demo.not-permitted</c>) and the agent's order rows are in the audit trail.
/// Needs Docker.
/// </summary>
[Collection(LocalTradingRunGroup.Name)]
public sealed class Decision23LocalAccessTests(LocalTradingRunFixture local)
{
    [Fact]
    public async Task DD91_the_small_trading_run_on_local_passes_the_access_check_with_the_agent_s_order_rows()
    {
        // [SCENARIO] DD91, last sentence.
        var run = local.Run;
        Assert.NotEqual("demo.not-permitted", run.Report.Error?.Code);
        run.AssertComplete();
        var audit = await local.Db.AuditAsync(run.Company);
        foreach (var command in Trading.AgentOrderCommands)
        {
            var rows = audit.Where(a => a.CommandName == command).ToArray();
            Assert.NotEmpty(rows);
            Assert.All(rows, a => Assert.Equal((DevTenant.DemoDataAgentId.ToString("D"), "agent"), (a.ActorId, a.ActorKind)));
        }
    }
}
