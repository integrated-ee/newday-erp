using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Host.Identity;
using NewDay.Host.Tests.Identity;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Modules.Documents;
using static NewDay.Host.Tests.Identity.ReadSurface;
using NewDay.Modules.Finance;

namespace NewDay.Host.Tests.Emails;

/// <summary>
/// Spec docs/specs/slice-4/email.md E51–E53 on the hosted worker (needs Docker: PostgreSQL): a deferred message is
/// left to the sweep over the open-messages index (<c>email.open</c>) so it never holds up the others, the sweep
/// retries it after its backoff and gives it up 24 h after the request, and a message a restart left requested is
/// picked up by the next server. The host's clock is a fake one (it also gives the kernel its commit times).
/// </summary>
public sealed class EmailSweepTests(Postgres postgres) : IClassFixture<Postgres>
{
    private static readonly CommandContext Person = new(new TenantId(DevTenant.TenantId), new CompanyId(Demo), new Actor("villem", ActorKind.Person));

    /// <summary>A clock the test moves; timers stay real, so the worker's polling keeps running.</summary>
    private sealed class ManualClock(DateTimeOffset start) : TimeProvider
    {
        private long _ticks = start.UtcTicks;

        public DateTimeOffset Now
        {
            get => new(Interlocked.Read(ref _ticks), TimeSpan.Zero);
            set => Interlocked.Exchange(ref _ticks, value.UtcTicks);
        }

        public override DateTimeOffset GetUtcNow() => Now;
    }

    /// <summary>Defers (451) every message to an address starting with <c>slow</c> while <see cref="DeferSlow"/>; accepts the rest.</summary>
    private sealed class SortingTransport : IEmailTransport
    {
        private readonly ConcurrentQueue<string> _calls = new();

        public bool DeferSlow { get; set; } = true;

        public string Name => "fake";

        public IReadOnlyList<string> Calls => [.. _calls];

        public int CallsTo(string address) => _calls.Count(a => a == address);

        public Task<EmailSendResult> SendAsync(OutgoingEmail email, CancellationToken cancellationToken = default)
        {
            var to = email.To[0].Address;
            _calls.Enqueue(to);
            return Task.FromResult(DeferSlow && to.StartsWith("slow", StringComparison.Ordinal)
                ? new EmailSendResult(EmailSendOutcome.MessageRejected, Code: 451, Detail: "451 4.3.0 Try again later", Permanent: false)
                : new EmailSendResult(EmailSendOutcome.Accepted, "fake-" + Guid.NewGuid().ToString("N")[..8]));
        }
    }

    private sealed class FakePdf : IPdfRenderer
    {
        public Task<RenderedPdf> RenderAsync(RenderedHtml html, CancellationToken cancellationToken = default) =>
            Task.FromResult(new RenderedPdf(Encoding.ASCII.GetBytes("%PDF-1.7 " + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(html.Html)))), "fake 1.0"));
    }

    private static async Task<WebApplication> StartAsync(string database, string blobRoot, IEmailTransport transport, ManualClock clock)
    {
        var builder = NewDayHost.CreateBuilder(
            [
                "--environment=Testing",
                $"--ConnectionStrings:{NewDayHost.DatabaseName}={database}",
                "--Documents:PollInterval=00:00:00.200",
                $"--Storage:BlobRoot={blobRoot}",
                "--Email:Smtp:Host=localhost",
                "--Email:Smtp:Security=None",
                "--Email:From=invoices@newday.test",
                "--Email:PollInterval=00:00:00.200",
            ],
            DocumentsHost.Modules());
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton<IPdfRenderer>(new FakePdf());
        builder.Services.AddSingleton(transport); // replaces the SMTP transport the configuration registered
        builder.Services.AddSingleton<TimeProvider>(clock);
        var app = builder.Build();
        app.MapNewDay();
        await app.StartAsync(Ct);
        return app;
    }

    private static PostgresKernel Kernel(WebApplication app) => Assert.IsType<PostgresKernel>(app.Services.GetRequiredService<IKernel>());

    private static async Task SeedAsync(PostgresKernel kernel)
    {
        await GivenAsync(kernel, Demo, NewDay.Localization.EE.EstonianDemoCompany.Plan(Demo, 2026));
        await GivenAsync(
            kernel,
            Demo,
            Customer(SeededReadHost.AcmeId, "Acme OÜ", "10000001"),
            new SetCompanyDocumentProfile(Guid.NewGuid(), DocumentLanguages.Et),
            new SetCompanyDetails(Guid.NewGuid(), "Demo OÜ", "12345678", "EE123456780", new PostalAddress("Narva mnt 5", City: "Tallinn"), "arved@demo.ee"), // #282: the seller is in the company details
            V1Invoice(SeededReadHost.AcmeId));
        await UntilAsync(
            async () => (await kernel.GetStateAsync(Person.Tenant, DocumentStreams.Document(Person.Company, DocumentTypes.SalesInvoice, "SI-1"), Ct))?.State is DocumentRenderState { Versions.Count: > 0 },
            "SI-1 rendered");
    }

    private static async Task<Guid> SendAsync(PostgresKernel kernel, string to)
    {
        var send = new SendDocumentEmail(Guid.NewGuid(), DocumentTypes.SalesInvoice, "SI-1", to);
        var result = await kernel.ExecuteAsync(Person, send, Ct);
        Assert.True(result.Committed && result.Succeeded, "email.send must commit: " + KernelJson.Canonical(result.Errors));
        return send.CommandId;
    }

    private static async Task<EmailMessageState?> MessageAsync(PostgresKernel kernel, Guid id) =>
        (await kernel.GetStateAsync(Person.Tenant, EmailStreams.Message(Person.Company, id), Ct))?.State as EmailMessageState;

    private static async Task UntilAsync(Func<Task<bool>> condition, string what, int seconds = 30)
    {
        var until = DateTimeOffset.UtcNow.AddSeconds(seconds);
        while (!await condition())
        {
            Assert.True(DateTimeOffset.UtcNow < until, $"Not within {seconds} s: {what}.");
            await Task.Delay(200, Ct);
        }
    }

    private static string BlobRoot() => Path.Combine(Path.GetTempPath(), "newday-email-sweep-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task E51_a_deferred_message_never_holds_up_the_next_one_and_the_sweep_retries_it_after_its_backoff_until_24_hours()
    {
        var clock = new ManualClock(DateTimeOffset.UtcNow);
        var transport = new SortingTransport();
        await using var app = await StartAsync(await postgres.CreateDatabaseAsync(), BlobRoot(), transport, clock);
        var kernel = Kernel(app);
        await SeedAsync(kernel);
        var requestedAt = clock.Now;

        var slow = await SendAsync(kernel, "slow@acme.ee");
        var fast = await SendAsync(kernel, "fast@acme.ee");

        // The deferred message is tried, and the one after it is sent while the first is still waiting.
        await UntilAsync(async () => (await MessageAsync(kernel, fast))?.Status == EmailStatus.Sent, "the second message sent");
        Assert.True(transport.CallsTo("slow@acme.ee") >= 1);
        Assert.Equal(EmailStatus.Requested, (await MessageAsync(kernel, slow))!.Status);

        // Without the clock moving, the sweep does not hammer the server: at most a few early attempts.
        var before = transport.CallsTo("slow@acme.ee");
        await Task.Delay(2000, Ct);
        Assert.True(transport.CallsTo("slow@acme.ee") - before <= 1, $"Retried {transport.CallsTo("slow@acme.ee") - before} times in 2 s without the clock moving.");

        // After the longest backoff the sweep tries it again.
        before = transport.CallsTo("slow@acme.ee");
        clock.Now = requestedAt + EmailRetries.MaxBackoff + TimeSpan.FromMinutes(1);
        await UntilAsync(() => Task.FromResult(transport.CallsTo("slow@acme.ee") > before), "the sweep's retry after the backoff");
        Assert.Equal(EmailStatus.Requested, (await MessageAsync(kernel, slow))!.Status);

        // 24 hours after the request it is given up.
        clock.Now = requestedAt + EmailRetries.GiveUpAfter + TimeSpan.FromMinutes(20);
        await UntilAsync(async () => (await MessageAsync(kernel, slow))?.Status == EmailStatus.Failed, "the deferred message given up");
        Assert.Equal(EmailErrors.SendFailed, (await MessageAsync(kernel, slow))!.Code);
        Assert.Equal(1, transport.CallsTo("fast@acme.ee"));
    }

    [Fact]
    public async Task E51_a_message_left_requested_when_the_server_stopped_is_sent_by_the_next_server()
    {
        var database = await postgres.CreateDatabaseAsync();
        var blobRoot = BlobRoot();
        var clock = new ManualClock(DateTimeOffset.UtcNow);
        Guid slow;
        await using (var first = await StartAsync(database, blobRoot, new SortingTransport(), clock))
        {
            var kernel = Kernel(first);
            await SeedAsync(kernel);
            slow = await SendAsync(kernel, "slow@acme.ee");
            var fast = await SendAsync(kernel, "fast@acme.ee");

            // The subscriber is past the deferred request: the message after it went out.
            await UntilAsync(async () => (await MessageAsync(kernel, fast))?.Status == EmailStatus.Sent, "the second message sent");
            Assert.Equal(EmailStatus.Requested, (await MessageAsync(kernel, slow))!.Status);
        }

        // The next server's memory is empty; only the open-messages index knows the message still waits.
        var accepting = new SortingTransport { DeferSlow = false };
        var later = new ManualClock(clock.Now + EmailRetries.MaxBackoff + TimeSpan.FromMinutes(1));
        await using var second = await StartAsync(database, blobRoot, accepting, later);

        await UntilAsync(async () => (await MessageAsync(Kernel(second), slow))?.Status == EmailStatus.Sent, "the message left requested sent by the next server");
        Assert.Equal(1, accepting.CallsTo("slow@acme.ee"));
        Assert.Equal(0, accepting.CallsTo("fast@acme.ee"));
    }
}
