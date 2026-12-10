using System.Reflection;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using static NewDay.Modules.TaxReturns.Tests.TaxReturnTestData;

namespace NewDay.Modules.TaxReturns.Tests.DurableFilingAnswer;

/// <summary>
/// Spec durable-filing-answer §2 and §3 (DF20–DF27, DF30, #312): the filing worker asks the channel by submission id
/// before it submits, so a restart after the authority answered records that answer instead of submitting again; an
/// answer lost on the way back is recovered by asking; a channel that cannot be asked defers the delivery. A "crash" is
/// <see cref="CrashingKernel"/> stopping the process; a "restart" is a new worker instance with the same channel (the
/// authority outlives the worker).
/// </summary>
public sealed class FilingRestartTests
{
    private static readonly TenantId Tenant = TestContexts.Default.Tenant;

    private static TaxFilingWorker Worker(IKernel kernel, InMemoryKernel state, ITaxFilingChannel channel) => new(kernel, state, [channel], Tenant);

    private static TaxFilingWorker Crashing(InMemoryKernel kernel, ITaxFilingChannel channel, CrashPoint crash) => Worker(new CrashingKernel(kernel, crash), kernel, channel);

    private static RecordedEvent LastFiling(InMemoryKernel kernel) => kernel.Log.Last(e => e.Event is TaxReturnFiled or TaxReturnAmended);

    private static TaxFilingResultRecorded[] Results(InMemoryKernel kernel) => [.. kernel.Log.Select(e => e.Event).OfType<TaxFilingResultRecorded>()];

    private static TaxReturnFiling Filing(InMemoryKernel kernel) => Period(kernel, Test, November)!.Filings.Single();

    /// <summary>TEST November filed through the electronic channel <c>fake</c> (pending).</summary>
    private static (InMemoryKernel Kernel, RecordedEvent Trigger) PendingTestNovember()
    {
        var kernel = NovemberKernel();
        Run(kernel, File(Test, November, TestReturnModule.FakeChannel));
        return (kernel, LastFiling(kernel));
    }

    /// <summary>The submission id the worker must use for TEST November filing 1.</summary>
    private static Guid SubmissionId(InMemoryKernel kernel)
    {
        var filed = (TaxReturnFiled)LastFiling(kernel).Event;
        return new TaxFilingSubmission(Tenant, Company, Test, November, 1, TaxFilingKind.Original, filed.Filer, filed.File).SubmissionId;
    }

    // ---------------------------------------------------------------- Ask first

    [Fact]
    public async Task DF20_the_worker_asks_the_channel_before_it_submits()
    {
        // [SCENARIO] DF20: the authority knows nothing: one query, then one submission, in that order.
        var (kernel, trigger) = PendingTestNovember();
        var channel = FakeFilingChannel.Accepting("R-1");
        var id = SubmissionId(kernel);

        var outcome = await Worker(kernel, kernel, channel).HandleAsync(trigger, Ct);

        Assert.Equal(TaxFilingOutcome.Accepted, outcome);
        Assert.Equal([FakeFilingChannel.Find(id), FakeFilingChannel.Submit(id)], channel.Calls);
        Assert.Equal(id, Assert.Single(channel.Submissions).SubmissionId);
        Assert.Equal((TaxFilingStatus.Accepted, "R-1"), (Filing(kernel).Status, Filing(kernel).Reference));
    }

    // ---------------------------------------------------------------- Restart

    [Fact]
    public async Task DF21_a_restart_after_the_authority_accepted_records_the_answer_without_submitting_again()
    {
        // [SCENARIO] DF21: the channel accepted with R-1; the process stopped before vat.record-filing-result committed.
        var (kernel, trigger) = PendingTestNovember();
        var channel = FakeFilingChannel.Accepting("R-1");
        var id = SubmissionId(kernel);

        var crash = await Record.ExceptionAsync(() => Crashing(kernel, channel, CrashPoint.BeforeRecord).HandleAsync(trigger, Ct));

        Assert.IsType<ProcessCrashedException>(crash);
        Assert.Single(channel.Submissions);
        Assert.Empty(Results(kernel));
        Assert.Equal(TaxFilingStatus.Pending, Filing(kernel).Status);

        var outcome = await Worker(kernel, kernel, channel).HandleAsync(trigger, Ct);

        Assert.Equal(TaxFilingOutcome.Accepted, outcome);
        Assert.Single(channel.Submissions);
        Assert.Equal(FakeFilingChannel.Find(id), channel.Calls[^1]);
        Assert.Equal(Json(new TaxFilingResultRecorded(Test, November, 1, TaxFilingOutcome.Accepted, "R-1", [])), Json(Assert.Single(Results(kernel))));
        var audit = kernel.Audit[^1];
        Assert.Equal(("vat.record-filing-result", TaxFilingWorker.Actor, TaxFilingWorker.ResultCommandId(Tenant, trigger)), (audit.CommandName, audit.Actor, audit.CommandId));
        Assert.Equal((TaxFilingStatus.Accepted, "R-1"), (Filing(kernel).Status, Filing(kernel).Reference));
    }

    [Fact]
    public async Task DF21a_a_restart_after_the_authority_rejected_records_the_rejection_without_submitting_again()
    {
        // [SCENARIO] DF21a: the rejection's problems come from the authority's memory, not from a second submission.
        var (kernel, trigger) = PendingTestNovember();
        var channel = FakeFilingChannel.Rejecting("period-closed");

        await Record.ExceptionAsync(() => Crashing(kernel, channel, CrashPoint.BeforeRecord).HandleAsync(trigger, Ct));
        var outcome = await Worker(kernel, kernel, channel).HandleAsync(trigger, Ct);

        Assert.Equal(TaxFilingOutcome.Rejected, outcome);
        Assert.Single(channel.Submissions);
        Assert.Equal(Json(new TaxFilingResultRecorded(Test, November, 1, TaxFilingOutcome.Rejected, null, ["period-closed"])), Json(Assert.Single(Results(kernel))));
        var period = Period(kernel, Test, November)!;
        Assert.Equal((TaxPeriodStatus.Open, TaxFilingStatus.Rejected), (period.Status, period.Filings.Single().Status));
    }

    [Fact]
    public async Task DF21_several_restarts_in_a_row_still_submit_once()
    {
        // [SCENARIO] DF21: three processes stop before recording; the fourth records. One submission in all.
        var (kernel, trigger) = PendingTestNovember();
        var channel = FakeFilingChannel.Accepting("R-1");

        for (var i = 0; i < 3; i++)
        {
            await Record.ExceptionAsync(() => Crashing(kernel, channel, CrashPoint.BeforeRecord).HandleAsync(trigger, Ct));
        }

        await Worker(kernel, kernel, channel).HandleAsync(trigger, Ct);

        Assert.Single(channel.Submissions);
        Assert.Single(Results(kernel));
        Assert.Equal(TaxFilingStatus.Accepted, Filing(kernel).Status);
    }

    [Fact]
    public async Task DF22_a_restart_after_the_answer_was_recorded_submits_and_records_nothing()
    {
        // [SCENARIO] DF22: the record committed, then the process stopped before the delivery was acknowledged (K37).
        var (kernel, trigger) = PendingTestNovember();
        var channel = FakeFilingChannel.Accepting("R-1");

        await Record.ExceptionAsync(() => Crashing(kernel, channel, CrashPoint.AfterRecord).HandleAsync(trigger, Ct));
        Assert.Single(Results(kernel));
        var outcome = await Worker(kernel, kernel, channel).HandleAsync(trigger, Ct);

        Assert.Null(outcome);
        Assert.Single(channel.Submissions);
        Assert.Single(Results(kernel));
    }

    // ---------------------------------------------------------------- Lost answers and failing channels

    private static async Task<Exception?> DeliverAsync(InMemoryKernel kernel, RecordedEvent trigger, ITaxFilingChannel channel) =>
        await Record.ExceptionAsync(() => Worker(kernel, kernel, channel).HandleAsync(trigger, Ct));

    [Fact]
    public async Task DF23_an_answer_lost_on_the_way_back_is_recovered_by_asking()
    {
        // [SCENARIO] DF23: the authority accepted, the call threw (a plain exception: Unknown); the worker asks and records
        // the acceptance, not failed.
        var (kernel, trigger) = PendingTestNovember();
        var channel = FakeFilingChannel.Accepting("R-1");
        channel.LoseAnswers = true;
        var id = SubmissionId(kernel);

        var outcome = await Worker(kernel, kernel, channel).HandleAsync(trigger, Ct);

        Assert.Equal(TaxFilingOutcome.Accepted, outcome);
        Assert.Single(channel.Submissions);
        Assert.Equal([FakeFilingChannel.Find(id), FakeFilingChannel.Submit(id), FakeFilingChannel.Find(id)], channel.Calls);
        Assert.Equal(Json(new TaxFilingResultRecorded(Test, November, 1, TaxFilingOutcome.Accepted, "R-1", [])), Json(Assert.Single(Results(kernel))));
        Assert.Equal((TaxFilingStatus.Accepted, "R-1"), (Filing(kernel).Status, Filing(kernel).Reference));
    }

    [Fact]
    public async Task DF23a_a_lost_answer_that_cannot_be_asked_about_defers_and_the_next_delivery_records_it()
    {
        // [SCENARIO] DF23a: the authority has the file; the call failed (Unknown) and every query about it fails. Recording
        // failed would let the person file again, so the delivery is deferred.
        var (kernel, trigger) = PendingTestNovember();
        var channel = FakeFilingChannel.Accepting("R-1");
        channel.LoseAnswers = true;
        channel.QueriesFailAfterSubmission = true;
        var log = kernel.Log.Count;

        var deferred = await DeliverAsync(kernel, trigger, channel);

        Assert.IsType<TaxFilingDeferredException>(deferred);
        Assert.Single(channel.Submissions);
        Assert.Equal(log, kernel.Log.Count);
        Assert.Equal(TaxFilingStatus.Pending, Filing(kernel).Status);

        // Still unreachable for queries: the next delivery may not submit again either.
        Assert.IsType<TaxFilingDeferredException>(await DeliverAsync(kernel, trigger, channel));
        Assert.Single(channel.Submissions);

        channel.LoseAnswers = false;
        channel.QueriesFailAfterSubmission = false;
        var outcome = await Worker(kernel, kernel, channel).HandleAsync(trigger, Ct);

        Assert.Equal(TaxFilingOutcome.Accepted, outcome);
        Assert.Single(channel.Submissions);
        Assert.Equal(Json(new TaxFilingResultRecorded(Test, November, 1, TaxFilingOutcome.Accepted, "R-1", [])), Json(Assert.Single(Results(kernel))));
    }

    [Fact]
    public async Task DF23b_a_submission_in_progress_defers_until_the_authority_answers()
    {
        // [SCENARIO] DF23b: the authority received the file but has not answered; the query says InProgress.
        var (kernel, trigger) = PendingTestNovember();
        var channel = FakeFilingChannel.Accepting("R-1");
        channel.Slow = true;
        var id = SubmissionId(kernel);

        Assert.IsType<TaxFilingDeferredException>(await DeliverAsync(kernel, trigger, channel));
        Assert.IsType<TaxFilingDeferredException>(await DeliverAsync(kernel, trigger, channel));

        Assert.Single(channel.Submissions);
        Assert.Empty(Results(kernel));
        Assert.Equal(TaxFilingStatus.Pending, Filing(kernel).Status);
        Assert.Equal(FakeFilingChannel.Find(id), channel.Calls[^1]);

        channel.FinishProcessing();
        var outcome = await Worker(kernel, kernel, channel).HandleAsync(trigger, Ct);

        Assert.Equal(TaxFilingOutcome.Accepted, outcome);
        Assert.Single(channel.Submissions);
        Assert.Equal((TaxFilingStatus.Accepted, "R-1"), (Filing(kernel).Status, Filing(kernel).Reference));
    }

    [Fact]
    public async Task DF24_a_channel_that_knows_nothing_was_received_records_a_failure()
    {
        // [SCENARIO] DF24: NotReceived is definite: K39 unchanged, failed with channel-error; nothing reached the authority.
        var (kernel, trigger) = PendingTestNovember();
        var channel = FakeFilingChannel.Throwing();
        var id = SubmissionId(kernel);

        var outcome = await Worker(kernel, kernel, channel).HandleAsync(trigger, Ct);

        Assert.Equal(TaxFilingOutcome.Failed, outcome);
        Assert.Equal([FakeFilingChannel.Find(id), FakeFilingChannel.Submit(id)], channel.Calls.Take(2));
        Assert.Single(channel.Attempts);
        Assert.Empty(channel.Submissions);
        Assert.Equal(["channel-error"], Assert.Single(Results(kernel)).Problems);
        Assert.Equal(TaxFilingStatus.Failed, Filing(kernel).Status);
    }

    /// <summary>A channel whose submissions fail with an unknown delivery and never reach the authority, which knows nothing.</summary>
    private sealed class UnknownDeliveryChannel : ITaxFilingChannel
    {
        public int Attempts { get; private set; }

        public string Code => TestReturnModule.FakeChannel;

        public Task<TaxFilingReceipt> SubmitAsync(TaxFilingSubmission submission, CancellationToken cancellationToken)
        {
            Attempts++;
            throw new TaxFilingSubmissionException(TaxFilingDelivery.Unknown, "Timed out.");
        }

        public Task<TaxFilingLookup> FindAsync(TaxFilingSubmission submission, CancellationToken cancellationToken) => Task.FromResult(TaxFilingLookup.Unknown);
    }

    [Fact]
    public async Task DF24a_an_unknown_delivery_is_never_recorded_as_failed()
    {
        // [SCENARIO] DF24a: only NotReceived (definite) may become a recorded failure; Unknown defers.
        var (kernel, trigger) = PendingTestNovember();
        var channel = new UnknownDeliveryChannel();
        var log = kernel.Log.Count;

        var deferred = await DeliverAsync(kernel, trigger, channel);

        Assert.IsType<TaxFilingDeferredException>(deferred);
        Assert.Equal(1, channel.Attempts);
        Assert.Equal(log, kernel.Log.Count);
        Assert.Equal(TaxFilingStatus.Pending, Filing(kernel).Status);
    }

    [Fact]
    public async Task DF25_a_channel_that_cannot_be_asked_defers_without_submitting_or_recording()
    {
        // [SCENARIO] DF25: neither a submission nor a recorded failure could be right, so the delivery is retried.
        var (kernel, trigger) = PendingTestNovember();
        var channel = FakeFilingChannel.Accepting("R-1");
        channel.QueriesFail = true;
        var log = kernel.Log.Count;

        var deferred = await DeliverAsync(kernel, trigger, channel);

        Assert.IsType<TaxFilingDeferredException>(deferred);
        Assert.Empty(channel.Attempts);
        Assert.Equal(log, kernel.Log.Count);
        Assert.Equal(TaxFilingStatus.Pending, Filing(kernel).Status);

        channel.QueriesFail = false;
        var outcome = await Worker(kernel, kernel, channel).HandleAsync(trigger, Ct);

        Assert.Equal(TaxFilingOutcome.Accepted, outcome);
        Assert.Single(channel.Submissions);
        Assert.Single(Results(kernel));
    }

    [Fact]
    public async Task DF25_no_channel_implementation_still_records_unavailable()
    {
        // [SCENARIO] DF25 with K39: nothing to ask, nothing submitted; failed with channel-unavailable.
        var (kernel, trigger) = PendingTestNovember();

        var outcome = await new TaxFilingWorker(kernel, kernel, [], Tenant).HandleAsync(trigger, Ct);

        Assert.Equal(TaxFilingOutcome.Failed, outcome);
        Assert.Equal(["channel-unavailable"], Assert.Single(Results(kernel)).Problems);
    }

    // ---------------------------------------------------------------- Estonia: the local fake

    /// <summary>Counts what reaches the local fake; the fake itself is the authority and outlives the worker.</summary>
    private sealed class CountingChannel(ITaxFilingChannel inner) : ITaxFilingChannel
    {
        public List<TaxFilingSubmission> Submissions { get; } = [];

        public string Code => inner.Code;

        public Task<TaxFilingReceipt> SubmitAsync(TaxFilingSubmission submission, CancellationToken cancellationToken)
        {
            Submissions.Add(submission);
            return inner.SubmitAsync(submission, cancellationToken);
        }

        public Task<TaxFilingLookup> FindAsync(TaxFilingSubmission submission, CancellationToken cancellationToken) => inner.FindAsync(submission, cancellationToken);
    }

    [Fact]
    public async Task DF26_a_KMD_restart_with_the_local_fake_records_its_answer_without_submitting_again()
    {
        // [SCENARIO] DF26.
        var kernel = NewKernel(TaxReturnTestData.Modules(), NovemberDocuments());
        var filed = Filed(Run(kernel, File(Kmd, November, KmdReturn.ChannelCode)));
        var trigger = kernel.Log.Last(e => e.Event is TaxReturnFiled);
        var channel = new CountingChannel(new LocalEmtaFilingChannel());

        var crash = await Record.ExceptionAsync(() => Crashing(kernel, channel, CrashPoint.BeforeRecord).HandleAsync(trigger, Ct));
        Assert.IsType<ProcessCrashedException>(crash);
        Assert.Single(channel.Submissions);
        var outcome = await Worker(kernel, kernel, channel).HandleAsync(trigger, Ct);

        Assert.Equal(TaxFilingOutcome.Accepted, outcome);
        Assert.Single(channel.Submissions);
        var filing = Period(kernel, Kmd, November)!.Filings.Single();
        Assert.Equal((TaxFilingStatus.Accepted, "LOCAL-" + filed.File.Hash["sha256:".Length..][..12]), (filing.Status, filing.Reference));
        Assert.Single(Results(kernel));
    }

    private static TaxFilingSubmission KmdSubmission(TaxReturnFiled filed, int filingNo, string? content = null)
    {
        var text = content ?? filed.File.Content;
        return new TaxFilingSubmission(Tenant, Company, Kmd, filed.PeriodStart, filingNo, TaxFilingKind.Original, filed.Filer, filed.File with { Content = text, Hash = Sha256(text) });
    }

    [Fact]
    public async Task DF27_the_local_fake_answers_a_query_from_what_it_received_and_nothing_else()
    {
        // [SCENARIO] DF27: unknown → Unknown; a received submission → Answered with the same receipt, accepted or
        // rejected; another filing of the same company and period → Unknown (never by company or period); another
        // instance (another process) → Unknown.
        var filed = Filed(Run(NewKernel(TaxReturnTestData.Modules(), NovemberDocuments()), File(Kmd, November)));
        var channel = new LocalEmtaFilingChannel();
        var accepted = KmdSubmission(filed, 1);
        var kmd5 = KmdSubmission(filed, 2, filed.File.Content.Replace("<version>KMD6</version>", "<version>KMD5</version>", StringComparison.Ordinal));
        var third = KmdSubmission(filed, 3, filed.File.Content + "\n");
        Assert.NotEqual(accepted.SubmissionId, kmd5.SubmissionId);

        Assert.Equal(TaxFilingLookupState.Unknown, (await channel.FindAsync(accepted, Ct)).State);

        var acceptance = await channel.SubmitAsync(accepted, Ct);
        var rejection = await channel.SubmitAsync(kmd5, Ct);

        Assert.Equal(TaxFilingOutcome.Accepted, acceptance.Outcome);
        Assert.Equal(TaxFilingOutcome.Rejected, rejection.Outcome);
        Assert.Contains("version", rejection.Problems);
        Assert.Equal(Json(TaxFilingLookup.Answered(acceptance)), Json(await channel.FindAsync(accepted, Ct)));
        Assert.Equal(Json(TaxFilingLookup.Answered(rejection)), Json(await channel.FindAsync(kmd5, Ct)));
        Assert.Equal(Json(TaxFilingLookup.Answered(acceptance)), Json(await channel.FindAsync(accepted, Ct)));
        Assert.Equal(TaxFilingLookupState.Unknown, (await channel.FindAsync(third, Ct)).State);
        Assert.Equal(TaxFilingLookupState.Unknown, (await new LocalEmtaFilingChannel().FindAsync(accepted, Ct)).State);
    }

    // ---------------------------------------------------------------- The worker keeps nothing

    [Fact]
    public void DF31_the_worker_has_no_static_state_that_can_change()
    {
        // [SCENARIO] DF31: only constants and read-only fields of immutable types; no cache shared between instances.
        var fields = typeof(TaxFilingWorker).GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);

        Assert.All(fields, f =>
        {
            Assert.True(f.IsLiteral || f.IsInitOnly, $"{f.Name} is a static field that can be reassigned.");
            var mutableCollection = f.FieldType != typeof(string) && typeof(System.Collections.IEnumerable).IsAssignableFrom(f.FieldType)
                && !f.FieldType.FullName!.StartsWith("System.Collections.Immutable.", StringComparison.Ordinal)
                && !f.FieldType.FullName!.StartsWith("System.Collections.Frozen.", StringComparison.Ordinal);
            Assert.False(mutableCollection, $"{f.Name} is a static collection of type {f.FieldType}.");
        });
    }

    // ---------------------------------------------------------------- Contracts

    [Fact]
    public void DF30_the_catalog_has_the_pending_event_the_internal_command_and_the_error()
    {
        // [SCENARIO] DF30.
        var catalog = ModuleCatalog.Build(TaxReturnTestData.Modules());

        Assert.Equal("vat.settlement-reversal-pending", catalog.Events[typeof(TaxSettlementReversalPending)]);
        Assert.Equal("vat.post-settlement-reversal", catalog.Commands[typeof(PostTaxSettlementReversal)]);
        foreach (var type in new[] { typeof(TaxSettlementReversalPending), typeof(PostTaxSettlementReversal) })
        {
            Assert.Equal(["en", "et"], type.GetCustomAttributes<LabelAttribute>().Select(l => l.Language).Order(StringComparer.Ordinal));
        }

        Assert.True(typeof(PostTaxSettlementReversal).IsDefined(typeof(InternalCommandAttribute), inherit: false));
        var parameters = typeof(PostTaxSettlementReversal).GetConstructors().Single().GetParameters().Where(p => p.Name != "CommandId");
        Assert.All(parameters, p => Assert.Equal(["en", "et"], p.GetCustomAttributes<LabelAttribute>().Select(l => l.Language).Order(StringComparer.Ordinal)));

        var field = typeof(TaxReturnErrors).GetField(nameof(TaxReturnErrors.ReversalNotPending))!;
        Assert.Equal(["en", "et"], field.GetCustomAttributes<TextAttribute>().Select(t => t.Language).Order(StringComparer.Ordinal));
        Assert.Equal(["en", "et"], field.GetCustomAttributes<NextStepAttribute>().Select(t => t.Language).Order(StringComparer.Ordinal));
    }
}
