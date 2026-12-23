using System.Text.Json;
using NewDay.Kernel;

namespace NewDay.Plugins;

/// <summary>Declares a related list added onto an existing record view by a partner manifest (#553).</summary>
/// <param name="Id">Unique related list identifier on the target record.</param>
/// <param name="Labels">Localized heading labels (must include <c>en</c>).</param>
/// <param name="Query">Registered query contract name.</param>
/// <param name="Filter">Filter name of <paramref name="Query"/> that receives the parent record's id.</param>
/// <param name="Columns">Optional explicit column list.</param>
public sealed record PartnerRelatedListManifest(
    string Id,
    [property: AgentVisible("signed partner manifest related list labels")] IReadOnlyDictionary<string, string> Labels,
    string Query,
    string Filter,
    IReadOnlyList<string>? Columns = null);

/// <summary>Declares UI extensions a signed partner manifest adds to an existing core or partner record view (#553).</summary>
/// <param name="Entity">Target record entity name, e.g. <c>sales-invoice</c> or <c>customer</c>.</param>
public sealed record PartnerRecordExtensionManifest(string Entity)
{
    /// <summary>Command buttons added to the record header.</summary>
    public IReadOnlyList<PartnerRecordActionManifest> Actions { get; init; } = [];

    /// <summary>Related lists added to the record details tab.</summary>
    public IReadOnlyList<PartnerRelatedListManifest> Related { get; init; } = [];

    /// <summary>Named field sections added to the record details tab.</summary>
    public IReadOnlyList<RecordSection> Sections { get; init; } = [];

    /// <summary>Preferred field display order.</summary>
    public IReadOnlyList<string> FieldOrder { get; init; } = [];

    /// <summary>Display fields hidden on the record view (never header fields).</summary>
    public IReadOnlyList<string> HiddenFields { get; init; } = [];

    /// <summary>Converts this manifest declaration to a kernel <see cref="RecordExtension"/>.</summary>
    public RecordExtension ToRecordExtension() => new()
    {
        Actions =
        [
            .. (Actions ?? []).Select(a => new RecordAction(
                a.Command,
                a.Prefill ?? new Dictionary<string, string>(StringComparer.Ordinal),
                a.Labels,
                WhenField: a.WhenField ?? (a.WhenStatus is { Count: > 0 } ? "status" : null),
                WhenEquals: a.WhenEquals ?? (a.WhenStatus is { Count: > 0 } ? a.WhenStatus[0] : null),
                UnlessField: a.UnlessField,
                WhenPresentField: a.WhenPresentField) { PersonOnly = a.PersonOnly }),
        ],
        Related =
        [
            .. (Related ?? []).Select(r => new RelatedList(r.Id, r.Query, r.Filter, r.Labels, r.Columns)),
        ],
        Sections = Sections ?? [],
        FieldOrder = FieldOrder ?? [],
        HiddenFields = HiddenFields ?? [],
    };
}

/// <summary>Whether a company-level UI extension targets a record view or a grid/form view (#553).</summary>
public enum UiExtensionTargetKind
{
    /// <summary>Targets a record view by entity name (e.g. <c>sales-invoice</c>).</summary>
    Record,

    /// <summary>Targets a grid or form view by view id (e.g. <c>sales.invoices</c>).</summary>
    View,
}

/// <summary>Versioned record storing one company-level UI layout extension (#553).</summary>
/// <param name="TargetKind">Record or View.</param>
/// <param name="TargetId">Entity name or view id.</param>
/// <param name="Active">True while active; false once removed (kept in history for audit).</param>
/// <param name="RecordExtension">Present when <paramref name="TargetKind"/> is <see cref="UiExtensionTargetKind.Record"/>.</param>
/// <param name="ViewExtension">Present when <paramref name="TargetKind"/> is <see cref="UiExtensionTargetKind.View"/>.</param>
[Label("en", "UI extension"), Label("et", "Kasutajaliidese laiendus")]
public sealed record UiExtensionState(
    UiExtensionTargetKind TargetKind,
    string TargetId,
    bool Active,
    RecordExtension? RecordExtension = null,
    ViewExtension? ViewExtension = null);

/// <summary>Configures a company-level UI extension on a generated record or view (person-only, simulatable; #553).</summary>
/// <param name="CommandId">Idempotency key.</param>
/// <param name="TargetKind">Whether the target is a record or a view.</param>
/// <param name="TargetId">Entity name (for records) or view id (for views).</param>
/// <param name="RecordExtension">Record layout/action/section extension when <paramref name="TargetKind"/> is Record.</param>
/// <param name="ViewExtension">View column/filter/action/section extension when <paramref name="TargetKind"/> is View.</param>
[ContractName("extensions.set-ui-extension")]
[Label("en", "Set UI extension")]
[Label("et", "Määra kasutajaliidese laiendus")]
[Hint("en", "Saves company-level actions, sections or layout overrides for a generated record or view.")]
[Hint("et", "Salvestab ettevõttepõhised tegevused, sektsioonid või paigutuse seaded genereeritud kirjele või vaatele.")]
public sealed record SetUiExtension(
    Guid CommandId,
    [property: Label("en", "Target kind"), Label("et", "Sihtmärgi liik")] UiExtensionTargetKind TargetKind,
    [property: Label("en", "Target ID"), Label("et", "Sihtmärgi ID")] string TargetId,
    [property: Label("en", "Record extension"), Label("et", "Kirje laiendus")] RecordExtension? RecordExtension = null,
    [property: Label("en", "View extension"), Label("et", "Vaate laiendus")] ViewExtension? ViewExtension = null) : Command(CommandId);

/// <summary>Removes a company-level UI extension from a generated record or view (person-only, simulatable; #553).</summary>
/// <param name="CommandId">Idempotency key.</param>
/// <param name="TargetKind">Whether the target is a record or a view.</param>
/// <param name="TargetId">Entity name (for records) or view id (for views).</param>
[ContractName("extensions.remove-ui-extension")]
[Label("en", "Remove UI extension")]
[Label("et", "Eemalda kasutajaliidese laiendus")]
[Hint("en", "Removes company-level UI layout overrides for a generated record or view.")]
[Hint("et", "Eemaldab ettevõttepõhised paigutuse seaded genereeritud kirjelt või vaatelt.")]
public sealed record RemoveUiExtension(
    Guid CommandId,
    [property: Label("en", "Target kind"), Label("et", "Sihtmärgi liik")] UiExtensionTargetKind TargetKind,
    [property: Label("en", "Target ID"), Label("et", "Sihtmärgi ID")] string TargetId) : Command(CommandId);
