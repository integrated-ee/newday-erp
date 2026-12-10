using System.Collections.Concurrent;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Sales;
using static NewDay.Modules.Documents.Tests.DocumentsTestData;
using NewDay.Modules.Finance;

namespace NewDay.Modules.Documents.Tests.Emails;

/// <summary>
/// Givens of the email spec (docs/specs/slice-4/email.md) on top of the documents givens: SI-1 rendered (a
/// <see cref="RecordDocumentRendering"/> as the render worker would record it), the host's sender
/// <c>invoices@newday.test</c>, the recipient <c>arved@acme.ee</c>; the profile's e-mail is <c>arved@demo.ee</c>.
/// </summary>
public static class EmailTestData
{
    public const string SenderAddress = "invoices@newday.test";

    public const string To = "arved@acme.ee";

    public const string ProfileEmail = "arved@demo.ee";

    public const string Bounce550 = "550 5.1.0 Requested action not taken: mailbox unavailable";

    public static readonly EmailSender Sender = new(SenderAddress);

    /// <summary>A fixed PDF hash for handler scenarios (no content store involved).</summary>
    public static readonly string PdfSha = new('a', 64);

    public const long PdfLength = 12_345;

    public const string EtInvoiceSubject = "Arve SI-1 – Demo OÜ";

    public const string EtInvoiceBody = "Tere!\n\nSaadame arve SI-1 (05.11.2026) summas 434,00 EUR, maksetähtaeg 19.11.2026.\n\nDemo OÜ";

    public const string EnInvoiceSubject = "Invoice SI-1 from Demo OÜ";

    public const string EnInvoiceBody = "Hello,\n\nPlease find attached invoice SI-1 of 5 Nov 2026 for 434.00 EUR, due 19 Nov 2026.\n\nDemo OÜ";

    public const string EtCreditMemoSubject = "Kreeditarve SC-1 – Demo OÜ";

    public const string EtCreditMemoBody = "Tere!\n\nSaadame kreeditarve SC-1 (06.11.2026) summas -434,00 EUR arvele SI-1.\n\nDemo OÜ";

    public const string EnCreditMemoSubject = "Credit memo SC-1 from Demo OÜ";

    public const string EnCreditMemoBody = "Hello,\n\nPlease find attached credit memo SC-1 of 6 Nov 2026 for -434.00 EUR, crediting invoice SI-1.\n\nDemo OÜ";

    /// <summary>The render worker's record of a document's PDF, as the worker would run it (template of <paramref name="language"/>).</summary>
    public static RecordDocumentRendering Rendered(
        string documentNo = "SI-1",
        string language = DocumentLanguages.Et,
        string documentType = DocumentTypes.SalesInvoice,
        string? sha256 = null,
        long length = PdfLength)
    {
        var template = documentType == DocumentTypes.SalesInvoice
            ? (language == DocumentLanguages.Et ? EstonianDocumentTemplates.SalesInvoiceEt : EstonianDocumentTemplates.SalesInvoiceEn)
            : (language == DocumentLanguages.Et ? EstonianDocumentTemplates.SalesCreditMemoEt : EstonianDocumentTemplates.SalesCreditMemoEn);
        return new RecordDocumentRendering(
            Id(),
            documentType,
            documentNo,
            new TemplateRef(TemplateSource.System, template, 1, language),
            DocumentContract.Version,
            FakePdfRenderer.Version,
            sha256 ?? PdfSha,
            length,
            new DateTimeOffset(2026, 11, 5, 14, 0, 0, TimeSpan.Zero),
            new string('b', 64));
    }

    /// <summary>The attachment reference a message carries for a rendering recorded by <paramref name="rendering"/> as version <paramref name="version"/>.</summary>
    public static EmailAttachmentRef AttachmentOf(RecordDocumentRendering rendering, string fileName, int version = 1) =>
        new(rendering.CommandId, rendering.Sha256, rendering.Length, fileName, "application/pdf", version);

    public static SendDocumentEmail Send(string to = To, string documentNo = "SI-1", string documentType = DocumentTypes.SalesInvoice, string? message = null) =>
        new(Id(), documentType, documentNo, to, message);

    /// <summary>The company, pack, customer C, a profile in <paramref name="language"/> and company details with e-mail <paramref name="profileEmail"/> (#282 moved the seller's e-mail there).</summary>
    public static Command[] Setup(string language = DocumentLanguages.Et, string? profileEmail = ProfileEmail) =>
        [NewCompany(), ApplyPack(), NewCustomer(), Profile(language), new SetCompanyDetails(Id(), CompanyName, Email: profileEmail)];

    /// <summary>A scenario with the company (profile <paramref name="language"/>), SI-1 posted and rendered in <paramref name="language"/>.</summary>
    public static Scenario WithRenderedSi1(string language = DocumentLanguages.Et, string? profileEmail = ProfileEmail) =>
        Scenario.For(AllModules()).GivenExecuted([.. Setup(language, profileEmail), V1Invoice(), Rendered("SI-1", language)]);

    /// <summary>A kernel with the company, SI-1 posted, and the PDF really stored (render worker with the fake renderer).</summary>
    public static async Task<EmailRig> RigAsync(TimeProvider? clock = null, string language = DocumentLanguages.Et, string? profileEmail = ProfileEmail)
    {
        var kernel = new InMemoryKernel(ModuleCatalog.Build(AllModules()), clock);
        Given(kernel, [.. Setup(language, profileEmail), V1Invoice()]);
        var render = new WorkerRig(kernel);
        await render.DeliverAllAsync();
        Assert.NotNull(kernel.State<DocumentRenderState>(DocumentStreams.Document(DocumentsTestData.Company, DocumentTypes.SalesInvoice, "SI-1"))?.Rendered);
        return new EmailRig(kernel, render);
    }

    /// <summary>Executes a command and fails unless it commits.</summary>
    public static ExecutionResult Ok(InMemoryKernel kernel, Command command, CommandContext? context = null)
    {
        var result = kernel.Execute(context ?? TestContexts.Default, CommandPlan.Of(command));
        Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())} must commit, but got {Json(result.Errors)}");
        return result;
    }

    public static StreamId MessageStream(Guid messageId) => EmailStreams.Message(DocumentsTestData.Company, messageId);

    public static StreamId AddressStream(string address) => EmailStreams.Address(DocumentsTestData.Company, address);

    public static EmailMessageState? Message(InMemoryKernel kernel, Guid messageId) => kernel.State<EmailMessageState>(MessageStream(messageId));

    public static EmailAddressState? Flag(InMemoryKernel kernel, string address) => kernel.State<EmailAddressState>(AddressStream(address));

    /// <summary>The single error of a refused result (fails otherwise).</summary>
    public static TypedError Refusal(ExecutionResult result, string code)
    {
        Assert.False(result.Committed, "Expected a refusal, but the plan committed.");
        return Assert.Single(result.Errors, e => e.Code == code);
    }
}

/// <summary>
/// An <see cref="IEmailTransport"/> for tests: records every message; answers <see cref="EmailSendOutcome.Accepted"/>
/// with provider ids <c>fake-1</c>, <c>fake-2</c>, … unless <see cref="Answer"/> or <see cref="Throw"/> says otherwise.
/// </summary>
public sealed class FakeEmailTransport : IEmailTransport
{
    private readonly ConcurrentQueue<OutgoingEmail> _calls = new();
    private int _accepted;

    public string Name => "fake";

    /// <summary>Every message handed over, in order (also the refused ones).</summary>
    public IReadOnlyList<OutgoingEmail> Calls => [.. _calls];

    /// <summary>The answer for a message; null for accepted.</summary>
    public Func<OutgoingEmail, EmailSendResult>? Answer { get; set; }

    /// <summary>Thrown instead of answering (after recording the call), when set.</summary>
    public Exception? Throw { get; set; }

    public Task<EmailSendResult> SendAsync(OutgoingEmail email, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(email);
        _calls.Enqueue(email);
        if (Throw is { } error)
        {
            throw error;
        }

        return Task.FromResult(Answer?.Invoke(email) ?? new EmailSendResult(EmailSendOutcome.Accepted, "fake-" + Interlocked.Increment(ref _accepted)));
    }

    public static EmailSendResult RecipientRefused(OutgoingEmail email) =>
        new(EmailSendOutcome.RecipientRejected, Recipient: email.To[0].Address, Code: 550, Detail: EmailTestData.Bounce550, Permanent: true);
}

/// <summary>The email worker over an in-memory kernel whose SI-1 PDF is really in the content store.</summary>
public sealed class EmailRig
{
    public EmailRig(InMemoryKernel kernel, WorkerRig render)
    {
        Kernel = kernel;
        Render = render;
        Worker = new DocumentEmailWorker(kernel, kernel, Transport, render.Content, EmailTestData.Sender, DocumentsTestData.Tenant);
    }

    public InMemoryKernel Kernel { get; }

    public WorkerRig Render { get; }

    public FakeEmailTransport Transport { get; } = new();

    public DocumentEmailWorker Worker { get; }

    /// <summary>SI-1's current rendered version.</summary>
    public DocumentRendered Pdf => Kernel.State<DocumentRenderState>(DocumentStreams.Document(DocumentsTestData.Company, DocumentTypes.SalesInvoice, "SI-1"))!.Rendered!;

    /// <summary>Sends <paramref name="command"/> (it must commit) and returns its <c>email.requested</c> event as logged.</summary>
    public RecordedEvent Request(SendDocumentEmail command)
    {
        EmailTestData.Ok(Kernel, command);
        return Requested(command.CommandId);
    }

    /// <summary>The logged <c>email.requested</c> of a message.</summary>
    public RecordedEvent Requested(Guid messageId) =>
        Assert.Single(Kernel.Log, e => e.Event is DocumentEmailRequested r && r.MessageId == messageId);

    /// <summary>Hands every logged event from position <paramref name="from"/> on to the worker, in order.</summary>
    public async Task<IReadOnlyList<EmailOutcome>> DeliverFromAsync(int from)
    {
        var outcomes = new List<EmailOutcome>();
        foreach (var recorded in Kernel.Log.Skip(from).ToArray())
        {
            outcomes.Add(await Worker.HandleAsync(recorded, DocumentsTestData.Ct));
        }

        return outcomes;
    }

    /// <summary>The events of a message's stream, in order.</summary>
    public Event[] MessageEvents(Guid messageId) =>
        [.. Kernel.Log.Where(e => e.Stream == EmailTestData.MessageStream(messageId)).Select(e => e.Event)];
}
