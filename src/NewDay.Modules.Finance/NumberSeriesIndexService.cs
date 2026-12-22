using System.Collections.Concurrent;
using System.Globalization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NewDay.Host;
using NewDay.Host.Identity;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using Npgsql;

namespace NewDay.Modules.Finance;

/// <summary>
/// Builds every company's <c>number-series.prefixes/{company}</c> record once (docs/specs/reservation-due-date-numbering-rules.md
/// Model §3, "Building it once"; #549): at start-up, for every company of every tenant served whose record is absent or not
/// indexed, and right after <c>company.create</c> commits, it runs <c>number-series.index-prefixes</c> as the system with the
/// codes of the company's definition streams. It follows <c>company.created</c> and <c>number-series.defined</c> through the
/// event subscriber <c>number-series.index</c>, one instance at a time under the lease of the same name. The command is
/// idempotent and its id derives from tenant, company and the record's version, so a repeat is a duplicate.
/// When the lease is lost, it stops before the next command and starts again, with the pass over the companies, once the lease
/// is held again (#906). A company that fails each time never holds up another: the pass and the log go on without it, and the
/// next pass tries it again (#964).
/// </summary>
internal sealed partial class NumberSeriesIndexService(IServiceProvider services, ILogger<NumberSeriesIndexService> logger) : BackgroundService
{
    /// <summary>The subscriber's and the lease's name.</summary>
    public const string SubscriberName = "number-series.index";

    /// <summary>Configuration key of the wait between empty polls (a <see cref="TimeSpan"/>; default 500 ms).</summary>
    public const string PollIntervalKey = "NumberSeries:IndexPollInterval";

    /// <summary>The system actor that runs the index.</summary>
    public static Actor Actor { get; } = new("number-series.index", ActorKind.System);

    /// <summary>
    /// Attempts per event, and per company in a pass, at a failure that does not pass by itself. After them the company is left to
    /// the next pass, at the next start or under the next lease.
    /// </summary>
    private const int Attempts = 3;

    /// <summary>Rounds of a pass that the database ends, while it may still be starting. They are no attempt of a company.</summary>
    private const int StartupAttempts = 5;

    private const int PageSize = 500;

    private static readonly TimeSpan DefaultPollInterval = TimeSpan.FromMilliseconds(500);

    private readonly ConcurrentDictionary<(StreamId Stream, long Version), int> _failures = new();

    /// <summary>The lease this instance works under.</summary>
    private volatile SubscriberLease? _lease;

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (services.GetService<IKernel>() is not PostgresKernel kernel)
        {
            return;
        }

        var dataSource = services.GetRequiredService<NpgsqlDataSource>();
        var interval = services.GetService<IConfiguration>()?.GetValue<TimeSpan?>(PollIntervalKey) ?? DefaultPollInterval;

        // The kernel's subscriber waits on the kernel's start check: with Database:MigrateOnStartup off it never creates
        // the schema, and its polls fail (logged, backed off) until the migration job has run (#643).
        var subscriber = kernel.Subscriber(SubscriberName);
        await SubscriberLease.RunWhileHeldAsync(
            dataSource,
            SubscriberName,
            interval,
            async (lease, held) =>
            {
                _lease = lease;
                await PassAsync(kernel, held).ConfigureAwait(false);
                await lease.FollowAsync(subscriber, (recorded, ct) => HandleAsync(kernel, recorded, ct), interval, Failed, held).ConfigureAwait(false);
            },
            failure => SubscriberLease.LogInterrupted(logger, SubscriberName, failure),
            stoppingToken).ConfigureAwait(false);

        TimeSpan Failed(int failures, Exception e)
        {
            LogFailed(logger, failures, e);
            return TimeSpan.FromTicks(Math.Min(interval.Ticks * Math.Clamp(failures, 1, 120), TimeSpan.FromMinutes(1).Ticks));
        }
    }

    /// <summary>Throws when another instance may be indexing by now.</summary>
    private Task EnsureLeaseAsync(CancellationToken cancellationToken) =>
        (_lease ?? throw new InvalidOperationException("The number series index works only under its lease.")).EnsureHeldAsync(cancellationToken);

    /// <summary>
    /// Every company of every tenant served, each time the lease is taken: at start-up, retrying while the database starts, and
    /// after a lease that was lost. A company that is indexed costs one read. One that fails does not keep the others waiting: the
    /// round goes on, and the next one tries it again.
    /// </summary>
    private async Task PassAsync(PostgresKernel kernel, CancellationToken held)
    {
        if (services.GetService<TenancyGuard>() is not { } tenancy)
        {
            return;
        }

        var failures = new Dictionary<(Guid Tenant, CompanyId Company), int>();
        var ends = 0;
        for (var round = 1; ; round++)
        {
            Exception? ended = null, again = null;
            try
            {
                await EnsureLeaseAsync(held).ConfigureAwait(false);

                // None while the identity store holds more than one tenant outside Development and Testing (#449).
                foreach (var tenant in await tenancy.TenantsToServeAsync("The number series index", held).ConfigureAwait(false))
                {
                    foreach (var company in await CompaniesAsync(kernel, new TenantId(tenant), held).ConfigureAwait(false))
                    {
                        var failed = failures.GetValueOrDefault((tenant, company));
                        if (failed >= Attempts)
                        {
                            continue;
                        }

                        try
                        {
                            await EnsureIndexedAsync(kernel, new TenantId(tenant), company, held).ConfigureAwait(false);
                        }
                        catch (Exception e) when (!held.IsCancellationRequested && !SubscriberFailures.Passes(e))
                        {
                            failures[(tenant, company)] = ++failed;
                            if (failed < Attempts)
                            {
                                again = e;
                            }
                            else
                            {
                                // The subscriber still indexes it when its next series is defined; the next pass tries again.
                                LogNotIndexed(logger, company.Value, e);
                            }
                        }
                    }
                }
            }
            catch (Exception e) when (!held.IsCancellationRequested)
            {
                ended = e;
            }

            if ((ended ?? again) is not { } failure)
            {
                return;
            }

            if (ended is not null && ++ends >= StartupAttempts)
            {
                LogStartupFailed(logger, ended);
                return;
            }

            LogRetry(logger, round, failure);
            await Task.Delay(TimeSpan.FromSeconds(2 * round), held).ConfigureAwait(false);
        }
    }

    private async Task HandleAsync(PostgresKernel kernel, RecordedEvent recorded, CancellationToken cancellationToken)
    {
        CompanyId company;
        switch (recorded.Event)
        {
            case CompanyCreated created:
                company = new CompanyId(created.CompanyId);
                break;
            case NumberSeriesDefined:
                company = NumberSeries.ParseDefinition(recorded.Stream).Company;
                break;
            default:
                return;
        }

        try
        {
            var audit = await kernel.FindAuditAsync(default, [recorded.CommandId], cancellationToken).ConfigureAwait(false);
            if (audit.Count == 0)
            {
                LogNoAudit(logger, recorded.ContractName, recorded.Stream.ToString(), recorded.CommandId);
                return;
            }

            await EnsureIndexedAsync(kernel, audit[0].Tenant, company, cancellationToken).ConfigureAwait(false);
            _failures.TryRemove((recorded.Stream, recorded.Version), out _);
        }
        catch (Exception e) when (!(e is OperationCanceledException && cancellationToken.IsCancellationRequested))
        {
            // A failure that passes is delivered again until it succeeds: skipping it would leave the company unindexed until the
            // next pass. Any other failure must not hold the subscriber: deliver it again a few times, then skip it.
            if (SubscriberFailures.Passes(e))
            {
                throw;
            }

            var failures = _failures.AddOrUpdate((recorded.Stream, recorded.Version), 1, (_, n) => n + 1);
            if (failures < Attempts)
            {
                throw;
            }

            _failures.TryRemove((recorded.Stream, recorded.Version), out _);
            LogSkipped(logger, company.Value, recorded.ContractName, recorded.Position, e);
        }
    }

    /// <summary>Runs <c>number-series.index-prefixes</c> for the company unless its record is indexed.</summary>
    private async Task EnsureIndexedAsync(PostgresKernel kernel, TenantId tenant, CompanyId company, CancellationToken cancellationToken)
    {
        var row = await kernel.GetStateAsync(tenant, Numbering.Prefixes(company), cancellationToken).ConfigureAwait(false);
        if (row?.State is NumberSeriesPrefixesState { Indexed: true })
        {
            return;
        }

        var codes = await CodesAsync(kernel, tenant, company, cancellationToken).ConfigureAwait(false);

        // The record's version identifies what the index sees: every definition since the record exists writes it.
        var id = DerivedIds.For(
            tenant,
            "number-series.index-prefixes",
            company.ToString(),
            row is null ? "absent" : row.Version.ToString(CultureInfo.InvariantCulture));
        var context = new CommandContext(tenant, company, Actor);
        await EnsureLeaseAsync(cancellationToken).ConfigureAwait(false);
        var result = await kernel.ExecuteAsync(context, new IndexNumberSeriesPrefixes(id, codes), cancellationToken).ConfigureAwait(false);
        TransientResultException.ThrowIfTransient(result); // delivered again, as a conflict is (period-close decision 18)
        if (!result.Succeeded)
        {
            var error = result.Errors.Count > 0 ? result.Errors[0] : null;
            LogRefused(logger, company.Value, error?.Code ?? "?", error?.Message ?? "");
        }
    }

    /// <summary>The codes of the company's definition streams (<c>number-series.definition/{company}:{code}</c>).</summary>
    private static async Task<IReadOnlyList<string>> CodesAsync(PostgresKernel kernel, TenantId tenant, CompanyId company, CancellationToken cancellationToken)
    {
        var codes = new List<string>();
        var prefix = company + ":";
        string? after = null;
        while (true)
        {
            var page = await kernel.ListStatesAsync(tenant, NumberSeries.DefinitionCategory, prefix, after, PageSize, cancellationToken).ConfigureAwait(false);
            codes.AddRange(page.Select(r => r.Stream.Key[prefix.Length..]));
            if (page.Count < PageSize)
            {
                return codes;
            }

            after = page[^1].Stream.Key;
        }
    }

    /// <summary>The companies of the tenant (<see cref="FinanceStreams.CompanyCategory"/>, keyed by the company id).</summary>
    private static async Task<IReadOnlyList<CompanyId>> CompaniesAsync(PostgresKernel kernel, TenantId tenant, CancellationToken cancellationToken)
    {
        var companies = new List<CompanyId>();
        string? after = null;
        while (true)
        {
            var page = await kernel.ListStatesAsync(tenant, FinanceStreams.CompanyCategory, string.Empty, after, PageSize, cancellationToken).ConfigureAwait(false);
            foreach (var row in page)
            {
                if (Guid.TryParse(row.Stream.Key, CultureInfo.InvariantCulture, out var id))
                {
                    companies.Add(new CompanyId(id));
                }
            }

            if (page.Count < PageSize)
            {
                return companies;
            }

            after = page[^1].Stream.Key;
        }
    }

    [LoggerMessage(EventId = 2621, Level = LogLevel.Warning, Message = "Number series index: the start-up pass failed (attempt {Attempt}); trying again shortly")]
    private static partial void LogRetry(ILogger logger, int attempt, Exception exception);

    [LoggerMessage(EventId = 2622, Level = LogLevel.Error, Message = "Number series index: the start-up pass failed; a company is indexed when its next series is defined, and the next start tries again")]
    private static partial void LogStartupFailed(ILogger logger, Exception exception);

    [LoggerMessage(EventId = 2623, Level = LogLevel.Error, Message = "Number series index: the subscriber failed ({Failures} in a row); the event is delivered again after a pause")]
    private static partial void LogFailed(ILogger logger, int failures, Exception exception);

    [LoggerMessage(EventId = 2624, Level = LogLevel.Error, Message = "Number series index: indexing company {Company} after {ContractName} at log position {Position} failed; the event is skipped and the next start tries again")]
    private static partial void LogSkipped(ILogger logger, Guid company, string contractName, long position, Exception exception);

    [LoggerMessage(EventId = 2625, Level = LogLevel.Warning, Message = "Number series index: number-series.index-prefixes for company {Company} was refused {Code} ({Message})")]
    private static partial void LogRefused(ILogger logger, Guid company, string code, string message);

    [LoggerMessage(EventId = 2627, Level = LogLevel.Error, Message = "Number series index: company {Company} could not be indexed in the pass over all companies; it is indexed when its next series is defined, and the next start tries again")]
    private static partial void LogNotIndexed(ILogger logger, Guid company, Exception exception);

    [LoggerMessage(EventId = 2626, Level = LogLevel.Warning, Message = "Number series index: no audit record for {ContractName} in {Stream} (command {CommandId}); its tenant is unknown, so it is not indexed")]
    private static partial void LogNoAudit(ILogger logger, string contractName, string stream, Guid commandId);
}
