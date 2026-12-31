using System.Text.Json;
using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using static NewDay.Modules.EInvoicing.Tests.EInvoicingTestData;
using static NewDay.Modules.EInvoicing.Tests.SeamKit;

namespace NewDay.Modules.EInvoicing.Tests;

/// <summary>
/// docs/specs/e-invoice-channel-seams.md, decision 29 (ES64): an operator that already had the invoice says so in its own words,
/// and the attempt keeps that. Normally it follows a crash; it can also mean that another system sent the same number, and then
/// the customer never got this invoice. The warning in the web (ES64a) is in web/src/records. Needs Docker.
/// </summary>
public sealed class AlreadySentDetailTests(EInvoicingPostgres postgres) : IClassFixture<EInvoicingPostgres>
{
    private const string Said = "sent on 1 Nov";

    private static Command[] Requested() => [SetUp(), Customer(Buyer1, "Acme", "10000001", country: Home), InvoiceTo(Buyer1), Send()];

    [Fact]
    public async Task ES64_the_attempt_is_sent_and_says_the_operator_already_had_it_with_its_text()
    {
        // [SCENARIO] ES64
        var rig = SendRig.Create(new TestClock(Start), Requested());
        rig.Channel.AlreadyThere = _ => Said;

        Assert.Equal(EInvoiceOutcomeKind.Sent, (await rig.DeliverAsync(Request(rig.Kernel))).Kind);

        var sent = Assert.Single(Logged<EInvoiceSent>(rig.Kernel));
        Assert.Equal((true, Said), (sent.AlreadySent, sent.Detail));
        var view = await ViewAsync(rig.Kernel);
        var attempt = Assert.Single(view.Attempts);
        Assert.Equal(("sent", "sent", true, Said, (string?)null), (view.Status, attempt.Status, attempt.AlreadySent, attempt.Detail, attempt.Error));
        ReplayAssert.RebuildsIdenticalState(rig.Kernel);
    }

    [Fact]
    public async Task ES64_only_the_attempt_the_operator_already_had_is_marked()
    {
        // [SCENARIO] ES64, the other side: an ordinary send has no mark and no text, and a mark stays with its attempt.
        var rig = SendRig.Create(new TestClock(Start), Requested());
        rig.Channel.AlreadyThere = _ => Said;
        await rig.DeliverAsync(Request(rig.Kernel));
        rig.Channel.AlreadyThere = null;
        RunOk(rig.Kernel, Send(reason: "It was another system's"));

        await rig.DeliverAsync(Request(rig.Kernel));

        // Newest first.
        Assert.Equal([(2, false, null), (1, true, Said)], (await ViewAsync(rig.Kernel)).Attempts.Select(a => (a.Attempt, a.AlreadySent, a.Detail)));
    }

    [Fact]
    public async Task ES64_an_operator_that_says_nothing_leaves_the_mark_without_a_text()
    {
        // [SCENARIO] ES64 after a crash with a channel that knows the key and gives no text: nothing is made up for it.
        var rig = SendRig.Create(new TestClock(Start), Requested());
        rig.Channel.AlreadyThere = _ => null;

        await rig.DeliverAsync(Request(rig.Kernel));

        var attempt = Assert.Single((await ViewAsync(rig.Kernel)).Attempts);
        Assert.Equal((true, (string?)null), (attempt.AlreadySent, attempt.Detail));
    }

    [Fact]
    public async Task ES64_a_delivery_report_does_not_take_the_mark_away()
    {
        // [SCENARIO] Decision 29: the other system's invoice is reported as delivered too, so the warning is needed all the more.
        var rig = SendRig.Create(new TestClock(Start), Requested());
        rig.Channel.AlreadyThere = _ => Said;
        rig.Channel.Report = _ => new EInvoiceDeliveryReport(EInvoiceDeliveryState.Delivered, null);
        await rig.DeliverAsync(Request(rig.Kernel));

        await rig.Worker.RefreshStatusesAsync(Company, Ct);

        var attempt = Assert.Single((await ViewAsync(rig.Kernel)).Attempts);
        Assert.Equal(("delivered", true), (attempt.Status, attempt.AlreadySent));
    }

    [Fact]
    public async Task Decision_12_the_operators_text_is_cleaned_and_cut()
    {
        // [SCENARIO] Decision 12 with decision 29: text from outside, as in OperatorAnswerTests: an address with a key, a NUL,
        // line breaks and 100,000 characters.
        const string key = "k3y-1234";
        var rig = SendRig.Create(new TestClock(Start), Requested());
        rig.Channel.AlreadyThere = _ => $"Sent before https://operator.example/api?key={key}\0 now\r\nsecond line\u2028third {new string('x', 100_000)}";

        Assert.Equal(EInvoiceOutcomeKind.Sent, (await rig.DeliverAsync(Request(rig.Kernel))).Kind);

        var detail = Assert.Single(Logged<EInvoiceSent>(rig.Kernel)).Detail;
        Assert.NotNull(detail);
        Assert.StartsWith("Sent before", detail, StringComparison.Ordinal);
        Assert.InRange(detail.Length, 1, 200);
        Assert.DoesNotContain(detail, c => char.IsControl(c) || c is '\u2028' or '\u2029');
        Assert.DoesNotContain(key, detail, StringComparison.Ordinal);
        Assert.DoesNotContain("second line", detail, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Decision_12_on_postgres_a_text_with_a_nul_is_recorded_and_read_back_and_the_invoice_is_not_sent_again()
    {
        // [SCENARIO] ES29o1 for the new text: PostgreSQL cannot keep a NUL, and an answer that cannot be stored would send the
        // document again at every try.
        var clock = new TestClock(Start);
        await using var kernel = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), AllModules(), new PostgresKernelOptions { Time = clock }, Ct);
        foreach (var command in Company0(Requested()))
        {
            var given = await kernel.ExecuteAsync(Person with { SignedInAt = Start }, CommandPlan.Of(command), Ct);
            Assert.True(given.Committed && given.Succeeded, $"Test setup: {ContractNameAttribute.Of(command.GetType())} must commit, but got {Json(given.Errors)}");
        }

        var channel = new SeamChannel(clock) { AlreadyThere = _ => "sent\0 on 1 Nov" };
        var worker = new EInvoiceOutboundWorker(kernel, kernel, new Documents.ContentStore(new MemoryBlobStore()), EInvoiceProviders.Of(AllModules()), [channel], Tenant, NoPdf with { Time = clock });
        var request = Assert.Single(await kernel.ReadStreamAsync(Tenant, Outbound(), Ct), e => e.Event is EInvoiceSendRequested);

        Assert.Equal(EInvoiceOutcomeKind.Sent, (await worker.HandleAsync(request, Ct)).Kind);
        Assert.Equal(EInvoiceOutcomeKind.AlreadyRecorded, (await worker.HandleAsync(request, Ct)).Kind);

        Assert.Single(channel.Sends);
        var sent = Assert.Single((await kernel.ReadStreamAsync(Tenant, Outbound(), Ct)).Select(e => e.Event).OfType<EInvoiceSent>());
        Assert.StartsWith("sent", sent.Detail, StringComparison.Ordinal);
        Assert.DoesNotContain('\0', sent.Detail!);
        var attempt = Assert.Single(Assert.IsType<OutboundEInvoiceState>((await kernel.GetStateAsync(Tenant, Outbound(), Ct))?.State).Attempts);
        Assert.Equal((true, sent.Detail), (attempt.AlreadySent, attempt.Detail));
    }

    [Fact]
    public void ES64_the_command_that_records_a_send_keeps_the_text()
    {
        // [SCENARIO] ES64 at the command level; the DSL also checks that simulate says the same.
        var command = SetupAndSendTests.Sent(1) with { AlreadySent = true, Environment = "test", Detail = Said };

        var result = WithCompany().GivenExecuted(SetUp(), Si1(), Send()).When(command);

        result.ThenEventsIn(Outbound(), new EInvoiceSent(Si, "SI-1", 1, new string('a', 64), 120, "SI-1.json", "msg-1", true, "test", Said));
        var attempt = Assert.Single(OutboundState(result.Kernel)!.Attempts);
        Assert.Equal((OutboundEInvoiceStatus.Sent, true, Said), (attempt.Status, attempt.AlreadySent, attempt.Detail));
    }

    [Fact]
    public void An_event_and_a_state_stored_before_the_text_was_kept_still_read()
    {
        // [SCENARIO] "Existing data": new members are trailing and optional, and stored ones read with null. The mark was in the
        // event before, so nothing about it is lost there; a stored attempt has it as false.
        var sent = JsonSerializer.Deserialize<EInvoiceSent>(
            """{"documentType":"sales-invoice","documentNo":"SI-1","attempt":1,"contentSha256":"ab","length":120,"fileName":"SI-1.xml","messageId":"msg-1","alreadySent":true,"environment":"live"}""",
            KernelJson.Options);
        var attempt = JsonSerializer.Deserialize<OutboundEInvoiceAttempt>(
            """{"attempt":1,"channel":"fake","format":"test-json","reason":null,"status":"sent","contentSha256":"ab","messageId":"msg-1","error":null,"detail":null,"environment":"live"}""",
            KernelJson.Options);

        Assert.Equal(new EInvoiceSent(Si, "SI-1", 1, "ab", 120, "SI-1.xml", "msg-1", true, "live"), sent);
        Assert.Equal(new OutboundEInvoiceAttempt(1, "fake", "test-json", null, OutboundEInvoiceStatus.Sent, "ab", "msg-1", null, null, "live"), attempt);
    }

    private static readonly Gen<Command> Sending = Gen.OneOf(
        Gen.Const(0).Select(_ => (Command)Send(reason: "again")),
        Gen.Select(Gen.Int[1, 4], Gen.Bool, Gen.OneOf<string?>(null, Said, "sent by another system"), (attempt, already, text) =>
            (Command)(SetupAndSendTests.Sent(attempt) with { AlreadySent = already, Detail = already ? text : null })),
        Gen.Int[1, 4].Select(attempt => (Command)new RecordEInvoiceSendFailure(Id(), Si, "SI-1", attempt, EInvoiceErrors.ChannelRejected, "No.")));

    [Fact]
    public void Every_attempt_says_what_its_own_send_recorded()
    {
        // [INVARIANT] Replay rebuilds identical state and simulate equals commit (KernelProperties.Check), for the new members too.
        KernelProperties.Check(
            () => NewKernel(null, SetUp(), Si1()),
            Sending,
            kernel =>
            {
                var recorded = Logged<EInvoiceSent>(kernel).ToDictionary(e => e.Attempt);
                foreach (var attempt in OutboundState(kernel)?.Attempts ?? [])
                {
                    var sent = recorded.GetValueOrDefault(attempt.Attempt);
                    Assert.Equal((sent?.AlreadySent ?? false, sent?.Detail), (attempt.AlreadySent, attempt.Detail));
                }
            },
            iterations: 60,
            maxLength: 12);
    }
}
