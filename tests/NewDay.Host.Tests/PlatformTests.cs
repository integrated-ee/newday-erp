using System.Text;
using Microsoft.Extensions.Configuration;
using NewDay.Platform;

namespace NewDay.Host.Tests;

public sealed class LocalFolderBlobStoreTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "newday-blobs-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public async Task A_blob_round_trips_and_can_be_deleted()
    {
        var store = new LocalFolderBlobStore(_root);
        var key = new BlobKey("attachments", "2026/11/invoice.pdf");
        var ct = TestContext.Current.CancellationToken;

        await store.PutAsync(key, new MemoryStream(Encoding.UTF8.GetBytes("hello")), ct);
        Assert.True(await store.ExistsAsync(key, ct));
        await using (var stream = await store.OpenReadAsync(key, ct))
        {
            Assert.Equal("hello", await new StreamReader(stream!).ReadToEndAsync(ct));
        }

        await store.PutAsync(key, new MemoryStream(Encoding.UTF8.GetBytes("replaced")), ct);
        await using (var stream = await store.OpenReadAsync(key, ct))
        {
            Assert.Equal("replaced", await new StreamReader(stream!).ReadToEndAsync(ct));
        }

        await store.DeleteAsync(key, ct);
        Assert.False(await store.ExistsAsync(key, ct));
        Assert.Null(await store.OpenReadAsync(key, ct));
    }

    [Fact]
    public async Task A_root_with_a_trailing_separator_works()
    {
        var store = new LocalFolderBlobStore(_root + Path.DirectorySeparatorChar);
        var key = new BlobKey("attachments", "a.txt");

        await store.PutAsync(key, new MemoryStream([1, 2, 3]), TestContext.Current.CancellationToken);

        Assert.True(await store.ExistsAsync(key, TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData("attachments", "../secret")]
    [InlineData("attachments", "a/../../b")]
    [InlineData("attachments", "/etc/passwd")]
    [InlineData("attachments", "a\\b")]
    [InlineData("../x", "a")]
    [InlineData("Attachments", "a")]
    public void Keys_that_could_escape_the_store_are_refused(string container, string name) =>
        Assert.Throws<ArgumentException>(() => new BlobKey(container, name));
}

public sealed class ConfigurationSecretStoreTests
{
    [Fact]
    public async Task Secrets_come_from_configuration_under_Secrets()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { ["Secrets:api-key"] = "s3cret" })
            .Build();
        var store = new ConfigurationSecretStore(configuration);

        Assert.Equal("s3cret", await store.GetSecretAsync("api-key", TestContext.Current.CancellationToken));
        Assert.Null(await store.GetSecretAsync("missing", TestContext.Current.CancellationToken));
    }
}
