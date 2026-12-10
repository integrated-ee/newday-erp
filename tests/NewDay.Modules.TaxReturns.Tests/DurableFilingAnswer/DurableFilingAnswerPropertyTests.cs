using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using static NewDay.Modules.TaxReturns.Tests.Settlement.SettlementTestData;
using static NewDay.Modules.TaxReturns.Tests.TaxReturnTestData;

namespace NewDay.Modules.TaxReturns.Tests.DurableFilingAnswer;

/// <summary>
/// The invariants of spec durable-filing-answer (#312), CsCheck in memory. DF40: whatever the interleaving of
/// deliveries, crashes, lost answers, failing queries and restarts, the authority receives at most one submission per
/// submission id, every delivery ends as expected (completed, crashed or deferred), and in the end every filing carries
/// exactly the authority's answer. DF41: the answer to a pending KMD filing always commits,
/// and a void filing's settlement is reversed exactly once, on the first open date on or after the period end, as soon
/// as one exists.
/// </summary>
public sealed class DurableFilingAnswerPropertyTests
{
    private static readonly TenantId Tenant = TestContexts.Default.Tenant;

    private static readonly DateOnly September = new(2026, 9, 1);

    private static readonly DateOnly January2027 = new(2027, 1, 1);

    /// <summary>The periods of TEST filed through the electronic channel in DF40.</summary>
    private static readonly DateOnly[] Periods = [September, October, November, December];

    /// <summary>What happens to one delivery attempt of a filing event.</summary>
    public enum Attempt
    {
        /// <summary>The delivery runs to its end.</summary>
        Clean,

        /// <summary>The process stops before the answer is recorded.</summary>
        CrashBeforeRecord,

        /// <summary>The process stops after the answer was recorded, before the delivery is acknowledged.</summary>
        CrashAfterRecord,

        /// <summary>The authority receives the file and answers, but the answer is lost on the way back.</summary>
        LostAnswer,

        /// <summary>The authority cannot be asked.</summary>
        QueryFails,

        /// <summary>The answer is lost on the way back and every query about a received submission fails.</summary>
        LostAnswerThenQueryFails,
    }

    /// <summary>One delivery: the period's filing event, what happens to it, and whether the worker restarted before it.</summary>
    public sealed record Delivery(int Period, Attempt Attempt, bool Restart);

    /// <summary>A DF40 case: the authority's answer per period (true accepts) and the deliveries, in order.</summary>
    public sealed record RestartCase(bool[] Accepts, Delivery[] Deliveries);

    private static readonly Gen<RestartCase> RestartCaseGen =
        Gen.Select(
            Gen.Bool.Array[Periods.Length],
            Gen.Select(Gen.Int[0, Periods.Length - 1], Gen.Enum<Attempt>(), Gen.Bool, (p, a, r) => new Delivery(p, a, r)).Array[0, 14],
            (accepts, deliveries) => new RestartCase(accepts, deliveries));

    /// <summary>A kernel whose crash point can change between deliveries, so a worker instance survives a delivery that did not crash.</summary>
    private sealed class SwitchableCrashingKernel(IKernel inner) : IKernel
    {
        public CrashPoint Crash { get; set; }

        public Task<ExecutionResult> SimulateAsync(CommandContext context, CommandPlan plan, CancellationToken cancellationToken = default) =>
            inner.SimulateAsync(context, plan, cancellationToken);

        public Task<ExecutionResult> ExecuteAsync(CommandContext context, CommandPlan plan, CancellationToken cancellationToken = default) =>
            new CrashingKernel(inner, Crash).ExecuteAsync(context, plan, cancellationToken);
    }

    private static void AtMostOneSubmissionPerSubmissionId(FakeFilingChannel channel) =>
        Assert.All(channel.Submissions.GroupBy(s => s.SubmissionId), g => Assert.Single(g));

    /// <summary>The exception a delivery must end with: none when the filing was no longer pending or the delivery completes.</summary>
    private static Type? ExpectedException(Attempt attempt, bool pending) => !pending ? null : attempt switch
    {
        Attempt.CrashBeforeRecord or Attempt.CrashAfterRecord => typeof(ProcessCrashedException),
        Attempt.QueryFails or Attempt.LostAnswerThenQueryFails => typeof(TaxFilingDeferredException),
        _ => null,
    };

    [Fact]
    public async Task DF40_whatever_crashes_and_restarts_interleave_each_filing_is_submitted_at_most_once() =>
        await RestartCaseGen.SampleAsync(
            async c =>
            {
                // [INVARIANT] DF40: at most one submission per submission id, at every point.
                var kernel = NovemberKernel();
                var triggers = new RecordedEvent[Periods.Length];
                for (var p = 0; p < Periods.Length; p++)
                {
                    Run(kernel, File(Test, Periods[p], TestReturnModule.FakeChannel));
                    triggers[p] = kernel.Log.Last(e => e.Event is TaxReturnFiled);
                }

                var channel = new FakeFilingChannel(s => c.Accepts[Array.IndexOf(Periods, s.PeriodStart)]
                    ? new TaxFilingReceipt(TaxFilingOutcome.Accepted, "R-" + s.PeriodStart.ToString("yyyyMM", System.Globalization.CultureInfo.InvariantCulture), [])
                    : new TaxFilingReceipt(TaxFilingOutcome.Rejected, null, ["refused-" + s.PeriodStart.Month.ToString(System.Globalization.CultureInfo.InvariantCulture)]));
                var crashing = new SwitchableCrashingKernel(kernel);
                var worker = new TaxFilingWorker(crashing, kernel, [channel], Tenant);

                foreach (var delivery in c.Deliveries)
                {
                    if (delivery.Restart)
                    {
                        worker = new TaxFilingWorker(crashing, kernel, [channel], Tenant);
                    }

                    crashing.Crash = delivery.Attempt switch
                    {
                        Attempt.CrashBeforeRecord => CrashPoint.BeforeRecord,
                        Attempt.CrashAfterRecord => CrashPoint.AfterRecord,
                        _ => CrashPoint.None,
                    };
                    channel.LoseAnswers = delivery.Attempt is Attempt.LostAnswer or Attempt.LostAnswerThenQueryFails;
                    channel.QueriesFail = delivery.Attempt == Attempt.QueryFails;
                    channel.QueriesFailAfterSubmission = delivery.Attempt == Attempt.LostAnswerThenQueryFails;
                    var pending = Period(kernel, Test, Periods[delivery.Period])!.Filings.Single().Status == TaxFilingStatus.Pending;
                    var exception = await Record.ExceptionAsync(() => worker.HandleAsync(triggers[delivery.Period], Ct));
                    Assert.Equal(ExpectedException(delivery.Attempt, pending), exception?.GetType());
                    if (delivery.Attempt is Attempt.CrashBeforeRecord or Attempt.CrashAfterRecord)
                    {
                        // The process stopped: whatever the worker kept in memory is gone.
                        worker = new TaxFilingWorker(crashing, kernel, [channel], Tenant);
                    }

                    AtMostOneSubmissionPerSubmissionId(channel);
                }

                // A final delivery of every filing event, without crashes, after a restart.
                crashing.Crash = CrashPoint.None;
                channel.LoseAnswers = false;
                channel.QueriesFail = false;
                channel.QueriesFailAfterSubmission = false;
                worker = new TaxFilingWorker(crashing, kernel, [channel], Tenant);
                foreach (var trigger in triggers)
                {
                    await worker.HandleAsync(trigger, Ct);
                }

                AtMostOneSubmissionPerSubmissionId(channel);
                Assert.Equal(Periods, channel.Submissions.Select(s => s.PeriodStart).Order());
                var results = kernel.Log.Select(e => e.Event).OfType<TaxFilingResultRecorded>().ToArray();
                for (var p = 0; p < Periods.Length; p++)
                {
                    var answer = channel.Submissions.Single(s => s.PeriodStart == Periods[p]);
                    var recorded = Assert.Single(results, r => r.PeriodStart == Periods[p]);
                    var expected = c.Accepts[p]
                        ? new TaxFilingResultRecorded(Test, Periods[p], 1, TaxFilingOutcome.Accepted, "R-" + Periods[p].ToString("yyyyMM", System.Globalization.CultureInfo.InvariantCulture), [])
                        : new TaxFilingResultRecorded(Test, Periods[p], 1, TaxFilingOutcome.Rejected, null, ["refused-" + Periods[p].Month.ToString(System.Globalization.CultureInfo.InvariantCulture)]);
                    Assert.Equal(Json(expected), Json(recorded));
                    Assert.Equal(c.Accepts[p] ? TaxFilingStatus.Accepted : TaxFilingStatus.Rejected, Period(kernel, Test, Periods[p])!.Filings.Single().Status);
                    Assert.Equal(1, answer.FilingNo);
                }

                ReplayAssert.RebuildsIdenticalState(kernel);
            },
            iter: 40,
            print: c => Json(c));

    /// <summary>What may open a date after the answer was recorded.</summary>
    public enum Opening
    {
        /// <summary><c>period.reopen</c> October.</summary>
        ReopenOctober,

        /// <summary><c>period.reopen</c> November.</summary>
        ReopenNovember,

        /// <summary><c>period.reopen</c> December.</summary>
        ReopenDecember,

        /// <summary><c>company.open-fiscal-year</c> 2027.</summary>
        OpenYear2027,
    }

    /// <summary>A DF41 case: the periods closed before the answer, the answer, and the openings afterwards, in order.</summary>
    public sealed record ReversalCase(bool CloseOctober, bool CloseNovember, bool CloseDecember, TaxFilingOutcome Outcome, Opening[] Openings);

    private static readonly Gen<ReversalCase> ReversalCaseGen =
        Gen.Select(Gen.Bool, Gen.Bool, Gen.Bool, Gen.Enum<TaxFilingOutcome>(), Gen.Int[0, 1000].Array[4], Gen.Int[0, 4], (oct, nov, dec, outcome, keys, count) =>
            new ReversalCase(oct, nov, dec, outcome, [.. Enum.GetValues<Opening>().Zip(keys).OrderBy(z => z.Second).Select(z => z.First).Take(count)]));

    /// <summary>The first open date on or after 30 Nov in the model, or null.</summary>
    private static DateOnly? FirstOpen(bool novemberOpen, bool decemberOpen, bool year2027) =>
        novemberOpen ? Nov(30) : decemberOpen ? Dec(1) : year2027 ? January2027 : null;

    /// <summary>Simulates, then executes; both must agree and the execution must commit.</summary>
    private static ExecutionResult SimulateThenRun(InMemoryKernel kernel, Command command, CommandContext? context = null)
    {
        var simulated = Simulate(kernel, command, context);
        var executed = Try(kernel, command, context);
        Assert.True(executed.Committed && executed.Succeeded, $"{ContractNameAttribute.Of(command.GetType())} must commit, but got {Json(executed.Errors)}");
        Assert.Equal(Json(EventsOf(simulated)), Json(EventsOf(executed)));
        Assert.Equal(
            Json(simulated.JournalEntries.Select(e => new { e.PostingDate, e.DocumentNo, Lines = LinesOf(e) })),
            Json(executed.JournalEntries.Select(e => new { e.PostingDate, e.DocumentNo, Lines = LinesOf(e) })));
        return executed;
    }

    [Fact]
    public void DF41_the_answer_always_commits_and_a_void_filings_reversal_posts_exactly_once_as_soon_as_a_date_is_open() =>
        ReversalCaseGen.Sample(
            c =>
            {
                // [INVARIANT] DF41.
                var kernel = KmdNovember();
                Run(kernel, File(Kmd, November, KmdReturn.ChannelCode));
                var (octoberOpen, novemberOpen, decemberOpen, year2027) = (!c.CloseOctober, !c.CloseNovember, !c.CloseDecember, false);
                if (c.CloseDecember)
                {
                    Run(kernel, new ClosePeriod(Id(), December));
                }

                if (c.CloseNovember)
                {
                    Run(kernel, new ClosePeriod(Id(), November));
                }

                if (c.CloseOctober)
                {
                    Run(kernel, new ClosePeriod(Id(), October));
                }

                var voided = c.Outcome != TaxFilingOutcome.Accepted;
                var answer = SimulateThenRun(
                    kernel,
                    new RecordTaxFilingResult(Id(), Kmd, November, 1, c.Outcome, voided ? null : "LOCAL-000000000001", voided ? ["x"] : null),
                    As(ActorKind.System));

                var reversed = false;
                void Check(ExecutionResult step, bool firstStep)
                {
                    var date = FirstOpen(novemberOpen, decemberOpen, year2027);
                    var reversal = step.Events.Select(e => e.Event).OfType<TaxSettlementReversed>().SingleOrDefault();
                    if (voided && !reversed && date is { } posting)
                    {
                        Assert.NotNull(reversal);
                        Assert.Equal((posting, "KMD-2026-11-1"), (reversal.PostingDate, reversal.DocumentNo));
                        Assert.Equal(Json(Negated(NovemberLines())), Json(reversal.Lines));
                        OneEntry(step, posting, "KMD-2026-11-1", Negated(NovemberLines()));
                        reversed = true;
                    }
                    else
                    {
                        Assert.Null(reversal);
                        Assert.Empty(step.JournalEntries);
                    }

                    var pendingEvents = step.Events.Select(e => e.Event).OfType<TaxSettlementReversalPending>().Count();
                    Assert.Equal(firstStep && voided && date is null ? 1 : 0, pendingEvents);
                    var settlement = Assert.Single(Period(kernel, Kmd, November)!.Settlements!);
                    Assert.Equal((voided && !reversed, reversed), (settlement.ReversalPending, settlement.Reversed));
                    Assert.Equal(reversed ? (609.60m, -585.00m, -312.00m, 0.00m) : (0.00m, 0.00m, 0.00m, -287.40m), Balances(kernel));
                }

                Check(answer, firstStep: true);
                foreach (var opening in c.Openings)
                {
                    Command? command = opening switch
                    {
                        Opening.ReopenOctober when !octoberOpen => new ReopenPeriod(Id(), October),
                        Opening.ReopenNovember when !novemberOpen => new ReopenPeriod(Id(), November),
                        Opening.ReopenDecember when !decemberOpen => new ReopenPeriod(Id(), December),
                        Opening.OpenYear2027 when !year2027 => new OpenFiscalYear(Id(), January2027),
                        _ => null,
                    };
                    if (command is null)
                    {
                        continue;
                    }

                    var step = SimulateThenRun(kernel, command);
                    (octoberOpen, novemberOpen, decemberOpen, year2027) = opening switch
                    {
                        Opening.ReopenOctober => (true, novemberOpen, decemberOpen, year2027),
                        Opening.ReopenNovember => (octoberOpen, true, decemberOpen, year2027),
                        Opening.ReopenDecember => (octoberOpen, novemberOpen, true, year2027),
                        _ => (octoberOpen, novemberOpen, decemberOpen, true),
                    };
                    Check(step, firstStep: false);
                }

                Assert.True(kernel.Log.Select(e => e.Event).OfType<TaxSettlementReversed>().Count() <= 1);
                Assert.Equal(voided ? TaxPeriodStatus.Open : TaxPeriodStatus.Filed, Period(kernel, Kmd, November)!.Status);
                LedgerAssert.Balanced(kernel);
                ReplayAssert.RebuildsIdenticalState(kernel);
            },
            iter: 40,
            print: c => Json(c));
}
