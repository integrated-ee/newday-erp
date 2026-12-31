using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.EInvoicing.Tests.EInvoicingTestData;

namespace NewDay.Modules.EInvoicing.Tests;

/// <summary>
/// docs/specs/e-invoice-channel-seams.md, 24a, 24b, 24c, 24f and 24g after the review of #84: an answer that can never be stored,
/// a connection made at the operator's other service, and the environment a person names.
/// </summary>
public sealed class ConnectChannelServiceTests
{
    private const string Fake = FakeChannel.ChannelCode;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // ---- An answer that cannot be stored (24b) -------------------------------------------------------------------------------

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ES56a_after_a_day_an_operator_that_answered_is_not_called_again_and_only_the_recording_is_tried(bool accepted)
    {
        var rig = ConnectRig.Create();
        if (!accepted)
        {
            rig.Channel.Refuse("fake.no", "No");
        }

        rig.Dead = true;
        await Record.ExceptionAsync(() => rig.Send.DeliverAsync(rig.AskConnect()));
        await rig.Send.RoundsUntilAsync(Start.AddHours(24).AddMinutes(-1));
        var calls = rig.Channel.Asked.Select(c => c.At).ToArray();
        Assert.True(calls.Length > 1, "Within the day the operator is asked again.");

        await rig.Send.RoundsUntilAsync(Start.AddHours(72));

        Assert.Equal(calls, rig.Channel.Asked.Select(c => c.At));
        Assert.Equal(EInvoiceConnectionOperation.Connect, rig.State()!.Pending);
        rig.Dead = false;
        await rig.Send.RoundsUntilAsync(Start.AddHours(73));
        Assert.Equal(calls.Length, rig.Channel.Asked.Count);
        Assert.Equal((false, null, EInvoiceErrors.ChannelUnavailable), (rig.State()!.Connected, rig.State()!.Pending, rig.State()!.Error?.Code));
        Assert.StartsWith("The operator answered, but the answer could not be stored", rig.State()!.Error!.Message, StringComparison.Ordinal);
        Assert.Contains("not known whether the operator carried it out", rig.State()!.Error!.Message, StringComparison.Ordinal);
        Assert.Empty(await rig.Send.RowsAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ES56d_a_request_that_was_never_answered_ends_after_a_day_without_another_call(bool disconnect)
    {
        // The server was off for three days, and the operator would answer now. Nobody waits for a request that old.
        var rig = ConnectRig.Create();
        rig.Channel.Fault = () => new EInvoiceChannelUnavailableException("connection refused");
        await rig.Send.DeliverAsync(disconnect ? rig.AskDisconnect() : rig.AskConnect());
        Assert.False(Assert.Single(await rig.Send.RowsAsync()).Answered);
        Assert.Single(rig.Channel.Asked);
        rig.Channel.Fault = null;
        rig.Clock.Now = Start.AddHours(72);
        rig.Send.Restart();

        await rig.Send.RoundsUntilAsync(Start.AddHours(73));

        Assert.Single(rig.Channel.Asked);
        Assert.Equal((false, null, EInvoiceErrors.ChannelUnavailable), (rig.State()!.Connected, rig.State()!.Pending, rig.State()!.Error?.Code));
        Assert.StartsWith("The request could not be completed within 24 hours", rig.State()!.Error!.Message, StringComparison.Ordinal);
        Assert.Contains("not known whether the operator carried it out", rig.State()!.Error!.Message, StringComparison.Ordinal);
        Assert.Contains("connection refused", rig.State()!.Error!.Message, StringComparison.Ordinal);
        Assert.Empty(await rig.Send.RowsAsync());
    }

    // ---- A connection made at the other service (24f) --------------------------------------------------------------------------

    [Fact]
    public async Task ES59a_a_connection_made_at_the_test_service_is_none_at_the_live_one_and_connecting_again_works()
    {
        var rig = new MovingRig(EInvoiceEnvironments.Test);
        rig.Channel.Accept("Confirm it", Start.AddHours(1));
        await rig.AskAsync(new ConnectEInvoiceChannel(Id()));
        Assert.Equal((true, false), ((await rig.StatusAsync()).Connection!.Connected, (await rig.StatusAsync()).Connection!.ConnectedElsewhere));

        rig.MoveTo(EInvoiceEnvironments.Live);
        rig.Clock.Now = Start.AddDays(2);
        await rig.Send.Receivers.ReplaceAsync(Fake, EInvoiceEnvironments.Live, ["99999999"], rig.Clock.Now, Ct);
        var row = await rig.StatusAsync();

        Assert.Equal(new EInvoiceConnectionView(false, false, null, null, null, null, ConnectedElsewhere: true), row.Connection);
        Assert.Equal((EInvoiceEnvironments.Live, false), (row.Environment, row.ConfirmationMissing));

        rig.Channel.Accept("Welcome");
        await rig.AskAsync(new ConnectEInvoiceChannel(Id(), Environment: EInvoiceEnvironments.Live, RegistrationNumber: CompanyRegNo));
        Assert.Equal(new EInvoiceConnectionView(true, false, null, "Welcome", null, null, RegistrationNumber: CompanyRegNo), (await rig.StatusAsync()).Connection);
    }

    [Fact]
    public async Task A_refusal_at_the_live_service_is_shown_beside_the_connection_made_at_the_test_service()
    {
        var rig = new MovingRig(EInvoiceEnvironments.Test);
        await rig.AskAsync(new ConnectEInvoiceChannel(Id()));
        rig.MoveTo(EInvoiceEnvironments.Live);
        rig.Channel.Refuse("fake.no", "Another operator is active");

        await rig.AskAsync(new ConnectEInvoiceChannel(Id(), Environment: EInvoiceEnvironments.Live, RegistrationNumber: CompanyRegNo));

        Assert.Equal(new EInvoiceConnectionView(false, false, null, null, null, "Another operator is active", ConnectedElsewhere: true), (await rig.StatusAsync()).Connection);
    }

    [Fact]
    public async Task A_connection_without_an_environment_counts_as_one_at_the_other_service()
    {
        var rig = new MovingRig(EInvoiceEnvironments.Test);
        await rig.AskAsync(new ConnectEInvoiceChannel(Id()));

        var row = await rig.StatusAsync(new WithoutEnvironment(rig.Kernel));

        Assert.Equal(new EInvoiceConnectionView(false, false, null, null, null, null, ConnectedElsewhere: true), row.Connection);
    }

    [Fact]
    public async Task What_the_operator_said_on_a_disconnect_at_the_test_service_is_not_shown_at_the_live_one()
    {
        var rig = new MovingRig(EInvoiceEnvironments.Test);
        rig.Channel.Accept("Goodbye");
        await rig.AskAsync(new DisconnectEInvoiceChannel(Id()));
        Assert.Equal("Goodbye", (await rig.StatusAsync()).Connection!.Detail);

        rig.MoveTo(EInvoiceEnvironments.Live);

        Assert.Equal(new EInvoiceConnectionView(false, false, null, null, null, null), (await rig.StatusAsync()).Connection);
    }

    // ---- The environment the person saw (24a) ----------------------------------------------------------------------------------

    [Theory]
    [InlineData("test", "live", false)]
    [InlineData("live", "test", false)]
    [InlineData("live", null, false)]
    [InlineData("test", "live", true)]
    [InlineData("live", null, true)]
    public void ES54a_a_request_for_another_environment_or_for_live_without_naming_it_is_refused(string described, string? named, bool disconnect)
    {
        var rig = new ConnectRig(described, more: [SetUp()]);
        Command command = disconnect ? new DisconnectEInvoiceChannel(Id(), named) : new ConnectEInvoiceChannel(Id(), false, named);

        var refused = Run(rig.Kernel, command);

        Assert.Equal((EInvoiceErrors.EnvironmentNotConfirmed, "environment"), (Assert.Single(refused.Errors).Code, refused.Errors[0].Field));
        Assert.Empty(rig.Events());
    }

    [Theory]
    [InlineData("local", null)]
    [InlineData("test", null)]
    [InlineData("local", "local")]
    [InlineData("test", "test")]
    [InlineData("live", "live")]
    public void ES54a_the_described_environment_is_accepted_and_only_live_must_be_named(string described, string? named)
    {
        var rig = new ConnectRig(described, more: [SetUp()]);

        rig.Ask(new ConnectEInvoiceChannel(Id(), true, named, CompanyRegNo));

        Assert.Equal([new EInvoiceChannelConnectRequested(Fake, true, described, CompanyRegNo)], rig.Events());
    }

    [Fact]
    public void ES54a_a_command_that_is_run_after_the_service_changed_is_refused()
    {
        // As an approval does: the command was stored while the channel was at the test service.
        var rig = new MovingRig(EInvoiceEnvironments.Test);
        var stored = new ConnectEInvoiceChannel(Id(), false, EInvoiceEnvironments.Test);
        Assert.True(rig.Kernel.Simulate(SignIn(rig.Kernel, Person), CommandPlan.Of(stored)).Succeeded);

        rig.MoveTo(EInvoiceEnvironments.Live);

        Assert.Equal(EInvoiceErrors.EnvironmentNotConfirmed, Assert.Single(Run(rig.Kernel, stored).Errors).Code);
    }

    // ---- A channel that cannot receive (24g) -----------------------------------------------------------------------------------

    [Fact]
    public void ES54b_a_channel_that_cannot_receive_is_connected_for_sending_only()
    {
        var rig = new MovingRig(EInvoiceEnvironments.Test, receives: false);

        var error = Assert.Single(Run(rig.Kernel, new ConnectEInvoiceChannel(Id())).Errors);

        Assert.Equal((EInvoiceErrors.ReceivingNotSupported, "sendOnly", "e-invoice.connect-channel"), (error.Code, error.Field, error.Suggestion?.Command));
        RunOk(rig.Kernel, new ConnectEInvoiceChannel(Id(), SendOnly: true));
        RunOk(new MovingRig(EInvoiceEnvironments.Test, receives: false).Kernel, new DisconnectEInvoiceChannel(Id()));
    }

    /// <summary>A company whose server is started again for another service of the operator, on one kernel and one set of stores.</summary>
    private sealed class MovingRig
    {
        private readonly Descriptions _descriptions;
        private readonly IModule[] _modules;

        public MovingRig(string environment, bool receives = true)
        {
            Clock = new TestClock(Start);
            _descriptions = new Descriptions(receives) { Environment = environment };
            _modules = [.. AllModules(environment: environment), _descriptions];
            Kernel = new InMemoryKernel(ModuleCatalog.Build(_modules), Clock);
            Given(Kernel, Person, Basics([SetUp()]));
            Channel = new OnboardingChannel(Clock, environment);
            Send = new SendRig(Kernel, Clock, Channel, null, EInvoiceProviders.Of(_modules));
        }

        public TestClock Clock { get; }

        public InMemoryKernel Kernel { get; }

        public OnboardingChannel Channel { get; private set; }

        public SendRig Send { get; }

        public void MoveTo(string environment)
        {
            _descriptions.Environment = environment;
            Channel = new OnboardingChannel(Clock, environment);
            Send.Restart([Channel]);
        }

        public Task<EInvoiceOutcome> AskAsync(Command command)
        {
            RunOk(Kernel, command);
            return Send.DeliverAsync(Kernel.Log[^1]);
        }

        public async Task<EInvoiceChannelStatusRow> StatusAsync(IStateStore? state = null)
        {
            var query = Assert.Single(Kernel.Catalog.Queries, q => q.Name == "e-invoice.channel-status");
            var services = new Services(new Dictionary<Type, object>
            {
                [typeof(IEInvoiceReceiverStore)] = Send.Receivers,
                [typeof(IEInvoiceWaitStore)] = Send.Waiting,
                [typeof(IEnumerable<IEInvoiceChannel>)] = new IEInvoiceChannel[] { Channel },
                [typeof(InstalledEInvoiceProviders)] = new InstalledEInvoiceProviders(EInvoiceProviders.Of(_modules), Documents: true),
            });
            var scope = new ReadScope(Tenant, Company, state ?? Kernel, Kernel, Kernel.Explainer()) { SeesUntrustedText = true, Services = services };
            return Assert.IsType<EInvoiceChannelStatusRow>(Assert.Single((await query.Read(scope, new QueryRequest(new Dictionary<string, string>(), null, 100), Ct)).Rows));
        }
    }

    /// <summary>The connection as an old state without an environment.</summary>
    private sealed class WithoutEnvironment(IStateStore inner) : IStateStore
    {
        public async Task<StateRow?> GetStateAsync(TenantId tenant, StreamId stream, CancellationToken cancellationToken = default) =>
            await inner.GetStateAsync(tenant, stream, cancellationToken) is { } row
                ? row.State is EInvoiceConnectionState connection ? row with { State = connection with { Environment = null } } : row
                : null;

        public Task<IReadOnlyList<StateRow>> ListStatesAsync(TenantId tenant, string category, string keyPrefix, string? after, int limit, CancellationToken cancellationToken = default) =>
            inner.ListStatesAsync(tenant, category, keyPrefix, after, limit, cancellationToken);

        public Task<long?> LastNumberAsync(TenantId tenant, CompanyId company, string series, CancellationToken cancellationToken = default) =>
            inner.LastNumberAsync(tenant, company, series, cancellationToken);
    }

    private sealed class Descriptions(bool receives) : IModule, IEInvoiceProviderSource
    {
        public required string Environment { get; set; }

        public string Name => "test.moving-service";

        public void Register(IModuleBuilder builder) => EInvoiceProviders.Register(builder, this);

        public IReadOnlyList<IEInvoiceFormat> EInvoiceFormats() => [];

        public IReadOnlyList<EInvoiceChannelInfo> EInvoiceChannels() =>
            [new EInvoiceChannelInfo(Fake, [TestJsonFormat.FormatCode], Sends: true, Receives: receives) { Environment = Environment, Onboards = true }];
    }

    private sealed class Services(Dictionary<Type, object> known) : IServiceProvider
    {
        public object? GetService(Type serviceType) => known.GetValueOrDefault(serviceType);
    }
}
