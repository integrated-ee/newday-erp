using System.Security.Cryptography;

namespace NewDay.Kernel.Testing;

/// <summary>
/// The subjects' key store in memory, for tests and the in-memory kernel (spec personal-data decision 4): random
/// 256-bit keys per tenant, subject and key kind, a tombstone after erasure, safe for concurrent callers.
/// </summary>
public sealed class InMemoryPersonalDataKeyStore : IPersonalDataKeyStore
{
    private readonly Lock _gate = new();

    // Null material: the tombstone of an erased key.
    private readonly Dictionary<(TenantId, PersonalDataSubject, PersonalDataKeyKind), byte[]?> _keys = [];

    /// <inheritdoc />
    public Task<PersonalDataKey?> GetOrCreateAsync(TenantId tenant, PersonalDataSubject subject, PersonalDataKeyKind kind, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (!_keys.TryGetValue((tenant, subject, kind), out var material))
            {
                material = RandomNumberGenerator.GetBytes(PersonalDataKey.Size);
                _keys[(tenant, subject, kind)] = material;
            }

            return Task.FromResult(material is null ? null : new PersonalDataKey(subject, kind, material));
        }
    }

    /// <inheritdoc />
    public Task<PersonalDataKey?> FindAsync(TenantId tenant, PersonalDataSubject subject, PersonalDataKeyKind kind, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            return Task.FromResult(_keys.TryGetValue((tenant, subject, kind), out var material) && material is not null
                ? new PersonalDataKey(subject, kind, material)
                : null);
        }
    }

    /// <inheritdoc />
    public Task<PersonalDataKeyStatus> StatusAsync(TenantId tenant, PersonalDataSubject subject, PersonalDataKeyKind kind, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            return Task.FromResult(!_keys.TryGetValue((tenant, subject, kind), out var material)
                ? PersonalDataKeyStatus.None
                : material is null ? PersonalDataKeyStatus.Erased : PersonalDataKeyStatus.Active);
        }
    }

    /// <inheritdoc />
    public Task<bool> EraseAsync(TenantId tenant, PersonalDataSubject subject, PersonalDataKeyKind kind, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (_keys.TryGetValue((tenant, subject, kind), out var material) && material is null)
            {
                return Task.FromResult(false);
            }

            if (material is not null)
            {
                CryptographicOperations.ZeroMemory(material);
            }

            _keys[(tenant, subject, kind)] = null;
            return Task.FromResult(true);
        }
    }

    /// <summary>A new store holding a copy of every key and tombstone this one holds now (a backup of the key store).</summary>
    public InMemoryPersonalDataKeyStore Snapshot()
    {
        lock (_gate)
        {
            var copy = new InMemoryPersonalDataKeyStore();
            foreach (var (k, v) in _keys)
            {
                copy._keys[k] = v is null ? null : (byte[])v.Clone();
            }

            return copy;
        }
    }

    /// <summary>Forgets a key without leaving a tombstone: a lost key, for tests (spec personal-data PD11).</summary>
    /// <param name="tenant">The tenant.</param>
    /// <param name="subject">The subject.</param>
    /// <param name="kind">Which key.</param>
    public void Lose(TenantId tenant, PersonalDataSubject subject, PersonalDataKeyKind kind)
    {
        lock (_gate)
        {
            _keys.Remove((tenant, subject, kind));
        }
    }
}

/// <summary>
/// The hash-chained erasure log in memory, for tests (spec personal-data decision 7). Share one instance between kernels
/// to model a restore; <see cref="Snapshot"/> models a backup of the log taken now.
/// </summary>
public sealed class InMemoryPersonalDataErasureLog : IPersonalDataErasureLog
{
    private readonly Lock _gate = new();
    private readonly Dictionary<TenantId, List<PersonalDataErasureLogEntry>> _logs = [];

    /// <summary>A new log holding a copy of everything this one holds now (a backup of the log).</summary>
    public InMemoryPersonalDataErasureLog Snapshot()
    {
        lock (_gate)
        {
            var copy = new InMemoryPersonalDataErasureLog();
            foreach (var (tenant, entries) in _logs)
            {
                copy._logs[tenant] = [.. entries];
            }

            return copy;
        }
    }

    /// <inheritdoc />
    public Task<PersonalDataErasureLogHead> CreateAsync(TenantId tenant, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            if (!_logs.TryGetValue(tenant, out var entries))
            {
                entries = [];
                _logs[tenant] = entries;
            }

            return Task.FromResult(PersonalDataErasureChain.Verify(tenant, entries));
        }
    }

    /// <inheritdoc />
    public Task<PersonalDataErasureLogHead?> HeadAsync(TenantId tenant, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            return Task.FromResult(_logs.TryGetValue(tenant, out var entries) ? PersonalDataErasureChain.Verify(tenant, entries) : null);
        }
    }

    /// <inheritdoc />
    public Task<PersonalDataErasureLogEntry> AppendAsync(PersonalDataErasure erasure, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(erasure);
        lock (_gate)
        {
            var entries = Entries(erasure.Tenant);
            var head = PersonalDataErasureChain.Verify(erasure.Tenant, entries);
            var existing = entries.Find(e => e.Erasure.Subject == erasure.Subject && e.Erasure.Key == erasure.Key);
            if (existing is not null)
            {
                return Task.FromResult(existing);
            }

            var entry = PersonalDataErasureChain.Next(head, erasure);
            entries.Add(entry);
            return Task.FromResult(entry);
        }
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<PersonalDataErasureLogEntry>> ReadAsync(TenantId tenant, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            var entries = Entries(tenant);
            PersonalDataErasureChain.Verify(tenant, entries);
            return Task.FromResult<IReadOnlyList<PersonalDataErasureLogEntry>>([.. entries]);
        }
    }

    /// <inheritdoc />
    public Task<IReadOnlyList<TenantId>> TenantsAsync(CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            return Task.FromResult<IReadOnlyList<TenantId>>([.. _logs.Keys.OrderBy(t => t.Value)]);
        }
    }

    private List<PersonalDataErasureLogEntry> Entries(TenantId tenant) =>
        _logs.TryGetValue(tenant, out var entries)
            ? entries
            : throw new PersonalDataErasureLogException($"The erasure log has no header for tenant {tenant}: restore it from its own backup.");
}
