using System.Security.Cryptography;
using System.Text;
using NewDay.Kernel.Testing;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// Spec docs/specs/slice-4/personal-data.md PD7 (decision 4): what every <see cref="IPersonalDataKeyStore"/> guarantees,
/// for the in-memory store and the local PostgreSQL store (in a database of its own). Two 256-bit keys per tenant and
/// subject, each created once and the same on every later call (also under concurrent first use), and after erasure a
/// tombstone: no key, never created again. Erasing one kind leaves the other.
/// </summary>
public abstract class PersonalDataKeyStoreContract
{
    private const PersonalDataKeyKind Master = PersonalDataKeyKind.Master;

    private const PersonalDataKeyKind Document = PersonalDataKeyKind.Document;

    private static readonly TenantId OtherTenant = new(new Guid("00000000-0000-4000-8000-0000000000e2"));

    private static PersonalDataSubject Subject() => new("customer", Guid.NewGuid());

    /// <summary>A fresh, empty store.</summary>
    protected abstract Task<IPersonalDataKeyStore> NewStoreAsync();

    /// <summary>A second instance over the same storage as <paramref name="store"/> (itself, for the in-memory store).</summary>
    protected abstract Task<IPersonalDataKeyStore> SameStorageAsync(IPersonalDataKeyStore store);

    [Fact]
    public async Task PD7_a_key_is_created_once_and_found_again()
    {
        var store = await NewStoreAsync();
        var subject = Subject();
        Assert.Equal(PersonalDataKeyStatus.None, await store.StatusAsync(Ctx.Tenant, subject, Master, Ct));
        Assert.Null(await store.FindAsync(Ctx.Tenant, subject, Master, Ct));

        var created = await store.GetOrCreateAsync(Ctx.Tenant, subject, Master, Ct);
        var again = await store.GetOrCreateAsync(Ctx.Tenant, subject, Master, Ct);
        var found = await (await SameStorageAsync(store)).FindAsync(Ctx.Tenant, subject, Master, Ct);

        Assert.NotNull(created);
        Assert.Equal((subject, Master), (created.Subject, created.Kind));
        Assert.Equal(PersonalDataKey.Size, created.Material.Length);
        Assert.False(created.Material.ToArray().All(b => b == 0));
        Assert.Equal(created.Material.ToArray(), again!.Material.ToArray());
        Assert.Equal(created.Material.ToArray(), found!.Material.ToArray());
        Assert.Equal(PersonalDataKeyStatus.Active, await store.StatusAsync(Ctx.Tenant, subject, Master, Ct));
        Assert.Equal(PersonalDataKeyStatus.None, await store.StatusAsync(Ctx.Tenant, subject, Document, Ct));
    }

    [Fact]
    public async Task PD7_every_kind_subject_and_tenant_has_its_own_key()
    {
        var store = await NewStoreAsync();
        var subject = Subject();

        var master = (await store.GetOrCreateAsync(Ctx.Tenant, subject, Master, Ct))!.Material.ToArray();
        var document = (await store.GetOrCreateAsync(Ctx.Tenant, subject, Document, Ct))!.Material.ToArray();
        var otherKind = (await store.GetOrCreateAsync(Ctx.Tenant, new PersonalDataSubject("contact", subject.Id), Master, Ct))!.Material.ToArray();
        var otherTenant = (await store.GetOrCreateAsync(OtherTenant, subject, Master, Ct))!.Material.ToArray();

        Assert.Equal(4, new[] { master, document, otherKind, otherTenant }.Select(Convert.ToBase64String).Distinct().Count());
    }

    [Fact]
    public async Task PD7_erasure_destroys_one_key_for_good_and_is_idempotent()
    {
        var store = await NewStoreAsync();
        var subject = Subject();
        await store.GetOrCreateAsync(Ctx.Tenant, subject, Master, Ct);
        var document = (await store.GetOrCreateAsync(Ctx.Tenant, subject, Document, Ct))!.Material.ToArray();

        Assert.True(await store.EraseAsync(Ctx.Tenant, subject, Master, Ct));
        Assert.False(await store.EraseAsync(Ctx.Tenant, subject, Master, Ct));

        var later = await SameStorageAsync(store);
        Assert.Null(await later.FindAsync(Ctx.Tenant, subject, Master, Ct));
        Assert.Null(await later.GetOrCreateAsync(Ctx.Tenant, subject, Master, Ct));
        Assert.Equal(PersonalDataKeyStatus.Erased, await later.StatusAsync(Ctx.Tenant, subject, Master, Ct));
        Assert.Equal(document, (await later.FindAsync(Ctx.Tenant, subject, Document, Ct))!.Material.ToArray());
        Assert.Equal(PersonalDataKeyStatus.None, await later.StatusAsync(OtherTenant, subject, Master, Ct));
    }

    [Fact]
    public async Task PD7_erasing_a_key_that_never_existed_leaves_a_tombstone()
    {
        // A restored backup may replay the erasure of a key the store has not seen (PD40): no key may follow.
        var store = await NewStoreAsync();
        var subject = Subject();

        Assert.True(await store.EraseAsync(Ctx.Tenant, subject, Document, Ct));

        Assert.Equal(PersonalDataKeyStatus.Erased, await store.StatusAsync(Ctx.Tenant, subject, Document, Ct));
        Assert.Null(await store.GetOrCreateAsync(Ctx.Tenant, subject, Document, Ct));
    }

    [Fact]
    public async Task PD7_concurrent_first_uses_of_a_key_get_one_key()
    {
        var store = await NewStoreAsync();
        var second = await SameStorageAsync(store);
        var subject = Subject();

        var keys = await Task.WhenAll(Enumerable.Range(0, 16).Select(i => Task.Run(() => (i % 2 == 0 ? store : second).GetOrCreateAsync(Ctx.Tenant, subject, Master, Ct))));

        Assert.Single(keys.Select(k => Convert.ToBase64String(k!.Material)).Distinct());
    }
}

public sealed class InMemoryPersonalDataKeyStoreContract : PersonalDataKeyStoreContract
{
    protected override Task<IPersonalDataKeyStore> NewStoreAsync() => Task.FromResult<IPersonalDataKeyStore>(new InMemoryPersonalDataKeyStore());

    protected override Task<IPersonalDataKeyStore> SameStorageAsync(IPersonalDataKeyStore store) => Task.FromResult(store);
}

[Collection(PostgresCollectionDefinition.Name)]
public sealed class PostgresPersonalDataKeyStoreContract(PostgresServer server) : PersonalDataKeyStoreContract
{
    private readonly Dictionary<IPersonalDataKeyStore, string> _databases = [];

    protected override async Task<IPersonalDataKeyStore> NewStoreAsync()
    {
        var connectionString = await server.CreateDatabaseAsync();
        var store = await PostgresPersonalDataKeyStore.CreateAsync(connectionString, Ct);
        _databases[store] = connectionString;
        return store;
    }

    protected override async Task<IPersonalDataKeyStore> SameStorageAsync(IPersonalDataKeyStore store) =>
        await PostgresPersonalDataKeyStore.CreateAsync(_databases[store], Ct);
}

/// <summary>
/// Spec personal-data decision 7, PD35, PD41: the in-memory erasure log fails closed (no header: no reading, no appending),
/// hash-chains its entries per tenant, keeps one entry per subject and key, and <see cref="InMemoryPersonalDataErasureLog.Snapshot"/>
/// is a backup that later appends do not reach.
/// </summary>
public sealed class InMemoryPersonalDataErasureLogTests
{
    private static string Sha256Hex(string text) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(text))).ToLowerInvariant();

    [Fact]
    public async Task PD41_without_a_header_nothing_is_read_or_appended()
    {
        var log = new InMemoryPersonalDataErasureLog();
        var erasure = new PersonalDataErasure(Ctx.Tenant, new PersonalDataSubject("customer", Guid.NewGuid()), PersonalDataKeyKind.Master, Guid.NewGuid(), PdData.ErasureDay);

        Assert.Null(await log.HeadAsync(Ctx.Tenant, Ct));
        await Assert.ThrowsAsync<PersonalDataErasureLogException>(() => log.ReadAsync(Ctx.Tenant, Ct));
        await Assert.ThrowsAsync<PersonalDataErasureLogException>(() => log.AppendAsync(erasure, Ct));
    }

    [Fact]
    public async Task PD41_entries_are_chained_per_tenant_once_per_subject_and_key_and_a_snapshot_stays_as_taken()
    {
        var log = new InMemoryPersonalDataErasureLog();
        var p = new PersonalDataSubject("customer", Guid.NewGuid());
        var commandId = Guid.NewGuid();
        var header = Sha256Hex($"newday-erasure-log/v1/{Ctx.Tenant}");

        Assert.Equal(new PersonalDataErasureLogHead(Ctx.Tenant, 0, header), await log.CreateAsync(Ctx.Tenant, Ct));
        Assert.Equal(new PersonalDataErasureLogHead(Ctx.Tenant, 0, header), await log.CreateAsync(Ctx.Tenant, Ct));
        var backup = log.Snapshot();
        var master = new PersonalDataErasure(Ctx.Tenant, p, PersonalDataKeyKind.Master, commandId, PdData.ErasureDay);
        var first = await log.AppendAsync(master, Ct);
        var again = await log.AppendAsync(master with { CommandId = Guid.NewGuid() }, Ct);

        var expected = Sha256Hex(header + "\n" + $"1|{Ctx.Tenant}|{p}|master|{commandId:D}|2034-01-01T09:00:00.0000000Z");
        Assert.Equal(new PersonalDataErasureLogEntry(1, master, header, expected), first);
        Assert.Equal(first, again);
        Assert.Equal([first], await log.ReadAsync(Ctx.Tenant, Ct));
        Assert.Equal(new PersonalDataErasureLogHead(Ctx.Tenant, 1, expected), await log.HeadAsync(Ctx.Tenant, Ct));
        Assert.Equal(new PersonalDataErasureLogHead(Ctx.Tenant, 0, header), await backup.HeadAsync(Ctx.Tenant, Ct));
        Assert.Null(await log.HeadAsync(new TenantId(Guid.NewGuid()), Ct));
    }
}
