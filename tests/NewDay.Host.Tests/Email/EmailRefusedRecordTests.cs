using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NewDay.Host.Identity;
using NewDay.Host.Tests.Identity;
using NewDay.Host.Tests.Identity.InviteLinks;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Localization.EE;
using NewDay.Modules.Documents;
using NewDay.Modules.Finance;
using Npgsql;
using static NewDay.Host.Tests.Identity.ReadSurface;

namespace NewDay.Host.Tests.Emails;

/// <summary>
/// docs/specs/e-invoice-channel-seams.md, erratum of 23 Dec 2026 "An error that comes each time" (#964), for the hosted e-mail worker: a
/// message that was sent, but whose record the database refuses each time, holds up no other message. PostgreSQL and a clock that the test
/// moves, as in <see cref="EmailSweepTests"/>. Needs Docker. Written with the code.
/// </summary>
public sealed class EmailRefusedRecordTests(Postgres postgres) : IClassFixture<Postgres>
{
    private static readonly TenantId Tenant = new(DevTenant.TenantId);

    private static readonly CompanyId Company = new(Demo);

    [Fact]
    public async Task WL22_a_sent_message_whose_record_is_refused_each_time_holds_up_no_other_and_is_not_sent_again()
    {
        // [SCENARIO] WL22
        var (first, second) = (Guid.NewGuid(), Guid.NewGuid());
        var database = new RefusesTheRecordOf(first);
        var mail = new Accepting();
        var clock = new ManualClock();
        var logs = new CapturedLogs();
        await using var host = await IdentityTestHost.StartOnDatabaseAsync(
            await postgres.CreateDatabaseAsync(),
            modules: [.. DocumentsHost.Modules(), database],
            settings:
            [
                "Documents:PollInterval=00:00:00.100",
                $"Storage:BlobRoot={Path.Combine(Path.GetTempPath(), "newday-email-refused-" + Guid.NewGuid().ToString("N"))}",
                "Email:Smtp:Host=localhost",
                "Email:Smtp:Security=None",
                "Email:From=invoices@newday.test",
                "Email:PollInterval=00:00:00.100",
            ],
            services: services => services
                .AddSingleton<IPdfRenderer>(new Pdf())
                .AddSingleton<IEmailTransport>(mail)
                .AddSingleton<TimeProvider>(clock)
                .AddSingleton<ILoggerProvider>(logs));
        var kernel = KernelOf(host);
        await SeedAsync(kernel);

        await SendAsync(kernel, first, "first@acme.ee");
        await SendAsync(kernel, second, "second@acme.ee");

        // The log goes on. The first message waits for its time, and the clock stands still.
        await UntilAsync(async () => await StatusAsync(kernel, second) == EmailStatus.Sent, "the second message sent");
        await Task.Delay(TimeSpan.FromSeconds(1), Ct); // time for a worker that tries again at once to show it
        Assert.Equal(1, database.Refused);
        Assert.Equal(EmailStatus.Requested, await StatusAsync(kernel, first));
        Assert.Contains(logs.Messages, m => m.StartsWith("[Error ", StringComparison.Ordinal) && m.Contains($"Email: {first:D} failed", StringComparison.Ordinal));

        // Its record is tried again after a wait, also when all attempts of a failure are used up.
        for (var tries = 0; tries <= EmailRetries.DefaultMaxAttempts; tries++)
        {
            var before = database.Refused;
            clock.Forward();
            await UntilAsync(() => Task.FromResult(database.Refused > before), "another try to record it");
            Assert.Equal(EmailStatus.Requested, await StatusAsync(kernel, first));
        }

        database.TakesAll = true;
        clock.Forward();
        await UntilAsync(async () => await StatusAsync(kernel, first) == EmailStatus.Sent, "the first message recorded");
        Assert.Equal(["first@acme.ee", "second@acme.ee"], mail.Calls);
    }

    /// <summary>The demo company with a posted invoice whose PDF is made.</summary>
    private static async Task SeedAsync(PostgresKernel kernel)
    {
        await GivenAsync(kernel, Demo, EstonianDemoCompany.Plan(Demo, 2026));
        await GivenAsync(
            kernel,
            Demo,
            Customer(SeededReadHost.AcmeId, "Acme OÜ", "10000001"),
            new SetCompanyDocumentProfile(Guid.NewGuid(), DocumentLanguages.Et),
            new SetCompanyDetails(Guid.NewGuid(), "Demo OÜ", "12345678", "EE123456780", new PostalAddress("Narva mnt 5", City: "Tallinn"), "arved@demo.ee"),
            V1Invoice(SeededReadHost.AcmeId));
        await UntilAsync(
            async () => (await kernel.GetStateAsync(Tenant, DocumentStreams.Document(Company, DocumentTypes.SalesInvoice, "SI-1"), Ct))?.State is DocumentRenderState { Versions.Count: > 0 },
            "SI-1 rendered");
    }

    private static async Task SendAsync(PostgresKernel kernel, Guid message, string to)
    {
        var person = new CommandContext(Tenant, Company, new Actor("person-1", ActorKind.Person));
        var result = await kernel.ExecuteAsync(person, CommandPlan.Of(new SendDocumentEmail(message, DocumentTypes.SalesInvoice, "SI-1", to)), Ct);
        Assert.True(result.Committed && result.Succeeded, "email.send must commit: " + KernelJson.Canonical(result.Errors));
    }

    private static async Task<EmailStatus?> StatusAsync(PostgresKernel kernel, Guid message) =>
        ((await kernel.GetStateAsync(Tenant, EmailStreams.Message(Company, message), Ct))?.State as EmailMessageState)?.Status;

    private static async Task UntilAsync(Func<Task<bool>> condition, string what)
    {
        for (var until = DateTimeOffset.UtcNow.AddSeconds(60); !await condition(); await Task.Delay(50, Ct))
        {
            Assert.True(DateTimeOffset.UtcNow < until, $"Not within 60 s: {what}.");
        }
    }

    /// <summary>A clock that stands still until the test moves it past the longest wait of the retries. Timers run in real time.</summary>
    private sealed class ManualClock : TimeProvider
    {
        private long _ticks = DateTimeOffset.UtcNow.UtcTicks;

        public void Forward() => Interlocked.Add(ref _ticks, (EmailRetries.MaxBackoff + TimeSpan.FromMinutes(1)).Ticks);

        public override DateTimeOffset GetUtcNow() => new(Interlocked.Read(ref _ticks), TimeSpan.Zero);
    }

    /// <summary>A mail server that takes every message.</summary>
    private sealed class Accepting : IEmailTransport
    {
        private readonly ConcurrentQueue<string> _calls = new();

        public string Name => "fake";

        /// <summary>The recipient of each message it got, in order.</summary>
        public IReadOnlyCollection<string> Calls => _calls;

        public Task<EmailSendResult> SendAsync(OutgoingEmail email, CancellationToken cancellationToken = default)
        {
            _calls.Enqueue(email.To[0].Address);
            return Task.FromResult(new EmailSendResult(EmailSendOutcome.Accepted, "fake-" + email.MessageId));
        }
    }

    private sealed class Pdf : IPdfRenderer
    {
        public Task<RenderedPdf> RenderAsync(RenderedHtml html, CancellationToken cancellationToken = default) =>
            Task.FromResult(new RenderedPdf(Encoding.ASCII.GetBytes("%PDF-1.7 " + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(html.Html)))), "fake 1.0"));
    }

    /// <summary>A module that fails as the database would when it refuses the record that <paramref name="message"/> was sent.</summary>
    private sealed class RefusesTheRecordOf(Guid message) : IModule, ICommandValidator<RecordEmailSent>
    {
        private int _refused;

        public volatile bool TakesAll;

        public string Name => "test-email-refusals";

        public int Refused => Volatile.Read(ref _refused);

        public void Register(IModuleBuilder builder) => builder.Validate<RecordEmailSent>(this);

        public IEnumerable<TypedError> Validate(RecordEmailSent command, IReadContext reads)
        {
            if (TakesAll || command.MessageId != message)
            {
                return [];
            }

            Interlocked.Increment(ref _refused);
            throw new PostgresException("injected", "ERROR", "ERROR", PostgresErrorCodes.StringDataRightTruncation);
        }
    }
}
