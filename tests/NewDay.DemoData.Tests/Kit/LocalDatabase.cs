using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Host;
using NewDay.Host.Identity;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using NewDay.Server;
using Npgsql;

namespace NewDay.DemoData.Tests;

/// <summary>The PostgreSQL 17 server of the <c>local</c> tests (Testcontainers; one database per test, never shared).</summary>
public sealed class DemoPostgres : PostgresFixture, IAsyncLifetime;

/// <summary>
/// A dev database as a laptop has it after <c>aspire run</c> (docs/specs/demo-data.md 1.2): the shipped server
/// (<see cref="ServerApp"/>, Testing, fixed exchange rates, no network) started once on a fresh database, so its
/// migrations, the dev identity seed and the Demo OÜ seed ran, then stopped (its subscriber leases released).
/// The readers below read the kernel's tables directly: the truth, not the engine's opinion of it.
/// </summary>
internal sealed class DevDatabase
{
    private DevDatabase(string connectionString, string erasureLog)
    {
        ConnectionString = connectionString;
        ErasureLogDirectory = erasureLog;
    }

    public string ConnectionString { get; }

    public string ErasureLogDirectory { get; }

    /// <summary>The configuration the server ran with that the embedded host must share (spec 1.2: the same erasure log).</summary>
    public IReadOnlyList<string> HostArguments => [$"--PersonalData:ErasureLogDirectory={ErasureLogDirectory}"];

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Creates the database, runs the server's seed on it, then <paramref name="given"/> with the server's services, and stops the server.</summary>
    public static async Task<DevDatabase> CreateAsync(DemoPostgres postgres, Func<IServiceProvider, Task>? given = null)
    {
        var db = new DevDatabase(
            await postgres.CreateDatabaseAsync(),
            Directory.CreateTempSubdirectory("newday-demo-erasure-").FullName);
        var server = await db.StartServerAsync();
        try
        {
            await db.WaitForSeedAsync();
            if (given is not null)
            {
                await given(server.Services);
            }
        }
        finally
        {
            await server.StopAsync(CancellationToken.None);
            await server.DisposeAsync();
        }

        return db;
    }

    /// <summary>Starts the shipped server on this database on a free loopback port (DD78 keeps it running).</summary>
    public async Task<WebApplication> StartServerAsync()
    {
        var app = ServerApp.Build(
        [
            "--environment=Testing",
            "--urls=http://127.0.0.1:0",
            $"--ConnectionStrings:{NewDayHost.DatabaseName}={ConnectionString}",
            "--ExchangeRates:UseFixed=true",
            "--" + ApiHost.PeriodEndPassOff,
            .. HostArguments,
        ]);
        await app.StartAsync(Ct);
        return app;
    }

    /// <summary>A <c>local</c> target on this database with the server's configuration.</summary>
    public LocalTarget Target() => new(ConnectionString, HostArguments);

    /// <summary>The small run's options on this database.</summary>
    public DemoOptions SmallRun(int parallel = 4) => Demo.SmallRun(parallel: parallel) with { Target = DemoTargetKind.Local, ConnectionString = ConnectionString };

    /// <summary>Waits until the server's seed has written Demo OÜ and stopped writing (three quiet checks in a row).</summary>
    private async Task WaitForSeedAsync()
    {
        var deadline = DateTime.UtcNow.AddMinutes(2);
        long last = -1;
        var quiet = 0;
        while (quiet < 3)
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException("The server's seed did not write Demo OÜ within two minutes.");
            }

            await Task.Delay(500, Ct);
            long count;
            try
            {
                count = await ScalarAsync<long>("SELECT count(*) FROM event WHERE company = @c", ("c", DevTenant.DemoCompanyId));
            }
            catch (PostgresException)
            {
                continue;
            }

            quiet = count > 0 && count == last ? quiet + 1 : 0;
            last = count;
        }
    }

    public async Task<T> ScalarAsync<T>(string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        return (T)(await command.ExecuteScalarAsync(Ct))!;
    }

    public async Task<IReadOnlyList<object?[]>> RowsAsync(string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(ConnectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        var rows = new List<object?[]>();
        await using var reader = await command.ExecuteReaderAsync(Ct);
        while (await reader.ReadAsync(Ct))
        {
            var row = new object?[reader.FieldCount];
            for (var i = 0; i < row.Length; i++)
            {
                row[i] = reader.IsDBNull(i) ? null : reader.GetValue(i);
            }

            rows.Add(row);
        }

        return rows;
    }

    /// <summary>Every row of the event table, all companies.</summary>
    public Task<long> EventCountAsync() => ScalarAsync<long>("SELECT count(*) FROM event");

    /// <summary>A company's events of one contract, in log order, as stored (sealed values stay sealed).</summary>
    public async Task<IReadOnlyList<JsonElement>> EventsAsync(Guid company, string contract) =>
        (await RowsAsync("SELECT data::text FROM event WHERE company = @c AND contract_name = @n ORDER BY position", ("c", company), ("n", contract)))
            .Select(r => JsonDocument.Parse((string)r[0]!).RootElement.Clone())
            .ToArray();

    /// <summary>A company's events as stored, in log order: (contract name, data as text).</summary>
    public async Task<IReadOnlyList<(string Contract, string Data)>> EventTextsAsync(Guid company) =>
        (await RowsAsync("SELECT contract_name, data::text FROM event WHERE company = @c ORDER BY position", ("c", company)))
            .Select(r => ((string)r[0]!, (string)r[1]!))
            .ToArray();

    /// <summary>SHA-256 over every event, journal entry and audit record of a company: equal means nothing of it changed.</summary>
    public async Task<string> CompanyHashAsync(Guid company)
    {
        var events = await RowsAsync("SELECT position, category, key, version, contract_name, data::text FROM event WHERE company = @c ORDER BY position", ("c", company));
        var entries = await RowsAsync("SELECT id, posting_date, document_no FROM journal_entry WHERE company = @c ORDER BY id", ("c", company));
        var audit = await RowsAsync("SELECT command_id, command_name FROM audit_record WHERE company = @c ORDER BY id", ("c", company));
        var text = string.Join("\n", events.Concat(entries).Concat(audit).Select(r => string.Join("|", r.Select(v => Convert.ToString(v, System.Globalization.CultureInfo.InvariantCulture)))));
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)));
    }

    /// <summary>A company's audit records in commit order.</summary>
    public async Task<IReadOnlyList<AuditRow>> AuditAsync(Guid company) =>
        (await RowsAsync(
            "SELECT command_id, plan_id, command_name, command::text, actor::text, on_behalf_of::text, provenance::text, committed_at FROM audit_record WHERE company = @c ORDER BY id",
            ("c", company)))
            .Select(r => new AuditRow(
                (Guid)r[0]!,
                (Guid)r[1]!,
                (string)r[2]!,
                JsonDocument.Parse((string)r[3]!).RootElement.Clone(),
                JsonDocument.Parse((string)r[4]!).RootElement.Clone(),
                r[5] is string obo ? JsonDocument.Parse(obo).RootElement.Clone() : null,
                JsonDocument.Parse((string)r[6]!).RootElement.Clone(),
                r[7] is DateTime dt ? new DateTimeOffset(DateTime.SpecifyKind(dt, DateTimeKind.Utc)) : (DateTimeOffset)r[7]!))
            .ToArray();

    /// <summary>A company's main-ledger journal lines with their entry's command, posting date and the account.</summary>
    public async Task<IReadOnlyList<LineRow>> JournalLinesAsync(Guid company) =>
        (await RowsAsync(
            "SELECT e.id, e.command_id, e.posting_date, l.account, l.amount FROM journal_entry e JOIN journal_line l ON l.entry_id = e.id WHERE e.company = @c AND l.ledger IS NULL ORDER BY e.id, l.line_no",
            ("c", company)))
            .Select(r => new LineRow((long)r[0]!, (Guid)r[1]!, r[2] is DateOnly d ? d : DateOnly.FromDateTime((DateTime)r[2]!), (string)r[3]!, (decimal)r[4]!))
            .ToArray();

    /// <summary>The identity store's tenants, as test setup (DD2): adds a tenant with this slug.</summary>
    public static async Task AddTenantAsync(IServiceProvider services, string slug)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<IdentityDbContext>();
        db.Tenants.Add(new TenantRecord { Id = Guid.NewGuid(), Slug = slug, Name = slug });
        await db.SaveChangesAsync(Ct);
    }

    /// <summary>A company of the dev tenant with a real-looking registration number, as test setup (DD6).</summary>
    public static async Task AddCompanyAsync(IServiceProvider services, Guid company, string name, string registrationNo)
    {
        var kernel = services.GetRequiredService<IKernel>();
        var context = new CommandContext(new TenantId(DevTenant.TenantId), new CompanyId(company), new Actor("test-setup", ActorKind.System), Provenance: new Provenance("Test setup"));
        var result = await kernel.ExecuteAsync(context, new CreateCompany(Guid.NewGuid(), company, name, registrationNo, "EUR", "EE", new DateOnly(2026, 1, 1)), Ct);
        Assert.True(result.Committed, "Test setup must commit: " + Demo.Canonical(result.Errors));
    }
}

/// <summary>One audit record as stored.</summary>
internal sealed record AuditRow(Guid CommandId, Guid PlanId, string CommandName, JsonElement Command, JsonElement Actor, JsonElement? OnBehalfOf, JsonElement Provenance, DateTimeOffset CommittedAt)
{
    public string ActorId => Prop(Actor, "id");

    public string ActorKind => Prop(Actor, "kind").ToLowerInvariant();

    /// <summary>A member read case-insensitively (the stored JSON's casing is the kernel's choice).</summary>
    public static string Prop(JsonElement e, string name) =>
        e.EnumerateObject().FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)).Value is { ValueKind: JsonValueKind.String or JsonValueKind.Number } v
            ? v.ToString()
            : throw new KeyNotFoundException($"No member '{name}' in {e}");

    public static JsonElement? Member(JsonElement e, string name) =>
        e.EnumerateObject().Where(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)).Select(p => (JsonElement?)p.Value).FirstOrDefault();
}

/// <summary>One main-ledger journal line as stored.</summary>
internal sealed record LineRow(long EntryId, Guid CommandId, DateOnly PostingDate, string Account, decimal Amount);

/// <summary>A run on any target: the engine's report and every send it made, simulations included.</summary>
internal sealed class TargetRun(DemoTarget target, DemoOptions options, DemoRunReport report, IReadOnlyList<Sent> sends)
{
    public DemoTarget Target { get; } = target;

    public DemoOptions Options { get; } = options;

    public DemoRunReport Report { get; } = report;

    public IReadOnlyList<Sent> Sends { get; } = sends;

    public IReadOnlyList<Sent> Executions => Sends.Where(s => s.Mode == ExecutionMode.Execute).ToArray();

    public IReadOnlyList<Sent> Committed => Executions.Where(s => s.Result.Committed).ToArray();

    public IReadOnlyList<DemoPlan> Plans => Committed.Select(s => s.Plan).ToArray();

    public PlanLog Log => new(Plans);

    public Guid Company => Report.Company.Value;

    public static async Task<TargetRun> RunAsync(DemoOptions options, DemoTarget target, DemoRunSettings settings, DemoPlanInterceptor? intercept = null, CancellationToken? cancellationToken = null)
    {
        var (report, sends) = await Demo.RecordAsync(options, target, settings, intercept, cancellationToken);
        return new TargetRun(target, options, report, sends);
    }

    public TargetRun AssertComplete()
    {
        Assert.True(
            Report.Status == DemoRunStatus.Complete,
            $"The run ended {Report.Status}: {(Report.Error is null ? "no error" : Demo.Canonical(Report.Error))}");
        return this;
    }

    /// <summary>Fails unless the run was refused before its first plan with <paramref name="code"/>.</summary>
    public TypedError AssertRefusedBeforeAnyPlan(string code)
    {
        Assert.Equal(DemoRunStatus.Failed, Report.Status);
        var error = Assert.IsType<TypedError>(Report.Error);
        Assert.True(error.Code == code, $"Expected {code}, got {Demo.Canonical(error)}");
        Assert.Empty(Sends);
        Assert.Null(Report.Fingerprints);
        return error;
    }

    /// <summary>Every number each committed step drew, by command id (DD15).</summary>
    public IReadOnlyDictionary<Guid, string> Outcomes =>
        Committed.GroupBy(s => s.Plan.Plan.PlanId).Select(g => g.Last()).ToDictionary(
            s => s.Plan.Plan.PlanId,
            s => Demo.Canonical(new { committed = s.Result.Committed, steps = s.Result.Steps.Select(st => new { id = st.Command.CommandId, numbers = st.Numbers }).ToArray() }));
}
