using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using NewDay.Kernel;

namespace NewDay.Modules.Finance;

/// <summary>
/// Dimension sets: the full set of dimension values on a journal line, referenced by one id. The id
/// is derived from the values themselves (a hash of the canonical form), so a pure handler can
/// compute it without a counter, and the same values always give the same id in every company and
/// on every replay. Set id 0 means "no dimensions".
/// </summary>
public static class DimensionSets
{
    /// <summary>
    /// The id of the set made of <paramref name="values"/>: 0 for none, otherwise a positive number
    /// that does not depend on the order of the values.
    /// </summary>
    /// <param name="values">The values; a dimension may appear only once.</param>
    /// <exception cref="ArgumentException">A dimension appears twice.</exception>
    public static long IdOf(IEnumerable<DimensionValueRef> values)
    {
        ArgumentNullException.ThrowIfNull(values);
        var ordered = Canonical(values.ToArray());
        if (ordered.Length == 0)
        {
            return 0;
        }

        var text = string.Join('\n', ordered.Select(v => v.Dimension + "=" + v.Value));
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(text));
        var id = BinaryPrimitives.ReadInt64BigEndian(hash) & long.MaxValue;
        return id == 0 ? 1 : id;
    }

    /// <summary>
    /// Resolves the dimension values of a document line into line <see cref="Dimensions"/>: checks
    /// that each dimension and value exists, fills the global slots from the company's global
    /// dimension setup, computes the set id, and returns the registration event when the set has not
    /// been used before. Pure; reads through <paramref name="reads"/>. Errors point at
    /// <c>{field}[{index}]</c>. A handler that resolves several lines to the same new set should add
    /// its registration once.
    /// </summary>
    /// <param name="company">The company.</param>
    /// <param name="values">The values on the line; may be empty.</param>
    /// <param name="field">JSON path of the values in the command (e.g. <c>lines[0].dimensions</c>), used on errors.</param>
    /// <param name="reads">The read context.</param>
    public static DimensionResolution Resolve(CompanyId company, IReadOnlyList<DimensionValueRef> values, string field, IReadContext reads)
    {
        ArgumentNullException.ThrowIfNull(values);
        ArgumentNullException.ThrowIfNull(reads);
        var errors = new List<TypedError>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        for (var i = 0; i < values.Count; i++)
        {
            var value = values[i];
            var path = FormattableString.Invariant($"{field}[{i}]");
            if (value is null || !DimensionHandlers.DimensionExists(company, value.Dimension, reads))
            {
                errors.Add(DimensionHandlers.DimensionNotFound(value?.Dimension, path));
            }
            else if (!seen.Add(value.Dimension))
            {
                errors.Add(new TypedError(FinanceErrors.DimensionSetDuplicateDimension, $"Dimension {value.Dimension} is given twice.", path, "dimension-once-per-set"));
            }
            else if (!DimensionHandlers.ValueExists(company, value.Dimension, value.Value, reads))
            {
                errors.Add(new TypedError(
                    FinanceErrors.DimensionValueNotFound,
                    $"Dimension {value.Dimension} has no value '{value.Value}'.",
                    path,
                    "dimension-value-exists",
                    new SuggestedCommand(Rules.Name<CreateDimensionValue>(), "Create the dimension value first.")));
            }
        }

        if (errors.Count > 0)
        {
            return new DimensionResolution(null, null, errors);
        }

        if (values.Count == 0)
        {
            return new DimensionResolution(Dimensions.None, null, []);
        }

        var ordered = Canonical(values);
        var byDimension = ordered.ToDictionary(v => v.Dimension, v => v.Value, StringComparer.Ordinal);
        var slots = reads.Use<GlobalDimensionsState, GlobalDimensionsState?>(FinanceStreams.GlobalDimensions(company), s => s);
        string? Slot(string? dimension) => dimension is not null && byDimension.TryGetValue(dimension, out var v) ? v : null;

        var id = IdOf(ordered);
        var stream = FinanceStreams.DimensionSet(company, id);
        var registered = reads.Get<DimensionSetState>(stream);
        if (registered is not null && !registered.Values.SequenceEqual(ordered))
        {
            return new DimensionResolution(null, null, [new TypedError(
                FinanceErrors.DimensionSetCollision,
                FormattableString.Invariant($"Dimension set id {id} is already used by other values."),
                field,
                "dimension-set-id-unique")]);
        }

        var dimensions = new Dimensions(Slot(slots?.Global1), Slot(slots?.Global2), Slot(slots?.Global3), Slot(slots?.Global4), id);
        var registration = registered is null ? new EmittedEvent(stream, new DimensionSetRegistered(id, ordered)) : null;
        return new DimensionResolution(dimensions, registration, []);
    }

    private static DimensionValueRef[] Canonical(IReadOnlyList<DimensionValueRef> values)
    {
        if (values.Any(v => v is null))
        {
            throw new ArgumentException("Dimension values must not be null.", nameof(values));
        }

        if (values.Select(v => v.Dimension).Distinct(StringComparer.Ordinal).Count() != values.Count)
        {
            throw new ArgumentException("A dimension may appear only once in a dimension set.", nameof(values));
        }

        return values.OrderBy(v => v.Dimension, StringComparer.Ordinal).ToArray();
    }
}
