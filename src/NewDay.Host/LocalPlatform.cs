using System.Runtime.InteropServices;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using NewDay.Platform;
using Npgsql;

namespace NewDay.Host;

/// <summary>
/// <see cref="IBlobStore"/> on a local folder: <c>{root}/{container}/{name}</c>. For development and
/// tests; the cloud uses Blob Storage behind the same interface. Writes go to a temporary file first
/// and are moved (or, for a put-if-absent on Unix, hard-linked) into place, so a reader never sees half a blob.
/// </summary>
public sealed class LocalFolderBlobStore : IBlobStore
{
    private readonly string _root;

    /// <summary>Creates the store; the folder is created on first write.</summary>
    /// <param name="root">The root folder.</param>
    public LocalFolderBlobStore(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        _root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
    }

    /// <inheritdoc />
    public async Task PutAsync(BlobKey key, Stream content, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        var path = PathOf(key);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                await content.CopyToAsync(file, cancellationToken).ConfigureAwait(false);
            }

            File.Move(temp, path, overwrite: true);
        }
        finally
        {
            File.Delete(temp);
        }
    }

    /// <inheritdoc />
    public async Task<bool> PutIfAbsentAsync(BlobKey key, Stream content, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        var path = PathOf(key);
        if (File.Exists(path))
        {
            return false;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                await content.CopyToAsync(file, cancellationToken).ConfigureAwait(false);
            }

            // Never replaces: when another writer published its copy first, that blob stands and this one was not needed.
            return Publish(temp, path);
        }
        catch (IOException) when (File.Exists(path))
        {
            return false;
        }
        finally
        {
            File.Delete(temp);
        }
    }

    /// <inheritdoc />
    public Task<Stream?> OpenReadAsync(BlobKey key, CancellationToken cancellationToken = default)
    {
        var path = PathOf(key);
        Stream? stream = File.Exists(path) ? new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true) : null;
        return Task.FromResult(stream);
    }

    /// <inheritdoc />
    public Task<bool> ExistsAsync(BlobKey key, CancellationToken cancellationToken = default) => Task.FromResult(File.Exists(PathOf(key)));

    /// <inheritdoc />
    public Task DeleteAsync(BlobKey key, CancellationToken cancellationToken = default)
    {
        File.Delete(PathOf(key));
        return Task.CompletedTask;
    }

    /// <summary>
    /// Puts the finished <paramref name="temp"/> file at <paramref name="path"/> in one atomic step that fails when a file
    /// is there: true when published, false when another writer's file was there first.
    /// </summary>
    /// <remarks>
    /// On Windows a move without overwrite is atomic (MoveFileEx without MOVEFILE_REPLACE_EXISTING). On Unix it is not:
    /// .NET checks that the target is absent and then calls rename(2), which replaces, so two writers that both pass the
    /// check both "win". link(2) creates the name only when it is absent, atomically; the temporary name is deleted by
    /// the caller.
    /// </remarks>
    private static bool Publish(string temp, string path)
    {
        if (OperatingSystem.IsWindows())
        {
            File.Move(temp, path, overwrite: false);
            return true;
        }

        if (Posix.Link(temp, path) == 0)
        {
            return true;
        }

        if (Marshal.GetLastPInvokeError() == Posix.EEXIST)
        {
            return false;
        }

        // A filesystem without hard links (FAT/exFAT, some SMB, FUSE or 9p mounts) refuses link(2) with an errno that
        // differs per system. Fall back to the move, as before: not atomic there, but it stores the blob, and a file
        // that appeared meanwhile makes it throw, which the caller answers as "already there".
        File.Move(temp, path, overwrite: false);
        return true;
    }

    private string PathOf(BlobKey key)
    {
        var path = Path.GetFullPath(Path.Combine(_root, key.Container, key.Name.Replace('/', Path.DirectorySeparatorChar)));
        return path.StartsWith(_root + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            ? path
            : throw new ArgumentException($"Blob key {key} resolves outside the store.", nameof(key));
    }
}

/// <summary>The POSIX calls the local folder store needs that .NET has no API for.</summary>
internal static class Posix
{
    /// <summary>The errno of a call whose target name exists (17 on Linux and macOS).</summary>
    internal const int EEXIST = 17;

    /// <summary>link(2): a new name for an existing file; fails with EEXIST, atomically, when the new name exists.</summary>
    /// <param name="existing">The existing file's path.</param>
    /// <param name="created">The new name.</param>
    /// <returns>0 when linked; -1 with errno set otherwise.</returns>
    internal static int Link(string existing, string created) => LinkNative(Utf8Z(existing), Utf8Z(created));

    private static byte[] Utf8Z(string path)
    {
        var bytes = new byte[System.Text.Encoding.UTF8.GetByteCount(path) + 1];
        System.Text.Encoding.UTF8.GetBytes(path, bytes);
        return bytes;
    }

    [DllImport("libc", EntryPoint = "link", SetLastError = true)]
    // Search paths matter only on Windows, which never calls this; the attribute satisfies CA5392.
    [DefaultDllImportSearchPaths(DllImportSearchPath.SafeDirectories)]
    private static extern int LinkNative(byte[] existing, byte[] created);
}

/// <summary>
/// <see cref="ISecretStore"/> over configuration: secret <c>x</c> is the setting <c>Secrets:x</c>.
/// Locally that comes from .NET user secrets (<c>dotnet user-secrets set "Secrets:x" "…"</c>) or the
/// environment variable <c>Secrets__x</c>; nothing is read from the repo.
/// </summary>
public sealed class ConfigurationSecretStore : ISecretStore
{
    private readonly IConfiguration _configuration;

    /// <summary>Creates the store.</summary>
    /// <param name="configuration">The configuration.</param>
    public ConfigurationSecretStore(IConfiguration configuration) =>
        _configuration = configuration ?? throw new ArgumentNullException(nameof(configuration));

    /// <inheritdoc />
    public ValueTask<string?> GetSecretAsync(string name, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        return ValueTask.FromResult(_configuration["Secrets:" + name]);
    }
}

/// <summary>Readiness check: the tenant database answers <c>SELECT 1</c>.</summary>
/// <param name="dataSource">The database.</param>
internal sealed class PostgresHealthCheck(NpgsqlDataSource dataSource) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            await using var command = dataSource.CreateCommand("SELECT 1");
            await command.ExecuteScalarAsync(timeout.Token).ConfigureAwait(false);
            return HealthCheckResult.Healthy();
        }
        catch (Exception e) when (e is NpgsqlException or OperationCanceledException && !cancellationToken.IsCancellationRequested)
        {
            return HealthCheckResult.Unhealthy("PostgreSQL is not reachable.", e);
        }
    }
}
