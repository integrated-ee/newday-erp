using NewDay.Host.EInvoicing;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Modules.Documents;
using NewDay.Modules.EInvoicing;
using Npgsql;

namespace NewDay.Host.Tests;

/// <summary>
/// docs/specs/e-invoice-channel-seams.md, decisions 11a and 14a as changed on 23 Dec 2026 from the review of #971, on the real
/// host: a send whose PDF is not there does not hold up the next one, and goes within seconds once its PDF is there (ES29a5);
/// the send requests that lost their rows are looked for only once the log has delivered what it had (ES29w12), again each
/// time the server gets the lease (ES29w13), and again a minute after a listing that failed (ES29w14); a listing that fails is
/// logged once until it works again, also after a request could not be looked at (ES29w14a, the review of #1010). Written with
/// the code.
/// </summary>
public sealed partial class EInvoiceChannelSeamHostTests
{
    [Fact]
    public async Task ES29a5_a_send_whose_pdf_is_not_in_the_store_does_not_hold_up_the_next_one_and_goes_within_seconds_once_it_is()
    {
        // [SCENARIO] ES29a5: SI-1's PDF was rendered and is gone from the content store, SI-2's is there. The server's clock
        // stands still, so no minute passes for the rounds; only the short waits for a PDF count, and they count real seconds.
        var server = await ServerAsync();
        var company = await CompanyAsync(server, Fake);
        await InvoiceAsync(server, company, send: false);
        await InvoiceAsync(server, company, send: false);
        var channel = new Operator(Fake);
        await using (await StartedAsync(server, [channel]))
        {
            await UntilAsync(async () => await PdfOfAsync(server, company, "SI-1") is not null && await PdfOfAsync(server, company, "SI-2") is not null, "SI-1 and SI-2 rendered", server);
        }

        var file = ContentFile(server, company, (await PdfOfAsync(server, company, "SI-1"))!);
        var pdf = await File.ReadAllBytesAsync(file, Ct);
        File.Delete(file);
        await GivenAsync(
            server,
            company,
            new SendEInvoice(Guid.NewGuid(), EInvoiceDocumentTypes.SalesInvoice, "SI-1"),
            new SendEInvoice(Guid.NewGuid(), EInvoiceDocumentTypes.SalesInvoice, "SI-2"));

        await using var app = await StartedAsync(server, [channel]);
        await UntilAsync(async () => (await OutboundAsync(server, company, "SI-2"))?.Status == OutboundEInvoiceStatus.Sent, "SI-2 sent while SI-1 waits for its PDF", server);

        var row = Assert.Single(await RowsAsync(server));
        Assert.Equal(EInvoicingStreams.Outbound(company, EInvoiceDocumentTypes.SalesInvoice, "SI-1"), row.Stream);
        Assert.Equal(row.FirstFailureAt, row.NextAt); // due at once by its own rule: only the short wait decides when it is tried
        Assert.Equal(["SI-2"], channel.Tried);

        var temp = file + ".back";
        await File.WriteAllBytesAsync(temp, pdf, Ct);
        File.Move(temp, file);
        await UntilAsync(async () => (await OutboundAsync(server, company, "SI-1"))?.Status == OutboundEInvoiceStatus.Sent, "SI-1 sent once its PDF is there", server);

        Assert.Equal(["SI-2", "SI-1"], channel.Tried);
        Assert.Empty(await RowsAsync(server));
        var render = await RenderOfAsync(server, company, "SI-1");
        Assert.NotNull(render);
        Assert.Single(render.Versions); // no second PDF was asked for
        Assert.Null(render.PendingRequest);
    }

    [Fact]
    public async Task ES29w12_requests_without_a_row_are_looked_for_only_once_the_log_has_delivered_what_it_had()
    {
        // [SCENARIO] ES29w12 (decision 11a): SI-1 lost its row. A transaction that is still open holds the log back, so SI-2's
        // posting, made after that transaction began, cannot be delivered yet. Until it can, a request without a row may be one
        // the log has yet to come to, so none is given a row, however many rounds pass.
        var server = await ServerAsync();
        var company = await CompanyAsync(server, Fake);
        await InvoiceAsync(server, company, send: true);
        var channel = new Operator(Fake);
        await LoseRowAsync(server, channel);
        var before = channel.Tried.Count;

        await using var source = NpgsqlDataSource.Create(server.Database);
        await using var held = await HeldTransaction.OpenAsync(source);
        await InvoiceAsync(server, company, send: false);
        await using var app = await StartedAsync(server, [channel]).WaitAsync(TimeSpan.FromSeconds(60), Ct);
        await UntilAsync(async () => await LeaseHeldAsync(source), "this server holding the lease", server);
        await TickAsync(server, 25);

        Assert.Equal(before, channel.Tried.Count);
        Assert.Empty(await RowsAsync(server));

        await held.EndAsync();
        await UntilAsync(async () => await SentAsync(server, company, 1), "SI-1 sent once the log has delivered SI-2's posting", server, tick: true);
        Assert.Equal(["SI-1"], channel.Tried.Skip(before));
        Assert.Single(channel.KeysOf("SI-1").Distinct());
        Assert.Empty(await RowsAsync(server));
    }

    [Fact]
    public async Task ES29w13_requests_without_a_row_are_looked_for_again_each_time_the_server_gets_the_lease()
    {
        // [SCENARIO] ES29w13 (decision 11a): the start finds SI-1, which lost its row, so the recovery has run. SI-1 loses its row
        // again while the server runs: no round finds it, and the same server finds it once it has lost the lease and got it
        // again, as after a cut connection.
        var server = await ServerAsync();
        var company = await CompanyAsync(server, Fake);
        await InvoiceAsync(server, company, send: true);
        var channel = new Operator(Fake);
        await LoseRowAsync(server, channel);
        channel.Out["SI-1"] = true;
        await using var app = await StartedAsync(server, [channel]);
        await UntilAsync(async () => channel.Tried.Count(n => n == "SI-1") == 2 && await WaitsForChannelAsync(server), "SI-1 found by the recovery and waiting again", server);

        await LoseRowsAsync(server, 1);
        channel.Out.Clear();
        var before = channel.Tried.Count;
        await TickAsync(server, 25);

        Assert.Equal(before, channel.Tried.Count);

        await using var source = NpgsqlDataSource.Create(server.Database);
        await CutLeaseAsync(source);
        await UntilAsync(async () => await SentAsync(server, company, 1), "SI-1 sent once the server has the lease again", server, tick: true);
        Assert.Equal(["SI-1"], channel.Tried.Skip(before));
        Assert.Single(channel.KeysOf("SI-1").Distinct());
        Assert.Empty(await RowsAsync(server));
    }

    [Fact]
    public async Task ES29w14_requests_without_a_row_that_could_not_be_listed_are_looked_for_again_a_minute_later()
    {
        // [SCENARIO] ES29w14 (decision 11a): SI-1 lost its row, and when the server starts the waiting sends cannot be read: here
        // their table has another name, and this server does not create tables. The listing fails and says so, and a minute
        // later by the server's clock it is tried again and finds SI-1.
        const string NotListed = "EInvoicingWorker: E-invoicing: the send requests without a waiting row could not be looked for";
        var logs = new EverythingLogged();
        var server = await ServerAsync() with { Logs = logs };
        var company = await CompanyAsync(server, Fake);
        await InvoiceAsync(server, company, send: true);
        var channel = new Operator(Fake);
        await LoseRowAsync(server, channel);
        var before = channel.Tried.Count;
        await using var source = NpgsqlDataSource.Create(server.Database);
        await RenameAsync(source, "send_wait", "send_wait_away");

        await using var app = await StartedAsync(server, [channel], "--Database:MigrateOnStartup=false");
        await UntilAsync(() => Task.FromResult(Occurrences(logs.Text, NotListed) > 0), "the failed listing in the log", server);
        await Task.Delay(TimeSpan.FromSeconds(2), Ct);

        Assert.Equal(1, Occurrences(logs.Text, NotListed)); // not again before a minute has passed
        Assert.Equal(before, channel.Tried.Count);

        await RenameAsync(source, "send_wait_away", "send_wait");
        await UntilAsync(async () => await SentAsync(server, company, 1), "SI-1 sent once the waiting sends can be read", server, tick: true);
        Assert.Equal(["SI-1"], channel.Tried.Skip(before));
        Assert.Single(channel.KeysOf("SI-1").Distinct());
        Assert.Empty(await RowsAsync(server));
    }

    [Fact]
    public async Task ES29w14a_a_listing_that_fails_after_a_request_could_not_be_looked_at_is_logged_once_until_it_works_again()
    {
        // [SCENARIO] ES29w14a (decision 11a, the review of #1010): SI-1 lost its row, and no row can be written, so the recovery
        // cannot give SI-1 one (4921) and is unfinished. Then the waiting sends cannot be read either. That is logged too: once
        // while it lasts, and once more when it fails again after the listing has worked in between.
        const string NotListed = "EInvoicingWorker: E-invoicing: the send requests without a waiting row could not be looked for";
        var logs = new EverythingLogged();
        var server = await ServerAsync() with { Logs = logs };
        var company = await CompanyAsync(server, Fake);
        await InvoiceAsync(server, company, send: true);
        var channel = new Operator(Fake);
        await LoseRowAsync(server, channel);
        var before = channel.Tried.Count;
        await using var source = NpgsqlDataSource.Create(server.Database);
        await RefuseRowsAsync(source);
        int NotRecovered() => Lines(logs.Text, "EInvoicingWorker: E-invoicing: the pending send request in ", "could not be given one now");

        await using var app = await StartedAsync(server, [channel], "--Database:MigrateOnStartup=false");
        await UntilAsync(async () => NotRecovered() == 1 && await RowTriesAsync(source) > 0, "SI-1 given no row by the recovery", server);

        await RenameAsync(source, "send_wait", "send_wait_away");
        await UntilAsync(() => Task.FromResult(Occurrences(logs.Text, NotListed) == 1), "the failed listing in the log", server, tick: true);
        await TickAsync(server, 120);

        Assert.Equal(1, Occurrences(logs.Text, NotListed)); // looked for again for 20 minutes, not logged again

        await RenameAsync(source, "send_wait_away", "send_wait");
        var refused = await RowTriesAsync(source);
        await UntilAsync(async () => await RowTriesAsync(source) > refused, "the waiting sends read again, and SI-1 looked at again", server, tick: true);
        await RenameAsync(source, "send_wait", "send_wait_away");
        await UntilAsync(() => Task.FromResult(Occurrences(logs.Text, NotListed) == 2), "the listing that failed again in the log", server, tick: true);

        Assert.Equal(1, NotRecovered());
        Assert.Equal(before, channel.Tried.Count);

        await RenameAsync(source, "send_wait_away", "send_wait");
        await AllowRowsAsync(source);
        await UntilAsync(async () => await SentAsync(server, company, 1), "SI-1 sent once its row can be written", server, tick: true);
        Assert.Equal(["SI-1"], channel.Tried.Skip(before));
        Assert.Single(channel.KeysOf("SI-1").Distinct());
        Assert.Empty(await RowsAsync(server));
    }

    /// <summary>
    /// From now on no waiting row can be written: a trigger refuses each one, and counts it in a sequence, which a refusal does
    /// not roll back (<see cref="RowTriesAsync"/>).
    /// </summary>
    private static async Task RefuseRowsAsync(NpgsqlDataSource source)
    {
        string[] statements =
        [
            "CREATE SEQUENCE public.test_send_wait_tries",
            "CREATE FUNCTION public.test_refuse_send_wait() RETURNS trigger LANGUAGE plpgsql SECURITY DEFINER AS $$ "
                + "BEGIN PERFORM nextval('public.test_send_wait_tries'); RAISE EXCEPTION 'the test refuses to write this row'; END $$",
            $"CREATE TRIGGER test_refuse_send_wait BEFORE INSERT ON {EInvoicePollLeaseSchema.SendWaitTable} FOR EACH ROW EXECUTE FUNCTION public.test_refuse_send_wait()",
        ];
        foreach (var statement in statements)
        {
            await using var refuse = source.CreateCommand(statement);
            await refuse.ExecuteNonQueryAsync(Ct);
        }
    }

    /// <summary>Waiting rows can be written again.</summary>
    private static async Task AllowRowsAsync(NpgsqlDataSource source)
    {
        await using var allow = source.CreateCommand($"DROP TRIGGER test_refuse_send_wait ON {EInvoicePollLeaseSchema.SendWaitTable}");
        await allow.ExecuteNonQueryAsync(Ct);
    }

    /// <summary>How many waiting rows were refused since <see cref="RefuseRowsAsync"/>.</summary>
    private static async Task<long> RowTriesAsync(NpgsqlDataSource source)
    {
        await using var tries = source.CreateCommand("SELECT CASE WHEN is_called THEN last_value ELSE 0 END FROM public.test_send_wait_tries");
        return (long)(await tries.ExecuteScalarAsync(Ct))!;
    }

    /// <summary>The lines of the log that hold every one of <paramref name="parts"/>.</summary>
    private static int Lines(string text, params string[] parts) =>
        text.Split('\n').Count(line => parts.All(part => line.Contains(part, StringComparison.Ordinal)));

    /// <summary>
    /// Runs the server until SI-1, which the operator cannot take, waits for the channel in a row after a try; then the row is
    /// lost, as when the database is restored to an earlier moment, and the operator can take SI-1 again.
    /// </summary>
    private static async Task LoseRowAsync(Server server, Operator channel)
    {
        channel.Out["SI-1"] = true;
        await using (await StartedAsync(server, [channel]))
        {
            await UntilAsync(async () => channel.Tried.Contains("SI-1") && await WaitsForChannelAsync(server), "SI-1 waiting after a try", server);
        }

        await LoseRowsAsync(server, 1);
        channel.Out.Clear();
    }

    /// <summary>The one row waits for the channel: its next try is after the server's now, which only the test moves.</summary>
    private static async Task<bool> WaitsForChannelAsync(Server server) => await RowsAsync(server) is [var row] && row.NextAt > server.Clock.Now;

    private static async Task LoseRowsAsync(Server server, int rows)
    {
        await using var source = NpgsqlDataSource.Create(server.Database);
        await using var lose = source.CreateCommand($"DELETE FROM {EInvoicePollLeaseSchema.SendWaitTable}");
        Assert.Equal(rows, await lose.ExecuteNonQueryAsync(Ct)); // Test setup: the rows that were there.
    }

    private static async Task RenameAsync(NpgsqlDataSource source, string from, string to)
    {
        await using var rename = source.CreateCommand($"ALTER TABLE {EInvoicePollLeaseSchema.Schema}.{from} RENAME TO {to}");
        await rename.ExecuteNonQueryAsync(Ct);
    }

    /// <summary>Moves the server's clock ten seconds at every look, as <see cref="UntilAsync"/> does with <c>tick</c>.</summary>
    private static async Task TickAsync(Server server, int looks)
    {
        for (var i = 0; i < looks; i++)
        {
            server.Clock.Now += TimeSpan.FromSeconds(10);
            await Task.Delay(TimeSpan.FromMilliseconds(200), Ct);
        }
    }

    private static async Task<bool> LeaseHeldAsync(NpgsqlDataSource source)
    {
        await using var held = source.CreateCommand("SELECT count(*) " + LeaseLocks + " AND granted");
        held.Parameters.Add(new() { Value = SubscriberLease.KeyOf(SendSubscriber) });
        return (long)(await held.ExecuteScalarAsync(Ct))! == 1;
    }

    /// <summary>
    /// Runs the server, without a channel, until the invoices' PDFs are rendered. A send whose PDF is not there yet waits in a
    /// row without a call (decision 14a as changed on 23 Dec 2026), so a test that counts the calls requests its sends only then.
    /// </summary>
    private static async Task RenderedAsync(Server server, CompanyId company, params string[] numbers)
    {
        await using (await StartedAsync(server, []))
        {
            await UntilAsync(async () => (await Task.WhenAll(numbers.Select(n => PdfOfAsync(server, company, n)))).All(pdf => pdf is not null), "the PDFs rendered", server);
        }
    }

    private static async Task<DocumentRenderState?> RenderOfAsync(Server server, CompanyId company, string number)
    {
        await using var kernel = await PostgresKernel.CreateAsync(server.Database, Modules(server.Environment), new PostgresKernelOptions(), Ct);
        return (await kernel.GetStateAsync(Tenant, DocumentStreams.Document(company, DocumentTypes.SalesInvoice, number), Ct))?.State as DocumentRenderState;
    }

    /// <summary>The hash of the document's latest PDF; null before one is rendered.</summary>
    private static async Task<string?> PdfOfAsync(Server server, CompanyId company, string number) =>
        (await RenderOfAsync(server, company, number))?.Rendered?.Sha256;

    /// <summary>The file in which the local blob store keeps the company's content with this hash.</summary>
    private static string ContentFile(Server server, CompanyId company, string sha256)
    {
        var key = ContentStore.KeyOf(Tenant, company, sha256);
        return Path.Combine(server.Blobs, key.Container, key.Name.Replace('/', Path.DirectorySeparatorChar));
    }

    private static int Occurrences(string text, string part)
    {
        var count = 0;
        for (var at = text.IndexOf(part, StringComparison.Ordinal); at >= 0; at = text.IndexOf(part, at + part.Length, StringComparison.Ordinal))
        {
            count++;
        }

        return count;
    }

    /// <summary>A transaction that has its id and stays open, as a long command elsewhere on the server: the log is held back behind it.</summary>
    private sealed class HeldTransaction : IAsyncDisposable
    {
        private readonly NpgsqlConnection _connection;
        private readonly NpgsqlTransaction _transaction;

        private HeldTransaction(NpgsqlConnection connection, NpgsqlTransaction transaction)
        {
            _connection = connection;
            _transaction = transaction;
        }

        public static async Task<HeldTransaction> OpenAsync(NpgsqlDataSource source)
        {
            var connection = await source.OpenConnectionAsync(Ct);
            var transaction = await connection.BeginTransactionAsync(Ct);
            await using (var assign = new NpgsqlCommand("SELECT pg_current_xact_id()", connection, transaction))
            {
                Assert.NotNull(await assign.ExecuteScalarAsync(Ct));
            }

            return new HeldTransaction(connection, transaction);
        }

        /// <summary>Ends the transaction, so the log can go past it.</summary>
        public Task EndAsync() => _transaction.RollbackAsync(Ct);

        public async ValueTask DisposeAsync()
        {
            await _transaction.DisposeAsync();
            await _connection.DisposeAsync();
        }
    }
}
