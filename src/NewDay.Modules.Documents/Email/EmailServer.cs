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
/// </summary>
internal sealed partial class EmailWorkerService(IServiceProvider services, ILogger<EmailWorkerService> logger) : BackgroundService
{
    /// <summary>How often the sweep looks for requested messages the subscriber left behind.</summary>
    private static readonly TimeSpan DiscoverEvery = TimeSpan.FromMinutes(1);

    private readonly ConcurrentDictionary<TenantId, DocumentEmailWorker> _workers = new();

    /// <summary>Messages to try again: the request, its tenant, how many tries failed so far and when.</summary>
    private readonly Dictionary<Guid, Waiting> _waiting = [];

    private DateTimeOffset _discovered = DateTimeOffset.MinValue;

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
        var interval = configuration?.GetValue<TimeSpan?>(EmailHosting.PollIntervalKey) ?? TimeSpan.FromSeconds(2);
        var retries = new EmailRetries(configuration?.GetValue<int?>(EmailHosting.MaxAttemptsKey) ?? EmailRetries.DefaultMaxAttempts) { Clock = clock };
        var context = new Loop(kernel, transport, sender, retries, clock, interval);
        await SubscriberLease.RunWhileHeldAsync(
            dataSource,
            EmailHosting.SubscriberName,
            interval,
            (lease, held) =>
            {
                _lease = lease;
                _discovered = DateTimeOffset.MinValue; // what another server left requested is found at once, as after a restart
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
        var failures = 0;
        while (!held.IsCancellationRequested)
        {
            try
            {
                await EnsureLeaseAsync(held).ConfigureAwait(false);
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
                await Task.Delay(EmailRetries.Backoff(loop.Interval, failures), held).ConfigureAwait(false);
            }
        }
    }

    /// <summary>A request delivered by the subscriber: sent now, or left for the sweep when deferred or held, or when it failed.</summary>
    private async Task HandleAsync(Loop loop, RecordedEvent recorded, CancellationToken cancellationToken)
    {
        if (recorded.Event is not DocumentEmailRequested)
        {
            return;
        }

        var audit = await loop.Kernel.FindAuditAsync(default, [recorded.CommandId], cancellationToken).ConfigureAwait(false);
        if (audit.Count == 0)
        {
            LogNoAudit(logger, recorded.Stream.ToString(), recorded.CommandId);
            return;
        }

        await TryAsync(loop, new Waiting(audit[0].Tenant, recorded, 0, DateTimeOffset.MinValue), cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Tries the messages waiting whose time has come; first looks for requested messages nobody is trying.</summary>
    private async Task SweepAsync(Loop loop, CancellationToken cancellationToken)
    {
        var now = loop.Clock.GetUtcNow();
        if (now - _discovered >= DiscoverEvery)
        {
            await DiscoverAsync(loop, cancellationToken).ConfigureAwait(false);
            _discovered = now;
        }

        foreach (var waiting in _waiting.Values.Where(w => w.Next <= now).ToArray())
        {
            await TryAsync(loop, waiting, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// One attempt. A deferral, a hold or a failure of this message puts it (back) on the waiting list, and an outcome ends its
    /// wait. A failure that passes is thrown on: no other message could be sent or recorded now either.
    /// </summary>
    private async Task TryAsync(Loop loop, Waiting waiting, CancellationToken cancellationToken)
    {
        var id = ((DocumentEmailRequested)waiting.Request.Event).MessageId;
        var worker = _workers.GetOrAdd(waiting.Tenant, t => new DocumentEmailWorker(
            loop.Kernel, loop.Kernel, loop.Transport, services.GetRequiredService<ContentStore>(), loop.Sender, t)
        { Clock = loop.Clock, BeforeStep = EnsureLeaseAsync });
        EmailOutcome outcome;
        try
        {
            outcome = await loop.Retries.HandleAsync(worker, waiting.Request, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (!cancellationToken.IsCancellationRequested && !loop.Retries.IsTransient(e))
        {
            var failures = waiting.Failures + 1;
            _waiting[id] = waiting with { Failures = failures, Next = loop.Clock.GetUtcNow() + EmailRetries.Backoff(loop.Interval, failures) };
            if (e is EmailTransportException)
            {
                LogDeferred(logger, id, e.Message);
            }
            else
            {
                LogPutOff(logger, id, failures, e);
            }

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

        LogOutcome(logger, outcome.Kind, outcome.MessageId);
    }

    /// <summary>Requested messages of every company (the open index) that are not waiting already: e.g. left requested by a restart.</summary>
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

                    var audit = await loop.Kernel.FindAuditAsync(default, [id], cancellationToken).ConfigureAwait(false);
                    if (audit.Count == 0)
                    {
                        continue;
                    }

                    var events = await loop.Kernel.ReadStreamAsync(audit[0].Tenant, EmailStreams.Message(new CompanyId(company), id), cancellationToken).ConfigureAwait(false);
                    if (events.FirstOrDefault(e => e.Event is DocumentEmailRequested) is { } request)
                    {
                        _waiting[id] = new Waiting(audit[0].Tenant, request, 0, DateTimeOffset.MinValue);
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

    [LoggerMessage(EventId = 4815, Level = LogLevel.Error, Message = "Email: {MessageId} failed ({Failures} in a row); it is tried again later and the other messages go on")]
    private static partial void LogPutOff(ILogger logger, Guid messageId, int failures, Exception exception);
}
