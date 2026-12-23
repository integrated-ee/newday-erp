using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace NewDay.Kernel;

/// <summary>
/// A command defined by a WebAssembly partner module manifest (#552, spec <c>docs/specs/wasm-partner-modules.md</c>).
/// Flows through the same <see cref="IKernel"/>, <c>ModuleCatalog</c>, <c>PlanRunner</c>, <c>AuditTrail</c>,
/// <c>ContractSet</c>, OpenAPI, MCP and UI metadata as compiled C# command records.
/// </summary>
/// <param name="CommandId">Idempotency key.</param>
/// <param name="ContractName">The command's contract name, e.g. <c>quality.create-inspection</c>.</param>
/// <param name="Payload">Validated JSON object payload (including <c>commandId</c>).</param>
public sealed record PartnerCommand(Guid CommandId, string ContractName, JsonElement Payload) : Command(CommandId);

/// <summary>
/// An event defined by a WebAssembly partner module manifest (#552). Carries its schema version so old events can
/// be upcast deterministically on replay.
/// </summary>
/// <param name="EventType">The event's contract name, e.g. <c>quality.inspection-created</c>.</param>
/// <param name="SchemaVersion">Schema version of <paramref name="Payload"/> (starts at 1).</param>
/// <param name="Payload">JSON object payload.</param>
public sealed record PartnerEvent(string EventType, int SchemaVersion, JsonElement Payload) : Event;

/// <summary>
/// A module whose code is a partner's and not ours: a WebAssembly package. The kernel lets it write only events and records it declares
/// itself, into its own categories, also when it declares none (spec <c>docs/specs/wasm-plugin-host.md</c>, WPH44).
/// </summary>
public interface IPartnerModule : IModule;

/// <summary>
/// Versioned state of a partner-defined record category (#552). Stored in the kernel's normal record store with its
/// <see cref="SchemaVersion"/> so older versions upcast deterministically through declared migrations on read.
/// </summary>
/// <param name="Category">The record category, e.g. <c>quality.inspection</c>.</param>
/// <param name="SchemaVersion">Schema version of <paramref name="Data"/> (starts at 1).</param>
/// <param name="Data">JSON object holding the record's fields.</param>
public sealed record PartnerRecordState(string Category, int SchemaVersion, JsonElement Data);

/// <summary>
/// Field schema for a partner command, event, record or query column (#552). Drives JSON Schema generation,
/// <c>CommandReader</c> validation, OpenAPI, MCP tool schemas and UI metadata from one definition (design rule 5).
/// </summary>
/// <param name="Name">Camel-case field name.</param>
/// <param name="Kind">One of <c>text</c>, <c>integer</c>, <c>number</c>, <c>boolean</c>, <c>date</c>, <c>uuid</c>, <c>enum</c>.</param>
public sealed record PartnerFieldDefinition(string Name, string Kind)
{
    /// <summary>Supported field kinds.</summary>
    public static IReadOnlySet<string> AllowedKinds { get; } = new HashSet<string>(StringComparer.Ordinal)
    {
        "text", "integer", "number", "boolean", "date", "uuid", "enum",
    };

    /// <summary>Whether the field is required (on commands).</summary>
    public bool Required { get; init; } = true;

    /// <summary>Whether null is allowed.</summary>
    public bool Nullable { get; init; }

    /// <summary>Localized display labels (must include <c>en</c>).</summary>
    [AgentVisible("signed partner manifest field labels")]
    public IReadOnlyDictionary<string, string>? Labels { get; init; }

    /// <summary>Localized field help hints.</summary>
    [AgentVisible("signed partner manifest field hints")]
    public IReadOnlyDictionary<string, string>? Hints { get; init; }

    /// <summary>Allowed values for <c>enum</c> fields.</summary>
    public IReadOnlyList<string>? Options { get; init; }

    /// <summary>Referenced entity name for lookup pickers, or null.</summary>
    public string? Reference { get; init; }

    /// <summary>Optional decimal scale for <c>number</c> fields.</summary>
    public int? Scale { get; init; }

    /// <summary>True when this <c>number</c> field represents money.</summary>
    public bool Money { get; init; }

    /// <summary>Optional sibling currency field name for <see cref="Money"/> fields.</summary>
    public string? CurrencyField { get; init; }

    /// <summary>True when a list query can filter on this column by equality.</summary>
    public bool Filter { get; init; }

    /// <summary>True when a list query searches this column with <c>?q=</c>.</summary>
    public bool Searchable { get; init; }

    /// <summary>True when a list query can sort on this column with <c>?sort=</c>.</summary>
    public bool Sortable { get; init; }

    /// <summary>True when a list query supports range filters (<c>From</c>/<c>To</c>) on this column.</summary>
    public bool Range { get; init; }
}

/// <summary>One declarative schema migration step for a partner record category (#552).</summary>
/// <param name="Kind">One of <c>add-field</c>, <c>rename-field</c>, <c>remove-field</c>.</param>
/// <param name="Field">Source field name.</param>
public sealed record PartnerRecordMigrationStep(string Kind, string Field)
{
    /// <summary>Target name for <c>rename-field</c>.</summary>
    public string? NewName { get; init; }

    /// <summary>Default JSON value for <c>add-field</c> (cloned when applied).</summary>
    public JsonElement? DefaultValue { get; init; }
}

/// <summary>One contiguous schema migration transition (<c>FromVersion</c> to <c>ToVersion = FromVersion + 1</c>).</summary>
/// <param name="FromVersion">Source schema version (≥ 1).</param>
/// <param name="ToVersion">Target schema version (must equal <c>FromVersion + 1</c>).</param>
/// <param name="Steps">Ordered migration steps applied deterministically.</param>
public sealed record PartnerRecordMigration(int FromVersion, int ToVersion, IReadOnlyList<PartnerRecordMigrationStep> Steps);

/// <summary>Pure deterministic upcaster for <see cref="PartnerRecordState"/> schema migrations (#552).</summary>
public static class PartnerRecordMigrator
{
    /// <summary>Validates a migration chain against <paramref name="currentSchemaVersion"/> and returns any problems.</summary>
    /// <param name="category">The record category name (for diagnostics).</param>
    /// <param name="currentSchemaVersion">The manifest's current schema version (≥ 1).</param>
    /// <param name="migrations">Declared migrations.</param>
    public static IReadOnlyList<string> ValidateChain(string category, int currentSchemaVersion, IReadOnlyList<PartnerRecordMigration>? migrations)
    {
        var problems = new List<string>();
        if (currentSchemaVersion < 1)
        {
            problems.Add($"Partner record '{category}' schemaVersion must be at least 1.");
            return problems;
        }

        var list = migrations ?? [];
        if (currentSchemaVersion == 1)
        {
            if (list.Count > 0)
            {
                problems.Add($"Partner record '{category}' is at schemaVersion 1 and must not declare migrations.");
            }

            return problems;
        }

        var byFrom = new Dictionary<int, PartnerRecordMigration>();
        foreach (var m in list)
        {
            if (m is null)
            {
                problems.Add($"Partner record '{category}' contains a null migration entry.");
                continue;
            }

            if (m.FromVersion < 1 || m.ToVersion != m.FromVersion + 1 || m.ToVersion > currentSchemaVersion)
            {
                problems.Add($"Partner record '{category}' migration {m.FromVersion}->{m.ToVersion} must advance by 1 within 1..{currentSchemaVersion}.");
                continue;
            }

            if (!byFrom.TryAdd(m.FromVersion, m))
            {
                problems.Add($"Partner record '{category}' declares duplicate migration from version {m.FromVersion}.");
                continue;
            }

            foreach (var step in m.Steps ?? [])
            {
                if (step is null || string.IsNullOrWhiteSpace(step.Field))
                {
                    problems.Add($"Partner record '{category}' migration {m.FromVersion}->{m.ToVersion} has a step without a field name.");
                    continue;
                }

                switch (step.Kind)
                {
                    case "add-field":
                        if (step.DefaultValue is null || step.DefaultValue.Value.ValueKind == JsonValueKind.Undefined)
                        {
                            problems.Add($"Partner record '{category}' add-field '{step.Field}' requires a defaultValue.");
                        }

                        break;
                    case "rename-field":
                        if (string.IsNullOrWhiteSpace(step.NewName))
                        {
                            problems.Add($"Partner record '{category}' rename-field '{step.Field}' requires newName.");
                        }

                        break;
                    case "remove-field":
                        break;
                    default:
                        problems.Add($"Partner record '{category}' migration has unknown step kind '{step.Kind}'.");
                        break;
                }
            }
        }

        for (var v = 1; v < currentSchemaVersion; v++)
        {
            if (!byFrom.ContainsKey(v))
            {
                problems.Add($"Partner record '{category}' is missing migration {v}->{v + 1} for schemaVersion {currentSchemaVersion}.");
            }
        }

        return problems;
    }

    /// <summary>
    /// Deterministically upcasts <paramref name="state"/> from its stored <see cref="PartnerRecordState.SchemaVersion"/>
    /// to <paramref name="targetVersion"/> using <paramref name="migrations"/>. Pure: returns <paramref name="state"/>
    /// unchanged when already at or above <paramref name="targetVersion"/>.
    /// </summary>
    /// <param name="state">The stored record state.</param>
    /// <param name="targetVersion">The manifest's current schema version.</param>
    /// <param name="migrations">Validated migration steps.</param>
    public static PartnerRecordState Upcast(PartnerRecordState state, int targetVersion, IReadOnlyList<PartnerRecordMigration>? migrations)
    {
        ArgumentNullException.ThrowIfNull(state);
        if (state.SchemaVersion >= targetVersion || migrations is null || migrations.Count == 0)
        {
            return state;
        }

        if (state.Data.ValueKind != JsonValueKind.Object)
        {
            return state with { SchemaVersion = targetVersion };
        }

        var obj = JsonNode.Parse(state.Data.GetRawText())!.AsObject();
        var byFrom = migrations.ToDictionary(m => m.FromVersion);
        var version = state.SchemaVersion;
        while (version < targetVersion && byFrom.TryGetValue(version, out var migration))
        {
            foreach (var step in migration.Steps)
            {
                switch (step.Kind)
                {
                    case "add-field":
                        if (!obj.ContainsKey(step.Field) && step.DefaultValue is { } def && def.ValueKind != JsonValueKind.Undefined)
                        {
                            obj[step.Field] = JsonNode.Parse(def.GetRawText());
                        }

                        break;
                    case "rename-field":
                        if (!string.IsNullOrWhiteSpace(step.NewName) && obj.TryGetPropertyValue(step.Field, out var existing))
                        {
                            obj.Remove(step.Field);
                            if (!obj.ContainsKey(step.NewName))
                            {
                                obj[step.NewName] = existing;
                            }
                        }

                        break;
                    case "remove-field":
                        obj.Remove(step.Field);
                        break;
                }
            }

            version = migration.ToVersion;
        }

        using var doc = JsonDocument.Parse(obj.ToJsonString());
        return new PartnerRecordState(state.Category, version, doc.RootElement.Clone());
    }
}

/// <summary>Metadata of a partner-declared command registered on <c>ModuleCatalog</c> (#552).</summary>
/// <param name="Module">Owning module name.</param>
/// <param name="Name">Contract name, e.g. <c>quality.create-inspection</c>.</param>
/// <param name="Labels">Localized labels (must contain <c>en</c>).</param>
/// <param name="Hints">Localized hints.</param>
/// <param name="Fields">Declared input fields (excluding <c>commandId</c>).</param>
/// <param name="RequiresReason">True when the command requires a caller reason.</param>
public sealed record PartnerCommandDefinition(
    string Module,
    string Name,
    IReadOnlyDictionary<string, string> Labels,
    IReadOnlyDictionary<string, string> Hints,
    IReadOnlyList<PartnerFieldDefinition> Fields,
    bool RequiresReason = false);

/// <summary>Metadata of a partner-declared event registered on <c>ModuleCatalog</c> (#552).</summary>
/// <param name="Module">Owning module name.</param>
/// <param name="Name">Contract name, e.g. <c>quality.inspection-created</c>.</param>
/// <param name="SchemaVersion">Current schema version (≥ 1).</param>
/// <param name="Labels">Localized labels (must contain <c>en</c>).</param>
/// <param name="Hints">Localized hints.</param>
/// <param name="Fields">Declared event fields.</param>
public sealed record PartnerEventDefinition(
    string Module,
    string Name,
    int SchemaVersion,
    IReadOnlyDictionary<string, string> Labels,
    IReadOnlyDictionary<string, string> Hints,
    IReadOnlyList<PartnerFieldDefinition> Fields);

/// <summary>Metadata of a partner-declared versioned record category registered on <c>ModuleCatalog</c> (#552).</summary>
/// <param name="Module">Owning module name.</param>
/// <param name="Category">Stream category, e.g. <c>quality.inspection</c>.</param>
/// <param name="Entity">Read-surface entity name, e.g. <c>quality-inspection</c>.</param>
/// <param name="SchemaVersion">Current schema version (≥ 1).</param>
/// <param name="Labels">Localized labels.</param>
/// <param name="Fields">Declared fields.</param>
/// <param name="Migrations">Ordered migrations from version 1 to <paramref name="SchemaVersion"/>.</param>
public sealed record PartnerRecordDefinition(
    string Module,
    string Category,
    string Entity,
    int SchemaVersion,
    IReadOnlyDictionary<string, string> Labels,
    IReadOnlyList<PartnerFieldDefinition> Fields,
    IReadOnlyList<PartnerRecordMigration> Migrations)
{
    /// <summary>Upcasts <paramref name="state"/> to <see cref="SchemaVersion"/> when older.</summary>
    /// <param name="state">The stored record state.</param>
    public PartnerRecordState Upcast(PartnerRecordState state) =>
        PartnerRecordMigrator.Upcast(state, SchemaVersion, Migrations);

    /// <summary>Formats a field value for query comparison/sorting.</summary>
    /// <param name="data">The record JSON object.</param>
    /// <param name="field">The camelCase field name.</param>
    public static string? FieldString(JsonElement data, string field)
    {
        if (data.ValueKind != JsonValueKind.Object || !data.TryGetProperty(field, out var val))
        {
            return null;
        }

        return val.ValueKind switch
        {
            JsonValueKind.String => val.GetString(),
            JsonValueKind.Number => val.GetRawText(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => null,
        };
    }

    /// <summary>Builds a sortable ordinal key for a partner record field value (numeric padded for numbers).</summary>
    /// <param name="data">The record JSON object.</param>
    /// <param name="field">The field definition.</param>
    public static string SortValue(JsonElement data, PartnerFieldDefinition? field)
    {
        if (field is null)
        {
            return string.Empty;
        }

        var raw = FieldString(data, field.Name);
        if (string.IsNullOrEmpty(raw))
        {
            return string.Empty;
        }

        if (field.Kind is "number" or "integer" && decimal.TryParse(raw, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent, CultureInfo.InvariantCulture, out var d))
        {
            return DecimalSortKey(d);
        }

        return raw.ToUpperInvariant();
    }

    /// <summary>
    /// Validates a list of partner field definitions (shared by <c>ModuleCatalog</c> and <c>ExtensionPackageVerifier</c>).
    /// Returns every problem message; empty when valid.
    /// </summary>
    /// <param name="owner">Owning contract or record name for diagnostics.</param>
    /// <param name="fields">Field definitions to check.</param>
    public static IReadOnlyList<string> ValidateFields(string owner, IReadOnlyList<PartnerFieldDefinition>? fields)
    {
        var problems = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var field in fields ?? [])
        {
            if (field is null || string.IsNullOrWhiteSpace(field.Name))
            {
                problems.Add($"Partner contract '{owner}' declares a field with a blank name.");
                continue;
            }

            if (string.Equals(field.Name, "commandId", StringComparison.Ordinal)
                || string.Equals(field.Name, "provenance", StringComparison.Ordinal))
            {
                problems.Add($"Partner contract '{owner}' may not declare reserved field '{field.Name}'.");
                continue;
            }

            if (!seen.Add(field.Name))
            {
                problems.Add($"Partner contract '{owner}' declares duplicate field '{field.Name}'.");
                continue;
            }

            if (!PartnerFieldDefinition.AllowedKinds.Contains(field.Kind))
            {
                problems.Add($"Partner contract '{owner}' field '{field.Name}' has unsupported kind '{field.Kind}'.");
            }

            if (field.Kind == "enum" && (field.Options is null || field.Options.Count == 0))
            {
                problems.Add($"Partner contract '{owner}' enum field '{field.Name}' must declare at least one option.");
            }

            if (field.Scale is { } s && (s < 0 || s > 28))
            {
                problems.Add($"Partner contract '{owner}' field '{field.Name}' scale {s} must be between 0 and 28.");
            }
        }

        return problems;
    }

    /// <summary>
    /// Exact order-preserving fixed-width ordinal sort key for any <see cref="decimal"/> value across the full
    /// ±7.9e28 range without overflow: negatives prefix <c>'0'</c> with 9's-complemented 29.28 digits, non-negatives
    /// prefix <c>'1'</c> with plain 29.28 digits.
    /// </summary>
    private static string DecimalSortKey(decimal value)
    {
        var negative = value < 0m;
        var abs = negative ? -value : value;
        var text = abs.ToString("0.0000000000000000000000000000", CultureInfo.InvariantCulture);
        var dot = text.IndexOf('.', StringComparison.Ordinal);
        var intPart = text[..dot].PadLeft(29, '0');
        var fracPart = text[(dot + 1)..];
        var digits = intPart + fracPart;
        if (!negative)
        {
            return "1" + digits;
        }

        var inverted = new char[digits.Length + 1];
        inverted[0] = '0';
        for (var i = 0; i < digits.Length; i++)
        {
            inverted[i + 1] = (char)('9' - (digits[i] - '0'));
        }

        return new string(inverted);
    }
}
