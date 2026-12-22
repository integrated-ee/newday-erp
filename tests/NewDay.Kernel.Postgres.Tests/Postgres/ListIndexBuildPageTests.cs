using System.Collections.Concurrent;
using System.Globalization;
using NewDay.Kernel.Testing;
using NewDay.Kernel.Tests.Toy;
using Npgsql;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// The first-start build of a list index reads the stored states a page at a time (docs/specs/global-search.md GS81: a small
/// server must not hold a whole category): the entries are those the commits wrote, whatever page a state is on, and the
/// personal-data keys of a page are fetched in one round trip.
/// </summary>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class ListIndexBuildPageTests(PostgresServer server)
{
    /// <summary>Two whole pages, so the last page read is an empty one.</summary>
    private const int Parts = 2000;

    /// <summary>The keys of an in-memory store, and how many each round trip asked for.</summary>
    private sealed class CountingKeys : IPersonalDataKeyStore
    {
        private readonly InMemoryPersonalDataKeyStore _keys = new();

        public ConcurrentQueue<int> Rounds { get; } = new();

        public Task<PersonalDataKey?> GetOrCreateAsync(TenantId tenant, PersonalDataSubject subject, PersonalDataKeyKind kind, CancellationToken cancellationToken = default) =>
            _keys.GetOrCreateAsync(tenant, subject, kind, cancellationToken);

        public Task<PersonalDataKey?> FindAsync(TenantId tenant, PersonalDataSubject subject, PersonalDataKeyKind kind, CancellationToken cancellationToken = default) =>
            _keys.FindAsync(tenant, subject, kind, cancellationToken);

        public Task<PersonalDataKeyStatus> StatusAsync(TenantId tenant, PersonalDataSubject subject, PersonalDataKeyKind kind, CancellationToken cancellationToken = default) =>
            _keys.StatusAsync(tenant, subject, kind, cancellationToken);

        public Task<bool> EraseAsync(TenantId tenant, PersonalDataSubject subject, PersonalDataKeyKind kind, CancellationToken cancellationToken = default) =>
            _keys.EraseAsync(tenant, subject, kind, cancellationToken);

        public Task<IReadOnlyDictionary<(PersonalDataSubject Subject, PersonalDataKeyKind Kind), PersonalDataKeyLookup>> FindManyAsync(
            TenantId tenant, IReadOnlyCollection<(PersonalDataSubject Subject, PersonalDataKeyKind Kind)> keys, CancellationToken cancellationToken = default)
        {
            Rounds.Enqueue(keys.Count);
            return ((IPersonalDataKeyStore)_keys).FindManyAsync(tenant, keys, cancellationToken);
        }
    }

    private static async Task<List<string>> EntriesAsync(string database)
    {
        await using var data = NpgsqlDataSource.Create(database);
        await using var command = data.CreateCommand("SELECT index_name || ' ' || partition || ' ' || sort_key || ' ' || key FROM list_index_entry ORDER BY index_name, partition, sort_key, key");
        await using var reader = await command.ExecuteReaderAsync(Ct);
        var entries = new List<string>();
        while (await reader.ReadAsync(Ct))
        {
            entries.Add(reader.GetString(0));
        }

        return entries;
    }

    [Fact]
    public async Task The_build_over_several_pages_writes_the_entries_the_commits_wrote_with_one_key_round_trip_a_page()
    {
        var database = await server.CreateDatabaseAsync();
        var keys = new CountingKeys();
        var options = new PostgresKernelOptions { PersonalDataKeys = keys };
        await using (var first = await PostgresKernel.CreateAsync(database, [new SearchToyModule()], options, Ct))
        {
            // One owner a command: the reason of a command is sealed once for each person it touches, one seal inside the
            // other, so many persons in one command make its audit record grow without bound.
            foreach (var batch in Enumerable.Range(1, Parts).Chunk(100))
            {
                Command[] commands = [.. batch.Select(n => new SaveSearchParts(
                    Guid.NewGuid(), [new SearchPartInput(Guid.NewGuid(), "P-" + n.ToString(CultureInfo.InvariantCulture), "Tamme uks", "Mari " + n.ToString(CultureInfo.InvariantCulture))]))];
                var result = await first.ExecuteAsync(Ctx, CommandPlan.Of(commands), Ct);
                Assert.True(result.Committed && result.Succeeded, Canon.Json(result.Errors));
            }
        }

        var written = await EntriesAsync(database);
        Assert.True(written.Count > Parts);
        await using (var data = NpgsqlDataSource.Create(database))
        {
            await using var command = data.CreateCommand("DELETE FROM list_index_entry; DELETE FROM list_index");
            await command.ExecuteNonQueryAsync(Ct);
        }

        keys.Rounds.Clear();
        await using (await PostgresKernel.CreateAsync(database, [new SearchToyModule()], options, Ct))
        {
            Assert.Equal(written, await EntriesAsync(database));
        }

        // 2 000 owners in pages of 1 000, master and document key each: two round trips, not one a person.
        Assert.Equal([2000, 2000], keys.Rounds);
    }
}
