using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Platform;
using static NewDay.Modules.Documents.Tests.DocumentsTestData;
using static NewDay.Modules.Documents.Tests.Emails.EmailTestData;

namespace NewDay.Modules.Documents.Tests.Emails;

/// <summary>
/// docs/specs/e-invoice-channel-seams.md, erratum of 22 Dec 2026 "Every worker's lease" (#906), WL11 for the e-mail worker: it asks
/// whether its server still has the lease (<see cref="DocumentEmailWorker.BeforeStep"/>) once the PDF was read and before the message
/// is handed over, and never between the mail server's answer and its record. Written with the code.
/// </summary>
public sealed class EmailStepTests
{
    private static readonly string[] Sent = ["read", "pdf", "ask", "send", "email.record-sent"];

    /// <summary>A worker over the rig that writes down what it does. The PDFs come from <paramref name="blobs"/>, the rig's when null.</summary>
    private static DocumentEmailWorker WorkerOf(EmailRig rig, WorkerSteps steps, IBlobStore? blobs = null, IKernel? kernel = null, bool bounces = false)
    {
        rig.Transport.Answer = email =>
        {
            steps.Note("send");
            return bounces ? FakeEmailTransport.RecipientRefused(email) : new EmailSendResult(EmailSendOutcome.Accepted, "fake-1");
        };
        return new DocumentEmailWorker(kernel ?? steps, steps, rig.Transport, new ContentStore(new Blobs(blobs ?? rig.Render.Blobs, steps)), Sender, Tenant) { BeforeStep = steps.AskAsync };
    }

    [Theory]
    [InlineData(false, "email.record-sent")]
    [InlineData(true, "email.record-delivery-status")]
    public async Task WL11_it_asks_once_after_the_pdf_was_read_and_not_between_the_answer_and_its_record(bool bounces, string record)
    {
        // [SCENARIO] WL11
        var rig = await RigAsync();
        var requested = rig.Request(Send());
        using var steps = new WorkerSteps(rig.Kernel);

        await WorkerOf(rig, steps, bounces: bounces).HandleAsync(requested, steps.Held);

        Assert.Equal([.. Sent.SkipLast(1), record], steps.Log);
    }

    [Fact]
    public async Task WL11_it_asks_before_it_records_that_the_pdf_is_missing()
    {
        // [SCENARIO] WL11: no message goes out, but the failure is a step of its own.
        var rig = await RigAsync();
        var requested = rig.Request(Send());
        using var steps = new WorkerSteps(rig.Kernel);

        Assert.Equal(EmailOutcomeKind.Failed, (await WorkerOf(rig, steps, new MemoryBlobStore()).HandleAsync(requested, steps.Held)).Kind);

        Assert.Equal(["read", "pdf", "ask", "email.record-failure"], steps.Log);
    }

    [Fact]
    public async Task WL11_without_the_lease_nothing_is_sent_or_recorded()
    {
        // [SCENARIO] WL11: also through the host's retries, which must not count the lost lease as a failed attempt: they have one here.
        var rig = await RigAsync();
        var requested = rig.Request(Send());
        using var steps = new WorkerSteps(rig.Kernel, loseAt: 1);
        var worker = WorkerOf(rig, steps);
        var log = rig.Kernel.Log.Count;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new EmailRetries(maxAttempts: 1).HandleAsync(worker, requested, steps.Held));

        Assert.Equal(["read", "pdf", "ask"], steps.Log);
        Assert.Equal(log, rig.Kernel.Log.Count);
        Assert.Equal(EmailOutcomeKind.Sent, (await worker.HandleAsync(requested, Ct)).Kind);
        Assert.Equal(Sent, steps.Log.Skip(3));
    }

    [Fact]
    public async Task WL11_an_answer_that_could_not_be_recorded_is_recorded_later_without_a_question()
    {
        // [SCENARIO] WL11: the message is out, whoever has the lease by now (E52).
        var rig = await RigAsync();
        var requested = rig.Request(Send());
        using var steps = new WorkerSteps(rig.Kernel);
        var worker = WorkerOf(rig, steps, kernel: new FailsOnce(steps));

        await Assert.ThrowsAsync<IOException>(() => worker.HandleAsync(requested, steps.Held));
        Assert.Equal(EmailOutcomeKind.Sent, (await worker.HandleAsync(requested, steps.Held)).Kind);

        Assert.Equal(["read", "pdf", "ask", "send", "read", "email.record-sent"], steps.Log);
    }

    [Fact]
    public async Task WL11_giving_up_asks_unless_it_records_what_the_mail_server_answered()
    {
        // [SCENARIO] WL11: the mail server's last "try again later" belongs to the call that was made. Any other failure does not.
        var rig = await RigAsync();
        var requested = rig.Request(Send());
        using var steps = new WorkerSteps(rig.Kernel, loseAt: 1);
        var worker = WorkerOf(rig, steps);
        var log = rig.Kernel.Log.Count;

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => worker.GiveUpAsync(requested, new InvalidOperationException("the content store is broken"), steps.Held));
        Assert.Equal(log, rig.Kernel.Log.Count);

        var deferred = new EmailTransportException("451 4.3.0 Try again later") { IsConnectionFailure = false, Code = 451 };
        Assert.Equal(EmailOutcomeKind.Failed, (await worker.GiveUpAsync(requested, deferred, Ct)).Kind);
        Assert.Equal(["ask", "email.record-failure"], steps.Log);
    }

    /// <summary>Writes down when a PDF is read.</summary>
    private sealed class Blobs(IBlobStore inner, WorkerSteps steps) : IBlobStore
    {
        public Task PutAsync(BlobKey key, Stream content, CancellationToken cancellationToken = default) => inner.PutAsync(key, content, cancellationToken);

        public Task<Stream?> OpenReadAsync(BlobKey key, CancellationToken cancellationToken = default)
        {
            steps.Note("pdf");
            return inner.OpenReadAsync(key, cancellationToken);
        }

        public Task<bool> ExistsAsync(BlobKey key, CancellationToken cancellationToken = default) => inner.ExistsAsync(key, cancellationToken);

        public Task DeleteAsync(BlobKey key, CancellationToken cancellationToken = default) => inner.DeleteAsync(key, cancellationToken);
    }

    /// <summary>The first command never reaches the database.</summary>
    private sealed class FailsOnce(IKernel inner) : IKernel
    {
        private bool _failed;

        public Task<ExecutionResult> SimulateAsync(CommandContext context, CommandPlan plan, CancellationToken cancellationToken = default) => inner.SimulateAsync(context, plan, cancellationToken);

        public Task<ExecutionResult> ExecuteAsync(CommandContext context, CommandPlan plan, CancellationToken cancellationToken = default)
        {
            if (_failed)
            {
                return inner.ExecuteAsync(context, plan, cancellationToken);
            }

            _failed = true;
            throw new IOException("The database connection was lost.");
        }
    }
}
