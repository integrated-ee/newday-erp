using NewDay.Kernel.Tests.Toy;
using Npgsql;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;
using static NewDay.Kernel.Postgres.Tests.ToyCustomerModule;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// #29 and #28 on PostgreSQL: the record change log is append-only in the database itself, and records
/// and sync projection rows take part in two-phase validation like streams: a change committed by
/// another app server between the phases reruns the plan on the new version, so no update is lost.
/// </summary>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class RecordConcurrencyTests(PostgresServer server) : IAsyncDisposable
{
    private const string RestrictViolation = "23001";

    private readonly Interference _interference = new();
    private PostgresKernel? _kernel;
    private PostgresKernel? _other;

    private static Guid Id() => Guid.NewGuid();

    public async ValueTask DisposeAsync()
    {
        if (_kernel is not null)
        {
            await _kernel.DisposeAsync();
        }

        if (_other is not null)
        {
            await _other.DisposeAsync();
        }
    }

    /// <summary>The kernel under test (with the hook) and another kernel on the same database.</summary>
    private async Task<(PostgresKernel Kernel, PostgresKernel Other)> StartAsync()
    {
        var connectionString = await server.CreateDatabaseAsync();
        _other = await PostgresKernel.CreateAsync(connectionString, PartTwoModules.All(), null, Ct);
        _kernel = await PostgresKernel.CreateAsync(connectionString, PartTwoModules.All(), new PostgresKernelOptions { Hooks = _interference.Hooks }, Ct);
        return (_kernel, _other);
    }

    private Task<ExecutionResult> ExecuteInterferedAsync(PostgresKernel kernel, Command command, Func<CancellationToken, Task> between)
    {
        _interference.Target = command.CommandId;
        _interference.Action = between;
        return kernel.ExecuteAsync(Ctx, CommandPlan.Of(command), Ct);
    }

    [Theory]
    [InlineData("UPDATE")]
    [InlineData("DELETE")]
    [InlineData("TRUNCATE")]
    public async Task The_record_change_log_cannot_be_updated_deleted_or_truncated(string statement)
    {
        // [SCENARIO] #29 + K5: earlier versions are the audit trail of master data and the source of
        // set-back; the database refuses to rewrite them (SQLSTATE 23001) even for a connection that
        // bypasses the kernel, and the versions stay as they were.
        var connectionString = await server.CreateDatabaseAsync();
        await using (var kernel = await PostgresKernel.CreateAsync(connectionString, PartTwoModules.All(), null, Ct))
        {
            await kernel.GivenAsync(new CreateToyCustomer(Id(), "K1", "Acme", null, 14), new ExtendPaymentDays(Id(), "K1", 1));
        }

        await using var dataSource = NpgsqlDataSource.Create(connectionString);
        await using var countQuery = dataSource.CreateCommand("SELECT count(*) FROM record_version");
        var rows = (long)(await countQuery.ExecuteScalarAsync(Ct))!;
        Assert.Equal(2, rows);
        await using var columnQuery = dataSource.CreateCommand(
            "SELECT column_name FROM information_schema.columns WHERE table_schema = ANY (current_schemas(false)) AND table_name = 'record_version' " +
            "AND is_identity = 'NO' AND is_generated = 'NEVER' ORDER BY ordinal_position DESC LIMIT 1");
        var column = (string)(await columnQuery.ExecuteScalarAsync(Ct))!;
        var sql = statement switch
        {
            "UPDATE" => $"UPDATE record_version SET \"{column}\" = \"{column}\"",
            "DELETE" => "DELETE FROM record_version",
            _ => "TRUNCATE record_version CASCADE",
        };

        await using var attempt = dataSource.CreateCommand(sql);
        var refused = await Assert.ThrowsAsync<PostgresException>(() => attempt.ExecuteNonQueryAsync(Ct));

        Assert.True(refused.SqlState == RestrictViolation, $"'{sql}' must fail with 23001, but failed with {refused.SqlState}: {refused.MessageText}");
        await using var recount = dataSource.CreateCommand("SELECT count(*) FROM record_version");
        Assert.Equal(rows, (long)(await recount.ExecuteScalarAsync(Ct))!);
    }

    [Fact]
    public async Task Two_concurrent_updates_of_one_record_commit_as_consecutive_versions_with_no_lost_update()
    {
        // [SCENARIO] #29 + K7: our "extend payment days by 5" is decided on version 1 (14 days); before
        // it commits, another app server extends by 7 (version 2, 21 days). Saving our decision as is
        // would lose that change. The kernel must rerun ours on version 2 and commit version 3 with 26.
        var (kernel, other) = await StartAsync();
        var create = new CreateToyCustomer(Id(), "K1", "Acme", null, 14);
        await other.GivenAsync(create);
        var competing = new ExtendPaymentDays(Id(), "K1", 7);
        var ours = new ExtendPaymentDays(Id(), "K1", 5);
        var reruns = kernel.Reruns;

        var result = await ExecuteInterferedAsync(kernel, ours, ct => other.GivenAsync(competing));

        Assert.True(result.Committed, Canon.Json(result.Errors));
        Assert.True(kernel.Reruns > reruns, "A record read in phase 1 that changed before phase 2 must rerun the plan.");
        Assert.Equal([new SavedRecord(Customer("K1"), 3, new ToyCustomer("Acme", null, 26))], result.Records);
        var versions = await kernel.ReadRecordVersionsAsync(Ctx.Tenant, Customer("K1"), Ct);
        Assert.Equal([1L, 2L, 3L], versions.Select(v => v.Version));
        Assert.Equal([create.CommandId, competing.CommandId, ours.CommandId], versions.Select(v => v.CommandId));
        Assert.Equal([14, 21, 26], versions.Select(v => ((ToyCustomer)v.State).PaymentDays));
        Assert.Equal(new StreamSnapshot(new ToyCustomer("Acme", null, 26), 3), await kernel.LoadAsync(Customer("K1"), Ct));
    }

    [Fact]
    public async Task An_update_racing_a_set_back_is_decided_again_on_the_restored_version()
    {
        // [SCENARIO] #29 + K7: whole-state saves are only safe because the read set covers the record.
        // Our "+1 day" is decided on version 2 of K1 (24 days); another server's set-back to version 1
        // (14 days) commits in between. Our rerun must see version 3 and save version 4 with 15 days.
        var (kernel, other) = await StartAsync();
        await other.GivenAsync(new CreateToyCustomer(Id(), "K1", "Acme", null, 14), new ExtendPaymentDays(Id(), "K1", 10));
        var restore = new RestoreRecordVersion(Id(), "toy-customer/K1", 1);
        var ours = new ExtendPaymentDays(Id(), "K1", 1);

        var result = await ExecuteInterferedAsync(kernel, ours, ct => other.GivenAsync(restore));

        Assert.True(result.Committed, Canon.Json(result.Errors));
        Assert.Equal([new SavedRecord(Customer("K1"), 4, new ToyCustomer("Acme", null, 15))], result.Records);
        var versions = await kernel.ReadRecordVersionsAsync(Ctx.Tenant, Customer("K1"), Ct);
        Assert.Equal([14, 24, 14, 15], versions.Select(v => ((ToyCustomer)v.State).PaymentDays));
    }

    [Fact]
    public async Task A_sync_row_changed_between_the_phases_reruns_a_command_that_read_it()
    {
        // [SCENARIO] #28 + K7: a sync row is read like a stream. Our credit check decides on A's row
        // (400 used); another server's invoice folds 300 more into it before we commit. Our check must
        // rerun and record what it would see now (700 used, 2 invoices).
        var (kernel, other) = await StartAsync();
        await other.GivenAsync(ToyInvoiceSeries(), new OpenAccount(Id(), "A", "Alice"), new IssueInvoice(Id(), "A", 400m));
        var reruns = kernel.Reruns;

        var result = await ExecuteInterferedAsync(kernel, new CheckCredit(Id(), "A"), ct => other.GivenAsync(new IssueInvoice(Id(), "A", 300m)));

        Assert.True(result.Committed, Canon.Json(result.Errors));
        Assert.True(kernel.Reruns > reruns, "A sync row read in phase 1 that changed before phase 2 must rerun the plan.");
        Assert.Equal(new CreditChecked("A", 700m, 2), Assert.Single(result.Events).Event);
        Assert.Equal(new StreamSnapshot(new ToyCreditUsed("A", 700m, 2), 2), await kernel.LoadAsync(ToyCreditModule.Used("A"), Ct));
    }

    [Fact]
    public async Task Two_concurrent_invoices_cannot_take_an_account_over_its_credit_limit()
    {
        // [SCENARIO] #28: two commands changing the same sync row conflict like two writers of one
        // stream. Each 600 invoice fits the 1000 limit alone; ours is decided on 0 used, the other commits
        // in between. Ours must be decided again and refused, so credit used stays 600, never 1200.
        var (kernel, other) = await StartAsync();
        await other.GivenAsync(ToyInvoiceSeries(), new OpenAccount(Id(), "A", "Alice"));

        var result = await ExecuteInterferedAsync(kernel, new IssueInvoice(Id(), "A", 600m), ct => other.GivenAsync(new IssueInvoice(Id(), "A", 600m)));

        Assert.False(result.Committed);
        Assert.Equal(ToyCreditModule.LimitExceeded, Assert.Single(result.Errors).Code);
        Assert.Equal(new StreamSnapshot(new ToyCreditUsed("A", 600m, 1), 1), await kernel.LoadAsync(ToyCreditModule.Used("A"), Ct));
        Assert.Equal(1, await kernel.LastSequenceAsync(Ctx.Company, ToyModule.InvoiceSeries, Ct));
    }
}
