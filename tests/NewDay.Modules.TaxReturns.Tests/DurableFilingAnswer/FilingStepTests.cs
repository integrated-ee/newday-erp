using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.TaxReturns.Tests.TaxReturnTestData;

namespace NewDay.Modules.TaxReturns.Tests.DurableFilingAnswer;

/// <summary>
/// docs/specs/e-invoice-channel-seams.md, erratum of 22 Dec 2026 "Every worker's lease" (#906), WL11 for the tax filing worker: it asks
/// whether its server still has the lease (<see cref="TaxFilingWorker.BeforeStep"/>) before it asks the authority about a filing and
/// again before it submits, and not once the filing was handed over. Written with the code.
/// </summary>
public sealed class FilingStepTests
{
    private const string Record = "vat.record-filing-result";

    private static readonly string[] Filed = ["read", "ask", "find", "ask", "submit", Record];

    /// <summary>TEST November filed through the electronic channel, without an answer yet.</summary>
    private static (InMemoryKernel Kernel, RecordedEvent Filing) Pending()
    {
        var kernel = NovemberKernel();
        Run(kernel, File(Test, November, TestReturnModule.FakeChannel));
        return (kernel, kernel.Log.Last(e => e.Event is TaxReturnFiled));
    }

    private static TaxFilingWorker WorkerOf(WorkerSteps steps, params FakeFilingChannel[] channels) =>
        new(steps, steps, [.. channels.Select(c => new Channel(c, steps))], TestContexts.Default.Tenant) { BeforeStep = steps.AskAsync };

    private static TaxFilingStatus StatusOf(InMemoryKernel kernel) => Period(kernel, Test, November)!.Filings.Single().Status;

    [Fact]
    public async Task WL11_it_asks_before_the_query_and_again_before_the_submission()
    {
        // [SCENARIO] WL11: the authority can take its time with the query.
        var (kernel, filing) = Pending();
        using var steps = new WorkerSteps(kernel);

        Assert.Equal(TaxFilingOutcome.Accepted, await WorkerOf(steps, FakeFilingChannel.Accepting("R-1")).HandleAsync(filing, steps.Held));

        Assert.Equal(Filed, steps.Log);
    }

    [Fact]
    public async Task WL11_after_a_submission_it_goes_on_without_a_question_until_the_answer_is_recorded()
    {
        // [SCENARIO] WL11: the submission failed, so the authority is asked what it knows (DF23), and that is recorded.
        var (kernel, filing) = Pending();
        using var steps = new WorkerSteps(kernel);

        Assert.Equal(TaxFilingOutcome.Failed, await WorkerOf(steps, FakeFilingChannel.Throwing()).HandleAsync(filing, steps.Held));

        Assert.Equal(["read", "ask", "find", "ask", "submit", "find", Record], steps.Log);
    }

    [Fact]
    public async Task WL11_it_asks_before_it_records_that_there_is_no_channel()
    {
        // [SCENARIO] WL11: the server that has the lease now may have the channel.
        var (kernel, filing) = Pending();
        using var steps = new WorkerSteps(kernel);

        Assert.Equal(TaxFilingOutcome.Failed, await WorkerOf(steps).HandleAsync(filing, steps.Held));

        Assert.Equal(["read", "ask", Record], steps.Log);
    }

    [Theory]
    [InlineData(1, new[] { "read", "ask" })]
    [InlineData(2, new[] { "read", "ask", "find", "ask" })]
    public async Task WL11_without_the_lease_nothing_is_submitted_and_the_filing_stays_pending(int loseAt, string[] expected)
    {
        // [SCENARIO] WL11: the filing that comes again is submitted once.
        var (kernel, filing) = Pending();
        using var steps = new WorkerSteps(kernel, loseAt);
        var channel = FakeFilingChannel.Accepting("R-1");
        var worker = WorkerOf(steps, channel);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => worker.HandleAsync(filing, steps.Held));

        Assert.Equal(expected, steps.Log);
        Assert.Equal(TaxFilingStatus.Pending, StatusOf(kernel));
        await worker.HandleAsync(filing, Ct);
        Assert.Equal(Filed, steps.Log.Skip(expected.Length));
        Assert.Single(channel.Submissions);
        Assert.Equal(TaxFilingStatus.Accepted, StatusOf(kernel));
    }

    /// <summary>Writes down the calls to the authority.</summary>
    private sealed class Channel(FakeFilingChannel inner, WorkerSteps steps) : ITaxFilingChannel
    {
        public string Code => inner.Code;

        public Task<TaxFilingReceipt> SubmitAsync(TaxFilingSubmission submission, CancellationToken cancellationToken)
        {
            steps.Note("submit");
            return inner.SubmitAsync(submission, cancellationToken);
        }

        public Task<TaxFilingLookup> FindAsync(TaxFilingSubmission submission, CancellationToken cancellationToken)
        {
            steps.Note("find");
            return inner.FindAsync(submission, cancellationToken);
        }
    }
}
