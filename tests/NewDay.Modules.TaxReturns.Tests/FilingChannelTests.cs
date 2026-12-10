using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.TaxReturns.Tests.TaxReturnTestData;

namespace NewDay.Modules.TaxReturns.Tests;

/// <summary>
/// Spec slice-3/tax-returns §4 (K35–K43): an electronic filing is pending until the filing worker, after commit,
/// submits the stored file through the channel's I/O and records the answer as the system actor. Rejected and failed
/// filings are void; a manual filing involves no worker.
/// </summary>
public sealed class FilingChannelTests
{
    private static readonly TenantId Tenant = TestContexts.Default.Tenant;

    private static TaxFilingWorker Worker(InMemoryKernel kernel, params ITaxFilingChannel[] channels) => new(kernel, kernel, channels, Tenant);

    private static RecordedEvent LastFiling(InMemoryKernel kernel) => kernel.Log.Last(e => e.Event is TaxReturnFiled or TaxReturnAmended);

    private static TaxFilingResultRecorded[] Results(InMemoryKernel kernel) => [.. kernel.Log.Select(e => e.Event).OfType<TaxFilingResultRecorded>()];

    [Fact]
    public void K35_an_electronic_filing_is_pending_and_counts_as_filed()
    {
        // [SCENARIO] K35: filed through channel fake; a posting into November now raises an amendment.
        var kernel = NovemberKernel();

        var filed = Filed(Run(kernel, File(Test, November, TestReturnModule.FakeChannel)));
        var late = Run(kernel, SaleDated(CustomerC, Dec(10), Nov(28), Services(1m, 500.00m)));

        Assert.Equal((TestReturnModule.FakeChannel, TaxFilingStatus.Pending), (filed.Channel, filed.Status));
        var period = Period(kernel, Test, November)!;
        Assert.Equal((TaxPeriodStatus.Filed, TaxFilingStatus.Pending), (period.Status, period.Filings.Single().Status));
        Assert.Single(late.Events, e => e.Event is TaxReturnAmendmentDue);
    }

    [Fact]
    public async Task K36_the_worker_submits_the_stored_file_and_records_the_acceptance_as_the_system()
    {
        // [SCENARIO] K36: accepted with reference R-1.
        var kernel = NovemberKernel();
        var filed = Filed(Run(kernel, File(Test, November, TestReturnModule.FakeChannel)));
        var trigger = LastFiling(kernel);
        var channel = FakeFilingChannel.Accepting("R-1");

        var outcome = await Worker(kernel, channel).HandleAsync(trigger, Ct);

        Assert.Equal(TaxFilingOutcome.Accepted, outcome);
        var submission = Assert.Single(channel.Submissions);
        Assert.Equal(
            Json(new TaxFilingSubmission(Tenant, Company, Test, November, 1, TaxFilingKind.Original, filed.Filer, filed.File)),
            Json(submission));
        Assert.Equal(Json(new TaxFilingResultRecorded(Test, November, 1, TaxFilingOutcome.Accepted, "R-1", [])), Json(Assert.Single(Results(kernel))));
        Assert.Equal(TaxReturnStreams.Period(Company, Test, November), kernel.Log[^1].Stream);

        var audit = kernel.Audit[^1];
        Assert.Equal(("vat.record-filing-result", TaxFilingWorker.Actor, TaxFilingWorker.ResultCommandId(Tenant, trigger)), (audit.CommandName, audit.Actor, audit.CommandId));
        var filing = Period(kernel, Test, November)!.Filings.Single();
        Assert.Equal((TaxFilingStatus.Accepted, "R-1"), (filing.Status, filing.Reference));
        Assert.Equal(TaxPeriodStatus.Filed, Period(kernel, Test, November)!.Status);
    }

    [Fact]
    public void K36_the_result_command_id_is_derived_from_the_tenant_and_the_event()
    {
        var kernel = NovemberKernel();
        Run(kernel, File(Test, November, TestReturnModule.FakeChannel));
        var trigger = LastFiling(kernel);

        Assert.Equal(TaxFilingWorker.ResultCommandId(Tenant, trigger), TaxFilingWorker.ResultCommandId(Tenant, trigger));
        Assert.NotEqual(TaxFilingWorker.ResultCommandId(Tenant, trigger), TaxFilingWorker.ResultCommandId(new TenantId(Guid.NewGuid()), trigger));
        Assert.True(DerivedIds.IsReserved(TaxFilingWorker.ResultCommandId(Tenant, trigger)));
    }

    [Fact]
    public async Task K37_a_redelivered_event_submits_nothing_again_and_records_nothing_again()
    {
        // [SCENARIO] K37: at-least-once delivery.
        var kernel = NovemberKernel();
        Run(kernel, File(Test, November, TestReturnModule.FakeChannel));
        var trigger = LastFiling(kernel);
        var channel = FakeFilingChannel.Accepting("R-1");
        var worker = Worker(kernel, channel);

        await worker.HandleAsync(trigger, Ct);
        var second = await worker.HandleAsync(trigger, Ct);

        Assert.Null(second);
        Assert.Single(channel.Submissions);
        Assert.Single(Results(kernel));
    }

    [Fact]
    public async Task K38_a_rejection_voids_the_filing_reopens_the_period_and_allows_filing_again()
    {
        // [SCENARIO] K38: rejected with problems ["period-closed"]; a late document listed meanwhile is cleared, because
        // the next original filing will cover everything.
        var kernel = NovemberKernel();
        Run(kernel, File(Test, November, TestReturnModule.FakeChannel));
        var trigger = LastFiling(kernel);
        Run(kernel, SaleDated(CustomerC, Dec(10), Nov(28), Services(1m, 500.00m)));
        Assert.NotEmpty(Period(kernel, Test, November)!.LateDocuments);

        var outcome = await Worker(kernel, FakeFilingChannel.Rejecting("period-closed")).HandleAsync(trigger, Ct);

        Assert.Equal(TaxFilingOutcome.Rejected, outcome);
        Assert.Equal(Json(new TaxFilingResultRecorded(Test, November, 1, TaxFilingOutcome.Rejected, null, ["period-closed"])), Json(Assert.Single(Results(kernel))));
        var period = Period(kernel, Test, November)!;
        Assert.Equal((TaxPeriodStatus.Open, TaxFilingStatus.Rejected), (period.Status, period.Filings.Single().Status));
        Assert.Equal(["period-closed"], period.Filings.Single().Problems);
        Assert.Empty(period.LateDocuments);

        var again = Filed(Run(kernel, File(Test, November)));
        Assert.Equal((2, 3000.00m), (again.FilingNo, Box(again.Return, "S-STD")));
        Assert.Equal((TaxPeriodStatus.Filed, TaxFilingKind.Original), (Period(kernel, Test, November)!.Status, Period(kernel, Test, November)!.Filings[1].Kind));
    }

    [Fact]
    public async Task K39_no_channel_implementation_or_a_throwing_channel_records_a_failure()
    {
        // [SCENARIO] K39: failed with channel-unavailable / channel-error; void like a rejection.
        var unavailable = NovemberKernel();
        Run(unavailable, File(Test, November, TestReturnModule.FakeChannel));
        var throwing = NovemberKernel();
        Run(throwing, File(Test, November, TestReturnModule.FakeChannel));

        var first = await Worker(unavailable).HandleAsync(LastFiling(unavailable), Ct);
        var second = await Worker(throwing, FakeFilingChannel.Throwing()).HandleAsync(LastFiling(throwing), Ct);

        Assert.Equal((TaxFilingOutcome.Failed, TaxFilingOutcome.Failed), (first, second));
        Assert.Equal(["channel-unavailable"], Assert.Single(Results(unavailable)).Problems);
        Assert.Equal(["channel-error"], Assert.Single(Results(throwing)).Problems);
        Assert.All(new[] { unavailable, throwing }, k => Assert.Equal(
            (TaxPeriodStatus.Open, TaxFilingStatus.Failed),
            (Period(k, Test, November)!.Status, Period(k, Test, November)!.Filings.Single().Status)));
    }

    [Fact]
    public async Task K40_a_rejected_amendment_leaves_the_original_counting_and_lists_its_late_documents_again()
    {
        // [SCENARIO] K40: filed by hand, a late sale, amended electronically (pending, covers the late sale), rejected.
        var kernel = NovemberKernel();
        Run(kernel, File(Test, November));
        var late = Posted(Run(kernel, SaleDated(CustomerC, Dec(10), Nov(28), Services(1m, 500.00m))));
        Run(kernel, Amend(Test, November, TestReturnModule.FakeChannel));
        Assert.Empty(Period(kernel, Test, November)!.LateDocuments);

        await Worker(kernel, FakeFilingChannel.Rejecting("format")).HandleAsync(LastFiling(kernel), Ct);

        var period = Period(kernel, Test, November)!;
        Assert.Equal((TaxPeriodStatus.Filed, TaxFilingStatus.FiledByHand, TaxFilingStatus.Rejected), (period.Status, period.Filings[0].Status, period.Filings[1].Status));
        Assert.Equal([late], period.LateDocuments);

        // The next amendment again amends filing 1 and covers the late sale.
        var amended = OneEvent<TaxReturnAmended>(Run(kernel, Amend(Test, November)));
        Assert.Equal((3, 1), (amended.FilingNo, amended.AmendsFilingNo));
        Assert.Equal([late], amended.CoveredLateDocuments);
    }

    [Fact]
    public void K41_while_a_filing_is_pending_nothing_else_is_filed_for_the_period()
    {
        // [SCENARIO] K41.
        var kernel = NovemberKernel();
        Run(kernel, File(Test, November, TestReturnModule.FakeChannel));
        Run(kernel, SaleDated(CustomerC, Dec(10), Nov(28), Services(1m, 500.00m)));

        var amend = Try(kernel, Amend(Test, November));
        var file = Try(kernel, File(Test, November));

        Assert.Equal((TaxReturnErrors.FilingPending, "periodStart"), (Assert.Single(amend.Errors).Code, amend.Errors[0].Field));
        Assert.Equal(TaxReturnErrors.AlreadyFiled, Assert.Single(file.Errors).Code);
    }

    [Fact]
    public async Task K42_only_the_system_records_a_result_and_only_for_a_pending_filing()
    {
        // [SCENARIO] K42.
        var kernel = NovemberKernel();
        Run(kernel, File(Test, November, TestReturnModule.FakeChannel));
        var system = As(ActorKind.System);
        RecordTaxFilingResult Result(int filingNo) => new(Id(), Test, November, filingNo, TaxFilingOutcome.Accepted, "X-1");

        var byPerson = Try(kernel, Result(1));
        var byAgent = Try(kernel, Result(1), TestContexts.AgentForUser);
        var unknown = Try(kernel, Result(9), system);
        await Worker(kernel, FakeFilingChannel.Accepting("R-1")).HandleAsync(LastFiling(kernel), Ct);
        var twice = Try(kernel, Result(1), system);

        Assert.All(new[] { byPerson, byAgent }, r => Assert.Equal(
            (TaxReturnErrors.FilingResultSystemOnly, "channel-receipts-only"),
            (Assert.Single(r.Errors).Code, r.Errors[0].Rule)));
        Assert.Equal((TaxReturnErrors.FilingNotFound, "filingNo"), (Assert.Single(unknown.Errors).Code, unknown.Errors[0].Field));
        Assert.Equal((TaxReturnErrors.FilingNotPending, "filingNo"), (Assert.Single(twice.Errors).Code, twice.Errors[0].Field));
        Assert.Equal("R-1", Period(kernel, Test, November)!.Filings.Single().Reference);
    }

    [Fact]
    public async Task K43_a_manual_filing_and_other_events_need_no_worker()
    {
        // [SCENARIO] K43.
        var kernel = NovemberKernel();
        Run(kernel, File(Test, November));
        var channel = FakeFilingChannel.Accepting("R-1");
        var worker = Worker(kernel, channel);
        var log = kernel.Log.Count;

        var manual = await worker.HandleAsync(LastFiling(kernel), Ct);
        var other = await worker.HandleAsync(kernel.Log.First(e => e.Event is Sales.SalesInvoicePosted), Ct);

        Assert.Null(manual);
        Assert.Null(other);
        Assert.Empty(channel.Submissions);
        Assert.Equal(log, kernel.Log.Count);
    }
}
