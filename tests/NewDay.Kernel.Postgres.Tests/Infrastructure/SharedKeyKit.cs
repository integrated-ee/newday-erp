using System.Globalization;
using System.Text;
using NewDay.Kernel.Testing;
using Npgsql;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;

namespace NewDay.Kernel.Postgres.Tests;

// The test kit of docs/specs/provenance-shared-key.md (#811): a kernel with its key store, the contexts and texts of the
// scenarios, the stored copies of a provenance text on PostgreSQL, and the old nested form as a server before #811
// stored it (rows put there by the test as the superuser with the append-only triggers off, as the spec says).

/// <summary>A kernel of the shared-key scenarios with its key store and, on PostgreSQL, its databases.</summary>
/// <param name="kernel">The kernel and what the personal-data tests inspect next to it.</param>
/// <param name="keys">The key store the kernel uses.</param>
/// <param name="connectionString">The tenant database; null on the in-memory kernel.</param>
/// <param name="keysConnectionString">The key database; null on the in-memory kernel.</param>
/// <param name="restart">Starts another kernel on the same databases with the same erasure log; null in memory.</param>
public sealed class SharedKeyKernel(
    PdKernel kernel,
    IPersonalDataKeyStore keys,
    string? connectionString,
    string? keysConnectionString,
    Func<Task<SharedKeyKernel>>? restart) : IAsyncDisposable
{
    public PdKernel Pd => kernel;

    public IKernelUnderTest Under => kernel.Under;

    public IKernel Kernel => kernel.Kernel;

    public IPersonalDataKeyStore Keys => keys;

    /// <summary>The tenant database; null on the in-memory kernel.</summary>
    public string? ConnectionString => connectionString;

    /// <summary>The key database; null on the in-memory kernel.</summary>
    public string? KeysConnectionString => keysConnectionString;

    /// <summary>A freshly started kernel on the same databases (another app server, or the next start): PostgreSQL only.</summary>
    public Task<SharedKeyKernel> RestartAsync() =>
        restart?.Invoke() ?? throw new InvalidOperationException("Only a PostgreSQL kernel starts again on its databases.");

    public ValueTask DisposeAsync() => kernel.DisposeAsync();
}

/// <summary>Starts a fresh kernel (a new tenant database on PostgreSQL) with the personal-data and group toy modules.</summary>
public interface ISharedKeyKernelFactory
{
    /// <param name="clock">The kernel's clock.</param>
    /// <param name="footprint">The plan footprint limit; null for the default.</param>
    /// <param name="hooks">PostgreSQL test hooks; the in-memory kernel has no phases and ignores them.</param>
    Task<SharedKeyKernel> StartAsync(PdClock clock, int? footprint = null, KernelTestHooks? hooks = null);
}

public sealed class InMemorySharedKeyKernelFactory : ISharedKeyKernelFactory
{
    public Task<SharedKeyKernel> StartAsync(PdClock clock, int? footprint = null, KernelTestHooks? hooks = null)
    {
        var keys = new InMemoryPersonalDataKeyStore();
        var log = new InMemoryPersonalDataErasureLog();
        var catalog = ModuleCatalog.Build(PdGroupModule.WithPeople());
        var kernel = footprint is { } limit
            ? new InMemoryKernel(catalog, clock, keys, log) { MaxPlanFootprint = limit }
            : new InMemoryKernel(catalog, clock, keys, log);
        var pd = new PdKernel(
            new InMemoryUnderTest(kernel),
            log,
            (subject, kind) => keys.StatusAsync(Ctx.Tenant, subject, kind, Ct),
            _ => Task.FromResult<PdSaleRow?>(null));
        return Task.FromResult(new SharedKeyKernel(pd, keys, null, null, null));
    }
}

public sealed class PostgresSharedKeyKernelFactory(PostgresServer server) : ISharedKeyKernelFactory
{
    public async Task<SharedKeyKernel> StartAsync(PdClock clock, int? footprint = null, KernelTestHooks? hooks = null) =>
        await StartOnAsync(await server.CreateDatabaseAsync(), clock, new InMemoryPersonalDataErasureLog(), footprint, hooks);

    /// <summary>Starts a kernel on a tenant database; one erasure log per database (the database records its head).</summary>
    /// <param name="connectionString">The tenant database.</param>
    /// <param name="clock">The kernel's clock.</param>
    /// <param name="log">The database's erasure log.</param>
    /// <param name="footprint">The plan footprint limit; null for the default.</param>
    /// <param name="hooks">Test hooks of this kernel only (a restart gets none).</param>
    /// <param name="keys">A key store shared with other databases; null for the database's own default one.</param>
    public static async Task<SharedKeyKernel> StartOnAsync(
        string connectionString,
        PdClock clock,
        InMemoryPersonalDataErasureLog log,
        int? footprint = null,
        KernelTestHooks? hooks = null,
        (IPersonalDataKeyStore Store, string ConnectionString)? keys = null)
    {
        var options = new PostgresKernelOptions
        {
            Time = clock,
            ErasureLog = log,
            Hooks = hooks,
            PersonalDataKeys = keys?.Store,
            MaxPlanFootprint = footprint ?? CommandPlan.DefaultMaxPlanFootprint,
        };
        var kernel = await PostgresKernel.CreateAsync(connectionString, PdGroupModule.WithPeople(), options, Ct);
        var keysConnectionString = keys?.ConnectionString ?? PostgresPersonalDataKeyStore.DefaultConnectionString(connectionString);
        IPersonalDataKeyStore store = keys?.Store ?? await PostgresPersonalDataKeyStore.CreateAsync(keysConnectionString, Ct);
        var pd = new PdKernel(
            new PostgresUnderTest(kernel, connectionString),
            log,
            (subject, kind) => store.StatusAsync(Ctx.Tenant, subject, kind, Ct),
            _ => Task.FromResult<PdSaleRow?>(null));
        return new SharedKeyKernel(pd, store, connectionString, keysConnectionString, () => StartOnAsync(connectionString, clock, log, footprint, null, keys));
    }
}

/// <summary>The data, contexts and reads of the shared-key scenarios.</summary>
public static class SharedKeyData
{
    public const string Erased = ErasedPersonalData.Placeholder;

    public const PersonalDataKeyKind Master = PersonalDataKeyKind.Master;

    public const PersonalDataKeyKind Document = PersonalDataKeyKind.Document;

    /// <summary>A fourth person of the random scenarios.</summary>
    public static readonly Guid D4 = new("00000000-0000-4000-8000-000000000d04");

    /// <summary>"The reason R100": exactly 100 ASCII characters.</summary>
    public static readonly string R100 = "Refund agreed with every person billed in this group posting, see ticket 811".PadRight(100, '.');

    public static RegisterPerson RegisterD4() => new(PdData.Id(), D4, "Toomas Tamm", null, null, null, PdData.Segment);

    /// <summary>The i-th person of the scenarios with many people.</summary>
    public static Guid Person(int i) => new(string.Create(CultureInfo.InvariantCulture, $"00000000-0000-4000-8000-0000{i:D8}"));

    /// <summary>The rule of PSK14: agents' <c>pd-test.post-group</c> needs approval.</summary>
    public static UpdatePolicy ApprovalRule(Guid? commandId = null) =>
        new(commandId ?? PdData.Id(), [new PolicyRule("refunds", ActorKind.Agent, "pd-test.post-group", AutonomyLevel.ApprovalRequired)]);

    /// <summary>A provenance with a reason and one e-mail source per label.</summary>
    public static Provenance Because(string reason, params string[] labels) =>
        new(reason, [.. labels.Select((label, i) => new SourceReference("email", string.Create(CultureInfo.InvariantCulture, $"msg-811-{i}@example.test"), Label: label))]);

    /// <summary>The test person (signed in, as <see cref="Ctx"/>) giving a reason and labels.</summary>
    public static CommandContext Person(string reason, params string[] labels) => Ctx with { Provenance = Because(reason, labels) };

    /// <summary>The agent acting for Ann, giving a reason and labels: its post-group waits for approval under the rule.</summary>
    public static CommandContext Bot(string reason, params string[] labels) =>
        Ctx with { Actor = PolicyKit.BotActor, OnBehalfOf = PolicyKit.AnnActor, SignedInAt = null, Provenance = Because(reason, labels) };

    /// <summary>Cy, a person signed in now, who decides approvals (and gives the shared test reason).</summary>
    public static CommandContext Cy(PdClock clock) => Ctx with { Actor = PolicyKit.CyActor, OnBehalfOf = null, SignedInAt = clock.Now };

    /// <summary>A provenance's reason and labels as one line, for exact comparison.</summary>
    public static string Show(Provenance? provenance) =>
        provenance is null ? "(no provenance)" : Show(provenance.Reason ?? "(no reason)", [.. provenance.Sources.Select(s => s.Label ?? "(no label)")]);

    public static string Show(string reason, params string[] labels) => string.Join(" | ", new[] { reason }.Concat(labels));

    /// <summary>The length decision 2 gives for <paramref name="people"/> people and <paramref name="bytes"/> UTF-8 bytes.</summary>
    public static int ExpectedLength(int people, int bytes) => 6 + (65 * people) + (((4 * ((16 * ((bytes / 16) + 1)) + 16)) + 2) / 3);

    /// <summary>The shares part of a stored <c>pd2:</c> text, 64 characters each.</summary>
    public static string[] SharesOf(string stored)
    {
        var parts = stored.Split(':');
        Assert.True(parts.Length == 4 && parts[0] == "pd2", $"Not the shared form: {stored[..Math.Min(stored.Length, 24)]}…");
        Assert.Equal(0, parts[3].Length % 64);
        return [.. Enumerable.Range(0, parts[3].Length / 64).Select(i => parts[3].Substring(i * 64, 64))];
    }

    /// <summary>Registers the people, 50 to a plan.</summary>
    public static async Task RegisterAsync(SharedKeyKernel kernel, IEnumerable<Guid> people, int perPlan = 50)
    {
        foreach (var part in people.Chunk(perPlan))
        {
            var result = await kernel.Kernel.ExecuteAsync(
                Ctx,
                new CommandPlan(Guid.NewGuid(), [.. part.Select(p => (Command)new RegisterPerson(PdData.Id(), p, $"Person {p:N}", null, null, null, PdData.Segment))]),
                Ct);
            Assert.True(result.Committed, $"Registering people must commit: {Canon.Json(result.Errors)}");
        }
    }

    /// <summary>The agent proposes the group command; it must wait for approval.</summary>
    public static async Task<(Guid ApprovalId, Guid RequestId)> ProposeAsync(SharedKeyKernel kernel, PostGroup group, string reason, params string[] labels)
    {
        var proposed = await kernel.Kernel.ExecuteAsync(Bot(reason, labels), CommandPlan.Of(group), Ct);
        Assert.False(proposed.Committed, $"Given: the agent's post-group must wait for approval, not commit: {Canon.Json(proposed.Errors)}");
        Assert.Equal(AutonomyLevel.ApprovalRequired, proposed.Policy?.Level);
        Assert.NotNull(proposed.Policy?.ApprovalId);
        return (proposed.Policy.ApprovalId.Value, Approvals.RequestId(Ctx.Tenant, Ctx.Company, group.CommandId));
    }

    public static async Task ApproveAsync(SharedKeyKernel kernel, PdClock clock, Guid approvalId)
    {
        var approved = await kernel.Kernel.ExecuteAsync(Cy(clock), CommandPlan.Of(new ApproveApproval(PdData.Id(), approvalId)), Ct);
        Assert.True(approved.Committed, $"Cy's approval must commit: {Canon.Json(approved.Errors)}");
    }

    /// <summary>Erases each person (one plan each) as the signed-in data protection officer at <paramref name="at"/>.</summary>
    public static async Task EraseAsync(SharedKeyKernel kernel, PdClock clock, DateTimeOffset at, params Guid[] people)
    {
        clock.Now = at;
        foreach (var person in people)
        {
            var erased = await kernel.Kernel.ExecuteAsync(PdData.Person(clock), CommandPlan.Of(PdData.Erase(person)), Ct);
            Assert.True(erased.Committed, $"Erasing {person} must commit: {Canon.Json(erased.Errors)}");
        }
    }

    /// <summary>The audit record's reason and labels of a command, as an ordinary read gives them.</summary>
    public static async Task<string> AuditAsync(SharedKeyKernel kernel, Guid commandId) =>
        Show(Assert.Single(await kernel.Under.History.FindAuditAsync(Ctx.Tenant, [commandId], Ct)).Provenance);

    /// <summary>The activity log's first page, each command's reason and labels.</summary>
    public static async Task<Dictionary<Guid, string>> ActivityAsync(SharedKeyKernel kernel, int limit = 50)
    {
        var page = await kernel.Under.History.FindActivityAsync(Ctx.Tenant, Ctx.Company, ActivityQuery.All, limit, null, Ct);
        return page.Entries.GroupBy(e => e.Audit.CommandId).ToDictionary(g => g.Key, g => Show(g.First().Audit.Provenance));
    }

    /// <summary>
    /// What a waiting (or decided) approval's copies read: its state, its <c>approval.requested</c> event, the request's
    /// audit record and the request command that audit record keeps.
    /// </summary>
    public static async Task<string> ApprovalAsync(SharedKeyKernel kernel, Guid approvalId, Guid requestId)
    {
        var state = await kernel.Under.StateAsync<ApprovalState>(Approvals.Stream(Ctx.Company, approvalId));
        var requested = (await kernel.Under.LogAsync()).Select(e => e.Event).OfType<ApprovalRequested>().Single(e => e.ApprovalId == approvalId);
        var audit = Assert.Single(await kernel.Under.History.FindAuditAsync(Ctx.Tenant, [requestId], Ct));
        return Approval(Show(state?.Provenance), Show(requested.Provenance), Show(audit.Provenance), Show((audit.Command as RequestApproval)?.Provenance));
    }

    /// <summary>What <see cref="ApprovalAsync"/> gives when every copy reads <paramref name="shown"/>.</summary>
    public static string Approval(string shown) => Approval(shown, shown, shown, shown);

    private static string Approval(string state, string requested, string audit, string command) =>
        $"state: {state}\nevent: {requested}\nrequest audit: {audit}\nrequest command: {command}";

    /// <summary>One export item as a line, for exact comparison.</summary>
    public static string ExportLine(PersonalDataSubject subject, string source, string location, string contract, string member, string value, bool restricted) =>
        $"{subject} {source} {location} {contract} {member} = {value}{(restricted ? " (restricted)" : "")}";

    /// <summary>The export's items of approval texts (the request command and the requested event), as sorted lines.</summary>
    public static List<string> ApprovalItems(PersonalDataExportDocument document) =>
    [
        .. document.Items
            .Where(i => i.Contract is "approval.request" or "approval.requested")
            .Select(i => ExportLine(i.Subject, i.Source, i.Location, i.Contract, i.Member, i.Value, i.Restricted))
            .Order(StringComparer.Ordinal),
    ];

    /// <summary>A person's key as the key store holds it (created when missing).</summary>
    public static async Task<byte[]> KeyAsync(IPersonalDataKeyStore keys, Guid person, PersonalDataKeyKind kind)
    {
        var key = await keys.GetOrCreateAsync(Ctx.Tenant, PdModule.Subject(person), kind, Ct);
        Assert.True(key is not null, $"The key store must hold {kind} key of {person}.");
        return key.Material.ToArray();
    }

    /// <summary>A text as a server before #811 stored it for several people: sealed under each person's key in turn.</summary>
    public static async Task<string> OldNestedAsync(IPersonalDataKeyStore keys, string memberPath, string text, params (Guid Person, PersonalDataKeyKind Kind)[] people)
    {
        var value = text;
        foreach (var (person, kind) in people)
        {
            var key = await KeyAsync(keys, person, kind);
            value = PersonalDataCipher.Seal(key, kind, PdModule.Subject(person), memberPath, value);
        }

        return value;
    }

    /// <summary>A text in the shared form for the people, sealed with their keys from the key store.</summary>
    public static async Task<string> SharedFormAsync(IPersonalDataKeyStore keys, string memberPath, string text, params (Guid Person, PersonalDataKeyKind Kind)[] people)
    {
        var holders = new List<SharedKeyHolder>();
        foreach (var (person, kind) in people)
        {
            holders.Add(new SharedKeyHolder(PdModule.Subject(person), kind, await KeyAsync(keys, person, kind)));
        }

        return PersonalDataSharedCipher.Seal(memberPath, text, holders);
    }

    /// <summary>
    /// Stops a PostgreSQL scenario with many people before it starts when a text of two people is not stored in the
    /// shared form yet: the old nested form grows by a third per person and would not fit in memory there.
    /// </summary>
    public static async Task RequireSharedFormAsync(SharedKeyKernel kernel, Guid first, Guid second)
    {
        if (kernel.ConnectionString is not { } connectionString)
        {
            return;
        }

        var check = new PostGroup(PdData.Id(), [first], [second]);
        var result = await kernel.Kernel.ExecuteAsync(Person("Shared form check"), CommandPlan.Of(check), Ct);
        Assert.True(result.Committed, Canon.Json(result.Errors));
        var stored = await SharedKeyDb.ReadAsync(connectionString, StoredCopy.Audit(check.CommandId), TextAt.Reason) ?? "";
        Assert.True(
            stored.StartsWith(PersonalDataSharedCipher.Prefix, StringComparison.Ordinal),
            "A text of two people must be stored in the shared form (pd2:) before this scenario runs; the old nested form "
            + $"would grow beyond memory with its people. Stored: {stored[..Math.Min(stored.Length, 12)]}…");
    }
}

/// <summary>Where a provenance text sits in a stored JSON value, and the member path its seal is bound to.</summary>
/// <param name="JsonPath">The path below the provenance object.</param>
/// <param name="MemberPath">The member path of the seal (decision 5).</param>
public sealed record TextAt(IReadOnlyList<string> JsonPath, string MemberPath)
{
    public static TextAt Reason { get; } = new(["reason"], "provenance.reason");

    public static TextAt Label(int index) =>
        new(["sources", index.ToString(CultureInfo.InvariantCulture), "label"], string.Create(CultureInfo.InvariantCulture, $"provenance.sources[{index}].label"));
}

/// <summary>One stored copy of a provenance on PostgreSQL: a JSON column of one row.</summary>
/// <param name="Name">The copy's name in messages.</param>
/// <param name="Table">The table.</param>
/// <param name="Column">The JSON column.</param>
/// <param name="Where">The row's condition, with <c>@id</c> or <c>@category</c> and <c>@key</c>.</param>
/// <param name="Prefix">The path of the provenance object in the column.</param>
/// <param name="Id">The command id of a command-keyed row.</param>
/// <param name="Stream">The stream of a stream-keyed row.</param>
public sealed record StoredCopy(string Name, string Table, string Column, string Where, IReadOnlyList<string> Prefix, Guid? Id = null, StreamId? Stream = null)
{
    /// <summary>A command's audit record: its own provenance.</summary>
    public static StoredCopy Audit(Guid commandId) => new("audit_record.provenance", "audit_record", "provenance", "command_id = @id", [], Id: commandId);

    /// <summary>An approval's state.</summary>
    public static StoredCopy State(StreamId approval) => new("stream.state", "stream", "state", "category = @category AND key = @key", ["provenance"], Stream: approval);

    /// <summary>An approval's <c>approval.requested</c> event.</summary>
    public static StoredCopy Event(StreamId approval) =>
        new("event.data", "event", "data", "category = @category AND key = @key AND contract_name = 'approval.requested'", ["provenance"], Stream: approval);

    /// <summary>The five copies of a waiting approval's provenance (decision 7): command_log, the request's audit command and provenance, the event, the state.</summary>
    public static StoredCopy[] OfApproval(Guid requestId, StreamId approval) =>
    [
        new("command_log.command", "command_log", "command", "command_id = @id", ["provenance"], Id: requestId),
        new("audit_record.command", "audit_record", "command", "command_id = @id", ["provenance"], Id: requestId),
        Audit(requestId),
        Event(approval),
        State(approval),
    ];
}

/// <summary>Reads and, as the superuser with the append-only triggers off, rewrites stored rows (PostgreSQL).</summary>
public static class SharedKeyDb
{
    public static async Task<string?> ReadAsync(string connectionString, StoredCopy copy, TextAt text)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand($"SELECT {copy.Column} #>> @path FROM {copy.Table} WHERE {copy.Where}", connection);
        Bind(command, copy, text);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        Assert.True(await reader.ReadAsync(Ct), $"No {copy.Name} row.");
        var value = reader.IsDBNull(0) ? null : reader.GetString(0);
        Assert.False(await reader.ReadAsync(Ct), $"More than one {copy.Name} row.");
        return value;
    }

    /// <summary>Replaces the stored text, as an older server or damage would have left it.</summary>
    public static async Task WriteAsync(string connectionString, StoredCopy copy, TextAt text, string value)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await RunAsync(connection, "SET session_replication_role = replica");
        await using (var command = new NpgsqlCommand($"UPDATE {copy.Table} SET {copy.Column} = jsonb_set({copy.Column}, @path, to_jsonb(@value::text)) WHERE {copy.Where}", connection))
        {
            Bind(command, copy, text);
            command.Parameters.AddWithValue("value", value);
            Assert.Equal(1, await command.ExecuteNonQueryAsync(Ct));
        }

        await RunAsync(connection, "SET session_replication_role = origin");
    }

    /// <summary>Rewrites each copy's texts in the old nested form of the people (decision 9: approvals waiting at the deploy).</summary>
    public static async Task WriteOldNestedAsync(
        string connectionString,
        IPersonalDataKeyStore keys,
        IEnumerable<StoredCopy> copies,
        IEnumerable<(TextAt Text, string Plain)> texts,
        params (Guid Person, PersonalDataKeyKind Kind)[] people)
    {
        var all = texts.ToArray();
        foreach (var copy in copies)
        {
            foreach (var (text, plain) in all)
            {
                await WriteAsync(connectionString, copy, text, await SharedKeyData.OldNestedAsync(keys, text.MemberPath, plain, people));
            }
        }
    }

    /// <summary>The tables of the tenant database holding any of the texts (case-insensitive).</summary>
    public static async Task<List<string>> PlainTextHitsAsync(string connectionString, IEnumerable<string> texts)
    {
        var hits = new List<string>();
        foreach (var text in texts)
        {
            foreach (var table in await DatabaseScan.TablesContainingAsync(connectionString, text, ignoreCase: true))
            {
                hits.Add($"'{text}' in {table}");
            }
        }

        return hits;
    }

    /// <summary>Every base table's row count and a hash of its rows (or only the named tables): equal means unchanged.</summary>
    public static async Task<string> TablesAsync(string connectionString, params string[] only)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        var tables = only.Length > 0 ? [.. only] : await ListAsync(
            connection,
            "SELECT format('%I.%I', table_schema, table_name) FROM information_schema.tables WHERE table_type = 'BASE TABLE' AND table_schema NOT IN ('pg_catalog', 'information_schema') ORDER BY 1");
        var text = new StringBuilder();
        foreach (var table in tables)
        {
            var row = await ListAsync(connection, $"SELECT count(*)::text || ' ' || md5(coalesce(string_agg(t::text, E'\\n' ORDER BY t::text), '')) FROM {table} t");
            text.Append(table).Append(' ').AppendLine(row.Single());
        }

        return text.ToString();
    }

    /// <summary>Every column of every table of the public schema with its type, nullability and default.</summary>
    public static async Task<string> ColumnsAsync(string connectionString)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        return string.Join('\n', await ListAsync(
            connection,
            "SELECT table_name || '.' || column_name || ' ' || data_type || ' ' || is_nullable || ' ' || coalesce(column_default, '-') FROM information_schema.columns WHERE table_schema = 'public' ORDER BY table_name, ordinal_position"));
    }

    /// <summary>One value of a query (the first column of its only row).</summary>
    public static async Task<object?> ScalarAsync(string connectionString, string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand(sql, connection);
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, value);
        }

        var result = await command.ExecuteScalarAsync(Ct);
        return result is DBNull ? null : result;
    }

    /// <summary>Runs a statement as the superuser with the append-only triggers off.</summary>
    public static async Task ExecuteAsReplicaAsync(string connectionString, string sql, params (string Name, object Value)[] parameters)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await RunAsync(connection, "SET session_replication_role = replica");
        await using (var command = new NpgsqlCommand(sql, connection))
        {
            foreach (var (name, value) in parameters)
            {
                command.Parameters.AddWithValue(name, value);
            }

            await command.ExecuteNonQueryAsync(Ct);
        }

        await RunAsync(connection, "SET session_replication_role = origin");
    }

    /// <summary>
    /// Deletes every row of every table of the key database that names <paramref name="subject"/> (whatever the store's
    /// layout), as a key store restored from a backup older than the subject's keys would lack them (PD64).
    /// </summary>
    public static async Task<long> DeleteKeyRowsAsync(string keysConnectionString, Guid subject)
    {
        await using var connection = new NpgsqlConnection(keysConnectionString);
        await connection.OpenAsync(Ct);
        var tables = await ListAsync(
            connection,
            "SELECT format('%I.%I', table_schema, table_name) FROM information_schema.tables WHERE table_type = 'BASE TABLE' AND table_schema NOT IN ('pg_catalog', 'information_schema')");
        long deleted = 0;
        foreach (var table in tables)
        {
            await using var delete = new NpgsqlCommand($"DELETE FROM {table} t WHERE strpos(t::text, @id) > 0", connection);
            delete.Parameters.AddWithValue("id", subject.ToString("D"));
            deleted += await delete.ExecuteNonQueryAsync(Ct);
        }

        return deleted;
    }

    private static void Bind(NpgsqlCommand command, StoredCopy copy, TextAt text)
    {
        command.Parameters.AddWithValue("path", copy.Prefix.Concat(text.JsonPath).ToArray());
        if (copy.Id is { } id)
        {
            command.Parameters.AddWithValue("id", id);
        }

        if (copy.Stream is { } stream)
        {
            command.Parameters.AddWithValue("category", stream.Category);
            command.Parameters.AddWithValue("key", stream.Key);
        }
    }

    private static async Task RunAsync(NpgsqlConnection connection, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync(Ct);
    }

    private static async Task<List<string>> ListAsync(NpgsqlConnection connection, string sql)
    {
        await using var command = new NpgsqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var values = new List<string>();
        while (await reader.ReadAsync(Ct))
        {
            values.Add(reader.GetString(0));
        }

        return values;
    }
}
