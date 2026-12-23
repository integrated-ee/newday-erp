using System.Collections.Concurrent;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NewDay.Host;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using Npgsql;

namespace NewDay.Modules.Documents.Inbox;

/// <summary>
/// Runs one hand-on worker as a subscriber of the event log (spec docs/specs/slice-4/inbox-hand-on.md "How it fits
/// together", §4): every committed <c>inbox.item-received</c> and <c>inbox.item-reopened</c> is delivered, at least once,
/// to the worker of its tenant, one at a time in commit order. A new subscriber starts at the beginning of the log, so
/// items received before it existed and still new are handed on too (open question 9). One instance per name runs at a
/// time (a subscriber lease). A failure that is not a refusal is retried on the same event, waiting
/// <see cref="Backoff"/> between attempts; after <see cref="MaxAttempts"/> failed attempts the subscriber records
/// <c>inbox.hand-on-failed</c> on the item as the worker's actor and moves on (IN94, IN95). When the lease is lost, it
/// issues no further command until it holds the lease again (#906). While the database is away or too busy it does not move
/// on: the failure could not be recorded, and an item must not be left new without a sign.
/// </summary>
public sealed partial class InboxHandOnService : BackgroundService
{
    /// <summary>Configuration key of the subscriber's wait between empty polls of the event log (default 2 s).</summary>
    public const string IntervalKey = "Inbox:HandOnInterval";

    /// <summary>Failed attempts on one event before the subscriber records the hand-on as failed and moves on (spec IN95).</summary>
    public const int MaxAttempts = 10;

    /// <summary>
    /// Configuration key of the wait after the first failed attempt on an event (default 2 s); it doubles after each
    /// further failure, up to <see cref="MaxBackoff"/> (spec inbox-hand-on §4).
    /// </summary>
    public const string RetryDelayKey = "Inbox:HandOnRetryDelay";

    /// <summary>The longest wait between two attempts on one event (spec inbox-hand-on §4).</summary>
    public static readonly TimeSpan MaxBackoff = TimeSpan.FromMinutes(5);

    private readonly IServiceProvider _services;
    private readonly ILogger _logger;
    private readonly string _name;
    private readonly string _kind;
    private readonly Actor _actor;
    private readonly string _target;
    private readonly TimeSpan _poll;
    private readonly TimeSpan _retryDelay;
    private readonly Func<IServiceProvider, PostgresKernel, TenantId, Func<CancellationToken, Task>, Func<RecordedEvent, CancellationToken, Task<InboxHandOnOutcome>>> _create;
    private readonly ConcurrentDictionary<TenantId, Func<RecordedEvent, CancellationToken, Task<InboxHandOnOutcome>>> _workers = new();
    private readonly ConcurrentDictionary<(StreamId Stream, long Version), int> _failures = new();

    /// <summary>The lease this instance works under; the workers are made once and ask about whichever it is.</summary>
    private volatile SubscriberLease? _lease;

    private InboxHandOnService(
        IServiceProvider services,
        string name,
        string kind,
        Actor actor,
        string target,
        Func<IServiceProvider, PostgresKernel, TenantId, Func<CancellationToken, Task>, Func<RecordedEvent, CancellationToken, Task<InboxHandOnOutcome>>> create)
    {
        _services = services;
        _logger = services.GetRequiredService<ILoggerFactory>().CreateLogger<InboxHandOnService>();
        _name = name;
        _kind = kind;
        _actor = actor;
        _target = target;
        _poll = PassInterval.Of(services.GetService<IConfiguration>(), IntervalKey, TimeSpan.FromSeconds(2));
        _retryDelay = PassInterval.Of(services.GetService<IConfiguration>(), RetryDelayKey, TimeSpan.FromSeconds(2));
        _create = create;
    }

    /// <summary>
    /// The wait after <paramref name="failures"/> failed attempts on one event: <paramref name="first"/> after the first,
    /// doubling, never more than <see cref="MaxBackoff"/> (spec inbox-hand-on IN95). It never decreases and never
    /// overflows; a first wait of zero or less is no wait.
    /// </summary>
    /// <param name="failures">The failed attempts so far (1 or more; less counts as 1).</param>
    /// <param name="first">The wait after the first failure.</param>
    public static TimeSpan Backoff(int failures, TimeSpan first)
    {
        if (first <= TimeSpan.Zero)
        {
            return TimeSpan.Zero;
        }

        var cap = MaxBackoff.Ticks;
        var ticks = Math.Min(first.Ticks, cap);
        for (var n = 1; n < failures && ticks < cap; n++)
        {
            ticks = ticks > cap / 2 ? cap : ticks * 2;
        }

        return TimeSpan.FromTicks(ticks);
    }

    /// <summary>Registers a hand-on worker's subscriber (call it only when a database is configured).</summary>
    /// <param name="services">The services.</param>
    /// <param name="name">The subscriber's stable name, e.g. <c>e-invoicing.inbox</c>.</param>
    /// <param name="kind">The kind of items the worker hands on (<see cref="InboundKinds"/>).</param>
    /// <param name="actor">The worker's system actor; a failed hand-on is recorded as it.</param>
    /// <param name="target">The contract name of the worker's hand-on command, as a failed hand-on records it.</param>
    /// <param name="create">
    /// Creates the worker of a tenant and returns its handler. Its last argument asks whether this server may still work: the
    /// worker asks it before every command, once what the command needs was read, and lets what it throws through.
    /// </param>
    public static void Add(
        IServiceCollection services,
        string name,
        string kind,
        Actor actor,
        string target,
        Func<IServiceProvider, PostgresKernel, TenantId, Func<CancellationToken, Task>, Func<RecordedEvent, CancellationToken, Task<InboxHandOnOutcome>>> create)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(kind);
        ArgumentNullException.ThrowIfNull(actor);
        ArgumentException.ThrowIfNullOrWhiteSpace(target);
        ArgumentNullException.ThrowIfNull(create);
        services.AddSingleton<IHostedService>(sp => new InboxHandOnService(sp, name, kind, actor, target, create));
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (_services.GetService<IKernel>() is not PostgresKernel kernel)
        {
            return;
        }

        var dataSource = _services.GetRequiredService<NpgsqlDataSource>();
        var subscriber = kernel.Subscriber(_name);
        var (interval, retryDelay) = (_poll, _retryDelay);
        await SubscriberLease.RunWhileHeldAsync(
            dataSource,
            _name,
            interval,
            (lease, held) =>
            {
                _lease = lease;
                return lease.FollowAsync(subscriber, (recorded, ct) => HandleAsync(kernel, recorded, ct), interval, Failed, held);
            },
            failure => SubscriberLease.LogInterrupted(_logger, _name, failure),
            stoppingToken).ConfigureAwait(false);

        // The same event comes again until it succeeds or is recorded as failed, so the failures in a row are its failures (a
        // poll that fails outside the worker backs off the same way).
        TimeSpan Failed(int failures, Exception e)
        {
            LogFailed(_logger, _name, failures, e);
            return Backoff(failures, retryDelay);
        }
    }

    /// <summary>Throws when another instance may be handing on by now.</summary>
    private Task EnsureLeaseAsync(CancellationToken cancellationToken) =>
        (_lease ?? throw new InvalidOperationException("The inbox hand-on works only under its lease.")).EnsureHeldAsync(cancellationToken);

    private async Task HandleAsync(PostgresKernel kernel, RecordedEvent recorded, CancellationToken cancellationToken)
    {
        if (InboxHandOnRunner.ItemOf(recorded) is null)
        {
            return;
        }

        var audit = await kernel.FindAuditAsync(default, [recorded.CommandId], cancellationToken).ConfigureAwait(false);
        if (audit.Count == 0)
        {
            return; // every committed command has an audit record; without one the tenant is unknown
        }

        var tenant = audit[0].Tenant;
        var worker = _workers.GetOrAdd(tenant, t => _create(_services, kernel, t, EnsureLeaseAsync));
        var key = (recorded.Stream, recorded.Version);
        try
        {
            var outcome = await worker(recorded, cancellationToken).ConfigureAwait(false);
            _failures.TryRemove(key, out _);
            LogOutcome(_logger, _name, outcome.Kind, outcome.ItemId, outcome.Errors is { Count: > 0 } errors ? string.Join(", ", errors.Select(e => e.Code)) : null);
        }
        catch (Exception e) when (e is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            if (_failures.AddOrUpdate(key, 1, (_, n) => n + 1) < MaxAttempts)
            {
                throw;
            }

            // One poison event never blocks the log, and never leaves its item new without a sign (spec IN95).
            LogGaveUp(_logger, _name, recorded.Stream.ToString(), e);
            await RecordFailureAsync(kernel, tenant, recorded, cancellationToken).ConfigureAwait(false);
            _failures.TryRemove(key, out _);
        }
    }

    /// <summary>
    /// Records <c>inbox.hand-on-failed</c> on the item; when that is refused or fails too, logs it and moves on. A failure
    /// of the database that passes goes on to the caller, and so does everything once the lease is lost or the server stops:
    /// the event is delivered again then, and while this instance runs the attempts it had still count.
    /// </summary>
    private async Task RecordFailureAsync(PostgresKernel kernel, TenantId tenant, RecordedEvent recorded, CancellationToken cancellationToken)
    {
        try
        {
            var result = await InboxHandOnRunner.RecordFailureAsync(kernel, kernel, tenant, _actor, _kind, _target, recorded, EnsureLeaseAsync, cancellationToken).ConfigureAwait(false);
            if (result is null)
            {
                LogFailureNotRecorded(_logger, _name, recorded.Stream.ToString(), "the item is not new, or has a refusal already", null);
            }
            else if (!result.Succeeded)
            {
                TransientResultException.ThrowIfTransient(result);
                LogFailureNotRecorded(_logger, _name, recorded.Stream.ToString(), string.Join(", ", result.Errors.Select(e => e.Code)), null);
            }
        }
        catch (Exception e) when (!cancellationToken.IsCancellationRequested && !IsOfTheMoment(e))
        {
            LogFailureNotRecorded(_logger, _name, recorded.Stream.ToString(), e.GetType().Name, e);
        }
    }

    /// <summary>
    /// True for a failure that passes: the database is away, or was too busy. An error that it would give each time, such as a
    /// value that it refuses, is none: waiting for that would hold every item of every tenant behind this one for good.
    /// </summary>
    private static bool IsOfTheMoment(Exception exception) => exception switch
    {
        NpgsqlException { IsTransient: true } or KernelConflictException or TransientResultException => true,
        { InnerException: { } inner } when !ReferenceEquals(inner, exception) => IsOfTheMoment(inner),
        _ => false,
    };

    [LoggerMessage(EventId = 4951, Level = LogLevel.Information, Message = "Inbox hand-on {Name}: {Kind} {ItemId} {Errors}")]
    private static partial void LogOutcome(ILogger logger, string name, InboxHandOnOutcomeKind kind, Guid? itemId, string? errors);

    [LoggerMessage(EventId = 4952, Level = LogLevel.Error, Message = "Inbox hand-on {Name}: failed ({Failures} in a row); the event is delivered again after a pause")]
    private static partial void LogFailed(ILogger logger, string name, int failures, Exception exception);

    [LoggerMessage(EventId = 4953, Level = LogLevel.Error, Message = "Inbox hand-on {Name}: gave up on {Stream}; recording inbox.hand-on-failed on the item")]
    private static partial void LogGaveUp(ILogger logger, string name, string stream, Exception exception);

    [LoggerMessage(EventId = 4954, Level = LogLevel.Error, Message = "Inbox hand-on {Name}: could not record inbox.hand-on-failed on {Stream} ({Reason}); moving on")]
    private static partial void LogFailureNotRecorded(ILogger logger, string name, string stream, string reason, Exception? exception);
}
