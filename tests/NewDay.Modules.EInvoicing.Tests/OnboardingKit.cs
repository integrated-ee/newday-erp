using System.Collections.Concurrent;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Documents;
using NewDay.Modules.Finance;
using static NewDay.Modules.EInvoicing.Tests.EInvoicingTestData;

namespace NewDay.Modules.EInvoicing.Tests;

/// <summary>One connect or disconnect an <see cref="OnboardingChannel"/> was asked for, also when it could not be reached.</summary>
public sealed record OnboardingCall(DateTimeOffset At, EInvoiceConnectionOperation Operation, EInvoiceChannelAccount Account, bool? SendOnly);

/// <summary>
/// The spec's "onboarding channel" (docs/specs/e-invoice-channel-seams.md, decision 24): a <see cref="SeamChannel"/> whose
/// operator needs an agreement with each company. It accepts everything until a test says otherwise. It also lists its
/// receivers, as ES59 needs.
/// </summary>
public sealed class OnboardingChannel(TestClock clock, string environment = EInvoiceEnvironments.Local, string code = FakeChannel.ChannelCode)
    : SeamChannel(clock, environment, code), IEInvoiceOnboarding, IEInvoiceReceiverRegister
{
    private readonly TestClock _clock = clock;
    private readonly ConcurrentQueue<OnboardingCall> _calls = new();

    /// <summary>Every connect and disconnect, in order.</summary>
    public IReadOnlyList<OnboardingCall> Asked => [.. _calls];

    /// <summary>The operator's answer.</summary>
    public Func<EInvoiceConnectionOperation, EInvoiceConnectionResult> Answer { get; set; } = _ => new EInvoiceConnectionResult(true, null, null);

    /// <summary>What a call throws; null when it gets through.</summary>
    public Func<Exception?>? Fault { get; set; }

    /// <summary>Runs inside a call before the answer: a slow operator.</summary>
    public Func<CancellationToken, Task>? Slow { get; set; }

    public void Refuse(string code, string message) => Answer = _ => new EInvoiceConnectionResult(false, null, new EInvoiceProblem(code, message));

    public void Accept(string? detail = null, DateTimeOffset? confirmBy = null) => Answer = _ => new EInvoiceConnectionResult(true, detail, null, confirmBy);

    public Task<EInvoiceConnectionResult> ConnectAsync(EInvoiceChannelAccount account, bool sendOnly, CancellationToken cancellationToken = default) =>
        CallAsync(EInvoiceConnectionOperation.Connect, account, sendOnly, cancellationToken);

    public Task<EInvoiceConnectionResult> DisconnectAsync(EInvoiceChannelAccount account, CancellationToken cancellationToken = default) =>
        CallAsync(EInvoiceConnectionOperation.Disconnect, account, null, cancellationToken);

    public Task<IReadOnlyList<string>> ListReceiversAsync(CancellationToken cancellationToken = default) => Task.FromResult<IReadOnlyList<string>>([]);

    public string? NumberOf(EInvoiceParty buyer) => buyer?.RegistrationNumber;

    private async Task<EInvoiceConnectionResult> CallAsync(EInvoiceConnectionOperation operation, EInvoiceChannelAccount account, bool? sendOnly, CancellationToken cancellationToken)
    {
        _calls.Enqueue(new OnboardingCall(_clock.Now, operation, account, sendOnly));
        if (Slow is { } slow)
        {
            await slow(cancellationToken);
        }

        return Fault?.Invoke() is { } fault ? throw fault : Answer(operation);
    }
}

/// <summary>
/// Describes the test channels a second time (ADR 0066: the last description counts): <c>fake</c> and <c>second</c> need an
/// agreement, <c>plain</c> does not.
/// </summary>
public sealed class OnboardingDescriptions(string environment = EInvoiceEnvironments.Local, bool receives = true) : IModule, IEInvoiceProviderSource
{
    public const string Second = "second";

    public const string Plain = "plain";

    public string Name => "test.onboarding";

    /// <summary>The operator's service the channels are at; a test changes it as a new start of the server would.</summary>
    public string Environment { get; set; } = environment;

    public void Register(IModuleBuilder builder) => EInvoiceProviders.Register(builder, this);

    public IReadOnlyList<IEInvoiceFormat> EInvoiceFormats() => [];

    public IReadOnlyList<EInvoiceChannelInfo> EInvoiceChannels() => [Info(FakeChannel.ChannelCode, true), Info(Second, true), Info(Plain, false)];

    private EInvoiceChannelInfo Info(string code, bool onboards) =>
        new(code, [TestJsonFormat.FormatCode], Sends: true, Receives: receives) { Environment = Environment, Onboards = onboards };
}

/// <summary>A company on an onboarding channel, with the workers and the status query, on one clock.</summary>
public sealed class ConnectRig
{
    public const string Why = "The company starts sending e-invoices";

    private readonly OnboardingDescriptions _descriptions;

    public ConnectRig(string environment = EInvoiceEnvironments.Local, EInvoiceWorkerOptions? options = null, bool receives = true, bool details = true, params Command[] more)
    {
        _descriptions = new OnboardingDescriptions(environment, receives);
        Clock = new TestClock(Start);
        Modules = [.. AllModules(environment: environment), _descriptions];
        Kernel = new InMemoryKernel(ModuleCatalog.Build(Modules), Clock);
        Given(Kernel, Person, [.. Basics(more).Where(c => details || c is not SetCompanyDetails)]);
        Channel = new OnboardingChannel(Clock, environment);
        Send = new SendRig(Kernel, Clock, Channel, options, EInvoiceProviders.Of(Modules), workerKernel: new UnstorableKernel(Kernel, _ => Dead));
    }

    public IModule[] Modules { get; }

    public TestClock Clock { get; }

    public InMemoryKernel Kernel { get; }

    public OnboardingChannel Channel { get; private set; }

    public SendRig Send { get; }

    /// <summary>While true nothing the worker records is stored: the server dies after the operator's answer.</summary>
    public bool Dead { get; set; }

    /// <summary>The company of the test data, set up for the onboarding channel; nothing requested.</summary>
    public static ConnectRig Create(bool receive = true) => new(more: [SetUp(receive: receive)]);

    /// <summary>The server starts again, now at another service of the operator.</summary>
    public void MoveTo(string environment)
    {
        _descriptions.Environment = environment;
        Channel = new OnboardingChannel(Clock, environment);
        Send.Restart([Channel]);
    }

    public static StreamId Stream(string channel = FakeChannel.ChannelCode) => new("e-invoicing.connection", $"{Company.Value:D}:{channel}");

    public EInvoiceConnectionState? State(string channel = FakeChannel.ChannelCode) => Kernel.State<EInvoiceConnectionState>(Stream(channel));

    public IReadOnlyList<RecordedEvent> Recorded(string channel = FakeChannel.ChannelCode) => [.. Kernel.Log.Where(e => e.Stream == Stream(channel))];

    public IReadOnlyList<Event> Events(string channel = FakeChannel.ChannelCode) => [.. Recorded(channel).Select(e => e.Event)];

    /// <summary>A person asks; nothing is delivered yet.</summary>
    public RecordedEvent Ask(Command command)
    {
        RunOk(Kernel, command);
        return Kernel.Log[^1];
    }

    public RecordedEvent AskConnect(bool sendOnly = false, string? environment = null, string? number = null) => Ask(new ConnectEInvoiceChannel(Id(), sendOnly, environment, number));

    public RecordedEvent AskDisconnect(string? environment = null, string? number = null) => Ask(new DisconnectEInvoiceChannel(Id(), environment, number));

    /// <summary>Somebody corrects the registration number on the company card; null takes it away.</summary>
    public void Card(string? number) => RunOk(Kernel, Profile() with { RegistrationNumber = number });

    /// <summary>A person connects and the operator accepts.</summary>
    public async Task ConnectedAsync(bool sendOnly = false, string? detail = null, DateTimeOffset? confirmBy = null)
    {
        Channel.Accept(detail, confirmBy);
        await Send.DeliverAsync(AskConnect(sendOnly));
        Assert.True(State()?.Connected, "Test setup: the company must be connected.");
    }

    /// <summary>The one row of <c>e-invoice.channel-status</c> as a person reads it, or null.</summary>
    public async Task<EInvoiceChannelStatusRow?> StatusAsync()
    {
        var query = Assert.Single(Kernel.Catalog.Queries, q => q.Name == "e-invoice.channel-status");
        var services = new Dictionary<Type, object>
        {
            [typeof(IEInvoiceReceiverStore)] = Send.Receivers,
            [typeof(IEInvoiceWaitStore)] = Send.Waiting,
            [typeof(IEInvoiceChannel)] = Channel,
            [typeof(IEnumerable<IEInvoiceChannel>)] = new IEInvoiceChannel[] { Channel },
            [typeof(InstalledEInvoiceProviders)] = new InstalledEInvoiceProviders(EInvoiceProviders.Of(Modules), Documents: true),
            [typeof(TimeProvider)] = Clock,
        };
        var scope = new ReadScope(Tenant, Company, Kernel, Kernel, Kernel.Explainer()) { SeesUntrustedText = true, Services = new Services(services) };
        var page = await query.Read(scope, new QueryRequest(new Dictionary<string, string>(), null, 100), Ct);
        Assert.Null(page.Next);
        return page.Rows.Count == 0 ? null : Assert.IsType<EInvoiceChannelStatusRow>(Assert.Single(page.Rows));
    }

    private sealed class Services(Dictionary<Type, object> known) : IServiceProvider
    {
        public object? GetService(Type serviceType) => known.GetValueOrDefault(serviceType);
    }
}
