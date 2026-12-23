using System.Globalization;
using NewDay.Kernel;

namespace NewDay.Modules.Manufacturing;

/// <summary>The facts of a reversal difference's line (docs/specs/manufacturing.md, "Explain", #910).</summary>
public static class ReversalDifferenceFacts
{
    /// <summary>The reversed output posting with its order, its item and the date of the reversal; source: the posting.</summary>
    [FactKind(FactKind.Text)]
    [Text("en", "Reversed output"), Text("et", "Tühistatud toodang")]
    public const string Output = "production.reversed-output";

    /// <summary>The value the output was posted at; source: the posting.</summary>
    [FactKind(FactKind.Amount)]
    [Text("en", "Posted value"), Text("et", "Konteeritud väärtus")]
    public const string Posted = "production.reversed-output-posted";

    /// <summary>What the units the reversal took out of stock cost now; source: the order's cost log.</summary>
    [FactKind(FactKind.Amount)]
    [Text("en", "Cost of the units the reversal took"), Text("et", "Tühistamisel võetud ühikute kulu")]
    public const string Cost = "production.reversed-output-cost";

    /// <summary>What earlier entries had booked of the order's reversal difference: the line books only the change.</summary>
    [FactKind(FactKind.Amount)]
    [Text("en", "Booked before"), Text("et", "Varem konteeritud")]
    public const string Before = "production.reversal-difference-before";
}

/// <summary>
/// Explains the line of <c>production.adjust-cost</c> on the cost difference account: per reversed output of the order, the
/// posting, the value it was posted at and what the units its reversal took cost; and what was booked before, when the line
/// only books a change. Pure: reads the <c>production.cost-applied</c> the command emitted.
/// </summary>
internal sealed class ReversalDifferenceExplainer : ILineExplainer
{
    public IEnumerable<ExplainFact> Explain(LineExplainContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var found = context.Events
            .Select(e => (e.Stream, Applied: e.Event as ProductionCostApplied))
            .FirstOrDefault(e => e.Applied is { DocumentNo: not null } a && a.DocumentNo == context.Entry.Entry.DocumentNo);
        if (found.Applied is not { } applied || context.Line.Description != $"{applied.DocumentNo} {ProductionCosting.ReversalDifferenceText}")
        {
            yield break;
        }

        foreach (var reversal in applied.Reversals)
        {
            var posting = ProductionStreams.Posting(context.Audit.Company, reversal.DocumentNo);
            yield return Fact(ReversalDifferenceFacts.Output, $"{reversal.DocumentNo} ({applied.OrderNo}, {reversal.ItemNo}, {ManufacturingRules.Day(reversal.ReversedOn)})", posting);
            yield return Fact(ReversalDifferenceFacts.Posted, Amount(reversal.Posted), posting);
            yield return Fact(ReversalDifferenceFacts.Cost, Amount(reversal.Actual), found.Stream);
        }

        if (applied.ReversalDifferencePosted - applied.ReversalDifference is var before and not 0m)
        {
            yield return Fact(ReversalDifferenceFacts.Before, Amount(before), found.Stream);
        }
    }

    private static string Amount(decimal value) => value.ToString("0.00", CultureInfo.InvariantCulture);

    private static ExplainFact Fact(string code, string value, StreamId source) => new(code, CodeTexts.Of(typeof(ReversalDifferenceFacts), code), value, source);
}
