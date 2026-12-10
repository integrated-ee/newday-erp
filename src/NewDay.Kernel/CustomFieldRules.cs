using System.Collections.Concurrent;
using System.Globalization;
using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace NewDay.Kernel;

/// <summary>
/// A command's custom field slot (spec <c>docs/specs/slice-4/custom-fields.md</c>, "Model"): the
/// <see cref="CustomValues"/> member marked <see cref="CustomFieldsAttribute"/> (on the property or on the positional
/// record's constructor parameter), the entity it carries and whether it is partial.
/// </summary>
/// <param name="Property">The member.</param>
/// <param name="Entity">The entity, e.g. <c>customer</c>.</param>
/// <param name="Partial">True on a change command: no defaults, nothing demanded, null clears.</param>
public sealed record CustomFieldSlot(PropertyInfo Property, string Entity, bool Partial)
{
    private static readonly ConcurrentDictionary<Type, CustomFieldSlot?> Slots = new();

    /// <summary>The slot of a command type, or null when it has none.</summary>
    /// <param name="commandType">The command type.</param>
    public static CustomFieldSlot? Of(Type commandType)
    {
        ArgumentNullException.ThrowIfNull(commandType);
        return Slots.GetOrAdd(commandType, Find);
    }

    /// <summary>The slot's values on <paramref name="command"/>.</summary>
    /// <param name="command">A command of the slot's type.</param>
    public CustomValues? ValuesOf(Command command) => (CustomValues?)Property.GetValue(command);

    /// <summary>A copy of <paramref name="command"/> with the slot set to <paramref name="values"/> (the record's own clone, then the init setter).</summary>
    /// <param name="command">A command of the slot's type.</param>
    /// <param name="values">The values.</param>
    internal Command With(Command command, CustomValues? values)
    {
        var clone = (Command)command.GetType().GetMethod("<Clone>$", BindingFlags.Public | BindingFlags.Instance)!.Invoke(command, null)!;
        Property.SetValue(clone, values);
        return clone;
    }

    private static CustomFieldSlot? Find(Type type)
    {
        foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance).Where(p => p.PropertyType == typeof(CustomValues) && p.CanWrite))
        {
            var attribute = property.GetCustomAttribute<CustomFieldsAttribute>(inherit: false)
                ?? type.GetConstructors(BindingFlags.Public | BindingFlags.Instance)
                    .SelectMany(c => c.GetParameters())
                    .Where(p => string.Equals(p.Name, property.Name, StringComparison.Ordinal))
                    .Select(p => p.GetCustomAttribute<CustomFieldsAttribute>(inherit: false))
                    .FirstOrDefault(a => a is not null);
            if (attribute is not null)
            {
                return new CustomFieldSlot(property, attribute.Entity, attribute.Partial);
            }
        }

        return null;
    }
}

/// <summary>
/// The kernel's rules of custom fields (spec <c>docs/specs/slice-4/custom-fields.md</c>): the <c>schema.*</c> handlers
/// and the check of a slot's values, run before the handler of every command with a slot. Pure: they read only the
/// command, the field set (through the read context) and the catalog.
/// </summary>
internal sealed partial class CustomFieldRules(ModuleCatalog catalog)
{
    private static string AddCommand => ContractNameAttribute.Of(typeof(AddCustomField))!;

    // --- Values on entity commands ------------------------------------------------------------------------------------

    /// <summary>
    /// Checks a slot's values against the entity's field set in force (decision 7) and gives the values the handler
    /// stores: on a full slot the valid values plus defaults (no nulls, no empty texts); on a partial slot the changes,
    /// a null or empty text as null (it clears). Every broken value is reported, one error per field.
    /// </summary>
    internal static (CustomValues? Values, IReadOnlyList<TypedError> Errors) CheckValues(CustomFieldSet? set, CustomValues? given, bool partial)
    {
        var errors = new List<TypedError>();
        var values = CustomValues.Empty;
        foreach (var (name, value) in given ?? CustomValues.Empty)
        {
            var field = set?.Find(name);
            var path = CustomFields.Member + "." + name;
            if (field is null)
            {
                errors.Add(new TypedError(
                    CustomFieldErrorCodes.UnknownField, $"There is no custom field {name}.", path, "field-defined",
                    new SuggestedCommand(AddCommand, "A setup administrator can add the field."), Args(("name", name))));
            }
            else if (field.Removed)
            {
                errors.Add(new TypedError(CustomFieldErrorCodes.FieldRemoved, $"The custom field {name} was removed and takes no new values.", path, "field-active", args: Args(("name", name))));
            }
            else if (NoValue(field, value))
            {
                if (partial && field.Required)
                {
                    errors.Add(Required(field));
                }
                else if (partial)
                {
                    values = values.With(name, null);
                }
            }
            else if (Problem(field, value) is { } problem)
            {
                errors.Add(ValueError(field, problem.Code, problem.Rule));
            }
            else
            {
                values = values.With(name, Normalized(field, value));
            }
        }

        if (!partial)
        {
            foreach (var field in set?.Active ?? [])
            {
                if (values.ContainsKey(field.Name) || errors.Any(e => e.Field == CustomFields.Member + "." + field.Name))
                {
                    continue;
                }

                if (field.Default is { } fallback)
                {
                    values = values.With(field.Name, fallback);
                }
                else if (field.Required)
                {
                    errors.Add(Required(field));
                }
            }
        }

        return errors.Count > 0 ? (null, errors) : (values.Count > 0 ? values : given is null ? null : CustomValues.Empty, []);
    }

    /// <summary>Null, and an empty text on a text field, are no value (decisions 4 and 8).</summary>
    private static bool NoValue(CustomFieldDefinition field, JsonElement value) =>
        value.ValueKind == JsonValueKind.Null
        || (field.Type == CustomFieldType.Text && value.ValueKind == JsonValueKind.String && value.GetString()!.Length == 0);

    /// <summary>The value rule a value breaks (code and rule), or null when it is a valid value of the field (decisions 3 and 7).</summary>
    private static (string Code, string Rule)? Problem(CustomFieldDefinition field, JsonElement value)
    {
        var wrongType = (CustomFieldErrorCodes.WrongType, TypeName(field.Type));
        switch (field.Type)
        {
            case CustomFieldType.Text:
                return value.ValueKind != JsonValueKind.String ? wrongType
                    : value.GetString()!.EnumerateRunes().Count() > (field.MaxLength ?? CustomFields.MaxTextLength) ? (CustomFieldErrorCodes.TooLong, "max-length")
                    : null;
            case CustomFieldType.Number or CustomFieldType.Money:
                // Decision 13: on the raw token, never after a rounding read: kind, decimals, exactness, then range.
                if (value.ValueKind != JsonValueKind.Number || Token(value.GetRawText()) is not { } token)
                {
                    return wrongType;
                }

                if (token.Decimals > (field.Decimals ?? DefaultDecimals(field.Type) ?? 6))
                {
                    return (CustomFieldErrorCodes.TooManyDecimals, "decimals");
                }

                if (Exact(value) is not { } number)
                {
                    return wrongType;
                }

                return number < field.Min ? (CustomFieldErrorCodes.OutOfRange, "min")
                    : number > field.Max ? (CustomFieldErrorCodes.OutOfRange, "max")
                    : null;
            case CustomFieldType.Date:
                return value.ValueKind == JsonValueKind.String && IsDate(value.GetString()!) ? null : wrongType;
            case CustomFieldType.YesNo:
                return value.ValueKind is JsonValueKind.True or JsonValueKind.False ? null : wrongType;
            case CustomFieldType.Option:
                return value.ValueKind != JsonValueKind.String ? wrongType
                    : (field.Options ?? []).Any(o => string.Equals(o.Key, value.GetString(), StringComparison.Ordinal)) ? null
                    : (CustomFieldErrorCodes.UnknownOption, "options");
            default:
                return value.ValueKind == JsonValueKind.String
                    && value.GetString() is { Length: > 0 and <= CustomFields.MaxLinkLength } link
                    && !link.Contains('/', StringComparison.Ordinal)
                    ? null
                    : wrongType;
        }
    }

    /// <summary>
    /// A JSON number token's decimals (fraction digits without trailing zeros, minus the exponent: <c>1e-30</c> has 30,
    /// <c>7.50</c> 1, <c>1E2</c> 0) and significant digits; null when the exponent does not fit a number.
    /// </summary>
    private static (long Decimals, int Significant)? Token(string raw)
    {
        var e = raw.IndexOfAny(['e', 'E']);
        var mantissa = (e < 0 ? raw : raw[..e]).TrimStart('-', '+');
        long exponent = 0;
        if (e >= 0 && !long.TryParse(raw[(e + 1)..], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out exponent))
        {
            return null;
        }

        if (exponent is > 1000 or < -1000)
        {
            return exponent < 0 ? (long.MaxValue, 0) : null;
        }

        var dot = mantissa.IndexOf('.', StringComparison.Ordinal);
        var whole = dot < 0 ? mantissa : mantissa[..dot];
        var fraction = (dot < 0 ? "" : mantissa[(dot + 1)..]).TrimEnd('0');
        return (Math.Max(0, fraction.Length - exponent), (whole + fraction).TrimStart('0').Length);
    }

    /// <summary>The token's exact value; null when it has more than 28 significant digits or is out of the decimal range.</summary>
    private static decimal? Exact(JsonElement value)
    {
        var raw = value.GetRawText();
        return Token(raw) is { Significant: <= 28 }
            && decimal.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out var number)
            ? number
            : null;
    }

    /// <summary>A valid value as stored: a number as its exact decimal without an exponent (<c>1E2</c> is <c>100</c>), others as given.</summary>
    private static JsonElement Normalized(CustomFieldDefinition field, JsonElement value) =>
        field.Type is CustomFieldType.Number or CustomFieldType.Money && Exact(value) is { } number
            ? JsonSerializer.SerializeToElement(number)
            : value.Clone();

    private static bool IsDate(string text) =>
        DatePattern().IsMatch(text) && DateOnly.TryParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _);

    private static TypedError Required(CustomFieldDefinition field) =>
        new(CustomFieldErrorCodes.ValueRequired, $"{Label(field)} is required.", CustomFields.Member + "." + field.Name, "required", args: Args(("name", Label(field))));

    private static TypedError ValueError(CustomFieldDefinition field, string code, string rule)
    {
        var label = Label(field);
        var message = code switch
        {
            CustomFieldErrorCodes.WrongType => $"The value of {label} is not a valid {rule}.",
            CustomFieldErrorCodes.OutOfRange => rule == "min"
                ? string.Create(CultureInfo.InvariantCulture, $"The value of {label} is below its minimum {field.Min}.")
                : string.Create(CultureInfo.InvariantCulture, $"The value of {label} is above its maximum {field.Max}."),
            CustomFieldErrorCodes.TooLong => string.Create(CultureInfo.InvariantCulture, $"The value of {label} is longer than {field.MaxLength ?? CustomFields.MaxTextLength} characters."),
            CustomFieldErrorCodes.TooManyDecimals => string.Create(CultureInfo.InvariantCulture, $"The value of {label} has more than {field.Decimals} decimals."),
            _ => $"The value of {label} is not one of its options.",
        };
        return new TypedError(code, message, CustomFields.Member + "." + field.Name, rule, args: Args(("name", label), ("type", TypeName(field.Type))));
    }

    private static string Label(CustomFieldDefinition field) => field.Labels.TryGetValue("en", out var en) ? en : field.Name;

    /// <summary>The type's contract name, also the rule of a wrong-type error: <c>text</c>, <c>number</c>, ..., <c>yes-no</c>.</summary>
    private static string TypeName(CustomFieldType type) => type switch
    {
        CustomFieldType.YesNo => "yes-no",
        _ => type.ToString().ToLowerInvariant(),
    };

    private static int? DefaultDecimals(CustomFieldType type) => type switch
    {
        CustomFieldType.Number => 6,
        CustomFieldType.Money => 2,
        _ => null,
    };

    private static Dictionary<string, string> Args(params (string Key, string Value)[] args) =>
        args.ToDictionary(a => a.Key, a => a.Value, StringComparer.Ordinal);

    // --- schema.* commands -----------------------------------------------------------------------------------------

    public Decision Add(AddCustomField c, IReadContext reads)
    {
        if (NotAPerson(reads) is { } refusal)
        {
            return refusal;
        }

        if (UnknownEntity(c.Entity) is { } unknown)
        {
            return Decision.Refuse(unknown);
        }

        var errors = new List<TypedError>();
        if (c.Name is null || !NamePattern().IsMatch(c.Name))
        {
            errors.Add(new TypedError(
                CustomFieldErrorCodes.InvalidName,
                "A field name has lowercase letters, digits and '_', starts with a letter and has at most 40 characters.",
                "name",
                "name-format"));
        }

        var labels = CheckLabels(c.Labels, "labels", CustomFieldErrorCodes.LabelRequired, errors);
        CheckRulesForType(c.Type, c.Min is not null, c.Max is not null, c.MaxLength is not null, c.Decimals is not null, c.Options is not null, c.LinkTo is not null, errors);
        if (c.Type == CustomFieldType.Text && c.MaxLength is < 1 or > CustomFields.MaxTextLength)
        {
            errors.Add(Range("maxLength", "The max length is 1 to 2000 characters."));
        }

        CheckNumberRules(c.Type, c.Min, c.Max, c.Decimals, errors);
        var options = c.Type == CustomFieldType.Option ? CheckOptions(c.Options, errors) : null;
        if (c.Type == CustomFieldType.Link && (c.LinkTo is null || !LinkTargets.Contains(c.LinkTo)))
        {
            errors.Add(new TypedError(
                CustomFieldErrorCodes.LinkTargetUnknown,
                c.LinkTo is null ? "A link field needs an entity to link to." : $"'{c.LinkTo}' is not an entity a link can point to.",
                "linkTo",
                "link-target-record"));
        }

        var placement = c.Placement ?? new CustomFieldPlacement();
        CheckPlacement(placement, errors);

        var record = CustomFields.Record(reads.Context.Company, c.Entity);
        var set = reads.Get<CustomFieldSet>(record);
        if (c.Name is not null && set?.Find(c.Name) is { } existing)
        {
            errors.Add(new TypedError(
                CustomFieldErrorCodes.FieldExists,
                existing.Removed ? $"The field {c.Name} was removed; its name stays reserved." : $"The entity already has a field {c.Name}.",
                "name",
                existing.Removed ? "name-reserved" : "name-unique",
                args: Args(("name", c.Name))));
        }
        else if (set is not null && set.Fields.Count >= CustomFields.MaxFieldsPerEntity)
        {
            errors.Add(new TypedError(
                CustomFieldErrorCodes.TooManyFields,
                string.Create(CultureInfo.InvariantCulture, $"{c.Entity} has {set.Fields.Count} custom fields, removed ones included; it may have {CustomFields.MaxFieldsPerEntity}."),
                "name",
                "fields-per-entity"));
        }

        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        var definition = new CustomFieldDefinition(
            c.Name!,
            labels,
            c.Type,
            c.Required,
            c.Min,
            c.Max,
            c.Type == CustomFieldType.Text ? c.MaxLength : null,
            c.Decimals ?? DefaultDecimals(c.Type),
            options,
            c.Type == CustomFieldType.Link ? c.LinkTo : null,
            null,
            placement);
        if (DefaultOf(c.Default, definition) is { } fallback)
        {
            if (Problem(definition, fallback) is { } problem)
            {
                return Decision.Refuse(InvalidDefault(problem.Rule));
            }

            definition = definition with { Default = Normalized(definition, fallback) };
        }

        var added = new CustomFieldSet(c.Entity, [.. set?.Fields ?? [], definition], (set?.Version ?? 0) + 1);
        return TooLarge(added) is { } tooLarge ? Decision.Refuse(tooLarge) : Decision.Save(record, added);
    }

    public Decision Update(UpdateCustomField c, IReadContext reads)
    {
        if (NotAPerson(reads) is { } refusal)
        {
            return refusal;
        }

        if (UnknownEntity(c.Entity) is { } unknown)
        {
            return Decision.Refuse(unknown);
        }

        var record = CustomFields.Record(reads.Context.Company, c.Entity);
        var set = reads.Get<CustomFieldSet>(record);
        if (set?.Find(c.Name ?? "") is not { Removed: false } field)
        {
            return Decision.Refuse(NotFound(c.Name));
        }

        var errors = new List<TypedError>();
        var labels = c.Labels is null ? field.Labels : CheckLabels(c.Labels, "labels", CustomFieldErrorCodes.LabelRequired, errors);
        CheckRulesForType(
            field.Type,
            c.Min is { Value: not null },
            c.Max is { Value: not null },
            c.MaxLength is { Value: not null },
            c.Decimals is not null,
            c.Options is not null,
            linkTo: false,
            errors);
        if (field.Type == CustomFieldType.Text && c.MaxLength is { Value: < 1 or > CustomFields.MaxTextLength })
        {
            errors.Add(Range("maxLength", "The max length is 1 to 2000 characters."));
        }

        var number = field.Type is CustomFieldType.Number or CustomFieldType.Money;
        var min = number && c.Min is { } givenMin ? givenMin.Value : field.Min;
        var max = number && c.Max is { } givenMax ? givenMax.Value : field.Max;
        var decimals = number ? c.Decimals ?? field.Decimals : field.Decimals;
        if (number)
        {
            CheckNumberRules(field.Type, min, max, c.Decimals, errors);
        }

        var options = field.Options;
        if (field.Type == CustomFieldType.Option && c.Options is not null)
        {
            var given = CheckOptions(c.Options, errors);
            if (given is not null)
            {
                var missing = (field.Options ?? []).Any(o => !given.Any(g => string.Equals(g.Key, o.Key, StringComparison.Ordinal)));
                if (missing)
                {
                    errors.Add(new TypedError(
                        CustomFieldErrorCodes.OptionRemoved,
                        "An option cannot be removed: stored values use it. Give every existing option again; new ones may be added.",
                        "options",
                        "options-kept"));
                }
                else
                {
                    // Existing options keep their order (relabelled as given); new ones follow in the order given.
                    options =
                    [
                        .. (field.Options ?? []).Select(o => given.First(g => string.Equals(g.Key, o.Key, StringComparison.Ordinal))),
                        .. given.Where(g => !(field.Options ?? []).Any(o => string.Equals(o.Key, g.Key, StringComparison.Ordinal))),
                    ];
                }
            }
        }

        var placement = c.Placement ?? field.Placement;
        if (c.Placement is not null)
        {
            CheckPlacement(placement, errors);
        }

        var newDefault = DefaultOf(c.Default, field);
        if (newDefault is not null && c.ClearDefault)
        {
            errors.Add(new TypedError(
                CustomFieldErrorCodes.InvalidDefault,
                "Give a new default or remove the default, not both.",
                "clearDefault",
                "default-or-clear"));
        }

        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        var next = field with
        {
            Labels = labels,
            Required = c.Required ?? field.Required,
            Min = min,
            Max = max,
            MaxLength = field.Type == CustomFieldType.Text && c.MaxLength is { } givenLength ? givenLength.Value : field.MaxLength,
            Decimals = decimals,
            Options = options,
            Default = c.ClearDefault ? null : newDefault ?? field.Default,
            Placement = placement,
        };

        // The default the field ends with must be a value the field takes under the rules it ends with (decision 5).
        if (next.Default is { } fallback && Problem(next, fallback) is { } problem)
        {
            return Decision.Refuse(InvalidDefault(problem.Rule));
        }

        next = next.Default is { } kept ? next with { Default = Normalized(next, kept) } : next;
        if (string.Equals(KernelJson.Canonical(next), KernelJson.Canonical(field), StringComparison.Ordinal))
        {
            return Decision.None;
        }

        var changed = set with
        {
            Fields = [.. set.Fields.Select(f => ReferenceEquals(f, field) ? next : f)],
            Version = set.Version + 1,
        };
        return TooLarge(changed) is { } tooLarge ? Decision.Refuse(tooLarge) : Decision.Save(record, changed);
    }

    public Decision Remove(RemoveCustomField c, IReadContext reads)
    {
        if (NotAPerson(reads) is { } refusal)
        {
            return refusal;
        }

        if (UnknownEntity(c.Entity) is { } unknown)
        {
            return Decision.Refuse(unknown);
        }

        var record = CustomFields.Record(reads.Context.Company, c.Entity);
        var set = reads.Get<CustomFieldSet>(record);
        if (set?.Find(c.Name ?? "") is not { Removed: false } field)
        {
            return Decision.Refuse(NotFound(c.Name));
        }

        // Hidden and closed to new values; every stored value stays (decision 9).
        return Decision.Save(record, set with
        {
            Fields = [.. set.Fields.Select(f => ReferenceEquals(f, field) ? f with { Removed = true } : f)],
            Version = set.Version + 1,
        });
    }

    /// <summary>The refusal of <c>record.restore-version</c> on a field set: an old version would bypass the schema commands' checks.</summary>
    public static Decision RefuseRestore() => Decision.Refuse(new TypedError(
        KernelErrorCodes.ReservedStream,
        "A custom field set cannot be set back to an earlier version; change the field with schema.update-field.",
        "record",
        "kernel-streams-by-kernel-commands"));

    /// <summary>The entities with a custom field slot in an installed module.</summary>
    private IReadOnlySet<string> Entities => catalog.CustomFieldEntities;

    /// <summary>The entities a link can point to: those with a record read.</summary>
    private HashSet<string> LinkTargets => catalog.RecordReads.Select(r => r.Entity).ToHashSet(StringComparer.Ordinal);

    private static Decision? NotAPerson(IReadContext reads) =>
        reads.Context.Actor.Kind == ActorKind.Person
            ? null
            : Decision.Refuse(new TypedError(
                CustomFieldErrorCodes.NeedsPerson,
                "Only a person can change custom fields; an agent, a plugin or the system cannot.",
                rule: "person-required"));

    private TypedError? UnknownEntity(string? entity) =>
        entity is not null && Entities.Contains(entity)
            ? null
            : new TypedError(
                CustomFieldErrorCodes.UnknownEntity,
                $"Custom fields cannot be added to '{entity}'; they can be added to {string.Join(", ", Entities.Order(StringComparer.Ordinal))}.",
                "entity",
                "entity-has-slot",
                args: Args(("entity", entity ?? "")));

    /// <summary>The refusal of a field set larger than <see cref="CustomFields.MaxFieldSetBytes"/> as the kernel stores it (decision 2); null when it fits.</summary>
    private static TypedError? TooLarge(CustomFieldSet set)
    {
        var bytes = System.Text.Encoding.UTF8.GetByteCount(KernelJson.Serialize(set));
        return bytes <= CustomFields.MaxFieldSetBytes
            ? null
            : new TypedError(
                CustomFieldErrorCodes.FieldSetTooLarge,
                string.Create(CultureInfo.InvariantCulture, $"The {set.Entity} custom fields would take {bytes} bytes; they may take {CustomFields.MaxFieldSetBytes}. Use fewer options or shorter labels."),
                "name",
                "field-set-size");
    }

    private static TypedError NotFound(string? name) => new(
        CustomFieldErrorCodes.FieldNotFound, $"There is no field {name}.", "name", "field-exists", args: Args(("name", name ?? "")));

    private static TypedError Range(string field, string message) => new(CustomFieldErrorCodes.InvalidRange, message, field, "rule-range");

    private static TypedError InvalidDefault(string rule) => new(
        CustomFieldErrorCodes.InvalidDefault, $"The default value is not valid for this field ({rule}).", "default", rule);

    /// <summary>A default as stored: null for none (JSON null, or an empty text on a text field).</summary>
    private static JsonElement? DefaultOf(JsonElement? given, CustomFieldDefinition field) =>
        given is { } value && value.ValueKind != JsonValueKind.Undefined && !NoValue(field, value) ? value : null;

    /// <summary>Checks a label map (decision 2) and returns it as stored: ordered by length, then ordinally.</summary>
    private static Dictionary<string, string> CheckLabels(IReadOnlyDictionary<string, string>? labels, string at, string missingEnglish, List<TypedError> errors)
    {
        labels ??= new Dictionary<string, string>(StringComparer.Ordinal);
        if (labels.Count > CustomFields.MaxLabelLanguages)
        {
            errors.Add(new TypedError(
                CustomFieldErrorCodes.TooManyLabels,
                string.Create(CultureInfo.InvariantCulture, $"Labels can be given in at most {CustomFields.MaxLabelLanguages} languages."),
                at,
                "max-languages"));
            return Ordered(labels);
        }

        if (!labels.TryGetValue("en", out var english) || string.IsNullOrWhiteSpace(english))
        {
            errors.Add(new TypedError(missingEnglish, "The field needs an English label.", at + ".en", "label-en-required"));
        }

        foreach (var (language, text) in labels.OrderBy(l => l.Key, StringComparer.Ordinal))
        {
            var blankEnglish = language == "en" && string.IsNullOrWhiteSpace(text);
            if (!blankEnglish && (!LanguagePattern().IsMatch(language) || string.IsNullOrWhiteSpace(text) || text.Length > CustomFields.MaxLabelLength))
            {
                errors.Add(new TypedError(
                    CustomFieldErrorCodes.InvalidLabel,
                    "A label needs a lowercase ISO 639 language code and a text of 1 to 100 characters.",
                    at + "." + language,
                    "label-valid"));
            }
        }

        return Ordered(labels);
    }

    /// <summary>Labels as stored: ordered by language length, then ordinally (as PostgreSQL <c>jsonb</c> orders keys).</summary>
    private static Dictionary<string, string> Ordered(IReadOnlyDictionary<string, string> labels) =>
        labels.OrderBy(l => l.Key.Length).ThenBy(l => l.Key, StringComparer.Ordinal).ToDictionary(l => l.Key, l => l.Value, StringComparer.Ordinal);

    /// <summary>Refuses each rule given that the type does not have (decision 3), on the rule's member.</summary>
    private static void CheckRulesForType(CustomFieldType type, bool min, bool max, bool maxLength, bool decimals, bool options, bool linkTo, List<TypedError> errors)
    {
        var number = type is CustomFieldType.Number or CustomFieldType.Money;
        foreach (var (member, given, allowed) in new[]
        {
            ("min", min, number), ("max", max, number), ("maxLength", maxLength, type == CustomFieldType.Text),
            ("decimals", decimals, number), ("options", options, type == CustomFieldType.Option), ("linkTo", linkTo, type == CustomFieldType.Link),
        })
        {
            if (given && !allowed)
            {
                errors.Add(new TypedError(
                    CustomFieldErrorCodes.RuleNotForType,
                    $"A {TypeName(type)} field has no {member} rule.",
                    member,
                    "rule-for-type",
                    args: Args(("type", TypeName(type)))));
            }
        }
    }

    private static void CheckNumberRules(CustomFieldType type, decimal? min, decimal? max, int? decimals, List<TypedError> errors)
    {
        if (type is not (CustomFieldType.Number or CustomFieldType.Money))
        {
            return;
        }

        if (min > max)
        {
            errors.Add(Range("min", "The minimum is above the maximum."));
        }

        if (decimals is < 0 or > 6)
        {
            errors.Add(Range("decimals", "Decimals are 0 to 6."));
        }
    }

    private static void CheckPlacement(CustomFieldPlacement placement, List<TypedError> errors)
    {
        if (placement.Order is < 0 or > 9999)
        {
            errors.Add(Range("placement.order", "The order is 0 to 9999."));
        }

        if (!Enum.IsDefined(placement.Group))
        {
            errors.Add(Range("placement.group", "The group is main or more."));
        }
    }

    /// <summary>Checks an option list (decision 3); returns it as stored, or null when it has no options.</summary>
    private static List<CustomFieldOption>? CheckOptions(IReadOnlyList<CustomFieldOption>? options, List<TypedError> errors)
    {
        if (options is null || options.Count == 0)
        {
            errors.Add(new TypedError(CustomFieldErrorCodes.OptionsRequired, "An option list needs at least one option.", "options", "options-required"));
            return null;
        }

        if (options.Count > CustomFields.MaxOptions)
        {
            errors.Add(new TypedError(
                CustomFieldErrorCodes.TooManyOptions,
                string.Create(CultureInfo.InvariantCulture, $"A field can have at most {CustomFields.MaxOptions} options; {options.Count} were given."),
                "options",
                "max-options"));
            return null;
        }

        var keys = new HashSet<string>(StringComparer.Ordinal);
        var stored = new List<CustomFieldOption>();
        for (var i = 0; i < options.Count; i++)
        {
            var at = string.Create(CultureInfo.InvariantCulture, $"options[{i}]");
            var option = options[i];
            if (option?.Key is not { } key || !OptionKeyPattern().IsMatch(key) || !keys.Add(key))
            {
                errors.Add(new TypedError(
                    CustomFieldErrorCodes.InvalidOption,
                    "An option key has lowercase letters, digits, '-' and '_', starts with a letter or digit, has at most 40 characters and is used once.",
                    at + ".key",
                    "option-key"));
            }

            stored.Add(new CustomFieldOption(option?.Key ?? "", CheckLabels(option?.Labels, at + ".labels", CustomFieldErrorCodes.InvalidOption, errors)));
        }

        return stored;
    }

    [GeneratedRegex(@"^[a-z][a-z0-9_]{0,39}\z", RegexOptions.CultureInvariant)]
    private static partial Regex NamePattern();

    [GeneratedRegex(@"^[a-z0-9][a-z0-9_-]{0,39}\z", RegexOptions.CultureInvariant)]
    private static partial Regex OptionKeyPattern();

    [GeneratedRegex(@"^[a-z]{2,3}\z", RegexOptions.CultureInvariant)]
    private static partial Regex LanguagePattern();

    [GeneratedRegex(@"^[0-9]{4}-[0-9]{2}-[0-9]{2}\z", RegexOptions.CultureInvariant)]
    private static partial Regex DatePattern();
}
