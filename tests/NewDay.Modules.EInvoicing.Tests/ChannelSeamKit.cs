using System.Collections.Concurrent;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Documents;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;
using NewDay.Platform;
using static NewDay.Modules.EInvoicing.Tests.EInvoicingTestData;

namespace NewDay.Modules.EInvoicing.Tests;

/// <summary>One send a <see cref="SeamChannel"/> was asked for, also when it could not be reached.</summary>
public sealed record SeamSend(DateTimeOffset At, EInvoiceOutboundMessage Message);

/// <summary>One receiver check a <see cref="SeamChannel"/> was asked for, also when it could not be reached.</summary>
public sealed record SeamCheck(DateTimeOffset At, EInvoiceParty Buyer);

/// <summary>
/// A test channel for docs/specs/e-invoice-channel-seams.md without a receiver register. It notes every call with its time
/// before it answers, so a call that could not reach it counts as well, and it can be out for some documents only.
/// </summary>
public class SeamChannel(TestClock clock, string environment = EInvoiceEnvironments.Local, string code = FakeChannel.ChannelCode) : IEInvoiceChannel
{
    private readonly ConcurrentQueue<SeamSend> _sends = new();
    private readonly ConcurrentQueue<SeamCheck> _checks = new();
    private readonly ConcurrentQueue<(DateTimeOffset At, bool Unreachable)> _answers = new();
    private readonly ConcurrentDictionary<Guid, string> _accepted = new();
    private readonly ConcurrentQueue<(string DocumentNo, Guid Key)> _delivered = new();
    private readonly ConcurrentQueue<string> _asked = new();
    private readonly ConcurrentQueue<EInvoiceDocumentIdRequest> _named = new();

    public string Code => code;

    public string Environment => environment;

    /// <summary>The id the channel wants a document to have in its file (decision 27); null for none.</summary>
    public Func<EInvoiceDocumentIdRequest, string?>? Names { get; set; }

    /// <summary>Every request for a document's id, in order.</summary>
    public IReadOnlyList<EInvoiceDocumentIdRequest> NameRequests => [.. _named];

    /// <summary>
    /// The operator has an invoice with this number already, whoever sent it: every send is answered "already sent" with this
    /// text (null when it says nothing). Null when the operator knows only the keys it accepted itself.
    /// </summary>
    public Func<string, string?>? AlreadyThere { get; set; }

    public string? DocumentId(EInvoiceDocumentIdRequest request)
    {
        _named.Enqueue(request);
        return Names?.Invoke(request);
    }

    /// <summary>What a send of this document throws; null when it gets through.</summary>
    public Func<string, Exception?>? SendFault { get; set; }

    /// <summary>What a receiver check throws; null when it gets through.</summary>
    public Func<EInvoiceParty, Exception?>? CheckFault { get; set; }

    /// <summary>The channel's refusal of a send; null when it accepts.</summary>
    public Func<EInvoiceOutboundMessage, EInvoiceProblem?>? Reject { get; set; }

    /// <summary>What a send of this document throws after the operator accepted it, so the answer is lost; null when it arrives.</summary>
    public Func<string, Exception?>? LoseAnswer { get; set; }

    /// <summary>Runs inside a send (with the document's number) and a receiver check (with the buyer's), before the answer: a slow operator.</summary>
    public Func<string?, CancellationToken, Task>? WhileCalled { get; set; }

    /// <summary>What the operator reports about a message; null when it says nothing.</summary>
    public Func<string, EInvoiceDeliveryReport?>? Report { get; set; }

    /// <summary>What the operator delivered to buyers: one entry for every key it accepted, also when the answer was lost.</summary>
    public IReadOnlyList<(string DocumentNo, Guid Key)> Delivered => [.. _delivered];

    /// <summary>The message ids whose delivery status was asked for.</summary>
    public IReadOnlyList<string> AskedAbout => [.. _asked];

    /// <summary>The answer to a receiver check.</summary>
    public Func<EInvoiceParty, bool> Receives { get; set; } = _ => true;

    /// <summary>The id the channel gives the n-th message.</summary>
    public Func<int, string> MessageId { get; set; } = n => "msg-" + n.ToString(CultureInfo.InvariantCulture);

    public List<EInvoiceInboundMessage> Inbox { get; } = [];

    public IReadOnlyList<SeamSend> Sends => [.. _sends];

    public IReadOnlyList<SeamCheck> Checks => [.. _checks];

    /// <summary>The times of every call about sending: sends and receiver checks.</summary>
    public IReadOnlyList<DateTimeOffset> Calls => [.. _sends.Select(s => s.At).Concat(_checks.Select(c => c.At)).Order()];

    /// <summary>The same calls in the order they came, and whether each could not reach the operator.</summary>
    public IReadOnlyList<(DateTimeOffset At, bool Unreachable)> Answers => [.. _answers];

    /// <summary>The documents the channel was asked to send, in order, once per call.</summary>
    public IReadOnlyList<string> SentNumbers => [.. _sends.Select(s => s.Message.DocumentNo)];

    /// <summary>The channel cannot be reached: every send and every check fails with this cause.</summary>
    public void GoDown(string cause = "connection refused")
    {
        SendFault = _ => new EInvoiceChannelUnavailableException(cause);
        CheckFault = _ => new EInvoiceChannelUnavailableException(cause);
    }

    /// <summary>The channel can be reached again.</summary>
    public void ComeUp()
    {
        SendFault = null;
        CheckFault = null;
    }

    public async Task<EInvoiceSendResult> SendAsync(EInvoiceOutboundMessage message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);
        _sends.Enqueue(new SeamSend(clock.Now, message));
        if (WhileCalled is { } called)
        {
            await called(message.DocumentNo, cancellationToken);
        }

        if (SendFault?.Invoke(message.DocumentNo) is { } fault)
        {
            throw Noted(fault);
        }

        if (Reject?.Invoke(message) is { } problem)
        {
            Noted(null);
            return EInvoiceSendResult.Refused(problem);
        }

        var already = _accepted.TryGetValue(message.MessageKey, out var id);
        if (!already)
        {
            id = _accepted.GetOrAdd(message.MessageKey, _ => MessageId(_accepted.Count + 1));
            _delivered.Enqueue((message.DocumentNo, message.MessageKey));
        }

        if (LoseAnswer?.Invoke(message.DocumentNo) is { } lost)
        {
            throw Noted(lost);
        }

        Noted(null);
        return AlreadyThere is { } there ? EInvoiceSendResult.Ok(id!, alreadySent: true, there(message.DocumentNo)) : EInvoiceSendResult.Ok(id!, already);
    }

    public Task<EInvoiceDeliveryReport?> GetStatusAsync(EInvoiceChannelAccount account, string messageId, CancellationToken cancellationToken = default)
    {
        _asked.Enqueue(messageId);
        return Task.FromResult(Report?.Invoke(messageId));
    }

    public async Task<bool> IsReceiverAsync(EInvoiceChannelAccount account, EInvoiceParty buyer, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(buyer);
        _checks.Enqueue(new SeamCheck(clock.Now, buyer));
        if (WhileCalled is { } called)
        {
            await called(buyer.RegistrationNumber, cancellationToken);
        }

        if (CheckFault?.Invoke(buyer) is { } fault)
        {
            throw Noted(fault);
        }

        Noted(null);
        return Receives(buyer);
    }

    public Task<IReadOnlyList<EInvoiceInboundMessage>> FetchAsync(EInvoiceChannelAccount account, CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<EInvoiceInboundMessage>>([.. Inbox]);

    [return: NotNullIfNotNull(nameof(fault))]
    private Exception? Noted(Exception? fault)
    {
        _answers.Enqueue((clock.Now, fault is EInvoiceChannelUnavailableException));
        return fault;
    }
}

/// <summary>
/// The spec's "register channel": a <see cref="SeamChannel"/> that also lists its receivers. It reaches the buyers of
/// <see cref="Reaches"/> only, by the country in the buyer's address, and lists registration numbers without spaces.
/// </summary>
public sealed class RegisterChannel(TestClock clock, string environment = EInvoiceEnvironments.Local, string code = FakeChannel.ChannelCode)
    : SeamChannel(clock, environment, code), IEInvoiceReceiverRegister
{
    private readonly ConcurrentQueue<EInvoiceParty> _asked = new();
    private int _lists;

    /// <summary>What the operator lists now.</summary>
    public IReadOnlyList<string> Listed { get; set; } = [];

    /// <summary>What a listing throws; null when it gets through.</summary>
    public Func<Exception?>? ListFault { get; set; }

    /// <summary>Runs inside a listing, before the answer: a slow operator.</summary>
    public Func<CancellationToken, Task>? WhileListing { get; set; }

    /// <summary>The countries whose buyers the register covers: the company's own.</summary>
    public HashSet<string> Reaches { get; } = new(StringComparer.Ordinal) { SeamKit.Home };

    /// <summary>What <see cref="NumberOf"/> throws; null when it answers.</summary>
    public Func<EInvoiceParty, Exception?>? NumberFault { get; set; }

    /// <summary>How often the list was fetched.</summary>
    public int Lists => _lists;

    /// <summary>The buyers <see cref="NumberOf"/> was asked about.</summary>
    public IReadOnlyList<EInvoiceParty> Asked => [.. _asked];

    public async Task<IReadOnlyList<string>> ListReceiversAsync(CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _lists);
        if (WhileListing is { } listing)
        {
            await listing(cancellationToken);
        }

        return ListFault?.Invoke() is { } fault ? throw fault : Listed;
    }

    public string? NumberOf(EInvoiceParty buyer)
    {
        ArgumentNullException.ThrowIfNull(buyer);
        _asked.Enqueue(buyer);
        if (NumberFault?.Invoke(buyer) is { } fault)
        {
            throw fault;
        }

        var number = buyer.RegistrationNumber?.Replace(" ", string.Empty, StringComparison.Ordinal);
        return buyer.Address is { } address && Reaches.Contains(address.CountryCode) && !string.IsNullOrEmpty(number) ? number : null;
    }
}

/// <summary>A blob store that fails to read what a test says it does, and counts those tries.</summary>
public sealed class FaultyBlobStore(IBlobStore inner) : IBlobStore
{
    private int _faults;

    /// <summary>The blobs that cannot be read.</summary>
    public Func<BlobKey, bool> Broken { get; set; } = _ => false;

    /// <summary>How many reads failed.</summary>
    public int Faults => _faults;

    public Task PutAsync(BlobKey key, Stream content, CancellationToken cancellationToken = default) => inner.PutAsync(key, content, cancellationToken);

    public Task<Stream?> OpenReadAsync(BlobKey key, CancellationToken cancellationToken = default)
    {
        if (Broken(key))
        {
            Interlocked.Increment(ref _faults);
            throw new IOException("The stored file could not be read.");
        }

        return inner.OpenReadAsync(key, cancellationToken);
    }

    public Task<bool> ExistsAsync(BlobKey key, CancellationToken cancellationToken = default) => inner.ExistsAsync(key, cancellationToken);

    public Task DeleteAsync(BlobKey key, CancellationToken cancellationToken = default) => inner.DeleteAsync(key, cancellationToken);
}

/// <summary>A state store whose reads of some streams fail a number of times.</summary>
public sealed class FaultyStateStore(IStateStore inner, Func<StreamId, bool> broken) : IStateStore
{
    private int _faults;

    /// <summary>How many more reads fail.</summary>
    public int Left { get; set; }

    /// <summary>How many reads failed.</summary>
    public int Faults => _faults;

    public Task<StateRow?> GetStateAsync(TenantId tenant, StreamId stream, CancellationToken cancellationToken = default)
    {
        if (Left > 0 && broken(stream))
        {
            Left--;
            _faults++;
            throw new InvalidOperationException("The state could not be read.");
        }

        return inner.GetStateAsync(tenant, stream, cancellationToken);
    }

    public Task<IReadOnlyList<StateRow>> ListStatesAsync(TenantId tenant, string category, string keyPrefix, string? after, int limit, CancellationToken cancellationToken = default) =>
        inner.ListStatesAsync(tenant, category, keyPrefix, after, limit, cancellationToken);

    public Task<IReadOnlyList<ListIndexRow>> ListIndexAsync(TenantId tenant, ListIndexRead read, CancellationToken cancellationToken = default) => inner.ListIndexAsync(tenant, read, cancellationToken);

    public Task<long?> LastNumberAsync(TenantId tenant, CompanyId company, string series, CancellationToken cancellationToken = default) => inner.LastNumberAsync(tenant, company, series, cancellationToken);
}

/// <summary>A kernel that cannot store some plans, as a database that goes away right after the operator answered.</summary>
public sealed class UnstorableKernel(IKernel inner, Func<CommandPlan, bool> broken) : IKernel
{
    /// <summary>How many plans were not stored.</summary>
    public int Faults { get; private set; }

    public Task<ExecutionResult> SimulateAsync(CommandContext context, CommandPlan plan, CancellationToken cancellationToken = default) =>
        inner.SimulateAsync(context, plan, cancellationToken);

    public Task<ExecutionResult> ExecuteAsync(CommandContext context, CommandPlan plan, CancellationToken cancellationToken = default)
    {
        if (broken(plan))
        {
            Faults++;
            return Task.FromException<ExecutionResult>(new IOException("The connection to the database was lost."));
        }

        return inner.ExecuteAsync(context, plan, cancellationToken);
    }
}

/// <summary>An event log that cannot be read while <see cref="Broken"/>.</summary>
public sealed class FaultyLog(IStreamLog inner) : IStreamLog
{
    public bool Broken { get; set; } = true;

    public Task<IReadOnlyList<RecordedEvent>> ReadStreamAsync(TenantId tenant, StreamId stream, CancellationToken cancellationToken = default) =>
        Broken ? Task.FromException<IReadOnlyList<RecordedEvent>>(new IOException("The log could not be read.")) : inner.ReadStreamAsync(tenant, stream, cancellationToken);
}

/// <summary>A format that cannot write any e-invoice, as a defect in it would.</summary>
public sealed class BrokenFormat : IEInvoiceFormat
{
    private readonly TestJsonFormat _inner = new();

    public string Code => _inner.Code;

    public string MediaType => _inner.MediaType;

    public string FileExtension => _inner.FileExtension;

    public bool Recognizes(ReadOnlySpan<byte> content) => _inner.Recognizes(content);

    public IReadOnlyList<TypedError> Validate(EInvoice invoice) => [];

    public byte[] Serialize(EInvoice invoice, EInvoiceSerializeContext context) => throw new InvalidOperationException("The format cannot write this.");

    public EInvoiceParseResult Parse(ReadOnlyMemory<byte> content) => _inner.Parse(content);
}

/// <summary>Customers, documents and reads shared by the tests of docs/specs/e-invoice-channel-seams.md.</summary>
public static class SeamKit
{
    /// <summary>The company's own country in the test data.</summary>
    public const string Home = "EE";

    /// <summary>Another country.</summary>
    public const string Abroad = "DK";

    /// <summary>A third country, whose registration numbers have 11 digits.</summary>
    public const string ThirdCountry = "LV";

    // The error codes and English texts of the spec's table "New error codes", as literals: the contract is the text.
    public const string BuyerCountryMissing = "e-invoice.buyer-country-missing";
    public const string BuyerCountryMissingText = "The customer has no country, and the registration number may belong to a company in another country. Check who the customer is before you send it yourself.";
    public const string ReceiverCheckUnavailable = "e-invoice.receiver-check-unavailable";
    public const string RegisterEmpty = "e-invoice.register-empty";
    public const string RegisterIncomplete = "e-invoice.register-incomplete";

    /// <summary>The customer most of these tests invoice.</summary>
    public static readonly Guid Buyer1 = new("00000000-0000-4000-8000-000000084c01");

    public static readonly Guid Buyer2 = new("00000000-0000-4000-8000-000000084c02");

    public static readonly Guid Buyer3 = new("00000000-0000-4000-8000-000000084c03");

    /// <summary>The worker without PDFs, so nothing has to be rendered first.</summary>
    public static readonly EInvoiceWorkerOptions NoPdf = new(AttachPdf: false);

    public static CreateCustomer Customer(Guid id, string name, string? registrationNumber, string? vatNumber = null, string? country = null, string? address = "Harbour street 1", bool? naturalPerson = null) =>
        new(Id(), id, name, EstonianPostingGroups.Domestic, 14, registrationNumber, vatNumber, address, VatTreatment: PartyVatTreatment.Domestic, CountryCode: country, NaturalPerson: naturalPerson);

    /// <summary>An invoice of 100.00 to a customer.</summary>
    public static PostSalesInvoice InvoiceTo(Guid customer) => new(Id(), customer, Nov5, [Line(1m, 100.00m)]);

    /// <summary>The company of <see cref="Basics"/> without its customer and vendor; then <paramref name="more"/>.</summary>
    public static Command[] Company0(params Command[] more) => [NewCompany(), ApplyPack(), BankLhv(), DocumentProfile(), Profile(), .. more];

    public static InMemoryKernel NewCompanyKernel(TestClock clock, params Command[] more) => NewCompanyKernelIn(EInvoiceEnvironments.Local, clock, more);

    /// <summary>The same on a server whose channel is in <paramref name="environment"/>.</summary>
    public static InMemoryKernel NewCompanyKernelIn(string environment, TestClock clock, params Command[] more)
    {
        var kernel = new InMemoryKernel(ModuleCatalog.Build(AllModules(environment: environment)), clock);
        Given(kernel, Person, Company0(more));
        return kernel;
    }

    /// <summary>The posting of a sales invoice, by its number.</summary>
    public static RecordedEvent Posting(InMemoryKernel kernel, string number = "SI-1") => LoggedEvent<SalesInvoicePosted>(kernel, p => p.No == number);

    /// <summary>The newest send request of a document.</summary>
    public static RecordedEvent Request(InMemoryKernel kernel, string number = "SI-1") =>
        kernel.Log.Last(e => e.Event is EInvoiceSendRequested r && r.DocumentNo == number);

    /// <summary>What a person or an agent sees of an outgoing e-invoice: the record <c>outbound-e-invoice</c>.</summary>
    public static async Task<OutboundEInvoiceView> ViewAsync(InMemoryKernel kernel, string number = "SI-1", string type = Si)
    {
        var record = Assert.Single(kernel.Catalog.RecordReads, r => r.Entity == EInvoicingReadNames.Outbound);
        var scope = new ReadScope(Tenant, Company, kernel, kernel, kernel.Explainer()) { SeesUntrustedText = true };
        var snapshot = await record.Read(scope, type + ":" + number, Ct);
        Assert.NotNull(snapshot);
        return Assert.IsType<OutboundEInvoiceView>(snapshot.Values);
    }

    /// <summary>The e-invoicing events of a document, in order, without the marker of the posting.</summary>
    public static IReadOnlyList<Event> OutboundEvents(InMemoryKernel kernel, string number = "SI-1") =>
        [.. kernel.Log.Where(e => e.Stream == Outbound(number)).Select(e => e.Event)];

    /// <summary>The warnings of a result with their fields and texts, in a form a failed assertion shows.</summary>
    public static string[] Warnings(ExecutionResult result) => [.. result.Warnings.Select(w => $"{w.Code} [{w.Field}] {w.Message}")];

    /// <summary>The warning of a buyer without a country (ES21b), in the form of <see cref="Warnings"/>.</summary>
    public static readonly string[] CountryWarning = [$"{BuyerCountryMissing} [documentNo] {BuyerCountryMissingText}"];
}

/// <summary>
/// The send subscriber's side of a server over an in-memory kernel: a channel, the register copy, the waiting rows, the
/// pause, the worker and its deliveries, all on one clock a test moves by hand. <see cref="Restart"/> builds everything
/// again that lives in the process and keeps what is stored.
/// </summary>
public sealed class SendRig
{
    private readonly EInvoiceWorkerOptions _options;
    private readonly EInvoiceProviderSet _providers;
    private readonly IStateStore _state;
    private readonly IKernel _workerKernel;
    private readonly IStreamLog _log;

    public SendRig(
        InMemoryKernel kernel,
        TestClock clock,
        SeamChannel channel,
        EInvoiceWorkerOptions? options = null,
        EInvoiceProviderSet? providers = null,
        IStateStore? state = null,
        IKernel? workerKernel = null,
        IEInvoiceWaitStore? waiting = null,
        IEInvoiceReceiverStore? receivers = null,
        IStreamLog? log = null,
        IPdfRenderer? pdf = null)
    {
        Kernel = kernel;
        Clock = clock;
        Channel = channel;
        Blobs = new FaultyBlobStore(new MemoryBlobStore());
        Content = new ContentStore(Blobs);
        Waiting = waiting ?? new InMemoryEInvoiceWaitStore();
        Receivers = receivers ?? new InMemoryEInvoiceReceiverStore();
        var modules = AllModules();
        _options = (options ?? SeamKit.NoPdf) with { Time = clock };
        _providers = providers ?? EInvoiceProviders.Of(modules);
        _state = state ?? kernel;
        _workerKernel = workerKernel ?? kernel;
        _log = log ?? kernel;
        Render = new DocumentRenderWorker(kernel, kernel, pdf ?? new FakePdfRenderer(), Content, TemplateSelector.SystemTemplatesOf(modules), Tenant);
        Restart();
    }

    public InMemoryKernel Kernel { get; }

    public TestClock Clock { get; }

    public SeamChannel Channel { get; }

    public FaultyBlobStore Blobs { get; }

    public ContentStore Content { get; }

    public DocumentRenderWorker Render { get; }

    /// <summary>The waiting rows; they survive a restart.</summary>
    public IEInvoiceWaitStore Waiting { get; }

    /// <summary>The register copy; it survives a restart.</summary>
    public IEInvoiceReceiverStore Receivers { get; }

    public EInvoiceCallPause Pause { get; private set; } = null!;

    public EInvoiceOutboundWorker Worker { get; private set; } = null!;

    public EInvoiceDeliveries Deliveries { get; private set; } = null!;

    /// <summary>A rig over a new company with <paramref name="more"/> done, on a channel without a register.</summary>
    public static SendRig Create(TestClock clock, params Command[] more) => new(SeamKit.NewCompanyKernel(clock, more), clock, new SeamChannel(clock));

    /// <summary>The server starts again: with its channel, or with the given connections.</summary>
    public void Restart(IReadOnlyList<IEInvoiceChannel>? channels = null)
    {
        Pause = new EInvoiceCallPause(Clock);
        Worker = new EInvoiceOutboundWorker(_workerKernel, _state, Content, _providers, channels ?? [Channel], Tenant, _options, receivers: Receivers, pause: Pause);
        Deliveries = new EInvoiceDeliveries(Worker, _log, Tenant, Waiting, new EInvoiceRetries(), Clock);
    }

    /// <summary>The subscriber hands over one event.</summary>
    public Task<EInvoiceOutcome> DeliverAsync(RecordedEvent recorded) => Deliveries.HandleAsync(recorded, Ct);

    /// <summary>One round through the due rows.</summary>
    public Task<IReadOnlyList<EInvoiceOutcome>> RoundAsync() => Deliveries.RetryDueAsync(Ct);

    /// <summary>A round every minute, the first one a minute from now, the last one at <paramref name="until"/>.</summary>
    public async Task<IReadOnlyList<(DateTimeOffset At, EInvoiceOutcome Outcome)>> RoundsUntilAsync(DateTimeOffset until)
    {
        var outcomes = new List<(DateTimeOffset, EInvoiceOutcome)>();
        while (Clock.Now + TimeSpan.FromMinutes(1) <= until)
        {
            Clock.Advance(TimeSpan.FromMinutes(1));
            foreach (var outcome in await RoundAsync())
            {
                outcomes.Add((Clock.Now, outcome));
            }
        }

        return outcomes;
    }

    /// <summary>The waiting rows, the earliest due first.</summary>
    public Task<IReadOnlyList<EInvoiceWaiting>> RowsAsync() => Waiting.ListAsync(Tenant, Ct);

    /// <summary>The waiting row of an event, or null.</summary>
    public async Task<EInvoiceWaiting?> RowAsync(RecordedEvent recorded) =>
        (await RowsAsync()).SingleOrDefault(r => r.Stream == recorded.Stream && r.Version == recorded.Version);

    /// <summary>Puts a row into the table as an earlier failure left it.</summary>
    public async Task<EInvoiceWaiting> GivenRowAsync(RecordedEvent recorded, DateTimeOffset firstFailureAt, DateTimeOffset nextAt, int failures = 1, string lastError = "connection refused")
    {
        var row = new EInvoiceWaiting(Tenant, recorded.Stream, recorded.Version, firstFailureAt, nextAt, failures, lastError);
        await Waiting.SaveAsync(row, Ct);
        return row;
    }

    /// <summary>The last sync filled the copy with these numbers.</summary>
    public Task GivenRegisterAsync(params string[] numbers) => Receivers.ReplaceAsync(Channel.Code, Channel.Environment, numbers, Clock.Now, Ct);

    /// <summary>Renders the PDFs of these documents, as the render subscriber would.</summary>
    public async Task RenderAsync(params string[] numbers)
    {
        foreach (var number in numbers)
        {
            await Render.HandleAsync(SeamKit.Posting(Kernel, number), Ct);
        }
    }
}
