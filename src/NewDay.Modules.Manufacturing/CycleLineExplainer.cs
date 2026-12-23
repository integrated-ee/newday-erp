using System.Globalization;
using NewDay.Kernel;
using NewDay.Modules.Inventory;

namespace NewDay.Modules.Manufacturing;

/// <summary>The facts of a cycle settlement line (docs/specs/manufacturing.md, "Read models", Explain).</summary>
public static class CycleLineFacts
{
    /// <summary>The cycle, the period and the basis; source: the cycle's settlement log.</summary>
    [FactKind(FactKind.Text)]
    [Text("en", "Production cycle"), Text("et", "Tootmistsükkel")]
    public const string Cycle = "cost.cycle-settlement";

    /// <summary>A member stream's periodic unit cost c_s: the exact fraction and round6.</summary>
    [FactKind(FactKind.Text)]
    [Text("en", "Cycle unit cost"), Text("et", "Tsükli ühiku omahind")]
    public const string UnitCost = "cost.cycle-unit-cost";

    /// <summary>A member stream's equation: Q_s, its known value and its terms (the lines' quantities).</summary>
    [FactKind(FactKind.Text)]
    [Text("en", "Stream equation"), Text("et", "Voo võrrand")]
    public const string Equation = "cost.cycle-equation";

    /// <summary>A cycle order output's value: its share of the order's cost terms.</summary>
    [FactKind(FactKind.Text)]
    [Text("en", "Cycle output"), Text("et", "Tsükli väljund")]
    public const string Output = "cost.cycle-output";
}

/// <summary>
/// Explains a line of a <c>cost.settle-cycle</c> entry: the cycle, the period, the unit costs c_s it names (fraction and
/// round6) and the stream's equation (Q_s and the quantities of its terms); a production order line also the order's
/// cycle outputs and their cost terms. Pure: reads the <c>cost.cycle-settled</c> the command emitted.
/// </summary>
internal sealed class CycleLineExplainer : ILineExplainer
{
    public IEnumerable<ExplainFact> Explain(LineExplainContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var found = context.Events
            .Select(e => (e.Stream, Settled: e.Event as CostCycleSettled))
            .FirstOrDefault(e => e.Settled is { DocumentNo: not null } s && s.DocumentNo == context.Entry.Entry.DocumentNo);
        if (found.Settled is not { } settled)
        {
            return [];
        }

        var line = context.Line;
        var period = settled.Period.ToString("yyyy-MM", CultureInfo.InvariantCulture);
        var basis = settled.Basis == CycleBasis.Solved ? "solved" : "fixed values";
        var facts = new List<ExplainFact>
        {
            Fact(CycleLineFacts.Cycle, $"Cycle {settled.CycleKey} ({string.Join(", ", settled.Members)}), period {period}, {basis}", found.Stream),
        };
        var named = new List<(string Item, string Location)>();
        if (line.Stock is { } stock)
        {
            named.Add((stock.Item, stock.Location));
            if (settled.Equations.FirstOrDefault(e => e.OrderNo is null && e.ItemNo == stock.Item && e.LocationCode == stock.Location) is { } equation)
            {
                facts.Add(Fact(CycleLineFacts.Equation, $"{stock.Item}/{stock.Location}: Q {Quantity(equation.Quantity)}; {equation.Terms}", found.Stream));
            }
        }
        else if (line.CostObject is { Kind: CostObjectKinds.ProductionOrder } order)
        {
            foreach (var equation in settled.Equations.Where(e => e.OrderNo == order.Id))
            {
                facts.Add(Fact(CycleLineFacts.Output, $"{order.Id}: {Quantity(equation.Quantity)} {equation.ItemNo} = {equation.Terms}", found.Stream));
                named.AddRange(settled.Solution.Where(s => equation.Terms.Contains($"c({s.ItemNo}/{s.LocationCode})", StringComparison.Ordinal)).Select(s => (s.ItemNo, s.LocationCode)));
            }
        }

        if (named.Count == 0 && line.Description is { } description && description.LastIndexOf(' ') is var space and >= 0)
        {
            var item = description[(space + 1)..];
            named.AddRange(settled.Solution.Where(s => s.ItemNo == item).Select(s => (s.ItemNo, s.LocationCode)));
        }

        foreach (var (item, location) in named.Distinct())
        {
            if (settled.Solution.FirstOrDefault(s => s.ItemNo == item && s.LocationCode == location) is { } solution)
            {
                facts.Add(Fact(
                    CycleLineFacts.UnitCost,
                    string.Create(CultureInfo.InvariantCulture, $"c({item}/{location}) = {solution.UnitCostFraction} = {solution.UnitCost:0.000000}"),
                    found.Stream));
            }
        }

        return facts;
    }

    private static string Quantity(decimal value) => value.ToString("0.######", CultureInfo.InvariantCulture);

    private static ExplainFact Fact(string code, string value, StreamId source) => new(code, CodeTexts.Of(typeof(CycleLineFacts), code), value, source);
}
