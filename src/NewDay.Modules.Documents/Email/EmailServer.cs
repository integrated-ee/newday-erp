using System.Collections.Concurrent;
using System.Globalization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NewDay.Contracts;
using NewDay.Host;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using Npgsql;

namespace NewDay.Modules.Documents;

/// <summary>
/// Email's server edge (spec docs/specs/slice-4/email.md E34, E39, E55): the queue source always; with
/// <c>Email:Smtp:Host</c> set, the SMTP transport, the sender (<c>Email:From</c>, required then) and, with a database,
/// the hosted email worker. Without a host nothing is sent and messages stay requested.
/// </summary>
internal static class EmailServer
{
    /// <summary>Registers email's services; throws at start-up when the configuration is wrong.</summary>
    /// <param name="services">The services.</param>
    /// <param name="context">The host's configuration and environment and whether it has a database.</param>
    /// <exception cref="InvalidOperationException">A setting is missing or has a value it cannot have; the message names it (never a password).</exception>
    public static void AddServices(IServiceCollection services, HostedModuleContext context)
    {
        services.AddSingleton<IQueueSource>(sp => new EmailQueueSource { Clock = sp.GetService<TimeProvider>() ?? TimeProvider.System });
        var configuration = context.Configuration;
        if (configuration[EmailHosting.SmtpHostKey] is not { } host || string.IsNullOrWhiteSpace(host))
        {
            return;
        }

        var from = configuration[EmailHosting.FromKey]?.Trim();
        if (string.IsNullOrEmpty(from))
        {
            throw new InvalidOperationException(
                $"{EmailHosting.FromKey} is required when {EmailHosting.SmtpHostKey} is set: the address email is sent from, e.g. invoices@example.com.");
        }

        if (!EmailAddresses.IsValid(EmailAddresses.Normalize(from)))
        {
            throw new InvalidOperationException($"{EmailHosting.FromKey} '{from}' is not an email address.");
        }

        var port = 25;
        if (configuration[EmailHosting.SmtpPortKey] is { Length: > 0 } portText
            && (!int.TryParse(portText, NumberStyles.None, CultureInfo.InvariantCulture, out port) || port is < 1 or > 65535))
        {
            throw new InvalidOperationException($"{EmailHosting.SmtpPortKey} '{portText}' is not a port number (1 to 65535).");
        }

        var security = SmtpSecurity.StartTls;
        if (configuration[EmailHosting.SmtpSecurityKey] is { Length: > 0 } securityText
            && (!Enum.TryParse(securityText, ignoreCase: true, out security) || !Enum.IsDefined(security) || int.TryParse(securityText, out _)))
        {
            throw new InvalidOperationException(
                $"{EmailHosting.SmtpSecurityKey} '{securityText}' is not one of {string.Join(", ", Enum.GetNames<SmtpSecurity>())}.");
        }

        var userName = configuration[EmailHosting.SmtpUserNameKey];
        var password = configuration[EmailHosting.SmtpPasswordKey];
        var hasLogin = !string.IsNullOrWhiteSpace(userName) || !string.IsNullOrEmpty(password);
        if (security == SmtpSecurity.None && hasLogin && !context.Environment.IsDevelopment())
        {
            // A login over a connection without TLS sends the password in clear text (spec E55).
            throw new InvalidOperationException(
                $"{EmailHosting.SmtpSecurityKey} is None while a login ({EmailHosting.SmtpUserNameKey} or {EmailHosting.SmtpPasswordKey}) is set: "
                + "the password would be sent unencrypted. Use StartTls or Tls; None with a login is allowed only in Development.");
        }

        var options = new SmtpOptions(
            host.Trim(),
            port,
            security,
            string.IsNullOrWhiteSpace(userName) ? null : userName,
            string.IsNullOrEmpty(password) ? null : password);
        services.AddSingleton(options);
        services.AddSingleton<IEmailTransport>(new SmtpEmailTransport(options));
        services.AddSingleton(new EmailSender(from));
        if (context.HasDatabase)
        {
            services.AddHostedService<EmailWorkerService>();
        }
    }
}

/// <summary>
/// The hosted email worker: follows the event log as the subscriber <c>documents.email</c> and hands
/// <c>email.requested</c> to a <see cref="DocumentEmailWorker"/> of the tenant whose command committed it (from its
/// audit record), through <see cref="EmailRetries"/>. A message the server defers (4xx) or that the daily limit holds is
/// left behind by the subscriber (so one message never holds up the others) and tried again by a sweep over the
/// requested messages of <see cref="EmailReadNames.OpenModel"/>, with a growing wait (<see cref="EmailRetries.Backoff"/>)
/// or from the next UTC day; the sweep also picks up what a restart left requested. A message that fails for a reason of
/// its own is left to the sweep in the same way, also one whose answer or failure cannot be recorded (#964). An unreachable
/// mail server or database stops the loop and is retried after a pause. One server instance sends at a time, under a lease;
/// when that is lost it sends nothing more, from the log or the sweep, until it holds the lease again (#906).
/// <para>
/// An answer of the mail server that is not recorded is known only here: after a restart the message goes out again, and it does
/// not count for the daily limit. So one such message lets the others go on, but with a second one nothing new is sent, for any
/// tenant, until a record is stored: rather late than twice (#964).
/// </para>
/// </summary>
internal sealed partial class EmailWorkerService(IServiceProvider services, ILogger<EmailWorkerService> logger) : BackgroundService
{
    /// <summary>How often the sweep looks for requested messages the subscriber left behind.</summary>
    private static readonly TimeSpan DiscoverEvery = TimeSpan.FromMinutes(1);

    /// <summary>How many messages may wait for the record of the mail server's answer while others are sent.</summary>
    private const int MostUnrecorded = 1;

    private readonly TimeSpan _poll = PassInterval.Of(services.GetService<IConfiguration>(), EmailHosting.PollIntervalKey, TimeSpan.FromSeconds(2));

    private readonly ConcurrentDictionary<TenantId, DocumentEmailWorker> _workers = new();

    /// <summary>
    /// Messages to try again: the request, its tenant, how many tries failed so far and when. A message is on the list from before
    /// its first try until it has an outcome, so one that was answered as the lease was lost comes up again, if only to see that
    /// another server has recorded it.
    /// </summary>
    private readonly Dictionary<Guid, Waiting> _waiting = [];

    /// <summary>Requested messages that the search could not read; each is an error in the log once.</summary>
    private readonly HashSet<Guid> _unreadable = [];

    private DateTimeOffset _discovered = DateTimeOffset.MinValue;

    /// <summary>True once the log says that nothing new is sent.</summary>
    private bool _stopped;

    /// <summary>The request of the message that is being tried; null between two.</summary>
    private RecordedEvent? _trying;

    /// <summary>Says when one message waits long for the mail server or the database.</summary>
    private LongWait? _wait;

    /// <summary>The lease this instance works under; the workers are made once and ask about whichever it is.</summary>
    private volatile SubscriberLease? _lease;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (services.GetService<IKernel>() is not PostgresKernel kernel
            || services.GetService<IEmailTransport>() is not { } transport
            || services.GetService<EmailSender>() is not { } sender)
        {
            return;
        }

        var configuration = services.GetService<IConfiguration>();
        var clock = services.GetService<TimeProvider>() ?? TimeProvider.System;
        var dataSource = services.GetRequiredService<NpgsqlDataSource>();
        var subscriber = kernel.Subscriber(EmailHosting.SubscriberName);
        var interval = _poll;
        var retries = new EmailRetries(configuration?.GetValue<int?>(EmailHosting.MaxAttemptsKey) ?? EmailRetries.DefaultMaxAttempts) { Clock = clock };
        _wait = new LongWait(EmailHosting.SubscriberName, logger, retries.IsTransient);
        var context = new Loop(kernel, transport, sender, retries, clock, interval);
        await SubscriberLease.RunWhileHeldAsync(
            dataSource,
            EmailHosting.SubscriberName,
            interval,
            (lease, held) =>
            {
                _lease = lease;

                // As after a restart: what another server left requested is found at once, and what it has recorded is noticed at once.
                _discovered = DateTimeOffset.MinValue;
                foreach (var (id, waiting) in _waiting.ToArray())
                {
                    _waiting[id] = waiting with { Next = DateTimeOffset.MinValue };
                }

                return FollowAsync(context, subscriber, held);
            },
            failure => SubscriberLease.LogInterrupted(logger, EmailHosting.SubscriberName, failure),
            stoppingToken).ConfigureAwait(false);
    }

    /// <summary>Throws when another instance may be sending by now.</summary>
    private Task EnsureLeaseAsync(CancellationToken cancellationToken) =>
        (_lease ?? throw new InvalidOperationException("The email worker works only under its lease.")).EnsureHeldAsync(cancellationToken);

    /// <summary>
    /// Delivers the events of the log and, when there are none, sweeps, until the lease is lost or the server stops. It asks
    /// for the lease in every round, also when there is nothing to send.
    /// </summary>
    private async Task FollowAsync(Loop loop, EventSubscriber subscriber, CancellationToken held)
    {
        _wait?.LeaseTaken();
        var failures = 0;
        var begun = false;
        while (!held.IsCancellationRequested)
        {
            try
            {
                await EnsureLeaseAsync(held).ConfigureAwait(false);
                if (!begun)
                {
                    // Before the log: another server may have recorded these answers since, and then they stop nothing.
                    foreach (var answered in _waiting.Values.Where(IsUnrecorded).ToArray())
                    {
                        await TryAsync(loop, answered, held).ConfigureAwait(false);
                    }

                    begun = true;
                }

                var delivered = await subscriber.PollAsync((recorded, ct) => HandleAsync(loop, recorded, ct), cancellationToken: held).ConfigureAwait(false);
                if (delivered == 0)
                {
                    await SweepAsync(loop, held).ConfigureAwait(false);
                    failures = 0;
                    await Task.Delay(loop.Interval, held).ConfigureAwait(false);
                }
                else
                {
                    failures = 0;
                }
            }
            catch (Exception e) when (!held.IsCancellationRequested)
            {
                // A background service that lets an exception out stops the host: log, back off, try again.
                failures++;
                LogFailed(logger, failures, e);
                _wait?.Failed(_trying, e);
                _trying = null;
                await Task.Delay(EmailRetries.Backoff(loop.Interval, failures), held).ConfigureAwait(false);
            }
        }
    }

    /// <summary>A request delivered by the subscriber: sent now, or left for the sweep when deferred or held, or when it failed.</summary>
    private async Task HandleAsync(Loop loop, RecordedEvent recorded, CancellationToken cancellationToken)
    {
        if (recorded.Event is not DocumentEmailRequested request)
        {
            return;
        }

        _trying = recorded;

        // An event that comes again after a failure that passes is on the list already, with the tries it had.
        if (!_waiting.TryGetValue(request.MessageId, out var waiting))
        {
            if (await loop.Kernel.FindTenantAsync(recorded.CommandId, cancellationToken).ConfigureAwait(false) is not { } tenant)
            {
                LogNoAudit(logger, recorded.Stream.ToString(), recorded.CommandId);
                Tried(recorded);
                return;
            }

            waiting = new Waiting(tenant, recorded, 0, DateTimeOffset.MinValue);
        }

        await TryAsync(loop, waiting, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Tries the messages waiting whose time has come; first looks for requested messages nobody is trying.</summary>
    private async Task SweepAsync(Loop loop, CancellationToken cancellationToken)
    {
        var now = loop.Clock.GetUtcNow();
        if (now - _discovered >= DiscoverEvery)
        {
            try
            {
                await DiscoverAsync(loop, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception e) when (!cancellationToken.IsCancellationRequested && !loop.Retries.IsTransient(e))
            {
                // What waits already has its turn all the same.
                LogNotSearched(logger, e);
            }

            _discovered = now;
        }

        foreach (var waiting in _waiting.Values.Where(w => w.Next <= now).ToArray())
        {
            await TryAsync(loop, waiting, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// One attempt. A deferral, a hold or a failure of this message leaves it on the waiting list, and an outcome ends its wait. A
    /// failure that passes is thrown on: no other message could be sent or recorded now either.
    /// </summary>
    private async Task TryAsync(Loop loop, Waiting waiting, CancellationToken cancellationToken)
    {
        _trying = waiting.Request;
        await TryOnceAsync(loop, waiting, cancellationToken).ConfigureAwait(false);
        Tried(waiting.Request);
    }

    /// <summary>The message has had its turn: a failure that passes no longer waits for it.</summary>
    private void Tried(RecordedEvent request)
    {
        _wait?.Done(request);
        _trying = null;
    }

    private async Task TryOnceAsync(Loop loop, Waiting waiting, CancellationToken cancellationToken)
    {
        var id = ((DocumentEmailRequested)waiting.Request.Event).MessageId;
        var worker = _workers.GetOrAdd(waiting.Tenant, t => new DocumentEmailWorker(
            loop.Kernel, loop.Kernel, loop.Transport, services.GetRequiredService<ContentStore>(), loop.Sender, t)
        { Clock = loop.Clock, BeforeStep = EnsureLeaseAsync });
        _waiting[id] = waiting;
        if (IsStopped && !worker.IsUnrecorded(id))
        {
            ReportStop();
            return; // not sent now, and no try is counted
        }

        EmailOutcome outcome;
        try
        {
            outcome = await loop.Retries.HandleAsync(worker, waiting.Request, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (!cancellationToken.IsCancellationRequested && !loop.Retries.IsTransient(e))
        {
            var failures = waiting.Failures + 1;
            _waiting[id] = waiting with { Failures = failures, Next = loop.Clock.GetUtcNow() + EmailRetries.Backoff(loop.Interval, failures) };
            var unexpected = loop.Retries.FailuresOf(waiting.Request);
            if (e is EmailTransportException)
            {
                LogDeferred(logger, id, e.Message);
            }
            else if (unexpected == 1 || unexpected == loop.Retries.MaxAttempts)
            {
                LogPutOff(logger, id, unexpected, e);
            }
            else
            {
                LogPutOffAgain(logger, id, unexpected, e.Message);
            }

            ReportStop();
            return;
        }

        if (outcome.Kind == EmailOutcomeKind.Held)
        {
            var tomorrow = DateOnly.FromDateTime(loop.Clock.GetUtcNow().UtcDateTime).AddDays(1);
            _waiting[id] = waiting with { Next = new DateTimeOffset(tomorrow.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero) };
        }
        else
        {
            _waiting.Remove(id);
        }

        if (outcome.GivenUpAfter is { } last)
        {
            LogGivenUp(logger, id, loop.Retries.MaxAttempts, last);
        }

        LogOutcome(logger, outcome.Kind, outcome.MessageId);
        ReportStop();
    }

    /// <summary>True when the mail server has answered the message and this server could not record that.</summary>
    private bool IsUnrecorded(Waiting waiting) =>
        _workers.TryGetValue(waiting.Tenant, out var worker) && worker.IsUnrecorded(((DocumentEmailRequested)waiting.Request.Event).MessageId);

    /// <summary>True while more than one answer of the mail server waits for its record, over all tenants: then only records are tried.</summary>
    private bool IsStopped => _workers.Values.Sum(w => w.Unrecorded) > MostUnrecorded;

    /// <summary>Says once in the log that nothing new is sent, and once that it is again.</summary>
    private void ReportStop()
    {
        if (IsStopped == _stopped)
        {
            return;
        }

        _stopped = !_stopped;
        if (_stopped)
        {
            LogStopped(logger);
        }
        else
        {
            LogGoesOn(logger);
        }
    }

    /// <summary>
    /// Requested messages of every company (the open index) that are not waiting already: e.g. left requested by a restart. One that
    /// cannot be read holds up no other: it stays requested, which the home queue shows.
    /// </summary>
    private async Task DiscoverAsync(Loop loop, CancellationToken cancellationToken)
    {
        if (services.GetService<IReadModelStore>() is not { } readModels)
        {
            return;
        }

        var stale = loop.Clock.GetUtcNow() - loop.Interval - loop.Interval;
        string? after = null;
        while (true)
        {
            var page = await readModels.ListAsync<EmailOpenDocument>(EmailReadNames.OpenModel, after, QueryDefinition.MaxLimit, cancellationToken).ConfigureAwait(false);
            foreach (var row in page)
            {
                if (row.Key.StartsWith("msg|", StringComparison.Ordinal))
                {
                    return; // message rows sort after every company's document rows
                }

                var company = Guid.ParseExact(row.Key[..32], "N");
                foreach (var item in row.Row.Items.Where(i => i.Status == "requested" && i.RequestedAt < stale))
                {
                    var id = Guid.Parse(item.Id);
                    if (_waiting.ContainsKey(id))
                    {
                        continue;
                    }

                    try
                    {
                        if (await FindAsync(loop.Kernel, new CompanyId(company), id, cancellationToken).ConfigureAwait(false) is { } found)
                        {
                            _waiting[id] = found;
                        }
                    }
                    catch (Exception e) when (!cancellationToken.IsCancellationRequested && !loop.Retries.IsTransient(e))
                    {
                        if (_unreadable.Add(id))
                        {
                            LogUnreadable(logger, id, e);
                        }
                    }
                }
            }

            if (page.Count < QueryDefinition.MaxLimit)
            {
                return;
            }

            after = page[^1].Key;
        }
    }

    /// <summary>The request of a message with its tenant, or null when there is none.</summary>
    private static async Task<Waiting?> FindAsync(PostgresKernel kernel, CompanyId company, Guid message, CancellationToken cancellationToken)
    {
        if (await kernel.FindTenantAsync(message, cancellationToken).ConfigureAwait(false) is not { } tenant)
        {
            return null;
        }

        var events = await kernel.ReadStreamAsync(tenant, EmailStreams.Message(company, message), cancellationToken).ConfigureAwait(false);
        return events.FirstOrDefault(e => e.Event is DocumentEmailRequested) is { } request
            ? new Waiting(tenant, request, 0, DateTimeOffset.MinValue)
            : null;
    }

    /// <summary>What the loop works with.</summary>
    private sealed record Loop(PostgresKernel Kernel, IEmailTransport Transport, EmailSender Sender, EmailRetries Retries, TimeProvider Clock, TimeSpan Interval);

    /// <summary>A message to try again.</summary>
    private sealed record Waiting(TenantId Tenant, RecordedEvent Request, int Failures, DateTimeOffset Next);

    [LoggerMessage(EventId = 4811, Level = LogLevel.Information, Message = "Email: {Kind} {MessageId}")]
    private static partial void LogOutcome(ILogger logger, EmailOutcomeKind kind, Guid? messageId);

    [LoggerMessage(EventId = 4812, Level = LogLevel.Error, Message = "Email: sending failed ({Failures} in a row); trying again after a pause")]
    private static partial void LogFailed(ILogger logger, int failures, Exception exception);

    [LoggerMessage(EventId = 4813, Level = LogLevel.Warning, Message = "Email: no audit record for the request in {Stream} (command {CommandId}); its tenant is unknown, so it is not sent")]
    private static partial void LogNoAudit(ILogger logger, string stream, Guid commandId);

    [LoggerMessage(EventId = 4814, Level = LogLevel.Warning, Message = "Email: {MessageId} deferred by the mail server ({Reason}); tried again later")]
    private static partial void LogDeferred(ILogger logger, Guid messageId, string reason);

    [LoggerMessage(EventId = 4815, Level = LogLevel.Error, Message = "Email: {MessageId} failed (attempt {Attempt}); it is tried again later")]
    private static partial void LogPutOff(ILogger logger, Guid messageId, int attempt, Exception exception);

    [LoggerMessage(EventId = 4816, Level = LogLevel.Warning, Message = "Email: {MessageId} failed again (attempt {Attempt}: {Reason}); it is tried again later")]
    private static partial void LogPutOffAgain(ILogger logger, Guid messageId, int attempt, string reason);

    [LoggerMessage(EventId = 4817, Level = LogLevel.Error, Message = "Email: {MessageId} is given up after {Attempts} attempts; the document shows it as failed")]
    private static partial void LogGivenUp(ILogger logger, Guid messageId, int attempts, Exception exception);

    [LoggerMessage(EventId = 4818, Level = LogLevel.Error, Message = "Email: the mail server has answered more than one message and that cannot be recorded, so nothing new is sent, for any company, until one of them is recorded; otherwise each would go out again after a restart")]
    private static partial void LogStopped(ILogger logger);

    [LoggerMessage(EventId = 4819, Level = LogLevel.Information, Message = "Email: the mail server's answer is recorded, so new messages are sent again")]
    private static partial void LogGoesOn(ILogger logger);

    [LoggerMessage(EventId = 4820, Level = LogLevel.Error, Message = "Email: the request of {MessageId} cannot be read, so it is not sent; it stays requested and does not hold up the others")]
    private static partial void LogUnreadable(ILogger logger, Guid messageId, Exception exception);

    [LoggerMessage(EventId = 4821, Level = LogLevel.Error, Message = "Email: the search for requested messages failed; the messages that wait are tried all the same, and it searches again in a minute")]
    private static partial void LogNotSearched(ILogger logger, Exception exception);
}
