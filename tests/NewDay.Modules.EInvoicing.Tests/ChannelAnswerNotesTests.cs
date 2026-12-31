using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using static NewDay.Modules.EInvoicing.Tests.EInvoicingTestData;
using static NewDay.Modules.EInvoicing.Tests.SeamKit;

namespace NewDay.Modules.EInvoicing.Tests;

/// <summary>
/// The implementer's tests for what decisions 27 and 29 of docs/specs/e-invoice-channel-seams.md leave open, as answered in
/// docs/system/components/Modules.EInvoicing.md: delivery reports and the operator's text, a text on an ordinary acceptance,
/// a blank id, and an id or an answer about it that cannot be used.
/// </summary>
public sealed class ChannelAnswerNotesTests
{
    private const string Said = "sent on 1 Nov";

    private static SendRig Rig() => SendRig.Create(
        new TestClock(Start), SetUp(), Customer(Buyer1, "Acme", "10000001", country: Home), InvoiceTo(Buyer1), Send());

    /// <summary>A rig whose channel takes e-arve files, so an id has a place in them.</summary>
    private static SendRig EArveRig(Func<EInvoiceDocumentIdRequest, string?> names)
    {
        var clock = new TestClock(Start);
        IModule[] modules = [.. AllModules(), new EArveChannel()];
        var kernel = new InMemoryKernel(ModuleCatalog.Build(modules), clock);
        Given(kernel, Person, Basics(new SetUpEInvoicing(Id(), EArveChannel.Code, EArveFormat.FormatCode, AutoSend: false, Receive: false), Si1(), Send()));
        return new SendRig(kernel, clock, new SeamChannel(clock, code: EArveChannel.Code) { Names = names }, providers: EInvoiceProviders.Of(modules));
    }

    private sealed class EArveChannel : IModule, IEInvoiceProviderSource
    {
        public const string Code = "notes-earve";

        public string Name => "test.notes-e-arve";

        public void Register(IModuleBuilder builder) => EInvoiceProviders.Register(builder, this);

        public IReadOnlyList<IEInvoiceFormat> EInvoiceFormats() => [];

        public IReadOnlyList<EInvoiceChannelInfo> EInvoiceChannels() => [new(Code, [EArveFormat.FormatCode], Sends: true, Receives: false) { Environment = EInvoiceEnvironments.Local }];
    }

    private static RecordEInvoiceDeliveryStatus Report(EInvoiceDeliveryState status, string? detail) => new(Id(), Si, "SI-1", 1, status, detail);

    private static OutboundEInvoiceAttempt Attempt(InMemoryKernel kernel) => Assert.Single(OutboundState(kernel)!.Attempts);

    [Fact]
    public async Task A_reports_detail_replaces_the_operators_text_and_a_report_without_one_leaves_it()
    {
        var rig = Rig();
        rig.Channel.AlreadyThere = _ => Said;
        await rig.DeliverAsync(Request(rig.Kernel));

        RunOk(rig.Kernel, Report(EInvoiceDeliveryState.Delivered, null));
        Assert.Equal((OutboundEInvoiceStatus.Delivered, true, Said), (Attempt(rig.Kernel).Status, Attempt(rig.Kernel).AlreadySent, Attempt(rig.Kernel).Detail));

        // The same report again records nothing, or every refresh would add an event.
        Assert.Empty(RunOk(rig.Kernel, Report(EInvoiceDeliveryState.Delivered, null)).Events);

        RunOk(rig.Kernel, Report(EInvoiceDeliveryState.ReceiverRejected, "unknown receiver"));
        Assert.Equal((true, "unknown receiver"), (Attempt(rig.Kernel).AlreadySent, Attempt(rig.Kernel).Detail));

        // An earlier report's detail is not kept beside a later status it does not belong to.
        RunOk(rig.Kernel, Report(EInvoiceDeliveryState.Delivered, null));
        Assert.Equal((true, Said), (Attempt(rig.Kernel).AlreadySent, Attempt(rig.Kernel).Detail));
        ReplayAssert.RebuildsIdenticalState(rig.Kernel);
    }

    [Fact]
    public async Task A_text_on_an_ordinary_acceptance_is_kept_without_the_mark_and_is_no_error()
    {
        var rig = Rig();
        RunOk(rig.Kernel, SetupAndSendTests.Sent(1) with { Detail = "queued" });

        var view = await ViewAsync(rig.Kernel);

        Assert.Equal((false, "queued"), (view.Attempts[0].AlreadySent, view.Attempts[0].Detail));
        Assert.Null(view.Error);
    }

    [Fact]
    public async Task A_rejection_with_the_same_text_as_the_acceptance_shows_it_as_the_error()
    {
        var rig = Rig();
        RunOk(rig.Kernel, SetupAndSendTests.Sent(1) with { Detail = "see the portal" });
        RunOk(rig.Kernel, Report(EInvoiceDeliveryState.ReceiverRejected, "see the portal"));

        var view = await ViewAsync(rig.Kernel);

        Assert.Equal(("receiver-rejected", "see the portal"), (view.Status, view.Error));
    }

    [Fact]
    public async Task A_channel_that_cannot_be_reached_for_an_id_waits_also_when_a_time_limit_was_the_cause()
    {
        var rig = EArveRig(_ => throw new EInvoiceChannelUnavailableException("timeout after 20 s", new TimeoutException()));
        var retries = new EInvoiceRetries(maxAttempts: 1);

        await Assert.ThrowsAsync<EInvoiceChannelUnavailableException>(() => retries.HandleAsync(rig.Worker, Request(rig.Kernel), Ct));

        Assert.Equal(OutboundEInvoiceStatus.Requested, Attempt(rig.Kernel).Status);
        Assert.Empty(rig.Channel.Sends);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" \t")]
    public async Task A_blank_id_counts_as_none(string blank)
    {
        var rig = EArveRig(_ => blank);

        Assert.Equal(EInvoiceOutcomeKind.Sent, (await rig.Worker.HandleAsync(Request(rig.Kernel), Ct)).Kind);

        Assert.Contains("invoiceId=\"SI-1\"", System.Text.Encoding.UTF8.GetString(Assert.Single(rig.Channel.Sends).Message.Content.Span), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("control character")]
    [InlineData("half of a pair")]
    [InlineData("throws")]
    public async Task An_id_that_cannot_be_used_ends_as_a_failed_attempt_and_nothing_is_sent(string what)
    {
        // A time limit from the channel's own code would otherwise pass for one of our database, which is waited for without end.
        var rig = EArveRig(_ => what switch
        {
            "control character" => "X\u0001",
            "half of a pair" => "X\ud800",
            _ => throw new TimeoutException(),
        });
        var retries = new EInvoiceRetries(maxAttempts: 2);

        await Assert.ThrowsAnyAsync<Exception>(() => retries.HandleAsync(rig.Worker, Request(rig.Kernel), Ct));
        Assert.Equal(EInvoiceOutcomeKind.Failed, (await retries.HandleAsync(rig.Worker, Request(rig.Kernel), Ct)).Kind);

        var attempt = Attempt(rig.Kernel);
        Assert.Equal((OutboundEInvoiceStatus.Failed, EInvoiceErrors.ChannelRejected), (attempt.Status, attempt.Error?.Code));
        Assert.Contains("was not sent", attempt.Error!.Message, StringComparison.Ordinal);
        Assert.Empty(rig.Channel.Sends);
    }
}
