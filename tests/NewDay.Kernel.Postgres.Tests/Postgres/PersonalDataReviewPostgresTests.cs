using System.Diagnostics;
using NewDay.Kernel.Testing;
using Npgsql;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// Counts the SQL commands Npgsql sends to one database (through its <c>Npgsql</c> activity source), whoever sends them:
/// the key store's round trips whatever its API (spec personal-data PD63). Process-wide, so it filters by database name.
/// </summary>
public sealed class DatabaseCommandCounter : IDisposable
{
    private readonly ActivityListener _listener;
    private readonly string _database;
    private int _count;

    public DatabaseCommandCounter(string connectionString)
    {
        _database = new NpgsqlConnectionStringBuilder(connectionString).Database!;
        _listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name.StartsWith("Npgsql", StringComparison.Ordinal),
            Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
            ActivityStopped = activity =>
            {
                var database = activity.GetTagItem("db.namespace") ?? activity.GetTagItem("db.name");
                var statement = activity.GetTagItem("db.query.text") ?? activity.GetTagItem("db.statement");
                if (string.Equals(database as string, _database, StringComparison.Ordinal) && statement is not null)
                {
                    Interlocked.Increment(ref _count);
                }
            },
        };
        System.Diagnostics.ActivitySource.AddActivityListener(_listener);
    }

    public int Count => Volatile.Read(ref _count);

    public void Reset() => Interlocked.Exchange(ref _count, 0);

    public void Dispose() => _listener.Dispose();
}

/// <summary>
/// Spec docs/specs/slice-4/personal-data.md, PostgreSQL scenarios added after the code review of #51 (orchestrator
/// decisions in open question 12): concurrent erasures and maintenance lose no pending entry (PD50, PD51); a restore's
/// reapply survives a failed start (PD53) and keeps a restriction (PD54); a log the database never recorded is refused
/// (PD55); no public entry point runs before the start checks (PD56); maintenance drains pending erasures (PD59); keys
/// are fetched once per plan or page (PD63).
/// </summary>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class PersonalDataReviewPostgresTests(PostgresServer server)
{
    private const PersonalDataKeyKind Master = PersonalDataKeyKind.Master;

    private const PersonalDataKeyKind Document = PersonalDataKeyKind.Document;

    private static readonly TimeSpan Window = TimeSpan.FromSeconds(3);

    private readonly PdClock _clock = new();

    private static IModule[] Modules() => [new PdModule()];

    private PostgresKernelOptions Options(IPersonalDataErasureLog? log, IPersonalDataKeyStore? keys = null, KernelTestHooks? hooks = null) =>
        new() { Time = _clock, ErasureLog = log, PersonalDataKeys = keys, Hooks = hooks };

    private static bool Is<TCommand>(CommandPlan plan, Guid? commandId = null)
        where TCommand : Command =>
        plan.Commands.Count > 0 && plan.Commands[0] is TCommand c && (commandId is null || c.CommandId == commandId);

    private static async Task<PersonalDataKeyStatus> StatusAsync(string keysConnectionString, Guid person, PersonalDataKeyKind kind) =>
        await (await PostgresPersonalDataKeyStore.CreateAsync(keysConnectionString, Ct)).StatusAsync(Ctx.Tenant, PdModule.Subject(person), kind, Ct);

    private static async Task<(Guid Person, PersonalDataKeyKind Key)[]> LogKeysAsync(InMemoryPersonalDataErasureLog log) =>
        [.. (await log.ReadAsync(Ctx.Tenant, Ct)).Select(e => (e.Erasure.Subject.Id, e.Erasure.Key))];

    /// <summary>P and Q registered; S-1 to P and S-2 to Q, both paid (balances zero); clock at 5 Nov 2026.</summary>
    private async Task GivenTwoPeopleAsync(IKernel kernel)
    {
        _clock.Now = PdData.Nov5;
        await kernel.GivenAsync(
            PdData.RegisterP(),
            PdData.RegisterQ(),
            PdData.SaleS1(),
            PdData.PayS1(),
            new PostPersonSale(PdData.Id(), PdData.Q, "S-2", new DateOnly(2026, 11, 6), 50m),
            new ReceivePersonPayment(PdData.Id(), PdData.Q, "PAY-2", new DateOnly(2026, 11, 21), 50m));
    }

    private Task<ExecutionResult> EraseAsync(PostgresKernel kernel, ErasePersonalData erase, CancellationToken cancellationToken) =>
        kernel.ExecuteAsync(PdData.Person(_clock), CommandPlan.Of(erase), cancellationToken);

    /// <summary>
    /// Hooks that interleave two plans: while <paramref name="first"/> holds its uncommitted erasure entries (before its
    /// COMMIT), <paramref name="startSecond"/> runs <paramref name="second"/>, which commits first if it can (or waits for
    /// the first's locks: then the window lapses). The second finishes (keys, log) only after the first committed; the
    /// first finishes only after the second is done. With <paramref name="crashFirst"/> the first then stops before its
    /// keys and log step, so only its pending entries in the database can finish it at the next start (PD39): a
    /// pending-entry cleanup by sequence number that removed another transaction's entry loses the first's erasure.
    /// </summary>
    private static KernelTestHooks Interleave(Func<CommandPlan, bool> first, Func<CommandPlan, bool> second, Func<Task> startSecond, Func<Task?> secondDone, bool crashFirst)
    {
        var secondCommitted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var firstCommitted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = 0;
        return new KernelTestHooks
        {
            BeforeCommit = async (plan, _, _) =>
            {
                if (first(plan) && Interlocked.Exchange(ref started, 1) == 0)
                {
                    await startSecond();
                    var overtaken = await Task.WhenAny(secondCommitted.Task, Task.Delay(Window, CancellationToken.None)) == secondCommitted.Task;
                    TestContext.Current.TestOutputHelper?.WriteLine(overtaken
                        ? "interleaving: the second plan committed while the first held its uncommitted entries"
                        : "interleaving: the second plan waited for the first's commit (the window lapsed)");
                }
            },
            AfterErasureCommit = async (plan, _) =>
            {
                if (second(plan))
                {
                    secondCommitted.TrySetResult();
                    await Task.WhenAny(firstCommitted.Task, Task.Delay(Window * 2, CancellationToken.None));
                }
                else if (first(plan))
                {
                    firstCommitted.TrySetResult();
                    if (secondDone() is { } done)
                    {
                        await Task.WhenAny(done, Task.Delay(Window * 3, CancellationToken.None));
                    }

                    if (crashFirst)
                    {
                        throw new InvalidOperationException("the first erasure stops after its commit, before its keys and log");
                    }
                }
            },
        };
    }

    /// <summary>Runs the first erasure: its result, or null when it was made to crash after its commit.</summary>
    private async Task<ExecutionResult?> RunFirstAsync(PostgresKernel kernel, ErasePersonalData erase, bool crash)
    {
        if (!crash)
        {
            return await EraseAsync(kernel, erase, Ct);
        }

        await Assert.ThrowsAnyAsync<Exception>(() => EraseAsync(kernel, erase, Ct));
        return null;
    }

    // --- PD50, PD51: concurrent erasures and maintenance --------------------------------------------------

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PD50_two_erasures_of_different_subjects_interleaved_both_shred_their_keys_and_log_every_entry(bool qStopsAfterCommit)
    {
        // [SCENARIO] PD50 (review B1): Q's erasure has written its pending log entries but not committed; P's erasure
        // runs meanwhile and finishes after Q committed; Q finishes last - or, in the second case, stops right after its
        // commit and is finished by the next start from its pending entries. Both commit; after a restart all four keys
        // are erased and the log holds P's and Q's master and document entries (each subject's master first), no more:
        // no pending entry was lost or applied twice.
        var connectionString = await server.CreateDatabaseAsync();
        var keys = PostgresPersonalDataKeyStore.DefaultConnectionString(connectionString);
        var log = new InMemoryPersonalDataErasureLog();
        var eraseP = PdData.Erase(PdData.P);
        var eraseQ = PdData.Erase(PdData.Q);
        PostgresKernel? kernel = null;
        Task<ExecutionResult>? second = null;
        var hooks = Interleave(
            first: plan => Is<ErasePersonalData>(plan, eraseQ.CommandId),
            second: plan => Is<ErasePersonalData>(plan, eraseP.CommandId),
            startSecond: () =>
            {
                second = Task.Run(() => EraseAsync(kernel!, eraseP, CancellationToken.None));
                return Task.CompletedTask;
            },
            secondDone: () => second,
            crashFirst: qStopsAfterCommit);
        kernel = await PostgresKernel.CreateAsync(connectionString, Modules(), Options(log, hooks: hooks), Ct);
        await using (kernel)
        {
            await GivenTwoPeopleAsync(kernel);
            _clock.Now = PdData.ErasureDay;

            var q = await RunFirstAsync(kernel, eraseQ, qStopsAfterCommit);
            Assert.NotNull(second);
            var p = await second;

            Assert.True(q is null || q.Committed, Canon.Json(q?.Errors));
            Assert.True(p.Committed, Canon.Json(p.Errors));
        }

        await using (var restarted = await PostgresKernel.CreateAsync(connectionString, Modules(), Options(log), Ct))
        {
            var events = (await restarted.ReadLogAsync(Ct)).Select(e => e.Event).ToArray();
            Assert.Empty(events.OfType<PersonalDataErasureReapplied>());
            Assert.Equal(2, events.OfType<PersonalDataErased>().Count());
        }

        foreach (var person in new[] { PdData.P, PdData.Q })
        {
            Assert.Equal((PersonalDataKeyStatus.Erased, PersonalDataKeyStatus.Erased), (await StatusAsync(keys, person, Master), await StatusAsync(keys, person, Document)));
        }

        var entries = await LogKeysAsync(log);
        Assert.Equal(
            new[] { (PdData.P, Master), (PdData.P, Document), (PdData.Q, Master), (PdData.Q, Document) },
            entries.OrderBy(e => e.Person).ThenBy(e => e.Key));
        Assert.All(new[] { PdData.P, PdData.Q }, person => Assert.Equal([Master, Document], entries.Where(e => e.Person == person).Select(e => e.Key)));

        await using (var again = await PostgresKernel.CreateAsync(connectionString, Modules(), Options(log), Ct))
        {
            Assert.Equal(ErasedPersonalData.Placeholder, (await again.StateAsync<PdPerson>(PdModule.Person(PdData.Q), Ct))?.Name);
        }

        Assert.Equal(4, (await log.ReadAsync(Ctx.Tenant, Ct)).Count);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PD51_an_erasure_interleaved_with_maintenance_shredding_a_document_key_loses_neither(bool qStopsAfterCommit)
    {
        // [SCENARIO] PD51 (review B1): P was erased during retention (master key shredded, document key kept). On 1 Jan
        // 2034 Q's erasure has written its pending entries but not committed when maintenance shreds P's document key;
        // maintenance finishes after Q committed, Q last - or, in the second case, Q stops right after its commit and is
        // finished by the next start. After a restart P's document key and both of Q's keys are erased; the log holds P
        // master, then P document and Q's master and document, no more; maintenance finds nothing left.
        var connectionString = await server.CreateDatabaseAsync();
        var keys = PostgresPersonalDataKeyStore.DefaultConnectionString(connectionString);
        var log = new InMemoryPersonalDataErasureLog();
        var eraseQ = PdData.Erase(PdData.Q);
        PostgresKernel? kernel = null;
        Task<int>? maintenance = null;
        var hooks = Interleave(
            first: plan => Is<ErasePersonalData>(plan, eraseQ.CommandId),
            second: plan => Is<ShredPersonalDataDocumentKey>(plan),
            startSecond: () =>
            {
                maintenance = Task.Run(() => kernel!.RunPersonalDataMaintenanceAsync(CancellationToken.None));
                return Task.CompletedTask;
            },
            secondDone: () => maintenance,
            crashFirst: qStopsAfterCommit);
        kernel = await PostgresKernel.CreateAsync(connectionString, Modules(), Options(log, hooks: hooks), Ct);
        await using (kernel)
        {
            await GivenTwoPeopleAsync(kernel);
            _clock.Now = PdData.InRetention;
            Assert.True((await EraseAsync(kernel, PdData.Erase(PdData.P), Ct)).Committed);
            _clock.Now = PdData.ErasureDay;

            var q = await RunFirstAsync(kernel, eraseQ, qStopsAfterCommit);
            Assert.NotNull(maintenance);
            var shredded = await maintenance;

            Assert.True(q is null || q.Committed, Canon.Json(q?.Errors));
            Assert.Equal(1, shredded);
        }

        await using (var restarted = await PostgresKernel.CreateAsync(connectionString, Modules(), Options(log), Ct))
        {
            Assert.Equal(0, await restarted.RunPersonalDataMaintenanceAsync(Ct));
            Assert.Empty((await restarted.ReadLogAsync(Ct)).Select(e => e.Event).OfType<PersonalDataErasureReapplied>());
        }

        Assert.Equal((PersonalDataKeyStatus.Erased, PersonalDataKeyStatus.Erased), (await StatusAsync(keys, PdData.P, Master), await StatusAsync(keys, PdData.P, Document)));
        Assert.Equal((PersonalDataKeyStatus.Erased, PersonalDataKeyStatus.Erased), (await StatusAsync(keys, PdData.Q, Master), await StatusAsync(keys, PdData.Q, Document)));
        var entries = await LogKeysAsync(log);
        Assert.Equal((PdData.P, Master), entries[0]);
        Assert.Equal(
            new[] { (PdData.P, Document), (PdData.Q, Master), (PdData.Q, Document) },
            entries.Skip(1).OrderBy(e => e.Person).ThenBy(e => e.Key));

        await using (var again = await PostgresKernel.CreateAsync(connectionString, Modules(), Options(log), Ct))
        {
            Assert.Equal(0, await again.RunPersonalDataMaintenanceAsync(Ct));
        }

        Assert.Equal(4, (await log.ReadAsync(Ctx.Tenant, Ct)).Count);
    }


    // --- PD53, PD54: reapplying after a restore ------------------------------------------------------------

    /// <summary>
    /// A (the live tenant database) with P, Q, S-1 paid, its key database, and copies B and B_keys taken before P is
    /// erased on A at <paramref name="erasedAt"/> (backups). Returns B, B_keys and the live log.
    /// </summary>
    private async Task<(string B, string BKeys, InMemoryPersonalDataErasureLog Log, ErasePersonalData Erase)> RestoredBeforeErasureAsync(DateTimeOffset erasedAt)
    {
        var a = await server.CreateDatabaseAsync();
        var log = new InMemoryPersonalDataErasureLog();
        await using (var first = await PostgresKernel.CreateAsync(a, Modules(), Options(log), Ct))
        {
            await GivenTwoPeopleAsync(first);
        }

        var b = await CopyDatabaseAsync(a);
        var bKeys = await CopyDatabaseAsync(PostgresPersonalDataKeyStore.DefaultConnectionString(a));
        var erase = PdData.Erase(PdData.P);
        await using (var live = await PostgresKernel.CreateAsync(a, Modules(), Options(log), Ct))
        {
            _clock.Now = erasedAt;
            var result = await EraseAsync(live, erase, Ct);
            Assert.True(result.Committed, Canon.Json(result.Errors));
        }

        return (b, bKeys, log, erase);
    }

    [Fact]
    public async Task PD53_a_start_that_fails_after_reapplying_the_first_entry_reapplies_the_rest_at_the_next_start()
    {
        // [SCENARIO] PD53 (review M1): the restored B is two log entries behind (P's master and document). Its first start
        // fails right after the first reapply committed. The next start reapplies what is left - the database's log head
        // never runs ahead of what it reapplied - so each entry is reapplied exactly once, both of P's keys are erased in
        // B_keys and P reads erased. A third start adds nothing.
        var (b, bKeys, log, erase) = await RestoredBeforeErasureAsync(PdData.ErasureDay);
        _clock.Now = PdData.ErasureDay.AddDays(3);
        var store = await PostgresPersonalDataKeyStore.CreateAsync(bKeys, Ct);
        var failed = 0;
        var failOnce = new KernelTestHooks
        {
            AfterCommit = (plan, _) => Is<ReapplyPersonalDataErasure>(plan) && Interlocked.Exchange(ref failed, 1) == 0
                ? throw new InvalidOperationException("the process stops after the first reapply")
                : Task.CompletedTask,
        };

        await Assert.ThrowsAnyAsync<Exception>(() => PostgresKernel.CreateAsync(b, Modules(), Options(log, store, failOnce), Ct));
        Assert.Equal(1, failed);

        await using (var restarted = await PostgresKernel.CreateAsync(b, Modules(), Options(log, store), Ct))
        {
            var reapplied = (await restarted.ReadLogAsync(Ct)).Select(e => e.Event).OfType<PersonalDataErasureReapplied>().ToArray();
            Assert.Equal([(Master, erase.CommandId), (Document, erase.CommandId)], reapplied.Select(r => (r.Key, r.ErasureCommandId)));
            Assert.Equal(ErasedPersonalData.Placeholder, (await restarted.StateAsync<PdPerson>(PdModule.Person(PdData.P), Ct))?.Name);
            Assert.Equal(PdData.QName, (await restarted.StateAsync<PdPerson>(PdModule.Person(PdData.Q), Ct))?.Name);
        }

        Assert.Equal((PersonalDataKeyStatus.Erased, PersonalDataKeyStatus.Erased), (await StatusAsync(bKeys, PdData.P, Master), await StatusAsync(bKeys, PdData.P, Document)));
        await using (var again = await PostgresKernel.CreateAsync(b, Modules(), Options(log, store), Ct))
        {
            Assert.Equal(2, (await again.ReadLogAsync(Ct)).Count(e => e.Event is PersonalDataErasureReapplied));
        }

        Assert.Equal(2, (await log.ReadAsync(Ctx.Tenant, Ct)).Count);
    }

    [Fact]
    public async Task PD54_a_restricted_erasure_reapplied_after_a_restore_stays_restricted_and_maintenance_ends_it_after_retention()
    {
        // [SCENARIO] PD54 (review M2): P erased on A on 1 Feb 2027, during retention (restricted until 31 Dec 2033): one
        // log entry (master). B, restored from before, reapplies it. On B the document data is restricted as on A: the
        // sale's name reads erased, the restricted export still holds it, the document key is active. Maintenance on B
        // does nothing on 31 Dec 2033 and on 1 Jan 2034 shreds the document key in B_keys and logs it.
        var (b, bKeys, log, _) = await RestoredBeforeErasureAsync(PdData.InRetention);
        _clock.Now = PdData.InRetention.AddDays(3);
        var store = await PostgresPersonalDataKeyStore.CreateAsync(bKeys, Ct);

        await using var restored = await PostgresKernel.CreateAsync(b, Modules(), Options(log, store), Ct);

        Assert.Equal([Master], (await restored.ReadLogAsync(Ct)).Select(e => e.Event).OfType<PersonalDataErasureReapplied>().Select(r => r.Key));
        Assert.Equal((PersonalDataKeyStatus.Erased, PersonalDataKeyStatus.Active), (await StatusAsync(bKeys, PdData.P, Master), await StatusAsync(bKeys, PdData.P, Document)));
        Assert.Equal(ErasedPersonalData.Placeholder, (await restored.StateAsync<PdSale>(PdModule.Sale("S-1"), Ct))?.PersonName);
        Assert.Contains(
            (await restored.ExportPersonalDataAsync(Ctx.Tenant, [PdModule.Subject(PdData.P)], includeRestricted: true, Ct)).Items,
            i => i is { Member: "personName", Value: PdData.PName, Restricted: true });

        _clock.Now = PdData.LastRetentionDay;
        Assert.Equal(0, await restored.RunPersonalDataMaintenanceAsync(Ct));
        Assert.Equal(PersonalDataKeyStatus.Active, await StatusAsync(bKeys, PdData.P, Document));

        _clock.Now = PdData.ErasureDay;
        Assert.Equal(1, await restored.RunPersonalDataMaintenanceAsync(Ct));

        Assert.Equal(PersonalDataKeyStatus.Erased, await StatusAsync(bKeys, PdData.P, Document));
        Assert.Equal([Master, Document], (await log.ReadAsync(Ctx.Tenant, Ct)).Select(e => e.Erasure.Key));
        Assert.Empty((await restored.ExportPersonalDataAsync(Ctx.Tenant, [PdModule.Subject(PdData.P)], includeRestricted: true, Ct)).Items);
    }

    // --- PD55: a log the database never recorded ------------------------------------------------------------

    [Fact]
    public async Task PD55_a_database_without_a_log_head_refuses_a_log_that_already_has_entries()
    {
        // [SCENARIO] PD55 (review M3): a new, empty database has recorded no log head. Started with a log that already
        // holds erasures for the tenant (for example, the log of another database), the kernel refuses to start with
        // PersonalDataErasureLogException; it never adopts the log silently. The log is left as it was.
        var log = new InMemoryPersonalDataErasureLog();
        await log.CreateAsync(Ctx.Tenant, Ct);
        await log.AppendAsync(new PersonalDataErasure(Ctx.Tenant, PdModule.Subject(PdData.P), Master, Guid.NewGuid(), PdData.ErasureDay), Ct);
        await log.AppendAsync(new PersonalDataErasure(Ctx.Tenant, PdModule.Subject(PdData.P), Document, Guid.NewGuid(), PdData.ErasureDay), Ct);
        var head = await log.HeadAsync(Ctx.Tenant, Ct);
        var connectionString = await server.CreateDatabaseAsync();

        await Assert.ThrowsAsync<PersonalDataErasureLogException>(() => PostgresKernel.CreateAsync(connectionString, Modules(), Options(log), Ct));
        await Assert.ThrowsAsync<PersonalDataErasureLogException>(() => PostgresKernel.CreateAsync(connectionString, Modules(), Options(log), Ct));

        Assert.Equal(head, await log.HeadAsync(Ctx.Tenant, Ct));
        Assert.Equal(2, (await log.ReadAsync(Ctx.Tenant, Ct)).Count);
    }

    // --- PD56: nothing runs before the start checks -----------------------------------------------------------

    /// <summary>
    /// A kernel constructed directly (no CreateAsync), with the default key database given explicitly: a data source's
    /// connection string carries no password, so the kernel cannot derive the key database's from it.
    /// </summary>
    private async Task<PostgresKernel> ConstructedAsync(string connectionString, InMemoryPersonalDataErasureLog log) =>
        new(
            NpgsqlDataSource.Create(connectionString),
            ModuleCatalog.Build(Modules()),
            Options(log, await PostgresPersonalDataKeyStore.CreateAsync(PostgresPersonalDataKeyStore.DefaultConnectionString(connectionString), Ct)));

    [Fact]
    public async Task PD56_a_kernel_whose_start_check_fails_refuses_every_public_command_and_read_every_time()
    {
        // [SCENARIO] PD56 (review M4): the database recorded a log; a kernel constructed directly (no CreateAsync) is given
        // an empty log. Its start check fails, and so does every public entry point - execute, simulate, state, list
        // index, export, subject lookup, maintenance - on the first call and again on a second: nothing reads or writes
        // past a failed start. The database is unchanged (no segment noted).
        var connectionString = await server.CreateDatabaseAsync();
        var log = new InMemoryPersonalDataErasureLog();
        await using (var first = await PostgresKernel.CreateAsync(connectionString, Modules(), Options(log), Ct))
        {
            await first.GivenAsync(PdData.RegisterP());
        }

        await using var kernel = await ConstructedAsync(connectionString, new InMemoryPersonalDataErasureLog());
        var note = new NoteSegment(PdData.Id(), "AFTER-A-FAILED-START");
        for (var call = 0; call < 2; call++)
        {
            await Assert.ThrowsAsync<PersonalDataErasureLogException>(() => kernel.ExecuteAsync(Ctx, CommandPlan.Of(note), Ct));
            await Assert.ThrowsAsync<PersonalDataErasureLogException>(() => kernel.SimulateAsync(Ctx, CommandPlan.Of(note), Ct));
            await Assert.ThrowsAsync<PersonalDataErasureLogException>(() => kernel.StateAsync<PdPerson>(PdModule.Person(PdData.P), Ct));
            await Assert.ThrowsAsync<PersonalDataErasureLogException>(() => kernel.GetStateAsync(Ctx.Tenant, PdModule.Person(PdData.P), Ct));
            await Assert.ThrowsAsync<PersonalDataErasureLogException>(() => kernel.ListIndexAsync(Ctx.Tenant, new ListIndexRead(PdModule.ByName, "all", 10), Ct));
            await Assert.ThrowsAsync<PersonalDataErasureLogException>(() => kernel.ExportPersonalDataAsync(Ctx.Tenant, [PdModule.Subject(PdData.P)], cancellationToken: Ct));
            await Assert.ThrowsAsync<PersonalDataErasureLogException>(() => kernel.FindSubjectsAsync(Ctx.Tenant, Ctx.Company, PdData.PEmail, Ct));
            await Assert.ThrowsAsync<PersonalDataErasureLogException>(() => kernel.RunPersonalDataMaintenanceAsync(Ct));
        }

        await using var proper = await PostgresKernel.CreateAsync(connectionString, Modules(), Options(log), Ct);
        Assert.DoesNotContain(await proper.ReadLogAsync(Ct), e => e.Event is SegmentNoted { Segment: "AFTER-A-FAILED-START" });
    }

    /// <summary>A database where P's erasure committed and the process stopped before keys and log were written (PD39).</summary>
    private async Task<(string ConnectionString, InMemoryPersonalDataErasureLog Log)> InterruptedErasureAsync()
    {
        var connectionString = await server.CreateDatabaseAsync();
        var log = new InMemoryPersonalDataErasureLog();
        var crash = new KernelTestHooks { AfterErasureCommit = (_, _) => throw new InvalidOperationException("crash after the erasure committed") };
        await using (var kernel = await PostgresKernel.CreateAsync(connectionString, Modules(), Options(log, hooks: crash), Ct))
        {
            await GivenTwoPeopleAsync(kernel);
            _clock.Now = PdData.ErasureDay;
            await Assert.ThrowsAnyAsync<Exception>(() => EraseAsync(kernel, PdData.Erase(PdData.P), Ct));
        }

        Assert.Empty(await log.ReadAsync(Ctx.Tenant, Ct));
        Assert.Equal(PersonalDataKeyStatus.Active, await StatusAsync(PostgresPersonalDataKeyStore.DefaultConnectionString(connectionString), PdData.P, Master));
        return (connectionString, log);
    }

    [Fact]
    public async Task PD56_the_first_read_of_a_constructed_kernel_returns_only_after_pending_erasures_are_applied()
    {
        // [SCENARIO] PD56 (review M4): after an interrupted erasure (PD39), the first public call on a kernel constructed
        // directly is a read of P. By the time it returns, the start has finished the erasure: both keys erased, both log
        // entries written; P reads erased.
        var (connectionString, log) = await InterruptedErasureAsync();
        var keys = PostgresPersonalDataKeyStore.DefaultConnectionString(connectionString);

        await using var kernel = await ConstructedAsync(connectionString, log);
        var p = await kernel.StateAsync<PdPerson>(PdModule.Person(PdData.P), Ct);

        Assert.Equal((PersonalDataKeyStatus.Erased, PersonalDataKeyStatus.Erased), (await StatusAsync(keys, PdData.P, Master), await StatusAsync(keys, PdData.P, Document)));
        Assert.Equal([Master, Document], (await log.ReadAsync(Ctx.Tenant, Ct)).Select(e => e.Erasure.Key));
        Assert.Equal(ErasedPersonalData.Placeholder, p?.Name);
    }

    [Fact]
    public async Task PD56_the_first_command_of_a_constructed_kernel_runs_only_after_pending_erasures_are_applied()
    {
        // [SCENARIO] PD56 (review M4): as above, the first call a command naming P: by the time it returns the erasure is
        // finished, and the command is refused subject-erased.
        var (connectionString, log) = await InterruptedErasureAsync();
        var keys = PostgresPersonalDataKeyStore.DefaultConnectionString(connectionString);

        await using var kernel = await ConstructedAsync(connectionString, log);
        var change = await kernel.ExecuteAsync(Ctx, CommandPlan.Of(new ChangePersonEmail(PdData.Id(), PdData.P, "new@example.test")), Ct);

        Assert.Equal((PersonalDataKeyStatus.Erased, PersonalDataKeyStatus.Erased), (await StatusAsync(keys, PdData.P, Master), await StatusAsync(keys, PdData.P, Document)));
        Assert.Equal(2, (await log.ReadAsync(Ctx.Tenant, Ct)).Count);
        Assert.False(change.Committed);
        Assert.Equal(PersonalDataErrorCodes.SubjectErased, Assert.Single(change.Errors).Code);
    }

    // --- PD59: maintenance drains pending erasures -------------------------------------------------------------

    [Fact]
    public async Task PD59_maintenance_finishes_an_interrupted_erasure_without_a_restart()
    {
        // [SCENARIO] PD59 (review minor 2): P's erasure committed but its key and log step failed once in a running
        // kernel. The daily maintenance of the same kernel - no restart - erases both keys and appends both log entries;
        // a second run and a restart change nothing.
        var connectionString = await server.CreateDatabaseAsync();
        var keys = PostgresPersonalDataKeyStore.DefaultConnectionString(connectionString);
        var log = new InMemoryPersonalDataErasureLog();
        var erase = PdData.Erase(PdData.P);
        var crashed = 0;
        var crashOnce = new KernelTestHooks
        {
            AfterErasureCommit = (_, _) => Interlocked.Exchange(ref crashed, 1) == 0 ? throw new InvalidOperationException("the key step fails once") : Task.CompletedTask,
        };
        await using (var kernel = await PostgresKernel.CreateAsync(connectionString, Modules(), Options(log, hooks: crashOnce), Ct))
        {
            await GivenTwoPeopleAsync(kernel);
            _clock.Now = PdData.ErasureDay;
            await Assert.ThrowsAnyAsync<Exception>(() => EraseAsync(kernel, erase, Ct));
            Assert.Equal(PersonalDataKeyStatus.Active, await StatusAsync(keys, PdData.P, Master));

            await kernel.RunPersonalDataMaintenanceAsync(Ct);

            Assert.Equal((PersonalDataKeyStatus.Erased, PersonalDataKeyStatus.Erased), (await StatusAsync(keys, PdData.P, Master), await StatusAsync(keys, PdData.P, Document)));
            Assert.Equal([(Master, erase.CommandId), (Document, erase.CommandId)], (await log.ReadAsync(Ctx.Tenant, Ct)).Select(e => (e.Erasure.Key, e.Erasure.CommandId)));

            await kernel.RunPersonalDataMaintenanceAsync(Ct);
            Assert.Equal(2, (await log.ReadAsync(Ctx.Tenant, Ct)).Count);
        }

        await using (var restarted = await PostgresKernel.CreateAsync(connectionString, Modules(), Options(log), Ct))
        {
            Assert.Empty((await restarted.ReadLogAsync(Ct)).Select(e => e.Event).OfType<PersonalDataErasureReapplied>());
        }

        Assert.Equal(2, (await log.ReadAsync(Ctx.Tenant, Ct)).Count);
    }

    // --- PD63: key-store round trips -------------------------------------------------------------------------

    [Fact]
    public async Task PD63_the_counter_sees_one_round_trip_per_key_store_call()
    {
        // Guards PD63 against passing on nothing: one direct key lookup is one counted command on the key database.
        var connectionString = await server.CreateDatabaseAsync();
        await using (var kernel = await PostgresKernel.CreateAsync(connectionString, Modules(), Options(new InMemoryPersonalDataErasureLog()), Ct))
        {
            await kernel.GivenAsync(PdData.RegisterP());
        }

        var keys = PostgresPersonalDataKeyStore.DefaultConnectionString(connectionString);
        var store = await PostgresPersonalDataKeyStore.CreateAsync(keys, Ct);
        using var counter = new DatabaseCommandCounter(keys);

        Assert.NotNull(await store.FindAsync(Ctx.Tenant, PdModule.Subject(PdData.P), Master, Ct));

        Assert.Equal(1, counter.Count);
    }

    [Fact]
    public async Task PD63_a_plan_naming_ten_people_and_a_page_of_fifty_people_each_reach_the_key_store_at_most_twice()
    {
        // [SCENARIO] PD63 (review M5): the keys a plan or a page needs are fetched together, not per subject: a plan that
        // registers 10 people (10 new master keys), a plan that posts a sale to each of them (10 document keys, 10 master
        // keys read), and a list-index page of 50 people read by a freshly started kernel (50 master keys) each send at
        // most 2 commands to the key database.
        var connectionString = await server.CreateDatabaseAsync();
        var keys = PostgresPersonalDataKeyStore.DefaultConnectionString(connectionString);
        var people = Enumerable.Range(0, 50).Select(i => Guid.Parse($"00000000-0000-4000-8000-0000000a{i:D4}")).ToArray();
        using var counter = new DatabaseCommandCounter(keys);
        var log = new InMemoryPersonalDataErasureLog(); // one log for both kernels: the database records its head (PD36)
        _clock.Now = PdData.Nov5;

        await using (var kernel = await PostgresKernel.CreateAsync(connectionString, Modules(), Options(log), Ct))
        {
            await kernel.GivenAsync([.. people.Skip(10).Select(p => (Command)new RegisterPerson(PdData.Id(), p, $"Person {p:N}", null, null, null, PdData.Segment))]);

            counter.Reset();
            var register = await kernel.ExecuteAsync(Ctx, new CommandPlan(Guid.NewGuid(), [.. people.Take(10).Select(p => (Command)new RegisterPerson(PdData.Id(), p, $"Person {p:N}", null, null, null, PdData.Segment))]), Ct);
            var registerTrips = counter.Count;

            counter.Reset();
            var sales = await kernel.ExecuteAsync(Ctx, new CommandPlan(Guid.NewGuid(), [.. people.Take(10).Select((p, i) => (Command)new PostPersonSale(PdData.Id(), p, $"S-{100 + i}", PdData.S1Date, 10m))]), Ct);
            var saleTrips = counter.Count;

            Assert.True(register.Committed, Canon.Json(register.Errors));
            Assert.True(sales.Committed, Canon.Json(sales.Errors));
            Assert.True(registerTrips <= 2, $"registering 10 people took {registerTrips} key-store round trips");
            Assert.True(saleTrips <= 2, $"posting sales to 10 people took {saleTrips} key-store round trips");
        }

        await using var fresh = await PostgresKernel.CreateAsync(connectionString, Modules(), Options(log), Ct);
        counter.Reset();
        var page = await fresh.ListIndexAsync(Ctx.Tenant, new ListIndexRead(PdModule.ByName, "all", 50), Ct);
        var pageTrips = counter.Count;

        Assert.Equal(50, page.Count);
        Assert.All(page, row => Assert.StartsWith("Person ", ((PdPerson)row.Row.State!).Name, StringComparison.Ordinal));
        Assert.True(pageTrips <= 2, $"a page of 50 people took {pageTrips} key-store round trips");
    }

    // --- PD64: a key row missing from the key store -------------------------------------------------------------

    /// <summary>
    /// Deletes every row of every table of the key database that names <paramref name="subject"/> (whatever the store's
    /// layout), as a key store restored from a backup older than the subject's key would lack it. Returns the rows deleted.
    /// </summary>
    private static async Task<long> DeleteKeyRowsAsync(string keysConnectionString, Guid subject)
    {
        await using var connection = new NpgsqlConnection(keysConnectionString);
        await connection.OpenAsync(Ct);
        var tables = new List<string>();
        await using (var list = new NpgsqlCommand(
            "select format('%I.%I', table_schema, table_name) from information_schema.tables where table_type = 'BASE TABLE' and table_schema not in ('pg_catalog', 'information_schema')",
            connection))
        await using (var reader = await list.ExecuteReaderAsync(Ct))
        {
            while (await reader.ReadAsync(Ct))
            {
                tables.Add(reader.GetString(0));
            }
        }

        long deleted = 0;
        foreach (var table in tables)
        {
            await using var delete = new NpgsqlCommand($"delete from {table} t where strpos(t::text, @id) > 0", connection);
            delete.Parameters.AddWithValue("id", subject.ToString("D"));
            deleted += await delete.ExecuteNonQueryAsync(Ct);
        }

        return deleted;
    }

    [Fact]
    public async Task PD64_a_subject_whose_key_row_is_missing_fails_promptly_and_leaves_no_lock_behind()
    {
        // [SCENARIO] PD64 (re-review of #51): P is registered (master key only), then P's key row is deleted from the key
        // database - a key store restored from an older backup. On a restarted kernel, simulating and executing a change of
        // P's e-mail (which reads P's sealed state) each fail with PersonalDataKeyMissingException within 10 seconds - never
        // a re-decision loop - and afterwards a command on an unrelated stream commits within 10 seconds: no lock is held.
        var connectionString = await server.CreateDatabaseAsync();
        var keys = PostgresPersonalDataKeyStore.DefaultConnectionString(connectionString);
        var log = new InMemoryPersonalDataErasureLog();
        _clock.Now = PdData.Nov5;
        await using (var first = await PostgresKernel.CreateAsync(connectionString, Modules(), Options(log), Ct))
        {
            await first.GivenAsync(PdData.RegisterP());
        }

        Assert.True(await DeleteKeyRowsAsync(keys, PdData.P) > 0, "the test must delete P's key row");
        Assert.Equal(PersonalDataKeyStatus.None, await StatusAsync(keys, PdData.P, Master));

        var kernel = await PostgresKernel.CreateAsync(connectionString, Modules(), Options(log), Ct);
        try
        {
            var limit = TimeSpan.FromSeconds(10);
            var change = CommandPlan.Of(new ChangePersonEmail(PdData.Id(), PdData.P, "new@example.test"));
            using (var simulateTimeout = CancellationTokenSource.CreateLinkedTokenSource(Ct))
            {
                simulateTimeout.CancelAfter(limit);
                await Assert.ThrowsAsync<PersonalDataKeyMissingException>(() => kernel.SimulateAsync(Ctx, change, simulateTimeout.Token).WaitAsync(limit, Ct));
            }

            using (var executeTimeout = CancellationTokenSource.CreateLinkedTokenSource(Ct))
            {
                executeTimeout.CancelAfter(limit);
                await Assert.ThrowsAsync<PersonalDataKeyMissingException>(() => kernel.ExecuteAsync(Ctx, change, executeTimeout.Token).WaitAsync(limit, Ct));
            }

            var unrelated = await kernel.ExecuteAsync(Ctx, CommandPlan.Of(new NoteSegment(PdData.Id(), "AFTER-A-MISSING-KEY")), Ct).WaitAsync(limit, Ct);
            Assert.True(unrelated.Committed, Canon.Json(unrelated.Errors));
        }
        finally
        {
            // A plan still looping must not hang the test run.
            await kernel.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10), CancellationToken.None).ContinueWith(_ => { }, TaskScheduler.Default);
        }
    }

    // --- PD65: reapplying an erasure the database already holds -------------------------------------------------

    [Fact]
    public async Task PD65_a_backup_taken_after_the_erasure_committed_finishes_it_without_reapplying()
    {
        // [SCENARIO] PD65 (re-review of #51): P's full erasure committed on A, which stopped before its keys and log step
        // (PD39). B and B_keys are copied then - B already holds the erasure, as pending entries. A restarts and finishes
        // (log: master, document). B started with the live log already holds both entries: it shreds P's keys in B_keys
        // and emits no person-data.erasure-reapplied (one person-data.erased, as before). A second start adds nothing.
        var a = await server.CreateDatabaseAsync();
        var log = new InMemoryPersonalDataErasureLog();
        var crash = new KernelTestHooks { AfterErasureCommit = (_, _) => throw new InvalidOperationException("crash after the erasure committed") };
        await using (var kernel = await PostgresKernel.CreateAsync(a, Modules(), Options(log, hooks: crash), Ct))
        {
            await GivenTwoPeopleAsync(kernel);
            _clock.Now = PdData.ErasureDay;
            await Assert.ThrowsAnyAsync<Exception>(() => EraseAsync(kernel, PdData.Erase(PdData.P), Ct));
        }

        var b = await CopyDatabaseAsync(a);
        var bKeys = await CopyDatabaseAsync(PostgresPersonalDataKeyStore.DefaultConnectionString(a));
        await using (var restarted = await PostgresKernel.CreateAsync(a, Modules(), Options(log), Ct))
        {
        }

        Assert.Equal([Master, Document], (await log.ReadAsync(Ctx.Tenant, Ct)).Select(e => e.Erasure.Key));
        var store = await PostgresPersonalDataKeyStore.CreateAsync(bKeys, Ct);
        _clock.Now = PdData.ErasureDay.AddDays(3);

        await using (var restored = await PostgresKernel.CreateAsync(b, Modules(), Options(log, store), Ct))
        {
            var events = (await restored.ReadLogAsync(Ct)).Select(e => e.Event).ToArray();
            Assert.Empty(events.OfType<PersonalDataErasureReapplied>());
            Assert.Single(events.OfType<PersonalDataErased>());
            Assert.Equal(ErasedPersonalData.Placeholder, (await restored.StateAsync<PdPerson>(PdModule.Person(PdData.P), Ct))?.Name);
        }

        Assert.Equal((PersonalDataKeyStatus.Erased, PersonalDataKeyStatus.Erased), (await StatusAsync(bKeys, PdData.P, Master), await StatusAsync(bKeys, PdData.P, Document)));
        await using (var again = await PostgresKernel.CreateAsync(b, Modules(), Options(log, store), Ct))
        {
            Assert.Empty((await again.ReadLogAsync(Ct)).Select(e => e.Event).OfType<PersonalDataErasureReapplied>());
        }

        Assert.Equal(2, (await log.ReadAsync(Ctx.Tenant, Ct)).Count);
    }

    [Fact]
    public async Task PD65_a_backup_taken_after_the_document_key_shredding_committed_finishes_it_without_reapplying()
    {
        // [SCENARIO] PD65 (re-review of #51): P erased during retention (log: master). On 1 Jan 2034 maintenance's
        // document-key shredding committed on A, which stopped before its key and log step. B and B_keys are copied then.
        // A restarts and finishes (log: master, document). B started with the live log already holds the shredding: it
        // erases the document key in B_keys and emits no person-data.erasure-reapplied (one document-key-shredded, as
        // before); maintenance on B finds nothing; a second start adds nothing.
        var a = await server.CreateDatabaseAsync();
        var log = new InMemoryPersonalDataErasureLog();
        var crashOnShred = new KernelTestHooks
        {
            AfterErasureCommit = (plan, _) => Is<ShredPersonalDataDocumentKey>(plan) ? throw new InvalidOperationException("crash after the shredding committed") : Task.CompletedTask,
        };
        await using (var kernel = await PostgresKernel.CreateAsync(a, Modules(), Options(log, hooks: crashOnShred), Ct))
        {
            await GivenTwoPeopleAsync(kernel);
            _clock.Now = PdData.InRetention;
            Assert.True((await EraseAsync(kernel, PdData.Erase(PdData.P), Ct)).Committed);
            _clock.Now = PdData.ErasureDay;
            await Assert.ThrowsAnyAsync<Exception>(() => kernel.RunPersonalDataMaintenanceAsync(Ct));
        }

        var b = await CopyDatabaseAsync(a);
        var bKeys = await CopyDatabaseAsync(PostgresPersonalDataKeyStore.DefaultConnectionString(a));
        await using (var restarted = await PostgresKernel.CreateAsync(a, Modules(), Options(log), Ct))
        {
        }

        Assert.Equal([Master, Document], (await log.ReadAsync(Ctx.Tenant, Ct)).Select(e => e.Erasure.Key));
        var store = await PostgresPersonalDataKeyStore.CreateAsync(bKeys, Ct);
        _clock.Now = PdData.ErasureDay.AddDays(3);

        await using (var restored = await PostgresKernel.CreateAsync(b, Modules(), Options(log, store), Ct))
        {
            var events = (await restored.ReadLogAsync(Ct)).Select(e => e.Event).ToArray();
            Assert.Empty(events.OfType<PersonalDataErasureReapplied>());
            Assert.Single(events.OfType<PersonalDataDocumentKeyShredded>());
            Assert.Equal(0, await restored.RunPersonalDataMaintenanceAsync(Ct));
        }

        Assert.Equal(PersonalDataKeyStatus.Erased, await StatusAsync(bKeys, PdData.P, Document));
        await using (var again = await PostgresKernel.CreateAsync(b, Modules(), Options(log, store), Ct))
        {
            Assert.Empty((await again.ReadLogAsync(Ct)).Select(e => e.Event).OfType<PersonalDataErasureReapplied>());
        }

        Assert.Equal(2, (await log.ReadAsync(Ctx.Tenant, Ct)).Count);
    }

    [Fact]
    public async Task PD65_a_backup_restored_after_retention_ended_reapplies_the_document_entry_once_and_does_not_shred_it_again()
    {
        // [SCENARIO] PD65 (re-review of #51): P erased on A during retention (log: master); B and B_keys copied then. On 1
        // Jan 2034 A's maintenance shreds the document key (log: master, document). B started on 4 Jan 2034 with the live
        // log lacks only the document entry: one person-data.erasure-reapplied (document), the document key erased in
        // B_keys - and B neither shreds it a second time by its own maintenance (no document-key-shredded on B, no third
        // log entry) nor reapplies an entry for a key it already shredded. A second start adds nothing; maintenance on B
        // finds nothing.
        var a = await server.CreateDatabaseAsync();
        var log = new InMemoryPersonalDataErasureLog();
        await using (var kernel = await PostgresKernel.CreateAsync(a, Modules(), Options(log), Ct))
        {
            await GivenTwoPeopleAsync(kernel);
            _clock.Now = PdData.InRetention;
            Assert.True((await EraseAsync(kernel, PdData.Erase(PdData.P), Ct)).Committed);
        }

        var b = await CopyDatabaseAsync(a);
        var bKeys = await CopyDatabaseAsync(PostgresPersonalDataKeyStore.DefaultConnectionString(a));
        await using (var live = await PostgresKernel.CreateAsync(a, Modules(), Options(log), Ct))
        {
            _clock.Now = PdData.ErasureDay;
            await live.RunPersonalDataMaintenanceAsync(Ct);
        }

        Assert.Equal([Master, Document], (await log.ReadAsync(Ctx.Tenant, Ct)).Select(e => e.Erasure.Key));
        var store = await PostgresPersonalDataKeyStore.CreateAsync(bKeys, Ct);
        _clock.Now = PdData.ErasureDay.AddDays(3);

        await using (var restored = await PostgresKernel.CreateAsync(b, Modules(), Options(log, store), Ct))
        {
            var events = (await restored.ReadLogAsync(Ct)).Select(e => e.Event).ToArray();
            Assert.Equal([Document], events.OfType<PersonalDataErasureReapplied>().Select(r => r.Key));
            Assert.Empty(events.OfType<PersonalDataDocumentKeyShredded>());
            Assert.Equal(0, await restored.RunPersonalDataMaintenanceAsync(Ct));
        }

        Assert.Equal((PersonalDataKeyStatus.Erased, PersonalDataKeyStatus.Erased), (await StatusAsync(bKeys, PdData.P, Master), await StatusAsync(bKeys, PdData.P, Document)));
        await using (var again = await PostgresKernel.CreateAsync(b, Modules(), Options(log, store), Ct))
        {
            Assert.Single((await again.ReadLogAsync(Ct)).Select(e => e.Event).OfType<PersonalDataErasureReapplied>());
        }

        Assert.Equal(2, (await log.ReadAsync(Ctx.Tenant, Ct)).Count);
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
