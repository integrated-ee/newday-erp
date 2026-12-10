using System.Reflection;
using NewDay.Kernel;

namespace NewDay.Architecture.Tests;

/// <summary>
/// Spec docs/specs/reactor-follow-up-policy.md FPE9 (decision 7): the step cap is checked when an approval is requested,
/// and at that point the approve step counts only itself. That holds only while no shipped module sync-reacts to
/// <see cref="ApprovalApproved"/>: such a reactor would add follow-ups to the approve plan that the cap never counted.
/// A module that adds one fails here until the cap check counts them.
/// </summary>
public sealed class ReactorFollowUpPolicyArchitectureTests
{
    /// <summary>
    /// The catalog's sync reactors for one event type. The lookup is internal to the kernel, so it is read by
    /// reflection; it is the same lookup the plan runner dispatches on (exact event type).
    /// </summary>
    private static int SyncReactorCount(ModuleCatalog catalog, Type eventType)
    {
        var method = typeof(ModuleCatalog).GetMethod("SyncReactors", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public, [typeof(Type)]);
        Assert.True(method is not null, "ModuleCatalog.SyncReactors(Type) was renamed; point this test at the new lookup.");
        var reactors = Assert.IsAssignableFrom<System.Collections.ICollection>(method.Invoke(catalog, [eventType]));
        return reactors.Count;
    }

    [Fact]
    public void FPE9_no_shipped_module_sync_reacts_to_approval_approved()
    {
        // [INVARIANT] FPE9: the request-time step cap counts only the approve step itself.
        var catalog = ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules());

        Assert.Equal(0, SyncReactorCount(catalog, typeof(ApprovalApproved)));
    }

    [Fact]
    public void FPE9_the_lookup_sees_the_shipped_sync_reactors()
    {
        // Guards the check above against a lookup that returns nothing for every event: shipped modules do sync-react
        // (the year-end close, the period openings of a new fiscal year, among others).
        var catalog = ModuleCatalog.Build(global::NewDay.Server.Distribution.Modules());
        var reacted = catalog.Events.Keys.Concat(catalog.KernelEvents.Keys)
            .Distinct()
            .Count(t => SyncReactorCount(catalog, t) > 0);

        Assert.True(reacted > 0, "No shipped event has a sync reactor; the FPE9 lookup reads the wrong thing.");
    }
}
