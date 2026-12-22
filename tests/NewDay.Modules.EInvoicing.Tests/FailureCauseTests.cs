using System.Globalization;
using System.Text;
using NewDay.Kernel;
using static NewDay.Modules.EInvoicing.Tests.EInvoicingTestData;
using static NewDay.Modules.EInvoicing.Tests.SeamKit;

namespace NewDay.Modules.EInvoicing.Tests;

/// <summary>
/// docs/specs/e-invoice-channel-seams.md, decisions 6, 11 and 12 as decided on 22 Dec 2026: why a call did not work is kept
/// and shown, as one short line without control characters, credentials, headers or what an address holds beyond its host. The
/// text comes from outside. It is checked in every place it reaches: the waiting row, the document that is given up, the
/// register's status and what waits for the register.
/// </summary>
public sealed class FailureCauseTests
{
    private const int Longest = 200;

    private static readonly DateTimeOffset T = Start;

    /// <summary>A cause as a channel could pass it on, what must still be there, and what must be nowhere.</summary>
    public static TheoryData<string, string[], string[]> Causes => new()
    {
        { "timeout after 120 s", ["timeout after 120 s"], [] },
        {
            "POST https://sender:pa55w0rd@service.example:8443/api/v2/invoices?key=k3y-1234&lang=et#top answered 502 Bad Gateway",
            ["service.example", "502 Bad Gateway"],
            ["sender", "pa55w0rd", "k3y-1234", "/api", "lang=et", "#top"]
        },
        { "No route to \"http://10.0.0.7/send?token=t0k3n\" (timeout)", ["10.0.0.7", "timeout"], ["t0k3n", "/send", "?"] },
        { "GET /api/list?key=k3y-1234 failed: 503", ["failed: 503"], ["k3y-1234"] },
        { "401 Unauthorized. Authorization: Bearer eyJhbGci.OiJub25l-abc", ["401 Unauthorized"], ["eyJhbGci", "OiJub25l"] },
        { "403 Forbidden (X-Api-Key: 5f2b 77aa)", ["403 Forbidden"], ["5f2b", "77aa"] },
        { "The token Bearer eyJhbGci.OiJub25l-abc has expired", ["has expired"], ["eyJhbGci", "OiJub25l"] },
        { "login failed: client_secret=s3cr3t-value, retry later", ["login failed", "retry later"], ["s3cr3t-value"] },
        { "{\"error\":\"expired\",\"access_token\":\"tok-998877\",\"password\": \"two words\"}", ["expired"], ["tok-998877", "two words"] },
        { "\r\n  \r\nBad gateway\r\nSet-Cookie: session=abc123\r\nServer: x", ["Bad gateway"], ["abc123", "Set-Cookie", "Server"] },
        { "bell\u0007 tab\there null\0 turned\u202Eback \u2028 next line", ["bell tab here null turnedback"], ["next line"] },
        { new string('x', 5_000), ["xxxxx"], [] },
        { string.Concat(Enumerable.Repeat("öö🙂 ", 200)), ["öö🙂 öö🙂"], [] },
    };

    [Theory]
    [MemberData(nameof(Causes))]
    public async Task What_a_waiting_send_and_the_document_keep_of_a_cause(string cause, string[] kept, string[] gone)
    {
        // [SCENARIO] ES28b: a person's send waits, and after 24 hours the document says why.
        var rig = SendRig.Create(new TestClock(T), SetUp(), Customer(Buyer1, "Acme", "10000001", country: Home), InvoiceTo(Buyer1), Send());
        rig.Channel.GoDown(cause);
        await rig.DeliverAsync(Request(rig.Kernel));
        AssertCause(Assert.Single(await rig.RowsAsync()).LastError, kept, gone);

        rig.Clock.Now = T + TimeSpan.FromHours(24);
        Assert.Equal(EInvoiceOutcomeKind.Failed, Assert.Single(await rig.RoundAsync()).Kind);

        var message = Assert.Single(Logged<EInvoiceSendFailed>(rig.Kernel)).Message;
        Assert.Contains("not known", message, StringComparison.OrdinalIgnoreCase);
        AssertCause(Cause(message), kept, gone);
        Assert.Equal(message, Assert.Single((await ViewAsync(rig.Kernel)).Attempts).Error);
    }

    [Theory]
    [MemberData(nameof(Causes))]
    public async Task What_the_register_and_what_waits_for_it_keep_of_a_cause(string cause, string[] kept, string[] gone)
    {
        // [SCENARIO] ES28b with ES12 and ES23: the first sync fails, so an automatic send waits; after 24 hours the document
        // says why.
        var clock = new TestClock(T);
        var channel = new RegisterChannel(clock) { ListFault = () => new EInvoiceChannelUnavailableException(cause) };
        var kernel = NewCompanyKernel(clock, SetUp(autoSend: true), Customer(Buyer1, "Acme", "10000001", country: Home), InvoiceTo(Buyer1));
        var rig = new SendRig(kernel, clock, channel);

        var synced = await new EInvoiceRegisterSync(rig.Receivers, clock).RunAsync(channel, Ct);

        AssertCause(synced.Error!.Message, kept, gone);
        AssertCause((await rig.Receivers.StatusAsync(channel.Code, channel.Environment, Ct)).ErrorMessage!, kept, gone);

        await rig.DeliverAsync(Posting(kernel));
        AssertOneCleanLine(Assert.Single(await rig.RowsAsync()).LastError, gone);
        clock.Now = T + TimeSpan.FromHours(24);
        Assert.Equal(EInvoiceOutcomeKind.AutoSendRefused, Assert.Single(await rig.RoundAsync()).Kind);

        var problem = Assert.Single(Assert.Single(Logged<EInvoiceAutoSendRefused>(kernel)).Problems);
        Assert.Equal(ReceiverCheckUnavailable, problem.Code);
        AssertOneCleanLine(Cause(problem.Message), gone);
    }

    [Theory]
    [MemberData(nameof(Causes))]
    public async Task What_the_register_keeps_of_a_refusal(string cause, string[] kept, string[] gone)
    {
        // [SCENARIO] ES28b with ES12, "refused": the operator's own words are text from outside as well; its code stays as it
        // is.
        var clock = new TestClock(T);
        var channel = new RegisterChannel(clock) { ListFault = () => new EInvoiceChannelRefusedException(new EInvoiceProblem("fake.closed", cause)) };
        var store = new InMemoryEInvoiceReceiverStore();

        await new EInvoiceRegisterSync(store, clock).RunAsync(channel, Ct);

        var status = await store.StatusAsync(channel.Code, channel.Environment, Ct);
        Assert.Equal("fake.closed", status.ErrorCode);
        AssertCause(status.ErrorMessage!, kept, gone);
    }

    [Theory]
    [InlineData("")]
    [InlineData(" \r\n\t ")]
    public async Task A_channel_that_gives_no_reason_leaves_a_line_that_says_so(string cause)
    {
        var rig = SendRig.Create(new TestClock(T), SetUp(), Customer(Buyer1, "Acme", "10000001", country: Home), InvoiceTo(Buyer1), Send());
        rig.Channel.GoDown(cause);

        await rig.DeliverAsync(Request(rig.Kernel));

        Assert.Equal("no reason given", Assert.Single(await rig.RowsAsync()).LastError);
    }

    [Fact]
    public async Task An_unexpected_error_shows_only_its_kind()
    {
        // [SCENARIO] ES28b, "an error no channel reported": a defect in a channel, a format or our own code. Its message
        // can hold anything, a customer's data included, so the document names only the kind of the error; the log has it all.
        const string Private = "Jaan Tamm, Harbour street 9";
        var rig = SendRig.Create(new TestClock(T), SetUp(), Customer(Buyer1, "Acme", "10000001", country: Home), InvoiceTo(Buyer1), Send());
        await rig.GivenRowAsync(Request(rig.Kernel), T, T + TimeSpan.FromHours(23), failures: 90);
        rig.Channel.SendFault = _ => new InvalidOperationException(Private);
        rig.Clock.Now = T + TimeSpan.FromHours(23);
        await rig.RoundAsync();
        Assert.Equal(nameof(InvalidOperationException), Assert.Single(await rig.RowsAsync()).LastError);

        rig.Clock.Now = T + TimeSpan.FromHours(24);
        Assert.Equal(EInvoiceOutcomeKind.Failed, Assert.Single(await rig.RoundAsync()).Kind);

        var failed = Assert.Single(Logged<EInvoiceSendFailed>(rig.Kernel));
        Assert.Equal(EInvoiceErrors.ChannelUnavailable, failed.Code);
        Assert.EndsWith(nameof(InvalidOperationException), failed.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("Tamm", failed.Message, StringComparison.Ordinal);
    }

    /// <summary>What the text of a document that was given up says after "Last error:".</summary>
    private static string Cause(string message)
    {
        const string Mark = "Last error: ";
        Assert.Contains(Mark, message, StringComparison.Ordinal);
        return message[(message.IndexOf(Mark, StringComparison.Ordinal) + Mark.Length)..];
    }

    private static void AssertCause(string cause, string[] kept, string[] gone)
    {
        AssertOneCleanLine(cause, gone);
        Assert.InRange(cause.Length, 1, Longest);
        Assert.All(kept, k => Assert.Contains(k, cause, StringComparison.Ordinal));
    }

    private static void AssertOneCleanLine(string cause, string[] gone)
    {
        Assert.False(string.IsNullOrWhiteSpace(cause), "Why it failed is said.");
        Assert.DoesNotContain(cause, c => char.IsControl(c) || char.GetUnicodeCategory(c) is UnicodeCategory.Format or UnicodeCategory.LineSeparator or UnicodeCategory.ParagraphSeparator);
        Assert.All(gone, g => Assert.DoesNotContain(g, cause, StringComparison.Ordinal));
        Assert.DoesNotContain(Rune.ReplacementChar, cause.EnumerateRunes()); // the cut never goes through a character
    }
}
