using NewDay.Modules.EInvoicing;
using Npgsql;

namespace NewDay.Host.Tests;

/// <summary>
/// docs/specs/e-invoice-channel-seams.md, decision 11a (#925), on the real host: requests that lost their rows are sent when
/// the send loop starts, once each, also when two servers start together (ES29w6), and a channel whose module names another
/// environment than its connection stops the start (ES29w9).
/// </summary>
public sealed partial class EInvoiceChannelSeamHostTests
{
    [Fact]
    public async Task ES29w6_two_servers_that_start_at_once_send_every_request_without_a_row_once()
    {
        // [SCENARIO] ES29w1 and ES29w6 on PostgreSQL: the subscriber has passed the requests, so only the start can find them.
        // They are requested once their PDFs are there: a send whose PDF is not there yet waits in a row without a call
        // (decision 14a as changed on 23 Dec 2026), and then no key would be known.
        var server = await ServerAsync();
        var company = await CompanyAsync(server, Fake);
        string[] numbers = ["SI-1", "SI-2", "SI-3"];
        var channel = new Operator(Fake) { Takes = TimeSpan.FromMilliseconds(400) };
        foreach (var number in numbers)
        {
            await InvoiceAsync(server, company, send: false);
            channel.Out[number] = true;
        }

        await RenderedAsync(server, company, numbers);
        foreach (var number in numbers)
        {
            await GivenAsync(server, company, new SendEInvoice(Guid.NewGuid(), EInvoiceDocumentTypes.SalesInvoice, number));
        }

        await using (await StartedAsync(server, [channel]))
        {
            await UntilAsync(async () => (await RowsAsync(server)).Count == numbers.Length, "SI-1 to SI-3 waiting", server, tick: true);
        }

        await using (var source = NpgsqlDataSource.Create(server.Database))
        await using (var lose = source.CreateCommand("DELETE FROM e_invoicing.send_wait"))
        {
            Assert.Equal(numbers.Length, await lose.ExecuteNonQueryAsync(Ct));
        }

        Assert.NotEmpty(channel.Tried); // Test setup: at least one was offered before its row was lost, so its key is known.
        channel.Out.Clear();
        var before = channel.Tried.Count;

        var servers = await Task.WhenAll(StartedAsync(server, [channel]), StartedAsync(server, [channel]));
        try
        {
            await UntilAsync(async () => await SentAsync(server, company, numbers.Length), "SI-1 to SI-3 sent", server, tick: true);
            await Task.Delay(TimeSpan.FromSeconds(3), Ct); // a second server that is behind would send them again now
        }
        finally
        {
            foreach (var app in servers)
            {
                await app.DisposeAsync();
            }
        }

        Assert.Equal(numbers, channel.Tried.Skip(before).Order(StringComparer.Ordinal));
        Assert.All(numbers, n => Assert.Single(channel.KeysOf(n).Distinct()));
        Assert.Empty(await RowsAsync(server));
    }

    [Theory]
    [InlineData(EInvoiceEnvironments.Local, EInvoiceEnvironments.Test)]
    [InlineData(EInvoiceEnvironments.Test, EInvoiceEnvironments.Live)]
    [InlineData(EInvoiceEnvironments.Live, EInvoiceEnvironments.Test)]
    public async Task ES29w9_a_module_and_a_connection_that_name_different_environments_stop_the_start(string module, string connection)
    {
        // [SCENARIO] ES29w9: requests would be recorded for one environment and offered to another, so none would ever be sent.
        var server = await ServerAsync() with { Environment = module };
        var channel = new Operator(Fake, connection);
        await using var app = Build(server, "Staging", [channel], $"--{AllowLive}=true");

        var failure = await StartAsync(app);

        var error = Causes(failure).OfType<InvalidOperationException>().FirstOrDefault(e => e.Message.Contains($"'{Fake}'", StringComparison.Ordinal));
        Assert.True(error is not null, $"The start must fail and name '{Fake}', but {failure?.ToString() ?? "the server started"}.");
        Assert.Contains($"'{module}'", error.Message, StringComparison.Ordinal);
        Assert.Contains($"'{connection}'", error.Message, StringComparison.Ordinal);
        Assert.Equal(0, channel.Calls);
    }
}
