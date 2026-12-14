using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using NewDay.Contracts;
using NewDay.Host;
using NewDay.Host.Identity;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Localization.EU;
using NewDay.Modules.Finance;
using NewDay.Modules.Payments;
using NewDay.Modules.Purchasing;
using NewDay.Modules.Sales;
using Npgsql;
using static NewDay.Host.Tests.Identity.ReadSurface;

namespace NewDay.Host.Tests;

/// <summary>
/// Spec currencies §8 (#740, #741) on the host and on PostgreSQL: decision 8 (the host registers
/// <see cref="ScheduleQueueSource"/> next to the schedule worker) and X78, X86 and X91 against rows the old kernel
/// wrote: an old <c>schedule.run-recorded</c> event, its <c>schedule.record-run</c> audit record and
/// <c>command_log</c> row, run state and run row, with the message and suggestion as stored, no
/// <c>scheduleVersion</c>, and no <c>schedule.open-refusals</c> index yet. The old rows are made the way the spec says:
/// the kernel commits the refusal, then SQL puts the rows back into their old shape (triggers off for that session).
/// The next start reads them as they are; a rebuild changes the run state not at all and only adds
/// <c>storedErrors</c> to the run row. Needs Docker (except the registration test).
/// </summary>
public sealed class ScheduleRefusalHostTests(Postgres postgres) : IClassFixture<Postgres>
{
    private const string Bill = "bill-ct-m";
    private const string MariMaasikas = "Mari Maasikas";
    private const string OldMessage = "Customer Mari Maasikas is blocked: no new invoices.";
    private const string OldReason = "Unblock the customer if new invoices are allowed again.";
    private const string OldText = "customer.blocked (customerId): " + OldMessage;

    private static readonly DateTimeOffset Occurrence = new(2026, 11, 11, 4, 0, 0, TimeSpan.Zero);

    private static readonly TenantId Tenant = new(DevTenant.TenantId);

    private static readonly CompanyId Company = new(Demo);

    private static readonly TypedError Blocked = new(
        "customer.blocked", OldMessage, "customerId", "customer-not-blocked", new SuggestedCommand("customer.update", OldReason));

    /// <summary>The old error as the kernel before #741 stored it: the whole typed error.</summary>
    private const string OldErrorsJson =
        """[{"code":"customer.blocked","message":"Customer Mari Maasikas is blocked: no new invoices.","field":"customerId","rule":"customer-not-blocked","suggestion":{"command":"customer.update","reason":"Unblock the customer if new invoices are allowed again."},"args":null}]""";

    private static readonly StoredError OldStored = new("customer.blocked", "customerId", "customer-not-blocked", null, "customer.update");

    private static IModule[] Modules() =>
        [
            new FinanceModule(), new SalesModule(), new PurchasingModule(), new PaymentsModule(), new PurchasePaymentsModule(),
            new EuLocalizationModule(), new EstonianLocalizationModule(), new SchedulerModule(),
        ];

    // ==== Decision 8: registration ======================================================================================================

    [Fact]
    public async Task Decision_8_the_host_with_a_database_registers_exactly_one_schedule_queue_source()
    {
        var builder = NewDayHost.CreateBuilder(
            ["--environment=Testing", $"--ConnectionStrings:{NewDayHost.DatabaseName}=Host=127.0.0.1;Port=1;Database=none;Username=x;Password=y;Timeout=2"],
            [.. Modules()]);
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton<IKernel>(new InMemoryKernel(Modules()));
        await using var app = builder.Build();

        var sources = app.Services.GetServices<IQueueSource>().OfType<ScheduleQueueSource>().ToArray();

        Assert.Single(sources);
    }

    // ==== X78, X86, X91 on PostgreSQL ==================================================================================================

    private static CommandContext Scheduler => new(Tenant, Company, ScheduleRunner.SystemActor);

    private static CreateSchedule BillSchedule() => new(
        Guid.NewGuid(),
        Bill,
        "Bill CT-M",
        [new ScheduledStep("currency.set-exchange-rate", JsonElement.Parse("""{"currency":"USD","validFrom":"2026-11-01","rate":0.95}"""))],
        new Recurrence("0 6 * * *", "Europe/Tallinn"));

    private static async Task<int> ExecuteSqlAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        return await command.ExecuteNonQueryAsync(Ct);
    }

    private static async Task<string[]> TextsAsync(string connectionString, string sql)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var rows = new List<string>();
        while (await reader.ReadAsync(Ct))
        {
            rows.Add(reader.IsDBNull(0) ? "null" : reader.GetString(0));
        }

        return [.. rows];
    }

    /// <summary>Rewrites one kind of row with triggers off for the session (the append-only tables refuse updates).</summary>
    private static async Task OldShapeAsync(string connectionString, string what, string update)
    {
        var changed = await ExecuteSqlAsync(connectionString, "SET session_replication_role = replica; " + update + "; SET session_replication_role = origin;");
        Assert.True(changed >= 1, $"Test setup: the {what} must be rewritten to its old shape; {changed} rows changed.");
    }

    private static string RunKey => Schedules.Runs(Company, Bill).Key;

    /// <summary>The rows whose bytes must never change: the event, the audit record and the command_log row.</summary>
    private static async Task<string[]> OldRowBytesAsync(string connectionString) =>
        [
            .. await TextsAsync(connectionString, $"SELECT data::text FROM event WHERE category = '{Schedules.RunCategory}' AND key = '{RunKey}' ORDER BY position"),
            .. await TextsAsync(connectionString, "SELECT command::text FROM audit_record WHERE command_name = 'schedule.record-run' ORDER BY id"),
            .. await TextsAsync(connectionString, "SELECT command::text FROM command_log WHERE contract_name = 'schedule.record-run' ORDER BY committed_at, command_id"),
        ];

    private static ReadScope Scope(PostgresKernel kernel) =>
        new(Tenant, Company, kernel, new InMemoryKernel(Modules()), new ExplainService(kernel.Catalog, kernel));

    private static async Task<ScheduleView> ViewAsync(PostgresKernel kernel)
    {
        var record = Assert.Single(kernel.Catalog.RecordReads, r => r.Entity == ScheduleReadNames.Schedule);
        var snapshot = await record.Read(Scope(kernel), Bill, Ct);
        return Assert.IsType<ScheduleView>(snapshot?.Values);
    }

    private static async Task<ScheduleRunRow> RowAsync(PostgresKernel kernel)
    {
        var query = Assert.Single(kernel.Catalog.Queries, q => q.Name == ScheduleReadNames.RunList);
        var page = await query.Read(Scope(kernel), new QueryRequest(new Dictionary<string, string> { ["schedule"] = Bill }, null, 100), Ct);
        return Assert.IsType<ScheduleRunRow>(Assert.Single(page.Rows));
    }

    /// <summary>A database holding X78's old refusal of <c>bill-ct-m</c> (company and schedule committed by this kernel).</summary>
    private async Task<string> OldDatabaseAsync()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        await using (var kernel = await PostgresKernel.CreateAsync(connectionString, Modules(), cancellationToken: Ct))
        {
            await GivenAsync(kernel, Demo, EstonianDemoCompany.Plan(Demo, 2026));
            await GivenAsync(kernel, Demo, BillSchedule());
            var record = new RecordScheduleRun(Guid.NewGuid(), Bill, Occurrence, ScheduleRunOutcome.Refused, Schedules.PlanId(Tenant, Company, Bill, Occurrence), [ScheduleRunError.Of(Blocked)]);
            var result = await kernel.ExecuteAsync(Scheduler, CommandPlan.Of(record), Ct);
            Assert.True(result.Committed, "Test setup: the refusal must be recorded; got " + KernelJson.Canonical(result.Errors));
        }

        await OldShapeAsync(connectionString, "event", $"UPDATE event SET data = jsonb_set(data - 'scheduleVersion', '{{errors}}', '{OldErrorsJson}'::jsonb) WHERE category = '{Schedules.RunCategory}' AND key = '{RunKey}'");
        await OldShapeAsync(connectionString, "audit record", $"UPDATE audit_record SET command = jsonb_set(command, '{{errors}}', '{OldErrorsJson}'::jsonb) WHERE command_name = 'schedule.record-run'");
        await OldShapeAsync(connectionString, "command_log row", $"UPDATE command_log SET command = jsonb_set(command, '{{errors}}', '{OldErrorsJson}'::jsonb) WHERE contract_name = 'schedule.record-run'");
        await OldShapeAsync(connectionString, "run state", $"UPDATE stream SET state = jsonb_set(state - 'lastScheduleVersion' - 'refusedSince', '{{lastErrors}}', '{OldErrorsJson}'::jsonb) WHERE category = '{Schedules.RunCategory}' AND key = '{RunKey}'");
        await OldShapeAsync(connectionString, "run row", $"UPDATE stream SET state = jsonb_set(state - 'storedErrors', '{{errors}}', to_jsonb('{OldText}'::text)) WHERE category = 'schedule.run-row' AND key LIKE '{RunKey}:%'");
        await ExecuteSqlAsync(connectionString, $"DELETE FROM list_index_entry WHERE index_name = '{ScheduleReadNames.OpenRefusals}'; DELETE FROM list_index WHERE name = '{ScheduleReadNames.OpenRefusals}';");
        return connectionString;
    }

    [Fact]
    public async Task X78_a_start_without_a_rebuild_reads_the_old_rows_as_they_are_and_changes_no_byte()
    {
        var connectionString = await OldDatabaseAsync();
        var bytes = await OldRowBytesAsync(connectionString);
        Assert.Equal(3, bytes.Length);
        Assert.All(bytes, b => Assert.Contains(MariMaasikas, b, StringComparison.Ordinal));

        await using var kernel = await PostgresKernel.CreateAsync(connectionString, Modules(), cancellationToken: Ct);

        // The event reads with its message and suggestion; the audit record's command too.
        var recorded = Assert.IsType<ScheduleRunRecorded>(Assert.Single(await kernel.ReadStreamAsync(Tenant, Schedules.Runs(Company, Bill), Ct)).Event);
        var old = Assert.Single(recorded.Errors);
        Assert.Equal((OldMessage, "customer.update", OldReason), (old.Message, old.Suggestion?.Command, old.Suggestion?.Reason));
        Assert.Null(recorded.ScheduleVersion);
        Assert.Equal(OldStored, old.Stored);

        // The view: lastStoredErrors from the state; lastErrors as before. The old run row has no storedErrors.
        var view = await ViewAsync(kernel);
        Assert.Equal(OldText, view.LastErrors);
        Assert.Equal([OldStored], view.LastStoredErrors);
        var row = await RowAsync(kernel);
        Assert.Equal(OldText, row.Errors);
        Assert.True(row.StoredErrors is null or { Count: 0 }, "The old run row has no storedErrors before a rebuild.");
        var state = await kernel.StateAsync<ScheduleRunState>(Schedules.Runs(Company, Bill), Ct);
        Assert.NotNull(state);
        Assert.Equal((null, null), (state.LastScheduleVersion, state.RefusedSince));

        // X86 on PostgreSQL: the queue item of the old record, created at its occurrence (no RefusedSince).
        var items = await new ScheduleQueueSource(ErrorTexts.For(kernel.Catalog)).ItemsAsync(Scope(kernel), Ct);
        var item = Assert.Single(items);
        Assert.Equal(
            new QueueItemResponse("schedule:bill-ct-m", "Schedule Bill CT-M did not run: The customer is blocked.", "customer.update", new QueueActor("system", "Scheduler"), Occurrence, "waiting"),
            item);

        // Reading changed no byte.
        Assert.Equal(bytes, await OldRowBytesAsync(connectionString));
    }

    [Fact]
    public async Task X78_X91_a_rebuild_keeps_the_run_state_and_the_rows_bytes_and_the_old_run_row_gains_stored_errors()
    {
        var connectionString = await OldDatabaseAsync();
        var bytes = await OldRowBytesAsync(connectionString);
        await using var kernel = await PostgresKernel.CreateAsync(connectionString, Modules(), cancellationToken: Ct);
        var stateBefore = KernelJson.Canonical(await kernel.StateAsync<ScheduleRunState>(Schedules.Runs(Company, Bill), Ct));
        var rowBefore = await RowAsync(kernel);

        await kernel.RebuildProjectionsAsync(Ct);

        Assert.Equal(stateBefore, KernelJson.Canonical(await kernel.StateAsync<ScheduleRunState>(Schedules.Runs(Company, Bill), Ct)));
        var rowAfter = await RowAsync(kernel);
        Assert.Equal(rowBefore with { StoredErrors = null }, rowAfter with { StoredErrors = null });
        Assert.True(rowBefore.StoredErrors is null or { Count: 0 }, "The old run row has no storedErrors before the rebuild.");
        Assert.Equal([OldStored], rowAfter.StoredErrors ?? []);
        Assert.Equal(OldText, rowAfter.Errors);
        Assert.Equal([OldStored], (await ViewAsync(kernel)).LastStoredErrors);
        Assert.Equal(bytes, await OldRowBytesAsync(connectionString));
        Assert.Equal(
            Occurrence,
            Assert.Single(await new ScheduleQueueSource(ErrorTexts.For(kernel.Catalog)).ItemsAsync(Scope(kernel), Ct)).CreatedAt);
    }

    [Fact]
    public async Task X91_replay_of_old_and_new_records_equals_the_stored_states_and_a_new_refusal_after_the_old_one_continues_nothing_unstamped()
    {
        var connectionString = await OldDatabaseAsync();
        await using var kernel = await PostgresKernel.CreateAsync(connectionString, Modules(), cancellationToken: Ct);
        var next = Occurrence.AddDays(1);
        var record = new RecordScheduleRun(Guid.NewGuid(), Bill, next, ScheduleRunOutcome.Refused, Schedules.PlanId(Tenant, Company, Bill, next), [ScheduleRunError.Of(Blocked)]);
        var result = await kernel.ExecuteAsync(Scheduler, CommandPlan.Of(record), Ct);
        Assert.True(result.Committed, KernelJson.Canonical(result.Errors));

        var stored = await kernel.StreamsAsync(Ct);
        var replayed = await kernel.ReplayAsync(Ct);
        var stream = Schedules.Runs(Company, Bill);

        Assert.Equal(KernelJson.Canonical(stored[stream].State), KernelJson.Canonical(replayed[stream].State));
        var state = Assert.IsType<ScheduleRunState>(stored[stream].State);
        Assert.Equal([OldStored], state.LastErrors.Select(e => e.Stored));
        Assert.Null(state.LastErrors[0].Message);
        Assert.Equal(1L, state.LastScheduleVersion);
        // The old record has no stamp, so the new refusal (stamp 1) starts a new streak (decision 6).
        Assert.Equal(next.ToString("O", CultureInfo.InvariantCulture), state.RefusedSince?.ToString("O", CultureInfo.InvariantCulture));
    }
}
