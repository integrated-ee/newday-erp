using NewDay.Kernel;

namespace NewDay.Plugins;

/// <summary>List query and navigation metadata for a partner-defined record (#552).</summary>
/// <param name="QueryName">Query contract name, e.g. <c>quality.inspection.list</c>.</param>
public sealed record PartnerListManifest(string QueryName)
{
    /// <summary>Optional default sort parameter, e.g. <c>-measuredScore</c> or <c>id</c>.</summary>
    public string? DefaultSort { get; init; }

    /// <summary>Optional navigation section id, e.g. <c>quality</c> or <c>operations</c>.</summary>
    public string? NavSection { get; init; }

    /// <summary>Localized navigation section title (required when <see cref="NavSection"/> is set).</summary>
    [AgentVisible("signed partner manifest navigation section title")]
    public IReadOnlyDictionary<string, string>? NavSectionTitle { get; init; }

    /// <summary>Navigation section order.</summary>
    public int NavSectionOrder { get; init; } = 60;

    /// <summary>Order within the navigation section.</summary>
    public int NavOrder { get; init; } = 10;

    /// <summary>Optional primary create command offered on the list toolbar.</summary>
    public string? CreateCommand { get; init; }
}

/// <summary>Partner-defined versioned record declaration inside an extension manifest (#552).</summary>
/// <param name="Category">Record stream category prefixed by the extension id, e.g. <c>quality.inspection</c>.</param>
/// <param name="Entity">Read-surface entity name, e.g. <c>quality-inspection</c>.</param>
/// <param name="Labels">Localized display labels (must include <c>en</c>).</param>
/// <param name="Fields">Field schema of the record (used for read surface, queries and views).</param>
/// <param name="TitleField">Field displayed as the record's title.</param>
public sealed record PartnerRecordManifest(
    string Category,
    string Entity,
    [property: AgentVisible("signed partner manifest record labels")] IReadOnlyDictionary<string, string> Labels,
    IReadOnlyList<PartnerFieldDefinition> Fields,
    string TitleField)
{
    /// <summary>Current schema version of the record (starts at 1).</summary>
    public int SchemaVersion { get; init; } = 1;

    /// <summary>Optional document/code number field.</summary>
    public string? NumberField { get; init; }

    /// <summary>Optional status badge field.</summary>
    public string? StatusField { get; init; }

    /// <summary>Optional actions offered on the record view.</summary>
    public IReadOnlyList<PartnerRecordActionManifest> Actions { get; init; } = [];

    /// <summary>Ordered schema migrations from version 1 to <see cref="SchemaVersion"/>.</summary>
    public IReadOnlyList<PartnerRecordMigration> Migrations { get; init; } = [];

    /// <summary>Optional list query and navigation entry for this record.</summary>
    public PartnerListManifest? List { get; init; }
}

/// <summary>Action button bound to a partner record view (#552).</summary>
/// <param name="Command">Command contract name.</param>
/// <param name="Labels">Localized button labels.</param>
public sealed record PartnerRecordActionManifest(
    string Command,
    [property: AgentVisible("signed partner manifest action labels")] IReadOnlyDictionary<string, string> Labels)
{
    /// <summary>Prefill mapping from command field to record field (or <c>$self</c>).</summary>
    public IReadOnlyDictionary<string, string>? Prefill { get; init; }

    /// <summary>Optional status values in which this action is visible (at most one value).</summary>
    public IReadOnlyList<string>? WhenStatus { get; init; }

    /// <summary>Optional field whose value must equal <see cref="WhenEquals"/> for the action to appear (#553).</summary>
    public string? WhenField { get; init; }

    /// <summary>Value <see cref="WhenField"/> must equal (#553).</summary>
    public string? WhenEquals { get; init; }

    /// <summary>Hide action while this field has a value (#553).</summary>
    public string? UnlessField { get; init; }

    /// <summary>Show action only while this field has a value (#553).</summary>
    public string? WhenPresentField { get; init; }

    /// <summary>True when the action's command refuses non-person callers (required when prefill reads untrusted text; #553).</summary>
    public bool PersonOnly { get; init; }
}

/// <summary>Partner-defined command handled by a WebAssembly export (#552).</summary>
/// <param name="Name">Contract name prefixed by the extension id, e.g. <c>quality.create-inspection</c>.</param>
/// <param name="Function">Exact WebAssembly export function name.</param>
/// <param name="Labels">Localized command labels (must include <c>en</c>).</param>
/// <param name="Fields">Input field definitions (excluding <c>commandId</c>).</param>
public sealed record PartnerCommandManifest(
    string Name,
    string Function,
    [property: AgentVisible("signed partner manifest command labels")] IReadOnlyDictionary<string, string> Labels,
    IReadOnlyList<PartnerFieldDefinition> Fields)
{
    /// <summary>Optional localized descriptions/hints.</summary>
    [AgentVisible("signed partner manifest command hints")]
    public IReadOnlyDictionary<string, string>? Hints { get; init; }

    /// <summary>True when callers must give a reason.</summary>
    public bool RequiresReason { get; init; }
}

/// <summary>Partner-defined event emitted by a partner module (#552).</summary>
/// <param name="Name">Contract name prefixed by the extension id, e.g. <c>quality.inspection-created</c>.</param>
/// <param name="Labels">Localized labels (must include <c>en</c>).</param>
/// <param name="Fields">Event field definitions.</param>
public sealed record PartnerEventManifest(
    string Name,
    [property: AgentVisible("signed partner manifest event labels")] IReadOnlyDictionary<string, string> Labels,
    IReadOnlyList<PartnerFieldDefinition> Fields)
{
    /// <summary>Schema version of the event (starts at 1).</summary>
    public int SchemaVersion { get; init; } = 1;

    /// <summary>Optional localized descriptions/hints.</summary>
    [AgentVisible("signed partner manifest event hints")]
    public IReadOnlyDictionary<string, string>? Hints { get; init; }
}

/// <summary>Partner-defined OAuth scope declaration (#552).</summary>
/// <param name="Name">Scope name in <c>area.verb</c> format, e.g. <c>quality.write</c>.</param>
/// <param name="Description">English description for consent and metadata.</param>
/// <param name="Commands">Command patterns covered by this scope, e.g. <c>quality.*</c>.</param>
public sealed record PartnerScopeManifest(
    string Name,
    [property: AgentVisible("signed partner manifest scope description")] string Description,
    IReadOnlyList<string> Commands)
{
    /// <summary>Optional localized display labels.</summary>
    [AgentVisible("signed partner manifest scope labels")]
    public IReadOnlyDictionary<string, string>? Labels { get; init; }
}
