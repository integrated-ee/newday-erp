using System.Collections.Concurrent;
using System.Globalization;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NewDay.Host;
using NewDay.Host.Documents;
using NewDay.Host.EInvoicing;
using NewDay.Host.Identity;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Modules.Documents;
using NewDay.Modules.Documents.Inbox;
using NewDay.Platform;
using Npgsql;

namespace NewDay.Modules.EInvoicing;

/// <summary>
/// The e-invoicing module's server edge (spec docs/specs/slice-3/e-invoicing.md; reached through <see cref="IHostedModule"/>,
/// spec docs/specs/platform-hooks-invites.md): with a database, a hosted service runs the outbound worker as a subscriber of the event log (send requests, auto-send),
/// goes through the sends that wait once a minute and, every <see cref="PollIntervalKey"/>, syncs the receiver lists that are
/// due, polls each set-up company's channel and refreshes delivery statuses. Polls and
/// refreshes each take a lease of their own kind in the database (<see cref="PostgresEInvoicePollLeases"/>), so one
/// instance polls or refreshes a company at a time and the limits hold across instances (#290, #307). The I/O of a
/// channel (<see cref="IEInvoiceChannel"/>) is registered by the composition root, so the host never names a country. A server
/// whose channels or settings are not what they may be does not start (spec docs/specs/e-invoice-channel-seams.md, decision 3).
/// </summary>
public static class EInvoicingServer
{
    /// <summary>Configuration key of the time between polls of the channels (a <see cref="TimeSpan"/>; default 10 minutes, open question 19; at most a day).</summary>
    public const string PollIntervalKey = "EInvoicing:PollInterval";

    /// <summary>Configuration key of the subscriber's wait between empty polls of the event log (default 2 s).</summary>
    public const string SubscriberIntervalKey = "EInvoicing:SubscriberInterval";

    /// <summary>
    /// Configuration key of how often one event may fail unexpectedly before it is given up (default 5): a send request is
    /// recorded as failed, an automatic send as refused. A channel that cannot be reached does not count: the event waits for
    /// it, up to 24 hours (<see cref="EInvoiceDeliveries"/>).
    /// </summary>
    public const string MaxAttemptsKey = "EInvoicing:MaxAttempts";

    /// <summary>Configuration key of the time of day at which the receiver lists are synced (UTC, <c>HH:mm</c>; default 00:30).</summary>
    public const string RegisterSyncAtKey = "EInvoicing:RegisterSyncAt";

    /// <summary>
    /// The delivery-status refresh interval the hosted worker uses for a poll interval (spec N121, open question 46): half
    /// the poll interval, never under <see cref="EInvoiceWorkerOptions.DefaultStatusRefreshInterval"/> (2 minutes, the
    /// limit), so a company reached later in one cycle than in the next is not skipped for a cycle.
    /// </summary>
    /// <param name="pollInterval">The time between polls (<see cref="PollIntervalKey"/>).</param>
    public static TimeSpan StatusRefreshInterval(TimeSpan pollInterval) =>
        pollInterval / 2 < EInvoiceWorkerOptions.DefaultStatusRefreshInterval ? EInvoiceWorkerOptions.DefaultStatusRefreshInterval : pollInterval / 2;

    /// <summary>The daily time of <see cref="RegisterSyncAtKey"/>; a value that is no time of day stops the start.</summary>
    /// <param name="configuration">The server's settings.</param>
    /// <exception cref="InvalidOperationException">The value is no time of day.</exception>
    internal static TimeOnly RegisterSyncAt(IConfiguration? configuration)
    {
        var text = configuration?[RegisterSyncAtKey];
        if (string.IsNullOrWhiteSpace(text))
        {
            return new TimeOnly(0, 30);
        }

        return TimeOnly.TryParseExact(text.Trim(), ["H:mm", "H:mm:ss"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var at)
            ? at
            : throw new InvalidOperationException($"The setting {RegisterSyncAtKey} is '{text}', which is not a time of day. Write it as HH:mm in UTC, for example 00:30.");
    }

    /// <summary>The value of <see cref="EInvoiceRegisterSync.SmallestRegisterKey"/>, or null; a value that is no whole number stops the start.</summary>
    /// <param name="configuration">The server's settings.</param>
    /// <exception cref="InvalidOperationException">The value is no whole number.</exception>
    internal static int? SmallestRegister(IConfiguration? configuration)
    {
        var text = configuration?[EInvoiceRegisterSync.SmallestRegisterKey];
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        return int.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var smallest)
            ? smallest
            : throw new InvalidOperationException($"The setting {EInvoiceRegisterSync.SmallestRegisterKey} is '{text}', which is not a whole number. Write the number of receivers a list must have to be accepted, for example 400.");
    }

    /// <summary>
    /// Throws when the server must not start with these channels (spec e-invoice-channel-seams, decision 3): one in an
    /// environment that nobody knows, a live one that <see cref="EInvoiceLiveGuard"/> does not allow, one whose module names
    /// another environment than its connection (decision 11, #925), or two connections for one channel.
    /// </summary>
    /// <param name="channels">The channels' I/O implementations.</param>
    /// <param name="described">The installed formats and channel descriptions; null for none.</param>
    /// <param name="allowLive">The value of <see cref="EInvoiceLiveGuard.AllowLiveKey"/>.</param>
    /// <param name="hostEnvironment">The host environment's name.</param>
    /// <exception cref="InvalidOperationException">The server must not start; the message says why.</exception>
    internal static void CheckChannels(IReadOnlyCollection<IEInvoiceChannel> channels, EInvoiceProviderSet? described, bool allowLive, string hostEnvironment)
    {
        foreach (var channel in channels)
        {
            if (!EInvoiceEnvironments.IsKnown(channel.Environment))
            {
                throw new InvalidOperationException(
                    $"The connection of the e-invoice channel '{channel.Code}' names the environment '{channel.Environment}'. It must be {EInvoiceEnvironments.Local}, {EInvoiceEnvironments.Test} or {EInvoiceEnvironments.Live}.");
            }

            EInvoiceLiveGuard.Check(channel.Environment, allowLive, hostEnvironment);

            // A send request records the environment the channel's module names and is sent only there, so with another
            // connection none would ever be sent (decision 11).
            if (described?.Channel(channel.Code) is { } info && !string.Equals(info.Environment, channel.Environment, StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    $"The e-invoice channel '{channel.Code}' is described by its module as '{info.Environment}', and its connection on this server names '{channel.Environment}'. "
                    + "A send request records the module's environment and is sent only there, so none would be sent. Configure the module and the connection for the same environment.");
            }
        }

        if (channels.GroupBy(c => c.Code, StringComparer.Ordinal).FirstOrDefault(g => g.Skip(1).Any()) is { } twice)
        {
            throw new InvalidOperationException($"The e-invoice channel '{twice.Key}' has more than one connection on this server. Configure one, so that it is certain which one sends.");
        }
    }

    /// <summary>Registers the e-invoicing worker when a database is configured.</summary>
    /// <param name="services">The services.</param>
    /// <param name="context">The host context: the installed modules and whether a database is configured.</param>
    internal static void AddServices(IServiceCollection services, HostedModuleContext context)
    {
        var modules = context.Modules;
        if (!context.HasDatabase)
        {
            return;
        }

        // Read on first use, not here: an additional module learns the environment of its channel in its own AddServices, which
        // runs after this one (ADR 0066).
        services.AddSingleton(_ => new InstalledEInvoiceProviders(EInvoiceProviders.Of(modules), modules.Any(m => m.Name == DocumentsModule.ModuleName)));

        // The tables are the host's (open question 37): a deployment creates them beforehand (NewDayDatabase.MigrateAsync);
        // locally they are created while the host starts, with the other migrations and before the worker (N103).
        if (NewDayHost.MigratesOnStartup(context.Configuration))
        {
            services.AddHostedService<EInvoicePollLeaseTableStartup>();
        }

        // What the query e-invoice.channel-status reads besides state (spec e-invoice-channel-seams, ES91).
        services.TryAddSingleton<IEInvoiceReceiverStore>(sp => new PostgresEInvoiceReceiverStore(sp.GetRequiredService<NpgsqlDataSource>()));
        services.TryAddSingleton<IEInvoiceWaitStore>(sp => new PostgresEInvoiceWaitStore(sp.GetRequiredService<NpgsqlDataSource>()));

        services.AddHostedService<EInvoicingWorker>();

        // E-invoices that come to the inbox (mail, upload) are handed on to e-invoice.receive (spec inbox-hand-on §1).
        if (modules.Any(m => m.Name == InboxModule.ModuleName))
        {
            InboxHandOnService.Add(services, InboxSubscriberName, InboundKinds.EInvoice, EInvoiceInboxWorker.Actor, EInvoiceInboxWorker.ReceiveCommand, (sp, kernel, tenant, beforeStep) =>
                new EInvoiceInboxWorker(kernel, kernel, sp.GetRequiredService<ContentStore>(), sp.GetRequiredService<InstalledEInvoiceProviders>().Providers, tenant) { BeforeStep = beforeStep }.HandleAsync);
        }
    }

    /// <summary>The name of the subscriber that hands inbox e-invoices on; its position in the event log is kept under it.</summary>
    public const string InboxSubscriberName = "e-invoicing.inbox";
}

/// <summary>Creates the e-invoicing tables while the host starts (<c>Database:MigrateOnStartup</c> on, spec N103).</summary>
internal sealed class EInvoicePollLeaseTableStartup(NpgsqlDataSource dataSource) : IHostedService
{
    public Task StartAsync(CancellationToken cancellationToken) => EInvoicePollLeaseSchema.MigrateAsync(dataSource, cancellationToken);

    public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

/// <summary>The formats and channel descriptions of the installed modules, and whether rendered PDFs exist to attach.</summary>
/// <param name="Providers">The formats and channels.</param>
/// <param name="Documents">True when the documents module is installed.</param>
public sealed record InstalledEInvoiceProviders(EInvoiceProviderSet Providers, bool Documents);

/// <summary>
/// The hosted e-invoicing worker. Before anything starts it checks the channels and the settings. One instance sends at a
/// time (a subscriber lease, like the render worker): it follows the event log and, once a minute, goes through the sends
/// that wait (<see cref="EInvoiceDeliveries"/>), never both at once. It asks before every call and in every round, also when
/// there is nothing to send, whether it still has the lease; when that is lost, both stop until it has the lease again. A failure that is not "the channel cannot be
/// reached" is counted per event (<see cref="EInvoiceRetries"/>): after <see cref="EInvoicingServer.MaxAttemptsKey"/> tries a
/// send request is recorded as failed and an automatic send as refused, so one poison event never blocks the event log. A send
/// whose PDF is not there yet waits in a row from its first delivery, and is tried again within seconds
/// (<see cref="EInvoicePdfWaits"/>). Every instance polls; leases and locks in the database keep two from doing the same.
/// Nothing here gives a logger an exception that may come from a channel: it gets <see cref="EInvoiceCause.ForLog"/>.
/// </summary>
internal sealed partial class EInvoicingWorker(IServiceProvider services, ILogger<EInvoicingWorker> logger) : BackgroundService, IHostedLifecycleService
{
    /// <summary>The subscriber's name: its position in the event log is kept under it.</summary>
    public const string SubscriberName = "e-invoicing.send";

    /// <summary>The time from the end of one round through the waiting sends to the next one (spec e-invoice-channel-seams, decision 11).</summary>
    private static readonly TimeSpan RoundInterval = TimeSpan.FromMinutes(1);

    /// <summary>The wait between empty polls of the event log.</summary>
    private readonly TimeSpan _follow = PassInterval.Of(services.GetService<IConfiguration>(), EInvoicingServer.SubscriberIntervalKey, TimeSpan.FromSeconds(2));

    /// <summary>The time between polls of the channels, never under the limit.</summary>
    private readonly TimeSpan _poll = PassInterval.Of(services.GetService<IConfiguration>(), EInvoicingServer.PollIntervalKey, TimeSpan.FromMinutes(10), atLeast: EInvoiceInboundWorker.MinimumPollInterval);

    private readonly ConcurrentDictionary<TenantId, (EInvoiceOutboundWorker Outbound, EInvoiceInboundWorker Inbound, EInvoiceDeliveries Deliveries)> _workers = new();

    /// <summary>This instance's name in the poll leases (for diagnostics).</summary>
    private readonly string _holder = $"{Environment.MachineName}:{Environment.ProcessId}:{Guid.NewGuid():N}";

    /// <summary>When this server started, before it takes any command: its channels' environments are the same from here on (decision 24).</summary>
    private readonly DateTimeOffset _startedAt = ClockOf(services).GetUtcNow();

    /// <summary>The pause after an unreachable answer: the channel is the same for every tenant, so there is one per process.</summary>
    private readonly EInvoiceCallPause _pause = new(ClockOf(services));

    /// <summary>Held for one event of the log or one waiting send at a time. Never disposed: it holds nothing, and a loop that is still stopping may use it.</summary>
    private readonly SemaphoreSlim _turn = new(1, 1);

    /// <summary>
    /// The short waits of the sends whose PDF is not there yet, for every tenant. Timed by the time that really passes, not by
    /// the server's clock: they only make a round run earlier for rows that are due by their own rule (decision 14a as changed
    /// on 23 Dec 2026), and a PDF a few seconds late is sent a few seconds late also where the clock stands still.
    /// </summary>
    private readonly EInvoicePdfWaits _pdfWaits = new(TimeProvider.System);

    /// <summary>The lease this instance sends under; the workers are made once and ask about whichever it is.</summary>
    private volatile SubscriberLease? _lease;

    /// <summary>
    /// The listings of the send recovery whose failure is logged (null: the listing of the tenants, otherwise that tenant's
    /// requests). A failure is logged when it is the first since that listing last worked, whatever else left the recovery
    /// unfinished (review of #1010). Only the send loop, one recovery at a time, uses it.
    /// </summary>
    private readonly HashSet<TenantId?> _notListedLogged = [];

    /// <summary>Stops the start, before any worker or the web server runs, when a channel or a setting is not what it may be. Calls no channel.</summary>
    /// <param name="cancellationToken">Not used: nothing is waited for.</param>
    public Task StartingAsync(CancellationToken cancellationToken)
    {
        var configuration = services.GetService<IConfiguration>();
        EInvoicingServer.CheckChannels(
            [.. services.GetServices<IEInvoiceChannel>()],
            services.GetService<InstalledEInvoiceProviders>()?.Providers,
            configuration?.GetValue<bool?>(EInvoiceLiveGuard.AllowLiveKey) ?? false,
            services.GetRequiredService<IHostEnvironment>().EnvironmentName);
        _ = EInvoicingServer.RegisterSyncAt(configuration);
        _ = EInvoicingServer.SmallestRegister(configuration);
        return Task.CompletedTask;
    }

    /// <inheritdoc />
    public Task StartedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <inheritdoc />
    public Task StoppingAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    /// <inheritdoc />
    public Task StoppedAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (services.GetService<IKernel>() is not PostgresKernel)
        {
            return;
        }

        // Without a channel connection the send loop still runs: a send request is recorded as failed and an automatic send
        // as refused (e-invoice.channel-unavailable), never left pending. Only polling needs a channel.
        if (!services.GetServices<IEInvoiceChannel>().Any())
        {
            LogNoChannel(logger);
            await SendLoopAsync(stoppingToken).ConfigureAwait(false);
            return;
        }

        await Task.WhenAll(SendLoopAsync(stoppingToken), PollLoopAsync(stoppingToken)).ConfigureAwait(false);
    }

    /// <summary>
    /// What only the instance with the subscriber's lease does: follow the event log and go through the sends that wait. When
    /// the connection that holds the lease is cut, another instance can take it, so both stop until this one has it again.
    /// </summary>
    private Task SendLoopAsync(CancellationToken stoppingToken)
    {
        var kernel = (PostgresKernel)services.GetRequiredService<IKernel>();
        var dataSource = services.GetRequiredService<NpgsqlDataSource>();
        var subscriber = kernel.Subscriber(SubscriberName);
        var interval = _follow;
        var wait = new LongWait(SubscriberName, logger, EInvoiceRetries.IsOfTheMoment);
        return SubscriberLease.RunWhileHeldAsync(
            dataSource,
            SubscriberName,
            interval,
            async (lease, held) =>
            {
                _lease = lease;

                // Set once the log has delivered what it had when this instance got the lease: only then is a pending request
                // without a row one whose row was lost, not one the log has yet to come to (decision 11a).
                var caughtUp = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                await Task.WhenAll(
                    FollowAsync(kernel, subscriber, interval, wait, caughtUp, held),
                    GoThroughWaitingAsync(kernel, new PostgresEInvoiceWaitStore(dataSource), interval, caughtUp.Task, held)).ConfigureAwait(false);
            },
            failure => LogLeaseMissing(logger, failure is null ? "the connection that held it was cut" : EInvoiceCause.ForLog(failure)),
            stoppingToken);
    }

    /// <summary>Throws, and stops both loops, when another instance may be sending by now.</summary>
    private Task EnsureLeaseAsync(CancellationToken cancellationToken) =>
        (_lease ?? throw new InvalidOperationException("The e-invoicing worker sends only under its lease.")).EnsureHeldAsync(cancellationToken);

    /// <summary>
    /// The same between two sends. Asked while the other loop calls the channel, a lost lease would cancel that call, and its
    /// answer would not be recorded.
    /// </summary>
    private async Task EnsureLeaseInTurnAsync(CancellationToken cancellationToken)
    {
        await _turn.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await EnsureLeaseAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _turn.Release();
        }
    }

    /// <summary>
    /// Delivers the events of the log until the lease is lost or the server stops. It asks for the lease in every round, also
    /// when there is nothing to send, but between two sends: hence not <see cref="SubscriberLease.FollowAsync"/>.
    /// <para>
    /// It sets <paramref name="caughtUp"/> once it has delivered what the log had when this instance got the lease. The first
    /// time a poll finds nothing, it waits until every event the log has by then can be delivered
    /// (<see cref="EventSubscriber.WaitUntilDeliverableAsync"/>); the next poll that finds nothing has delivered all of them.
    /// While one event cannot be delivered, that never happens (decision 11a), as nothing later is sent either; the first
    /// failure before it says so in the log, once.
    /// </para>
    /// </summary>
    private async Task FollowAsync(PostgresKernel kernel, EventSubscriber subscriber, TimeSpan interval, LongWait wait, TaskCompletionSource caughtUp, CancellationToken held)
    {
        wait.LeaseTaken();
        var failures = 0;
        RecordedEvent? handling = null;
        var deliverable = false;
        var toldHeldUp = false;
        while (!held.IsCancellationRequested)
        {
            try
            {
                await EnsureLeaseInTurnAsync(held).ConfigureAwait(false);
                var delivered = await subscriber.PollAsync(
                    async (recorded, ct) =>
                    {
                        handling = recorded;
                        await HandleAsync(kernel, recorded, ct).ConfigureAwait(false);
                        handling = null;
                        wait.Done(recorded);
                        failures = 0;
                    },
                    cancellationToken: held).ConfigureAwait(false);
                if (delivered == 0)
                {
                    if (!deliverable)
                    {
                        await subscriber.WaitUntilDeliverableAsync(interval, held).ConfigureAwait(false);
                        deliverable = true;
                        continue;
                    }

                    caughtUp.TrySetResult();
                    await Task.Delay(interval, held).ConfigureAwait(false);
                }
            }
            catch (Exception e) when (!held.IsCancellationRequested)
            {
                // A background service that lets an exception out stops the host: log, back off, deliver the event again. What
                // the kernel itself says when the log cannot be read ("run the migration first") is ours and is logged in full;
                // as a copy, because a logger writes the exceptions inside one too. No channel was asked for anything then.
                failures++;
                LogFailed(logger, failures, EInvoiceCause.ForLog(e), handling is null && e is InvalidOperationException ? new InvalidOperationException(e.Message) : null);
                wait.Failed(handling, e);
                if (!toldHeldUp && !caughtUp.Task.IsCompleted)
                {
                    toldHeldUp = true;
                    LogRecoveryHeldUp(logger);
                }

                handling = null;
                await Task.Delay(RenderRetries.Backoff(interval, failures), held).ConfigureAwait(false);
            }
        }
    }

    private async Task HandleAsync(PostgresKernel kernel, RecordedEvent recorded, CancellationToken cancellationToken)
    {
        if (recorded.Event is not (EInvoiceSendRequested or EInvoiceChannelConnectRequested or EInvoiceChannelDisconnectRequested or NewDay.Modules.Sales.SalesInvoicePosted or NewDay.Modules.Sales.SalesCreditMemoPosted))
        {
            return;
        }

        if (await kernel.FindTenantAsync(recorded.CommandId, cancellationToken).ConfigureAwait(false) is not { } tenant)
        {
            // Every committed command has an audit record; without one the tenant is unknown.
            LogNoAudit(logger, recorded.ContractName, recorded.Stream.ToString(), recorded.CommandId);
            return;
        }

        // What cannot be sent now waits and the log goes on. Another failure is rethrown (the event is delivered again after
        // a pause) until the event's attempts are used up.
        Log(await Workers(kernel, tenant).Deliveries.HandleAsync(recorded, cancellationToken).ConfigureAwait(false));
    }

    /// <summary>What became of a document; with the codes of the errors when an automatic send was refused.</summary>
    private void Log(EInvoiceOutcome outcome)
    {
        if (outcome.Errors is not { Count: > 0 } errors)
        {
            LogOutcome(logger, outcome.Kind, outcome.DocumentType, outcome.DocumentNo);
        }
        else if (logger.IsEnabled(LogLevel.Information))
        {
            var codes = string.Join(", ", errors.Select(e => e.Code));
            LogRefused(logger, outcome.Kind, outcome.DocumentType, outcome.DocumentNo, codes);
        }
    }

    /// <summary>What became of a received message. Its id and what is wrong with it come from outside, so both are cleaned.</summary>
    private void LogMessage(EInvoiceOutcome outcome)
    {
        if (logger.IsEnabled(LogLevel.Information))
        {
            var messageId = EInvoiceCause.Part(outcome.MessageId);
            var error = outcome.Errors is { Count: > 0 } errors ? EInvoiceCause.Clean(errors[0].Message) : null;
            LogReceived(logger, outcome.Kind, messageId, error);
        }
    }

    /// <summary>
    /// A round through the waiting sends at the start and then a minute after the last one ended. The minute is the server's
    /// clock's (<see cref="TimeProvider"/>), which is looked at every second; a clock that was set back does not stop the rounds.
    /// In between, a short round tries the sends whose short wait for their PDF is over (<see cref="EInvoicePdfWaits"/>).
    /// <para>
    /// Once the log has delivered what it had at the start (<paramref name="caughtUp"/>), the pending send requests without a
    /// row get one again, and a round follows at once (spec e-invoice-channel-seams, decision 11a). So this happens each time the
    /// instance gets the lease. When the requests cannot be listed, or one could not be looked at
    /// (<see cref="EInvoiceRecovery.Complete"/>), they are looked for again after a wait that grows: 1, 2, 4 and 8 minutes and
    /// then every 15 (<see cref="EInvoiceDeliveries.Pause"/>). A failure is logged the first time, not at each look after it: a
    /// request that could not be looked at until it has been (<see cref="EInvoiceDeliveries"/>), a listing until it works again.
    /// </para>
    /// </summary>
    private async Task GoThroughWaitingAsync(PostgresKernel kernel, PostgresEInvoiceWaitStore waiting, TimeSpan interval, Task caughtUp, CancellationToken held)
    {
        var clock = ClockOf(services);
        var look = interval < TimeSpan.FromSeconds(1) ? interval : TimeSpan.FromSeconds(1);
        DateTimeOffset? last = null;
        var recovered = false;
        DateTimeOffset? notListed = null;
        var unfinished = 0;
        while (!held.IsCancellationRequested)
        {
            var recover = !recovered && caughtUp.IsCompleted
                && (notListed is not { } failed || (clock.GetUtcNow() - failed).Duration() >= EInvoiceDeliveries.Pause(unfinished));
            if (recover || last is not { } ended || (clock.GetUtcNow() - ended).Duration() >= RoundInterval)
            {
                await EnsureLeaseInTurnAsync(held).ConfigureAwait(false);
                if (recover)
                {
                    recovered = await RecoverAsync(kernel, waiting, held).ConfigureAwait(false);
                    unfinished = recovered ? 0 : unfinished + 1;
                    notListed = recovered ? null : clock.GetUtcNow();
                }

                await RoundAsync(kernel, waiting, held).ConfigureAwait(false);
                last = clock.GetUtcNow();
            }
            else if (_pdfWaits.AnyOver())
            {
                await EnsureLeaseInTurnAsync(held).ConfigureAwait(false);
                await PdfRoundAsync(kernel, held).ConfigureAwait(false);
            }

            await Task.Delay(look, held).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Gives every pending send request without a waiting row one again (spec e-invoice-channel-seams, decision 11a), in the
    /// tenants this instance serves (<see cref="TenancyGuard"/>), has worked for, or has waiting sends of. False when the requests
    /// of a tenant could not be listed, or one of them could not be looked at (<see cref="EInvoiceRecovery.Complete"/>). A failure
    /// to list them is logged the first time since that listing last worked (<see cref="_notListedLogged"/>).
    /// </summary>
    private async Task<bool> RecoverAsync(PostgresKernel kernel, PostgresEInvoiceWaitStore waiting, CancellationToken cancellationToken)
    {
        var tenants = new HashSet<TenantId>(_workers.Keys);
        try
        {
            tenants.UnionWith(await waiting.TenantsAsync(cancellationToken).ConfigureAwait(false));
            if (services.GetService<TenancyGuard>() is { } tenancy)
            {
                // None while the identity store holds more than one tenant outside Development and Testing (#449).
                tenants.UnionWith((await tenancy.TenantsToServeAsync("The e-invoicing send recovery", cancellationToken).ConfigureAwait(false)).Select(t => new TenantId(t)));
            }
        }
        catch (Exception e) when (!cancellationToken.IsCancellationRequested)
        {
            NotListed(null, e);
            return false;
        }

        _notListedLogged.Remove(null);
        var complete = true;
        foreach (var tenant in tenants)
        {
            try
            {
                var recovery = await Workers(kernel, tenant).Deliveries.RecoverAllAsync(cancellationToken).ConfigureAwait(false);
                _notListedLogged.Remove(tenant);
                foreach (var outcome in recovery.Outcomes)
                {
                    Log(outcome);
                }

                complete &= recovery.Complete;
            }
            catch (Exception e) when (!cancellationToken.IsCancellationRequested)
            {
                NotListed(tenant, e);
                complete = false;
            }
        }

        return complete;
    }

    /// <summary>Logs a listing of the recovery that failed, when it is the first failure since that listing last worked.</summary>
    /// <param name="tenant">The tenant whose requests could not be listed; null when the tenants could not be.</param>
    /// <param name="failure">The failure.</param>
    private void NotListed(TenantId? tenant, Exception failure)
    {
        if (_notListedLogged.Add(tenant))
        {
            LogRecoveryFailed(logger, tenant is { } one ? "tenant " + one.Value.ToString("D") : "any tenant", EInvoiceCause.ForLog(failure));
        }
    }

    /// <summary>
    /// One round for every tenant that has a waiting send. Like the event log, and unlike the poll, this is not held back by
    /// <see cref="TenancyGuard"/>: a row is there only for an event the subscriber was given (spec tenancy, #449).
    /// </summary>
    private async Task RoundAsync(PostgresKernel kernel, PostgresEInvoiceWaitStore waiting, CancellationToken cancellationToken)
    {
        IReadOnlyList<TenantId> tenants = [];
        try
        {
            tenants = await waiting.TenantsAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception e) when (!cancellationToken.IsCancellationRequested)
        {
            LogRoundFailed(logger, EInvoiceCause.ForLog(e));
        }

        foreach (var tenant in tenants)
        {
            try
            {
                foreach (var outcome in await Workers(kernel, tenant).Deliveries.RetryDueAsync(cancellationToken).ConfigureAwait(false))
                {
                    Log(outcome);
                }
            }
            catch (Exception e) when (!cancellationToken.IsCancellationRequested)
            {
                LogRoundFailed(logger, EInvoiceCause.ForLog(e));
            }
        }
    }

    /// <summary>
    /// A round through only the waiting sends whose short wait for their PDF is over, in the tenants that have one
    /// (<see cref="EInvoicePdfWaits"/>, spec e-invoice-channel-seams, decision 14a as changed on 23 Dec 2026). When it fails,
    /// the rows are tried by the next round.
    /// </summary>
    private async Task PdfRoundAsync(PostgresKernel kernel, CancellationToken cancellationToken)
    {
        foreach (var tenant in _pdfWaits.TenantsOver())
        {
            try
            {
                foreach (var outcome in await Workers(kernel, tenant).Deliveries.RetryPdfWaitsAsync(cancellationToken).ConfigureAwait(false))
                {
                    Log(outcome);
                }
            }
            catch (Exception e) when (!cancellationToken.IsCancellationRequested)
            {
                LogRoundFailed(logger, EInvoiceCause.ForLog(e));
            }
        }
    }

    private async Task PollLoopAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(_poll);
        try
        {
            do
            {
                try
                {
                    await PollAllAsync(stoppingToken).ConfigureAwait(false);
                }
                catch (Exception e) when (!stoppingToken.IsCancellationRequested)
                {
                    LogPollFailed(logger, "-", EInvoiceCause.ForLog(e));
                }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
        }
        catch (Exception) when (stoppingToken.IsCancellationRequested)
        {
            // Stopping. Whatever a call says when it is cancelled is its end; let out, the host would log it as it came.
        }
    }

    /// <summary>The receiver lists that are due, then every tenant's set-up companies: received e-invoices, then delivery statuses.</summary>
    private async Task PollAllAsync(CancellationToken cancellationToken)
    {
        var kernel = (PostgresKernel)services.GetRequiredService<IKernel>();
        // None while the identity store holds more than one tenant outside Development and Testing (#449).
        var tenants = await services.GetRequiredService<TenancyGuard>().TenantsToServeAsync("The e-invoicing poll", cancellationToken).ConfigureAwait(false);

        // Every setup, page by page to the end (spec N95): statuses of all, received e-invoices of those that receive.
        // An archived company is left out: the operator is not asked on its behalf (spec company-archive CA42), and it does
        // not count as using a channel (spec e-invoice-channel-seams, decision 8).
        var companies = new List<(TenantId Tenant, CompanyId Company, EInvoicingSetup Setup)>();
        foreach (var tenant in tenants.Select(t => new TenantId(t)))
        {
            var setups = await EInvoiceStates.SetupsAsync(kernel, tenant, cancellationToken).ConfigureAwait(false);
            var active = await CompanyArchive.LeaveArchivedOutAsync(kernel, tenant, setups, s => s.Company, cancellationToken).ConfigureAwait(false);
            companies.AddRange(active.Select(s => (tenant, s.Company, s.Setup)));
        }

        await SyncRegistersAsync(companies.Select(c => c.Setup.Channel).ToHashSet(StringComparer.Ordinal), cancellationToken).ConfigureAwait(false);

        foreach (var (tenant, company, setup) in companies)
        {
            var (outbound, inbound, _) = Workers(kernel, tenant);

            // A failed poll stops neither the company's refresh nor the other companies, nor the other way round (N119).
            try
            {
                foreach (var outcome in setup.Receive ? await inbound.PollAsync(company, cancellationToken).ConfigureAwait(false) : [])
                {
                    LogMessage(outcome);
                }
            }
            catch (Exception e) when (!cancellationToken.IsCancellationRequested)
            {
                LogPollFailed(logger, company.ToString(), EInvoiceCause.ForLog(e));
            }

            try
            {
                foreach (var outcome in await outbound.RefreshStatusesAsync(company, cancellationToken).ConfigureAwait(false))
                {
                    Log(outcome);
                }
            }
            catch (Exception e) when (!cancellationToken.IsCancellationRequested)
            {
                LogRefreshFailed(logger, company.ToString(), EInvoiceCause.ForLog(e));
            }
        }
    }

    /// <summary>
    /// Syncs the receiver list of every channel in use that has one and is due (spec e-invoice-channel-seams, decision 8). The
    /// list is the operator's and is kept once per server, so a channel is synced once, whoever uses it. A failure stops
    /// neither the other lists nor the polls.
    /// </summary>
    private async Task SyncRegistersAsync(HashSet<string> used, CancellationToken cancellationToken)
    {
        var configuration = services.GetService<IConfiguration>();
        var syncAt = EInvoicingServer.RegisterSyncAt(configuration);
        var sync = new EInvoiceRegisterSync(
            new PostgresEInvoiceReceiverStore(services.GetRequiredService<NpgsqlDataSource>()), ClockOf(services), EInvoicingServer.SmallestRegister(configuration))
        {
            Logger = logger,
        };
        foreach (var channel in services.GetServices<IEInvoiceChannel>().Where(c => c is IEInvoiceReceiverRegister && used.Contains(c.Code)))
        {
            try
            {
                switch (await sync.RunIfDueAsync(channel, syncAt, cancellationToken).ConfigureAwait(false))
                {
                    case { Kind: EInvoiceRegisterSyncKind.Completed } completed:
                        LogRegisterSynced(logger, channel.Code, channel.Environment, completed.Count);
                        break;
                    case { Error: { } error }:
                        LogRegisterNotSynced(logger, channel.Code, channel.Environment, error.Code, error.Message);
                        break;
                    default:
                        break; // not due, or another instance is at it
                }
            }
            catch (Exception e) when (!cancellationToken.IsCancellationRequested)
            {
                LogRegisterSyncFailed(logger, channel.Code, channel.Environment, EInvoiceCause.ForLog(e));
            }
        }
    }

    private (EInvoiceOutboundWorker Outbound, EInvoiceInboundWorker Inbound, EInvoiceDeliveries Deliveries) Workers(PostgresKernel kernel, TenantId tenant) =>
        _workers.GetOrAdd(tenant, t =>
        {
            var installed = services.GetRequiredService<InstalledEInvoiceProviders>();
            var channels = services.GetServices<IEInvoiceChannel>().ToArray();
            var content = services.GetRequiredService<ContentStore>();
            var dataSource = services.GetRequiredService<NpgsqlDataSource>();
            var clock = ClockOf(services);

            var leases = new PostgresEInvoicePollLeases(dataSource);

            // PDFs are attached when something renders them; without a renderer a send never waits for one. Statuses are
            // refreshed under a lease, at most once per company per half poll interval across every instance (N121).
            var options = new EInvoiceWorkerOptions(
                AttachPdf: installed.Documents && services.GetService<IPdfRenderer>() is not null,
                Time: clock,
                StatusRefreshInterval: EInvoicingServer.StatusRefreshInterval(_poll),
                Logger: logger,
                StartedAt: _startedAt);
            var maxAttempts = services.GetService<IConfiguration>()?.GetValue<int?>(EInvoicingServer.MaxAttemptsKey) ?? options.MaxAttempts;
            var outbound = new EInvoiceOutboundWorker(
                kernel, kernel, content, installed.Providers, channels, t, options, leases, _holder, new PostgresEInvoiceReceiverStore(dataSource), _pause)
            {
                BeforeCall = EnsureLeaseAsync,
            };
            return (
                outbound,
                new EInvoiceInboundWorker(kernel, kernel, content, installed.Providers, channels, t, clock, leases, _holder),
                new EInvoiceDeliveries(outbound, kernel, t, new PostgresEInvoiceWaitStore(dataSource), new EInvoiceRetries(Math.Max(1, maxAttempts)), clock)
                {
                    Turn = _turn,
                    PdfWaits = _pdfWaits,
                });
        });

    private static TimeProvider ClockOf(IServiceProvider services) => services.GetService<TimeProvider>() ?? TimeProvider.System;

    // No method but LogFailed takes an exception, and that one never what a channel threw.
    [LoggerMessage(EventId = 4901, Level = LogLevel.Information, Message = "E-invoicing: {Kind} {DocumentType} {DocumentNo}")]
    private static partial void LogOutcome(ILogger logger, EInvoiceOutcomeKind kind, string? documentType, string? documentNo);

    [LoggerMessage(EventId = 4902, Level = LogLevel.Error, Message = "E-invoicing: sending failed ({Failures} in a row); the event is delivered again after a pause: {Cause}")]
    private static partial void LogFailed(ILogger logger, int failures, string cause, Exception? own);

    [LoggerMessage(EventId = 4903, Level = LogLevel.Warning, Message = "E-invoicing: no channel is configured, so e-invoices are not received, send requests are recorded as failed and automatic sends as refused")]
    private static partial void LogNoChannel(ILogger logger);

    [LoggerMessage(EventId = 4904, Level = LogLevel.Information, Message = "E-invoicing: received {Kind} {MessageId} {Error}")]
    private static partial void LogReceived(ILogger logger, EInvoiceOutcomeKind kind, string? messageId, string? error);

    [LoggerMessage(EventId = 4905, Level = LogLevel.Error, Message = "E-invoicing: polling {Company} failed; it is tried again on the next tick: {Cause}")]
    private static partial void LogPollFailed(ILogger logger, string company, string cause);

    [LoggerMessage(EventId = 4906, Level = LogLevel.Error, Message = "E-invoicing: refreshing delivery statuses of {Company} failed; they are asked again on the next tick: {Cause}")]
    private static partial void LogRefreshFailed(ILogger logger, string company, string cause);

    // 4907 to 4911, 4916 and 4917 are EInvoiceWorkerLog's.
    [LoggerMessage(EventId = 4912, Level = LogLevel.Error, Message = "E-invoicing: going through the sends that wait failed; it is tried again in a minute: {Cause}")]
    private static partial void LogRoundFailed(ILogger logger, string cause);

    [LoggerMessage(EventId = 4913, Level = LogLevel.Information, Message = "E-invoicing: the receiver list of {Channel} ({Environment}) was read, {Count} receivers")]
    private static partial void LogRegisterSynced(ILogger logger, string channel, string environment, int count);

    [LoggerMessage(EventId = 4914, Level = LogLevel.Warning, Message = "E-invoicing: the receiver list of {Channel} ({Environment}) was not taken over ({Code}): {Error}")]
    private static partial void LogRegisterNotSynced(ILogger logger, string channel, string environment, string code, string error);

    [LoggerMessage(EventId = 4915, Level = LogLevel.Error, Message = "E-invoicing: the sync of the receiver list of {Channel} ({Environment}) could not be recorded; it is tried again on the next tick: {Cause}")]
    private static partial void LogRegisterSyncFailed(ILogger logger, string channel, string environment, string cause);

    [LoggerMessage(EventId = 4918, Level = LogLevel.Warning, Message = "E-invoicing: this instance has no lease to send; it sends nothing until it has one: {Cause}")]
    private static partial void LogLeaseMissing(ILogger logger, string cause);

    [LoggerMessage(EventId = 4919, Level = LogLevel.Information, Message = "E-invoicing: {Kind} {DocumentType} {DocumentNo}: {Codes}")]
    private static partial void LogRefused(ILogger logger, EInvoiceOutcomeKind kind, string? documentType, string? documentNo, string codes);

    // 4920 and 4921 are EInvoiceWorkerLog's.
    [LoggerMessage(EventId = 4922, Level = LogLevel.Error, Message = "E-invoicing: the send requests without a waiting row could not be looked for in {Scope}; they are looked for again after 1, 2, 4 and 8 minutes and then every 15, and this is not logged again until they can be listed: {Cause}")]
    private static partial void LogRecoveryFailed(ILogger logger, string scope, string cause);

    [LoggerMessage(EventId = 4923, Level = LogLevel.Warning, Message = "E-invoicing: the event log is held up at a point it cannot get past. Until it gets past it, nothing later in the log is sent, and the send requests without a waiting row are not looked for")]
    private static partial void LogRecoveryHeldUp(ILogger logger);

    // 4924 is EInvoiceWorkerLog's.
    [LoggerMessage(EventId = 4925, Level = LogLevel.Warning, Message = "E-invoicing: no audit record for {ContractName} in {Stream} (command {CommandId}); its tenant is unknown, so it is not sent")]
    private static partial void LogNoAudit(ILogger logger, string contractName, string stream, Guid commandId);
}
