using Overlay.Tenancy;

namespace Overlay.Tests;

public class OverlayCacheTests
{
    private static TenantOverlay At(long version, string tenant = "t") => new(tenant, version, []);

    [Fact]
    public async Task Loads_once_then_serves_from_cache()
    {
        var cache = new OverlayCache();
        var loads = 0;
        Task<TenantOverlay> Load(string t, CancellationToken _) { loads++; return Task.FromResult(At(1, t)); }

        var a = await cache.GetAsync("t", Load);
        var b = await cache.GetAsync("t", Load);
        Assert.Same(a, b);
        Assert.Equal(1, loads);
    }

    [Fact]
    public void Invalidate_stops_serving_older_overlays()
    {
        var cache = new OverlayCache();
        cache.Offer(At(1));
        cache.Invalidate("t", 2);
        Assert.False(cache.TryGet("t", out _));
        cache.Offer(At(2));
        Assert.True(cache.TryGet("t", out var o));
        Assert.Equal(2, o.Version);
    }

    [Fact]
    public void A_slow_load_that_finishes_after_an_invalidation_cannot_put_a_stale_overlay_back()
    {
        var cache = new OverlayCache();
        // A load read version 1; meanwhile add-field committed version 2 and invalidated.
        cache.Invalidate("t", 2);
        Assert.False(cache.Offer(At(1)));
        Assert.False(cache.TryGet("t", out _));
    }

    [Fact]
    public void An_older_overlay_never_replaces_a_newer_one()
    {
        var cache = new OverlayCache();
        cache.Offer(At(5));
        cache.Offer(At(3));
        cache.Invalidate("t", 4);
        Assert.True(cache.TryGet("t", out var o));
        Assert.Equal(5, o.Version);
    }

    [Fact]
    public async Task GetAsync_reloads_when_an_invalidation_overtakes_its_load()
    {
        var cache = new OverlayCache();
        var calls = 0;
        Task<TenantOverlay> Load(string t, CancellationToken _)
        {
            calls++;
            if (calls == 1) { cache.Invalidate(t, 2); return Task.FromResult(At(1, t)); } // stale by the time it returns
            return Task.FromResult(At(2, t));
        }
        var o = await cache.GetAsync("t", Load);
        Assert.Equal(2, o.Version);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task Concurrent_offers_and_invalidations_leave_the_newest_version()
    {
        var cache = new OverlayCache();
        await Task.WhenAll(Enumerable.Range(1, 200).Select(v => Task.Run(() =>
        {
            if (v % 3 == 0) cache.Invalidate("t", v);
            cache.Offer(At(v));
        })));
        Assert.True(cache.TryGet("t", out var o));
        Assert.Equal(200, o.Version);
    }

    [Fact]
    public void A_restore_below_the_cached_version_is_adopted_wherever_it_lands()
    {
        var cache = new OverlayCache();
        cache.Offer(new TenantOverlay("t", 1, [], Guid.NewGuid()));
        var v50 = new TenantOverlay("t", 50, [], Guid.NewGuid());
        cache.Offer(v50);
        // The database was restored to version 40 (a different change): the command found v50 stale.
        var restored = new TenantOverlay("t", 40, [], Guid.NewGuid());
        cache.Adopt(restored, staleChangeId: v50.ChangeId);
        Assert.True(cache.TryGet("t", out var o));
        Assert.Same(restored, o);
    }

    [Fact]
    public void Adopt_does_not_regress_past_a_newer_overlay_it_was_not_told_is_stale()
    {
        var cache = new OverlayCache();
        var v1 = new TenantOverlay("t", 1, [], Guid.NewGuid());
        cache.Offer(v1);
        var v50 = new TenantOverlay("t", 50, [], Guid.NewGuid());
        cache.Offer(v50);
        // A slow command that had v1 reads v40 after another one already cached v50.
        cache.Adopt(new TenantOverlay("t", 40, [], Guid.NewGuid()), staleChangeId: v1.ChangeId);
        Assert.True(cache.TryGet("t", out var o));
        Assert.Same(v50, o);
    }

    [Fact]
    public void Adopt_does_not_undo_an_invalidation()
    {
        var cache = new OverlayCache();
        var v40 = new TenantOverlay("t", 40, [], Guid.NewGuid());
        cache.Offer(v40);
        cache.Invalidate("t", 42);
        // A command that read v41 a moment before the local schema change committed.
        cache.Adopt(new TenantOverlay("t", 41, [], Guid.NewGuid()), staleChangeId: v40.ChangeId);
        Assert.False(cache.TryGet("t", out _));
    }

    [Fact]
    public void Tenants_are_independent()
    {
        var cache = new OverlayCache();
        cache.Offer(At(1, "a"));
        cache.Offer(At(1, "b"));
        cache.Invalidate("a", 2);
        Assert.False(cache.TryGet("a", out _));
        Assert.True(cache.TryGet("b", out _));
    }
}
