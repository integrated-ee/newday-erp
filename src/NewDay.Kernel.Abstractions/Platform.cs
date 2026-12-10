using System.Text.RegularExpressions;

namespace NewDay.Platform;

/// <summary>
/// Names a blob: a container (e.g. <c>attachments</c>) and a name within it (e.g. <c>2026/11/abc.pdf</c>).
/// Both parts are restricted to safe characters so a key can never escape its store.
/// </summary>
public readonly partial record struct BlobKey
{
    /// <summary>Creates a key.</summary>
    /// <param name="container">Lowercase letters, digits and hyphens.</param>
    /// <param name="name">Letters, digits, '-', '_', '.' and '/' separated segments; no empty or dot-only segments.</param>
    /// <exception cref="ArgumentException">Either part is unsafe.</exception>
    public BlobKey(string container, string name)
    {
        if (container is null || !ContainerPattern().IsMatch(container))
        {
            throw new ArgumentException($"Blob container '{container}' must be lowercase letters, digits and hyphens.", nameof(container));
        }

        if (name is null || !NamePattern().IsMatch(name) || name.Split('/').Any(s => s.Trim('.').Length == 0))
        {
            throw new ArgumentException($"Blob name '{name}' contains unsafe characters or segments.", nameof(name));
        }

        Container = container;
        Name = name;
    }

    /// <summary>The container.</summary>
    public string Container { get; }

    /// <summary>The name within the container.</summary>
    public string Name { get; }

    /// <inheritdoc />
    public override string ToString() => $"{Container}/{Name}";

    [GeneratedRegex("^[a-z0-9][a-z0-9-]{0,62}$", RegexOptions.CultureInvariant)]
    private static partial Regex ContainerPattern();

    [GeneratedRegex("^[A-Za-z0-9_.-]+(/[A-Za-z0-9_.-]+)*$", RegexOptions.CultureInvariant)]
    private static partial Regex NamePattern();
}

/// <summary>
/// Stores documents and files (attachments, generated PDFs, e-invoice XML). Used by hosts and async
/// reactors, never by handlers, which do no I/O. Locally a folder; in Azure, Blob Storage.
/// </summary>
public interface IBlobStore
{
    /// <summary>Stores <paramref name="content"/> under <paramref name="key"/>, replacing any existing blob.</summary>
    /// <param name="key">The key.</param>
    /// <param name="content">The content; read to the end, not disposed.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    Task PutAsync(BlobKey key, Stream content, CancellationToken cancellationToken = default);

    /// <summary>
    /// Stores <paramref name="content"/> under <paramref name="key"/> only when no blob is there: true when it was
    /// written, false when a blob existed (also when another writer stored one meanwhile). The default checks and then
    /// puts, which two writers can race; a store that can create without replacing must override it atomically (the
    /// local folder store publishes with link(2) on Unix and a move without overwrite on Windows; an Azure Blob store must put with <c>If-None-Match: *</c> and read
    /// 409 BlobAlreadyExists as false).
    /// </summary>
    /// <param name="key">The key.</param>
    /// <param name="content">The content; read to the end when written, not disposed.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    async Task<bool> PutIfAbsentAsync(BlobKey key, Stream content, CancellationToken cancellationToken = default)
    {
        if (await ExistsAsync(key, cancellationToken).ConfigureAwait(false))
        {
            return false;
        }

        await PutAsync(key, content, cancellationToken).ConfigureAwait(false);
        return true;
    }

    /// <summary>Opens a blob for reading, or returns null when it does not exist. The caller disposes the stream.</summary>
    /// <param name="key">The key.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    Task<Stream?> OpenReadAsync(BlobKey key, CancellationToken cancellationToken = default);

    /// <summary>True when the blob exists.</summary>
    /// <param name="key">The key.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    Task<bool> ExistsAsync(BlobKey key, CancellationToken cancellationToken = default);

    /// <summary>Deletes a blob; does nothing when it does not exist.</summary>
    /// <param name="key">The key.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    Task DeleteAsync(BlobKey key, CancellationToken cancellationToken = default);
}

/// <summary>
/// Reads secrets (API keys, certificates' passwords) by name. Locally from .NET user secrets or
/// environment variables; in Azure from Key Vault. Never used by handlers.
/// </summary>
public interface ISecretStore
{
    /// <summary>Returns the secret's value, or null when it is not set.</summary>
    /// <param name="name">The secret's name, e.g. <c>einvoice-operator-api-key</c>.</param>
    /// <param name="cancellationToken">Cancels the call.</param>
    ValueTask<string?> GetSecretAsync(string name, CancellationToken cancellationToken = default);
}
