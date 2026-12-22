using NewDay.Kernel.Testing;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>What P's keys are when the kernel under test starts.</summary>
public enum KeyOfP
{
    /// <summary>There.</summary>
    Active,

    /// <summary>Erased by <c>personal-data.erase</c>.</summary>
    Erased,

    /// <summary>Gone without a tombstone (a broken store).</summary>
    Lost,
}

/// <summary>
/// #786, docs/adr/0047-prefetch-hint.md with sealed rows: "a sealed state whose personal data key is missing or erased [does]
/// not fail, and [does] not ask the keyring for a key, unless the stream is read. If it is read, it answers or fails exactly
/// as an unhinted read." Cards of P and Q (<see cref="PdCardModule"/>), written by an earlier process, so the kernel under test
/// has fetched no key yet; every request to the key store is recorded.
/// </summary>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class PrefetchSealedRowTests(PostgresServer server)
{
    private readonly PdClock _clock = new();

    private static IModule[] Modules(bool hints) => [new PdModule(), new PdCardModule(), new PdPeekModule(hints)];

    /// <summary>A key store that records which subjects' keys were asked for, and by which tenant.</summary>
    private sealed class RecordingKeyStore(IPersonalDataKeyStore inner) : IPersonalDataKeyStore
    {
        private readonly Lock _gate = new();
        private readonly List<(TenantId Tenant, Guid Subject)> _asked = [];

        public (TenantId Tenant, Guid Subject)[] Asked
        {
            get
            {
                lock (_gate)
                {
                    return [.. _asked];
                }
            }
        }

        public void Reset()
        {
            lock (_gate)
            {
                _asked.Clear();
            }
        }

        private void Note(TenantId tenant, PersonalDataSubject subject)
        {
            lock (_gate)
            {
                _asked.Add((tenant, subject.Id));
            }
        }

        public Task<PersonalDataKey?> GetOrCreateAsync(TenantId tenant, PersonalDataSubject subject, PersonalDataKeyKind kind, CancellationToken cancellationToken = default)
        {
            Note(tenant, subject);
            return inner.GetOrCreateAsync(tenant, subject, kind, cancellationToken);
        }

        public Task<PersonalDataKey?> FindAsync(TenantId tenant, PersonalDataSubject subject, PersonalDataKeyKind kind, CancellationToken cancellationToken = default)
        {
            Note(tenant, subject);
            return inner.FindAsync(tenant, subject, kind, cancellationToken);
        }

        public Task<PersonalDataKeyStatus> StatusAsync(TenantId tenant, PersonalDataSubject subject, PersonalDataKeyKind kind, CancellationToken cancellationToken = default)
        {
            Note(tenant, subject);
            return inner.StatusAsync(tenant, subject, kind, cancellationToken);
        }

        public Task<bool> EraseAsync(TenantId tenant, PersonalDataSubject subject, PersonalDataKeyKind kind, CancellationToken cancellationToken = default) =>
            inner.EraseAsync(tenant, subject, kind, cancellationToken);
    }

    private async Task<(PostgresKernel Kernel, RecordingKeyStore Keys)> StartAsync(bool hints, KeyOfP keyOfP)
    {
        var database = await server.CreateDatabaseAsync();
        var log = new InMemoryPersonalDataErasureLog();
        var store = new InMemoryPersonalDataKeyStore();
        await using (var writer = await PostgresKernel.CreateAsync(database, Modules(hints), new PostgresKernelOptions { Time = _clock, ErasureLog = log, PersonalDataKeys = store }, Ct))
        {
            await writer.GivenAsync(
                PdData.RegisterP(),
                PdData.RegisterQ(),
                new IssueCard(PdData.Id(), PdData.P, PdData.PName),
                new IssueCard(PdData.Id(), PdData.Q, PdData.QName),
                new MeetPeople(PdData.Id(), PdData.P, PdData.Q));
            if (keyOfP == KeyOfP.Erased)
            {
                var erased = await writer.ExecuteAsync(PdData.Person(_clock), CommandPlan.Of(PdData.Erase(PdData.P)), Ct);
                Assert.True(erased.Committed, Canon.Json(erased.Errors));
            }
        }

        if (keyOfP == KeyOfP.Lost)
        {
            store.Lose(Ctx.Tenant, PdModule.Subject(PdData.P), PersonalDataKeyKind.Master);
            store.Lose(Ctx.Tenant, PdModule.Subject(PdData.P), PersonalDataKeyKind.Document);
        }

        var keys = new RecordingKeyStore(store);
        var kernel = await PostgresKernel.CreateAsync(database, Modules(hints), new PostgresKernelOptions { Time = _clock, ErasureLog = log, PersonalDataKeys = keys }, Ct);
        keys.Reset();
        return (kernel, keys);
    }

    [Theory]
    [InlineData(KeyOfP.Active)]
    [InlineData(KeyOfP.Erased)]
    [InlineData(KeyOfP.Lost)]
    public async Task A_card_that_is_named_and_not_read_neither_fails_nor_asks_for_its_persons_key(KeyOfP keyOfP)
    {
        // [SCENARIO] ADR 0047 "What a stream named and never read does": P's and Q's cards are named, Q's is read. The outcome
        // and the ordered read set are the unhinted command's; the store is asked for Q's key only, for this tenant.
        var ids = (PdData.Id(), PdData.Id());
        var outcomes = new List<string>();
        foreach (var hints in new[] { true, false })
        {
            var (kernel, keys) = await StartAsync(hints, keyOfP);
            await using var _ = kernel;

            var simulated = await kernel.SimulateAsync(Ctx, CommandPlan.Of(new PeekCards(ids.Item1, [PdData.P, PdData.Q], [PdData.Q])), Ct);
            var executed = await kernel.ExecuteAsync(Ctx, CommandPlan.Of(new PeekCards(ids.Item2, [PdData.P, PdData.Q], [PdData.Q])), Ct);

            Assert.True(executed.Committed, Canon.Json(executed.Errors));
            Assert.Equal([new CardPeek(PdData.Q, 1, false)], executed.Events.Select(e => e.Event).OfType<CardsPeeked>().Single().Cards);
            Assert.DoesNotContain(executed.Steps[0].Reads, r => r.Stream == PdCardModule.Card(PdData.P));
            Assert.Contains(keys.Asked, a => a.Subject == PdData.Q); // Control: opening a card does ask the store.
            Assert.DoesNotContain(keys.Asked, a => a.Subject == PdData.P);
            Assert.All(keys.Asked, a => Assert.Equal(Ctx.Tenant, a.Tenant));
            outcomes.Add(PrefetchOutcome.Of(simulated) + PrefetchOutcome.Of(executed) + Canon.Json(keys.Asked.Select(a => a.Subject).ToArray()));
        }

        Assert.Equal(outcomes[1], outcomes[0]);
    }

    [Theory]
    [InlineData(KeyOfP.Active)]
    [InlineData(KeyOfP.Erased)]
    [InlineData(KeyOfP.Lost)]
    public async Task A_card_that_is_named_and_read_answers_or_fails_as_an_unhinted_read(KeyOfP keyOfP)
    {
        // [SCENARIO] ADR 0047 "If it is read, it answers or fails exactly as an unhinted read": the open name, the
        // placeholder of an erased person, and whatever a lost key gives.
        var ids = (PdData.Id(), PdData.Id());
        var outcomes = new List<string>();
        foreach (var hints in new[] { true, false })
        {
            var (kernel, keys) = await StartAsync(hints, keyOfP);
            await using var _ = kernel;
            var simulated = await PrefetchOutcome.OrFailureAsync(() => kernel.SimulateAsync(Ctx, CommandPlan.Of(new PeekCards(ids.Item1, [PdData.Q, PdData.P], [PdData.P, PdData.Q])), Ct));
            var executed = await PrefetchOutcome.OrFailureAsync(async () =>
            {
                var result = await kernel.ExecuteAsync(Ctx, CommandPlan.Of(new PeekCards(ids.Item2, [PdData.Q, PdData.P], [PdData.P, PdData.Q])), Ct);
                if (keyOfP != KeyOfP.Lost)
                {
                    Assert.True(result.Committed, Canon.Json(result.Errors));
                    Assert.Equal(
                        [new CardPeek(PdData.P, 1, keyOfP == KeyOfP.Erased), new CardPeek(PdData.Q, 1, false)],
                        result.Events.Select(e => e.Event).OfType<CardsPeeked>().Single().Cards);
                }

                return result;
            });
            Assert.Contains(keys.Asked, a => a.Subject == PdData.P);
            outcomes.Add(simulated + executed);
        }

        Assert.Equal(outcomes[1], outcomes[0]);
    }
}
