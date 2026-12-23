using System.Text.RegularExpressions;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Modules.Sales;
using Npgsql;
using static NewDay.Modules.Documents.Tests.DocumentsTestData;
using static NewDay.Modules.Documents.Tests.Emails.EmailTestData;

namespace NewDay.Modules.Documents.Tests;

/// <summary>
/// docs/specs/e-invoice-channel-seams.md, erratum of 23 Dec 2026 "An error that comes each time" (#964), for rendering and e-mail: the
/// retries wait for a failure of the database that passes. One that would come each time ends as the failure of its document, so it does
/// not hold up the others. The hosted e-mail worker is in <c>EmailRefusedRecordTests</c>. Written with the code.
/// </summary>
public sealed class DatabaseFailureTests
{
    private const int Attempts = 3;

    [Theory]
    [InlineData("the connection is lost")]
    [InlineData("a failover ends the session")]
    public async Task WL21_a_pdf_that_the_database_cannot_take_now_is_waited_for(string trouble)
    {
        // [SCENARIO] WL21: more failures in a row than an event has attempts.
        var kernel = NewKernel(null, V1Invoice());
        var away = true;
        var worker = WorkerOf(kernel, c => away && c is RecordDocumentRendering ? Passing(trouble) : null);
        var retries = new RenderRetries(Attempts);
        var posted = LoggedEvent<SalesInvoicePosted>(kernel);

        for (var delivery = 1; delivery <= 2 * Attempts; delivery++)
        {
            await Assert.ThrowsAnyAsync<NpgsqlException>(() => retries.HandleAsync(worker, posted, Ct));
        }

        away = false;
        Assert.Equal(RenderOutcomeKind.Rendered, (await retries.HandleAsync(worker, posted, Ct)).Kind);
        Assert.DoesNotContain(kernel.Log, e => e.Event is DocumentRenderFailed);
    }

    [Fact]
    public async Task WL21_a_pdf_that_the_database_refuses_each_time_is_the_failure_of_its_document_and_the_next_one_has_its_turn()
    {
        // [SCENARIO] WL21
        var kernel = NewKernel(null, V1Invoice(), V1Invoice());
        var worker = WorkerOf(kernel, c => c is RecordDocumentRendering { DocumentNo: "SI-1" } ? EachTime() : null);
        var retries = new RenderRetries(Attempts);
        var posted = kernel.Log.Where(e => e.Event is SalesInvoicePosted).ToArray();

        for (var delivery = 1; delivery < Attempts; delivery++)
        {
            await Assert.ThrowsAsync<PostgresException>(() => retries.HandleAsync(worker, posted[0], Ct));
        }

        Assert.Equal(RenderOutcomeKind.Failed, (await retries.HandleAsync(worker, posted[0], Ct)).Kind);
        Assert.Equal(DocumentErrors.RenderError, StateOf(kernel, "SI-1").LastFailure!.Code);
        Assert.Equal(RenderOutcomeKind.Rendered, (await retries.HandleAsync(worker, posted[1], Ct)).Kind);
    }

    [Fact]
    public async Task WL21_a_request_whose_failure_cannot_be_recorded_either_is_not_left_pending()
    {
        // [SCENARIO] WL21: were the event left, the request would stay pending, and "Render again" is refused while one is (D24c). The
        // attempts it had still count: once the database takes the failure, the first delivery records it.
        var kernel = NewKernel(null, V1Invoice());
        await new WorkerRig(kernel).DeliverAllAsync();
        Given(kernel, new RequestDocumentRender(Id(), DocumentTypes.SalesInvoice, "SI-1", "Corrected layout"));
        var takesTheFailure = false;
        var worker = WorkerOf(kernel, c => c is RecordDocumentRendering || (c is RecordDocumentRenderFailure && !takesTheFailure) ? EachTime() : null);
        var retries = new RenderRetries(Attempts);
        var requested = LoggedEvent<DocumentRenderRequested>(kernel);

        for (var delivery = 1; delivery <= 2 * Attempts; delivery++)
        {
            await Assert.ThrowsAsync<PostgresException>(() => retries.HandleAsync(worker, requested, Ct));
        }

        Assert.NotNull(StateOf(kernel, "SI-1").PendingRequest);
        takesTheFailure = true;
        Assert.Equal(RenderOutcomeKind.Failed, (await retries.HandleAsync(worker, requested, Ct)).Kind);
        Assert.Null(StateOf(kernel, "SI-1").PendingRequest);
    }

    [Fact]
    public void WL21_WL22_both_know_by_themselves_what_passes()
    {
        // [SCENARIO] WL21, WL22: the server gives them no rule of its own.
        foreach (var passes in new Func<Exception, bool>[] { new RenderRetries().IsTransient, new EmailRetries().IsTransient })
        {
            Assert.True(passes(Passing("the connection is lost")));
            Assert.True(passes(Passing("a failover ends the session")));
            Assert.True(passes(new KernelConflictException("injected")));
            Assert.True(passes(new TransientResultException("injected")));
            Assert.False(passes(EachTime()));
        }
    }

    [Fact]
    public void WL35_both_wait_for_a_time_limit_and_not_for_a_text_pattern()
    {
        // [SCENARIO] WL35
        foreach (var passes in new Func<Exception, bool>[] { new RenderRetries().IsTransient, new EmailRetries().IsTransient })
        {
            Assert.True(passes(new TimeoutException("injected")));
            Assert.True(passes(new InvalidOperationException("wrapped", new TimeoutException("injected"))));
            Assert.False(passes(new RegexMatchTimeoutException("text", "pattern", TimeSpan.FromSeconds(1))));
            Assert.False(passes(new InvalidOperationException("wrapped", new RegexMatchTimeoutException("text", "pattern", TimeSpan.FromSeconds(1)))));
        }
    }

    [Fact]
    public void WL35_a_renderer_or_a_mail_server_that_says_that_it_was_reached_is_not_waited_for_whatever_the_cause()
    {
        // [SCENARIO] WL35: its own answer comes before that of the time limit inside it, also when another exception is around it.
        var render = new RenderRetries();
        var email = new EmailRetries();
        var slow = new TaskCanceledException("injected", new TimeoutException("injected"));
        foreach (var reached in new[] { false, true })
        {
            var renderer = new PdfRendererUnavailableException("injected", slow) { IsConnectionFailure = !reached };
            var server = new EmailTransportException("injected", slow) { IsConnectionFailure = !reached };
            Assert.Equal(!reached, render.IsTransient(renderer));
            Assert.Equal(!reached, render.IsTransient(new InvalidOperationException("wrapped", renderer)));
            Assert.Equal(!reached, email.IsTransient(server));
            Assert.Equal(!reached, email.IsTransient(new InvalidOperationException("wrapped", server)));
        }
    }

    [Fact]
    public async Task WL22_a_sent_message_whose_record_the_database_refuses_is_tried_until_it_is_taken()
    {
        // [SCENARIO] WL22: E58, when it is the database that refuses. Each try is reported as one that may come each time, so the server
        // can go on with the other messages.
        var rig = await RigAsync();
        var refuses = true;
        var worker = new DocumentEmailWorker(new Failing(rig.Kernel, c => refuses && c is RecordEmailSent ? EachTime() : null), rig.Kernel, rig.Transport, rig.Render.Content, Sender, Tenant);
        var retries = new EmailRetries(Attempts);
        var send = Send();
        var requested = rig.Request(send);

        for (var attempt = 1; attempt <= 2 * Attempts; attempt++)
        {
            Assert.False(retries.IsTransient(await Assert.ThrowsAnyAsync<Exception>(() => retries.HandleAsync(worker, requested, Ct))));
        }

        refuses = false;
        Assert.Equal(EmailOutcomeKind.Sent, (await retries.HandleAsync(worker, requested, Ct)).Kind);
        Assert.Single(rig.Transport.Calls);
        Assert.Equal([typeof(DocumentEmailRequested), typeof(EmailSent)], rig.MessageEvents(send.CommandId).Select(e => e.GetType()));
    }

    [Fact]
    public async Task WL22_a_message_whose_failure_the_database_refuses_too_fails_as_soon_as_that_is_taken()
    {
        // [SCENARIO] WL22: a message that cannot be sent at all. The attempts it had still count.
        var rig = await RigAsync();
        rig.Transport.Throw = new InvalidOperationException("a bug");
        var refuses = true;
        var worker = new DocumentEmailWorker(new Failing(rig.Kernel, c => refuses && c is RecordEmailFailure ? EachTime() : null), rig.Kernel, rig.Transport, rig.Render.Content, Sender, Tenant);
        var retries = new EmailRetries(Attempts);
        var requested = rig.Request(Send());

        for (var attempt = 1; attempt <= Attempts; attempt++)
        {
            Assert.False(retries.IsTransient(await Assert.ThrowsAnyAsync<Exception>(() => retries.HandleAsync(worker, requested, Ct))));
        }

        refuses = false;
        Assert.Equal(EmailOutcomeKind.Failed, (await retries.HandleAsync(worker, requested, Ct)).Kind);
    }

    [Fact]
    public async Task WL23_a_nul_in_what_the_renderer_answered_stays_out_of_the_record()
    {
        // [SCENARIO] WL23: PostgreSQL cannot store one, so the failure could never be recorded.
        var kernel = NewKernel(null, V1Invoice());
        var answer = new PdfRendererUnavailableException("Gotenberg answered 500: \0broken") { IsConnectionFailure = false, StatusCode = 500 };

        await WorkerOf(kernel, _ => null).GiveUpAsync(LoggedEvent<SalesInvoicePosted>(kernel), answer, Ct);

        Assert.EndsWith("Gotenberg answered 500: \uFFFDbroken", StateOf(kernel, "SI-1").LastFailure!.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(EmailSendOutcome.Accepted)]
    [InlineData(EmailSendOutcome.RecipientRejected)]
    [InlineData(EmailSendOutcome.MessageRejected)]
    public async Task WL23_a_nul_in_what_the_mail_server_answered_stays_out_of_the_record(EmailSendOutcome outcome)
    {
        // [SCENARIO] WL23
        var rig = await RigAsync();
        const string Text = "550 \0 as the server says";
        rig.Transport.Answer = email => new EmailSendResult(outcome, ProviderMessageId: Text, Recipient: email.To[0].Address, Code: 550, Detail: Text);
        var send = Send();

        await rig.Worker.HandleAsync(rig.Request(send), Ct);

        var recorded = rig.MessageEvents(send.CommandId)[^1].ToString();
        Assert.DoesNotContain("\0", recorded, StringComparison.Ordinal);
        Assert.Contains("550 \uFFFD as the server says", recorded, StringComparison.Ordinal);
    }

    [Fact]
    public async Task WL23_a_nul_in_why_a_message_was_given_up_stays_out_of_the_record()
    {
        // [SCENARIO] WL23: the last failure can hold what the mail server said before the connection broke.
        var rig = await RigAsync();
        var send = Send();

        await rig.Worker.GiveUpAsync(rig.Request(send), new EmailTransportException("421 \0 closing") { IsConnectionFailure = false }, Ct);

        Assert.EndsWith("421 \uFFFD closing", Assert.IsType<EmailFailed>(rig.MessageEvents(send.CommandId)[^1]).Message, StringComparison.Ordinal);
    }

    private static NpgsqlException Passing(string trouble) => trouble switch
    {
        "the connection is lost" => new NpgsqlException("injected", new IOException("injected")),
        _ => new PostgresException("injected", "FATAL", "FATAL", PostgresErrorCodes.AdminShutdown),
    };

    private static PostgresException EachTime() => new("injected", "ERROR", "ERROR", PostgresErrorCodes.StringDataRightTruncation);

    private static DocumentRenderWorker WorkerOf(InMemoryKernel kernel, Func<Command, Exception?> failure) =>
        new(new Failing(kernel, failure), kernel, new FakePdfRenderer(), new ContentStore(new MemoryBlobStore()), TemplateSelector.SystemTemplatesOf(AllModules()), Tenant);

    private static DocumentRenderState StateOf(InMemoryKernel kernel, string documentNo) =>
        kernel.State<DocumentRenderState>(DocumentStreams.Document(Company, DocumentTypes.SalesInvoice, documentNo))!;

    /// <summary>The kernel, with a database that fails at the commands a test names.</summary>
    private sealed class Failing(InMemoryKernel kernel, Func<Command, Exception?> failure) : IKernel
    {
        public Task<ExecutionResult> SimulateAsync(CommandContext context, CommandPlan plan, CancellationToken cancellationToken = default) =>
            kernel.SimulateAsync(context, plan, cancellationToken);

        public Task<ExecutionResult> ExecuteAsync(CommandContext context, CommandPlan plan, CancellationToken cancellationToken = default) =>
            plan.Commands.Select(failure).FirstOrDefault(f => f is not null) is { } thrown
                ? Task.FromException<ExecutionResult>(thrown)
                : kernel.ExecuteAsync(context, plan, cancellationToken);
    }
}
