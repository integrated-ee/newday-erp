using System.Text.Json;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Planning.Tests.PlanningKit;
using static NewDay.Modules.Planning.Tests.Proposals.ProposalKit;

namespace NewDay.Modules.Planning.Tests.Proposals;

/// <summary>
/// docs/specs/planning.md MRP79, MRP79b: a schedule of <c>planning.save-proposals</c> at 06:00 daily (Europe/Tallinn) runs
/// through the kernel's <see cref="ScheduleRunner"/> with <see cref="PlanningProposalsInput"/>, which reads
/// <c>planning.proposals</c> on the occurrence's local date (every page) and fills <c>asOf</c>, <c>proposals</c> and
/// <c>basis</c>. Each run saves a new set keyed by its command id; nothing is accepted. With nothing to propose the input
/// answers <see cref="ScheduledInputResult.Nothing"/> (<c>planning.nothing-to-save</c>, field <c>scope</c>) and the
/// occurrence is <see cref="ScheduleRunOutcome.Skipped"/>, drawing no number.
/// </summary>
public sealed class ScheduledProposalsTests
{
    private const string Code = "planning-proposals";

    private sealed class ManualClock(DateTimeOffset start) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = start;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class AllowingPrincipals : ISchedulePrincipals
    {
        public Task<AccessDecision> AuthorizeAsync(TenantId tenant, CompanyId company, Actor runAs, Actor? onBehalfOf, string contractName, CancellationToken cancellationToken = default) =>
            Task.FromResult(AccessDecision.Allow(new CommandContext(tenant, company, runAs, OnBehalfOf: onBehalfOf)));
    }

    private sealed record World(InMemoryKernel Kernel, GPlanDocs Docs, ManualClock Clock, ScheduleRunner Runner, List<ScheduledInputRequest> Asked);

    /// <summary>
    /// An input that records each request, then asks the real one. The read scope's <c>Today</c> is 1 Dec, so a plan read on
    /// <c>Today</c> instead of the occurrence's date shows.
    /// </summary>
    private sealed class Recording(IScheduledInput inner, List<ScheduledInputRequest> asked) : IScheduledInput
    {
        public string Command => inner.Command;

        public Task<ScheduledInputResult> PrepareAsync(ScheduledInputRequest request, CancellationToken cancellationToken = default)
        {
            asked.Add(request);
            return inner.PrepareAsync(request, cancellationToken);
        }
    }

    private static JsonElement StepArguments() =>
        JsonDocument.Parse("""{"locationCode":"PLANT","scope":{"itemNo":["DOOR"],"horizonDays":90}}""").RootElement.Clone();

    /// <summary>MRP79's given: MRP51, and the admin's schedule at 06:00 daily with the one step and no setId.</summary>
    private static World Mrp79()
    {
        var (k, d) = Mrp51(new GPlanOptions { ExtraModules = [new SchedulerModule()] });
        Run(k, new CreateSchedule(Id(), Code, "Planning proposals", [new ScheduledStep(SaveName, StepArguments())], new Recurrence("0 6 * * *", "Europe/Tallinn")));
        var clock = new ManualClock(new DateTimeOffset(2026, 12, 6, 12, 0, 0, TimeSpan.Zero));
        var asked = new List<ScheduledInputRequest>();
        var input = new Recording(new PlanningProposalsInput(_ => ScopeOf(k, Dec(1))), asked);
        var runner = new ScheduleRunner(k, k.Catalog, k, k, new AllowingPrincipals(), clock, [input]);
        return new World(k, d, clock, runner, asked);
    }

    /// <summary>06:00:30 in Tallinn (UTC+2 in December) on <paramref name="day"/> December.</summary>
    private static IReadOnlyList<ScheduleRunReport> TickOn(World w, int day)
    {
        w.Clock.Now = new DateTimeOffset(2026, 12, day, 4, 0, 30, TimeSpan.Zero);
        return w.Runner.RunDueAsync(TestContexts.Default.Tenant, PlanningKit.Ct).GetAwaiter().GetResult();
    }

    private static ScheduleRunRecorded[] Runs(InMemoryKernel k) =>
        [.. k.Log.Where(e => e.Stream == Schedules.Runs(Company, Code)).Select(e => e.Event).OfType<ScheduleRunRecorded>()];

    private static ScheduleRunRecorded RunOn(InMemoryKernel k, int day) =>
        Assert.Single(Runs(k), r => r.Occurrence == new DateTimeOffset(2026, 12, day, 4, 0, 0, TimeSpan.Zero));

    [Fact]
    public async Task MRP79_the_runs_on_7_and_8_Dec_each_save_a_new_set_read_on_the_occurrences_date()
    {
        // [SCENARIO] MRP79
        var w = Mrp79();
        var (rows7, basis7) = await ReadProposalsAsync(w.Kernel, Door, Dec(7));

        TickOn(w, 7);
        var (rows8, basis8) = await ReadProposalsAsync(w.Kernel, Door, Dec(8));
        TickOn(w, 8);

        Assert.Equal((ScheduleRunOutcome.Succeeded, ScheduleRunOutcome.Succeeded), (RunOn(w.Kernel, 7).Outcome, RunOn(w.Kernel, 8).Outcome));
        var sets = LogOf<ProposalsSaved>(w.Kernel);
        Assert.Equal(["PLN-1 2026-12-07", "PLN-2 2026-12-08"], sets.Select(s => $"{s.No} {Iso(s.AsOf)}"));
        Assert.Equal((basis7, basis8), (sets[0].Basis, sets[1].Basis));
        Assert.Equal(rows7.Select(r => Txt(r, "id")), sets[0].Proposals.Select(p => p.Id));
        Assert.Equal(rows8.Select(r => Txt(r, "id")), sets[1].Proposals.Select(p => p.Id));
        Assert.All(sets, s => Assert.Equal($"{Door} 90", $"{string.Join(',', s.Scope!.ItemNo)} {s.Scope.HorizonDays}"));
        Assert.All(sets, s => Assert.Equal(Plant, s.LocationCode));

        // Keyed by the occurrence's command id; run as the saver (P); nothing accepted.
        var savedIn = w.Kernel.Log.Where(e => e.Event is ProposalsSaved).ToArray();
        Assert.All(savedIn, e => Assert.Equal(SetStream(e.CommandId.ToString("D")), e.Stream));
        Assert.All(sets, s => Assert.Equal(TestContexts.Default.Actor, s.SavedBy));

        // price-rules decision 14 / PR39: a purchase proposal's price is the save's sourcing default (priceDefaulted true);
        // every other proposal has priceDefaulted null.
        Assert.All(sets.SelectMany(s => s.Proposals), p => Assert.Equal(p.Kind == ProposalKind.Purchase ? (bool?)true : null, PriceRules.PendingPlanningPrice.PriceDefaultedOf(p)));
        Assert.Empty(LogOf<ProposalsAccepted>(w.Kernel));
        Assert.Equal(0L, AcceptanceVersion(w.Kernel));
        Assert.Equal([Dec(7), Dec(8)], w.Asked.Select(a => a.OccurrenceDate));
    }

    [Fact]
    public async Task MRP79b_after_PLN_1_is_accepted_the_run_on_9_Dec_is_Skipped_with_nothing_to_save_and_draws_no_number()
    {
        // [SCENARIO] MRP79b
        var w = Mrp79();
        TickOn(w, 7);
        TickOn(w, 8);
        var pln1 = LogOf<ProposalsSaved>(w.Kernel).Single(s => s.No == "PLN-1");
        Accept(w.Kernel, pln1.SetId);
        var log = w.Kernel.Log.Count;

        var report = Assert.Single(TickOn(w, 9));

        Assert.Equal(ScheduleRunOutcome.Skipped, report.Outcome);
        var run = RunOn(w.Kernel, 9);
        Assert.Equal(ScheduleRunOutcome.Skipped, run.Outcome);
        var reason = Assert.Single(run.Errors);
        Assert.Equal((NothingToSave, "scope"), (reason.Code, reason.Field));
        Assert.Equal(2L, w.Kernel.LastSequence(Company, PlnSeries));
        Assert.Equal([typeof(ScheduleRunRecorded)], w.Kernel.Log.Skip(log).Select(e => e.Event.GetType()).Distinct());
        Assert.Empty((await QueryAllAsync(w.Kernel, PlanningReadNames.Proposals, Filters(Door, Dec(9)))).Rows);
    }

    [Fact]
    public void MRP79b_the_run_of_10_Dec_runs_normally_and_saves_when_there_is_something_to_propose()
    {
        // [SCENARIO] MRP79b: "The run of 10 Dec runs normally" (erratum PE38: it runs; with new demand it saves PLN-3).
        var w = Mrp79();
        TickOn(w, 7);
        TickOn(w, 8);
        Accept(w.Kernel, LogOf<ProposalsSaved>(w.Kernel).Single(s => s.No == "PLN-1").SetId);
        TickOn(w, 9);
        ReleasedSale(w.Kernel, Door, 5m, Dec(21));

        TickOn(w, 10);

        Assert.Equal(ScheduleRunOutcome.Succeeded, RunOn(w.Kernel, 10).Outcome);
        Assert.Equal("PLN-3 2026-12-10", LogOf<ProposalsSaved>(w.Kernel).Select(s => $"{s.No} {Iso(s.AsOf)}").Last());
    }

    [Fact]
    public async Task MRP79_the_input_fills_asOf_proposals_and_basis_and_keeps_the_rest_of_the_step()
    {
        // [SCENARIO] MRP79: PlanningProposalsInput, unit-level. The scope's Today is 1 Dec; the occurrence is 7 Dec.
        var (k, _) = Mrp51();
        var (rows, basis) = await ReadProposalsAsync(k, Door, Dec(7));
        var step = new SaveProposals(Id(), Plant, Dec(1), [], Scope: new ProposalScope([Door], 90), Note: "night run");
        var input = new PlanningProposalsInput(_ => ScopeOf(k, Dec(1)));
        Assert.Equal(SaveName, input.Command);

        var result = await input.PrepareAsync(new ScheduledInputRequest(P, Code, 0, new DateTimeOffset(2026, 12, 7, 4, 0, 0, TimeSpan.Zero), Dec(7), step, k), PlanningKit.Ct);

        Assert.Empty(result.Errors);
        Assert.Null(result.Skip);
        var filled = Assert.IsType<SaveProposals>(result.Command);
        Assert.Equal((step.CommandId, Plant, Dec(7), basis, "night run", (string?)null), (filled.CommandId, filled.LocationCode, filled.AsOf, filled.Basis, filled.Note, filled.SetId));
        Assert.Equal([Door], filled.Scope!.ItemNo);
        Assert.Equal(90, filled.Scope.HorizonDays);
        // price-rules decision 14 / PR39: the scheduled save sends no unitPrice on a purchase proposal (the save defaults it).
        Assert.Equal(rows.Select(ToInput).Select(p => p.Kind == ProposalKind.Purchase ? p with { UnitPrice = null } : p).Select(InputText), filled.Proposals.Select(InputText));
    }

    [Fact]
    public async Task MRP79b_the_input_answers_Nothing_when_the_plan_has_no_proposals()
    {
        // [SCENARIO] MRP79b, unit-level.
        var (k, _, _, _) = await Mrp70Async();
        Accept(k, "S1");
        var step = new SaveProposals(Id(), Plant, Dec(1), [], Scope: new ProposalScope([Door], 90));

        var result = await new PlanningProposalsInput(_ => ScopeOf(k, Dec(1))).PrepareAsync(new ScheduledInputRequest(P, Code, 0, new DateTimeOffset(2026, 12, 7, 4, 0, 0, TimeSpan.Zero), Dec(7), step, k), PlanningKit.Ct);

        Assert.Null(result.Command);
        Assert.Empty(result.Errors);
        Assert.Equal((NothingToSave, "scope"), (result.Skip?.Code, result.Skip?.Field));
    }

    /// <summary>
    /// A proposal input as text: what the save reads from it. A production proposal with batches is compared by its batches
    /// (its quantity is computed by the handler, MRP71), otherwise by its quantity.
    /// </summary>
    private static string InputText(ProposalInput p) =>
        $"{p.Id} {p.Kind} {p.ItemNo} due {Iso(p.DueDate)} start {(p.StartDate is { } s ? Iso(s) : "-")} order {(p.OrderDate is { } o ? Iso(o) : "-")} "
        + $"alt={p.BomAlternative ?? "-"} vendor={p.VendorId?.ToString("D") ?? "-"} price={(p.UnitPrice is { } u ? N(u) : "-")} {p.Currency ?? "-"} "
        + (p.Batches is { } b ? $"batches={N(b)}" : $"q={(p.Quantity is { } q ? N(q) : "-")}")
        + " cuts=[" + string.Join(", ", (p.Cuts ?? []).Select(c => $"{N(c.Batches)} {c.Lot ?? "-"} {(c.Receipt is { } r ? $"{r.OrderNo}/{r.LineNo}" : "-")} {c.PurchaseProposal ?? "-"}")) + "]";
}
