using System.Globalization;

namespace NewDay.Modules.Manufacturing;

/// <summary>
/// What a reversed output leaves on its order (docs/specs/manufacturing.md, "Reversal difference", #910). The units a
/// reversal takes need not be the ones that were output, so they may cost more or less than the output was posted at. That
/// difference is never part of the cost the order's outputs share: shared out again, it went round without end when the
/// units came from another output. The costing worker, the cycle settlement and the reads all ask here which cost lines
/// are kept out of the pool.
/// </summary>
internal static class OutputReversals
{
    /// <summary>The key of a line of the cost stream: <c>{version}:{line}</c> of its production movement row.</summary>
    /// <param name="version">The movement row's version.</param>
    /// <param name="line">The posted line.</param>
    /// <returns>The key.</returns>
    public static string Key(long version, int line) => string.Create(CultureInfo.InvariantCulture, $"{version}:{line}");

    /// <summary>The key of an output line.</summary>
    /// <param name="output">The output.</param>
    /// <returns>The key.</returns>
    public static string Key(ProductionOutputCost output) => Key(output.Version, output.Line);

    /// <summary>
    /// True for an output whose reversal leaves a reversal difference: an actual-cost output. A standard output has none (its
    /// stock takes no notices), and the reversal of a cycle output keeps the rules of the cycle settlement (M3b).
    /// </summary>
    /// <param name="output">The output.</param>
    /// <returns>Whether its reversal leaves a difference.</returns>
    public static bool HasDifference(ProductionOutputCost output) => !output.Cycle && output.StandardCredit is null;

    /// <summary>
    /// What the units taken by the output reversals cost now, by the key of the reversed output: only the outputs that leave a
    /// difference. Their cost lines (<see cref="ProductionCostLine.Reverses"/> is a key here) and their posted values are
    /// not in the order's pool.
    /// </summary>
    /// <param name="lines">The order's cost lines, linked (<see cref="Link"/>).</param>
    /// <param name="outputs">The order's outputs.</param>
    /// <returns>The current cost per reversed output.</returns>
    public static Dictionary<string, decimal> Taken(IReadOnlyList<ProductionCostLine> lines, IEnumerable<ProductionOutputCost> outputs)
    {
        var taken = new Dictionary<string, decimal>(StringComparer.Ordinal);
        if (!lines.Any(l => l.Reverses is not null))
        {
            return taken;
        }

        var reversed = outputs.Where(o => o.Frozen && HasDifference(o)).Select(Key).ToHashSet(StringComparer.Ordinal);
        foreach (var line in lines)
        {
            if (line.Reverses is { } key && reversed.Contains(key))
            {
                taken[key] = taken.GetValueOrDefault(key) + line.Actual.Total;
            }
        }

        return taken;
    }

    /// <summary>True for a cost line that is reversal difference, so not in the order's pool.</summary>
    /// <param name="line">The line.</param>
    /// <param name="taken">The order's <see cref="Taken"/>.</param>
    /// <returns>Whether the line is kept out of the pool.</returns>
    public static bool IsApart(ProductionCostLine line, Dictionary<string, decimal> taken) => line.Reverses is { } key && taken.ContainsKey(key);

    /// <summary>The cost line an output reversal's take of stock wrote: a consumption of no component and no quantity.</summary>
    private static bool IsTake(ProductionCostLine line) =>
        line.Kind == ProductionPostingKind.Consumption && line.Quantity == 0m && line.ComponentLineNo is null && line.ItemNo is not null;

    /// <summary>
    /// The line of what an output reversal's takes were posted at beyond the reversed values (erratum E18). The other line of
    /// an output posting without an item, its overhead per unit, has no material.
    /// </summary>
    /// <param name="line">A line of an output reversal's movement row.</param>
    /// <returns>Whether it is that line.</returns>
    public static bool IsPostedDifference(ProductionPostedLine line) => line.OutputLineNo is null && line.ItemNo is null && line.Value.Material != 0m;

    /// <summary>The cost line of <see cref="IsPostedDifference(ProductionPostedLine)"/>.</summary>
    private static bool IsPostedDifference(ProductionCostLine line) =>
        line.Kind == ProductionPostingKind.Output && line.ItemNo is null && line.Actual.Material != 0m;

    /// <summary>
    /// The lines with <see cref="ProductionCostLine.Reverses"/> filled in on those written before #910, which did not name
    /// the output they brought back. A take is linked to the reversed output of its item, posted line, date and value; two
    /// that are the same in all four are linked in order, so only which of the two a later cost belongs to can differ, never
    /// the order's total. What a posting's takes were posted at beyond the reversed values was one line for all of them: it
    /// goes to the first.
    /// </summary>
    /// <param name="lines">The order's cost lines as stored.</param>
    /// <param name="outputs">The order's outputs as stored.</param>
    /// <returns>The lines, linked.</returns>
    public static IReadOnlyList<ProductionCostLine> Link(IReadOnlyList<ProductionCostLine> lines, IReadOnlyList<ProductionOutputCost> outputs)
    {
        if (!lines.Any(l => l.Reverses is null && IsTake(l)))
        {
            return lines;
        }

        var named = lines.Select(l => l.Reverses).OfType<string>().ToHashSet(StringComparer.Ordinal);
        var open = outputs.Where(o => o.Reversed && !named.Contains(Key(o))).ToList();
        var firstOf = new Dictionary<string, string>(StringComparer.Ordinal);
        var linked = lines.ToArray();
        for (var i = 0; i < linked.Length; i++)
        {
            var line = linked[i];
            if (line.Reverses is not null || !IsTake(line))
            {
                continue;
            }

            var (row, posted) = Parts(line.Key);
            var value = Elements.Subtract(line.Actual, Elements.Sum(line.Deltas.Select(d => d.Delta)));
            var same = open.Where(o => o.Line == posted && o.ItemNo == line.ItemNo && o.ReversedOn == line.Date).ToList();
            if ((same.FirstOrDefault(o => o.Attributed == value) ?? same.FirstOrDefault()) is { } output)
            {
                open.Remove(output);
                linked[i] = line with { Reverses = Key(output) };
                if (HasDifference(output))
                {
                    firstOf.TryAdd(row, Key(output));
                }
            }
        }

        for (var i = 0; i < linked.Length; i++)
        {
            if (IsPostedDifference(linked[i]) && firstOf.TryGetValue(Parts(linked[i].Key).Row, out var first))
            {
                linked[i] = linked[i] with { Reverses = first };
            }
        }

        return linked;
    }

    /// <summary>The movement row version and the posted line of a key; a notice's line (<c>n1:0</c>) has no row.</summary>
    private static (string Row, int Line) Parts(string key)
    {
        var colon = key.IndexOf(':', StringComparison.Ordinal);
        return colon > 0 && int.TryParse(key.AsSpan(colon + 1), NumberStyles.None, CultureInfo.InvariantCulture, out var line)
            ? (key[..colon], line)
            : (key, 0);
    }
}
