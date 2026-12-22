using System.Data.Common;
using System.Globalization;
using System.Net;
using System.Net.Sockets;
using Microsoft.AspNetCore.Builder;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Host;
using NewDay.Host.Identity;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Modules.Finance;
using NewDay.Server;
using Npgsql;

namespace NewDay.DemoData;

/// <summary>
/// The <c>local</c> target (docs/specs/demo-data.md 1.2): the embedded host. <c>ServerApp.Build</c> against the local
/// database, in <c>Development</c>, with the demo clock as its <see cref="TimeProvider"/>, never started (no web server,
/// no hosted service: no workers and no seed). Plans go to the host's own <see cref="IKernel"/>, so the record sinks
/// (identity), the subject key store and the erasure log are the server's.
/// </summary>
/// <remarks>
/// Before the first plan the guard of 1.3 runs, in this order: every host is loopback; the caller's environment is not
/// Production; the database answers and no server holds its subscriber leases; the identity store holds only the dev
/// tenant; no company of the tenant has a registration number outside the fake range (Demo OÜ exempt by id); and the
/// seeded permission sets let each actor run the commands the table of 1.4 gives it. The reads of the guard, the
/// fingerprints and <c>verify</c> go through the host's services in process (the kernel's history and the identity store).
/// </remarks>
public sealed class LocalTarget : DemoTarget, IAsyncDisposable
{
    /// <summary>The subscribers whose advisory locks show a running server (spec 1.2).</summary>
    private static readonly string[] Leases =
    [
        "bank.inbox", "documents.email", "documents.render", "e-invoicing.inbox", "e-invoicing.send", "inventory.costing",
        "tax-returns.filing",
    ];

    private readonly string _connectionString;
    private readonly IReadOnlyList<string> _hostArguments;
    private WebApplication? _host;
    private bool _prepared;

    /// <summary>A target on the database of <paramref name="connectionString"/>; nothing is opened until the first plan.</summary>
    /// <param name="connectionString">An Npgsql connection string whose every host is loopback or a Unix socket.</param>
    /// <param name="hostArguments">
    /// Extra <c>--key=value</c> configuration for the embedded host, as the server has it (e.g.
    /// <c>--PersonalData:ErasureLogDirectory=…</c>, the erasure log the server uses).
    /// </param>
    public LocalTarget(string connectionString, IReadOnlyList<string>? hostArguments = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionString);
        _connectionString = connectionString;
        _hostArguments = hostArguments ?? [];
    }

    /// <inheritdoc />
    public override DemoTargetKind Kind => DemoTargetKind.Local;

    /// <summary>The kernel's clock.</summary>
    public DemoClock Clock { get; } = new();

    /// <summary>Whether the guard passed and the embedded host is built.</summary>
    internal bool Prepared => _prepared;

    /// <summary>The embedded host's services, once built.</summary>
    internal IServiceProvider Services => _host?.Services ?? throw new InvalidOperationException("The local target is not prepared.");

    /// <summary>The embedded host's kernel, once built.</summary>
    internal PostgresKernel Kernel => (PostgresKernel)Services.GetRequiredService<IKernel>();

    /// <summary>
    /// Whether every host of the connection string is loopback (<c>localhost</c>, <c>127.0.0.1</c>, <c>::1</c>) or a Unix
    /// socket (spec 1.3, <c>demo.target-not-local</c>). Multi-host strings need every host to be loopback.
    /// </summary>
    /// <param name="connectionString">The connection string.</param>
    public static bool IsLocal(string connectionString)
    {
        NpgsqlConnectionStringBuilder builder;
        try
        {
            builder = new NpgsqlConnectionStringBuilder(connectionString);
        }
        catch (ArgumentException)
        {
            return false;
        }

        var hosts = (builder.Host ?? string.Empty).Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        return hosts.Length > 0 && hosts.All(IsLoopback);
    }

    /// <summary>
    /// The connection string of the embedded host with Npgsql's automatic statement preparation on
    /// (https://www.npgsql.org/doc/prepare.html): a statement text used <see cref="AutoPrepareMinUsages"/> times on a
    /// connection is prepared on the server, so a run that sends the same few hundred texts a million times parses and plans
    /// each once per connection. Only here, not in the host: Npgsql has it off by default, and production is to run behind
    /// PgBouncer in transaction mode (docs/design/platform.md), where a prepared statement belongs to a server connection the
    /// client does not keep, so turning it on there is a decision of its own. This target talks to a local PostgreSQL
    /// directly. It changes how a statement is sent, never what it answers. A connection string that names
    /// <c>Max Auto Prepare</c> itself is returned as it is, so <c>Max Auto Prepare=0</c> keeps it off; one that names only
    /// <c>Auto Prepare Min Usages</c> keeps that number.
    /// </summary>
    /// <param name="connectionString">The connection string given.</param>
    internal static string WithAutomaticPreparation(string connectionString)
    {
        // The plain builder holds only the keywords the string has; Npgsql's answers for every keyword it knows.
        var given = new DbConnectionStringBuilder { ConnectionString = connectionString };
        bool Names(string keyword) => given.Keys.Cast<string>().Any(k => string.Equals(k.Replace(" ", "", StringComparison.Ordinal), keyword, StringComparison.OrdinalIgnoreCase));
        if (Names(nameof(NpgsqlConnectionStringBuilder.MaxAutoPrepare)))
        {
            return connectionString;
        }

        var builder = new NpgsqlConnectionStringBuilder(connectionString) { MaxAutoPrepare = MaxAutoPrepare };
        if (!Names(nameof(NpgsqlConnectionStringBuilder.AutoPrepareMinUsages)))
        {
            builder.AutoPrepareMinUsages = AutoPrepareMinUsages;
        }

        return builder.ConnectionString;
    }

    /// <summary>The statements kept prepared per connection, least recently used out: more than the kernel and the modules send.</summary>
    private const int MaxAutoPrepare = 200;

    /// <summary>The uses after which a statement is prepared: at once on its second.</summary>
    private const int AutoPrepareMinUsages = 2;

    private static bool IsLoopback(string host)
    {
        if (host.StartsWith('/'))
        {
            return true;
        }

        // A host may carry its own port (host:port); an IPv6 literal may be bracketed.
        var name = host;
        if (name.StartsWith('[') && name.IndexOf(']', StringComparison.Ordinal) is var close and > 0)
        {
            name = name[1..close];
        }
        else if (name.Count(c => c == ':') == 1)
        {
            name = name[..name.IndexOf(':', StringComparison.Ordinal)];
        }

        return string.Equals(name, "localhost", StringComparison.OrdinalIgnoreCase)
            || (IPAddress.TryParse(name, out var address) && (address.Equals(IPAddress.Loopback) || address.Equals(IPAddress.IPv6Loopback)));
    }

    /// <inheritdoc />
    internal override async Task<TypedError?> PrepareAsync(DemoRun run, DemoRunSettings settings, CancellationToken cancellationToken)
    {
        if (_prepared)
        {
            return null;
        }

        if (!IsLocal(_connectionString))
        {
            return new TypedError(
                "demo.target-not-local",
                "The local target writes only to a database on this machine: every host must be localhost, 127.0.0.1, ::1 or a Unix socket.",
                "--connection-string",
                "loopback-only");
        }

        foreach (var variable in new[] { "DOTNET_ENVIRONMENT", "ASPNETCORE_ENVIRONMENT" })
        {
            if (string.Equals(settings.EnvironmentVariables(variable)?.Trim(), "Production", StringComparison.OrdinalIgnoreCase))
            {
                return new TypedError(
                    "demo.production-refused",
                    "Demo data is never generated into production or a database with other tenants.",
                    variable,
                    "environment");
            }
        }

        try
        {
            if (await RunningServerAsync(cancellationToken).ConfigureAwait(false) is { } running)
            {
                return running;
            }

            _host ??= ServerApp.Build(
                [
                    "--environment=Development",
                    $"--ConnectionStrings:{NewDayHost.DatabaseName}={WithAutomaticPreparation(_connectionString)}",
                    .. _hostArguments,
                ],
                new KernelClock(Clock));

            var refusal = await TenantsAsync(cancellationToken).ConfigureAwait(false)
                ?? await RealCompanyAsync(cancellationToken).ConfigureAwait(false)
                ?? await PermissionsAsync(run, cancellationToken).ConfigureAwait(false);
            if (refusal is not null)
            {
                return refusal;
            }
        }
        catch (Exception e) when (e is NpgsqlException or SocketException or TimeoutException or IOException)
        {
            return Unavailable(e);
        }

        _prepared = true;
        return null;
    }

    /// <inheritdoc />
    internal override async Task<IReadOnlyList<string>?> FindManifestSourcesAsync(DemoRun run, CancellationToken cancellationToken)
    {
        var page = await Kernel.FindActivityAsync(run.Tenant, run.Company, new ActivityQuery { CommandName = "company.create" }, 1, null, cancellationToken).ConfigureAwait(false);
        return ManifestSources(page.Entries.Count == 0 ? null : page.Entries[0].Audit);
    }

    /// <inheritdoc />
    /// <remarks>
    /// The embedded host starts no hosted service, so the engine runs the costing workers itself (2.5); the production
    /// worker explains with the host's <see cref="IExplainService"/>, as <c>ManufacturingServer</c> sets it.
    /// </remarks>
    internal override Task<TypedError?> SettleCostingAsync(DemoRun run, IReadOnlyList<ExecutionResult> results, DateOnly day, DateOnly workingDay, DateTimeOffset instant, CancellationToken cancellationToken)
    {
        _costing ??= new DemoCostingPass(Kernel, Kernel, Kernel, run.Tenant, Clock, Services.GetService<IExplainService>() ?? new ExplainService(Kernel.Catalog, Kernel));
        return _costing.RunAsync(results, day, instant, cancellationToken);
    }

    private DemoCostingPass? _costing;

    /// <inheritdoc />
    internal override Task<PlanningReadResult> ReadProposalsAsync(DemoRun run, DateOnly day, IReadOnlyDictionary<string, string> filters, CancellationToken cancellationToken)
    {
        var kernel = Kernel;
        var scope = new ReadScope(run.Tenant, run.Company, kernel, Services.GetRequiredService<IReadModelStore>(), Services.GetService<IExplainService>() ?? new ExplainService(kernel.Catalog, kernel))
        {
            Today = day,
            Committed = kernel,
            Services = Services,
        };
        return InProcessPlanningReads.ReadAsync(scope, kernel.Catalog, filters, cancellationToken);
    }

    /// <inheritdoc />
    internal override Task<Guid?> LastIssuedCommandAsync(DemoRun run, CancellationToken cancellationToken) =>
        LastIssuedCommandAsync(Kernel, run, cancellationToken);

    /// <inheritdoc />
    internal override Task<StoredProposalSet?> FindProposalSetAsync(DemoRun run, string setId, CancellationToken cancellationToken) =>
        InProcessPlanningReads.FindAsync(Kernel, run, setId, cancellationToken);

    /// <inheritdoc />
    internal override async Task<ExecutionResult> SendAsync(DemoPlan plan, ExecutionMode mode, DateTimeOffset instant, CancellationToken cancellationToken)
    {
        var kernel = Kernel;
        var context = plan.Context ?? throw new InvalidOperationException($"Plan {plan.Key} has no in-process context.");
        using (Clock.Set(instant))
        {
            return mode == ExecutionMode.Simulate
                ? await kernel.SimulateAsync(context, plan.Plan, cancellationToken).ConfigureAwait(false)
                : await kernel.ExecuteAsync(context, plan.Plan, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (_host is not null)
        {
            await _host.DisposeAsync().ConfigureAwait(false);
            _host = null;
        }

        _prepared = false;
    }

    private static TypedError Unavailable(Exception e) => new(
        "demo.target-unavailable",
        "The local database does not answer, or holds no New Day store: start the server on it once (aspire run), stop it, and try again.",
        "--connection-string",
        "database-answers",
        args: new Dictionary<string, string> { ["reason"] = e.Message });

    /// <summary>The server's subscriber leases held by another session (spec 1.2, DD78); the first read, so it also proves the database answers.</summary>
    private async Task<TypedError?> RunningServerAsync(CancellationToken cancellationToken)
    {
        var keys = Leases.ToDictionary(SubscriberLease.KeyOf, n => n);
        var held = new SortedSet<string>(StringComparer.Ordinal);
        await using var connection = new NpgsqlConnection(_connectionString);
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        await using var command = new NpgsqlCommand(
            "SELECT classid::bigint, objid::bigint FROM pg_locks WHERE locktype = 'advisory' AND objsubid = 1 AND granted AND pid <> pg_backend_pid() AND database = (SELECT oid FROM pg_database WHERE datname = current_database())",
            connection);
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);
        while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            var key = unchecked((long)(((ulong)reader.GetInt64(0) << 32) | (ulong)reader.GetInt64(1)));
            if (keys.TryGetValue(key, out var name))
            {
                held.Add(name);
            }
        }

        return held.Count == 0
            ? null
            : new TypedError(
                "demo.server-running",
                "Stop the server on this database before generating demo data.",
                "--connection-string",
                "server-stopped",
                args: new Dictionary<string, string> { ["leases"] = string.Join(", ", held) });
    }

    /// <summary>The identity store holds exactly one tenant, the dev tenant (1.3).</summary>
    private async Task<TypedError?> TenantsAsync(CancellationToken cancellationToken)
    {
        await using var scope = Services.CreateAsyncScope();
        var identity = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var tenants = await identity.Tenants.AsNoTracking().Select(t => new { t.Id, t.Slug }).ToListAsync(cancellationToken).ConfigureAwait(false);
        if (tenants.Count == 1 && tenants[0].Id == DevTenant.TenantId)
        {
            return null;
        }

        return new TypedError(
            "demo.production-refused",
            "Demo data is never generated into production or a database with other tenants.",
            "--connection-string",
            "dev-tenant-only",
            args: new Dictionary<string, string> { ["tenants"] = string.Join(", ", tenants.Select(t => t.Slug).Order(StringComparer.Ordinal)) });
    }

    /// <summary>No company of the tenant has a registration number outside the fake range of 5.2; Demo OÜ is exempt by id (1.3).</summary>
    private async Task<TypedError?> RealCompanyAsync(CancellationToken cancellationToken)
    {
        const int PageSize = 200;
        var tenant = new TenantId(DevTenant.TenantId);
        string? after = null;
        while (true)
        {
            var page = await Kernel.ListStatesAsync(tenant, FinanceStreams.CompanyCategory, string.Empty, after, PageSize, cancellationToken).ConfigureAwait(false);
            foreach (var row in page)
            {
                if (row.State is CompanyState company
                    && company.CompanyId != DevTenant.DemoCompanyId
                    && !FakeData.IsFakeRegistryCode(company.RegistrationNo))
                {
                    return new TypedError(
                        "demo.real-company-present",
                        "The tenant holds a real company; demo data is not mixed with real books.",
                        "--connection-string",
                        "fake-companies-only",
                        args: new Dictionary<string, string> { ["company"] = company.CompanyId.ToString("D", CultureInfo.InvariantCulture) + " " + company.Name });
                }
            }

            if (page.Count < PageSize)
            {
                return null;
            }

            after = page[^1].Stream.Key;
        }
    }

    /// <summary>
    /// The access preflight of 1.2 from the identity store: the owner's and the accountant's role grants, and the demo
    /// agent's ceiling within its owner's grants, cover every command the table of 1.4 gives them; else <c>demo.not-permitted</c>.
    /// </summary>
    private async Task<TypedError?> PermissionsAsync(DemoRun run, CancellationToken cancellationToken)
    {
        await using var scope = Services.CreateAsyncScope();
        var identity = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        var tenant = DevTenant.TenantId;
        var sets = (await identity.PermissionSets.AsNoTracking().Where(s => s.TenantId == tenant).ToListAsync(cancellationToken).ConfigureAwait(false))
            .ToDictionary(s => s.Name, s => s.Commands, StringComparer.Ordinal);
        var roles = (await identity.Roles.AsNoTracking().Where(r => r.TenantId == tenant).ToListAsync(cancellationToken).ConfigureAwait(false))
            .ToDictionary(r => r.Name, r => r.PermissionSets, StringComparer.Ordinal);
        var assignments = await identity.RoleAssignments.AsNoTracking().Where(a => a.TenantId == tenant).ToListAsync(cancellationToken).ConfigureAwait(false);
        var agent = await identity.AgentPrincipals.AsNoTracking().SingleOrDefaultAsync(a => a.Id == DevTenant.DemoDataAgentId, cancellationToken).ConfigureAwait(false);

        string[] PatternsOf(Guid person) =>
        [
            .. assignments.Where(a => a.PrincipalId == person)
                .SelectMany(a => roles.GetValueOrDefault(a.Role) ?? [])
                .SelectMany(s => sets.GetValueOrDefault(s) ?? []),
        ];

        var owner = PatternsOf(DevTenant.AdminPersonId);
        var accountant = PatternsOf(DevTenant.AccountantPersonId);
        string[] ceiling = agent is { Active: true } ? [.. agent.Commands] : [];
        var agentOwner = agent is null ? [] : PatternsOf(agent.OwnerPersonId);
        (DemoActorRole Role, Func<string, bool> Allows)[] actors =
        [
            (DemoActorRole.Owner, c => DemoAccess.Covers(owner, c)),
            (DemoActorRole.Accountant, c => DemoAccess.Covers(accountant, c)),
            (DemoActorRole.Agent, c => DemoAccess.Covers(ceiling, c) && DemoAccess.Covers(agentOwner, c)),
        ];
        foreach (var (role, allows) in actors)
        {
            var missing = DemoAccess.Needed(role, run).Where(c => !allows(c)).ToArray();
            if (missing.Length > 0)
            {
                return new TypedError(
                    "demo.not-permitted",
                    "The actor may not run every command the scenario needs.",
                    args: new Dictionary<string, string> { ["actor"] = role.ToString(), ["commands"] = string.Join(", ", missing) });
            }
        }

        return null;
    }
}
