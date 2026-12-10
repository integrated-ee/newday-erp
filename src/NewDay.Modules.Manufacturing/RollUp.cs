using NewDay.Kernel;
using NewDay.Modules.Inventory;

namespace NewDay.Modules.Manufacturing;

/// <summary>
/// <c>standard-cost.roll-up</c> (docs/specs/manufacturing.md §3, MF28–MF32): computes every made item in the BOM trees of
/// the named items, components first, from the BOM and routing versions valid on the cost version's effective date, the
/// work center rates and the overhead rules valid on it. Per unit, each element is rounded once with <c>round6</c>. An
/// entry set by hand is used as it is. A component's cost is its entry in the version, else its active standard, else
/// the roll-up is refused. The entries go into Inventory's standard cost streams (<see cref="StandardCosts.RolledUp"/>).
/// Pure.
/// </summary>
internal static class RollUp
{
    private const int MaxItems = 500;
    private const string ItemNosField = "itemNos";

    private sealed record Cost(CostElements Elements, CostElements RolledUp);

    public static Decision Handle(RollUpStandardCost c, IReadContext reads)
    {
        if (!ManufacturingRules.CompanyExists(reads))
        {
            return Decision.Refuse(ManufacturingRules.CompanyNotFound());
        }

        var company = reads.Context.Company;
        var items = c.ItemNos ?? [];
        if (items.Count > MaxItems)
        {
            return Decision.Refuse(new TypedError(
                StandardCostErrors.TooManyItems, "A roll-up takes at most 500 items.", ItemNosField, "roll-up-max-items", args: ErrorArgs.Of(("max", "500"))));
        }

        if (items.Count == 0)
        {
            return Decision.Refuse(new TypedError(StandardCostErrors.TooManyItems, "A roll-up takes 1 to 500 items.", ItemNosField, "roll-up-max-items", args: ErrorArgs.Of(("max", "500"))));
        }

        var version = StandardCosts.Version(company, c.VersionCode, reads);
        if (version is null)
        {
            return Decision.Refuse(new TypedError(
                StandardCostErrors.VersionNotFound,
                $"There is no cost version '{c.VersionCode}'.",
                "versionCode",
                "cost-version-exists",
                new SuggestedCommand(ManufacturingRules.Name<CreateCostVersion>(), "Create the cost version first."),
                ErrorArgs.Of(("version", c.VersionCode))));
        }

        var errors = new List<TypedError>();
        for (var i = 0; i < items.Count; i++)
        {
            if (ManufacturingRules.Item(company, items[i], reads) is null)
            {
                errors.Add(ManufacturingRules.ItemNotFound(items[i], ManufacturingRules.At(ItemNosField, i)));
            }
        }

        if (errors.Count > 0)
        {
            return Decision.Refuse(errors);
        }

        var work = new Work(company, version, reads);
        work.Produce(items);
        foreach (var item in items)
        {
            work.Visit(item);
        }

        if (work.Refusal is { } refusal)
        {
            return Decision.Refuse(refusal);
        }

        var decision = Decision.None;
        foreach (var rolled in work.Rolled)
        {
            var emitted = StandardCosts.RolledUp(company, rolled);
            decision = decision.AndEmit(emitted.Stream, emitted.Event);
        }

        return decision;
    }

    private sealed class Work(CompanyId company, CostVersionState version, IReadContext reads)
    {
        private readonly Dictionary<string, Cost> computed = new(StringComparer.Ordinal);
        private readonly List<string> visiting = [];
        private readonly HashSet<string> done = new(StringComparer.Ordinal);
        private IReadOnlyList<OverheadRuleVersion>? rules;
        private readonly Dictionary<string, string> producers = new(StringComparer.Ordinal);

        /// <summary>
        /// Notes which item of the run produces each co-product of its co-product BOM, so a BOM that uses a co-product as a
        /// component rolls that co-product with its primary item first (review minor 7 of #516).
        /// </summary>
        public void Produce(IEnumerable<string> itemNos)
        {
            foreach (var itemNo in itemNos)
            {
                var alternative = BomHandlers.AlternativeOf(ManufacturingRules.Item(company, itemNo, reads)?.DefaultBomAlternative);
                if (BomHandlers.Used(reads.Get<BomState>(ManufacturingStreams.Bom(company, itemNo, alternative)), Date) is { Kind: BomKind.CoProduct } bom)
                {
                    foreach (var output in bom.Outputs.Where(o => o.ItemNo != itemNo))
                    {
                        producers.TryAdd(output.ItemNo, itemNo);
                    }
                }
            }
        }

        public List<StandardCostRolledUp> Rolled { get; } = [];

        public TypedError? Refusal { get; private set; }

        private DateOnly Date => version.EffectiveDate;

        /// <summary>Rolls up the item after its made components (depth first, post-order).</summary>
        public void Visit(string itemNo)
        {
            if (Refusal is not null || done.Contains(itemNo))
            {
                return;
            }

            if (visiting.IndexOf(itemNo) is var at and >= 0)
            {
                // A loop of made items none of which is set by hand in the version (review ruling R7): its cost has no
                // fixed point to start from. An entry set by hand is used as it is and is not descended into, so it cuts
                // the loop.
                var path = string.Join(" → ", [.. visiting.Skip(at), itemNo]);
                Refusal = new TypedError(
                    StandardCostErrors.RollupLoop,
                    $"The roll-up goes round the loop {path}; set one of its items' cost in the version by hand.",
                    ItemNosField,
                    "roll-up-acyclic",
                    new SuggestedCommand(ManufacturingRules.Name<SetStandardCost>(), "Set the cost of one item of the loop in the version."),
                    ErrorArgs.Of(("path", path), ("version", version.Code)));
                return;
            }

            // A co-product of another item of the run is rolled with its primary item.
            if (producers.TryGetValue(itemNo, out var producer) && !visiting.Contains(producer))
            {
                Visit(producer);
                if (done.Contains(itemNo) || Refusal is not null)
                {
                    return;
                }
            }

            visiting.Add(itemNo);

            var state = StandardCosts.State(company, itemNo, reads);
            var stored = state?.Entries.FirstOrDefault(e => e.VersionCode == version.Code);
            var alternative = BomHandlers.AlternativeOf(ManufacturingRules.Item(company, itemNo, reads)?.DefaultBomAlternative);
            var bom = stored is { Source: StandardCostSource.Set } ? null : BomHandlers.Used(reads.Get<BomState>(ManufacturingStreams.Bom(company, itemNo, alternative)), Date);
            if (bom is not null)
            {
                foreach (var line in bom.Lines)
                {
                    Visit(line.ComponentItemNo);
                }

                if (Refusal is null)
                {
                    if (bom.Kind == BomKind.CoProduct)
                    {
                        RollCoProducts(itemNo, bom);
                    }
                    else
                    {
                        Roll(itemNo, bom, state, stored);
                    }
                }
            }

            visiting.RemoveAt(visiting.Count - 1);
            done.Add(itemNo);
        }

        private void Roll(string itemNo, BomVersionState bom, StandardCostState? state, StandardCostEntry? stored)
        {
            var item = ManufacturingRules.Item(company, itemNo, reads)!;
            var material = 0m;
            var rolled = new decimal[6];
            var components = new List<CostSheetComponent>();
            foreach (var line in bom.Lines)
            {
                if (CostOf(line.ComponentItemNo) is not { } cost)
                {
                    return;
                }

                var quantity = line.QuantityPer * (1m + (line.ScrapPercent / 100m));
                material += quantity * cost.Elements.Total;
                Add(rolled, cost.RolledUp, quantity);
                components.Add(new CostSheetComponent(line.ComponentItemNo, quantity, cost.Elements.Total));
            }

            var materialElement = StandardCosts.R(material);
            decimal labour = 0m, machine = 0m, overhead = 0m, subcontracting = 0m;
            var operations = new List<CostSheetOperation>();
            var routing = BomHandlers.Used(reads.Get<RoutingState>(ManufacturingStreams.Routing(company, itemNo)), Date);
            foreach (var operation in routing?.Operations ?? [])
            {
                var center = reads.Get<WorkCenterState>(ManufacturingStreams.WorkCenter(company, operation.WorkCenterCode));
                if (center is null)
                {
                    Refusal = MasterDataHandlers.NotFound(operation.WorkCenterCode, ItemNosField);
                    return;
                }

                if (center.Kind == WorkCenterKind.Subcontract)
                {
                    var price = operation.SubcontractPrice ?? 0m;
                    subcontracting += price;
                    operations.Add(new CostSheetOperation(operation.OperationNo, operation.WorkCenterCode, 0m, operation.CrewSize, 0m, 0m, 0m, price));
                    continue;
                }

                var rate = WorkCenterRates.On(center.Rates, Date);
                if (rate is null)
                {
                    Refusal = new TypedError(
                    ManufacturingErrors.WorkCenterNoRate,
                    $"Work center {center.Code} has no rate valid on {ManufacturingRules.Day(Date)}.",
                    ItemNosField,
                    "work-center-rate-on-date",
                    new SuggestedCommand(ManufacturingRules.Name<UpdateWorkCenter>(), "Add a rate version valid on the date."),
                    ErrorArgs.Of(("workCenter", center.Code), ("date", ManufacturingRules.Day(Date))));
                    return;
                }

                var hours = (operation.SetupHours / routing!.StandardLotSize) + operation.RunHours;
                var hourRate = Rules().Where(r => r.Basis == OverheadBasis.WorkCenterHour && r.WorkCenterCode == center.Code).Sum(r => r.Rate);
                labour += hours * operation.CrewSize * rate.LabourRate;
                machine += hours * rate.MachineRate;
                overhead += hours * hourRate;
                operations.Add(new CostSheetOperation(operation.OperationNo, operation.WorkCenterCode, hours, operation.CrewSize, rate.LabourRate, rate.MachineRate, hourRate, null));
            }

            var scoped = Rules().Where(r => r.Scope is { } s && (s.ItemNo == itemNo || (s.ItemNo is null && s.ProductGroup == item.ProductGroup))).ToList();
            var materialOverhead = materialElement * scoped.Where(r => r.Basis == OverheadBasis.MaterialPercent).Sum(r => r.Rate) / 100m;
            overhead += scoped.Where(r => r.Basis == OverheadBasis.PerUnit).Sum(r => r.Rate);

            var elements = new CostElements(
                materialElement, StandardCosts.R(materialOverhead), StandardCosts.R(labour), StandardCosts.R(machine), StandardCosts.R(overhead), StandardCosts.R(subcontracting));
            var rolledUp = new CostElements(
                StandardCosts.R(rolled[0]),
                StandardCosts.R(rolled[1] + materialOverhead),
                StandardCosts.R(rolled[2] + labour),
                StandardCosts.R(rolled[3] + machine),
                StandardCosts.R(rolled[4] + overhead),
                StandardCosts.R(rolled[5] + subcontracting));
            var sheet = new CostSheet(components, operations);
            var unchanged = stored is { Source: StandardCostSource.RollUp } && stored.Elements == elements && stored.RolledUp == rolledUp && SameSheet(stored.Sheet, sheet);
            if (!unchanged && state?.ActiveVersion == version.Code)
            {
                Refusal = new TypedError(
                    StandardCostErrors.VersionActive,
                    $"{version.Code} is the active standard of {itemNo}; its entry cannot change.",
                    "versionCode",
                    "active-entry-immutable",
                    new SuggestedCommand(ManufacturingRules.Name<CreateCostVersion>(), "Create a new cost version for the changed standard."),
                    ErrorArgs.Of(("item", itemNo), ("version", version.Code)));
                return;
            }

            computed[itemNo] = new Cost(elements, rolledUp);
            Rolled.Add(new StandardCostRolledUp(itemNo, version.Code, elements, rolledUp, sheet, unchanged));
        }

        /// <summary>
        /// The co-product roll-up (erratum E26): one batch's joint cost per element, the by-products' fixed value off its
        /// material, shared to each co-product by its weight; per unit, each element is round6(element × share ÷ quantity)
        /// (question Q3 of #516). Every co-product gets the batch's cost sheet; its order's usage and efficiency variances
        /// are order-level.
        /// </summary>
        private void RollCoProducts(string itemNo, BomVersionState bom)
        {
            var single = new decimal[6];
            var rolled = new decimal[6];
            var components = new List<CostSheetComponent>();
            foreach (var line in bom.Lines)
            {
                if (CostOf(line.ComponentItemNo) is not { } cost)
                {
                    return;
                }

                var quantity = line.QuantityPer * (1m + (line.ScrapPercent / 100m));
                single[0] += quantity * cost.Elements.Total;
                Add(rolled, cost.RolledUp, quantity);
                components.Add(new CostSheetComponent(line.ComponentItemNo, quantity, cost.Elements.Total));
            }

            var operations = new List<CostSheetOperation>();
            var routing = BomHandlers.Used(reads.Get<RoutingState>(ManufacturingStreams.Routing(company, itemNo)), Date);
            foreach (var operation in routing?.Operations ?? [])
            {
                var center = reads.Get<WorkCenterState>(ManufacturingStreams.WorkCenter(company, operation.WorkCenterCode));
                if (center is null)
                {
                    Refusal = MasterDataHandlers.NotFound(operation.WorkCenterCode, ItemNosField);
                    return;
                }

                if (center.Kind == WorkCenterKind.Subcontract)
                {
                    var price = operation.SubcontractPrice ?? 0m;
                    single[5] += price;
                    rolled[5] += price;
                    operations.Add(new CostSheetOperation(operation.OperationNo, operation.WorkCenterCode, 0m, operation.CrewSize, 0m, 0m, 0m, price));
                    continue;
                }

                if (WorkCenterRates.On(center.Rates, Date) is not { } rate)
                {
                    Refusal = new TypedError(
                        ManufacturingErrors.WorkCenterNoRate,
                        $"Work center {center.Code} has no rate valid on {ManufacturingRules.Day(Date)}.",
                        ItemNosField,
                        "work-center-rate-on-date",
                        new SuggestedCommand(ManufacturingRules.Name<UpdateWorkCenter>(), "Add a rate version valid on the date."),
                        ErrorArgs.Of(("workCenter", center.Code), ("date", ManufacturingRules.Day(Date))));
                    return;
                }

                var hours = (operation.SetupHours / routing!.StandardLotSize) + operation.RunHours;
                var hourRate = Rules().Where(r => r.Basis == OverheadBasis.WorkCenterHour && r.WorkCenterCode == center.Code).Sum(r => r.Rate);
                single[2] += hours * operation.CrewSize * rate.LabourRate;
                single[3] += hours * rate.MachineRate;
                single[4] += hours * hourRate;
                rolled[2] += hours * operation.CrewSize * rate.LabourRate;
                rolled[3] += hours * rate.MachineRate;
                rolled[4] += hours * hourRate;
                operations.Add(new CostSheetOperation(operation.OperationNo, operation.WorkCenterCode, hours, operation.CrewSize, rate.LabourRate, rate.MachineRate, hourRate, null));
            }

            // The order's overhead rules on the joint cost, as the production postings apply them (review minor 1 of
            // #516): the primary item's and its group's material-percent rules on the batch's material, and their
            // per-unit rules on every output's quantity per batch.
            var group = ManufacturingRules.Item(company, itemNo, reads)?.ProductGroup;
            var scoped = Rules().Where(r => r.Scope is { } s && (s.ItemNo == itemNo || (s.ItemNo is null && s.ProductGroup == group))).ToList();
            var materialOverhead = single[0] * scoped.Where(r => r.Basis == OverheadBasis.MaterialPercent).Sum(r => r.Rate) / 100m;
            var perUnit = scoped.Where(r => r.Basis == OverheadBasis.PerUnit).Sum(r => r.Rate) * bom.Outputs.Sum(o => o.QuantityPerBatch);
            single[1] += materialOverhead;
            rolled[1] += materialOverhead;
            single[4] += perUnit;
            rolled[4] += perUnit;

            // The by-products' fixed value comes off the joint material.
            var credit = bom.Outputs.Where(o => o.Role != BomOutputRole.CoProduct).Sum(o => o.QuantityPerBatch * (o.FixedValue ?? 0m));
            single[0] -= credit;
            rolled[0] -= credit;
            var weights = ProductionOrders.Weights(bom, null, Date);
            var outputs = bom.Outputs.Select((o, i) => (Output: o, Weight: o.QuantityPerBatch * weights[i])).Where(x => x.Output.Role == BomOutputRole.CoProduct).ToList();
            var total = outputs.Sum(x => x.Weight);
            var sheet = new CostSheet(components, operations);
            foreach (var (output, weight) in outputs)
            {
                CostElements Per(decimal[] joint) => Elements.Of([.. joint.Select(e => total == 0m ? 0m : StandardCosts.R(e * weight / total / output.QuantityPerBatch))]);
                var elements = Per(single);
                var rolledUp = Per(rolled);

                var state = StandardCosts.State(company, output.ItemNo, reads);
                var stored = state?.Entries.FirstOrDefault(e => e.VersionCode == version.Code);
                var unchanged = stored is { Source: StandardCostSource.RollUp } && stored.Elements == elements && stored.RolledUp == rolledUp && SameSheet(stored.Sheet, sheet);
                if (stored is { Source: StandardCostSource.Set })
                {
                    continue;
                }

                if (!unchanged && state?.ActiveVersion == version.Code)
                {
                    Refusal = new TypedError(
                        StandardCostErrors.VersionActive,
                        $"{version.Code} is the active standard of {output.ItemNo}; its entry cannot change.",
                        "versionCode",
                        "active-entry-immutable",
                        new SuggestedCommand(ManufacturingRules.Name<CreateCostVersion>(), "Create a new cost version for the changed standard."),
                        ErrorArgs.Of(("item", output.ItemNo), ("version", version.Code)));
                    return;
                }

                computed[output.ItemNo] = new Cost(elements, rolledUp);
                done.Add(output.ItemNo);
                Rolled.Add(new StandardCostRolledUp(output.ItemNo, version.Code, elements, rolledUp, sheet, unchanged));
            }
        }

        /// <summary>A component's cost: rolled in this run, else its entry in the version, else its active standard.</summary>
        private Cost? CostOf(string itemNo)
        {
            if (computed.TryGetValue(itemNo, out var cost))
            {
                return cost;
            }

            if ((StandardCosts.Entry(company, itemNo, version.Code, reads) ?? StandardCosts.Active(company, itemNo, reads)) is { } entry)
            {
                return new Cost(entry.Elements, entry.RolledUp);
            }

            Refusal = new TypedError(
                StandardCostErrors.ComponentCostMissing,
                $"Component {itemNo} has no cost in {version.Code} and no active standard.",
                ItemNosField,
                "component-cost-known",
                new SuggestedCommand(ManufacturingRules.Name<SetStandardCost>(), "Set the component's planned cost in the version."),
                ErrorArgs.Of(("item", itemNo), ("version", version.Code)));
            return null;
        }

        /// <summary>The overhead rule versions valid on the effective date, from the company's rule directory.</summary>
        private IReadOnlyList<OverheadRuleVersion> Rules()
        {
            if (rules is null)
            {
                var keys = reads.Get<RecordKeys>(ManufacturingStreams.OverheadRuleDirectory(company))?.Keys ?? [];
                var found = new List<OverheadRuleVersion>();
                foreach (var key in keys)
                {
                    var rule = reads.Get<OverheadRuleState>(StreamId.For(ManufacturingStreams.OverheadRuleCategory, key));
                    if (rule?.Versions.Where(v => v.ValidFrom <= Date).MaxBy(v => v.ValidFrom) is { } valid)
                    {
                        found.Add(valid);
                    }
                }

                rules = found;
            }

            return rules;
        }

        private static void Add(decimal[] sum, CostElements elements, decimal quantity)
        {
            sum[0] += quantity * elements.Material;
            sum[1] += quantity * elements.MaterialOverhead;
            sum[2] += quantity * elements.Labour;
            sum[3] += quantity * elements.Machine;
            sum[4] += quantity * elements.ManufacturingOverhead;
            sum[5] += quantity * elements.Subcontracting;
        }

        private static bool SameSheet(CostSheet? a, CostSheet b) =>
            a is not null && a.Components.SequenceEqual(b.Components) && a.Operations.SequenceEqual(b.Operations);
    }
}
