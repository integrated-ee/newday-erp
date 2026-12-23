using System.Text.RegularExpressions;

namespace NewDay.Kernel;

/// <summary>
/// Marks a command record, or an <see cref="IModule"/> class, as part of a preview feature (spec
/// <c>docs/specs/slice-4/feature-flags.md</c>). For a tenant whose feature set does not contain the feature, the kernel
/// refuses the command (<see cref="FeatureErrorCodes.NotEnabled"/>) and the tenant's contract view leaves it out of the
/// REST surface, the MCP tools and the UI metadata; the global contracts keep it, marked <c>x-feature</c>. On a module it
/// covers every command the module handles.
/// </summary>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class FeatureAttribute : Attribute
{
    /// <summary>Declares the feature.</summary>
    /// <param name="name">The feature name (<see cref="FeatureFlags.IsValidName"/>), e.g. <c>projects.gantt</c>.</param>
    /// <exception cref="ArgumentException">The name is not well formed.</exception>
    public FeatureAttribute(string name)
    {
        if (!FeatureFlags.IsValidName(name))
        {
            throw new ArgumentException(
                $"Feature name '{name}' must be lowercase dot-separated segments of letters, digits and hyphens, each starting with a letter, at most {FeatureFlags.MaxNameLength} characters.",
                nameof(name));
        }

        Name = name;
    }

    /// <summary>The feature name.</summary>
    public string Name { get; }

    /// <summary>The feature declared on <paramref name="type"/> itself, or null.</summary>
    /// <param name="type">A command type or a module type.</param>
    public static string? Of(Type type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return ((FeatureAttribute?)GetCustomAttribute(type, typeof(FeatureAttribute), inherit: false))?.Name;
    }
}

/// <summary>A tenant's release ring: which wave of a new version it gets. Stored as data; nothing rolls out by it yet.</summary>
public enum ReleaseRing
{
    /// <summary>The first wave: our internal tenants and those who asked for it.</summary>
    Canary,

    /// <summary>The early wave.</summary>
    Early,

    /// <summary>Everyone else; the ring of a tenant that never chose one.</summary>
    General,
}

/// <summary>The state of a tenant's feature set record (<see cref="FeatureFlags.RecordOf"/>).</summary>
/// <param name="Enabled">The enabled feature names, distinct, sorted ordinally.</param>
[Label("en", "Features turned on"), Label("et", "Sisselülitatud funktsioonid")]
public sealed record FeatureSetState(IReadOnlyList<string> Enabled);

/// <summary>The state of a tenant's release ring record (<see cref="FeatureFlags.RingRecordOf"/>).</summary>
/// <param name="Ring">The ring.</param>
[Label("en", "Release ring"), Label("et", "Uuenduste laine")]
public sealed record ReleaseRingState(ReleaseRing Ring);

/// <summary>
/// Switches a preview feature on for the whole tenant (every company). Only a person may; scope <c>setup.admin</c>.
/// Enabling a feature already on saves nothing. Its reversal is <see cref="DisableFeature"/>.
/// </summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="Feature">The feature name.</param>
[ContractName("feature.enable")]
[RequiresReason]
[Label("en", "Turn on feature"), Label("et", "Lülita funktsioon sisse")]
[Hint("en", "Turns on a preview feature for the whole organisation."), Hint("et", "Lülitab eelvaate funktsiooni sisse kogu organisatsioonile.")]
public sealed record EnableFeature(
    Guid CommandId,
    [Label("en", "Feature"), Label("et", "Funktsioon")] string Feature) : Command(CommandId);

/// <summary>Switches a preview feature off for the whole tenant. Only a person may. Disabling a feature that is off saves nothing.</summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="Feature">The feature name.</param>
[ContractName("feature.disable")]
[RequiresReason]
[Label("en", "Turn off feature"), Label("et", "Lülita funktsioon välja")]
[Hint("en", "Turns off a preview feature for the whole organisation."), Hint("et", "Lülitab eelvaate funktsiooni kogu organisatsioonil välja.")]
public sealed record DisableFeature(
    Guid CommandId,
    [Label("en", "Feature"), Label("et", "Funktsioon")] string Feature) : Command(CommandId);

/// <summary>Sets the tenant's release ring. Only a person may; scope <c>setup.admin</c>. Setting the ring it has saves nothing.</summary>
/// <param name="CommandId">The idempotency key.</param>
/// <param name="Ring">The ring.</param>
[ContractName("release-ring.set")]
[RequiresReason]
[Label("en", "Set release ring"), Label("et", "Määra uuenduste laine")]
[Hint("en", "Chooses which wave of new versions the organisation gets."), Hint("et", "Valib, millise lainega organisatsioon uued versioonid saab.")]
public sealed record SetReleaseRing(
    Guid CommandId,
    [Label("en", "Ring"), Label("et", "Laine")] ReleaseRing Ring) : Command(CommandId);

/// <summary>
/// The tenant's preview features and release ring as data (spec <c>docs/specs/slice-4/feature-flags.md</c>): two
/// kernel-owned versioned records, read by handlers only through the read context (a value read, so a change before
/// commit reruns the decision).
/// </summary>
public static partial class FeatureFlags
{
    /// <summary>The longest feature name.</summary>
    public const int MaxNameLength = 64;

    /// <summary>The record category of the tenant's feature set.</summary>
    public const string Category = "feature-set";

    /// <summary>The record category of the tenant's release ring.</summary>
    public const string RingCategory = "release-ring";

    /// <summary>
    /// The feature set record of <paramref name="tenant"/>: <c>feature-set/{tenant:D}</c>. Today one database holds
    /// every tenant (#37 and #266 move to a database per tenant), so a tenant-level record is keyed by the tenant of the
    /// command context, never by a key every tenant shares (spec feature-flags, Model). No company in the key.
    /// </summary>
    /// <param name="tenant">The tenant.</param>
    public static StreamId RecordOf(TenantId tenant) => StreamId.For(Category, tenant.Value);

    /// <summary>The release ring record of <paramref name="tenant"/>: <c>release-ring/{tenant:D}</c>.</summary>
    /// <param name="tenant">The tenant.</param>
    public static StreamId RingRecordOf(TenantId tenant) => StreamId.For(RingCategory, tenant.Value);

    /// <summary>True for a well-formed feature name: lowercase dot-separated segments of letters, digits and hyphens, each starting with a letter, at most <see cref="MaxNameLength"/> characters.</summary>
    /// <param name="name">The candidate.</param>
    public static bool IsValidName(string? name) => name is { Length: > 0 and <= MaxNameLength } && NamePattern().IsMatch(name);

    /// <summary>Whether the feature is enabled for the command's tenant; records a value read of <see cref="RecordOf"/>.</summary>
    /// <param name="reads">The read context.</param>
    /// <param name="feature">The feature name.</param>
    public static bool IsEnabled(IReadContext reads, string feature)
    {
        ArgumentNullException.ThrowIfNull(reads);
        ArgumentNullException.ThrowIfNull(feature);
        return reads.Use<FeatureSetState, bool>(RecordOf(reads.Context.Tenant), state => state?.Enabled.Contains(feature, StringComparer.Ordinal) ?? false);
    }

    /// <summary>The tenant's enabled features, sorted ordinally; records a value read of <see cref="RecordOf"/>.</summary>
    /// <param name="reads">The read context.</param>
    public static IReadOnlyList<string> Enabled(IReadContext reads)
    {
        ArgumentNullException.ThrowIfNull(reads);

        // A value read needs value equality, so the names travel as one text (a name never contains a space).
        var joined = reads.Use<FeatureSetState, string>(RecordOf(reads.Context.Tenant), state => string.Join(' ', Normalize(state?.Enabled ?? [])));
        return joined.Length == 0 ? [] : joined.Split(' ');
    }

    /// <summary>The tenant's release ring, <see cref="ReleaseRing.General"/> when never set; records a value read of <see cref="RingRecordOf"/>.</summary>
    /// <param name="reads">The read context.</param>
    public static ReleaseRing Ring(IReadContext reads)
    {
        ArgumentNullException.ThrowIfNull(reads);
        return reads.Use<ReleaseRingState, ReleaseRing>(RingRecordOf(reads.Context.Tenant), state => state?.Ring ?? ReleaseRing.General);
    }

    /// <summary>
    /// The refusal of a command that belongs to a feature the tenant has not turned on (<see cref="FeatureErrorCodes.NotEnabled"/>):
    /// the kernel's and the gateway's, so both say the same.
    /// </summary>
    /// <param name="feature">The command's feature.</param>
    /// <param name="command">The command's contract name.</param>
    /// <param name="field">The field (a plan step's <c>steps[i].command</c> at the gateway), or null.</param>
    public static TypedError NotEnabledError(string feature, string command, string? field = null) => new(
        FeatureErrorCodes.NotEnabled,
        $"{command} is part of the preview feature {feature}, which is not turned on for your organisation.",
        field,
        "feature-enabled",
        new SuggestedCommand(ContractNameAttribute.Of(typeof(EnableFeature))!, $"An administrator can turn on the feature {feature}."),
        new Dictionary<string, string>(StringComparer.Ordinal) { ["feature"] = feature, ["command"] = command });

    /// <summary>Feature names as the record keeps them: distinct, sorted ordinally.</summary>
    /// <param name="names">The names.</param>
    public static IReadOnlyList<string> Normalize(IEnumerable<string> names)
    {
        ArgumentNullException.ThrowIfNull(names);
        return [.. names.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];
    }

    [GeneratedRegex("^[a-z][a-z0-9-]*(\\.[a-z][a-z0-9-]*)*\\z", RegexOptions.CultureInvariant)]
    private static partial Regex NamePattern();
}

/// <summary>Stable error codes of feature flags and release rings. Never rename a shipped code.</summary>
public static class FeatureErrorCodes
{
    /// <summary>
    /// The command belongs to a preview feature the tenant has not turned on. No field; rule <c>feature-enabled</c>; args
    /// <c>feature</c> and <c>command</c>; suggests <c>feature.enable</c>. HTTP 403 at the gateway.
    /// </summary>
    [Text("en", "{command:command} is part of the preview feature {feature}, which is not turned on for your organisation.")]
    [Text("et", "{command:command} kuulub eelvaate funktsiooni {feature} juurde, mis pole sinu organisatsioonil sisse lülitatud.")]
    [NextStep("en", "An administrator can turn the feature on.")]
    [NextStep("et", "Administraator saab funktsiooni sisse lülitada.")]
    public const string NotEnabled = "feature.not-enabled";

    /// <summary>The feature name is not well formed (<see cref="FeatureFlags.IsValidName"/>). Field <c>feature</c>.</summary>
    [Text("en", "A feature name has lowercase letters, digits, hyphens and dots, and at most 64 characters.")]
    [Text("et", "Funktsiooni nimes võivad olla väiketähed, numbrid, sidekriipsud ja punktid, kokku kuni 64 märki.")]
    [NextStep("en", "Check the feature name.")]
    [NextStep("et", "Kontrolli funktsiooni nime.")]
    public const string InvalidName = "feature.invalid-name";

    /// <summary>Only a person may turn a feature on or off. No field; rule <c>person-required</c>; no suggestion.</summary>
    [Text("en", "Only a person can turn features on or off.")]
    [Text("et", "Funktsioone saab sisse ja välja lülitada ainult inimene.")]
    [NextStep("en", "Ask an administrator to do it.")]
    [NextStep("et", "Palu seda teha administraatoril.")]
    public const string NeedsPerson = "feature.needs-person";

    /// <summary>The feature set and the release ring are not set back with <c>record.restore-version</c>. Field <c>record</c>; suggests <c>feature.enable</c>.</summary>
    [Text("en", "Features and the release ring are not set back to an earlier version; turn features on or off instead.")]
    [Text("et", "Funktsioone ja uuenduste lainet ei taastata varasemast versioonist; lülita funktsioone hoopis sisse või välja.")]
    [NextStep("en", "Turn the feature on or off.")]
    [NextStep("et", "Lülita funktsioon sisse või välja.")]
    public const string RestoreNotSupported = "feature.restore-not-supported";

    /// <summary>Only a person may set the release ring. No field; rule <c>person-required</c>; no suggestion.</summary>
    [Text("en", "Only a person can choose the release ring.")]
    [Text("et", "Uuenduste laine saab valida ainult inimene.")]
    [NextStep("en", "Ask an administrator to do it.")]
    [NextStep("et", "Palu seda teha administraatoril.")]
    public const string RingNeedsPerson = "release-ring.needs-person";

    /// <summary>The ring is not one of <see cref="ReleaseRing"/>'s values. Field <c>ring</c>; rule <c>ring-defined</c>.</summary>
    [Text("en", "Choose one of the release rings: canary, early or general.")]
    [Text("et", "Vali üks uuenduste lainetest: esimene, varajane või üldine.")]
    public const string InvalidRing = "release-ring.invalid";
}
