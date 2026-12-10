using System.Text;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EU;
using NewDay.Modules.EInvoicing;
using static NewDay.Localization.EE.Tests.EArveFixtures;

namespace NewDay.Localization.EE.Tests;

/// <summary>Spec e-invoicing N65, N73–N75: the Estonian operator channel and its local stand-in (no network).</summary>
public sealed class EstonianOperatorTests
{
    private static readonly EInvoiceChannelAccount Demo = new(TestContexts.Default.Tenant, TestContexts.Default.Company, "12345678", "EE123456780");

    private static readonly EInvoiceChannelAccount Acme = new(TestContexts.Default.Tenant, new CompanyId(new Guid("00000000-0000-0000-0000-0000000000c2")), "10000001", "EE100000001");

    private static readonly byte[] Pdf = Encoding.ASCII.GetBytes("%PDF-1.7 SI-1");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static EInvoiceOutboundMessage Message(Guid? key = null, EInvoiceParty? buyer = null, byte[]? content = null, byte[]? pdf = null, bool withPdf = true, string format = EArveFormat.FormatCode)
    {
        var messageKey = key ?? new Guid("5e5e5e5e-0000-4000-8000-000000000001");
        return new EInvoiceOutboundMessage(
            Demo,
            messageKey,
            EstonianOperator.FileId(messageKey),
            "SI-1",
            EInvoiceKind.Invoice,
            format,
            content ?? Encoding.UTF8.GetBytes("<E_Invoice/>"),
            "SI-1.xml",
            withPdf ? pdf ?? Pdf : null,
            withPdf ? "SI-1.pdf" : null,
            buyer ?? Si1Model().Buyer);
    }

    [Fact]
    public void N65_the_estonian_module_offers_e_arve_and_the_operator_channel()
    {
        // [SCENARIO] N65
        var set = EInvoiceProviders.Of([new EuLocalizationModule(), new EstonianLocalizationModule()]);

        Assert.Equal(new[] { "peppol-bis-billing-3", EArveFormat.FormatCode }, set.Formats.Select(f => f.Code));
        var channel = Assert.Single(set.Channels);
        Assert.Equal((EstonianOperator.ChannelCode, true, true), (channel.Code, channel.Sends, channel.Receives));
        Assert.Equal(new[] { EArveFormat.FormatCode }, channel.Formats);
        Assert.Equal("ee-operator", EstonianOperator.ChannelCode);
    }

    [Fact]
    public void N73_the_file_id_is_short_stable_and_unique_per_message()
    {
        // [SCENARIO] N73: RIK V3 — FileId at most 20 characters and unique; the same on every retry of one message.
        var keys = Enumerable.Range(0, 2000).Select(i => new Guid($"00000000-0000-4000-8000-{i:D12}")).ToArray();
        var ids = keys.Select(EstonianOperator.FileId).ToArray();

        Assert.All(ids, id => Assert.InRange(id.Length, 1, 20));
        Assert.All(ids, id => Assert.Matches("^[A-Za-z0-9-]+$", id));
        Assert.Equal(ids.Length, ids.Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(ids, keys.Select(EstonianOperator.FileId).ToArray());
    }

    [Fact]
    public async Task N73_a_message_to_a_receiver_is_accepted_and_the_same_key_again_is_already_sent()
    {
        // [SCENARIO] N73
        var op = new LocalOperatorChannel();
        op.RegisterReceiver("10000001");

        var first = await op.SendAsync(Message(), Ct);
        var again = await op.SendAsync(Message(), Ct);

        Assert.True(first.Accepted);
        Assert.False(first.AlreadySent);
        Assert.False(string.IsNullOrWhiteSpace(first.MessageId));
        Assert.True(again.Accepted);
        Assert.True(again.AlreadySent);
        Assert.Equal(first.MessageId, again.MessageId);
        Assert.Single(op.Accepted);
        Assert.True(await op.IsReceiverAsync(Demo, Si1Model().Buyer, Ct));
        Assert.False(await op.IsReceiverAsync(Demo, Si1Model().Buyer with { RegistrationNumber = "99999999" }, Ct));
        Assert.False(await op.IsReceiverAsync(Demo, Si1Model().Buyer with { RegistrationNumber = null }, Ct));
    }

    [Fact]
    public async Task N74_the_operator_refuses_unknown_receivers_missing_pdfs_oversize_messages_and_other_formats()
    {
        // [SCENARIO] N74
        var op = new LocalOperatorChannel();
        op.RegisterReceiver("10000001");

        var notReceiver = await op.SendAsync(Message(new Guid("5e5e5e5e-0000-4000-8000-000000000002"), Si1Model().Buyer with { RegistrationNumber = "99999999" }), Ct);
        var noPdf = await op.SendAsync(Message(new Guid("5e5e5e5e-0000-4000-8000-000000000003"), withPdf: false), Ct);
        var tooLarge = await op.SendAsync(Message(new Guid("5e5e5e5e-0000-4000-8000-000000000004"), content: new byte[EstonianOperator.MaxMessageBytes - 10], pdf: new byte[11]), Ct);
        var exactly = await op.SendAsync(Message(new Guid("5e5e5e5e-0000-4000-8000-000000000005"), content: new byte[EstonianOperator.MaxMessageBytes - 10], pdf: new byte[10]), Ct);
        var otherFormat = await op.SendAsync(Message(new Guid("5e5e5e5e-0000-4000-8000-000000000006"), format: "peppol-bis-billing-3"), Ct);

        Assert.Equal(EInvoiceErrors.ReceiverNotRegistered, notReceiver.Error?.Code);
        Assert.Equal(EInvoiceErrors.PdfRequired, noPdf.Error?.Code);
        Assert.Equal(EInvoiceErrors.TooLarge, tooLarge.Error?.Code);
        Assert.True(exactly.Accepted);
        Assert.Equal(EInvoiceErrors.FormatNotSupported, otherFormat.Error?.Code);
        Assert.All(new[] { notReceiver, noPdf, tooLarge, otherFormat }, r => Assert.False(r.Accepted));
        Assert.Single(op.Accepted);
        Assert.Equal(10 * 1024 * 1024, EstonianOperator.MaxMessageBytes);
    }

    [Fact]
    public async Task N75_a_sent_message_lands_in_the_buyers_mailbox_on_every_fetch_and_is_delivered()
    {
        // [SCENARIO] N75
        var op = new LocalOperatorChannel();
        op.RegisterReceiver("10000001");
        op.RegisterReceiver("12345678");
        var content = Encoding.UTF8.GetBytes("<E_Invoice><Header/></E_Invoice>");

        var sent = await op.SendAsync(Message(content: content), Ct);
        var first = await op.FetchAsync(Acme, Ct);
        var second = await op.FetchAsync(Acme, Ct);

        var message = Assert.Single(first);
        Assert.Equal(sent.MessageId, message.MessageId);
        Assert.Equal(content, message.Content.ToArray());
        Assert.Equal(Pdf, message.Pdf?.ToArray());
        Assert.Equal(message.MessageId, Assert.Single(second).MessageId);
        Assert.Empty(await op.FetchAsync(Demo, Ct));
        Assert.Equal(EInvoiceDeliveryState.Delivered, (await op.GetStatusAsync(Demo, sent.MessageId!, Ct))?.Status);
        Assert.Null(await op.GetStatusAsync(Demo, "unknown", Ct));
    }

    [Fact]
    public async Task N75_a_dropped_document_is_listed_for_its_receiver_with_a_stable_id()
    {
        // [SCENARIO] N75: how a third party's e-invoice reaches the local mailbox (dev tools and tests).
        var op = new LocalOperatorChannel();

        var id = op.Drop("12345678", Utf8(D1), Encoding.ASCII.GetBytes("%PDF D1"));
        var otherId = op.Drop("12345678", Utf8(D1));

        var listed = await op.FetchAsync(Demo, Ct);
        Assert.Equal(new[] { id, otherId }, listed.Select(m => m.MessageId));
        Assert.NotEqual(id, otherId);
        Assert.Equal(Utf8(D1), listed[0].Content.ToArray());
        Assert.Null(listed[1].Pdf);
        Assert.Equal(new[] { id, otherId }, (await op.FetchAsync(Demo, Ct)).Select(m => m.MessageId));
    }

    [Fact]
    public async Task N75_an_unavailable_operator_throws_the_transient_exception_everywhere()
    {
        // [SCENARIO] N27/N47 for the operator.
        var op = new LocalOperatorChannel { Unavailable = true };
        op.RegisterReceiver("10000001");

        await Assert.ThrowsAsync<EInvoiceChannelUnavailableException>(() => op.SendAsync(Message(), Ct));
        await Assert.ThrowsAsync<EInvoiceChannelUnavailableException>(() => op.FetchAsync(Acme, Ct));
        await Assert.ThrowsAsync<EInvoiceChannelUnavailableException>(() => op.IsReceiverAsync(Demo, Si1Model().Buyer, Ct));
        await Assert.ThrowsAsync<EInvoiceChannelUnavailableException>(() => op.GetStatusAsync(Demo, "x", Ct));
        Assert.Empty(op.Accepted);
    }
}
