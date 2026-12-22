using NewDay.Modules.EInvoicing;

namespace NewDay.Host.Tests;

/// <summary>
/// docs/specs/e-invoice-channel-seams.md, decision 13 with the review of #899 (ES29n1), on the real host: the log says why an
/// automatic send was refused. Written with the code, not before it.
/// </summary>
public sealed partial class EInvoiceChannelSeamHostTests
{
    [Fact]
    public async Task ES29n1_the_log_names_the_document_and_the_code_of_a_refused_automatic_send()
    {
        // [SCENARIO] ES29n1: SI-1 is refused when its event comes. SI-2 waits for the operator first and is refused in a round,
        // after the server was started again without the connection.
        var logs = new EverythingLogged();
        var server = await ServerAsync() with { Logs = logs };
        var company = await CompanyAsync(server, Fake, autoSend: true);
        await InvoiceAsync(server, company, send: false);
        await using (var app = await StartedAsync(server, []))
        {
            await UntilAsync(() => Task.FromResult(Says("SI-1")), "the log about SI-1", server);
        }

        await InvoiceAsync(server, company, send: false);
        await using (var app = await StartedAsync(server, [new Operator(Fake) { ChecksOut = true }]))
        {
            await UntilAsync(async () => (await RowsAsync(server)).Count == 1, "SI-2 waiting", server);
        }

        Assert.False(Says("SI-2"));
        await using (var app = await StartedAsync(server, []))
        {
            await UntilAsync(() => Task.FromResult(Says("SI-2")), "the log about SI-2", server, tick: true);
        }

        Assert.Equal(OutboundEInvoiceStatus.Refused, (await OutboundAsync(server, company, "SI-1"))!.Status);
        Assert.Equal(OutboundEInvoiceStatus.Refused, (await OutboundAsync(server, company, "SI-2"))!.Status);

        bool Says(string number) =>
            logs.Text.Contains($"{EInvoiceOutcomeKind.AutoSendRefused} {EInvoiceDocumentTypes.SalesInvoice} {number}: {EInvoiceErrors.ChannelUnavailable}", StringComparison.Ordinal);
    }
}
