namespace NewDay.Kernel;

/// <summary>
/// The kernel's handlers of feature flags and release rings (spec <c>docs/specs/slice-4/feature-flags.md</c> §1–2): pure
/// functions of the command and the read context. Only a person changes what the tenant runs; an unchanged set or ring
/// saves nothing.
/// </summary>
internal static class FeatureFlagHandlers
{
    private static string EnableCommand => ContractNameAttribute.Of(typeof(EnableFeature))!;

    public static Decision Enable(EnableFeature c, IReadContext reads) =>
        Change(reads, c.Feature, FeatureErrorCodes.NeedsPerson, "turn features on", enabled => enabled.Contains(c.Feature, StringComparer.Ordinal) ? null : [.. enabled, c.Feature]);

    public static Decision Disable(DisableFeature c, IReadContext reads) =>
        Change(reads, c.Feature, FeatureErrorCodes.NeedsPerson, "turn features off", enabled => enabled.Contains(c.Feature, StringComparer.Ordinal) ? [.. enabled.Where(f => f != c.Feature)] : null);

    public static Decision SetRing(SetReleaseRing c, IReadContext reads)
    {
        if (NotAPerson(reads, FeatureErrorCodes.RingNeedsPerson, "choose the release ring") is { } refusal)
        {
            return refusal;
        }

        if (!Enum.IsDefined(c.Ring))
        {
            // A typed caller can cast any number; REST and MCP refuse it by the schema already (FF12c).
            return Decision.Refuse(new TypedError(
                FeatureErrorCodes.InvalidRing, "Choose one of the release rings: canary, early or general.", "ring", "ring-defined"));
        }

        // Setting the ring it has saves nothing (FF12a); setting general when none was chosen is saved, so it is explicit.
        var record = FeatureFlags.RingRecordOf(reads.Context.Tenant);
        return reads.Get<ReleaseRingState>(record)?.Ring == c.Ring
            ? Decision.None
            : Decision.Save(record, new ReleaseRingState(c.Ring));
    }

    /// <summary>Refuses <c>record.restore-version</c> of the feature set or the ring: it would bypass the person-only rule.</summary>
    public static Decision RefuseRestore() => Decision.Refuse(new TypedError(
        FeatureErrorCodes.RestoreNotSupported,
        "Features and the release ring are not set back to an earlier version; turn features on or off (feature.enable, feature.disable) or set the ring instead.",
        "record",
        "features-change-by-command",
        new SuggestedCommand(EnableCommand, "Turn on the features the earlier version had.")));

    /// <summary>True for the record categories of feature flags.</summary>
    public static bool IsFeatureRecord(string category) => category is FeatureFlags.Category or FeatureFlags.RingCategory;

    private static Decision Change(IReadContext reads, string? feature, string needsPerson, string what, Func<IReadOnlyList<string>, IEnumerable<string>?> change)
    {
        if (NotAPerson(reads, needsPerson, what) is { } refusal)
        {
            return refusal;
        }

        if (!FeatureFlags.IsValidName(feature))
        {
            return Decision.Refuse(new TypedError(
                FeatureErrorCodes.InvalidName,
                $"'{feature}' is not a feature name: lowercase dot-separated segments of letters, digits and hyphens, each starting with a letter, at most {FeatureFlags.MaxNameLength} characters.",
                "feature",
                "feature-name-valid"));
        }

        // The record of the command's own tenant (from the authenticated context, never the payload): FF39.
        var record = FeatureFlags.RecordOf(reads.Context.Tenant);
        var enabled = reads.Get<FeatureSetState>(record)?.Enabled ?? [];
        return change(enabled) is { } next
            ? Decision.Save(record, new FeatureSetState(FeatureFlags.Normalize(next)))
            : Decision.None;
    }

    /// <summary>Only a person may: an agent (also one acting for a person), a plugin or the system is refused (open question 6).</summary>
    private static Decision? NotAPerson(IReadContext reads, string code, string what) =>
        reads.Context.Actor.Kind == ActorKind.Person
            ? null
            : Decision.Refuse(new TypedError(code, $"Only a person can {what}.", rule: "person-required"));
}
