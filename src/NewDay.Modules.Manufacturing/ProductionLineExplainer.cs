using System.Globalization;
using NewDay.Kernel;

namespace NewDay.Modules.Manufacturing;

/// <summary>The facts of a production variance settlement line (docs/specs/manufacturing.md, "Explain", MF178).</summary>
public static class ProductionLineFacts
{
    /// <summary>The variance: its type, the order, the outputs and the cost sheet; source: the order's variance stream.</summary>
    [FactKind(FactKind.Text)]
    [Text("en", "Production variance"), Text("et", "Tootmise hälve")]
    public const string Variance = "production.variance";

    /// <summary>An operation's hours and rates against the cost sheet's; source: the order.</summary>
    [FactKind(FactKind.Text)]
    [Text("en", "Operation hours and rates"), Text("et", "Operatsiooni tunnid ja määrad")]
    public const string Operation = "production.variance-operation";
}

/// <summary>
/// Explains a variance line of <c>production.settle-variances</c>: the type, the order and its standard outputs, the cost
/// sheet's version and, for the rate and efficiency types, each operation's hours and actual rate against the sheet's
/// (efficiency is computed first, the rate variance is the rest). Pure: reads the <c>production.variances-settled</c>
/// the command emitted.
/// </summary>
internal sealed class ProductionLineExplainer : ILineExplainer
{
    public IEnumerable<ExplainFact> Explain(LineExplainContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var settled = context.Events
            .Select(e => (e.Stream, Settled: e.Event as ProductionVariancesSettled))
            .FirstOrDefault(e => e.Settled is { DocumentNo: not null } s && s.DocumentNo == context.Entry.Entry.DocumentNo);
        if (settled.Settled is not { } s)
        {
            return [];
        }

        var description = context.Line.Description;
        var variance = s.Posted.FirstOrDefault(v => description == $"{s.DocumentNo} {ProductionVariances.Text(v.Type)}");
        if (variance is null)
        {
            return [];
        }

        var basis = s.Basis;
        var outputs = basis is null || basis.Outputs.Count == 0 ? "" : " output " + string.Join(", ", basis.Outputs);
        var sheet = basis?.CostVersion is { } version ? $"; cost sheet {version}" : "";
        var facts = new List<ExplainFact>
        {
            Fact(
                ProductionLineFacts.Variance,
                $"{Capital(ProductionVariances.Text(variance.Type))} variance {Amount(variance.Amount)} of {s.OrderNo}'s{outputs}{sheet}",
                settled.Stream),
        };
        var order = ProductionStreams.Order(context.Audit.Company, s.OrderNo);
        foreach (var operation in basis?.Operations ?? [])
        {
            var text = variance.Type switch
            {
                VarianceType.LabourRate when operation.LabourRate is { } rate =>
                    $"{operation.WorkCenterCode} {Hours(operation.LabourHours)} h × ({Amount(rate)} − {Amount(operation.StandardLabourRate)}); labour efficiency at {Amount(operation.StandardLabourRate)} computed first",
                VarianceType.LabourEfficiency => $"{operation.WorkCenterCode} {Hours(operation.LabourHours)} h at the standard rate {Amount(operation.StandardLabourRate)}",
                VarianceType.MachineRate when operation.MachineRate is { } rate =>
                    $"{operation.WorkCenterCode} {Hours(operation.MachineHours)} h × ({Amount(rate)} − {Amount(operation.StandardMachineRate)}); machine efficiency at {Amount(operation.StandardMachineRate)} computed first",
                VarianceType.MachineEfficiency => $"{operation.WorkCenterCode} {Hours(operation.MachineHours)} h at the standard rate {Amount(operation.StandardMachineRate)}",
                _ => null,
            };
            if (text is not null)
            {
                facts.Add(Fact(ProductionLineFacts.Operation, string.Create(CultureInfo.InvariantCulture, $"operation {operation.OperationNo}: {text}"), order));
            }
        }

        return facts;
    }

    private static string Capital(string text) => text.Length == 0 ? text : char.ToUpperInvariant(text[0]) + text[1..];

    private static string Amount(decimal value) => value.ToString("0.00", CultureInfo.InvariantCulture);

    private static string Hours(decimal value) => value.ToString("0.######", CultureInfo.InvariantCulture);

    private static ExplainFact Fact(string code, string value, StreamId source) => new(code, CodeTexts.Of(typeof(ProductionLineFacts), code), value, source);
}
