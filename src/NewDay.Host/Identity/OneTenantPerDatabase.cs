using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NewDay.Kernel;
using NewDay.ServiceDefaults;

namespace NewDay.Host.Identity;

/// <summary>
/// One database per tenant (Villem, 3 Dec 2026, #449; spec <c>docs/specs/tenancy.md</c>). The host has one kernel
/// database (<c>ConnectionStrings:newday</c>) and the kernel's reads ignore the tenant, so until tenant routing (#266)
/// the host serves at most one tenant outside Development and Testing.
/// </summary>
public static class OneTenantPerDatabase
{
    /// <summary>The rule of the refusal.</summary>
    public const string Rule = "one-tenant-per-database";

    /// <summary>The field of the refusal.</summary>
    public const string Field = "tenant";

    /// <summary>
    /// Whether a host in <paramref name="environmentName"/> may serve the identity store's <paramref name="tenants"/>
    /// from its one kernel database. Pure: no I/O, no clock.
    /// </summary>
    /// <param name="environmentName">The host environment's name, e.g. <c>Production</c>.</param>
    /// <param name="tenants">Every tenant in the identity store.</param>
    /// <returns>Null when the host may serve; otherwise the refusal (<see cref="TenancyErrors.OnePerDatabase"/>).</returns>
    public static TypedError? Check(string environmentName, IReadOnlyList<TenantRecord> tenants)
    {
        ArgumentNullException.ThrowIfNull(environmentName);
        ArgumentNullException.ThrowIfNull(tenants);
        if (tenants.Count <= 1 || IsDevelopmentLike(environmentName))
        {
            return null;
        }

        var slugs = Slugs(tenants);
        return new TypedError(
            TenancyErrors.OnePerDatabase,
            $"This server has one kernel database, but its identity store holds {tenants.Count} tenants ({slugs}). The kernel's reads ignore the tenant, so outside Development and Testing a server serves at most one tenant per database until tenant routing (#266).",
            Field,
            Rule,
            args: new Dictionary<string, string>(StringComparer.Ordinal) { ["tenants"] = slugs });
    }

    /// <summary>Development and Testing, compared as ASP.NET Core compares environment names (case-insensitively).</summary>
    /// <param name="environmentName">The environment's name.</param>
    public static bool IsDevelopmentLike(string environmentName) =>
        string.Equals(environmentName, Environments.Development, StringComparison.OrdinalIgnoreCase)
        || string.Equals(environmentName, "Testing", StringComparison.OrdinalIgnoreCase);

    /// <summary>The tenants' slugs, sorted ordinally and comma-separated.</summary>
    internal static string Slugs(IEnumerable<TenantRecord> tenants) =>
        string.Join(", ", tenants.Select(t => t.Slug).Order(StringComparer.Ordinal));
}

/// <summary>Error codes of the one-tenant-per-database rule (#449).</summary>
public static class TenancyErrors
{
    /// <summary>
    /// The identity store holds more than one tenant for the host's one kernel database, outside Development and
    /// Testing. Field <c>tenant</c>, rule <c>one-tenant-per-database</c>; HTTP 503 on a served request.
    /// </summary>
    [Text("en", "This server holds several tenants ({tenants}) in one database and serves none of them until only one is left.")]
    [Text("et", "Ühes andmebaasis saab praegu olla ainult üks organisatsioon, aga selles serveris on neid mitu ({tenants}). Seni ei teenindata ühtegi.")]
    [NextStep("en", "Ask the server's operator to move every tenant but one to a database of its own.")]
    [NextStep("et", "Palu serveri haldajal viia kõik organisatsioonid peale ühe oma andmebaasi.")]
    public const string OnePerDatabase = "tenant.one-per-database";

    /// <summary>
    /// Outside Development and Testing, the identity store could not be read, so the one-tenant-per-database rule cannot
    /// be checked and the server refuses (fails closed) until it can. Field <c>tenant</c>, rule
    /// <c>one-tenant-per-database</c>; HTTP 503 on a served request, readiness unhealthy.
    /// </summary>
    [Text("en", "The server cannot check its tenants right now, so it serves nothing.")]
    [Text("et", "Server ei saa praegu oma organisatsioone kontrollida, seega ei teeninda ta midagi.")]
    [NextStep("en", "Try again in a moment; if it persists, ask the server's operator to check the database.")]
    [NextStep("et", "Proovi hetke pärast uuesti; kui viga jääb, palu serveri haldajal andmebaasi kontrollida.")]
    public const string CheckUnavailable = "tenant.check-unavailable";
}

/// <summary>
/// Applies <see cref="OneTenantPerDatabase.Check"/> to the identity store at run time (spec tenancy decisions 4–6,
/// TN6): requests, token issuance and MCP are refused with HTTP 503, readiness reports unhealthy, and the background
/// loops over tenants run nothing while the check fails. Requests reuse a result for <see cref="CacheFor"/>.
/// </summary>
public sealed partial class TenancyGuard : IDisposable
{
    /// <summary>How long a check's result is reused by requests and readiness.</summary>
    public static readonly TimeSpan CacheFor = TimeSpan.FromSeconds(5);

    /// <summary>How long a failed read of the identity store is reused, so an outage costs one connect timeout per second, not one per request.</summary>
    public static readonly TimeSpan FailureCacheFor = TimeSpan.FromSeconds(1);

    private readonly IServiceScopeFactory _scopes;
    private readonly TimeProvider _time;
    private readonly ILogger<TenancyGuard> _logger;
    private readonly SemaphoreSlim _refresh = new(1, 1);
    private volatile Checked? _last;

    /// <summary>Creates the guard.</summary>
    /// <param name="scopes">Scopes for the identity store.</param>
    /// <param name="environment">The host environment (its name decides the rule).</param>
    /// <param name="time">The clock of the cache.</param>
    /// <param name="logger">The log.</param>
    public TenancyGuard(IServiceScopeFactory scopes, IHostEnvironment environment, TimeProvider time, ILogger<TenancyGuard> logger)
    {
        ArgumentNullException.ThrowIfNull(environment);
        _scopes = scopes ?? throw new ArgumentNullException(nameof(scopes));
        _time = time ?? throw new ArgumentNullException(nameof(time));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        EnvironmentName = environment.EnvironmentName;
    }

    /// <summary>The environment the rule is applied in.</summary>
    public string EnvironmentName { get; }

    /// <inheritdoc />
    public void Dispose() => _refresh.Dispose();

    private sealed record Checked(TypedError? Refusal, DateTimeOffset Until);

    /// <summary>
    /// The refusal, or null when the host may serve; reuses a result younger than <see cref="CacheFor"/>. Development
    /// and Testing never read the store. Elsewhere, when the identity store cannot be read the state is unknown and the
    /// host fails closed with <see cref="TenancyErrors.CheckUnavailable"/>, remembered for <see cref="FailureCacheFor"/>.
    /// </summary>
    /// <param name="cancellationToken">Cancels the read.</param>
    public async Task<TypedError?> RefusalAsync(CancellationToken cancellationToken)
    {
        if (OneTenantPerDatabase.IsDevelopmentLike(EnvironmentName))
        {
            return null;
        }

        if (_last is { } last && last.Until > _time.GetUtcNow())
        {
            return last.Refusal;
        }

        await _refresh.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_last is { } again && again.Until > _time.GetUtcNow())
            {
                return again.Refusal;
            }

            try
            {
                var tenants = await ReadTenantsAsync(cancellationToken).ConfigureAwait(false);
                return Remember(OneTenantPerDatabase.Check(EnvironmentName, tenants));
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                LogUnreadable(_logger, e);
                var unavailable = Unavailable();
                _last = new Checked(unavailable, _time.GetUtcNow() + FailureCacheFor);
                return unavailable;
            }
        }
        finally
        {
            _refresh.Release();
        }
    }

    /// <summary>
    /// The tenants a background loop may work for: every tenant in the identity store when the check passes, none
    /// (with an error in the log) when it fails. Reads the store each time, as the loops did before.
    /// </summary>
    /// <param name="worker">The loop's name, for the log.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <returns>The tenant ids; empty while the check fails.</returns>
    public async Task<IReadOnlyList<Guid>> TenantsToServeAsync(string worker, CancellationToken cancellationToken)
    {
        var tenants = await ReadTenantsAsync(cancellationToken).ConfigureAwait(false);
        if (Remember(OneTenantPerDatabase.Check(EnvironmentName, tenants)) is { } refusal)
        {
            LogWorkerRefused(_logger, worker, refusal.Message);
            return [];
        }

        return [.. tenants.Select(t => t.Id)];
    }

    /// <summary>
    /// At startup: throws the refusal (spec decision 4), or in Development and Testing logs one warning when several
    /// tenants share the database (decision 6). Before the dev seed it runs with <paramref name="aboutToAdd"/> (the dev
    /// tenant when the seed would add it), so a production-like database with a customer tenant gets no dev records;
    /// after the seed it runs again without.
    /// </summary>
    /// <param name="db">The identity store.</param>
    /// <param name="aboutToAdd">A tenant the caller is about to add when it is not there yet; null for none.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    /// <exception cref="OneTenantPerDatabaseException">A production-like host with more than one tenant.</exception>
    internal async Task CheckAtStartupAsync(IdentityDbContext db, TenantRecord? aboutToAdd, CancellationToken cancellationToken)
    {
        var tenants = await db.Tenants.AsNoTracking().ToListAsync(cancellationToken).ConfigureAwait(false);
        if (aboutToAdd is not null && tenants.All(t => t.Id != aboutToAdd.Id))
        {
            tenants.Add(aboutToAdd);
        }

        var refusal = OneTenantPerDatabase.Check(EnvironmentName, tenants);
        if (aboutToAdd is null)
        {
            Remember(refusal);
        }

        if (refusal is not null)
        {
            LogRefusedAtStartup(_logger, refusal.Message);
            throw new OneTenantPerDatabaseException(refusal);
        }

        if (aboutToAdd is null && tenants.Count > 1)
        {
            LogSharedInDevelopment(_logger, OneTenantPerDatabase.Slugs(tenants), EnvironmentName);
        }
    }

    /// <summary>
    /// Middleware: while the check fails, every request but the health endpoints (whose readiness check reports it) is
    /// refused with HTTP 503 and the typed error: the API, MCP, the token service and the sign-in pages.
    /// </summary>
    internal async Task RefuseRequestsAsync(HttpContext context, RequestDelegate next)
    {
        var path = context.Request.Path;
        if (!path.StartsWithSegments(ServiceDefaultsExtensions.HealthPath, StringComparison.OrdinalIgnoreCase)
            && !path.StartsWithSegments(ServiceDefaultsExtensions.AlivePath, StringComparison.OrdinalIgnoreCase)
            && await RefusalAsync(context.RequestAborted).ConfigureAwait(false) is { } refusal)
        {
            context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            await context.Response.WriteAsJsonAsync(refusal, context.RequestAborted).ConfigureAwait(false);
            return;
        }

        await next(context).ConfigureAwait(false);
    }

    private static TypedError Unavailable() =>
        new(
            TenancyErrors.CheckUnavailable,
            "The identity store could not be read, so the server cannot check that it serves one tenant per kernel database (#449); it serves nothing until it can.",
            OneTenantPerDatabase.Field,
            OneTenantPerDatabase.Rule);

    private TypedError? Remember(TypedError? refusal)
    {
        _last = new Checked(refusal, _time.GetUtcNow() + CacheFor);
        return refusal;
    }

    private async Task<IReadOnlyList<TenantRecord>> ReadTenantsAsync(CancellationToken cancellationToken)
    {
        var scope = _scopes.CreateAsyncScope();
        await using (scope.ConfigureAwait(false))
        {
            return await scope.ServiceProvider.GetRequiredService<IdentityDbContext>().Tenants.AsNoTracking()
                .ToListAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    [LoggerMessage(EventId = 4630, Level = LogLevel.Critical, Message = "Refusing to start: {Refusal}")]
    private static partial void LogRefusedAtStartup(ILogger logger, string refusal);

    [LoggerMessage(EventId = 4631, Level = LogLevel.Warning, Message = "Several tenants share this server's one kernel database ({Tenants}), allowed in {Environment} only: the kernel's reads ignore the tenant until tenant routing (#266).")]
    private static partial void LogSharedInDevelopment(ILogger logger, string tenants, string environment);

    [LoggerMessage(EventId = 4632, Level = LogLevel.Error, Message = "{Worker} runs nothing: {Refusal}")]
    private static partial void LogWorkerRefused(ILogger logger, string worker, string refusal);

    [LoggerMessage(EventId = 4633, Level = LogLevel.Warning, Message = "The one-tenant-per-database check could not read the identity store; the last result stands.")]
    private static partial void LogUnreadable(ILogger logger, Exception exception);
}

/// <summary>A production-like host found more than one tenant at startup (#449); the message carries the refusal.</summary>
public sealed class OneTenantPerDatabaseException : InvalidOperationException
{
    /// <summary>Creates the exception from the refusal.</summary>
    /// <param name="refusal">The refusal.</param>
    public OneTenantPerDatabaseException(TypedError refusal)
        : base($"{refusal?.Code}: {refusal?.Message}") => Refusal = refusal ?? throw new ArgumentNullException(nameof(refusal));

    /// <summary>The refusal.</summary>
    public TypedError Refusal { get; }
}

/// <summary>Readiness: unhealthy while <see cref="TenancyGuard"/> refuses (#449); liveness is unaffected.</summary>
/// <param name="guard">The guard.</param>
public sealed class TenancyHealthCheck(TenancyGuard guard) : IHealthCheck
{
    /// <inheritdoc />
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default) =>
        await guard.RefusalAsync(cancellationToken).ConfigureAwait(false) is { } refusal
            ? HealthCheckResult.Unhealthy($"{refusal.Code}: {refusal.Message}")
            : HealthCheckResult.Healthy();
}
