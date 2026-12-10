using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using NewDay.Kernel.Testing;
using Npgsql;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// Searches every row of every table of a database (all schemas but PostgreSQL's own): each row as text, and every
/// <c>bytea</c> column as bytes. Generic, so it does not depend on how the kernel lays out its tables. Dead tuples, the
/// WAL and backups are outside what it can see (spec personal-data, "What the tests cannot see").
/// </summary>
public static class DatabaseScan
{
    /// <summary>The tables (<c>schema.table</c>) with a row whose text contains <paramref name="needle"/> or a bytea column containing its UTF-8 bytes.</summary>
    public static Task<IReadOnlyList<string>> TablesContainingAsync(string connectionString, string needle, bool ignoreCase = false) =>
        ScanAsync(connectionString, needle, Encoding.UTF8.GetBytes(needle), ignoreCase);

    /// <summary>The tables with a bytea column containing <paramref name="bytes"/>, or a row whose text contains their hex, base64 or base64url form.</summary>
    public static async Task<IReadOnlyList<string>> TablesContainingBytesAsync(string connectionString, byte[] bytes)
    {
        var forms = new[]
        {
            Convert.ToHexString(bytes), Convert.ToHexString(bytes).ToLowerInvariant(), Convert.ToBase64String(bytes),
            Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_'),
        };
        var hits = new List<string>();
        foreach (var form in forms)
        {
            hits.AddRange(await ScanAsync(connectionString, form, bytes, ignoreCase: false));
        }

        return [.. hits.Distinct()];
    }

    /// <summary>The text forms a stored value can take: as written, and JSON-escaped (\u00xx, lower and upper hex) when not ASCII.</summary>
    public static IEnumerable<string> Forms(string text)
    {
        yield return text;
        if (text.Any(c => c > 127))
        {
            yield return string.Concat(text.Select(c => c > 127 ? "\\u" + ((int)c).ToString("x4", CultureInfo.InvariantCulture) : c.ToString()));
            yield return string.Concat(text.Select(c => c > 127 ? "\\u" + ((int)c).ToString("X4", CultureInfo.InvariantCulture) : c.ToString()));
        }
    }

    private static async Task<IReadOnlyList<string>> ScanAsync(string connectionString, string text, byte[] bytes, bool ignoreCase)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        var columns = new List<(string Schema, string Table, string? ByteaColumn)>();
        await using (var list = new NpgsqlCommand(
            """
            select t.table_schema, t.table_name, c.column_name
            from information_schema.tables t
            left join information_schema.columns c
              on c.table_schema = t.table_schema and c.table_name = t.table_name and c.data_type = 'bytea'
            where t.table_type = 'BASE TABLE' and t.table_schema not in ('pg_catalog', 'information_schema')
            order by 1, 2, 3
            """,
            connection))
        await using (var reader = await list.ExecuteReaderAsync(Ct))
        {
            while (await reader.ReadAsync(Ct))
            {
                columns.Add((reader.GetString(0), reader.GetString(1), reader.IsDBNull(2) ? null : reader.GetString(2)));
            }
        }

        var hits = new List<string>();
        foreach (var table in columns.GroupBy(c => (c.Schema, c.Table)))
        {
            var conditions = new List<string> { ignoreCase ? "strpos(lower(t::text), lower(@n)) > 0" : "strpos(t::text, @n) > 0" };
            conditions.AddRange(table.Where(c => c.ByteaColumn is not null).Select(c => $"position(@b in t.{Quote(c.ByteaColumn!)}) > 0"));
            await using var count = new NpgsqlCommand($"select count(*) from {Quote(table.Key.Schema)}.{Quote(table.Key.Table)} t where {string.Join(" or ", conditions)}", connection);
            count.Parameters.AddWithValue("n", text);
            count.Parameters.AddWithValue("b", bytes);
            if ((long)(await count.ExecuteScalarAsync(Ct))! > 0)
            {
                hits.Add($"{table.Key.Schema}.{table.Key.Table}");
            }
        }

        return hits;
    }

    private static string Quote(string identifier) => "\"" + identifier.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
}

/// <summary>A key store that can lose a key without a tombstone, to model a broken store (PD11). A test double.</summary>
public sealed class ForgetfulKeyStore : IPersonalDataKeyStore
{
    private readonly Dictionary<(TenantId, PersonalDataSubject, PersonalDataKeyKind), byte[]?> _keys = [];
    private readonly Lock _gate = new();

    public void Forget(TenantId tenant, PersonalDataSubject subject, PersonalDataKeyKind kind)
    {
        lock (_gate)
        {
            _keys.Remove((tenant, subject, kind));
        }
    }

    public Task<PersonalDataKey?> GetOrCreateAsync(TenantId tenant, PersonalDataSubject subject, PersonalDataKeyKind kind, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (!_keys.TryGetValue((tenant, subject, kind), out var key))
            {
                key = RandomNumberGenerator.GetBytes(PersonalDataKey.Size);
                _keys[(tenant, subject, kind)] = key;
            }

            return Task.FromResult(key is null ? null : new PersonalDataKey(subject, kind, key));
        }
    }

    public Task<PersonalDataKey?> FindAsync(TenantId tenant, PersonalDataSubject subject, PersonalDataKeyKind kind, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            return Task.FromResult(_keys.TryGetValue((tenant, subject, kind), out var key) && key is not null ? new PersonalDataKey(subject, kind, key) : null);
        }
    }

    public Task<PersonalDataKeyStatus> StatusAsync(TenantId tenant, PersonalDataSubject subject, PersonalDataKeyKind kind, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            return Task.FromResult(!_keys.TryGetValue((tenant, subject, kind), out var key) ? PersonalDataKeyStatus.None : key is null ? PersonalDataKeyStatus.Erased : PersonalDataKeyStatus.Active);
        }
    }

    public Task<bool> EraseAsync(TenantId tenant, PersonalDataSubject subject, PersonalDataKeyKind kind, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            var changed = !_keys.TryGetValue((tenant, subject, kind), out var key) || key is not null;
            _keys[(tenant, subject, kind)] = null;
            return Task.FromResult(changed);
        }
    }
}

/// <summary>
/// Spec docs/specs/slice-4/personal-data.md on PostgreSQL only (Testcontainers): the keys live outside the tenant
/// database (PD7); what is at rest before and after an erasure, with a non-ASCII subject and the server log (PD8, PD32);
/// a lost key (PD11); an erase racing a sale (PD14); the fail-closed, hash-chained erasure log (PD35-PD39); a restored
/// backup of the tenant and key databases (PD40); a database written before #51 (PD45).
/// </summary>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class PersonalDataPostgresTests(OwnPostgresServer server) : IClassFixture<OwnPostgresServer>
{
    private const PersonalDataKeyKind Master = PersonalDataKeyKind.Master;

    private const PersonalDataKeyKind Document = PersonalDataKeyKind.Document;

    private readonly PdClock _clock = new();

    private static IModule[] Modules() => [new PdModule()];

    private PostgresKernelOptions Options(IPersonalDataErasureLog? log, IPersonalDataKeyStore? keys = null, KernelTestHooks? hooks = null) =>
        new() { Time = _clock, ErasureLog = log, PersonalDataKeys = keys, Hooks = hooks };

    private static Task GivenAsync(IKernel kernel, params Command[] commands) => kernel.GivenAsync(commands);

    private Task<ExecutionResult> EraseAsync(PostgresKernel kernel, ErasePersonalData erase) =>
        kernel.ExecuteAsync(PdData.Person(_clock), CommandPlan.Of(erase), Ct);

    private static async Task<IReadOnlyList<string>> HitsAsync(string connectionString, IEnumerable<string> values, bool ignoreCase = false)
    {
        var hits = new List<string>();
        foreach (var form in values.SelectMany(DatabaseScan.Forms))
        {
            hits.AddRange((await DatabaseScan.TablesContainingAsync(connectionString, form, ignoreCase)).Select(t => $"'{form}' in {t}"));
        }

        return hits;
    }

    private static async Task<PersonalDataKeyStatus> StatusAsync(string keysConnectionString, Guid person, PersonalDataKeyKind kind) =>
        await (await PostgresPersonalDataKeyStore.CreateAsync(keysConnectionString, Ct)).StatusAsync(Ctx.Tenant, PdModule.Subject(person), kind, Ct);

    private static string Sha256Hex(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();

    /// <summary>P, Q, N registered, P's e-mail changed, S-1 to P and paid, a sale to N and paid; read models caught up.</summary>
    private async Task<PostgresKernel> GivenPeopleAsync(string connectionString, PostgresKernelOptions options)
    {
        _clock.Now = PdData.Nov5;
        var kernel = await PostgresKernel.CreateAsync(connectionString, Modules(), options, Ct);
        await GivenAsync(
            kernel,
            PdData.RegisterP(),
            new ChangePersonEmail(PdData.Id(), PdData.P, PdData.PNewEmail),
            PdData.RegisterQ(),
            PdData.RegisterN(),
            PdData.SaleS1(),
            PdData.PayS1(),
            new PostPersonSale(PdData.Id(), PdData.N, "S-7", new DateOnly(2026, 11, 8), 30m),
            new ReceivePersonPayment(PdData.Id(), PdData.N, "PAY-7", new DateOnly(2026, 11, 9), 30m));
        await kernel.ReadModels.CatchUpAsync(Ct);
        return kernel;
    }

    [Fact]
    public async Task PD7_the_keys_live_in_their_own_database_and_the_tenant_database_holds_none()
    {
        // [SCENARIO] PD7: the default key database is not the tenant database; it holds P's two keys; no table of the
        // tenant database holds either key's bytes, hex or base64.
        var tenant = await server.CreateDatabaseAsync();
        var keys = PostgresPersonalDataKeyStore.DefaultConnectionString(tenant);
        Assert.NotEqual(new NpgsqlConnectionStringBuilder(tenant).Database, new NpgsqlConnectionStringBuilder(keys).Database);
        await using (var kernel = await GivenPeopleAsync(tenant, Options(new InMemoryPersonalDataErasureLog())))
        {
        }

        var store = await PostgresPersonalDataKeyStore.CreateAsync(keys, Ct);
        foreach (var kind in new[] { Master, Document })
        {
            var key = await store.FindAsync(Ctx.Tenant, PdModule.Subject(PdData.P), kind, Ct);
            Assert.NotNull(key);
            Assert.Empty(await DatabaseScan.TablesContainingBytesAsync(tenant, key.Material.ToArray()));
        }
    }

    [Fact]
    public async Task PD8_no_personal_value_is_stored_in_plaintext_anywhere_nor_logged_by_the_server()
    {
        // [SCENARIO] PD8: no table holds any of P's, Q's or N's names (any case, also JSON-escaped), e-mails, phones or
        // addresses - list indexes included, which hold three-letter prefixes. Sealed values ("pd1:") and the segment are
        // there, so the scan does see the stored JSON. The server log holds none of them. Reads still show the values.
        var connectionString = await server.CreateDatabaseAsync();
        await using var kernel = await GivenPeopleAsync(connectionString, Options(new InMemoryPersonalDataErasureLog()));
        string[] values =
        [
            "Maasikas", PdData.PEmail, PdData.PNewEmail, PdData.PPhone, PdData.PAddress,
            PdData.QName, PdData.QEmail, PdData.QPhone, PdData.QAddress,
            "Õunapuu", PdData.NEmail, PdData.NAddress,
        ];

        var plaintext = await HitsAsync(connectionString, values, ignoreCase: true);

        Assert.True(plaintext.Count == 0, string.Join("\n", plaintext));
        Assert.NotEmpty(await DatabaseScan.TablesContainingAsync(connectionString, PersonalDataCipher.Prefix));
        Assert.NotEmpty(await DatabaseScan.TablesContainingAsync(connectionString, PdData.Segment));
        var log = await server.ServerLogAsync();
        Assert.DoesNotContain(values.SelectMany(DatabaseScan.Forms), v => log.Contains(v, StringComparison.OrdinalIgnoreCase));
        Assert.Equal(PdData.NName, (await kernel.StateAsync<PdPerson>(PdModule.Person(PdData.N), Ct))?.Name);
    }

    [Fact]
    public async Task PD32_after_erasure_no_table_or_server_log_holds_anything_of_the_erased_subjects()
    {
        // [SCENARIO] PD32: P and N erased after retention. No table holds their values in any case or escaping; the
        // server log neither; Q reads as written.
        var connectionString = await server.CreateDatabaseAsync();
        await using var kernel = await GivenPeopleAsync(connectionString, Options(new InMemoryPersonalDataErasureLog()));
        _clock.Now = PdData.ErasureDay;

        var erased = await EraseAsync(kernel, new ErasePersonalData(PdData.Id(), [PdData.Ref(PdData.P), PdData.Ref(PdData.N)]));
        Assert.True(erased.Committed, Canon.Json(erased.Errors));
        await kernel.ReadModels.CatchUpAsync(Ct);

        string[] values = ["Maasikas", PdData.PEmail, PdData.PNewEmail, PdData.PPhone, PdData.PAddress, "Õunapuu", PdData.NEmail, PdData.NAddress];
        var left = await HitsAsync(connectionString, values, ignoreCase: true);
        Assert.True(left.Count == 0, string.Join("\n", left));
        var log = await server.ServerLogAsync();
        Assert.DoesNotContain(values.SelectMany(DatabaseScan.Forms), v => log.Contains(v, StringComparison.OrdinalIgnoreCase));
        Assert.Equal(PdData.QEmail, (await kernel.StateAsync<PdPerson>(PdModule.Person(PdData.Q), Ct))?.Email);
    }

    [Fact]
    public async Task PD11_a_sealed_value_whose_key_is_lost_without_an_erasure_is_a_fault_not_the_placeholder()
    {
        // [SCENARIO] PD11.
        _clock.Now = PdData.Nov5;
        var keys = new ForgetfulKeyStore();
        await using var kernel = await PostgresKernel.CreateAsync(await server.CreateDatabaseAsync(), Modules(), Options(new InMemoryPersonalDataErasureLog(), keys), Ct);
        await GivenAsync(kernel, PdData.RegisterP(), PdData.SaleS1());
        Assert.Equal(PersonalDataKeyStatus.Active, await keys.StatusAsync(Ctx.Tenant, PdModule.Subject(PdData.P), Master, Ct));

        keys.Forget(Ctx.Tenant, PdModule.Subject(PdData.P), Master);

        await Assert.ThrowsAsync<PersonalDataKeyMissingException>(() => kernel.StateAsync<PdPerson>(PdModule.Person(PdData.P), Ct));
    }

    [Fact]
    public async Task PD14_a_sale_decided_before_an_erasure_commits_is_decided_again_and_refused()
    {
        // [SCENARIO] PD14: S-3 to P is decided (phase 1); before it takes its locks, P is erased and committed. The sale
        // read P's subject stream, so it conflicts, is decided again and is refused subject-erased: nothing of S-3 is
        // stored.
        PostgresKernel? kernel = null;
        var fired = false;
        var hooks = new KernelTestHooks
        {
            BetweenPhases = async (plan, _, ct) =>
            {
                if (!fired && plan.Commands[0] is PostPersonSale { SaleNo: "S-3" })
                {
                    fired = true;
                    var erased = await kernel!.ExecuteAsync(PdData.Person(_clock), CommandPlan.Of(PdData.Erase(PdData.P)), ct);
                    Assert.True(erased.Committed, Canon.Json(erased.Errors));
                }
            },
        };
        _clock.Now = PdData.Nov5;
        kernel = await PostgresKernel.CreateAsync(await server.CreateDatabaseAsync(), Modules(), Options(new InMemoryPersonalDataErasureLog(), hooks: hooks), Ct);
        await using var _ = kernel;
        await GivenAsync(kernel, PdData.RegisterP(), PdData.SaleS1(), PdData.PayS1());
        _clock.Now = PdData.ErasureDay;

        var sale = await kernel.ExecuteAsync(Ctx, CommandPlan.Of(new PostPersonSale(PdData.Id(), PdData.P, "S-3", new DateOnly(2034, 1, 1), 10m)), Ct);

        Assert.True(fired);
        Assert.False(sale.Committed);
        Assert.Equal(PersonalDataErrorCodes.SubjectErased, Assert.Single(sale.Errors).Code);
        Assert.DoesNotContain(await kernel.ReadLogAsync(Ct), e => e.Event is PersonSalePosted { SaleNo: "S-3" });
        Assert.DoesNotContain(await kernel.ReadJournalAsync(Ct), j => j.Entry.DocumentNo == "S-3");
    }

    [Fact]
    public async Task PD35_the_log_gets_its_header_with_the_tenant_and_hash_chained_entries()
    {
        // [SCENARIO] PD35: the tenant's first commit writes the header (count 0, hash of "newday-erasure-log/v1/{tenant}").
        // A full erasure appends the master and the document entry, each hashing the previous hash and its own line.
        var log = new InMemoryPersonalDataErasureLog();
        await using var kernel = await GivenPeopleAsync(await server.CreateDatabaseAsync(), Options(log));
        var header = Sha256Hex($"newday-erasure-log/v1/{Ctx.Tenant}");
        Assert.Equal(new PersonalDataErasureLogHead(Ctx.Tenant, 0, header), await log.HeadAsync(Ctx.Tenant, Ct));

        _clock.Now = PdData.ErasureDay;
        var erase = PdData.Erase(PdData.P);
        Assert.True((await EraseAsync(kernel, erase)).Committed);

        string Line(long sequence, string key) =>
            $"{sequence}|{Ctx.Tenant}|pd-person:{PdData.P:D}|{key}|{erase.CommandId:D}|2034-01-01T09:00:00.0000000Z";
        var first = Sha256Hex(header + "\n" + Line(1, "master"));
        var second = Sha256Hex(first + "\n" + Line(2, "document"));
        var entries = await log.ReadAsync(Ctx.Tenant, Ct);
        Assert.Equal([(1L, header, first), (2L, first, second)], entries.Select(e => (e.Sequence, e.PreviousHash, e.Hash)));
        Assert.Equal(new PersonalDataErasureLogHead(Ctx.Tenant, 2, second), await log.HeadAsync(Ctx.Tenant, Ct));
    }

    [Fact]
    public async Task PD36_a_kernel_refuses_to_start_when_the_log_it_recorded_is_missing()
    {
        // [SCENARIO] PD36: the database recorded a log; started with an empty log or with none, the kernel refuses to start.
        var connectionString = await server.CreateDatabaseAsync();
        await using (var kernel = await GivenPeopleAsync(connectionString, Options(new InMemoryPersonalDataErasureLog())))
        {
        }

        await Assert.ThrowsAsync<PersonalDataErasureLogException>(() => PostgresKernel.CreateAsync(connectionString, Modules(), Options(new InMemoryPersonalDataErasureLog()), Ct));
        await Assert.ThrowsAsync<PersonalDataErasureLogException>(() => PostgresKernel.CreateAsync(connectionString, Modules(), Options(log: null), Ct));
    }

    [Fact]
    public async Task PD37_a_kernel_refuses_to_start_on_a_log_older_than_its_database()
    {
        // [SCENARIO] PD37: the log restored from a backup taken before P's erasure is behind the database: refused.
        var connectionString = await server.CreateDatabaseAsync();
        var log = new InMemoryPersonalDataErasureLog();
        InMemoryPersonalDataErasureLog backup;
        await using (var kernel = await GivenPeopleAsync(connectionString, Options(log)))
        {
            backup = log.Snapshot();
            _clock.Now = PdData.ErasureDay;
            Assert.True((await EraseAsync(kernel, PdData.Erase(PdData.P))).Committed);
        }

        await Assert.ThrowsAsync<PersonalDataErasureLogException>(() => PostgresKernel.CreateAsync(connectionString, Modules(), Options(backup), Ct));
    }

    [Fact]
    public async Task PD38_a_kernel_refuses_to_start_on_a_log_that_differs_from_its_database()
    {
        // [SCENARIO] PD38: a log with as many entries but another chain (Q's erasure instead of P's): refused.
        var connectionString = await server.CreateDatabaseAsync();
        await using (var kernel = await GivenPeopleAsync(connectionString, Options(new InMemoryPersonalDataErasureLog())))
        {
            _clock.Now = PdData.ErasureDay;
            Assert.True((await EraseAsync(kernel, PdData.Erase(PdData.P))).Committed);
        }

        var other = new InMemoryPersonalDataErasureLog();
        await other.CreateAsync(Ctx.Tenant, Ct);
        await other.AppendAsync(new PersonalDataErasure(Ctx.Tenant, PdModule.Subject(PdData.Q), Master, Guid.NewGuid(), PdData.ErasureDay), Ct);
        await other.AppendAsync(new PersonalDataErasure(Ctx.Tenant, PdModule.Subject(PdData.Q), Document, Guid.NewGuid(), PdData.ErasureDay), Ct);

        await Assert.ThrowsAsync<PersonalDataErasureLogException>(() => PostgresKernel.CreateAsync(connectionString, Modules(), Options(other), Ct));
    }

    [Fact]
    public async Task PD39_an_erasure_interrupted_after_its_commit_is_finished_at_the_next_start()
    {
        // [SCENARIO] PD39: the process stops after the erasure committed and before keys and log were written. The next
        // start erases both keys and appends both log entries; no further event (one person-data.erased, none reapplied).
        var connectionString = await server.CreateDatabaseAsync();
        var log = new InMemoryPersonalDataErasureLog();
        var keys = PostgresPersonalDataKeyStore.DefaultConnectionString(connectionString);
        var erase = PdData.Erase(PdData.P);
        var crash = new KernelTestHooks { AfterErasureCommit = (_, _) => throw new InvalidOperationException("crash after the erasure committed") };
        await using (var kernel = await GivenPeopleAsync(connectionString, Options(log, hooks: crash)))
        {
            _clock.Now = PdData.ErasureDay;
            await Assert.ThrowsAnyAsync<Exception>(() => EraseAsync(kernel, erase));
        }

        Assert.Equal(PersonalDataKeyStatus.Active, await StatusAsync(keys, PdData.P, Master));
        Assert.Empty(await log.ReadAsync(Ctx.Tenant, Ct));

        await using (var restarted = await PostgresKernel.CreateAsync(connectionString, Modules(), Options(log), Ct))
        {
            var events = (await restarted.ReadLogAsync(Ct)).Select(e => e.Event).ToArray();
            Assert.Single(events.OfType<PersonalDataErased>());
            Assert.Empty(events.OfType<PersonalDataErasureReapplied>());
            Assert.Equal(ErasedPersonalData.Placeholder, (await restarted.StateAsync<PdPerson>(PdModule.Person(PdData.P), Ct))?.Name);
        }

        Assert.Equal((PersonalDataKeyStatus.Erased, PersonalDataKeyStatus.Erased), (await StatusAsync(keys, PdData.P, Master), await StatusAsync(keys, PdData.P, Document)));
        Assert.Equal([(Master, erase.CommandId), (Document, erase.CommandId)], (await log.ReadAsync(Ctx.Tenant, Ct)).Select(e => (e.Erasure.Key, e.Erasure.CommandId)));
    }

    [Fact]
    public async Task PD40_restored_backups_of_the_tenant_and_key_databases_get_the_erasure_again_at_start_once()
    {
        // [SCENARIO] PD40: B and B_keys are copies of A and A's key database taken before P's erasure (backups). P is
        // erased on A. A kernel on B with B_keys and the live log reapplies both entries (original command and time), so
        // P's keys are erased in B_keys too, P reads erased, Q as written, and no table of B holds P's values. Starting
        // on B again adds nothing; starting on A adds nothing.
        var a = await server.CreateDatabaseAsync();
        var aKeys = PostgresPersonalDataKeyStore.DefaultConnectionString(a);
        var log = new InMemoryPersonalDataErasureLog();
        await using (var first = await GivenPeopleAsync(a, Options(log)))
        {
        }

        var b = await CopyDatabaseAsync(a);
        var bKeys = await CopyDatabaseAsync(aKeys);
        var erase = PdData.Erase(PdData.P);
        await using (var live = await PostgresKernel.CreateAsync(a, Modules(), Options(log), Ct))
        {
            _clock.Now = PdData.ErasureDay;
            Assert.True((await EraseAsync(live, erase)).Committed);
        }

        _clock.Now = PdData.ErasureDay.AddDays(3);
        var bStore = await PostgresPersonalDataKeyStore.CreateAsync(bKeys, Ct);
        await using (var restored = await PostgresKernel.CreateAsync(b, Modules(), Options(log, bStore), Ct))
        {
            var events = (await restored.ReadLogAsync(Ct)).Select(e => e.Event).ToArray();
            Assert.Equal(
                [new PersonalDataErasureReapplied(PdModule.PersonKind, PdData.P, Master, erase.CommandId, PdData.ErasureDay), new PersonalDataErasureReapplied(PdModule.PersonKind, PdData.P, Document, erase.CommandId, PdData.ErasureDay)],
                events.OfType<PersonalDataErasureReapplied>());
            Assert.Empty(events.OfType<PersonalDataErased>());
            Assert.Equal(ErasedPersonalData.Placeholder, (await restored.StateAsync<PdPerson>(PdModule.Person(PdData.P), Ct))?.Name);
            Assert.Equal(PdData.QName, (await restored.StateAsync<PdPerson>(PdModule.Person(PdData.Q), Ct))?.Name);
            await restored.ReadModels.CatchUpAsync(Ct);
        }

        Assert.Equal((PersonalDataKeyStatus.Erased, PersonalDataKeyStatus.Erased), (await StatusAsync(bKeys, PdData.P, Master), await StatusAsync(bKeys, PdData.P, Document)));
        var left = await HitsAsync(b, ["Maasikas", PdData.PEmail, PdData.PPhone, PdData.PAddress], ignoreCase: true);
        Assert.True(left.Count == 0, string.Join("\n", left));

        await using (var again = await PostgresKernel.CreateAsync(b, Modules(), Options(log, bStore), Ct))
        {
            Assert.Equal(2, (await again.ReadLogAsync(Ct)).Count(e => e.Event is PersonalDataErasureReapplied));
        }

        await using (var original = await PostgresKernel.CreateAsync(a, Modules(), Options(log), Ct))
        {
            Assert.Empty((await original.ReadLogAsync(Ct)).Select(e => e.Event).OfType<PersonalDataErasureReapplied>());
        }
    }

    [Fact]
    public async Task PD45_a_kernel_refuses_to_start_on_a_database_with_data_written_before_51()
    {
        // [SCENARIO] PD45: #51 raises the kernel schema version. A database at the version before it that holds
        // committed data is refused (PersonalDataMigrationException: recreate it); an empty one is migrated.
        Assert.True(KernelSchema.CurrentVersion > 5);
        var withData = await server.CreateDatabaseAsync();
        await using (var kernel = await GivenPeopleAsync(withData, Options(new InMemoryPersonalDataErasureLog())))
        {
        }

        var empty = await server.CreateDatabaseAsync();
        await using (var kernel = await PostgresKernel.CreateAsync(empty, Modules(), Options(new InMemoryPersonalDataErasureLog()), Ct))
        {
        }

        await SetSchemaVersionAsync(withData, 5);
        await SetSchemaVersionAsync(empty, 5);

        await Assert.ThrowsAsync<PersonalDataMigrationException>(() => PostgresKernel.CreateAsync(withData, Modules(), Options(new InMemoryPersonalDataErasureLog()), Ct));
        await using var migrated = await PostgresKernel.CreateAsync(empty, Modules(), Options(new InMemoryPersonalDataErasureLog()), Ct);
    }

    [Fact]
    public void PD17_the_kernel_has_no_erasure_log_unless_one_is_given() =>
        // [SCENARIO] PD17: the default is no log (erasure refused), never a log that forgets on restart.
        Assert.Null(new PostgresKernelOptions().ErasureLog);

    private static async Task SetSchemaVersionAsync(string connectionString, int version)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand("UPDATE kernel_schema_version SET version = @v", connection);
        command.Parameters.AddWithValue("v", version);
        await command.ExecuteNonQueryAsync(Ct);
    }

    /// <summary>A copy of a database, like a restored backup: other sessions on the source are ended first.</summary>
    private async Task<string> CopyDatabaseAsync(string source)
    {
        NpgsqlConnection.ClearAllPools();
        var sourceName = new NpgsqlConnectionStringBuilder(source).Database!;
        var copyName = "r_" + Guid.NewGuid().ToString("N");
        await using (var connection = new NpgsqlConnection(server.ConnectionString))
        {
            await connection.OpenAsync(Ct);
            await using (var end = new NpgsqlCommand("SELECT pg_terminate_backend(pid) FROM pg_stat_activity WHERE datname = @d AND pid <> pg_backend_pid()", connection))
            {
                end.Parameters.AddWithValue("d", sourceName);
                await end.ExecuteNonQueryAsync(Ct);
            }

            await using var command = new NpgsqlCommand($"CREATE DATABASE \"{copyName}\" TEMPLATE \"{sourceName}\"", connection);
            await command.ExecuteNonQueryAsync(Ct);
        }

        return new NpgsqlConnectionStringBuilder(source) { Database = copyName }.ConnectionString;
    }
}
