using NewDay.Kernel.Testing;
using Npgsql;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// #786 on PostgreSQL: loading the rows a plan folds together changes no outcome when a concurrent commit changes which
/// rows those are, or what they hold, between the plan's two phases.
/// </summary>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class BatchedReadConcurrencyTests(PostgresServer server) : IAsyncDisposable
{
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
    private async Task<(PostgresKernel Kernel, PostgresKernel Other)> StartPairAsync(IModule module, HotStreamMode mode = HotStreamMode.LockFirst)
    {
        var connectionString = await server.CreateDatabaseAsync();
        _other = await PostgresKernel.CreateAsync(connectionString, [module], null, Ct);
        _kernel = await PostgresKernel.CreateAsync(
            connectionString,
            [module],
            new PostgresKernelOptions { Hooks = _interference.Hooks, HotStreams = mode, HotStreamWindow = TimeSpan.FromMinutes(5) },
            Ct);
        return (_kernel, _other);
    }

    private Task<ExecutionResult> ExecuteInterferedAsync(PostgresKernel kernel, Command command, Func<CancellationToken, Task> between)
    {
        _interference.Target = command.CommandId;
        _interference.Action = between;
        return kernel.ExecuteAsync(Ctx, CommandPlan.Of(command), Ct);
    }

    private static async Task AssertStoredEqualsReplayAsync(PostgresKernel kernel) =>
        Assert.Equal(Canon.Streams(await kernel.ReplayAsync(Ct)), Canon.Streams(await kernel.StreamsAsync(Ct)));

    private static StreamSnapshot Total(decimal amount, int shipments) => new(new ToyTargetTotal(amount, shipments), shipments);

    [Theory]
    [InlineData(HotStreamMode.LockFirst, true)]
    [InlineData(HotStreamMode.LockFirst, false)]
    [InlineData(HotStreamMode.Optimistic, true)]
    [InlineData(HotStreamMode.Optimistic, false)]
    public async Task B3_a_second_decision_that_keys_another_row_folds_that_row_as_the_concurrent_commit_left_it(HotStreamMode mode, bool newRowExisted)
    {
        // [SCENARIO] #786 B3: route R points at "old"; a shipment on R is decided for row old. Before its locks another
        // server points R at "new" and ships 5 on R, so row new changes (or first appears) too. The plan is decided again:
        // it folds row new on top of the other server's 5, and row old keeps what it had.
        var (kernel, other) = await StartPairAsync(new ToyRouteModule(), mode);
        await other.GivenAsync(new SetRoute(Id(), "R", "old"), new ShipOnRoute(Id(), "S0", "R", 1m));
        if (newRowExisted)
        {
            await other.GivenAsync(new SetRoute(Id(), "Q", "new"), new ShipOnRoute(Id(), "S0", "Q", 2m));
        }

        var reruns = kernel.Reruns;

        var result = await ExecuteInterferedAsync(
            kernel,
            new ShipOnRoute(Id(), "S1", "R", 7m),
            ct => other.GivenAsync(new SetRoute(Id(), "R", "new"), new ShipOnRoute(Id(), "S2", "R", 5m)));

        Assert.True(result.Committed, Canon.Json(result.Errors));
        Assert.True(kernel.Reruns > reruns, "The route the plan read changed before its locks, so it must be decided again.");
        Assert.Equal(new ShippedOnRoute("S1", "new", 7m), Assert.Single(result.Events).Event);
        Assert.Equal(Total(1m, 1), await kernel.LoadAsync(ToyRouteModule.Total("old"), Ct));
        Assert.Equal(newRowExisted ? Total(14m, 3) : Total(12m, 2), await kernel.LoadAsync(ToyRouteModule.Total("new"), Ct));
        await AssertStoredEqualsReplayAsync(kernel);
    }

    [Fact]
    public async Task B3_a_lock_first_plan_that_keys_another_row_on_the_locked_view_folds_that_row_as_it_is_now()
    {
        // [SCENARIO] #786 B3 on a hot route: a first conflict makes R hot, so the next shipment decides on the locked view
        // and its first decision only names the locks. R moves to "third", whose row another server changed meanwhile.
        var (kernel, other) = await StartPairAsync(new ToyRouteModule());
        await other.GivenAsync(new SetRoute(Id(), "Q", "third"), new ShipOnRoute(Id(), "S0", "Q", 2m), new SetRoute(Id(), "R", "old"));
        var first = await ExecuteInterferedAsync(kernel, new ShipOnRoute(Id(), "S1", "R", 1m), ct => other.GivenAsync(new SetRoute(Id(), "R", "new")));
        Assert.True(first.Committed, Canon.Json(first.Errors));
        var lockFirst = kernel.LockFirstPlans;

        var second = await ExecuteInterferedAsync(
            kernel,
            new ShipOnRoute(Id(), "S1", "R", 7m),
            ct => other.GivenAsync(new SetRoute(Id(), "R", "third"), new ShipOnRoute(Id(), "S2", "R", 5m)));

        Assert.True(second.Committed, Canon.Json(second.Errors));
        Assert.True(kernel.LockFirstPlans > lockFirst, "R had a conflict just before, so the second shipment must have run lock-first.");
        Assert.Equal(new ShippedOnRoute("S1", "third", 7m), Assert.Single(second.Events).Event);
        Assert.Equal(0, (await kernel.LoadAsync(ToyRouteModule.Total("old"), Ct)).Version);
        Assert.Equal(Total(1m, 1), await kernel.LoadAsync(ToyRouteModule.Total("new"), Ct));
        Assert.Equal(Total(14m, 3), await kernel.LoadAsync(ToyRouteModule.Total("third"), Ct));
        Assert.Equal(new StreamSnapshot(new ToyShipments(2), 2), await kernel.LoadAsync(ToyRouteModule.Shipments("S1"), Ct));
        await AssertStoredEqualsReplayAsync(kernel);
    }

    [Fact]
    public async Task B3_rows_of_one_event_that_a_concurrent_commit_changed_or_created_are_folded_as_they_are_under_the_locks()
    {
        // [SCENARIO] #786 B3, blind folds: our event keys a, b, c (existing) and d (absent). Before the locks another commit
        // adds to b and creates d. We read none of them, so there is no rerun; each row is folded on what is stored now.
        var (kernel, other) = await StartPairAsync(new ToySplitModule());
        await other.GivenAsync(new Allocate(Id(), [new("a", 1m), new("b", 2m), new("c", 3m)]));
        var reruns = kernel.Reruns;

        var result = await ExecuteInterferedAsync(
            kernel,
            new Allocate(Id(), [new("a", 10m), new("b", 20m), new("c", 30m), new("d", 40m)]),
            ct => other.GivenAsync(new Allocate(Id(), [new("b", 200m), new("d", 400m)])));

        Assert.True(result.Committed, Canon.Json(result.Errors));
        Assert.Equal(reruns, kernel.Reruns);
        Assert.Equal(new StreamSnapshot(new ToySplitTotal(11m, 2), 2), await kernel.LoadAsync(ToySplitModule.Total("a"), Ct));
        Assert.Equal(new StreamSnapshot(new ToySplitTotal(222m, 3), 3), await kernel.LoadAsync(ToySplitModule.Total("b"), Ct));
        Assert.Equal(new StreamSnapshot(new ToySplitTotal(33m, 2), 2), await kernel.LoadAsync(ToySplitModule.Total("c"), Ct));
        Assert.Equal(new StreamSnapshot(new ToySplitTotal(440m, 2), 2), await kernel.LoadAsync(ToySplitModule.Total("d"), Ct));
        await AssertStoredEqualsReplayAsync(kernel);
    }
}

/// <summary>
/// #786 with sealed rows (docs/specs/slice-4/personal-data.md, model 3-6): rows of several subjects loaded together are
/// opened with each subject's own key before they are folded, also when the keys were not fetched yet, and an erasure
/// between the phases has the outcome it has when rows are loaded one at a time. The in-memory kernel, which loads one row
/// at a time, gives that outcome.
/// </summary>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class BatchedSealedReadTests(PostgresServer server)
{
    private readonly PdClock _clock = new();

    private static IModule[] Modules() => [new PdModule(), new PdCardModule()];

    /// <summary>P and Q registered, each with a card, and they met once.</summary>
    private static Command[] Givens() =>
    [
        PdData.RegisterP(),
        PdData.RegisterQ(),
        new IssueCard(PdData.Id(), PdData.P, PdData.PName),
        new IssueCard(PdData.Id(), PdData.Q, PdData.QName),
        new MeetPeople(PdData.Id(), PdData.P, PdData.Q),
    ];

    private PostgresKernelOptions Options(IPersonalDataErasureLog log, KernelTestHooks? hooks = null) =>
        new() { Time = _clock, ErasureLog = log, Hooks = hooks };

    /// <summary>
    /// A kernel on a database another kernel (now stopped) wrote the givens to: it has fetched no subject's key itself.
    /// </summary>
    private async Task<PostgresUnderTest> StartOnGivenAsync(KernelTestHooks? hooks = null)
    {
        var connectionString = await server.CreateDatabaseAsync();
        var log = new InMemoryPersonalDataErasureLog();
        await using (var writer = await PostgresKernel.CreateAsync(connectionString, Modules(), Options(log), Ct))
        {
            await writer.GivenAsync(Givens());
        }

        return new PostgresUnderTest(await PostgresKernel.CreateAsync(connectionString, Modules(), Options(log, hooks), Ct), connectionString);
    }

    private static async Task<IReadOnlyList<string>> StoredCardsAsync(string connectionString)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(Ct);
        await using var command = new NpgsqlCommand("SELECT state::text FROM stream WHERE category = 'pd-card.card' ORDER BY key", connection);
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var rows = new List<string>();
        while (await reader.ReadAsync(Ct))
        {
            rows.Add(reader.GetString(0));
        }

        return rows;
    }

    private static StreamSnapshot Card(Guid person, string name, int meetings) => new(new PdCard(person, name, meetings), meetings + 1);

    /// <summary>What a caller sees of the plan and of both cards afterwards.</summary>
    private static async Task<string> OutcomeAsync(IKernelUnderTest kernel, ExecutionResult result) => Canon.Json(new
    {
        result.Committed,
        Errors = result.Errors.Select(e => e.Code).ToArray(),
        P = await kernel.LoadAsync(PdCardModule.Card(PdData.P)),
        Q = await kernel.LoadAsync(PdCardModule.Card(PdData.Q)),
        Meetings = await kernel.LoadAsync(PdCardModule.Meetings),
    });

    [Fact]
    public async Task B4_two_sealed_rows_of_two_subjects_folded_by_one_step_keep_their_real_texts()
    {
        // [SCENARIO] #786 B4: a meeting's event names P and Q by id only; both cards exist, sealed, and neither key is
        // fetched yet. The committed cards hold each person's own name, sealed at rest, and the counts went up.
        await using var kernel = await StartOnGivenAsync();
        var meet = new MeetPeople(PdData.Id(), PdData.P, PdData.Q);

        var simulated = await kernel.SimulateAsync(meet);
        var result = await kernel.ExecuteAsync(meet);

        Assert.True(result.Committed, Canon.Json(result.Errors));
        Assert.Equal(Canon.Steps(result), Canon.Steps(simulated));
        Assert.Equal(Card(PdData.P, PdData.PName, 2), await kernel.LoadAsync(PdCardModule.Card(PdData.P)));
        Assert.Equal(Card(PdData.Q, PdData.QName, 2), await kernel.LoadAsync(PdCardModule.Card(PdData.Q)));
        var stored = await StoredCardsAsync(kernel.ConnectionString);
        Assert.Equal(2, stored.Count);
        Assert.All(stored, row =>
        {
            Assert.Contains(PersonalDataCipher.Prefix, row, StringComparison.Ordinal);
            Assert.DoesNotContain(ErasedPersonalData.Placeholder, row, StringComparison.Ordinal);
            Assert.DoesNotContain(PdData.PName, row, StringComparison.Ordinal);
            Assert.DoesNotContain(PdData.QName, row, StringComparison.Ordinal);
        });
        Assert.Equal(Canon.Streams(await kernel.ReplayAsync()), Canon.Streams(await kernel.StreamsAsync()));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task B4_a_subject_erased_between_the_phases_gives_the_outcome_of_folding_one_row_at_a_time(bool named)
    {
        // [SCENARIO] #786 B4: the meeting is decided with both cards open; before its locks P is erased (both keys
        // shredded). Expected: exactly what the in-memory kernel, which loads row by row, gives for the same meeting after
        // the erasure. An event with P's name is refused subject-erased (personal-data model 6); in every case P's name is
        // gone, and Q's card still holds Q's name.
        Command Meet() => named
            ? new MeetPeopleNamed(PdData.Id(), PdData.P, PdData.PName, PdData.Q, PdData.QName)
            : new MeetPeople(PdData.Id(), PdData.P, PdData.Q);
        _clock.Now = PdData.Nov5;

        await using var reference = new InMemoryUnderTest(new InMemoryKernel(ModuleCatalog.Build(Modules()), _clock));
        await reference.GivenAsync(Givens());
        var referenceErase = await reference.ExecuteAsync(PdData.Person(_clock), PdData.Erase(PdData.P));
        Assert.True(referenceErase.Committed, Canon.Json(referenceErase.Errors));
        var expected = await OutcomeAsync(reference, await reference.ExecuteAsync(Meet()));

        var interference = new Interference();
        await using var kernel = await StartOnGivenAsync(interference.Hooks);
        var erasedBetween = false;
        var meet = Meet();
        interference.Target = meet.CommandId;
        interference.Action = async ct =>
        {
            var erased = await kernel.Kernel.ExecuteAsync(PdData.Person(_clock), CommandPlan.Of(PdData.Erase(PdData.P)), ct);
            Assert.True(erased.Committed, Canon.Json(erased.Errors));
            erasedBetween = true;
        };

        var result = await kernel.ExecuteAsync(meet);

        Assert.True(erasedBetween, "P must have been erased between the phases.");
        Assert.Equal(expected, await OutcomeAsync(kernel, result));
        if (named)
        {
            Assert.False(result.Committed);
            Assert.Equal(PersonalDataErrorCodes.SubjectErased, Assert.Single(result.Errors).Code);
            Assert.Equal(Card(PdData.Q, PdData.QName, 1), await kernel.LoadAsync(PdCardModule.Card(PdData.Q)));
        }

        Assert.Equal(ErasedPersonalData.Placeholder, (await kernel.StateAsync<PdCard>(PdCardModule.Card(PdData.P)))?.Name);
        Assert.Equal(PdData.QName, (await kernel.StateAsync<PdCard>(PdCardModule.Card(PdData.Q)))?.Name);
        var plaintext = await DatabaseScan.TablesContainingAsync(kernel.ConnectionString, PdData.PName);
        Assert.True(plaintext.Count == 0, "P's name is stored in plaintext in: " + string.Join(", ", plaintext));
        Assert.Equal(Canon.Streams(await kernel.ReplayAsync()), Canon.Streams(await kernel.StreamsAsync()));
    }
}
