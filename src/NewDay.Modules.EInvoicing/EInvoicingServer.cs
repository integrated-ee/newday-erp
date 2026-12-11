using System.Collections.Concurrent;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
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
/// spec docs/specs/platform-hooks-invites.md): with a database, a hosted service runs the outbound worker as a subscriber of the event log (send requests, auto-send) and,
/// every <see cref="PollIntervalKey"/>, polls each set-up company's channel and refreshes delivery statuses. Polls and
/// refreshes each take a lease of their own kind in the database (<see cref="PostgresEInvoicePollLeases"/>), so one
/// instance polls or refreshes a company at a time and the operator's limits hold across instances (#290, #307). The I/O of a
/// channel (<see cref="IEInvoiceChannel"/>) is registered by the composition root, so the host never names a country.
/// </summary>
public static class EInvoicingServer
{
    /// <summary>Configuration key of the time between polls of the channels (a <see cref="TimeSpan"/>; default 10 minutes, open question 19).</summary>
    public const string PollIntervalKey = "EInvoicing:PollInterval";

    /// <summary>Configuration key of the subscriber's wait between empty polls of the event log (default 2 s).</summary>
    public const string SubscriberIntervalKey = "EInvoicing:SubscriberInterval";

    /// <summary>Configuration key of the deliveries of one send request before it is recorded as failed (default 5).</summary>
    public const string MaxAttemptsKey = "EInvoicing:MaxAttempts";

    /// <summary>
    /// The delivery-status refresh interval the hosted worker uses for a poll interval (spec N121, open question 46): half
    /// the poll interval, never under <see cref="EInvoiceWorkerOptions.DefaultStatusRefreshInterval"/> (2 minutes, the
    /// operator's limit), so a company reached later in one cycle than in the next is not skipped for a cycle.
    /// </summary>
    /// <param name="pollInterval">The time between polls (<see cref="PollIntervalKey"/>).</param>
    public static TimeSpan StatusRefreshInterval(TimeSpan pollInterval) =>
        pollInterval / 2 < EInvoiceWorkerOptions.DefaultStatusRefreshInterval ? EInvoiceWorkerOptions.DefaultStatusRefreshInterval : pollInterval / 2;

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

        services.AddSingleton(new InstalledEInvoiceProviders(EInvoiceProviders.Of(modules), modules.Any(m => m.Name == DocumentsModule.ModuleName)));

        // The lease table is the host's (open question 37): a deployment creates it beforehand (NewDayDatabase.MigrateAsync);
        // locally it is created while the host starts, with the other migrations and before the worker (N103).
        if (NewDayHost.MigratesOnStartup(context.Configuration))
        {
            services.AddHostedService<EInvoicePollLeaseTableStartup>();
        }

        services.AddHostedService<EInvoicingWorker>();

        // E-invoices that come to the inbox (mail, upload) are handed on to e-invoice.receive (spec inbox-hand-on §1).
        if (modules.Any(m => m.Name == InboxModule.ModuleName))
        {
            InboxHandOnService.Add(services, InboxSubscriberName, InboundKinds.EInvoice, EInvoiceInboxWorker.Actor, EInvoiceInboxWorker.ReceiveCommand, (sp, kernel, tenant) =>
                new EInvoiceInboxWorker(kernel, kernel, sp.GetRequiredService<ContentStore>(), sp.GetRequiredService<InstalledEInvoiceProviders>().Providers, tenant).HandleAsync);
        }
    }

    /// <summary>The name of the subscriber that hands inbox e-invoices on; its position in the event log is kept under it.</summary>
    public const string InboxSubscriberName = "e-invoicing.inbox";
}

/// <summary>Creates the poll lease table while the host starts (<c>Database:MigrateOnStartup</c> on, spec N103).</summary>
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
/// The hosted e-invoicing worker. One instance sends at a time (a subscriber lease, like the render worker). Every failure
/// of an event is counted (<see cref="EInvoiceRetries"/>): after <see cref="EInvoicingServer.MaxAttemptsKey"/> deliveries
/// (30 while the PDF is still being rendered) a send request is recorded as failed and a posting is not sent
/// automatically, so one poison event never blocks the event log.
/// </summary>
internal sealed partial class EInvoicingWorker(IServiceProvider services, ILogger<EInvoicingWorker> logger) : BackgroundService
{
    /// <summary>The subscriber's name: its position in the event log is kept under it.</summary>
    public const string SubscriberName = "e-invoicing.send";

    /// <summary>
    /// How many deliveries a send request waits for its document's PDF; then the attempt is recorded as failed with
    /// <c>e-invoice.channel-rejected</c> ("the PDF was not rendered in time") and a person can send again.
    /// </summary>
    private const int PdfAttempts = 30;

    private readonly ConcurrentDictionary<TenantId, (EInvoiceOutboundWorker Outbound, EInvoiceInboundWorker Inbound)> _workers = new();

    /// <summary>This instance's name in the poll leases (for diagnostics).</summary>
    private readonly string _holder = $"{Environment.MachineName}:{Environment.ProcessId}:{Guid.NewGuid():N}";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (services.GetService<IKernel>() is not PostgresKernel)
        {
            return;
        }

        // Without a channel connection the send loop still runs: a send request is recorded as failed
        // (e-invoice.channel-unavailable), never left pending. Only polling needs a channel.
        if (!services.GetServices<IEInvoiceChannel>().Any())
        {
            LogNoChannel(logger);
            await SendLoopAsync(stoppingToken).ConfigureAwait(false);
            return;
        }

        await Task.WhenAll(SendLoopAsync(stoppingToken), PollLoopAsync(stoppingToken)).ConfigureAwait(false);
    }

    private async Task SendLoopAsync(CancellationToken stoppingToken)
    {
        var kernel = (PostgresKernel)services.GetRequiredService<IKernel>();
        var configuration = services.GetService<IConfiguration>();
        var dataSource = services.GetRequiredService<NpgsqlDataSource>();
        var subscriber = kernel.Subscriber(SubscriberName);
        var interval = configuration?.GetValue<TimeSpan?>(EInvoicingServer.SubscriberIntervalKey) ?? TimeSpan.FromSeconds(2);
        var retries = new EInvoiceRetries(Math.Max(1, configuration?.GetValue<int?>(EInvoicingServer.MaxAttemptsKey) ?? new EInvoiceWorkerOptions().MaxAttempts), PdfAttempts);
        try
        {
            await using var lease = await SubscriberLease.AcquireAsync(dataSource, SubscriberName, interval, stoppingToken).ConfigureAwait(false);
            var failures = 0;
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    await subscriber.RunAsync(
                        async (recorded, ct) =>
                        {
                            await HandleAsync(kernel, recorded, retries, ct).ConfigureAwait(false);
                            failures = 0;
                        },
                        interval,
                        stoppingToken).ConfigureAwait(false);
                }
                catch (Exception e) when (!stoppingToken.IsCancellationRequested)
                {
                    // A background service that lets an exception out stops the host: log, back off, deliver the event again.
                    failures++;
                    LogFailed(logger, failures, e);
                    await Task.Delay(RenderRetries.Backoff(interval, failures), stoppingToken).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Stopping.
        }
    }

    private async Task HandleAsync(PostgresKernel kernel, RecordedEvent recorded, EInvoiceRetries retries, CancellationToken cancellationToken)
    {
        if (recorded.Event is not (EInvoiceSendRequested or NewDay.Modules.Sales.SalesInvoicePosted or NewDay.Modules.Sales.SalesCreditMemoPosted))
        {
            return;
        }

        var audit = await kernel.FindAuditAsync(default, [recorded.CommandId], cancellationToken).ConfigureAwait(false);
        if (audit.Count == 0)
        {
            return; // every committed command has an audit record; without one the tenant is unknown
        }

        var (outbound, _) = Workers(kernel, audit[0].Tenant);

        // A failure is rethrown (the event is delivered again after a pause) until the event's attempts are used up.
        var outcome = await retries.HandleAsync(outbound, recorded, cancellationToken).ConfigureAwait(false);
        LogOutcome(logger, outcome.Kind, outcome.DocumentType, outcome.DocumentNo);
    }

    private async Task PollLoopAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(PollInterval());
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
                    LogPollFailed(logger, "-", e);
                }
            }
            while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            // Stopping.
        }
    }

    /// <summary>Every tenant's set-up companies: received e-invoices, then delivery statuses.</summary>
    private async Task PollAllAsync(CancellationToken cancellationToken)
    {
        var kernel = (PostgresKernel)services.GetRequiredService<IKernel>();
        // None while the identity store holds more than one tenant outside Development and Testing (#449).
        var tenants = await services.GetRequiredService<TenancyGuard>().TenantsToServeAsync("The e-invoicing poll", cancellationToken).ConfigureAwait(false);

        foreach (var tenant in tenants.Select(t => new TenantId(t)))
        {
            var (outbound, inbound) = Workers(kernel, tenant);

            // Every setup, page by page to the end (spec N95): statuses of all, received e-invoices of those that receive.
            // An archived company is left out: the operator is not asked on its behalf (spec company-archive CA42).
            var setups = await EInvoiceInboundWorker.SetupsAsync(kernel, tenant, cancellationToken).ConfigureAwait(false);
            foreach (var (company, receive) in await CompanyArchive.LeaveArchivedOutAsync(kernel, tenant, setups, s => s.Company, cancellationToken).ConfigureAwait(false))
            {
                // A failed poll stops neither the company's refresh nor the other companies, nor the other way round (N119).
                try
                {
                    foreach (var outcome in receive ? await inbound.PollAsync(company, cancellationToken).ConfigureAwait(false) : [])
                    {
                        LogReceived(logger, outcome.Kind, outcome.MessageId, outcome.Errors is { Count: > 0 } errors ? errors[0].Message : null);
                    }
                }
                catch (Exception e) when (!cancellationToken.IsCancellationRequested)
                {
                    LogPollFailed(logger, company.ToString(), e);
                }

                try
                {
                    foreach (var outcome in await outbound.RefreshStatusesAsync(company, cancellationToken).ConfigureAwait(false))
                    {
                        LogOutcome(logger, outcome.Kind, outcome.DocumentType, outcome.DocumentNo);
                    }
                }
                catch (Exception e) when (!cancellationToken.IsCancellationRequested)
                {
                    LogRefreshFailed(logger, company.ToString(), e);
                }
            }
        }
    }

    private (EInvoiceOutboundWorker Outbound, EInvoiceInboundWorker Inbound) Workers(PostgresKernel kernel, TenantId tenant) =>
        _workers.GetOrAdd(tenant, t =>
        {
            var installed = services.GetRequiredService<InstalledEInvoiceProviders>();
            var channels = services.GetServices<IEInvoiceChannel>().ToArray();
            var content = services.GetRequiredService<ContentStore>();

            var leases = new PostgresEInvoicePollLeases(services.GetRequiredService<NpgsqlDataSource>());

            // PDFs are attached when something renders them; without a renderer a send never waits for one. Statuses are
            // refreshed under a lease, at most once per company per half poll interval across every instance (N121).
            var options = new EInvoiceWorkerOptions(
                AttachPdf: installed.Documents && services.GetService<IPdfRenderer>() is not null,
                StatusRefreshInterval: EInvoicingServer.StatusRefreshInterval(PollInterval()),
                Logger: logger);
            return (
                new EInvoiceOutboundWorker(kernel, kernel, content, installed.Providers, channels, t, options, leases, _holder),
                new EInvoiceInboundWorker(kernel, kernel, content, installed.Providers, channels, t, services.GetService<TimeProvider>(), leases, _holder));
        });

    /// <summary>The time between polls: <see cref="EInvoicingServer.PollIntervalKey"/>, never under the operator's limit.</summary>
    private TimeSpan PollInterval()
    {
        var interval = services.GetService<IConfiguration>()?.GetValue<TimeSpan?>(EInvoicingServer.PollIntervalKey) ?? TimeSpan.FromMinutes(10);
        return interval < EInvoiceInboundWorker.MinimumPollInterval ? EInvoiceInboundWorker.MinimumPollInterval : interval;
    }

    [LoggerMessage(EventId = 4901, Level = LogLevel.Information, Message = "E-invoicing: {Kind} {DocumentType} {DocumentNo}")]
    private static partial void LogOutcome(ILogger logger, EInvoiceOutcomeKind kind, string? documentType, string? documentNo);

    [LoggerMessage(EventId = 4902, Level = LogLevel.Error, Message = "E-invoicing: sending failed ({Failures} in a row); the event is delivered again after a pause")]
    private static partial void LogFailed(ILogger logger, int failures, Exception exception);

    [LoggerMessage(EventId = 4903, Level = LogLevel.Warning, Message = "E-invoicing: no channel is configured, so e-invoices are not received and send requests are recorded as failed")]
    private static partial void LogNoChannel(ILogger logger);

    [LoggerMessage(EventId = 4904, Level = LogLevel.Information, Message = "E-invoicing: received {Kind} {MessageId} {Error}")]
    private static partial void LogReceived(ILogger logger, EInvoiceOutcomeKind kind, string? messageId, string? error);

    [LoggerMessage(EventId = 4905, Level = LogLevel.Error, Message = "E-invoicing: polling {Company} failed; it is tried again on the next tick")]
    private static partial void LogPollFailed(ILogger logger, string company, Exception exception);

    [LoggerMessage(EventId = 4906, Level = LogLevel.Error, Message = "E-invoicing: refreshing delivery statuses of {Company} failed; they are asked again on the next tick")]
    private static partial void LogRefreshFailed(ILogger logger, string company, Exception exception);
}
