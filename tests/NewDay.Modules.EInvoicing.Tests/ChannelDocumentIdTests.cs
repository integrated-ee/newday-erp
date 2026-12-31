using System.Text;
using System.Xml.Linq;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using static NewDay.Modules.EInvoicing.Tests.EInvoicingTestData;
using static NewDay.Modules.EInvoicing.Tests.SeamKit;

namespace NewDay.Modules.EInvoicing.Tests;

/// <summary>
/// docs/specs/e-invoice-channel-seams.md, decisions 27 and 28 (ES61, ES62, ES63), through the outbound worker and in the e-arve
/// format: the channel chooses the document's id once per attempt, and the file says whether it is a test. What the format
/// writes for a given id is in EArveDocumentIdTests.
/// </summary>
public sealed class ChannelDocumentIdTests
{
    private const string Channel = "toy-earve";

    /// <summary>Describes the test channel <see cref="Channel"/> for the e-arve format, in the given environment.</summary>
    private sealed class EArveChannelModule(string environment) : IModule, IEInvoiceProviderSource
    {
        public string Name => "test.e-arve-channel";

        public void Register(IModuleBuilder builder) => EInvoiceProviders.Register(builder, this);

        public IReadOnlyList<IEInvoiceFormat> EInvoiceFormats() => [];

        public IReadOnlyList<EInvoiceChannelInfo> EInvoiceChannels() => [new(Channel, [EArveFormat.FormatCode], Sends: true, Receives: false) { Environment = environment }];
    }

    /// <summary>SI-1 posted and requested through a channel for e-arve files, which gives ids as <paramref name="names"/> says.</summary>
    private static SendRig Requested(string environment = EInvoiceEnvironments.Local, Func<EInvoiceDocumentIdRequest, string?>? names = null)
    {
        var clock = new TestClock(Start);
        IModule[] modules = [.. AllModules(), new EArveChannelModule(environment)];
        var kernel = new InMemoryKernel(ModuleCatalog.Build(modules), clock);
        Given(kernel, Person, Basics(new SetUpEInvoicing(Id(), Channel, EArveFormat.FormatCode, AutoSend: false, Receive: false), Si1(), Send()));
        return new SendRig(kernel, clock, new SeamChannel(clock, environment, Channel) { Names = names }, providers: EInvoiceProviders.Of(modules));
    }

    private static Func<EInvoiceDocumentIdRequest, string?> Prefix(string prefix) => r => prefix + r.DocumentNo;

    private static XElement File(SeamSend send) => XDocument.Parse(Encoding.UTF8.GetString(send.Message.Content.Span)).Root!;

    private static string? InvoiceId(SeamSend send) => File(send).Element("Invoice")?.Attribute("invoiceId")?.Value;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ES61_the_channels_id_is_in_the_file_and_a_second_delivery_sends_the_same_bytes(bool restarted)
    {
        // [SCENARIO] ES61: the operator took the first message but its answer was lost, so the event is delivered again (N25),
        // by the same server or by one that has started since.
        var rig = Requested(names: Prefix("X-"));
        rig.Channel.LoseAnswer = _ => new EInvoiceChannelUnavailableException("timeout");
        await Assert.ThrowsAsync<EInvoiceChannelUnavailableException>(() => rig.Worker.HandleAsync(Request(rig.Kernel), Ct));

        rig.Channel.LoseAnswer = null;
        rig.Clock.Advance(TimeSpan.FromMinutes(5));
        if (restarted)
        {
            rig.Restart();
        }

        Assert.Equal(EInvoiceOutcomeKind.Sent, (await rig.Worker.HandleAsync(Request(rig.Kernel), Ct)).Kind);

        Assert.Equal(2, rig.Channel.Sends.Count);
        var invoice = File(rig.Channel.Sends[0]).Element("Invoice")!;
        Assert.Equal(
            ("X-SI-1", "SI-1", "SI-1", "Arve SI-1"),
            (invoice.Attribute("invoiceId")?.Value, invoice.Element("InvoiceInformation")?.Element("InvoiceNumber")?.Value,
             invoice.Element("PaymentInfo")?.Element("PaymentId")?.Value, invoice.Element("PaymentInfo")?.Element("PaymentDescription")?.Value));
        Assert.Equal(rig.Channel.Sends[0].Message.Content.ToArray(), rig.Channel.Sends[1].Message.Content.ToArray());

        // What is recorded and stored is the file with the channel's id.
        var sent = Assert.Single(Logged<EInvoiceSent>(rig.Kernel));
        Assert.Equal(Sha256(rig.Channel.Sends[0].Message.Content.Span), sent.ContentSha256);
        Assert.Equal(rig.Channel.Sends[0].Message.Content.ToArray(), await rig.Content.ReadAsync(Tenant, Company, sent.ContentSha256, Ct));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task ES62_an_attempt_keeps_the_id_it_was_written_with_and_the_next_attempt_asks_again(bool operatorHasIt, bool restarted)
    {
        // [SCENARIO] ES62: the channel gives other ids from now on, e.g. after an update. Attempt 1 goes out again as it was
        // stored, whether the operator had taken it or could not be reached at all; attempt 2 is a file of its own.
        var rig = Requested(names: Prefix("X-"));
        if (operatorHasIt)
        {
            rig.Channel.LoseAnswer = _ => new EInvoiceChannelUnavailableException("timeout");
        }
        else
        {
            rig.Channel.GoDown();
        }

        await Assert.ThrowsAsync<EInvoiceChannelUnavailableException>(() => rig.Worker.HandleAsync(Request(rig.Kernel), Ct));

        rig.Channel.LoseAnswer = null;
        rig.Channel.ComeUp();
        rig.Channel.Names = Prefix("Y-");
        rig.Clock.Advance(TimeSpan.FromMinutes(5));
        if (restarted)
        {
            rig.Restart();
        }

        Assert.Equal(EInvoiceOutcomeKind.Sent, (await rig.Worker.HandleAsync(Request(rig.Kernel), Ct)).Kind);
        RunOk(rig.Kernel, Send(reason: "The customer lost it"));
        Assert.Equal(EInvoiceOutcomeKind.Sent, (await rig.Worker.HandleAsync(Request(rig.Kernel), Ct)).Kind);

        Assert.Equal(["X-SI-1", "X-SI-1", "Y-SI-1"], rig.Channel.Sends.Select(InvoiceId));
        Assert.Equal(rig.Channel.Sends[0].Message.Content.ToArray(), rig.Channel.Sends[1].Message.Content.ToArray());
        Assert.Equal(rig.Channel.Sends.Skip(1).Select(s => Sha256(s.Message.Content.Span)), OutboundState(rig.Kernel)!.Attempts.Select(a => a.ContentSha256));
    }

    [Fact]
    public async Task Decision_27_the_id_is_asked_for_once_per_attempt_with_what_identifies_the_document()
    {
        // [SCENARIO] Decision 27: "before the file is written", so a delivery that has a stored file does not ask. An answer
        // depends on the request only, so everything in it has to be right.
        var rig = Requested(names: Prefix("X-"));
        rig.Channel.GoDown();
        await Assert.ThrowsAsync<EInvoiceChannelUnavailableException>(() => rig.Worker.HandleAsync(Request(rig.Kernel), Ct));
        rig.Channel.ComeUp();
        rig.Clock.Advance(TimeSpan.FromMinutes(5));
        await rig.Worker.HandleAsync(Request(rig.Kernel), Ct);
        await rig.Worker.HandleAsync(Request(rig.Kernel), Ct); // recorded already
        RunOk(rig.Kernel, Send(reason: "again"));
        await rig.Worker.HandleAsync(Request(rig.Kernel), Ct);
        RunOk(rig.Kernel, CreditSi1());
        RunOk(rig.Kernel, Send("SC-1", Sc));
        await rig.Worker.HandleAsync(Request(rig.Kernel, "SC-1"), Ct);

        var account = new EInvoiceChannelAccount(Tenant, Company, CompanyRegNo, CompanyVatNo);
        Assert.Equal(
            [
                new EInvoiceDocumentIdRequest(account, EInvoiceKind.Invoice, Si, "SI-1", 1),
                new EInvoiceDocumentIdRequest(account, EInvoiceKind.Invoice, Si, "SI-1", 2),
                new EInvoiceDocumentIdRequest(account, EInvoiceKind.CreditNote, Sc, "SC-1", 1),
            ],
            rig.Channel.NameRequests);
        Assert.Equal("X-SC-1", InvoiceId(rig.Channel.Sends[^1]));
    }

    [Fact]
    public async Task Decision_27_an_id_with_characters_of_XML_reaches_the_channel_whole()
    {
        // [SCENARIO] Decision 27: a channel "reads it from the file", so what it reads is what it gave.
        const string id = "A&B <\"1\"> 'õ' ]]> &amp;";
        var rig = Requested(names: _ => id);

        Assert.Equal(EInvoiceOutcomeKind.Sent, (await rig.Worker.HandleAsync(Request(rig.Kernel), Ct)).Kind);

        Assert.Equal(id, InvoiceId(Assert.Single(rig.Channel.Sends)));
    }

    [Fact]
    public async Task Decision_27_a_channel_that_gives_no_id_gets_the_invoice_number()
    {
        // [SCENARIO] Decision 27: "Without an id nothing changes".
        var rig = Requested();

        await rig.Worker.HandleAsync(Request(rig.Kernel), Ct);

        Assert.Equal("SI-1", InvoiceId(Assert.Single(rig.Channel.Sends)));
    }

    [Theory]
    [InlineData("test", "YES")]
    [InlineData("live", "NO")]
    [InlineData("local", null)]
    public async Task ES63_the_file_a_channel_gets_says_whether_it_is_a_test(string environment, string? expected)
    {
        // [SCENARIO] ES63 through the worker: a live file marked as a test would not be paid, a test file marked live would be.
        var rig = Requested(environment);

        Assert.Equal(EInvoiceOutcomeKind.Sent, (await rig.Worker.HandleAsync(Request(rig.Kernel), Ct)).Kind);

        var header = File(Assert.Single(rig.Channel.Sends)).Element("Header")!;
        Assert.Equal(expected, header.Element("Test")?.Value);
        Assert.Equal(expected is null ? "Date" : "Test", header.Elements().First().Name.LocalName);
    }
}
