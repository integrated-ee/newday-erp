using System.Runtime.InteropServices;
using System.Security.Cryptography;
using NewDay.Kernel;
using NewDay.Platform;

namespace NewDay.Modules.Documents;

/// <summary>Content in the store: its lowercase hex SHA-256 and length.</summary>
/// <param name="Sha256">64 lowercase hex characters.</param>
/// <param name="Length">The length in bytes.</param>
public sealed record ContentRef(string Sha256, long Length);

/// <summary>What <see cref="ContentStore.StoreAsync"/> did.</summary>
/// <param name="Content">The content's reference.</param>
/// <param name="Existed">True when the company had the content already and nothing was written.</param>
public sealed record StoredContent(ContentRef Content, bool Existed);

/// <summary>
/// Content-addressed, write-once storage of documents and evidence over an <see cref="IBlobStore"/>: one container
/// per tenant (<c>t-{tenant id in "N" format}</c>), each blob named <c>c-{company id in "N" format}/sha256/{first two
/// hex}/{64 hex}</c>, so a company can only ever read content stored for it, even when it knows another company's
/// hash. Putting content that is already there writes nothing (deduplication within the company). The store never replaces or
/// deletes a blob. Reads verify the hash. Used by the render worker and the upload route, never by handlers.
/// </summary>
public sealed class ContentStore
{
    private readonly IBlobStore _blobs;

    /// <summary>Creates the store.</summary>
    /// <param name="blobs">The blob store (local folder or a cloud store, chosen by configuration).</param>
    public ContentStore(IBlobStore blobs) => _blobs = blobs ?? throw new ArgumentNullException(nameof(blobs));

    /// <summary>The blob key of a company's content in its tenant's container.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="company">The company.</param>
    /// <param name="sha256">The content's hash, 64 lowercase hex.</param>
    /// <exception cref="ArgumentException">The hash is not 64 lowercase hex.</exception>
    public static BlobKey KeyOf(TenantId tenant, CompanyId company, string sha256)
    {
        if (!IsSha256(sha256))
        {
            throw new ArgumentException($"'{sha256}' is not a SHA-256 in 64 lowercase hex characters.", nameof(sha256));
        }

        return new BlobKey("t-" + tenant.Value.ToString("N"), $"c-{company.Value:N}/sha256/{sha256[..2]}/{sha256}");
    }

    /// <summary>True for 64 lowercase hex characters.</summary>
    /// <param name="sha256">The text.</param>
    public static bool IsSha256(string? sha256) => sha256 is { Length: 64 } && sha256.All(c => char.IsAsciiDigit(c) || c is >= 'a' and <= 'f');

    /// <summary>Stores a company's content (if not already stored) and returns its reference.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="company">The company.</param>
    /// <param name="content">The bytes.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    public async Task<ContentRef> PutAsync(TenantId tenant, CompanyId company, ReadOnlyMemory<byte> content, CancellationToken cancellationToken = default) =>
        (await StoreAsync(tenant, company, content, cancellationToken).ConfigureAwait(false)).Content;

    /// <summary>
    /// Stores a company's content unless it is there already, and says which: the hash is computed once, the bytes are
    /// not copied, and of two puts of the same new content at the same time one stores it and the other finds it
    /// (<see cref="IBlobStore.PutIfAbsentAsync"/>).
    /// </summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="company">The company.</param>
    /// <param name="content">The bytes.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    public async Task<StoredContent> StoreAsync(TenantId tenant, CompanyId company, ReadOnlyMemory<byte> content, CancellationToken cancellationToken = default)
    {
        var sha256 = Convert.ToHexStringLower(SHA256.HashData(content.Span));
        var key = KeyOf(tenant, company, sha256);
        var reference = new ContentRef(sha256, content.Length);
        if (await _blobs.ExistsAsync(key, cancellationToken).ConfigureAwait(false))
        {
            return new StoredContent(reference, Existed: true);
        }

        // Write once: content already stored is never replaced, so stored evidence cannot be overwritten.
        using var stream = MemoryMarshal.TryGetArray(content, out var segment)
            ? new MemoryStream(segment.Array!, segment.Offset, segment.Count, writable: false)
            : new MemoryStream(content.ToArray(), writable: false);
        var written = await _blobs.PutIfAbsentAsync(key, stream, cancellationToken).ConfigureAwait(false);
        return new StoredContent(reference, Existed: !written);
    }

    /// <summary>Reads a company's content, verifying its hash; null when the company has no such content.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="company">The company.</param>
    /// <param name="sha256">The hash.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <exception cref="ContentIntegrityException">The stored bytes do not hash to <paramref name="sha256"/>.</exception>
    public async Task<byte[]?> ReadAsync(TenantId tenant, CompanyId company, string sha256, CancellationToken cancellationToken = default)
    {
        var key = KeyOf(tenant, company, sha256);
        var stream = await _blobs.OpenReadAsync(key, cancellationToken).ConfigureAwait(false);
        if (stream is null)
        {
            return null;
        }

        byte[] bytes;
        await using (stream.ConfigureAwait(false))
        {
            using var buffer = new MemoryStream();
            await stream.CopyToAsync(buffer, cancellationToken).ConfigureAwait(false);
            bytes = buffer.ToArray();
        }

        return Convert.ToHexStringLower(SHA256.HashData(bytes)) == sha256
            ? bytes
            : throw new ContentIntegrityException($"The stored content {sha256} of tenant {tenant}, company {company} does not match its hash; it was changed or damaged outside the store.");
    }

    /// <summary>
    /// Pins content under a name, write once: the first pin of a name wins and is never replaced, and the content it
    /// names is returned (the one just pinned, or the one pinned before). Used where a retry must repeat exactly what an
    /// earlier try produced, e.g. the bytes of an e-invoice send attempt (#508 ILE3), whatever changed since.
    /// </summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="company">The company.</param>
    /// <param name="name">The name: letters, digits, '.', '-' or '_'.</param>
    /// <param name="content">The content to pin, already stored with <see cref="PutAsync"/>.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    public async Task<ContentRef> PinAsync(TenantId tenant, CompanyId company, string name, ContentRef content, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(content);
        var key = PinKeyOf(tenant, company, name);
        var text = System.Text.Encoding.ASCII.GetBytes(content.Sha256 + " " + content.Length.ToString(System.Globalization.CultureInfo.InvariantCulture));
        using var stream = new MemoryStream(text, writable: false);
        if (await _blobs.PutIfAbsentAsync(key, stream, cancellationToken).ConfigureAwait(false))
        {
            return content;
        }

        return await PinnedAsync(tenant, company, name, cancellationToken).ConfigureAwait(false)
            ?? throw new ContentIntegrityException($"The pin {name} of tenant {tenant}, company {company} exists but cannot be read.");
    }

    /// <summary>The content pinned under a name, or null when nothing is pinned there.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="company">The company.</param>
    /// <param name="name">The name.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    /// <exception cref="ContentIntegrityException">The pin is damaged.</exception>
    public async Task<ContentRef?> PinnedAsync(TenantId tenant, CompanyId company, string name, CancellationToken cancellationToken = default)
    {
        var stream = await _blobs.OpenReadAsync(PinKeyOf(tenant, company, name), cancellationToken).ConfigureAwait(false);
        if (stream is null)
        {
            return null;
        }

        string text;
        await using (stream.ConfigureAwait(false))
        {
            using var reader = new StreamReader(stream, System.Text.Encoding.ASCII);
            text = await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
        }

        var parts = text.Split(' ');
        return parts.Length == 2 && IsSha256(parts[0]) && long.TryParse(parts[1], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var length)
            ? new ContentRef(parts[0], length)
            : throw new ContentIntegrityException($"The pin {name} of tenant {tenant}, company {company} is damaged.");
    }

    private static BlobKey PinKeyOf(TenantId tenant, CompanyId company, string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (!name.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_'))
        {
            throw new ArgumentException($"'{name}' is not a pin name: letters, digits, '.', '-' or '_'.", nameof(name));
        }

        return new BlobKey("t-" + tenant.Value.ToString("N"), $"c-{company.Value:N}/pins/{name}");
    }

    /// <summary>True when the company has the content.</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="company">The company.</param>
    /// <param name="sha256">The hash.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    public Task<bool> ExistsAsync(TenantId tenant, CompanyId company, string sha256, CancellationToken cancellationToken = default) =>
        _blobs.ExistsAsync(KeyOf(tenant, company, sha256), cancellationToken);
}

/// <summary>Stored content does not match its hash: it was changed or damaged outside the store.</summary>
public sealed class ContentIntegrityException : Exception
{
    /// <summary>Creates the exception.</summary>
    public ContentIntegrityException()
    {
    }

    /// <summary>Creates the exception.</summary>
    /// <param name="message">The message, naming the hash.</param>
    public ContentIntegrityException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception.</summary>
    /// <param name="message">The message.</param>
    /// <param name="innerException">The cause.</param>
    public ContentIntegrityException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
