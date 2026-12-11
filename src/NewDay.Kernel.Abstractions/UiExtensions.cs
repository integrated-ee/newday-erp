using System.Text.Json;

namespace NewDay.Kernel;

/// <summary>
/// A named, localized section of fields on a generated record view (#553, spec <c>docs/specs/ui-extensions.md</c>).
/// Fields named here are grouped under the section heading on <c>RecordView</c>; unsectioned fields stay in the default details grid.
/// </summary>
/// <param name="Id">Stable section identifier unique within the record.</param>
/// <param name="Labels">Localized heading labels (must include non-blank <c>en</c>).</param>
/// <param name="Fields">Camel-case field names (or <c>custom.&lt;name&gt;</c>) placed in this section, in display order.</param>
/// <param name="Order">Display order relative to other sections (lower first; ties keep declaration order).</param>
/// <param name="Collapsed">True to render collapsed by default.</param>
public sealed record RecordSection(
    string Id,
    [property: AgentVisible("signed module or company UI section labels")] IReadOnlyDictionary<string, string> Labels,
    IReadOnlyList<string> Fields,
    int Order = 100,
    bool Collapsed = false);

/// <summary>
/// Metadata extension applied to a generated record view (#553): adds actions, related lists, field sections,
/// explicit field ordering and hidden fields without writing a hand-coded page (design rule 5).
/// </summary>
public sealed record RecordExtension
{
    /// <summary>Related lists to append to the record view.</summary>
    public IReadOnlyList<RelatedList> Related { get; init; } = [];

    /// <summary>Command actions to append to the record header.</summary>
    public IReadOnlyList<RecordAction> Actions { get; init; } = [];

    /// <summary>Named field sections to add to the record details tab.</summary>
    public IReadOnlyList<RecordSection> Sections { get; init; } = [];

    /// <summary>Preferred field display order (listed fields appear first in this order; unlisted fields follow in declaration order).</summary>
    public IReadOnlyList<string> FieldOrder { get; init; } = [];

    /// <summary>Display fields to hide on the record view (never hides <c>titleField</c>, <c>numberField</c> or <c>statusField</c>).</summary>
    public IReadOnlyList<string> HiddenFields { get; init; } = [];
}

/// <summary>Adds or relabels one column on a generated grid view (#553).</summary>
/// <param name="Field">Query column camelCase name.</param>
/// <param name="Labels">Optional localized override label.</param>
/// <param name="AfterField">Optional existing column name after which to insert this column; null appends at the end.</param>
public sealed record ViewColumnExtension(
    string Field,
    [property: AgentVisible("signed module or company UI column labels")] IReadOnlyDictionary<string, string>? Labels = null,
    string? AfterField = null);

/// <summary>Adds one toolbar list action to a generated grid view (#553).</summary>
/// <param name="Command">Target command contract name.</param>
/// <param name="Labels">Localized button label (must include non-blank <c>en</c>).</param>
/// <param name="Prefill">Prefill object mapping command fields to list value specs (<c>$filter.*</c>, <c>$rows</c>, literals).</param>
public sealed record ViewListActionExtension(
    string Command,
    [property: AgentVisible("signed module or company UI action labels")] IReadOnlyDictionary<string, string> Labels,
    [property: NotPersonalData("UI prefill template expressions ($filter.*, $rows, literals) for a list action; contains no personal data.")] JsonElement Prefill);

/// <summary>Adds a named section to a generated form view (#553).</summary>
/// <param name="Id">Stable section identifier unique within the form view.</param>
/// <param name="Title">Localized section title (must include non-blank <c>en</c>).</param>
/// <param name="Fields">Field paths placed in this section, in order.</param>
/// <param name="Order">Display order relative to other sections (lower first).</param>
public sealed record ViewFormSectionExtension(
    string Id,
    [property: AgentVisible("signed module or company UI form section titles")] IReadOnlyDictionary<string, string> Title,
    IReadOnlyList<string> Fields,
    int Order = 100);

/// <summary>
/// Metadata extension applied to a generated grid or form view (#553, spec <c>docs/specs/ui-extensions.md</c>).
/// Merged deterministically into the view JSON by <c>ModuleCatalog</c> (for modules and Wasm partner extensions)
/// or <c>ViewExtensionApplier</c> (for company-level layout overrides).
/// </summary>
/// <param name="ViewId">Target view id, e.g. <c>sales.invoices</c>.</param>
public sealed record ViewExtension(string ViewId)
{
    /// <summary>Columns to add or relabel on a grid view.</summary>
    public IReadOnlyList<ViewColumnExtension> AddColumns { get; init; } = [];

    /// <summary>Columns to hide from a grid view.</summary>
    public IReadOnlyList<string> HideColumns { get; init; } = [];

    /// <summary>Explicit column ordering for a grid view (listed columns first, remaining columns follow in order).</summary>
    public IReadOnlyList<string> ColumnOrder { get; init; } = [];

    /// <summary>Toolbar list actions to add to a grid view.</summary>
    public IReadOnlyList<ViewListActionExtension> AddListActions { get; init; } = [];

    /// <summary>Filter-bar field names to add to a grid view.</summary>
    public IReadOnlyList<string> AddFilters { get; init; } = [];

    /// <summary>Form sections to add to a form view.</summary>
    public IReadOnlyList<ViewFormSectionExtension> AddFormSections { get; init; } = [];
}
