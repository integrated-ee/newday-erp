using System.Globalization;
using NewDay.Kernel;

namespace NewDay.Modules.Inventory;

/// <summary>
/// Explains every line of a cost adjustment (<c>CA</c>) entry (docs/specs/costing.md, "Read models", COST63): the batch
/// (item, location and versions) and each movement of it whose cost differed from its provisional value, with the
/// provisional and actual cost and the takes. Pure: reads the <c>cost.applied</c> the command emitted.
/// </summary>
internal sealed class CostLineExplainer : ILineExplainer
{
    public IEnumerable<ExplainFact> Explain(LineExplainContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        var applied = context.Events
            .Select(e => (e.Stream, Applied: e.Event as CostApplied))
            .FirstOrDefault(e => e.Applied is not null && e.Applied.DocumentNo is not null && e.Applied.DocumentNo == context.Entry.Entry.DocumentNo);
        if (applied.Applied is not { } batch)
        {
            return [];
        }

        var company = context.Audit.Company;
        var facts = new List<ExplainFact>
        {
            Fact(
                CostLineFacts.Batch,
                string.Create(CultureInfo.InvariantCulture, $"{batch.ItemNo} at {batch.LocationCode}, versions {batch.FromVersion}–{batch.ToVersion} ({InventoryRules.Day(batch.MovementDate)})"),
                applied.Stream),
        };
        foreach (var movement in batch.Lines.Where(l => l.Adjustment != 0 || l.Late is not null).GroupBy(l => l.Version))
        {
            var lines = movement.Select(l =>
            {
                var takes = l.Takes.Count == 0 ? "" : ", takes " + string.Join(", ", l.Takes.Select(t => string.Create(CultureInfo.InvariantCulture, $"{t.Quantity:0.######} × {Amount(t.Value)} (v{t.LayerVersion}/{t.LayerLine})")));
                var later = l.Share is { } share and not 0m ? $", later costs of the goods {Amount(share)}" : "";
                later += l.Late is { } late ? $", late costs from notices {Amount(late)}" : "";
                return string.Create(CultureInfo.InvariantCulture, $"line {l.Line} {InventoryRules.Wire(l.Kind)}: provisional {Amount(l.Provisional)}, actual {Amount(l.Actual)}, adjustment {Amount(l.Adjustment)}{later}{takes}");
            });
            var document = movement.First().DocumentNo ?? "?";
            facts.Add(Fact(
                CostLineFacts.Movement,
                string.Create(CultureInfo.InvariantCulture, $"{document} (version {movement.Key}): ") + string.Join("; ", lines),
                InventoryStreams.Movement(company, batch.ItemNo, batch.LocationCode, movement.Key)));
        }

        foreach (var share in batch.Shares.Where(x => x.Amount != 0m))
        {
            var layer = share.LayerDocumentNo is { } opened ? $"{opened} (layer v{share.LayerVersion}/{share.LayerLine})" : $"layer v{share.LayerVersion}/{share.LayerLine}";
            // Each independent chain's earlier hops are source facts; the last hop of the newest chain names the share.
            var chains = share.Source is { } note ? CostNotes.Chains(note) : [];
            string? last = null;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var chain in chains)
            {
                var hops = CostNotes.Hops(chain);
                foreach (var hop in hops.Take(hops.Count - 1).Where(seen.Add))
                {
                    facts.Add(Fact(CostLineFacts.Source, hop, InventoryStreams.Movement(company, share.Take.ItemNo, share.Take.LocationCode, share.Take.Version)));
                }

                last = hops.Count > 0 ? hops[^1] : last;
            }

            var source = last is null ? "" : $" by {last}";
            var take = share.TakeDocumentNo is { } doc ? $"{doc}{(share.TakeDate is { } d ? " of " + InventoryRules.Day(d) : "")}" : $"v{share.Take.Version}/{share.Take.Line}";
            facts.Add(Fact(
                CostLineFacts.Forwarded,
                string.Create(CultureInfo.InvariantCulture, $"Revaluation of {layer}{source}; share {Amount(share.Amount)} to the take {take} ({share.Take.ItemNo} at {share.Take.LocationCode})"),
                InventoryStreams.Movement(company, share.Take.ItemNo, share.Take.LocationCode, share.Take.Version)));
        }

        return facts;
    }

    private static string Amount(decimal value) => value.ToString("0.00", CultureInfo.InvariantCulture);

    private static ExplainFact Fact(string code, string value, StreamId source) => new(code, CodeTexts.Of(typeof(CostLineFacts), code), value, source);
}
