using System.Text.Json.Nodes;
using Overlay.Contracts;

namespace Overlay.Fields;

public enum FieldType { Text, Number, Money, Date, YesNo, Option, Link }

public sealed record Labels(string Et, string En);

public sealed record FieldOption(string Key, Labels Labels);

public sealed record Placement(string Section, int Order);

/// <summary>Validation rules a tenant admin can set. Which ones apply depends on the field type.</summary>
public sealed record FieldConstraints(
    bool Required = false,
    int? MaxLength = null,
    string? Pattern = null,
    decimal? Min = null,
    decimal? Max = null,
    int? Scale = null);

[Command("schema.add-field", "Add a custom field to an entity for this tenant.")]
public sealed record AddField(
    string Entity,
    string Name,
    Labels Labels,
    FieldType Type,
    FieldConstraints? Constraints = null,
    JsonNode? Default = null,
    Placement? Placement = null,
    IReadOnlyList<FieldOption>? Options = null,
    string? LinkTo = null,
    bool Filterable = false);

/// <summary>Changes a field. Null means "keep". The type and name cannot change.</summary>
[Command("schema.change-field", "Change a custom field's labels, rules, default, options, placement or filtering.")]
public sealed record ChangeField(
    string Entity,
    string Name,
    Labels? Labels = null,
    FieldConstraints? Constraints = null,
    JsonNode? Default = null,
    Placement? Placement = null,
    IReadOnlyList<FieldOption>? Options = null,
    bool? Filterable = null);

[Command("schema.remove-field", "Hide a custom field. Stored values stay; new values are refused.")]
public sealed record RemoveField(string Entity, string Name);

[Command("schema.restore-field", "Show a hidden custom field again.")]
public sealed record RestoreField(string Entity, string Name);

/// <summary>
/// One version of a field definition. Every change appends a version; nothing is updated in
/// place. <see cref="SchemaVersion"/> is the tenant schema version the change produced.
/// </summary>
public sealed record FieldDefinition(
    string Entity,
    string Name,
    int Version,
    Labels Labels,
    FieldType Type,
    FieldConstraints Constraints,
    JsonNode? Default,
    Placement Placement,
    IReadOnlyList<FieldOption> Options,
    string? LinkTo,
    bool Filterable,
    bool Hidden,
    long SchemaVersion);
