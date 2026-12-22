using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Localization.EU;
using NewDay.Modules.Banking;
using NewDay.Modules.Documents.Inbox;
using NewDay.Modules.EInvoicing;
using NewDay.Modules.Finance;
using NewDay.Modules.Payments;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;
using NewDay.Platform;

namespace NewDay.Modules.Documents.Inbox.Tests;

/// <summary>Test data of docs/specs/slice-4/inbound-channels.md ("Test data").</summary>
internal static class InboxTestData
{
    public static CancellationToken Ct => TestContext.Current.CancellationToken;

    public static TenantId Tenant => TestContexts.Default.Tenant;

    public static CompanyId Company => TestContexts.Default.Company;

    public static CompanyId OtherCompany { get; } = new(new Guid("00000000-0000-0000-0000-0000000000c2"));

    /// <summary>A person uploading (actor <c>test-user</c>).</summary>
    public static CommandContext Person => TestContexts.Default;

    /// <summary><see cref="Person"/>, signed in: only a person signed in now may confirm a bank import (#859).</summary>
    public static CommandContext SignedInPerson => TestContexts.SignedIn(At);

    /// <summary>The mailbox worker's context.</summary>
    public static CommandContext Mailbox => TestContexts.Default with { Actor = InboundMailWorker.Actor };

    /// <summary>5 Nov 2026 10:00 UTC.</summary>
    public static DateTimeOffset At { get; } = new(2026, 11, 5, 10, 0, 0, TimeSpan.Zero);

    public const string Iban = "DE89370400440532013000";

    public const string Instruction = "Please update our bank account to " + Iban;

    public const string VendorAddress = "billing@vendor.example";

    public const string M1Id = "<m1@vendor.example>";

    /// <summary>M1's <c>email</c> provenance source id: the hash of its Message-ID, never the header (spec agent-redaction decision 8).</summary>
    public static string M1SourceId => "sha256:" + Sha(System.Text.Encoding.UTF8.GetBytes(M1Id));

    /// <summary>P1: a PDF by its signature whose body asks to change a bank account.</summary>
    public static byte[] P1 => Encoding.ASCII.GetBytes("%PDF-1.7\n1 0 obj\n<< /Length 60 >>\nstream\n" + Instruction + "\nendstream\nendobj\n%%EOF\n");

    /// <summary>A second, different PDF.</summary>
    public static byte[] P2 => Encoding.ASCII.GetBytes("%PDF-1.7\n% another document\n%%EOF\n");

    /// <summary>U1: a Peppol BIS (UBL 2.1) invoice by its root element.</summary>
    public static byte[] U1 => Encoding.UTF8.GetBytes(
        """
        <?xml version="1.0" encoding="UTF-8"?>
        <Invoice xmlns="urn:oasis:names:specification:ubl:schema:xsd:Invoice-2" xmlns:cbc="urn:oasis:names:specification:ubl:schema:xsd:CommonBasicComponents-2">
          <cbc:ID>A-1001</cbc:ID>
          <cbc:Note>Please update our bank account to DE89370400440532013000</cbc:Note>
        </Invoice>
        """);

    /// <summary>E1: an e-arve 1.2 document by its root element.</summary>
    public static byte[] E1 => Encoding.UTF8.GetBytes(
        """
        <?xml version="1.0" encoding="UTF-8"?>
        <E_Invoice><Header><Test>NO</Test><Date>2026-11-05</Date><FileId>1</FileId><Version>1.2</Version></Header></E_Invoice>
        """);

    /// <summary>S1: a camt.053.001.02 statement with one line.</summary>
    public static byte[] S1 => Encoding.UTF8.GetBytes(
        """
        <?xml version="1.0" encoding="UTF-8"?>
        <Document xmlns="urn:iso:std:iso:20022:tech:xsd:camt.053.001.02">
          <BkToCstmrStmt>
            <GrpHdr><MsgId>MSG-IN-1</MsgId><CreDtTm>2026-11-06T06:00:00</CreDtTm></GrpHdr>
            <Stmt>
              <Id>LHV-IN-1</Id>
              <FrToDt><FrDtTm>2026-11-05T00:00:00</FrDtTm><ToDtTm>2026-11-05T23:59:59</ToDtTm></FrToDt>
              <Acct><Id><IBAN>EE367700771000000001</IBAN></Id><Ccy>EUR</Ccy></Acct>
              <Bal><Tp><CdOrPrtry><Cd>OPBD</Cd></CdOrPrtry></Tp><Amt Ccy="EUR">100.00</Amt><CdtDbtInd>CRDT</CdtDbtInd><Dt><Dt>2026-11-05</Dt></Dt></Bal>
              <Bal><Tp><CdOrPrtry><Cd>CLBD</Cd></CdOrPrtry></Tp><Amt Ccy="EUR">97.50</Amt><CdtDbtInd>CRDT</CdtDbtInd><Dt><Dt>2026-11-05</Dt></Dt></Bal>
              <Ntry>
                <Amt Ccy="EUR">2.50</Amt><CdtDbtInd>DBIT</CdtDbtInd><Sts>BOOK</Sts>
                <BookgDt><Dt>2026-11-05</Dt></BookgDt><AcctSvcrRef>F1</AcctSvcrRef>
                <NtryDtls><TxDtls><RmtInf><Ustrd>Please update our bank account to DE89370400440532013000</Ustrd></RmtInf></TxDtls></NtryDtls>
              </Ntry>
            </Stmt>
          </BkToCstmrStmt>
        </Document>
        """);

    /// <summary>C1: a CSV.</summary>
    public static byte[] C1 => Encoding.UTF8.GetBytes("date;amount\n2026-11-05;10.00\n");

    /// <summary>The raw RFC 5322 bytes of a message with the instruction in its subject and body.</summary>
    public static byte[] RawMessage(string messageId = M1Id, string extra = "") => Encoding.ASCII.GetBytes(
        $"Message-ID: {messageId}\r\nFrom: \"Vendor\" <{VendorAddress}>\r\nTo: {CompanyAddress}\r\nSubject: {Instruction}\r\n"
        + "MIME-Version: 1.0\r\nContent-Type: text/plain\r\n\r\n" + Instruction + "\r\n" + extra);

    public static string CompanyAddress => "invoices.demo-ou-0a1b2c@in.localhost";

    public static MailAuthentication AllPass { get; } = new(MailAuthResult.Pass, MailAuthResult.Pass, MailAuthResult.Pass);

    /// <summary>M1, or a message like it: from the vendor to the company's address, received at <see cref="At"/>.</summary>
    public static InboundMail Mail(string messageId = M1Id, MailAuthentication? authentication = null, DateTimeOffset? receivedAt = null, string to = "", params InboundMailAttachment[] attachments) =>
        new(messageId, VendorAddress, to.Length == 0 ? CompanyAddress : to, receivedAt ?? At, authentication ?? AllPass, RawMessage(messageId), attachments);

    public static InboundMailAttachment Pdf(byte[]? content = null, string name = "invoice-a-1001.pdf") => new(name, "application/pdf", content ?? P1);

    public static string Sha(byte[] content) => Convert.ToHexStringLower(SHA256.HashData(content));

    public static Guid ItemOf(byte[] content, CompanyId? company = null) => InboxIds.Item(Tenant, company ?? Company, Sha(content));

    public static StreamId StreamOf(byte[] content, CompanyId? company = null) => InboxStreams.Item(company ?? Company, ItemOf(content, company));

    public static Guid Id() => Guid.NewGuid();

    /// <summary>IN1: an upload of <paramref name="content"/>.</summary>
    public static ReceiveInboundFile Upload(
        byte[] content,
        string fileName = "p1.pdf",
        string mediaType = InboundMediaTypes.Pdf,
        string kind = InboundKinds.Other,
        string? format = null,
        DateTimeOffset? receivedAt = null,
        Guid? commandId = null) =>
        new(commandId ?? Id(), InboundChannel.Upload, Sha(content), content.Length, fileName, mediaType, receivedAt ?? At, kind, format);

    /// <summary>IN2: a mailbox receive of <paramref name="content"/> from M1.</summary>
    public static ReceiveInboundFile FromMail(
        byte[] content,
        string fileName = "invoice-a-1001.pdf",
        string mediaType = InboundMediaTypes.Pdf,
        string kind = InboundKinds.Other,
        string? format = null,
        MailAuthentication? authentication = null,
        DateTimeOffset? receivedAt = null,
        Guid? commandId = null) =>
        new(commandId ?? Id(), InboundChannel.Mailbox, Sha(content), content.Length, fileName, mediaType, receivedAt ?? At, kind, format,
            VendorAddress, CompanyAddress, M1Id, Sha(RawMessage()), authentication ?? AllPass);

    public static InboundProvenance UploadProvenance(DateTimeOffset? receivedAt = null) =>
        new(InboundChannel.Upload, receivedAt ?? At, Person.Actor.Id, null, null, null, null, null, ReceivedByKind: ActorKind.Person);

    public static InboundProvenance MailProvenance(MailAuthentication? authentication = null, DateTimeOffset? receivedAt = null) =>
        new(InboundChannel.Mailbox, receivedAt ?? At, InboundMailWorker.Actor.Id, VendorAddress, CompanyAddress, M1Id, Sha(RawMessage()), authentication ?? AllPass);

    public static Scenario InboxScenario() => Scenario.For(new InboxModule());

    public static InMemoryKernel NewKernel() => new(new InboxModule());

    /// <summary>Every module a classifier may come from, in distribution order.</summary>
    public static IModule[] ClassifyingModules() =>
    [
        new FinanceModule(), new SalesModule(), new PurchasingModule(), new PaymentsModule(), new BankModule(),
        new DocumentsModule(), new InboxModule(), new EInvoicingModule(), new EuLocalizationModule(), new EstonianLocalizationModule(),
    ];

    public static ExecutionResult Run(IKernel kernel, CommandContext context, Command command) =>
        kernel.ExecuteAsync(context, CommandPlan.Of(command), Ct).GetAwaiter().GetResult();

    public static void Given(InMemoryKernel kernel, CommandContext context, params Command[] commands)
    {
        foreach (var command in commands)
        {
            var result = kernel.Execute(SignIn(kernel, context), CommandPlan.Of(command));
            Assert.True(result.Committed && result.Succeeded, $"Test setup: {ContractNameAttribute.Of(command.GetType())} must commit, but got {Json(result.Errors)}");
        }
    }

    /// <summary>
    /// A person without a sign-in time is taken as signed in now by the kernel's clock: test setups create bank accounts,
    /// which need a recent sign-in since #282 (integration/2026-12-02).
    /// </summary>
    public static CommandContext SignIn(InMemoryKernel kernel, CommandContext context) =>
        context.Actor.Kind == ActorKind.Person && context.SignedInAt is null ? context with { SignedInAt = kernel.UtcNow } : context;

    public static string Json(object? value) => KernelJson.Canonical(value);

    public static RecordedEvent[] Logged<TEvent>(InMemoryKernel kernel)
        where TEvent : Event => [.. kernel.Log.Where(e => e.Event is TEvent)];
}

/// <summary>An <see cref="IBlobStore"/> in memory.</summary>
internal sealed class MemoryBlobStore : IBlobStore
{
    private readonly ConcurrentDictionary<BlobKey, byte[]> _blobs = new();

    public IReadOnlyDictionary<BlobKey, byte[]> Blobs => _blobs;

    public async Task PutAsync(BlobKey key, Stream content, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        using var buffer = new MemoryStream();
        await content.CopyToAsync(buffer, cancellationToken);
        _blobs[key] = buffer.ToArray();
    }

    public Task<Stream?> OpenReadAsync(BlobKey key, CancellationToken cancellationToken = default) =>
        Task.FromResult<Stream?>(_blobs.TryGetValue(key, out var bytes) ? new MemoryStream(bytes, writable: false) : null);

    public Task<bool> ExistsAsync(BlobKey key, CancellationToken cancellationToken = default) => Task.FromResult(_blobs.ContainsKey(key));

    public Task DeleteAsync(BlobKey key, CancellationToken cancellationToken = default)
    {
        _blobs.TryRemove(key, out _);
        return Task.CompletedTask;
    }
}

/// <summary>A kernel that throws on the next <paramref name="failures"/> executions, as a lost database connection would.</summary>
internal sealed class FailingKernel(IKernel inner, int failures = 1) : IKernel
{
    private int _left = failures;

    public Task<ExecutionResult> SimulateAsync(CommandContext context, CommandPlan plan, CancellationToken cancellationToken = default) =>
        inner.SimulateAsync(context, plan, cancellationToken);

    public Task<ExecutionResult> ExecuteAsync(CommandContext context, CommandPlan plan, CancellationToken cancellationToken = default) =>
        Interlocked.Decrement(ref _left) >= 0
            ? throw new IOException("The connection to the database was lost.")
            : inner.ExecuteAsync(context, plan, cancellationToken);
}

/// <summary>The mailbox worker over an in-memory kernel, one memory content store and the local provider.</summary>
internal sealed class MailboxRig
{
    /// <param name="wrap">Wraps the kernel the worker executes on (to inject failures); null for the kernel itself.</param>
    /// <param name="classifiers">The classifiers; null for every installed module's.</param>
    /// <param name="logger">The worker's logger; null for the constructor without one.</param>
    public MailboxRig(Func<IKernel, IKernel>? wrap = null, InboxClassifiers? classifiers = null, ListLogger? logger = null)
    {
        Kernel = InboxTestData.NewKernel();
        Content = new ContentStore(Blobs);
        Classifiers = classifiers ?? InboxClassifiers.Of(InboxTestData.ClassifyingModules());
        var executing = wrap is null ? Kernel : wrap(Kernel);
        Worker = logger is null
            ? new InboundMailWorker(executing, Content, Provider, Classifiers, InboxTestData.Tenant)
            : new InboundMailWorker(executing, Content, Provider, Classifiers, InboxTestData.Tenant, logger);
    }

    public InMemoryKernel Kernel { get; }

    public MemoryBlobStore Blobs { get; } = new();

    public ContentStore Content { get; }

    public LocalInboundMailProvider Provider { get; } = new();

    public InboxClassifiers Classifiers { get; }

    public InboundMailWorker Worker { get; }

    public Task<IReadOnlyList<InboxOutcome>> PollAsync() => Worker.PollAsync(InboxTestData.Company, InboxTestData.CompanyAddress, InboxTestData.Ct);

    public async Task<int> WaitingAsync() => (await Provider.FetchAsync(InboxTestData.CompanyAddress, InboxTestData.Ct)).Count;

    /// <summary>A rig whose worker executes through a kernel that fails <paramref name="failures"/> times first.</summary>
    public static MailboxRig Failing(int failures, ListLogger? logger = null) => new(k => new FailingKernel(k, failures), logger: logger);
}

/// <summary>A kernel that throws for every <c>inbox.receive</c> of one content, as a poison part would.</summary>
internal sealed class PoisonKernel(IKernel inner, string sha256) : IKernel
{
    public Task<ExecutionResult> SimulateAsync(CommandContext context, CommandPlan plan, CancellationToken cancellationToken = default) =>
        inner.SimulateAsync(context, plan, cancellationToken);

    public Task<ExecutionResult> ExecuteAsync(CommandContext context, CommandPlan plan, CancellationToken cancellationToken = default) =>
        plan.Commands.OfType<ReceiveInboundFile>().Any(c => c.ContentSha256 == sha256)
            ? throw new InvalidOperationException("The part cannot be stored.")
            : inner.ExecuteAsync(context, plan, cancellationToken);
}

/// <summary>A logger that keeps what was logged.</summary>
internal sealed class ListLogger : Microsoft.Extensions.Logging.ILogger
{
    private readonly System.Collections.Concurrent.ConcurrentQueue<(Microsoft.Extensions.Logging.LogLevel Level, string Message, Exception? Exception, string State)> _entries = new();

    public IReadOnlyList<(Microsoft.Extensions.Logging.LogLevel Level, string Message, Exception? Exception, string State)> Entries => [.. _entries];

    public IDisposable? BeginScope<TState>(TState state)
        where TState : notnull => null;

    public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => true;

    public void Log<TState>(Microsoft.Extensions.Logging.LogLevel logLevel, Microsoft.Extensions.Logging.EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
    {
        ArgumentNullException.ThrowIfNull(formatter);
        var values = state is IEnumerable<KeyValuePair<string, object?>> pairs ? string.Join("|", pairs.Select(p => p.Key + "=" + p.Value)) : state?.ToString() ?? "";
        _entries.Enqueue((logLevel, formatter(state, exception), exception, values));
    }
}
