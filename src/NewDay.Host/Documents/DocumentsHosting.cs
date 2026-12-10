using Microsoft.Extensions.Configuration;
using NewDay.Platform;

namespace NewDay.Host.Documents;

/// <summary>
/// The platform's file storage: the blob store chosen by <c>Storage:Provider</c>, and the download header every file
/// handed out from the books uses. Documents themselves (templates, rendering, the routes) come from the documents
/// module through its <see cref="IHostedModule"/> hook.
/// </summary>
public static class DocumentsHosting
{
    /// <summary>Configuration key of the blob store: <c>Local</c> (default).</summary>
    public const string StorageProviderKey = "Storage:Provider";

    /// <summary>Configuration key of the local blob store's folder.</summary>
    public const string BlobRootKey = "Storage:BlobRoot";

    /// <summary>
    /// The blob store of <c>Storage:Provider</c>: <c>Local</c> or nothing gives the local folder store under
    /// <c>Storage:BlobRoot</c>. Any other value stops start-up naming the setting; a cloud store is a later issue,
    /// behind the same interface (local first: nothing here needs a cloud account).
    /// </summary>
    /// <param name="configuration">The configuration.</param>
    /// <param name="contentRoot">The content root, under which the default folder <c>.data/blobs</c> lies.</param>
    /// <exception cref="InvalidOperationException">The provider is not supported.</exception>
    public static IBlobStore BlobStore(IConfiguration configuration, string contentRoot)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var provider = configuration[StorageProviderKey];
        if (!string.IsNullOrWhiteSpace(provider) && !string.Equals(provider, "Local", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException(
                $"{StorageProviderKey} '{provider}' is not supported. Use 'Local' (a folder, {BlobRootKey}); a cloud blob store is not part of this build.");
        }

        return new LocalFolderBlobStore(configuration[BlobRootKey] ?? Path.Combine(contentRoot, ".data", "blobs"));
    }

    /// <summary>
    /// <c>Content-Disposition: attachment</c> for a file name: an ASCII <c>filename</c> and, for any other character
    /// (e.g. <c>ARVE-Ü1.html</c>), the RFC 5987 <c>filename*</c>, so the name arrives intact and never breaks the header.
    /// </summary>
    /// <param name="fileName">The file name.</param>
    public static string AttachmentDisposition(string fileName)
    {
        var disposition = new Microsoft.Net.Http.Headers.ContentDispositionHeaderValue("attachment");
        disposition.SetHttpFileName(fileName);
        return disposition.ToString();
    }
}
