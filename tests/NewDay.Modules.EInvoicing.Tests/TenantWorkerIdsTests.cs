using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Sales;
using static NewDay.Modules.EInvoicing.Tests.EInvoicingTestData;

namespace NewDay.Modules.EInvoicing.Tests;

/// <summary>
/// Spec N25a and open question 31 (rule #254/K1): the outbound worker's ids (auto-send command id, record command id
/// = the channel's message key, file id) are derived from the tenant and the triggering event. Two tenants with the
/// same company id (dev uses a constant one) and the same stream versions share one channel, as the host does; each
/// tenant's invoice must reach the channel as its own message.
/// </summary>
public sealed class TenantWorkerIdsTests
{
    /// <summary>A second tenant; its company has the same id as <see cref="EInvoicingTestData.Company"/>.</summary>
    public static readonly TenantId TenantB = new(new Guid("00000000-0000-0000-0000-0000000000b2"));

    public static readonly CommandContext PersonB = Person with { Tenant = TenantB };

    /// <summary>A tenant's own kernel with the company set up for auto-send and SI-1 posted, sending without waiting for the PDF, through <paramref name="channel"/>.</summary>
    private static EInvoicingRig TenantRig(TenantId tenant, CommandContext person, FakeChannel channel)
    {
        Assert.Equal(tenant, person.Tenant);
        var clock = new TestClock(Start);
        var kernel = new InMemoryKernel(ModuleCatalog.Build(AllModules()), clock);
        Given(kernel, person, Basics(SetUp(autoSend: true), Si1()));
        return new EInvoicingRig(kernel, clock, options: new EInvoiceWorkerOptions(AttachPdf: false), tenant: tenant, channel: channel);
    }

    [Fact]
    public async Task N25a_two_tenants_with_the_same_company_and_stream_versions_get_their_own_ids_and_both_invoices_are_delivered()
    {
        // [SCENARIO] N25a
        var channel = new FakeChannel();
        var a = TenantRig(Tenant, Person, channel);
        var b = TenantRig(TenantB, PersonB, channel);
        var postingA = a.Logged<SalesInvoicePosted>();
        var postingB = b.Logged<SalesInvoicePosted>();
        Assert.Equal((postingA.Stream, postingA.Version), (postingB.Stream, postingB.Version));

        // Auto-send: each tenant's e-invoice.send runs under its own tenant-derived id.
        Assert.Equal(EInvoiceOutcomeKind.Requested, (await a.Outbound.HandleAsync(postingA, Ct)).Kind);
        Assert.Equal(EInvoiceOutcomeKind.Requested, (await b.Outbound.HandleAsync(postingB, Ct)).Kind);
        var requestA = a.Logged<EInvoiceSendRequested>();
        var requestB = b.Logged<EInvoiceSendRequested>();
        Assert.Equal((requestA.Stream, requestA.Version), (requestB.Stream, requestB.Version));
        Assert.Equal(EInvoiceOutboundWorker.AutoSendCommandId(Tenant, postingA), requestA.CommandId);
        Assert.Equal(EInvoiceOutboundWorker.AutoSendCommandId(TenantB, postingB), requestB.CommandId);
        Assert.NotEqual(requestA.CommandId, requestB.CommandId);

        // Sending: two messages with different keys and file ids; the second is not "already sent".
        Assert.Equal(EInvoiceOutcomeKind.Sent, (await a.Outbound.HandleAsync(requestA, Ct)).Kind);
        Assert.Equal(EInvoiceOutcomeKind.Sent, (await b.Outbound.HandleAsync(requestB, Ct)).Kind);
        Assert.Equal(2, channel.Sends.Count);
        var sendA = Assert.Single(channel.Sends, m => m.Account.Tenant == Tenant);
        var sendB = Assert.Single(channel.Sends, m => m.Account.Tenant == TenantB);
        Assert.Equal((Company, Company), (sendA.Account.Company, sendB.Account.Company));
        Assert.Equal(EInvoiceOutboundWorker.RecordCommandId(Tenant, requestA), sendA.MessageKey);
        Assert.Equal(EInvoiceOutboundWorker.RecordCommandId(TenantB, requestB), sendB.MessageKey);
        Assert.NotEqual(sendA.MessageKey, sendB.MessageKey);
        Assert.Equal(EInvoiceOutboundWorker.FileId(Tenant, requestA), sendA.FileId);
        Assert.Equal(EInvoiceOutboundWorker.FileId(TenantB, requestB), sendB.FileId);
        Assert.NotEqual(sendA.FileId, sendB.FileId);

        var sentA = a.Logged<EInvoiceSent>();
        var sentB = b.Logged<EInvoiceSent>();
        Assert.Equal(EInvoiceOutboundWorker.RecordCommandId(Tenant, requestA), sentA.CommandId);
        Assert.Equal(EInvoiceOutboundWorker.RecordCommandId(TenantB, requestB), sentB.CommandId);
        Assert.Equal(("msg-1", false), (((EInvoiceSent)sentA.Event).MessageId, ((EInvoiceSent)sentA.Event).AlreadySent));
        Assert.Equal(("msg-2", false), (((EInvoiceSent)sentB.Event).MessageId, ((EInvoiceSent)sentB.Event).AlreadySent));

        // Both are delivered: each tenant asks about its own message.
        channel.Statuses["msg-1"] = new EInvoiceDeliveryReport(EInvoiceDeliveryState.Delivered, null);
        channel.Statuses["msg-2"] = new EInvoiceDeliveryReport(EInvoiceDeliveryState.Delivered, null);
        Assert.Equal(EInvoiceOutcomeKind.StatusRecorded, Assert.Single(await a.Outbound.RefreshStatusesAsync(Company, Ct)).Kind);
        Assert.Equal(EInvoiceOutcomeKind.StatusRecorded, Assert.Single(await b.Outbound.RefreshStatusesAsync(Company, Ct)).Kind);
        Assert.Equal(OutboundEInvoiceStatus.Delivered, OutboundState(a.Kernel)!.Status);
        Assert.Equal(OutboundEInvoiceStatus.Delivered, OutboundState(b.Kernel)!.Status);
    }

    [Fact]
    public async Task N25a_a_redelivery_in_one_tenant_is_already_recorded_and_does_not_touch_the_other_tenant()
    {
        // [SCENARIO] N25a with N24: the redelivered request of tenant B is answered from B's own record; A's message is
        // not mistaken for it and A's invoice is not sent again.
        var channel = new FakeChannel();
        var a = TenantRig(Tenant, Person, channel);
        var b = TenantRig(TenantB, PersonB, channel);
        await a.Outbound.HandleAsync(a.Logged<SalesInvoicePosted>(), Ct);
        await b.Outbound.HandleAsync(b.Logged<SalesInvoicePosted>(), Ct);
        await a.Outbound.HandleAsync(a.Logged<EInvoiceSendRequested>(), Ct);

        var first = await b.Outbound.HandleAsync(b.Logged<EInvoiceSendRequested>(), Ct);
        var again = await b.Outbound.HandleAsync(b.Logged<EInvoiceSendRequested>(), Ct);

        Assert.Equal((EInvoiceOutcomeKind.Sent, EInvoiceOutcomeKind.AlreadyRecorded), (first.Kind, again.Kind));
        Assert.Equal(2, channel.Sends.Count);
        Assert.Equal(2, channel.Sends.Select(m => m.MessageKey).Distinct().Count());
        Assert.False(((EInvoiceSent)b.Logged<EInvoiceSent>().Event).AlreadySent);
    }

    [Fact]
    public void Worker_ids_are_deterministic_per_tenant_and_differ_between_tenants()
    {
        // [INVARIANT] Idempotent retries (the same tenant and event give the same ids) and K1 (another tenant gives
        // other ids), for random pairs of tenants over the real posting and send-request events.
        var rig = EInvoicingRig.Create(SetUp(autoSend: true), Si1(), Send());
        var posting = rig.Logged<SalesInvoicePosted>();
        var request = rig.Logged<EInvoiceSendRequested>();

        Gen.Select(Gen.Guid, Gen.Guid).Where(p => p.Item1 != p.Item2).Sample((g1, g2) =>
        {
            var (t1, t2) = (new TenantId(g1), new TenantId(g2));

            Assert.Equal(EInvoiceOutboundWorker.AutoSendCommandId(t1, posting), EInvoiceOutboundWorker.AutoSendCommandId(t1, posting));
            Assert.Equal(EInvoiceOutboundWorker.RecordCommandId(t1, request), EInvoiceOutboundWorker.RecordCommandId(t1, request));
            Assert.Equal(EInvoiceOutboundWorker.FileId(t1, request), EInvoiceOutboundWorker.FileId(t1, request));

            Assert.NotEqual(EInvoiceOutboundWorker.AutoSendCommandId(t1, posting), EInvoiceOutboundWorker.AutoSendCommandId(t2, posting));
            Assert.NotEqual(EInvoiceOutboundWorker.RecordCommandId(t1, request), EInvoiceOutboundWorker.RecordCommandId(t2, request));
            Assert.NotEqual(EInvoiceOutboundWorker.FileId(t1, request), EInvoiceOutboundWorker.FileId(t2, request));

            // A record id is never the auto-send id of the same tenant, nor the triggering command's own id.
            Assert.NotEqual(EInvoiceOutboundWorker.RecordCommandId(t1, request), request.CommandId);
            Assert.NotEqual(EInvoiceOutboundWorker.AutoSendCommandId(t1, posting), posting.CommandId);

            // The file id is the message key's short form (at most 20 characters), so a channel can derive it from the key.
            var fileId = EInvoiceOutboundWorker.FileId(t1, request);
            Assert.InRange(fileId.Length, 1, 20);
            Assert.Equal(EInvoiceOutboundWorker.FileIdOf(EInvoiceOutboundWorker.RecordCommandId(t1, request)), fileId);
        });
    }
}
