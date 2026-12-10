using System.Reflection;
using System.Text;
using CsCheck;
using NewDay.Kernel;
using NewDay.Platform;
using static NewDay.Modules.Documents.Tests.DocumentsTestData;

namespace NewDay.Modules.Documents.Tests;

/// <summary>Spec D32 and the content-addressing invariant: keys are the SHA-256 of the bytes, writes happen once, tenants are separate, reads verify.</summary>
public sealed class ContentStoreTests
{
    private static readonly TenantId TenantA = new(new Guid("aaaaaaaa-0000-4000-8000-000000000001"));

    private static readonly TenantId TenantB = new(new Guid("bbbbbbbb-0000-4000-8000-000000000002"));

    private static readonly CompanyId CompanyA = new(new Guid("cccccccc-0000-4000-8000-00000000000a"));

    private static readonly CompanyId CompanyB = new(new Guid("cccccccc-0000-4000-8000-00000000000b"));

    private static readonly byte[] Bytes = Encoding.UTF8.GetBytes("%PDF-1.7 the bytes");

    [Fact]
    public async Task D32_putting_the_same_bytes_twice_returns_the_same_reference_and_writes_one_blob()
    {
        var blobs = new MemoryBlobStore();
        var store = new ContentStore(blobs);

        var first = await store.PutAsync(TenantA, CompanyA, Bytes, Ct);
        var second = await store.PutAsync(TenantA, CompanyA, Bytes, Ct);

        Assert.Equal(new ContentRef(Sha256(Bytes), Bytes.Length), first);
        Assert.Equal(first, second);
        Assert.Equal(1, blobs.Puts);
        Assert.Equal(Bytes, Assert.Single(blobs.Blobs).Value);
    }

    [Fact]
    public async Task D32_the_blob_lives_in_the_tenants_container_under_its_hash()
    {
        var blobs = new MemoryBlobStore();
        var stored = await new ContentStore(blobs).PutAsync(TenantA, CompanyA, Bytes, Ct);

        var expected = new BlobKey("t-aaaaaaaa000040008000000000000001", $"c-cccccccc00004000800000000000000a/sha256/{stored.Sha256[..2]}/{stored.Sha256}");
        Assert.Equal(expected, ContentStore.KeyOf(TenantA, CompanyA, stored.Sha256));
        Assert.Equal(expected, Assert.Single(blobs.Blobs).Key);
    }

    [Fact]
    public async Task D32_another_tenant_cannot_read_the_content_and_storing_it_there_is_a_separate_blob()
    {
        var blobs = new MemoryBlobStore();
        var store = new ContentStore(blobs);
        var stored = await store.PutAsync(TenantA, CompanyA, Bytes, Ct);

        Assert.Null(await store.ReadAsync(TenantB, CompanyA, stored.Sha256, Ct));
        Assert.False(await store.ExistsAsync(TenantB, CompanyA, stored.Sha256, Ct));
        await store.PutAsync(TenantB, CompanyA, Bytes, Ct);
        Assert.Equal(2, blobs.Blobs.Count);
    }

    [Fact]
    public async Task D32_another_company_of_the_same_tenant_cannot_read_the_content_even_with_its_hash()
    {
        var blobs = new MemoryBlobStore();
        var store = new ContentStore(blobs);
        var stored = await store.PutAsync(TenantA, CompanyA, Bytes, Ct);

        Assert.Null(await store.ReadAsync(TenantA, CompanyB, stored.Sha256, Ct));
        Assert.False(await store.ExistsAsync(TenantA, CompanyB, stored.Sha256, Ct));
    }

    [Fact]
    public async Task D32_a_tampered_blob_is_refused_on_read()
    {
        var blobs = new MemoryBlobStore();
        var store = new ContentStore(blobs);
        var stored = await store.PutAsync(TenantA, CompanyA, Bytes, Ct);
        blobs.Tamper(ContentStore.KeyOf(TenantA, CompanyA, stored.Sha256), Encoding.UTF8.GetBytes("%PDF-1.7 other bytes"));

        await Assert.ThrowsAsync<ContentIntegrityException>(() => store.ReadAsync(TenantA, CompanyA, stored.Sha256, Ct));
    }

    [Fact]
    public async Task D32_existing_content_is_never_rewritten_even_if_the_blob_was_damaged()
    {
        // Write once: a second put of the same hash does not touch the stored blob (so it cannot "repair" or replace evidence).
        var blobs = new MemoryBlobStore();
        var store = new ContentStore(blobs);
        var stored = await store.PutAsync(TenantA, CompanyA, Bytes, Ct);
        var key = ContentStore.KeyOf(TenantA, CompanyA, stored.Sha256);
        var damaged = Encoding.UTF8.GetBytes("damaged");
        blobs.Tamper(key, damaged);

        await store.PutAsync(TenantA, CompanyA, Bytes, Ct);

        Assert.Equal(damaged, blobs.Blobs[key]);
        Assert.Equal(1, blobs.Puts);
    }

    [Fact]
    public async Task D32_unknown_content_reads_as_null()
    {
        var store = new ContentStore(new MemoryBlobStore());

        Assert.Null(await store.ReadAsync(TenantA, CompanyA, new string('0', 64), Ct));
    }

    [Theory]
    [InlineData("xyz")]
    [InlineData("ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789ABCDEF0123456789")]
    public void D32_a_malformed_hash_has_no_key(string sha) =>
        Assert.Throws<ArgumentException>(() => ContentStore.KeyOf(TenantA, CompanyA, sha));

    [Fact]
    public void D32_the_store_offers_no_way_to_delete_or_replace_content()
    {
        var methods = typeof(ContentStore).GetMethods(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly).Select(m => m.Name).ToArray();

        Assert.DoesNotContain(methods, m => m.Contains("Delete", StringComparison.OrdinalIgnoreCase) || m.Contains("Remove", StringComparison.OrdinalIgnoreCase) || m.Contains("Replace", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task D32_works_over_the_local_folder_store_the_host_uses_by_default()
    {
        var root = Path.Combine(Path.GetTempPath(), "newday-content-" + Guid.NewGuid().ToString("N"));
        try
        {
            var store = new ContentStore(new NewDayLocalFolder(root).Store);
            var stored = await store.PutAsync(TenantA, CompanyA, Bytes, Ct);

            Assert.Equal(Bytes, await store.ReadAsync(TenantA, CompanyA, stored.Sha256, Ct));
            Assert.True(File.Exists(Path.Combine(root, "t-aaaaaaaa000040008000000000000001", "c-cccccccc00004000800000000000000a", "sha256", stored.Sha256[..2], stored.Sha256)));
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public void Property_the_key_is_the_sha256_of_the_bytes_and_puts_are_idempotent() =>
        Gen.Byte.Array[1, 4096].Sample(bytes =>
        {
            var blobs = new MemoryBlobStore();
            var store = new ContentStore(blobs);
            var a = store.PutAsync(TenantA, CompanyA, bytes).GetAwaiter().GetResult();
            var b = store.PutAsync(TenantA, CompanyA, bytes).GetAwaiter().GetResult();
            return a == b
                && a.Sha256 == Sha256(bytes)
                && a.Length == bytes.Length
                && blobs.Puts == 1
                && blobs.Blobs[ContentStore.KeyOf(TenantA, CompanyA, a.Sha256)].AsSpan().SequenceEqual(bytes);
        }, iter: 200);

    /// <summary>A minimal local-folder <see cref="IBlobStore"/> stand-in with the host's layout (<c>{root}/{container}/{name}</c>).</summary>
    private sealed class NewDayLocalFolder(string root)
    {
        public IBlobStore Store { get; } = new FolderStore(root);

        private sealed class FolderStore(string root) : IBlobStore
        {
            private string PathOf(BlobKey key) => Path.Combine(root, key.Container, key.Name.Replace('/', Path.DirectorySeparatorChar));

            public async Task PutAsync(BlobKey key, Stream content, CancellationToken cancellationToken = default)
            {
                var path = PathOf(key);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                await using var file = File.Create(path);
                await content.CopyToAsync(file, cancellationToken);
            }

            public Task<Stream?> OpenReadAsync(BlobKey key, CancellationToken cancellationToken = default) =>
                Task.FromResult<Stream?>(File.Exists(PathOf(key)) ? File.OpenRead(PathOf(key)) : null);

            public Task<bool> ExistsAsync(BlobKey key, CancellationToken cancellationToken = default) => Task.FromResult(File.Exists(PathOf(key)));

            public Task DeleteAsync(BlobKey key, CancellationToken cancellationToken = default)
            {
                File.Delete(PathOf(key));
                return Task.CompletedTask;
            }
        }
    }
}
