using System.Collections.Concurrent;

namespace Overlay.Tenancy;

/// <summary>
/// Compiled overlays per tenant, for one process. Each entry carries the schema version it was
/// built from, and the cache also remembers the lowest version it may serve per tenant, so a
/// slow load that finishes after an invalidation can never put an older overlay back.
/// The cache only makes things fast; correctness comes from the commit-time version check
/// (see <see cref="TenantStore"/>), which also covers other processes whose cache is stale.
/// </summary>
public sealed class OverlayCache
{
    private sealed record Slot(long MinVersion, TenantOverlay? Overlay)
    {
        public TenantOverlay? Fresh => Overlay is not null && Overlay.Version >= MinVersion ? Overlay : null;
    }

    private readonly ConcurrentDictionary<string, Slot> _slots = new(StringComparer.Ordinal);
    private long _hits;
    private long _misses;

    public long Hits => Interlocked.Read(ref _hits);
    public long Misses => Interlocked.Read(ref _misses);
    public int Count => _slots.Count;

    public bool TryGet(string tenant, out TenantOverlay overlay)
    {
        if (_slots.TryGetValue(tenant, out var slot) && slot.Fresh is { } fresh)
        {
            Interlocked.Increment(ref _hits);
            overlay = fresh;
            return true;
        }
        Interlocked.Increment(ref _misses);
        overlay = null!;
        return false;
    }

    /// <summary>Returns the cached overlay, or loads one (retrying if an invalidation overtook the load).</summary>
    public async ValueTask<TenantOverlay> GetAsync(string tenant, Func<string, CancellationToken, Task<TenantOverlay>> load, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(load);
        for (var attempt = 0; ; attempt++)
        {
            if (TryGet(tenant, out var cached)) return cached;
            var loaded = await load(tenant, ct).ConfigureAwait(false);
            if (Offer(loaded) || attempt >= 3) return loaded;
        }
    }

    /// <summary>
    /// Stores an overlay unless the cache already has a newer one or knows a newer version
    /// exists. Returns false if the offered overlay is older than what the cache must serve.
    /// </summary>
    public bool Offer(TenantOverlay overlay)
    {
        ArgumentNullException.ThrowIfNull(overlay);
        while (true)
        {
            if (!_slots.TryGetValue(overlay.Tenant, out var current))
            {
                if (_slots.TryAdd(overlay.Tenant, new Slot(overlay.Version, overlay))) return true;
                continue;
            }
            if (overlay.Version < current.MinVersion) return false;
            // Same version, different change: the database was restored and the number reused.
            // Overlays only come from database reads, so the one offered now is the newer read.
            if (current.Overlay is not null && (current.Overlay.Version > overlay.Version
                || (current.Overlay.Version == overlay.Version && current.Overlay.ChangeId == overlay.ChangeId))) return true;
            if (_slots.TryUpdate(overlay.Tenant, current with { Overlay = overlay }, current)) return true;
        }
    }

    /// <summary>
    /// Stores an overlay just read from the tenant's database as part of a command (so it is the
    /// current schema as of that read). Unlike <see cref="Offer"/> it also accepts a version
    /// below what the cache thought it must serve: that happens after a restore moved the counter
    /// back. If instead a newer change committed right after the read, the next command's
    /// commit-time check catches it and adopts that one; correctness never depends on the cache.
    /// </summary>
    /// <param name="current">The overlay just read.</param>
    /// <param name="staleChangeId">The change id of the overlay the command found outdated. If the
    /// cache still holds that overlay, it is replaced outright, whatever the version order (a
    /// restore can land anywhere below the cached version).</param>
    public void Adopt(TenantOverlay current, Guid staleChangeId)
    {
        ArgumentNullException.ThrowIfNull(current);
        while (true)
        {
            if (!_slots.TryGetValue(current.Tenant, out var slot))
            {
                if (_slots.TryAdd(current.Tenant, new Slot(current.Version, current))) return;
                continue;
            }
            Slot next;
            if (slot.Overlay is { } cached && cached.ChangeId == staleChangeId)
                next = new Slot(current.Version, current);              // the cached one is known stale
            else if (slot.Overlay is { } o && o.ChangeId == current.ChangeId)
                return;                                                 // already there
            else if (slot.Overlay is { } newer && newer.Version > current.Version && current.Version >= slot.MinVersion)
                return;                                                 // someone cached a newer read meanwhile
            else if (current.Version < slot.MinVersion)
                return;                                                 // an invalidation already announced a newer change
            else
                next = slot with { Overlay = current };
            if (_slots.TryUpdate(current.Tenant, next, slot)) return;
        }
    }

    /// <summary>Records that the tenant's schema is at least <paramref name="version"/>; older overlays stop being served.</summary>
    public void Invalidate(string tenant, long version)
    {
        while (true)
        {
            if (!_slots.TryGetValue(tenant, out var current))
            {
                if (_slots.TryAdd(tenant, new Slot(version, null))) return;
                continue;
            }
            if (current.MinVersion >= version) return;
            var next = new Slot(version, current.Overlay is { } o && o.Version >= version ? o : null);
            if (_slots.TryUpdate(tenant, next, current)) return;
        }
    }

    public void Clear() => _slots.Clear();
}
