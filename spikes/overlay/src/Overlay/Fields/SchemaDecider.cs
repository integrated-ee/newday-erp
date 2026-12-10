using System.Text.RegularExpressions;
using Overlay.Contracts;

namespace Overlay.Fields;

/// <summary>The outcome of a schema command: the new field version, or why it was refused.</summary>
public sealed record SchemaDecision(FieldDefinition? Definition, IReadOnlyList<CommandError> Errors)
{
    public bool Accepted => Definition is not null;
    internal static SchemaDecision Refused(CommandError error) => new(null, [error]);
}

/// <summary>
/// Pure handlers for the schema.* commands: current definitions in, the next field version or
/// typed errors out. No I/O, no clock.
/// </summary>
public static partial class SchemaDecider
{
    public const int MaxFieldsPerEntity = 100;

    // \z, not $: .NET's $ also matches before a final newline.
    [GeneratedRegex(@"^[a-z][a-z0-9_]{0,39}\z", RegexOptions.CultureInvariant)]
    private static partial Regex NameRule();

    [GeneratedRegex(@"^[a-z0-9][a-z0-9_-]{0,39}\z", RegexOptions.CultureInvariant)]
    private static partial Regex OptionKeyRule();

    /// <param name="latest">The latest version of every field of the tenant, hidden ones included.</param>
    /// <param name="nextSchemaVersion">The tenant schema version this change will produce.</param>
    public static SchemaDecision Decide(object command, IReadOnlyCollection<FieldDefinition> latest, long nextSchemaVersion) =>
        command switch
        {
            AddField c => Add(c, latest, nextSchemaVersion),
            ChangeField c => Change(c, latest, nextSchemaVersion),
            RemoveField c => SetHidden(c.Entity, c.Name, hidden: true, latest, nextSchemaVersion),
            RestoreField c => SetHidden(c.Entity, c.Name, hidden: false, latest, nextSchemaVersion),
            _ => throw new ArgumentException($"Not a schema command: {command.GetType().Name}", nameof(command)),
        };

    private static SchemaDecision Add(AddField c, IReadOnlyCollection<FieldDefinition> latest, long next)
    {
        if (!Entities.All.Contains(c.Entity))
            return SchemaDecision.Refused(new("schema.unknown-entity", "entity", "one of: " + string.Join(", ", Entities.All)));
        if (!NameRule().IsMatch(c.Name))
            return SchemaDecision.Refused(new("schema.invalid-name", "name", "lower-case letters, digits and _; starts with a letter; at most 40"));

        var existing = Find(latest, c.Entity, c.Name);
        if (existing is not null)
        {
            // Names are reserved for ever, so old values are never read under a new meaning.
            return existing.Hidden
                ? SchemaDecision.Refused(new("schema.field-name-reserved", "name", "a removed field keeps its name", "schema.restore-field"))
                : SchemaDecision.Refused(new("schema.field-exists", "name", "field already exists", "schema.change-field"));
        }
        if (latest.Count(d => d.Entity == c.Entity) >= MaxFieldsPerEntity)
            return SchemaDecision.Refused(new("schema.too-many-fields", "entity", $"at most {MaxFieldsPerEntity} fields per entity"));

        var def = new FieldDefinition(
            c.Entity, c.Name, Version: 1, c.Labels, c.Type,
            c.Constraints ?? new FieldConstraints(), c.Default?.DeepClone(),
            c.Placement ?? new Placement("custom", 100),
            c.Options ?? [], c.LinkTo, c.Filterable, Hidden: false, next);
        var errors = CheckDefinition(def, previous: null);
        CheckPatternBudget(def, latest, errors);
        return errors.Count == 0 ? new SchemaDecision(def, []) : new SchemaDecision(null, errors);
    }

    private static SchemaDecision Change(ChangeField c, IReadOnlyCollection<FieldDefinition> latest, long next)
    {
        var existing = Find(latest, c.Entity, c.Name);
        if (existing is null)
            return SchemaDecision.Refused(new("schema.unknown-field", "name", "no such field", "schema.add-field"));
        if (existing.Hidden)
            return SchemaDecision.Refused(new("schema.field-hidden", "name", "field has been removed", "schema.restore-field"));

        var def = existing with
        {
            Version = existing.Version + 1,
            Labels = c.Labels ?? existing.Labels,
            Constraints = c.Constraints ?? existing.Constraints,
            Default = c.Default?.DeepClone() ?? existing.Default,
            Placement = c.Placement ?? existing.Placement,
            Options = c.Options ?? existing.Options,
            Filterable = c.Filterable ?? existing.Filterable,
            SchemaVersion = next,
        };
        var errors = CheckDefinition(def, existing);
        CheckPatternBudget(def, latest, errors);
        return errors.Count == 0 ? new SchemaDecision(def, []) : new SchemaDecision(null, errors);
    }

    private static SchemaDecision SetHidden(string entity, string name, bool hidden, IReadOnlyCollection<FieldDefinition> latest, long next)
    {
        var existing = Find(latest, entity, name);
        if (existing is null)
            return SchemaDecision.Refused(new("schema.unknown-field", "name", "no such field", "schema.add-field"));
        if (existing.Hidden == hidden)
            return SchemaDecision.Refused(new(hidden ? "schema.field-hidden" : "schema.field-not-hidden", "name",
                hidden ? "field is already removed" : "field is not removed"));
        var def = existing with { Version = existing.Version + 1, Hidden = hidden, SchemaVersion = next };
        // Restoring brings a pattern back into use: hide, add, restore must not get past the budget.
        var errors = new List<CommandError>();
        if (!hidden) CheckPatternBudget(def, latest, errors);
        return errors.Count == 0 ? new SchemaDecision(def, []) : new SchemaDecision(null, errors);
    }

    private static FieldDefinition? Find(IReadOnlyCollection<FieldDefinition> latest, string entity, string name) =>
        latest.FirstOrDefault(d => d.Entity == entity && d.Name == name);

    /// <summary>Distinct text patterns a tenant may use: each compiled pattern costs ~90 KiB of kernel memory.</summary>
    public const int MaxPatternsPerTenant = 10;

    private static void CheckPatternBudget(FieldDefinition d, IReadOnlyCollection<FieldDefinition> latest, List<CommandError> errors)
    {
        if (d.Constraints.Pattern is not { } pattern) return;
        var others = latest.Where(f => !f.Hidden && !(f.Entity == d.Entity && f.Name == d.Name))
            .Select(f => f.Constraints.Pattern).OfType<string>();
        if (others.Append(pattern).Distinct(StringComparer.Ordinal).Count() > MaxPatternsPerTenant)
            errors.Add(new("schema.too-many-patterns", "constraints.pattern", $"at most {MaxPatternsPerTenant} distinct patterns per tenant"));
    }

    private static List<CommandError> CheckDefinition(FieldDefinition d, FieldDefinition? previous)
    {
        var errors = new List<CommandError>();
        void Refuse(string code, string field, string rule, string? next = null) => errors.Add(new(code, field, rule, next));

        if (string.IsNullOrWhiteSpace(d.Labels.Et) || string.IsNullOrWhiteSpace(d.Labels.En))
            Refuse("schema.label-required", "labels", "both Estonian and English labels");

        var c = d.Constraints;
        var isText = d.Type == FieldType.Text;
        var isNumeric = d.Type is FieldType.Number or FieldType.Money;
        if (!isText && (c.MaxLength is not null || c.Pattern is not null))
            Refuse("schema.constraint-not-applicable", "constraints", "maxLength and pattern apply to text only");
        if (!isNumeric && (c.Min is not null || c.Max is not null))
            Refuse("schema.constraint-not-applicable", "constraints", "min and max apply to number and money only");
        if (d.Type != FieldType.Number && c.Scale is not null)
            Refuse("schema.constraint-not-applicable", "constraints.scale", "scale applies to number only (money uses currency precision)");
        if (c.MaxLength is { } ml && (ml < 1 || ml > CompiledField.MaxTextMaxLength))
            Refuse("schema.invalid-constraint", "constraints.maxLength", $"between 1 and {CompiledField.MaxTextMaxLength}");
        if (c.Scale is { } sc && (sc < 0 || sc > CompiledField.DefaultNumberScale))
            Refuse("schema.invalid-constraint", "constraints.scale", $"between 0 and {CompiledField.DefaultNumberScale}");
        if (c.Min is { } mn && c.Max is { } mx && mn > mx)
            Refuse("schema.invalid-constraint", "constraints.min", "min must not exceed max");
        if ((c.Min is { } a && Math.Abs(a) > CompiledField.NumberLimit) || (c.Max is { } b && Math.Abs(b) > CompiledField.NumberLimit))
            Refuse("schema.invalid-constraint", "constraints", $"bounds within ±{CompiledField.NumberLimit}");
        if (c.Pattern is not null)
        {
            if (!SafePattern.TryTranslate(c.Pattern, out _, out var why))
            {
                Refuse("schema.invalid-pattern", "constraints.pattern", why);
            }
            else
            {
                try { _ = CompiledField.CreatePattern(c.Pattern); }
                catch (Exception e) when (e is ArgumentException or NotSupportedException)
                {
                    Refuse("schema.invalid-pattern", "constraints.pattern", "a valid regular expression without backreferences");
                }
            }
        }

        if (d.Type == FieldType.Option)
        {
            if (d.Options.Count == 0) Refuse("schema.options-required", "options", "an option list needs at least one option");
            if (d.Options.Select(o => o.Key).Distinct(StringComparer.Ordinal).Count() != d.Options.Count)
                Refuse("schema.duplicate-option", "options", "option keys are unique");
            foreach (var o in d.Options.Where(o => !OptionKeyRule().IsMatch(o.Key)))
                Refuse("schema.invalid-option-key", "options", $"'{o.Key}': lower-case letters, digits, _ and -");
            if (previous is not null)
            {
                var removed = previous.Options.Select(o => o.Key).Except(d.Options.Select(o => o.Key), StringComparer.Ordinal).ToList();
                if (removed.Count > 0)
                    Refuse("schema.option-removed", "options", "options can be added, not removed: " + string.Join(", ", removed));
            }
        }
        else if (d.Options.Count > 0)
        {
            Refuse("schema.options-not-allowed", "options", "options apply to option lists only");
        }

        if (d.Type == FieldType.Link)
        {
            if (d.LinkTo is null || !Entities.All.Contains(d.LinkTo))
                Refuse("schema.unknown-link-target", "linkTo", "one of: " + string.Join(", ", Entities.All));
        }
        else if (d.LinkTo is not null)
        {
            Refuse("schema.link-not-allowed", "linkTo", "linkTo applies to links only");
        }

        if (errors.Count == 0 && d.Default is not null)
        {
            if (d.Type == FieldType.Link)
                Refuse("schema.invalid-default", "default", "a link has no default");
            else if (new CompiledField(d).Check(d.Default) is { } e)
                Refuse("schema.invalid-default", "default", e.Rule);
        }
        return errors;
    }

    /// <summary>The latest version of every field, from a full version history.</summary>
    public static IReadOnlyCollection<FieldDefinition> Latest(IEnumerable<FieldDefinition> history) =>
        history.GroupBy(d => (d.Entity, d.Name)).Select(g => g.MaxBy(d => d.Version)!).ToList();
}
