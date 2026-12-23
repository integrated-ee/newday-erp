using Npgsql;

namespace NewDay.Host.Tests;

/// <summary>
/// docs/specs/e-invoice-channel-seams.md, erratum of 23 Dec 2026 "Whose event it is" (#998), WL28 for the worker that sends e-invoices.
/// The other eight are in <see cref="WorkerLeaseLossTests"/>. Written with the code.
/// </summary>
public sealed partial class EInvoiceChannelSeamHostTests
{
    [Fact]
    public async Task WL28_an_e_invoice_is_sent_although_no_stored_command_can_be_restored()
    {
        // [SCENARIO] WL28: the postings of SI-1 and SI-2 and both requests are commands that cannot be restored.
        var server = await ServerAsync();
        var company = await CompanyAsync(server, Fake);
        await using (var source = NpgsqlDataSource.Create(server.Database))
        {
            await UnreadableCommands.FromNowOnAsync(source);
        }

        await InvoiceAsync(server, company, send: true);
        await InvoiceAsync(server, company, send: true);
        var channel = new Operator(Fake);
        await using var app = await StartedAsync(server, [channel]);

        await UntilAsync(async () => await SentAsync(server, company, 2), "SI-1 and SI-2 sent", server);

        Assert.Equal(["SI-1", "SI-2"], channel.Tried.Order(StringComparer.Ordinal));
    }
}
