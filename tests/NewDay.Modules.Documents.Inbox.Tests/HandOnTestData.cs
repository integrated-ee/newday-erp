using System.Text;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Localization.EU;
using NewDay.Modules.Banking;
using NewDay.Modules.EInvoicing;
using NewDay.Modules.Finance;
using NewDay.Modules.Payments;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;
using NewDay.Platform;
using static NewDay.Modules.Documents.Inbox.Tests.InboxTestData;

namespace NewDay.Modules.Documents.Inbox.Tests;

/// <summary>Test data of docs/specs/slice-4/inbox-hand-on.md ("Test data").</summary>
internal static class HandOnTestData
{
    public static readonly Guid VendorV = new("00000000-0000-4000-8000-0000000340f1");

    public const string VendorVName = "Kontoritarbed OÜ";

    public const string VendorVReg = "10000002";

    public const string VendorVVat = "EE100000002";

    public const string Lhv = "LHV";

    public const string LhvIban = "EE367700771000000001";

    public const string UnknownIban = "EE231010220000000001";

    public const string S1Id = "LHV-IN-1";

    public static readonly DateOnly Nov3 = new(2026, 11, 3);

    public static readonly DateOnly Nov4 = new(2026, 11, 4);

    public static readonly DateOnly Nov5 = new(2026, 11, 5);

    public static readonly DateOnly Nov17 = new(2026, 11, 17);

    /// <summary>The system context of the bank worker.</summary>
    public static CommandContext BankWorker => Person with { Actor = BankInboxWorker.Actor };

    /// <summary>The system context of the e-invoice hand-on worker.</summary>
    public static CommandContext EInvoiceWorker => Person with { Actor = EInvoiceInboxWorker.Actor };

    /// <summary>Every module the hand-on touches, in the distribution's hook order.</summary>
    public static IModule[] HandOnModules() =>
    [
        new FinanceModule(), new SalesModule(), new PurchasingModule(), new PaymentsModule(), new PurchasePaymentsModule(), new BankModule(),
        new DocumentsModule(), new InboxModule(), new EInvoicingModule(), new EuLocalizationModule(), new EstonianLocalizationModule(),
    ];

    /// <summary>Demo OÜ with the Estonian pack, vendor V and bank account LHV.</summary>
    public static Command[] Basics() =>
    [
        new CreateCompany(Id(), Company.Value, "Demo OÜ", "12345678", "EUR", "EE", new DateOnly(2026, 1, 1)),
        new ApplyCountryPack(Id(), EstonianLocalizationModule.PackCode),
        new CreateVendor(Id(), VendorV, VendorVName, EstonianPostingGroups.Domestic, 14, VendorVReg, VendorVVat, "Pärnu mnt 10, Tallinn", VatTreatment: PartyVatTreatment.Domestic),
        new CreateBankAccount(Id(), Lhv, "LHV arveldus", LhvIban, EstonianAccounts.Bank, null, "LHVBEE22"),
    ];

    /// <param name="extra">More modules after the hand-on's (bank-entry-rules BER31: the toy rule providers).</param>
    /// <param name="maxPlanFootprint">The kernel's plan footprint limit (#318), or null for the default (bank.md B124, #787).</param>
    public static InMemoryKernel NewHandOnKernel(IModule[]? extra = null, int? maxPlanFootprint = null)
    {
        var catalog = ModuleCatalog.Build([.. HandOnModules(), .. extra ?? []]);
        var kernel = maxPlanFootprint is { } limit ? new InMemoryKernel(catalog) { MaxPlanFootprint = limit } : new InMemoryKernel(catalog);
        Given(kernel, Person, Basics());
        return kernel;
    }

    /// <summary>D1 of the e-invoicing spec: V's invoice A-1001 of 3 Nov, 2 × 150.00 "Paper" + 1 × 40.00 "Courier" at S 24%, 421.60.</summary>
    public static EInvoice D1(string number = "A-1001", DateOnly? issued = null, string? sellerReg = VendorVReg, string? sellerVat = VendorVVat) => new(
        EInvoiceKind.Invoice,
        number,
        issued ?? Nov3,
        Nov17,
        null,
        "EUR",
        null,
        null,
        "1234561",
        null,
        new EInvoiceParty(VendorVName, sellerReg, sellerVat, new EInvoiceAddress("Pärnu mnt 10, Tallinn", null, null, "EE"), null),
        new EInvoiceParty("Demo OÜ", "12345678", "EE123456780", new EInvoiceAddress("Narva mnt 5, 10117 Tallinn", null, null, "EE"), null),
        [new EInvoicePaymentAccount("EE471000001020145685", null, null)],
        [
            new EInvoiceLine("1", "Paper", 2m, "C62", 150.00m, 300.00m, new EInvoiceVatCategory("S", 24m)),
            new EInvoiceLine("2", "Courier", 1m, "C62", 40.00m, 40.00m, new EInvoiceVatCategory("S", 24m)),
        ],
        [new EInvoiceVatBreakdown("S", 24m, 340.00m, 81.60m, null, null)],
        new EInvoiceTotals(340.00m, 0m, 0m, 340.00m, 81.60m, null, 421.60m, 0m, 0m, 421.60m),
        []);

    private static byte[] Peppol(EInvoice invoice, string fileId) => new PeppolBisBillingFormat().Serialize(invoice, new EInvoiceSerializeContext(fileId, invoice.IssueDate));

    /// <summary>D1x: D1 as Peppol BIS UBL.</summary>
    public static byte[] D1x => Peppol(D1(), "d1");

    /// <summary>D2x: another invoice A-1001 from V (issued 4 Nov), other bytes.</summary>
    public static byte[] D2x => Peppol(D1(issued: Nov4), "d2");

    /// <summary>VAT number of D1Unmatched's seller; no vendor has it (IN66).</summary>
    public const string UnmatchedSellerVat = "EE999999999";

    /// <summary>
    /// D1 from a seller with no identifier any vendor has (IN66): registration 99999999 and VAT number EE999999999. The
    /// seller keeps a VAT number because its lines are standard-rated (EN 16931 BR-S-02), so the invoice is valid.
    /// </summary>
    public static byte[] D1Unmatched => Peppol(D1(number: "A-2001", sellerReg: "99999999", sellerVat: UnmatchedSellerVat), "d3");

    /// <summary>S9: S1 for an IBAN no bank account has.</summary>
    public static byte[] S9 => Encoding.UTF8.GetBytes(Encoding.UTF8.GetString(S1).Replace(LhvIban, UnknownIban, StringComparison.Ordinal));

    /// <summary>A file whose root is a camt.053 document but which is no readable statement (IN77).</summary>
    public static byte[] BrokenStatement => Encoding.UTF8.GetBytes(
        """
        <?xml version="1.0" encoding="UTF-8"?>
        <Document xmlns="urn:iso:std:iso:20022:tech:xsd:camt.053.001.02"><BkToCstmrStmt><GrpHdr><MsgId>X</MsgId></GrpHdr></BkToCstmrStmt></Document>
        """);

    /// <summary>The statement a format reads from S1, as the import command of bank account LHV.</summary>
    public static ImportBankStatement ImportS1(Guid? commandId = null)
    {
        var read = Assert.Single(new Camt053Format().Read(S1).Statements);
        return new ImportBankStatement(commandId ?? Id(), Lhv, read.Iban, read.StatementId, read.FromDate, read.ToDate, read.Currency, read.OpeningBalance, read.ClosingBalance, read.Lines);
    }

    /// <summary>S1 as a proposed statement.</summary>
    public static ProposedBankStatement ProposedS1()
    {
        var read = Assert.Single(new Camt053Format().Read(S1).Statements);
        return new ProposedBankStatement(read.Iban, read.StatementId, read.FromDate, read.ToDate, read.Currency, read.OpeningBalance, read.ClosingBalance, read.Lines);
    }

    /// <summary>S1 as the statement of a pending import of LHV.</summary>
    public static BankImportStatement ImportStatementS1()
    {
        var read = Assert.Single(new Camt053Format().Read(S1).Statements);
        return new BankImportStatement(Lhv, read.Iban, read.StatementId, read.FromDate, read.ToDate, read.Currency, read.OpeningBalance, read.ClosingBalance, read.Lines);
    }

    public static StreamId InboundStream(Guid inboundId) => EInvoicingStreams.Inbound(Company, inboundId);

    /// <summary>The inbound e-invoice an item becomes, by the spec's definition (channel <c>inbox</c>, message id = item "D").</summary>
    public static Guid InboundOf(Guid itemId) => EInvoiceInboundWorker.InboundId(Tenant, Company, "inbox", itemId.ToString("D"));

    public static string Record(StreamId stream) => stream.ToString();

    /// <summary>Simulates, checks nothing changed, executes and checks both agree; returns the execution.</summary>
    public static ExecutionResult Exec(InMemoryKernel kernel, CommandContext context, Command command)
    {
        var plan = CommandPlan.Of(command);
        var before = Snapshot(kernel);
        var simulated = kernel.Simulate(context, plan);
        Assert.Equal(before, Snapshot(kernel));
        var executed = kernel.Execute(context, plan);
        Assert.Equal(Describe(simulated), Describe(executed));
        return executed;
    }

    /// <summary><see cref="Exec"/> that must commit.</summary>
    public static ExecutionResult Ok(InMemoryKernel kernel, CommandContext context, Command command)
    {
        var result = Exec(kernel, context, command);
        Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())} must commit, but got {Json(result.Errors)}");
        return result;
    }

    /// <summary><see cref="Exec"/> that must be refused with <paramref name="code"/> on <paramref name="field"/> and change nothing.</summary>
    public static TypedError Refused(InMemoryKernel kernel, CommandContext context, Command command, string code, string? field)
    {
        var before = Snapshot(kernel);
        var result = Exec(kernel, context, command);
        Assert.False(result.Committed, $"Expected {code}, but {ContractNameAttribute.Of(command.GetType())} committed.");
        Assert.Equal(before, Snapshot(kernel));
        var error = result.Errors.FirstOrDefault(e => e.Code == code && e.Field == field);
        Assert.True(error is not null, $"Expected {code} on {field}, got {Json(result.Errors)}");
        return error!;
    }

    public static string Describe(ExecutionResult result) => Json(result.Steps.Select(s => new
    {
        command = s.Command,
        events = s.Events,
        journal = s.JournalEntries,
        numbers = s.Numbers,
        errors = s.Errors,
        records = s.Records,
    }).ToArray());

    public static string Snapshot(InMemoryKernel kernel) => Json(new
    {
        log = kernel.Log.Count,
        journal = kernel.Journal.Count,
        records = kernel.RecordVersions.Count,
        audit = kernel.Audit.Count,
    });

    public static InboxItemState? Item(InMemoryKernel kernel, byte[] content) => kernel.State<InboxItemState>(StreamOf(content));

    public static RecordedEvent[] EventsOf(InMemoryKernel kernel, Guid commandId) => [.. kernel.Log.Where(e => e.CommandId == commandId)];

    public static IReadOnlyList<T> All<T>(InMemoryKernel kernel)
        where T : Event => [.. kernel.Log.Select(e => e.Event).OfType<T>()];
}

/// <summary>
/// A kernel for the workers: every plan they execute is first simulated, the simulation must change nothing, and
/// simulation and execution must agree (design rule 3). Counts the plans.
/// </summary>
internal sealed class SimulatingKernel(InMemoryKernel inner) : IKernel
{
    private int _plans;

    public int Plans => _plans;

    public Task<ExecutionResult> SimulateAsync(CommandContext context, CommandPlan plan, CancellationToken cancellationToken = default) =>
        inner.SimulateAsync(context, plan, cancellationToken);

    public Task<ExecutionResult> ExecuteAsync(CommandContext context, CommandPlan plan, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _plans);
        lock (inner)
        {
            var before = HandOnTestData.Snapshot(inner);
            var simulated = inner.Simulate(context, plan);
            Assert.Equal(before, HandOnTestData.Snapshot(inner));
            var executed = inner.Execute(context, plan);
            if (!executed.Duplicate)
            {
                Assert.Equal(HandOnTestData.Describe(simulated), HandOnTestData.Describe(executed));
            }

            return Task.FromResult(executed);
        }
    }
}

/// <summary>A blob store that counts reads.</summary>
internal sealed class CountingBlobStore(IBlobStore inner) : IBlobStore
{
    private int _reads;

    public int Reads => _reads;

    public Task PutAsync(BlobKey key, Stream content, CancellationToken cancellationToken = default) => inner.PutAsync(key, content, cancellationToken);

    public Task<Stream?> OpenReadAsync(BlobKey key, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _reads);
        return inner.OpenReadAsync(key, cancellationToken);
    }

    public Task<bool> ExistsAsync(BlobKey key, CancellationToken cancellationToken = default) => inner.ExistsAsync(key, cancellationToken);

    public Task DeleteAsync(BlobKey key, CancellationToken cancellationToken = default) => inner.DeleteAsync(key, cancellationToken);
}

/// <summary>
/// The hand-on rig: an in-memory kernel with the company, a content store, the installed classifiers and both workers
/// (executing through <see cref="SimulatingKernel"/>).
/// </summary>
internal sealed class HandOnRig
{
    /// <param name="wrapBlobs">Wraps the memory blob store under the counting one (to damage or fail reads); null for none.</param>
    /// <param name="extraModules">More modules for the kernel (bank-entry-rules BER31); null for none.</param>
    /// <param name="maxPlanFootprint">The kernel's plan footprint limit, or null for the default (bank.md B124, #787).</param>
    public HandOnRig(Func<IBlobStore, IBlobStore>? wrapBlobs = null, IModule[]? extraModules = null, int? maxPlanFootprint = null)
    {
        Kernel = HandOnTestData.NewHandOnKernel(extraModules, maxPlanFootprint);
        Blobs = new CountingBlobStore(wrapBlobs is null ? new MemoryBlobStore() : wrapBlobs(new MemoryBlobStore()));
        Content = new ContentStore(Blobs);
        Simulating = new SimulatingKernel(Kernel);
        var modules = HandOnTestData.HandOnModules();
        Classifiers = InboxClassifiers.Of(modules);
        EInvoices = new EInvoiceInboxWorker(Simulating, Kernel, Content, EInvoiceProviders.Of(modules), InboxTestData.Tenant);
        Bank = new BankInboxWorker(Simulating, Kernel, Content, [new Camt053Format()], InboxTestData.Tenant);
    }

    public InMemoryKernel Kernel { get; }

    public CountingBlobStore Blobs { get; }

    public ContentStore Content { get; }

    public SimulatingKernel Simulating { get; }

    public InboxClassifiers Classifiers { get; }

    public EInvoiceInboxWorker EInvoices { get; }

    public BankInboxWorker Bank { get; }

    /// <summary>Stores <paramref name="content"/> and records it as mailed (M1), classified by the installed classifiers; returns the item's event.</summary>
    public Task<RecordedEvent> MailAsync(byte[] content, string fileName = "file.xml", MailAuthentication? authentication = null) =>
        ReceiveAsync(content, mail: true, fileName, null, authentication: authentication);

    /// <summary>Stores <paramref name="content"/> and records it as uploaded by <c>test-user</c>; returns the item's event.</summary>
    public Task<RecordedEvent> UploadAsync(byte[] content, string fileName = "file.xml") => ReceiveAsync(content, mail: false, fileName, null);

    /// <summary>
    /// Stores <paramref name="content"/> and records it through <paramref name="channel"/> (an upload or a file drop) as
    /// <paramref name="uploader"/> (spec IN107); returns the item's event.
    /// </summary>
    public Task<RecordedEvent> UploadAsAsync(byte[] content, Actor uploader, InboundChannel channel = InboundChannel.Upload) =>
        ReceiveAsync(content, mail: false, "file.xml", null, uploader: uploader, channel: channel);

    /// <summary>Records <paramref name="content"/> with a given classification (stored only when <paramref name="store"/>).</summary>
    public Task<RecordedEvent> ReceiveAsAsync(byte[] content, string kind, string? format, bool mail = false, bool store = true) =>
        ReceiveAsync(content, mail, "file.xml", new InboundClassification(kind, format), store);

    private async Task<RecordedEvent> ReceiveAsync(
        byte[] content,
        bool mail,
        string fileName,
        InboundClassification? classification,
        bool store = true,
        MailAuthentication? authentication = null,
        Actor? uploader = null,
        InboundChannel channel = InboundChannel.Upload)
    {
        if (store)
        {
            await Content.PutAsync(InboxTestData.Tenant, InboxTestData.Company, content, InboxTestData.Ct);
        }

        var kind = classification ?? Classifiers.Classify(content);
        var mediaType = InboundMediaTypes.Detect(content) ?? InboundMediaTypes.Pdf;
        var command = mail
            ? InboxTestData.FromMail(content, fileName: fileName, mediaType: mediaType, kind: kind.Kind, format: kind.Format, authentication: authentication)
            : InboxTestData.Upload(content, fileName: fileName, mediaType: mediaType, kind: kind.Kind, format: kind.Format) with { Channel = channel };
        var context = mail ? InboxTestData.Mailbox : uploader is null ? InboxTestData.Person : InboxTestData.Person with { Actor = uploader };
        InboxTestData.Given(Kernel, context, command);
        return ItemEvent(content);
    }

    /// <summary>The committed <c>inbox.item-received</c> of <paramref name="content"/>.</summary>
    public RecordedEvent ItemEvent(byte[] content) =>
        Assert.Single(Kernel.Log, e => e.Event is InboxItemReceived r && r.ContentSha256 == InboxTestData.Sha(content));

    /// <summary>The committed <c>inbox.item-reopened</c> of <paramref name="content"/>'s item (the latest, when reopened more than once).</summary>
    public RecordedEvent ReopenedEvent(byte[] content) =>
        Kernel.Log.Last(e => e.Event is InboxItemReopened r && r.ItemId == InboxTestData.ItemOf(content));

    /// <summary>The latest event on <paramref name="content"/>'s item stream.</summary>
    public RecordedEvent LatestItemEvent(byte[] content) => Kernel.Log.Last(e => e.Stream == InboxTestData.StreamOf(content));

    public Task<InboxHandOnOutcome> EInvoiceAsync(RecordedEvent recorded) => EInvoices.HandleAsync(recorded, InboxTestData.Ct);

    public Task<InboxHandOnOutcome> BankAsync(RecordedEvent recorded) => Bank.HandleAsync(recorded, InboxTestData.Ct);
}

/// <summary>
/// A blob store that damages what it gives back for one content (spec IN93): the stored bytes of <paramref name="sha256"/>
/// come back with their first byte changed, so they no longer hash to it.
/// </summary>
internal sealed class DamagingBlobStore(IBlobStore inner, string sha256) : IBlobStore
{
    public Task PutAsync(BlobKey key, Stream content, CancellationToken cancellationToken = default) => inner.PutAsync(key, content, cancellationToken);

    public async Task<Stream?> OpenReadAsync(BlobKey key, CancellationToken cancellationToken = default)
    {
        if (await inner.OpenReadAsync(key, cancellationToken) is not { } stream)
        {
            return null;
        }

        using var buffer = new MemoryStream();
        await using (stream)
        {
            await stream.CopyToAsync(buffer, cancellationToken);
        }

        var bytes = buffer.ToArray();
        if (InboxTestData.Sha(bytes) == sha256)
        {
            bytes[0] ^= 0x20;
        }

        return new MemoryStream(bytes);
    }

    public Task<bool> ExistsAsync(BlobKey key, CancellationToken cancellationToken = default) => inner.ExistsAsync(key, cancellationToken);

    public Task DeleteAsync(BlobKey key, CancellationToken cancellationToken = default) => inner.DeleteAsync(key, cancellationToken);
}

/// <summary>
/// A blob store that is unavailable for one content (spec IN94, IN95): the first <paramref name="failures"/> reads of
/// <paramref name="sha256"/> throw an I/O error, later ones give the bytes. Counts the reads of that content.
/// </summary>
internal sealed class UnavailableBlobStore(IBlobStore inner, string sha256, int failures) : IBlobStore
{
    private int _reads;

    public int Reads => _reads;

    public Task PutAsync(BlobKey key, Stream content, CancellationToken cancellationToken = default) => inner.PutAsync(key, content, cancellationToken);

    public async Task<Stream?> OpenReadAsync(BlobKey key, CancellationToken cancellationToken = default)
    {
        if (await inner.OpenReadAsync(key, cancellationToken) is not { } stream)
        {
            return null;
        }

        using var buffer = new MemoryStream();
        await using (stream)
        {
            await stream.CopyToAsync(buffer, cancellationToken);
        }

        var bytes = buffer.ToArray();
        if (InboxTestData.Sha(bytes) == sha256 && Interlocked.Increment(ref _reads) <= failures)
        {
            throw new IOException("The content store is unavailable.");
        }

        return new MemoryStream(bytes);
    }

    public Task<bool> ExistsAsync(BlobKey key, CancellationToken cancellationToken = default) => inner.ExistsAsync(key, cancellationToken);

    public Task DeleteAsync(BlobKey key, CancellationToken cancellationToken = default) => inner.DeleteAsync(key, cancellationToken);
}

/// <summary>A kernel whose first <paramref name="failures"/> executions throw <paramref name="error"/> before anything is written.</summary>
internal sealed class ThrowingKernel(IKernel inner, int failures, Func<Exception> error) : IKernel
{
    private int _left = failures;

    public Task<ExecutionResult> SimulateAsync(CommandContext context, CommandPlan plan, CancellationToken cancellationToken = default) =>
        inner.SimulateAsync(context, plan, cancellationToken);

    public Task<ExecutionResult> ExecuteAsync(CommandContext context, CommandPlan plan, CancellationToken cancellationToken = default) =>
        Interlocked.Decrement(ref _left) >= 0 ? throw error() : inner.ExecuteAsync(context, plan, cancellationToken);
}

/// <summary>
/// A kernel that, once, runs <paramref name="before"/> right before it executes the first plan <paramref name="when"/>
/// matches (spec IN106: a person acts between a worker's read of the item and its command's commit).
/// </summary>
internal sealed class InterceptingKernel(IKernel inner, Func<CommandPlan, bool> when, Action before) : IKernel
{
    private int _done;

    public bool Intercepted => _done == 1;

    public Task<ExecutionResult> SimulateAsync(CommandContext context, CommandPlan plan, CancellationToken cancellationToken = default) =>
        inner.SimulateAsync(context, plan, cancellationToken);

    public Task<ExecutionResult> ExecuteAsync(CommandContext context, CommandPlan plan, CancellationToken cancellationToken = default)
    {
        if (when(plan) && Interlocked.CompareExchange(ref _done, 1, 0) == 0)
        {
            before();
        }

        return inner.ExecuteAsync(context, plan, cancellationToken);
    }
}
