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
/// record that the database refuses each time and a request that cannot be read or found hold up no other message, but while the answers to
/// two messages have no record, nothing new is sent. PostgreSQL and a clock that the test moves, as in <see cref="EmailSweepTests"/>. Needs
/// Docker. Written with the code.
/// </summary>
public sealed class EmailRefusedRecordTests(Postgres postgres) : IClassFixture<Postgres>
{
    private static readonly CommandContext Person = new(new TenantId(DevTenant.TenantId), new CompanyId(Demo), new Actor("person-1", ActorKind.Person));

    private static readonly Predicate<string> SaysThatItStops =
        line => line.StartsWith("[Error ", StringComparison.Ordinal) && line.Contains("nothing new is sent", StringComparison.Ordinal);

    [Fact]
    public async Task WL22_a_sent_message_whose_record_is_refused_each_time_holds_up_no_other_and_is_not_sent_again()
    {
        // [SCENARIO] WL22, and WL27 for the log
        var (first, second) = (Guid.NewGuid(), Guid.NewGuid());
        var fakes = new Fakes { Refusal = id => id == first ? EachTime() : null };
        await using var host = await StartAsync(await postgres.CreateDatabaseAsync(), fakes);
        var kernel = KernelOf(host);
        await SeedAsync(kernel, Person);

        await SendAsync(kernel, Person, first, "first@acme.ee");
        await SendAsync(kernel, Person, second, "second@acme.ee");

        // The log goes on. The first message waits for its time, and the clock stands still.
        await UntilAsync(async () => await StatusAsync(kernel, Person, second) == EmailStatus.Sent, "the second message sent");
        await Task.Delay(TimeSpan.FromSeconds(1), Ct); // time for a worker that tries again at once to show it
        Assert.Single(fakes.LinesAbout(first));
        Assert.Equal(EmailStatus.Requested, await StatusAsync(kernel, Person, first));

        // Its record is tried again after a wait, also when all attempts of a failure are used up.
        for (var tries = 2; tries <= EmailRetries.DefaultMaxAttempts + 2; tries++)
        {
            fakes.Clock.Forward();
            await FailedAsync(fakes, tries, first);
            Assert.Equal(EmailStatus.Requested, await StatusAsync(kernel, Person, first));
        }

        fakes.Refusal = _ => null;
        fakes.Clock.Forward();
        await UntilAsync(async () => await StatusAsync(kernel, Person, first) == EmailStatus.Sent, "the first message recorded");
        Assert.Equal(["first@acme.ee", "second@acme.ee"], fakes.Calls);

        // An error for the first try and for the fifth, when the attempts ran out; a warning for each of the others.
        AssertLevels("EWWWEWW", fakes.LinesAbout(first));
        Assert.DoesNotContain(fakes.Logs.Messages, SaysThatItStops);
    }

    [Fact]
    public async Task WL24_while_the_answers_to_two_messages_have_no_record_nothing_new_is_sent_for_any_company()
    {
        // [SCENARIO] WL24: the second message is another company's, and the mail server refuses its recipient for good. It cannot be
        // another tenant's: a database holds one (#449), and the log is read with the keys of its personal data.
        var (first, second, third) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var otherCompany = Person with { Company = new CompanyId(Guid.NewGuid()) };
        var fakes = new Fakes
        {
            Answer = to => to.StartsWith("gone", StringComparison.Ordinal)
                ? new EmailSendResult(EmailSendOutcome.RecipientRejected, Recipient: to, Code: 550, Detail: "550 5.1.1 User unknown", Permanent: true)
                : new EmailSendResult(EmailSendOutcome.Accepted, "fake-1"),
            Refusal = _ => EachTime(),
        };
        await using var host = await StartAsync(await postgres.CreateDatabaseAsync(), fakes);
        var kernel = KernelOf(host);
        await SeedAsync(kernel, Person);
        await SeedAsync(kernel, otherCompany);

        await SendAsync(kernel, Person, first, "first@acme.ee");
        await SendAsync(kernel, otherCompany, second, "gone@acme.ee");
        await SendAsync(kernel, Person, third, "third@acme.ee");

        // Both records are tried each time that they are due. The third message had its turn from the log, and has it after them.
        await FailedAsync(fakes, 1, first, second);
        for (var tries = 2; tries <= EmailRetries.DefaultMaxAttempts + 2; tries++)
        {
            fakes.Clock.Forward();
            await FailedAsync(fakes, tries, first, second);
        }

        Assert.Equal(["first@acme.ee", "gone@acme.ee"], fakes.Calls);
        Assert.Empty(fakes.LinesAbout(third)); // it did not fail

        // One record is enough, also while the other one is refused.
        fakes.Refusal = id => id == second ? EachTime() : null;
        fakes.Clock.Forward();
        await UntilAsync(async () => await StatusAsync(kernel, Person, third) == EmailStatus.Sent, "the third message sent");
        Assert.Equal(EmailStatus.Sent, await StatusAsync(kernel, Person, first));
        Assert.Equal(EmailStatus.Requested, await StatusAsync(kernel, otherCompany, second));

        fakes.Refusal = _ => null;
        fakes.Clock.Forward();
        await UntilAsync(async () => await StatusAsync(kernel, otherCompany, second) == EmailStatus.HardBounce, "the second message recorded");
        Assert.Equal(["first@acme.ee", "gone@acme.ee", "third@acme.ee"], fakes.Calls);
        Assert.Single(fakes.Logs.Messages, SaysThatItStops);
        Assert.Single(fakes.Logs.Messages, m => m.StartsWith("[Information ", StringComparison.Ordinal) && m.Contains("new messages are sent again", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("the record is refused")]
    [InlineData("the connection is lost before the record")]
    public async Task WL25_an_answer_that_another_server_has_recorded_since_stops_nothing(string trouble)
    {
        // [SCENARIO] WL25: twice, because one answer without a record stops nothing anyway. The clock stands still.
        string[] addresses = ["first@acme.ee", "second@acme.ee", "third@acme.ee"];
        var messages = addresses.Select(_ => Guid.NewGuid()).ToArray();
        var fakes = new Fakes();
        var connection = await postgres.CreateDatabaseAsync();
        await using var host = await StartAsync(connection, fakes);
        await using var source = NpgsqlDataSource.Create(connection);
        var kernel = KernelOf(host);
        await SeedAsync(kernel, Person);

        var otherMail = new Fakes();
        var otherServer = new DocumentEmailWorker(
            kernel, kernel, otherMail, host.App.Services.GetRequiredService<ContentStore>(), host.App.Services.GetRequiredService<EmailSender>(), Person.Tenant);
        var refused = 0;
        await RequestAsync(0);
        for (var i = 0; i < 2; i++)
        {
            await UntilAsync(() => fakes.Refused > refused, $"the answer for {addresses[i]} without a record");
            var losses = Losses();
            await using var taken = await TakeOverAsync(source);
            await UntilAsync(() => Losses() > losses, "the server without its lease");
            refused = fakes.Refused;
            fakes.Refusal = _ => null;
            var request = (await kernel.ReadStreamAsync(Person.Tenant, EmailStreams.Message(Person.Company, messages[i]), Ct))[0];
            Assert.Equal(EmailOutcomeKind.Sent, (await otherServer.HandleAsync(request, Ct)).Kind);
            await kernel.Subscriber(EmailHosting.SubscriberName).CatchUpAsync((_, _) => Task.CompletedTask, cancellationToken: Ct);

            // Before the server has its lease again: the log has a new message for it at once.
            await RequestAsync(i + 1);
        }

        await UntilAsync(async () => await StatusAsync(kernel, Person, messages[2]) == EmailStatus.Sent, "the third message sent");
        Assert.Equal(addresses, fakes.Calls);
        Assert.Equal(addresses[..2], otherMail.Calls);
        Assert.DoesNotContain(fakes.Logs.Messages, SaysThatItStops);

        // The record of the third one is taken.
        async Task RequestAsync(int i)
        {
            fakes.Refusal = id => i == 2 || id != messages[i] ? null
                : trouble == "the record is refused" ? EachTime()
                : new NpgsqlException("injected", new IOException("injected"));
            await SendAsync(kernel, Person, messages[i], addresses[i]);
        }

        int Losses() => fakes.Logs.Messages.Count(m => m.Contains($"The worker {EmailHosting.SubscriberName} has no lease on this server", StringComparison.Ordinal));
    }

    [Fact]
    public async Task WL26_a_requested_message_that_cannot_be_read_keeps_the_search_from_no_other_one()
    {
        // [SCENARIO] WL26: an earlier server left two, because the mail server wanted them later. The search has them in the order requested.
        var (damaged, other) = (Guid.NewGuid(), Guid.NewGuid());
        var connection = await postgres.CreateDatabaseAsync();
        var earlier = new Fakes { Answer = _ => new EmailSendResult(EmailSendOutcome.MessageRejected, Code: 451, Detail: "451 4.3.0 Try again later", Permanent: false) };
        await using (var host = await StartAsync(connection, earlier))
        {
            await SeedAsync(KernelOf(host), Person);
            await SendAsync(KernelOf(host), Person, damaged, "damaged@acme.ee");
            await SendAsync(KernelOf(host), Person, other, "other@acme.ee");
            await UntilAsync(() => IsAtTheEndOfTheLogAsync(connection), "the worker past both requests");
            var open = host.App.Services.GetRequiredService<IReadModelStore>();
            await UntilAsync(async () => (await open.ListAsync<EmailOpenDocument>(EmailReadNames.OpenModel, cancellationToken: Ct)).Any(r => r.Row.Items.Count == 2), "both in the list of the search");
        }

        await using (var source = NpgsqlDataSource.Create(connection))
        await using (var damage = source.CreateCommand(
            $"""
            ALTER TABLE event DISABLE TRIGGER USER;
            UPDATE event SET data = '[]' WHERE command_id = '{damaged:D}';
            ALTER TABLE event ENABLE TRIGGER USER;
            """))
        {
            Assert.Equal(1, await damage.ExecuteNonQueryAsync(Ct)); // Test setup: the stored request of the first one. The worker is past it, so only the search reads it again.
        }

        var fakes = new Fakes { Clock = earlier.Clock, Blobs = earlier.Blobs };
        fakes.Clock.Forward();
        await using var next = await StartAsync(connection, fakes);
        await UntilAsync(async () => await StatusAsync(KernelOf(next), Person, other) == EmailStatus.Sent, "the other message sent");

        // Every further search comes across it again.
        for (var i = 0; i < 2; i++)
        {
            var before = fakes.Searches;
            fakes.Clock.Forward();
            await UntilAsync(() => fakes.Searches > before, "another search");
        }

        Assert.Equal(["other@acme.ee"], fakes.Calls);
        Assert.Equal(EmailStatus.Requested, await StatusAsync(KernelOf(next), Person, damaged));
        Assert.Single(fakes.Logs.Messages, m => m.StartsWith("[Error ", StringComparison.Ordinal) && m.Contains($"the request of {damaged:D} cannot be read", StringComparison.Ordinal));
    }

    [Fact]
    public async Task WL26_a_search_that_fails_each_time_comes_once_a_minute_and_keeps_no_waiting_message_from_its_turn()
    {
        // [SCENARIO] WL26, and WL27 for the log: the message fails each time too, for a reason of its own, until it is given up.
        var message = Guid.NewGuid();
        var fakes = new Fakes { SearchFails = true, Answer = _ => throw new InvalidOperationException("injected") };
        await using var host = await StartAsync(await postgres.CreateDatabaseAsync(), fakes);
        var kernel = KernelOf(host);
        await SeedAsync(kernel, Person);

        await SendAsync(kernel, Person, message, "broken@acme.ee");
        await FailedAsync(fakes, 1, message);
        await Task.Delay(TimeSpan.FromSeconds(1), Ct); // time for a worker that searches in every round to show it
        Assert.Equal(1, fakes.Searches);

        for (var tries = 2; tries <= EmailRetries.DefaultMaxAttempts; tries++)
        {
            fakes.Clock.Forward();
            await FailedAsync(fakes, tries, message);
        }

        Assert.Equal(EmailStatus.Failed, await StatusAsync(kernel, Person, message));
        Assert.Equal(EmailRetries.DefaultMaxAttempts, fakes.Calls.Count);
        AssertLevels("EWWWE", fakes.LinesAbout(message));
        Assert.Contains("is given up after 5 attempts", fakes.LinesAbout(message)[^1], StringComparison.Ordinal);
        Assert.Equal(EmailRetries.DefaultMaxAttempts, fakes.Searches);
        Assert.Equal(fakes.Searches, fakes.Logs.Messages.Count(m => m.StartsWith("[Error ", StringComparison.Ordinal) && m.Contains("the search for requested messages failed", StringComparison.Ordinal)));
    }

    /// <summary>The log lines about a message have these levels, by their first letters, and only the errors have a stack trace.</summary>
    private static void AssertLevels(string levels, string[] lines)
    {
        Assert.Equal(levels, string.Concat(lines.Select(l => l[1])));
        Assert.All(lines, l => Assert.Equal(l[1] == 'E', l.Contains("   at ", StringComparison.Ordinal)));
    }

    private static PostgresException EachTime() => new("injected", "ERROR", "ERROR", PostgresErrorCodes.StringDataRightTruncation);

    private static Task<IdentityTestHost> StartAsync(string connection, Fakes fakes) => IdentityTestHost.StartOnDatabaseAsync(
        connection,
        modules: [.. DocumentsHost.Modules(), fakes],
        settings:
        [
            "Documents:PollInterval=00:00:00.100",
            $"Storage:BlobRoot={fakes.Blobs}",
            "Email:Smtp:Host=localhost",
            "Email:Smtp:Security=None",
            "Email:From=invoices@newday.test",
            "Email:PollInterval=00:00:00.100",
        ],
        services: services =>
        {
            var readModels = services.Last(s => s.ServiceType == typeof(IReadModelStore)).ImplementationFactory!;
            services
                .AddSingleton<IReadModelStore>(provider => new WatchedSearch((IReadModelStore)readModels(provider), fakes))
                .AddSingleton<IPdfRenderer>(fakes)
                .AddSingleton<IEmailTransport>(fakes)
                .AddSingleton<TimeProvider>(fakes.Clock)
                .AddSingleton<ILoggerProvider>(fakes.Logs);
        });

    /// <summary>The person's company, with a posted invoice whose PDF is made.</summary>
    private static async Task SeedAsync(PostgresKernel kernel, CommandContext person)
    {
        CommandPlan[] plans =
        [
            EstonianDemoCompany.Plan(person.Tenant, person.Company.Value, 2026),
            CommandPlan.Of(Customer(SeededReadHost.AcmeId, "Acme OÜ", "10000001")),
            CommandPlan.Of(new SetCompanyDocumentProfile(Guid.NewGuid(), DocumentLanguages.Et)),
            CommandPlan.Of(new SetCompanyDetails(Guid.NewGuid(), "Demo OÜ", "12345678", "EE123456780", new PostalAddress("Narva mnt 5", City: "Tallinn"), "arved@demo.ee")),
            CommandPlan.Of(V1Invoice(SeededReadHost.AcmeId)),
        ];
        foreach (var plan in plans)
        {
            var result = await kernel.ExecuteAsync(person with { Actor = new Actor("seed", ActorKind.System) }, plan, Ct);
            Assert.True(result.Committed && result.Succeeded, "Test setup must commit; got " + KernelJson.Canonical(result.Errors));
        }

        await UntilAsync(
            async () => (await kernel.GetStateAsync(person.Tenant, DocumentStreams.Document(person.Company, DocumentTypes.SalesInvoice, "SI-1"), Ct))?.State is DocumentRenderState { Versions.Count: > 0 },
            "SI-1 rendered");
    }

    private static async Task SendAsync(PostgresKernel kernel, CommandContext person, Guid message, string to)
    {
        var result = await kernel.ExecuteAsync(person, CommandPlan.Of(new SendDocumentEmail(message, DocumentTypes.SalesInvoice, "SI-1", to)), Ct);
        Assert.True(result.Committed && result.Succeeded, "email.send must commit: " + KernelJson.Canonical(result.Errors));
    }

    private static async Task<EmailStatus?> StatusAsync(PostgresKernel kernel, CommandContext person, Guid message) =>
        ((await kernel.GetStateAsync(person.Tenant, EmailStreams.Message(person.Company, message), Ct))?.State as EmailMessageState)?.Status;

    private static async Task<bool> IsAtTheEndOfTheLogAsync(string connection)
    {
        await using var source = NpgsqlDataSource.Create(connection);
        await using var command = source.CreateCommand(
            """
            SELECT EXISTS (
                SELECT 1 FROM subscriber_position p
                WHERE p.name = 'documents.email'
                  AND (p.tx_id, p.position) = (SELECT tx_id, position FROM event ORDER BY tx_id DESC, position DESC LIMIT 1))
            """);
        return (bool)(await command.ExecuteScalarAsync(Ct))!;
    }

    /// <summary>Cuts the worker's lease, as a network fault does, and takes it, as another server would, until disposed.</summary>
    private static async Task<SubscriberLease> TakeOverAsync(NpgsqlDataSource source)
    {
        SubscriberLease? taken = null;
        await UntilAsync(
            async () =>
            {
                await using var cut = source.CreateCommand(
                    """
                    SELECT pg_terminate_backend(pid) FROM pg_locks
                    WHERE locktype = 'advisory' AND objsubid = 1 AND granted AND ((classid::bigint << 32) | objid::bigint) = $1
                      AND database = (SELECT oid FROM pg_database WHERE datname = current_database())
                    """);
                cut.Parameters.Add(new NpgsqlParameter { Value = SubscriberLease.KeyOf(EmailHosting.SubscriberName) });
                await cut.ExecuteNonQueryAsync(Ct);
                taken = await SubscriberLease.TryAcquireAsync(source, EmailHosting.SubscriberName, Ct);
                return taken is not null;
            },
            "the lease taken over");
        return taken!;
    }

    /// <summary>
    /// Waits until this many tries of each message have failed. The worker writes the line after it has set when the next one is due, so
    /// the clock may move then; at the refusal itself it may not.
    /// </summary>
    private static Task FailedAsync(Fakes fakes, int tries, params Guid[] messages) =>
        UntilAsync(() => messages.All(m => fakes.LinesAbout(m).Length == tries), $"{tries} failed tries in the log");

    private static Task UntilAsync(Func<bool> condition, string what) => UntilAsync(() => Task.FromResult(condition()), what);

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

    /// <summary>
    /// What one server of these tests has around it: a mail server, a PDF renderer, a clock, a log, and a module that fails as the database
    /// would when it is to record what the mail server answered.
    /// </summary>
    private sealed class Fakes : IModule, IEmailTransport, IPdfRenderer, ICommandValidator<RecordEmailSent>, ICommandValidator<RecordEmailDeliveryStatus>
    {
        private readonly ConcurrentQueue<string> _calls = new();
        private int _refused;
        private int _searches;

        /// <summary>What the record of the answer to a message fails with; null when it is taken.</summary>
        public volatile Func<Guid, Exception?> Refusal = _ => null;

        public string Name => "test-email-fakes";

        /// <summary>What the mail server answers to a recipient.</summary>
        public Func<string, EmailSendResult> Answer { get; init; } = _ => new EmailSendResult(EmailSendOutcome.Accepted, "fake-1");

        /// <summary>True when the search for requested messages fails each time.</summary>
        public bool SearchFails { get; init; }

        public ManualClock Clock { get; init; } = new();

        public string Blobs { get; init; } = Path.Combine(Path.GetTempPath(), "newday-email-refused-" + Guid.NewGuid().ToString("N"));

        public CapturedLogs Logs { get; } = new();

        /// <summary>The recipient of each message that the mail server got, in order.</summary>
        public IReadOnlyCollection<string> Calls => _calls;

        /// <summary>How many records were refused.</summary>
        public int Refused => Volatile.Read(ref _refused);

        /// <summary>How often the worker searched for requested messages.</summary>
        public int Searches => Volatile.Read(ref _searches);

        /// <summary>The log lines that begin with a message: each try that failed, and that it was given up.</summary>
        public string[] LinesAbout(Guid message) => [.. Logs.Messages.Where(m => m.Contains($"Email: {message:D} ", StringComparison.Ordinal))];

        public void Register(IModuleBuilder builder) => builder.Validate<RecordEmailSent>(this).Validate<RecordEmailDeliveryStatus>(this);

        public IEnumerable<TypedError> Validate(RecordEmailSent command, IReadContext reads) => Record(command.MessageId);

        public IEnumerable<TypedError> Validate(RecordEmailDeliveryStatus command, IReadContext reads) => Record(command.MessageId);

        public Task<EmailSendResult> SendAsync(OutgoingEmail email, CancellationToken cancellationToken = default)
        {
            _calls.Enqueue(email.To[0].Address);
            return Task.FromResult(Answer(email.To[0].Address));
        }

        public Task<RenderedPdf> RenderAsync(RenderedHtml html, CancellationToken cancellationToken = default) =>
            Task.FromResult(new RenderedPdf(Encoding.ASCII.GetBytes("%PDF-1.7 " + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(html.Html)))), "fake 1.0"));

        public void CountSearch() => Interlocked.Increment(ref _searches);

        private TypedError[] Record(Guid message)
        {
            if (Refusal(message) is not { } failure)
            {
                return [];
            }

            Interlocked.Increment(ref _refused);
            throw failure;
        }
    }

    /// <summary>The host's read models. It counts the searches for requested messages, and makes them fail when the test wants that.</summary>
    private sealed class WatchedSearch(IReadModelStore readModels, Fakes fakes) : IReadModelStore
    {
        public Task<TRow?> GetAsync<TRow>(string model, string key, CancellationToken cancellationToken = default)
            where TRow : class => readModels.GetAsync<TRow>(model, key, cancellationToken);

        public Task<IReadOnlyList<ReadModelRow<TRow>>> ListAsync<TRow>(string model, string? after = null, int limit = 100, CancellationToken cancellationToken = default)
            where TRow : class
        {
            if (model == EmailReadNames.OpenModel)
            {
                fakes.CountSearch();
                if (fakes.SearchFails)
                {
                    throw new PostgresException("injected", "ERROR", "ERROR", PostgresErrorCodes.UndefinedTable);
                }
            }

            return readModels.ListAsync<TRow>(model, after, limit, cancellationToken);
        }

        public Task<ReadModelStatus> StatusAsync(string model, CancellationToken cancellationToken = default) => readModels.StatusAsync(model, cancellationToken);
    }
}
