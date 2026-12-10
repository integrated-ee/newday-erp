using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Planning.Tests.PlanningKit;
using static NewDay.Modules.Planning.Tests.Proposals.ProposalKit;

namespace NewDay.Modules.Planning.Tests.Proposals;

/// <summary>
/// The P3 concurrency invariants on PostgreSQL (Testcontainers; every test makes its own database): two acceptances at one
/// location serialise on <c>planning-acceptance/{company}:{location}</c>, so of two sets saved with one acceptance version
/// exactly one is accepted (Supersession, MRP74b); a retried acceptance is the kernel's duplicate (MRP73); concurrent saves
/// draw distinct set numbers.
/// </summary>
public sealed class ProposalPostgresTests(PlanningPostgres postgres) : IClassFixture<PlanningPostgres>
{
    private async Task<PostgresKernel> KernelAsync()
    {
        var database = await postgres.CreateDatabaseAsync();
        var pg = await PostgresKernel.CreateAsync(database, PlanningKit.Modules(), new PostgresKernelOptions { Time = new FixedClock(ClockNow) }, PlanningKit.Ct);
        foreach (var command in Givens().Concat(PlanningBase()))
        {
            await MustCommitAsync(pg, command, P);
        }

        return pg;
    }

    private static async Task<ExecutionResult> MustCommitAsync(PostgresKernel pg, Command command, CommandContext context)
    {
        var result = await pg.ExecuteAsync(context, CommandPlan.Of(command), PlanningKit.Ct);
        Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())}: {Json(result.Errors)}");
        return result;
    }

    private static async Task<long> VersionAsync(PostgresKernel pg, StreamId stream) =>
        (await pg.GetStateAsync(P.Tenant, stream, PlanningKit.Ct))?.Version ?? 0L;

    [Fact]
    public async Task Supersession_two_concurrent_acceptances_at_one_location_commit_exactly_one_and_a_retry_is_a_duplicate()
    {
        // [SCENARIO] MRP74b under concurrency; MRP73's duplicate.
        await using var pg = await KernelAsync();
        await MustCommitAsync(pg, Save([DoorP1()], setId: "S1"), G);
        await MustCommitAsync(pg, Save([DoorP1()], setId: "S2"), G);
        var a1 = new AcceptProposals(Id(), "S1");
        var a2 = new AcceptProposals(Id(), "S2");

        var results = await Task.WhenAll(
            Task.Run(() => pg.ExecuteAsync(P, CommandPlan.Of(a1), PlanningKit.Ct), PlanningKit.Ct),
            Task.Run(() => pg.ExecuteAsync(P, CommandPlan.Of(a2), PlanningKit.Ct), PlanningKit.Ct));

        Assert.Equal(1, results.Count(r => r.Committed));
        var loser = Assert.Single(results, r => !r.Committed);
        Assert.Contains(loser.Errors, e => e.Code == ProposalsSuperseded && e.Field == "setId");
        Assert.Equal(1L, await VersionAsync(pg, AcceptanceStream()));
        Assert.Equal(1L, await pg.LastNumberAsync(P.Tenant, Company, MoSeries, PlanningKit.Ct) ?? 0L);

        var winner = results[0].Committed ? a1 : a2;
        var retry = await pg.ExecuteAsync(P, CommandPlan.Of(winner), PlanningKit.Ct);
        Assert.True(retry.Duplicate);
        Assert.Equal(1L, await VersionAsync(pg, AcceptanceStream()));
        Assert.Equal(1L, await pg.LastNumberAsync(P.Tenant, Company, MoSeries, PlanningKit.Ct) ?? 0L);
    }

    [Fact]
    public async Task Concurrent_saves_draw_distinct_set_numbers_and_each_set_holds_its_own()
    {
        // [SCENARIO] MRP70 on PostgreSQL: PLN numbers are unique (the series is not gapless, but never repeats).
        await using var pg = await KernelAsync();

        var results = await Task.WhenAll(Enumerable.Range(1, 6).Select(i =>
            Task.Run(() => pg.ExecuteAsync(G, CommandPlan.Of(Save([DoorP1()], setId: $"C{i}")), PlanningKit.Ct), PlanningKit.Ct)));

        Assert.All(results, r => Assert.True(r.Committed, Json(r.Errors)));
        var numbers = results.Select(r => No(r, PlnSeries)).ToArray();
        Assert.Equal(numbers.Length, numbers.Distinct(StringComparer.Ordinal).Count());
        Assert.All(results.Select(r => Assert.Single(EventsOf<ProposalsSaved>(r))), s => Assert.Equal(0L, s.AcceptanceVersion));
    }

    [Fact]
    public async Task MRP73b_a_refused_follow_up_rolls_back_the_root_and_the_acceptance_stream()
    {
        // [SCENARIO] MRP73b on PostgreSQL (coordinator request): the acceptance is one plan, so when a follow-up is refused
        // (BLANK blocked after the save) nothing commits: not DOOR's order, not the root's ProposalsAccepted on the set
        // stream, not the acceptance stream's new version, and no MO number is drawn.
        await using var pg = await KernelAsync();
        await MustCommitAsync(pg, Save([DoorP1("P-1"), Production("P-2", Blank, "A", Dec(8), Dec(9), batches: 1m)], setId: "S1"), G);
        await MustCommitAsync(pg, new UpdateItem(Id(), Blank, Blocked: true), P);
        var set = await VersionAsync(pg, SetStream("S1"));
        var mo = await pg.LastNumberAsync(P.Tenant, Company, MoSeries, PlanningKit.Ct) ?? 0L;

        var result = await pg.ExecuteAsync(P, CommandPlan.Of(new AcceptProposals(Id(), "S1")), PlanningKit.Ct);

        Assert.False(result.Committed);
        Assert.Contains(result.Errors, e => e.Code == "item.blocked");
        Assert.True(result.Steps[1].Succeeded, "DOOR's follow-up (Steps[1]) succeeds on its own; the plan still rolls it back.");
        Assert.Equal(set, await VersionAsync(pg, SetStream("S1")));
        Assert.Equal(0L, await VersionAsync(pg, AcceptanceStream()));
        Assert.Equal(mo, await pg.LastNumberAsync(P.Tenant, Company, MoSeries, PlanningKit.Ct) ?? 0L);
    }
}
