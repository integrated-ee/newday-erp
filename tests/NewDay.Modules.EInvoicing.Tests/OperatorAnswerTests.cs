using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using static NewDay.Modules.EInvoicing.Tests.EInvoicingTestData;
using static NewDay.Modules.EInvoicing.Tests.SeamKit;

namespace NewDay.Modules.EInvoicing.Tests;

/// <summary>
/// docs/specs/e-invoice-channel-seams.md, decision 12 as decided on 22 Dec 2026 from the review of #899 (ES29o, ES29o1, ES29u):
/// what an operator answers is text from outside. It is cleaned and cut before it is stored, and neither it nor a library's own
/// message reaches the log as it came. Needs Docker.
/// </summary>
public sealed class OperatorAnswerTests(EInvoicingPostgres postgres) : IClassFixture<EInvoicingPostgres>
{
    private const int Longest = 200;

    private const string Key = "k3y-1234";

    private static readonly DateTimeOffset T = Start;

    /// <summary>An answer that begins with <paramref name="start"/>: an address with a key, a NUL, line breaks and 100,000 characters.</summary>
    private static string Dirty(string start) => $"{start} https://operator.example/api?key={Key}\0 now\r\nsecond line\u2028third {new string('x', 100_000)}";

    private static Command[] Requested() => [SetUp(), Customer(Buyer1, "Acme", "10000001", country: Home), InvoiceTo(Buyer1), Send()];

    private static void AssertClean(string? stored, string start)
    {
        Assert.NotNull(stored);
        Assert.StartsWith(start, stored, StringComparison.Ordinal);
        Assert.InRange(stored.Length, 1, Longest);
        Assert.DoesNotContain(stored, c => char.IsControl(c) || c is '\u2028' or '\u2029');
        Assert.DoesNotContain(Key, stored, StringComparison.Ordinal);
        Assert.DoesNotContain("second line", stored, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ES29o_every_part_of_a_refusal_is_cleaned_and_cut()
    {
        // [SCENARIO] ES29o
        var rig = SendRig.Create(new TestClock(T), Requested());
        rig.Channel.Reject = _ => new EInvoiceProblem(Dirty("fake.closed"), Dirty("Refused by"), Dirty("buyer"), Dirty("R-1"));

        Assert.Equal(EInvoiceOutcomeKind.Failed, (await rig.DeliverAsync(Request(rig.Kernel))).Kind);

        var failed = Assert.Single(Logged<EInvoiceSendFailed>(rig.Kernel));
        AssertClean(failed.Code, "fake.closed");
        AssertClean(failed.Message, "Refused by");
        AssertClean(failed.Field, "buyer");
        AssertClean(failed.Rule, "R-1");
    }

    [Fact]
    public async Task ES29o_a_delivery_detail_is_cleaned_and_the_same_one_is_recorded_once()
    {
        // [SCENARIO] ES29o: the operator says the same at every refresh. What is stored differs from what it says, and still
        // it is the same answer: no event for each refresh.
        var rig = SendRig.Create(new TestClock(T), Requested());
        rig.Channel.Report = _ => new EInvoiceDeliveryReport(EInvoiceDeliveryState.ReceiverRejected, Dirty("Refused by"));
        await rig.DeliverAsync(Request(rig.Kernel));

        await rig.Worker.RefreshStatusesAsync(Company, Ct);
        rig.Clock.Advance(TimeSpan.FromMinutes(10));
        await rig.Worker.RefreshStatusesAsync(Company, Ct);

        Assert.Equal(["msg-1", "msg-1"], rig.Channel.AskedAbout); // Test setup: it was asked twice.
        AssertClean(Assert.Single(Logged<EInvoiceDeliveryStatusRecorded>(rig.Kernel)).Detail, "Refused by");
    }

    public static TheoryData<string, string> MessageIds => new()
    {
        { "msg\0-1", "msg-1" },
        { "\0", string.Empty },
        { "id\r\n7", "id" },
        { new string('x', 100_000), new string('x', Longest) },
        { "2026/11/05/inv?id=7&key=abc", "2026/11/05/inv?id=7&key=abc" },
        { "urn:uuid:0b0a5a3e-4b1e-4c59-9a51-3f0f6f1f7a10", "urn:uuid:0b0a5a3e-4b1e-4c59-9a51-3f0f6f1f7a10" },
    };

    [Theory]
    [MemberData(nameof(MessageIds))]
    public async Task ES29o1_an_acceptance_is_recorded_whatever_its_message_id_holds(string given, string start)
    {
        // [SCENARIO] ES29o1: the operator has the document, so this is an acceptance. An ordinary id stays as it is, because the
        // operator is asked with it.
        var rig = SendRig.Create(new TestClock(T), Requested());
        rig.Channel.MessageId = _ => given;

        Assert.Equal(EInvoiceOutcomeKind.Sent, (await rig.DeliverAsync(Request(rig.Kernel))).Kind);
        Assert.Equal(EInvoiceOutcomeKind.AlreadyRecorded, (await rig.DeliverAsync(Request(rig.Kernel))).Kind);

        var id = Assert.Single(Logged<EInvoiceSent>(rig.Kernel)).MessageId;
        Assert.StartsWith(start, id, StringComparison.Ordinal);
        Assert.InRange(id.Length, 0, Longest);
        Assert.DoesNotContain(id, char.IsControl);
        Assert.Single(rig.Channel.Sends);
        Assert.Empty(await rig.RowsAsync());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ES29o_on_postgres_an_answer_with_a_nul_character_is_recorded_and_not_sent_again(bool accepted)
    {
        // [SCENARIO] ES29o and ES29o1 with the real store: PostgreSQL cannot keep a NUL. An answer that cannot be stored would
        // send the document again at every try.
        var clock = new TestClock(T);
        await using var kernel = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), AllModules(), new PostgresKernelOptions { Time = clock }, Ct);
        foreach (var command in Company0(Requested()))
        {
            var given = await kernel.ExecuteAsync(Person with { SignedInAt = T }, CommandPlan.Of(command), Ct);
            Assert.True(given.Committed && given.Succeeded, $"Test setup: {ContractNameAttribute.Of(command.GetType())} must commit, but got {Json(given.Errors)}");
        }

        var channel = new SeamChannel(clock) { MessageId = _ => "msg\0-1" };
        if (!accepted)
        {
            channel.Reject = _ => new EInvoiceProblem("fake\0.closed", "Not\0 today", "buyer\0", "R\0-1");
        }

        var worker = new EInvoiceOutboundWorker(kernel, kernel, new Documents.ContentStore(new MemoryBlobStore()), EInvoiceProviders.Of(AllModules()), [channel], Tenant, NoPdf with { Time = clock });
        var request = Assert.Single(await kernel.ReadStreamAsync(Tenant, Outbound(), Ct), e => e.Event is EInvoiceSendRequested);

        Assert.Equal(accepted ? EInvoiceOutcomeKind.Sent : EInvoiceOutcomeKind.Failed, (await worker.HandleAsync(request, Ct)).Kind);
        Assert.Equal(EInvoiceOutcomeKind.AlreadyRecorded, (await worker.HandleAsync(request, Ct)).Kind);

        Assert.Single(channel.Sends);
        var recorded = (await kernel.ReadStreamAsync(Tenant, Outbound(), Ct)).Select(e => e.Event).ToArray();
        Assert.Equal((accepted ? 1 : 0, accepted ? 0 : 1), (recorded.OfType<EInvoiceSent>().Count(), recorded.OfType<EInvoiceSendFailed>().Count()));
    }

    // ---- ES29u: the log --------------------------------------------------------------------------------------------------------------

    private static readonly string[] Secrets = ["hunter2-x", "t0k3n-y", "b34r3r-z"];

    private const string Leaky = "login failed: password=hunter2-x access_token=t0k3n-y Authorization: Bearer b34r3r-z";

    [Theory]
    [InlineData("the channel's text", "login failed", false)]
    [InlineData("the channel's text", "login failed", true)]
    [InlineData("an error inside", "no answer from the operator", false)]
    [InlineData("an error inside", "no answer from the operator", true)]
    [InlineData("a defect", nameof(InvalidOperationException), false)]
    [InlineData("a defect", nameof(InvalidOperationException), true)]
    public async Task ES29u_no_secret_of_a_failure_is_in_a_row_or_in_the_log(string what, string kept, bool automatic)
    {
        // [SCENARIO] ES29u: rounds until the document is given up, so everything that is logged on the way is seen. A logger
        // writes the exception it is given with all its inner ones.
        var clock = new TestClock(T);
        var log = new CapturingLogger();
        var kernel = automatic
            ? NewCompanyKernel(clock, SetUp(autoSend: true), Customer(Buyer1, "Acme", "10000001", country: Home), InvoiceTo(Buyer1))
            : NewCompanyKernel(clock, Requested());
        var channel = new SeamChannel(clock);
        Exception Fault() => what switch
        {
            "the channel's text" => new EInvoiceChannelUnavailableException(Leaky),
            "an error inside" => new EInvoiceChannelUnavailableException("no answer from the operator", new HttpRequestException(Leaky)),
            _ => new InvalidOperationException(Leaky),
        };
        channel.SendFault = _ => Fault();
        channel.CheckFault = _ => Fault();
        var rig = new SendRig(kernel, clock, channel, NoPdf with { Logger = log });
        await rig.GivenRowAsync(automatic ? Posting(kernel) : Request(kernel), T, T);

        await rig.RoundAsync();
        var row = Assert.Single(await rig.RowsAsync());
        Assert.Contains(kept, row.LastError, StringComparison.Ordinal);
        await rig.RoundsUntilAsync(T + TimeSpan.FromHours(24) + TimeSpan.FromMinutes(16));

        Assert.Empty(await rig.RowsAsync());
        var logged = string.Join('\n', log.Entries.Select(e => $"{e.Message} {string.Join(' ', e.State.Select(s => s.Value))} {e.Exception}"));
        Assert.Contains(kept, logged, StringComparison.Ordinal);
        var recorded = string.Join('\n', kernel.Log.Select(e => Json(e.Event)));
        Assert.All(Secrets, secret =>
        {
            Assert.DoesNotContain(secret, row.LastError, StringComparison.Ordinal);
            Assert.DoesNotContain(secret, logged, StringComparison.Ordinal);
            Assert.DoesNotContain(secret, recorded, StringComparison.Ordinal);
        });
    }
}
