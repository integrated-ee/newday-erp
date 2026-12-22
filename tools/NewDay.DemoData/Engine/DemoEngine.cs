using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using NewDay.Kernel;

namespace NewDay.DemoData;

/// <summary>
/// One generate run (docs/specs/demo-data.md 2.5, 2.6): preflight, then setup and every business day stage by stage. The
/// lanes of a parallel stage run at once (up to <c>--parallel</c>) and meet at a barrier; their results are applied to
/// the scenario's world after it, in engine order, so what is generated never depends on the interleaving.
/// </summary>
internal sealed class DemoEngine(DemoOptions options, DemoTarget target, DemoRunSettings settings, CancellationToken cancellationToken)
{
    private const string EngineModule = "engine@1";

    /// <summary>
    /// The command id the engine gives the <paramref name="index"/>th command of the plan <paramref name="key"/> (unless the
    /// plan keeps its own ids): a module matches a result's steps to its commands by it, as sync reactors may add steps.
    /// </summary>
    internal static Guid CommandId(DemoRun run, string key, int index) =>
        run.Id(EngineModule, string.Create(CultureInfo.InvariantCulture, $"command/{key}/{index}"));

    /// <summary>The most steps one plan may hold (spec 2.5, ADR 0032).</summary>
    internal const int MaxSteps = 250;

    /// <summary>The most plans one day's stock stage may hold (2.3: 13:00 + 10 s a plan stays before the 14:00 costing pass).</summary>
    internal const int MaxStockPlans = 360;

    private readonly Stopwatch _watch = new();
    private readonly IncrementalHash _planHash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    private readonly Lock _gate = new();
    private readonly Dictionary<string, (string? Last, int Plans, TimeSpan Elapsed)> _lanes = new(StringComparer.Ordinal);
    private readonly Dictionary<DemoStage, TimeSpan> _stages = [];
    private readonly StockModel _model = new();
    private DemoResumePoint _resume = DemoResumePoint.None;
    private TimeSpan _costing;
    private TimeSpan _snapshot;
    private TimeSpan _verify;
    private readonly List<DemoPlanTiming> _planTimes = [];
    private DemoRun? _run;
    private DemoWorld? _world;
    private TimeSpan _prepare;
    private int _sent;
    private int _committed;
    private int _duplicates;
    private int _steps;

    /// <summary>The system date: the date of the system clock's local time.</summary>
    public static DateOnly SystemDate(DemoRunSettings settings) => DateOnly.FromDateTime(settings.SystemClock.GetLocalNow().DateTime);

    public async Task<DemoRunReport> RunAsync()
    {
        _watch.Start();
        if (DemoErrors.Validate(options, settings.Catalog) is { } invalid)
        {
            return Report(DemoRunStatus.Failed, invalid, null);
        }

        var systemDate = SystemDate(settings);
        var today = options.Today ?? systemDate;
        _run = new DemoRun(options, today);
        if (today > systemDate)
        {
            return Report(DemoRunStatus.Failed, new TypedError("demo.today-in-future", "Today cannot be later than the current date.", "--today", "not-after-system-date"), null);
        }

        // The module set (4.2): resolved against the run's catalog before anything is sent.
        var (scenarioModules, addOns, moduleError) = settings.Catalog.Resolve(settings.Catalog.Scenario(options.Scenario), options.Modules);
        if (moduleError is not null)
        {
            return Report(DemoRunStatus.Failed, moduleError, null);
        }

        var setupStarted = Stopwatch.GetTimestamp();
        if (await target.PrepareAsync(_run, settings, cancellationToken).ConfigureAwait(false) is { } refused)
        {
            return Report(DemoRunStatus.Failed, refused, null);
        }

        _prepare = Stopwatch.GetElapsedTime(setupStarted);
        IReadOnlyList<string>? manifest;
        try
        {
            manifest = await target.FindManifestSourcesAsync(_run, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (!cancellationToken.IsCancellationRequested && e is HttpRequestException or IOException or System.Text.Json.JsonException)
        {
            return Report(DemoRunStatus.Failed, TargetUnavailable(e.Message), null);
        }

        if (Manifest.Compare(_run, manifest) is { } changed)
        {
            return Report(DemoRunStatus.Failed, changed, null);
        }

        // The resume point of a scenario that reads planning (erratum DME29): read once, before the first plan.
        if (manifest is not null && DemoAccess.Makes(_run))
        {
            try
            {
                _resume = new DemoResumePoint(await target.LastIssuedCommandAsync(_run, cancellationToken).ConfigureAwait(false));
            }
            catch (Exception e) when (!cancellationToken.IsCancellationRequested && e is HttpRequestException or IOException or System.Text.Json.JsonException)
            {
                return Report(DemoRunStatus.Failed, TargetUnavailable(e.Message), null);
            }
        }

        IReadOnlyList<string> moduleNames = [.. scenarioModules.Select(DemoCatalog.Name)];
        IDemoPlanner scenario = DemoAccess.Makes(_run)
            ? new ManufacturingCompany(_run, moduleNames, _model, new TargetPlanningReads(target, _run, _resume, settings.OnPlanningRead, cancellationToken))
            : DemoAccess.MovesStock(_run)
                ? new TradingCompany(_run, moduleNames, _model)
                : (IDemoPlanner)new ProjectsCompany(_run, moduleNames);
        _world = new DemoWorld(scenario.IsWorkingDay);
        var contexts = addOns.Select(m => new DemoModuleContext(_run, m, _world)).ToArray();
        DemoRunStatus status;
        TypedError? error = null;
        try
        {
            var setup = await StageAsync(scenario, _run.Start.AddDays(-1), DemoStage.Setup, SetupDrafts(scenario, contexts)).ConfigureAwait(false);
            await CostingAsync(_run.Start.AddDays(-1), setup).ConfigureAwait(false);
            for (var day = _run.Start; day <= _run.Today; day = day.AddDays(1))
            {
                // Add-ons plan their day after the scenario's modules, in dependency order; their plans join each stage
                // after the scenario's, so they never change what the scenario plans (DD70).
                foreach (var context in contexts)
                {
                    context.RunDay(day);
                }

                foreach (var stage in new[] { DemoStage.People, DemoStage.Approvals, DemoStage.Business, DemoStage.Stock, DemoStage.Bank })
                {
                    var results = await StageAsync(scenario, day, stage, scenario.Plans(day, stage), [.. contexts.SelectMany(c => c.Drain(stage))]).ConfigureAwait(false);
                    if (stage == DemoStage.Stock)
                    {
                        // Stage 2c (2.5): the costing pass after the serial stock stage, before the bank stage.
                        await CostingAsync(day, results).ConfigureAwait(false);
                    }
                }

                await StageAsync(scenario, day, DemoStage.Close, scenario.Close(day).Concat(contexts.SelectMany(c => c.Drain(DemoStage.Close)))).ConfigureAwait(false);
            }

            status = DemoRunStatus.Complete;
        }
        catch (StopRun stop)
        {
            status = stop.Status;
            error = stop.Error;
        }

        // What the company's commands wrote, read once for the fingerprints and verify (memory and local, in process). The
        // reading back with the fingerprints and the checks are timed as stages of their own (#916).
        var readBack = Stopwatch.GetTimestamp();
        var snapshot = _sent == 0 ? null : target switch
        {
            MemoryTarget memory => DemoSnapshot.Of(memory, _run),
            LocalTarget local => await DemoSnapshot.OfAsync(local, _run, settings.OnReplayRead, CancellationToken.None).ConfigureAwait(false),
            _ => null,
        };
        DemoFingerprints? fingerprints;
        if (target is ApiTarget api && _sent > 0)
        {
            var (ledger, unread) = await ApiLedgerAsync(api).ConfigureAwait(false);
            fingerprints = new DemoFingerprints(Convert.ToHexStringLower(_planHash.GetCurrentHash()), ledger, null);
            if (unread is not null && status == DemoRunStatus.Complete)
            {
                // Every plan committed, but the ledger could not be read back: the run cannot vouch for its fingerprint.
                status = DemoRunStatus.Failed;
                error = unread;
            }
        }
        else
        {
            fingerprints = Fingerprints(snapshot);
        }

        _snapshot = _sent == 0 ? TimeSpan.Zero : Stopwatch.GetElapsedTime(readBack);
        var verifyStarted = Stopwatch.GetTimestamp();
        var verification = status == DemoRunStatus.Complete && snapshot is not null
            ? await DemoVerifier.VerifyAsync(_run, snapshot, CancellationToken.None, DemoAccess.MovesStock(_run!) ? _model : null).ConfigureAwait(false)
            : null;
        _verify = verification is null ? TimeSpan.Zero : Stopwatch.GetElapsedTime(verifyStarted);
        return Report(status, error, fingerprints, verification, scenario);
    }

    /// <summary>
    /// The costing pass after a stage whose plans moved stock (2.5, stage 2c): after setup one minute after its last plan,
    /// after a stock stage at 14:00 of the day (2.3). Cancellation is checked before a pass, never inside it.
    /// </summary>
    private async Task CostingAsync(DateOnly day, IReadOnlyList<(DateTimeOffset Instant, ExecutionResult Result)> results)
    {
        // Over api the generator waits for the server's quiescence after setup and every stock stage (DD87); in process the
        // pass runs only after a stage that moved stock, since it would commit nothing otherwise.
        if (!DemoAccess.MovesStock(_run!) || (target is not ApiTarget && !DemoCostingPass.Needed(results.Select(r => r.Result))))
        {
            return;
        }

        if (cancellationToken.IsCancellationRequested)
        {
            throw new StopRun(DemoRunStatus.Cancelled, null);
        }

        var instant = day < _run!.Start ? results.Max(r => r.Instant).AddMinutes(1) : DemoRun.Tallinn(day, 14);
        var started = Stopwatch.GetTimestamp();
        try
        {
            if (await target.SettleCostingAsync(_run, [.. results.Select(r => r.Result)], day, LastWorkingDay(day), instant, CancellationToken.None).ConfigureAwait(false) is { } refused)
            {
                throw new StopRun(DemoRunStatus.Failed, refused);
            }
        }
        catch (HttpRequestException e)
        {
            throw new StopRun(DemoRunStatus.Failed, TargetUnavailable("The server's costing could not be read: " + e.Message));
        }
        catch (TaskCanceledException e) when (!cancellationToken.IsCancellationRequested)
        {
            // HttpClient's own timeout (not a cancellation of the run): the server did not answer in time.
            throw new StopRun(DemoRunStatus.Failed, TargetUnavailable("The server's costing could not be read in time: " + e.Message));
        }
        finally
        {
            _costing += Stopwatch.GetElapsedTime(started);
        }
    }

    /// <summary>The last working day of the company calendar on or before <paramref name="day"/> (DME35).</summary>
    private DateOnly LastWorkingDay(DateOnly day)
    {
        for (var i = 0; i < 366 && !_world!.IsWorkingDay(day); i++)
        {
            day = day.AddDays(-1);
        }

        return day;
    }

    /// <summary>The scenario's setup plans, then each add-on's, decided only after the plans before them were applied.</summary>
    private static IEnumerable<PlanDraft> SetupDrafts(IDemoPlanner scenario, IReadOnlyList<DemoModuleContext> contexts)
    {
        foreach (var draft in scenario.Setup())
        {
            yield return draft;
        }

        foreach (var context in contexts)
        {
            foreach (var draft in context.RunSetup())
            {
                yield return draft;
            }
        }
    }

    /// <summary>Takes a committed plan's result into the scenario and the world (add-on plans only into the world).</summary>
    private void Apply(IDemoPlanner scenario, PlanDraft draft, DemoPlan plan, ExecutionResult result)
    {
        _world!.Take(plan);
        _model.Take(result);
        if (!draft.KeepIds)
        {
            scenario.Apply(draft, result);
        }
    }

    /// <summary>
    /// One stage of one day. Serial stages (setup, close) send their plans one at a time and apply each result before the
    /// next plan is decided; parallel stages decide every plan first, run the lanes, and apply after the barrier.
    /// </summary>
    private async Task<IReadOnlyList<(DateTimeOffset Instant, ExecutionResult Result)>> StageAsync(IDemoPlanner scenario, DateOnly day, DemoStage stage, IEnumerable<PlanDraft> drafts, IReadOnlyList<PlanDraft>? addOns = null)
    {
        var started = Stopwatch.GetTimestamp();
        var sent = new List<(DateTimeOffset Instant, ExecutionResult Result)>();
        var timed = stage != DemoStage.Stock;
        try
        {
            if (stage is DemoStage.Setup or DemoStage.Close or DemoStage.Stock)
            {
                // The stock stage (2b, decision 36) is serial like setup and close: each plan is decided after the one
                // before it applied. The scenario's plans come first, then the add-ons'.
                if (stage == DemoStage.Stock && addOns is { Count: > MaxStockPlans })
                {
                    throw new StopRun(DemoRunStatus.Failed, TooManyStockPlans(day, addOns.Count));
                }

                var index = 0;
                foreach (var draft in addOns is null ? drafts : drafts.Concat(addOns))
                {
                    if (stage == DemoStage.Stock && index >= MaxStockPlans)
                    {
                        throw new StopRun(DemoRunStatus.Failed, TooManyStockPlans(day, index + 1));
                    }

                    var instant = stage switch
                    {
                        DemoStage.Setup => DemoRun.Tallinn(day, 8).AddMinutes(index),
                        DemoStage.Stock => DemoRun.Tallinn(day, 13).AddSeconds(10 * index),
                        _ => DemoRun.Tallinn(day, 17).AddMinutes(index),
                    };
                    index++;
                    timed = true;
                    var plan = Finalize(draft, day, stage, instant);
                    if (stage == DemoStage.Stock && _model.Check(plan.Plan.Commands) is { } shortage)
                    {
                        // The guard of 4.6: a line above what the model holds stops the run before the plan is sent.
                        throw new StopRun(DemoRunStatus.Failed, shortage);
                    }

                    if (await SendAsync(plan, instant).ConfigureAwait(false) is { } result)
                    {
                        Apply(scenario, draft, plan, result);
                        sent.Add((instant, result));
                    }

                    // After the access step, every actor must be able to run its per-company commands in the company (2.6).
                    if (plan.Plan.Commands.Any(c => c is NewDay.Host.Identity.AssignRole)
                        && await target.AfterAccessStepAsync(_run!, cancellationToken).ConfigureAwait(false) is { } access)
                    {
                        throw new StopRun(DemoRunStatus.Failed, access);
                    }
                }

                return sent;
            }

            var list = drafts.Concat(addOns ?? []).ToList();
            if (list.Count == 0)
            {
                return sent;
            }

            var at = stage switch
            {
                DemoStage.People => DemoRun.Tallinn(day, 9),
                DemoStage.Approvals => DemoRun.Tallinn(day, 9, 30),
                DemoStage.Business => DemoRun.Tallinn(day, 11),
                _ => DemoRun.Tallinn(day, 15),
            };
            var plans = list.Select(d => (Draft: d, Plan: Finalize(d, day, stage, at))).ToList();
            var results = new ExecutionResult?[plans.Count];
            var lanes = plans.Select((p, i) => (p.Plan.Lane, Index: i))
                .GroupBy(p => p.Lane, StringComparer.Ordinal)
                .Select(g => new Queue<int>(g.Select(p => p.Index)))
                .ToList();
            StopRun? stop = null;

            // Waves: the next plan of up to --parallel lanes is started in lane order and the wave is awaited before the
            // next. A lane's plans stay in order; on the memory target, whose kernel answers synchronously, the sends
            // happen in one fixed order, so a run's send order never depends on thread scheduling.
            while (stop is null && lanes.Any(l => l.Count > 0))
            {
                foreach (var wave in lanes.Where(l => l.Count > 0).Chunk(options.Parallel))
                {
                    var indexes = wave.Select(lane => lane.Dequeue()).ToArray();
                    if (settings.PermuteWave is { } permute)
                    {
                        // Test seam (DD11): the same plans in another order, mapped back to their indexes by plan key.
                        var reordered = permute([.. indexes.Select(i => plans[i].Plan)]);
                        var byPlan = indexes.ToDictionary(i => plans[i].Plan.Key, StringComparer.Ordinal);
                        if (reordered.Count != indexes.Length || reordered.Any(p => !byPlan.ContainsKey(p.Key)) || reordered.Select(p => p.Key).Distinct(StringComparer.Ordinal).Count() != indexes.Length)
                        {
                            throw new InvalidOperationException("PermuteWave must return the same plans of the wave in another order.");
                        }

                        indexes = [.. reordered.Select(p => byPlan[p.Key])];
                    }

                    var sends = indexes.Select(async i =>
                    {
                        try
                        {
                            results[i] = await SendAsync(plans[i].Plan, at).ConfigureAwait(false);
                            return null;
                        }
                        catch (StopRun s)
                        {
                            return s;
                        }
                    }).ToArray();
                    var stops = await Task.WhenAll(sends).ConfigureAwait(false);
                    stop = stops.FirstOrDefault(s => s is not null);
                    if (stop is not null)
                    {
                        break;
                    }
                }
            }

            if (stop is not null)
            {
                throw stop;
            }

            LaneRule(plans.Select((p, i) => (p.Plan, Result: results[i])).Where(p => p.Result is not null).Select(p => (p.Plan, p.Result!)).ToList(), day, stage);
            for (var i = 0; i < plans.Count; i++)
            {
                if (results[i] is { } result)
                {
                    Apply(scenario, plans[i].Draft, plans[i].Plan, result);
                    sent.Add((at, result));
                }
            }

            return sent;
        }
        finally
        {
            if (timed)
            {
                lock (_gate)
                {
                    _stages[stage] = _stages.GetValueOrDefault(stage) + Stopwatch.GetElapsedTime(started);
                }
            }
        }
    }

    private static TypedError TooManyStockPlans(DateOnly day, int plans) => new(
        "demo.plan-too-large",
        $"The stock stage of {day:yyyy-MM-dd} needs more than {MaxStockPlans} plans. The add-ons' plans are counted before the stage is sent and the scenario's own as each is decided, so the run stops before plan {MaxStockPlans + 1} is sent (DTE32).",
        rule: "max-stock-plans-a-day",
        args: new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["day"] = day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            ["plans"] = plans.ToString(CultureInfo.InvariantCulture),
        });

    /// <summary>
    /// The lane rule (2.5): no two lanes of one stage append to the same stream or record or draw from the same number
    /// series. Checked from every plan's result; a breach stops the run with <c>demo.lane-overlap</c>.
    /// </summary>
    private static void LaneRule(IReadOnlyList<(DemoPlan Plan, ExecutionResult Result)> sent, DateOnly day, DemoStage stage)
    {
        var owner = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (plan, result) in sent)
        {
            var touched = result.Events.Select(e => ("stream", e.Stream.ToString()))
                .Concat(result.Records.Select(r => ("record", r.Record.ToString())))
                .Concat(result.Numbers.Select(n => ("series", n.Series)))
                .Distinct();
            foreach (var (kind, item) in touched)
            {
                var key = kind + " " + item;
                if (owner.TryGetValue(key, out var lane) && lane != plan.Lane)
                {
                    throw new StopRun(DemoRunStatus.Failed, new TypedError(
                        "demo.lane-overlap",
                        "Two parallel lanes touched the same stream, record or number series.",
                        rule: "lane-rule",
                        args: new Dictionary<string, string>
                        {
                            ["lanes"] = $"{lane}, {plan.Lane}",
                            [kind] = item,
                            ["day"] = day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                            ["stage"] = stage.ToString(),
                        }));
                }

                owner[key] = plan.Lane;
            }
        }
    }

    /// <summary>Gives a draft its plan id, command ids, provenance and context (1.4, 1.6, 2.1), and adds it to the plan fingerprint.</summary>
    private DemoPlan Finalize(PlanDraft draft, DateOnly day, DemoStage stage, DateTimeOffset instant)
    {
        var run = _run!;
        if (draft.Commands.Count > MaxSteps)
        {
            throw new StopRun(DemoRunStatus.Failed, new TypedError(
                "demo.plan-too-large",
                $"A plan holds at most {MaxSteps} steps (ADR 0032); the scenario must split this lane's day into smaller plans.",
                rule: "max-250-steps",
                args: new Dictionary<string, string>(StringComparer.Ordinal)
                {
                    ["lane"] = draft.Lane,
                    ["planKey"] = draft.Key,
                    ["steps"] = draft.Commands.Count.ToString(CultureInfo.InvariantCulture),
                }));
        }

        var commands = draft.KeepIds
            ? [.. draft.Commands]
            : draft.Commands
                .Select((c, i) => c with { CommandId = CommandId(run, draft.Key, i) })
                .ToArray();
        var plan = new CommandPlan(run.Id(EngineModule, "plan/" + draft.Key), commands);
        var sourceId = draft.Activity == "setup?manifest" ? run.Manifest : $"{run.Scenario}/{draft.Activity}";
        var provenance = new Provenance(draft.Reason, [new SourceReference("demo", sourceId)]) { Vouched = true };
        var company = run.Company;
        var actor = DemoActors.Of(draft.Actor);
        var context = new CommandContext(
            run.Tenant,
            company,
            actor,
            CorrelationId: plan.PlanId,
            OnBehalfOf: draft.Actor == DemoActorRole.Agent ? DemoActors.Accountant : null,
            Provenance: provenance,
            AuthenticationMethods: draft.Actor == DemoActorRole.Agent ? null : ["pwd"],
            SignedInAt: draft.Actor == DemoActorRole.Agent ? null : instant);
        var demoPlan = new DemoPlan(draft.Key, draft.Lane, stage, day, draft.Actor, plan, provenance, context)
        {
            Module = draft.Module,
            ModuleActors = draft.Actors,
        };
        lock (_gate)
        {
            Append(plan.PlanId.ToString("D"));
            Append(draft.Actor.ToString());
            Append(KernelJson.Canonical(provenance));
            foreach (var command in commands)
            {
                Append(command.CommandId.ToString("D"));
                Append(ContractNameAttribute.Of(command.GetType()) ?? command.GetType().Name);
                Append(KernelJson.Canonical(command));
            }
        }

        return demoPlan;
    }

    private void Append(string text) => _planHash.AppendData(Encoding.UTF8.GetBytes(text + "\n"));

    /// <summary>
    /// Checks access, cancellation, the target's own conditions and (with <c>--check-simulate</c>) the simulation, then
    /// executes the plan through the test seam. A plan the policy engine stores for approval is approved by the owner
    /// (1.4), and the approval's result is the plan's. Null when the target leaves the plan out.
    /// </summary>
    private async Task<ExecutionResult?> SendAsync(DemoPlan plan, DateTimeOffset instant)
    {
        if (target.Adjust(plan) is not { } adjusted)
        {
            return null;
        }

        plan = adjusted;

        if (DemoAccess.Check(plan) is { } denied)
        {
            throw new StopRun(DemoRunStatus.Failed, denied);
        }

        if (cancellationToken.IsCancellationRequested)
        {
            throw new StopRun(DemoRunStatus.Cancelled, null);
        }

        if (target.BeforeSend(plan, settings) is { } before)
        {
            throw new StopRun(DemoRunStatus.Failed, before);
        }

        if (target.Skips(plan))
        {
            return null;
        }

        var executed = await ExecuteAsync(plan, instant).ConfigureAwait(false);
        if (executed.Policy is { Level: AutonomyLevel.ApprovalRequired, ApprovalId: { } approval })
        {
            var draft = new PlanDraft(
                plan.Key + "/approve",
                plan.Lane,
                DemoActorRole.Owner,
                "approvals",
                "Approve the request: it matches what we ordered and agreed.",
                [new ApproveApproval(Guid.Empty, approval)]);
            var approve = Finalize(draft, plan.BusinessDate, plan.Stage, instant);
            _ = await SendAsync(approve, instant).ConfigureAwait(false);

            // The approval ran the stored commands with their ids: the plan sent again is a duplicate with that result.
            executed = await ExecuteAsync(plan, instant).ConfigureAwait(false);
            if (executed.Policy is { Level: AutonomyLevel.ApprovalRequired } && !executed.Committed)
            {
                throw Refused(plan, executed);
            }
        }

        return executed;
    }

    private async Task<ExecutionResult> ExecuteAsync(DemoPlan plan, DateTimeOffset instant)
    {
        DemoPlanSender direct = (p, mode, ct) => target.SendAsync(p, mode, instant, ct);
        Task<ExecutionResult> Send(ExecutionMode mode) =>
            settings.Intercept is { } intercept ? intercept(plan, mode, direct, cancellationToken) : direct(plan, mode, cancellationToken);

        ExecutionResult? simulated = null;
        if (options.CheckSimulate)
        {
            // Simulate twice: a simulation that does not repeat itself on unchanged state stops the run before the plan
            // executes; the execution is then compared with it.
            var first = await Send(ExecutionMode.Simulate).ConfigureAwait(false);
            simulated = await Send(ExecutionMode.Simulate).ConfigureAwait(false);
            if (!first.Succeeded || !simulated.Succeeded)
            {
                throw Refused(plan, simulated.Succeeded ? first : simulated);
            }

            if (Outcome(first) != Outcome(simulated))
            {
                throw new StopRun(DemoRunStatus.Failed, Differs(plan, "simulation"));
            }

            if (cancellationToken.IsCancellationRequested)
            {
                throw new StopRun(DemoRunStatus.Cancelled, null);
            }
        }

        var started = Stopwatch.GetTimestamp();
        var result = await Send(ExecutionMode.Execute).ConfigureAwait(false);
        var elapsed = Stopwatch.GetElapsedTime(started);
        _resume.Saw(result);
        lock (_gate)
        {
            _sent++;
            _steps += plan.Plan.Commands.Count;
            var lane = _lanes.GetValueOrDefault(plan.Lane);
            lane.Plans++;
            lane.Elapsed += elapsed;
            if (result.Committed)
            {
                lane.Last = plan.Key;
                if (result.Duplicate)
                {
                    _duplicates++;
                }
                else
                {
                    _committed++;
                }
            }

            _lanes[plan.Lane] = lane;
            _planTimes.Add(new DemoPlanTiming(plan.Key, elapsed));
        }

        // A plan the policy engine stored for approval is not refused: the owner approves it (SendAsync).
        if ((!result.Committed || !result.Succeeded) && result.Policy is not { Level: AutonomyLevel.ApprovalRequired, ApprovalId: not null })
        {
            throw Refused(plan, result);
        }

        if (simulated is not null && !result.Duplicate && Outcome(simulated) != Outcome(result))
        {
            throw new StopRun(DemoRunStatus.Failed, Differs(plan, "execution"));
        }

        return result;
    }

    private static StopRun Refused(DemoPlan plan, ExecutionResult result)
    {
        var args = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["lane"] = plan.Lane,
            ["planKey"] = plan.Key,
            ["errors"] = string.Join("; ", result.Errors.Select(e => $"{e.Code} {e.Field} {e.Rule}: {e.Message}")),
        };
        return new StopRun(DemoRunStatus.Failed, new TypedError(
            "demo.command-refused",
            "A command of the scenario was refused; nothing of that plan was saved. Run again to resume.",
            rule: "kernel-accepts",
            args: args));
    }

    private static TypedError Differs(DemoPlan plan, string what) => new(
        "demo.simulation-differs",
        $"The {what} of a plan differs from its simulation; simulate and execute must run the same code path.",
        rule: "simulate-equals-execute",
        args: new Dictionary<string, string> { ["lane"] = plan.Lane, ["planKey"] = plan.Key });

    /// <summary>What a simulation and its execution must share: per step the command, events, entries, numbers and errors.</summary>
    private static string Outcome(ExecutionResult result) => KernelJson.Canonical(result.Steps.Select(s => new
    {
        command = s.Command.CommandId,
        events = s.Events,
        entries = s.JournalEntries,
        numbers = s.Numbers,
        errors = s.Errors,
    }).ToArray());

    /// <summary>
    /// The ledger fingerprint over the G/L detail route (api); empty, with the failure as <c>demo.target-unavailable</c>,
    /// when the ledger cannot be read.
    /// </summary>
    private async Task<(string Ledger, TypedError? Error)> ApiLedgerAsync(ApiTarget api)
    {
        try
        {
            return (DemoFingerprint.Ledger(await api.LedgerAsync(_run!, CancellationToken.None).ConfigureAwait(false)), null);
        }
        catch (Exception e) when (e is InvalidOperationException or HttpRequestException or IOException or System.Text.Json.JsonException)
        {
            return (string.Empty, TargetUnavailable("The ledger could not be read: " + e.Message));
        }
    }

    private static TypedError TargetUnavailable(string reason) => new(
        "demo.target-unavailable",
        "The server does not answer as a New Day server.",
        "--url",
        "server-answers",
        args: new Dictionary<string, string>(StringComparer.Ordinal) { ["reason"] = reason });

    private DemoFingerprints? Fingerprints(DemoSnapshot? snapshot)
    {
        if (_sent == 0)
        {
            return null;
        }

        var plan = Convert.ToHexStringLower(_planHash.GetCurrentHash());
        if (snapshot is null)
        {
            return new DemoFingerprints(plan, string.Empty, null);
        }

        var (ledger, state) = DemoFingerprint.Of(snapshot, _run!.Company);
        return new DemoFingerprints(plan, ledger, state);
    }

    private DemoRunReport Report(DemoRunStatus status, TypedError? error, DemoFingerprints? fingerprints, DemoVerifyReport? verification = null, IDemoPlanner? scenario = null)
    {
        _watch.Stop();
        var total = _watch.Elapsed;
        var seconds = Math.Max(total.TotalSeconds, 1e-9);
        var lanes = _lanes.OrderBy(l => l.Key, StringComparer.Ordinal).ToArray();
        return new DemoRunReport
        {
            Status = status,
            Error = error,
            Scenario = options.Scenario,
            Seed = options.Seed,
            CompanyName = options.CompanyName,
            Company = new CompanyId(DemoIds.Company(options.CompanyName ?? string.Empty)),
            Today = _run?.Today ?? default,
            Start = _run?.Start ?? default,
            Months = options.Months,
            Scale = options.Scale,
            Target = target.Kind,
            Parallel = options.Parallel,
            Fingerprints = fingerprints,
            PlansSent = _sent,
            PlansCommitted = _committed,
            PlansDuplicate = _duplicates,
            Steps = _steps,
            Lanes = [.. lanes.Select(l => new DemoLaneReport(l.Key, l.Value.Last, l.Value.Plans))],
            RecentBankEntries = scenario?.RecentBankEntries ?? [],
            Substitutions = target is ApiTarget substituted ? substituted.Substitutions : [],
            PendingVendorBankAccounts = target is ApiTarget pending ? pending.PendingVendorBankAccounts : [],
            UnidentifiedBankEntries = scenario?.UnidentifiedBankEntries ?? [],
            Verification = verification,
            Timings = new DemoTimings(
                total,
                [.. lanes.Select(l => new DemoTiming(l.Key, l.Value.Elapsed))],
                [
                    .. (target is LocalTarget ? new[] { new DemoTiming("Prepare", _prepare) } : []),
                    .. _stages.OrderBy(s => s.Key).Select(s => new DemoTiming(s.Key.ToString(), s.Value)),
                    .. (_costing > TimeSpan.Zero ? new[] { new DemoTiming("Costing", _costing) } : []),
                    .. (_snapshot > TimeSpan.Zero ? new[] { new DemoTiming("Snapshot", _snapshot) } : []),
                    .. (_verify > TimeSpan.Zero ? new[] { new DemoTiming("Verify", _verify) } : []),
                ],
                _sent / seconds,
                _steps / seconds,
                [.. _planTimes.OrderByDescending(p => p.Elapsed).ThenBy(p => p.PlanKey, StringComparer.Ordinal).Take(10)]),
        };
    }
}

/// <summary>Ends a run early: refused, failed or cancelled.</summary>
internal sealed class StopRun(DemoRunStatus status, TypedError? error) : Exception(error?.Message ?? status.ToString())
{
    public DemoRunStatus Status { get; } = status;

    public TypedError? Error { get; } = error;
}
