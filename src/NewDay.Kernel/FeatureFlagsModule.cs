namespace NewDay.Kernel;

/// <summary>
/// Offers the kernel's feature flag and release ring commands (<c>feature.enable</c>, <c>feature.disable</c>,
/// <c>release-ring.set</c>) on the contract surfaces, as <c>SchedulerModule</c> does for schedules (spec
/// <c>docs/specs/slice-4/feature-flags.md</c>, FF38). The records and handlers are the kernel's own.
/// </summary>
public sealed class FeatureFlagsModule : IModule
{
    /// <inheritdoc />
    public string Name => "features";

    /// <inheritdoc />
    public void Register(IModuleBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder.About(ModuleTexts.About(null, "Feature flags", "Funktsioonilipud", "Turns features on per tenant and release ring.", "Lülitab funktsioone sisse rentniku ja väljalaskeringi kaupa."));
        builder
            .Surface<EnableFeature>()
            .Surface<DisableFeature>()
            .Surface<SetReleaseRing>();
    }
}
