using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using NewDay.Kernel;

namespace NewDay.Host;

/// <summary>
/// The local erasure log (spec personal-data decision 7): one append-only JSON-lines file per tenant in a folder outside
/// the tenant database, its first line the header written when the tenant is created, every further line a hash-chained
/// entry. A missing file is a missing header (<see cref="HeadAsync"/> null), never "no erasures"; a changed, removed or
/// reordered line breaks the chain (<see cref="PersonalDataErasureLogException"/>). Back the folder up separately from
/// the database. In Azure, immutable blob storage behind the same interface (later).
/// <para>
/// One writer per folder: an instance serialises its own calls, but two processes (or two instances) appending to the
/// same tenant's file would race. The host creates one instance for its one tenant database; run one host per folder.
/// </para>
/// </summary>
/// <param name="directory">The folder; created on first write.</param>
public sealed class FilePersonalDataErasureLog(string directory) : IPersonalDataErasureLog, IDisposable
{
    private const string Format = "newday-erasure-log/v1";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>The folder.</summary>
    public string Directory { get; } = directory;

    /// <summary>The file of a tenant's log: <c>{tenant}.jsonl</c> in <see cref="Directory"/>.</summary>
    /// <param name="tenant">The tenant.</param>
    public string FileOf(TenantId tenant) => Path.Combine(Directory, $"{tenant}.jsonl");

    /// <inheritdoc />
    public async Task<PersonalDataErasureLogHead> CreateAsync(TenantId tenant, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var entries = await ReadFileAsync(tenant, cancellationToken).ConfigureAwait(false);
            if (entries is not null)
            {
                return PersonalDataErasureChain.Verify(tenant, entries);
            }

            System.IO.Directory.CreateDirectory(Directory);
            var header = new Line { Format = Format, Tenant = tenant.Value, Hash = PersonalDataErasureChain.HeaderHash(tenant) };

            // Written whole or not at all: a temporary file, flushed to disk, then renamed into place (never over an
            // existing file), so a crash never leaves a header that is half written.
            var temporary = FileOf(tenant) + ".tmp";
            var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None);
            await using (stream.ConfigureAwait(false))
            {
                await stream.WriteAsync(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(header, Json) + "\n"), cancellationToken).ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
                stream.Flush(flushToDisk: true);
            }

            File.Move(temporary, FileOf(tenant), overwrite: false);
            return new PersonalDataErasureLogHead(tenant, 0, header.Hash);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public async Task<PersonalDataErasureLogHead?> HeadAsync(TenantId tenant, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var entries = await ReadFileAsync(tenant, cancellationToken).ConfigureAwait(false);
            return entries is null ? null : PersonalDataErasureChain.Verify(tenant, entries);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public async Task<PersonalDataErasureLogEntry> AppendAsync(PersonalDataErasure erasure, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(erasure);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var entries = await ReadVerifiedAsync(erasure.Tenant, cancellationToken).ConfigureAwait(false);
            var existing = entries.FirstOrDefault(e => e.Erasure.Subject == erasure.Subject && e.Erasure.Key == erasure.Key);
            if (existing is not null)
            {
                return existing;
            }

            var entry = PersonalDataErasureChain.Next(PersonalDataErasureChain.Verify(erasure.Tenant, entries), erasure);
            var line = new Line
            {
                Seq = entry.Sequence,
                Tenant = erasure.Tenant.Value,
                Subject = erasure.Subject.ToString(),
                Key = PersonalDataErasureChain.KeyText(erasure.Key),
                CommandId = erasure.CommandId,
                ErasedAt = erasure.ErasedAt.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'", CultureInfo.InvariantCulture),
                PreviousHash = entry.PreviousHash,
                Hash = entry.Hash,
            };
            var stream = new FileStream(FileOf(erasure.Tenant), FileMode.Append, FileAccess.Write, FileShare.Read);
            await using (stream.ConfigureAwait(false))
            {
                var bytes = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(line, Json) + "\n");
                await stream.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
                stream.Flush(flushToDisk: true);
            }

            return entry;
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<PersonalDataErasureLogEntry>> ReadAsync(TenantId tenant, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await ReadVerifiedAsync(tenant, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<TenantId>> TenantsAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (!System.IO.Directory.Exists(Directory))
            {
                return [];
            }

            return [.. System.IO.Directory.EnumerateFiles(Directory, "*.jsonl")
                .Select(f => Guid.TryParse(Path.GetFileNameWithoutExtension(f), out var id) ? new TenantId(id) : (TenantId?)null)
                .OfType<TenantId>()
                .OrderBy(t => t.Value)];
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <inheritdoc />
    public void Dispose() => _gate.Dispose();

    private async Task<IReadOnlyList<PersonalDataErasureLogEntry>> ReadVerifiedAsync(TenantId tenant, CancellationToken cancellationToken)
    {
        var entries = await ReadFileAsync(tenant, cancellationToken).ConfigureAwait(false)
            ?? throw new PersonalDataErasureLogException($"The erasure log has no header for tenant {tenant} ({FileOf(tenant)}): restore it from its own backup.");
        PersonalDataErasureChain.Verify(tenant, entries);
        return entries;
    }

    // Null: no file (no header). Throws when a line cannot be read or the header is not this tenant's.
    private async Task<List<PersonalDataErasureLogEntry>?> ReadFileAsync(TenantId tenant, CancellationToken cancellationToken)
    {
        var file = FileOf(tenant);
        if (!File.Exists(file))
        {
            return null;
        }

        var lines = (await File.ReadAllLinesAsync(file, Encoding.UTF8, cancellationToken).ConfigureAwait(false))
            .Where(l => l.Length > 0)
            .ToList();
        if (lines.Count == 0)
        {
            return null;
        }

        try
        {
            var header = JsonSerializer.Deserialize<Line>(lines[0], Json);
            if (header is null || header.Format != Format || header.Tenant != tenant.Value || header.Hash != PersonalDataErasureChain.HeaderHash(tenant))
            {
                throw Broken(tenant);
            }

            var entries = new List<PersonalDataErasureLogEntry>(lines.Count - 1);
            foreach (var text in lines.Skip(1))
            {
                var line = JsonSerializer.Deserialize<Line>(text, Json) ?? throw Broken(tenant);
                var key = PersonalDataErasureChain.ParseKey(line.Key);
                var colon = line.Subject?.IndexOf(':', StringComparison.Ordinal) ?? -1;
                if (key is null || colon <= 0 || line.Seq is null || line.CommandId is null || line.ErasedAt is null ||
                    line.Tenant is null || line.PreviousHash is null || line.Hash is null ||
                    !Guid.TryParse(line.Subject![(colon + 1)..], out var subjectId))
                {
                    throw Broken(tenant);
                }

                var erasure = new PersonalDataErasure(
                    new TenantId(line.Tenant.Value),
                    new PersonalDataSubject(line.Subject[..colon], subjectId),
                    key.Value,
                    line.CommandId.Value,
                    DateTimeOffset.Parse(line.ErasedAt, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal));
                entries.Add(new PersonalDataErasureLogEntry(line.Seq.Value, erasure, line.PreviousHash, line.Hash));
            }

            return entries;
        }
        catch (Exception e) when (e is JsonException or FormatException or ArgumentException)
        {
            throw new PersonalDataErasureLogException($"The erasure log of tenant {tenant} cannot be read: restore it from its own backup.", e);
        }
    }

    private static PersonalDataErasureLogException Broken(TenantId tenant) =>
        new($"The erasure log of tenant {tenant} is broken: restore it from its own backup.");

    private sealed class Line
    {
        public string? Format { get; init; }

        public long? Seq { get; init; }

        public Guid? Tenant { get; init; }

        public string? Subject { get; init; }

        public string? Key { get; init; }

        public Guid? CommandId { get; init; }

        public string? ErasedAt { get; init; }

        public string? PreviousHash { get; init; }

        public string? Hash { get; init; }
    }
}
