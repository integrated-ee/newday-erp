using NewDay.Kernel;
using NewDay.Modules.Planning.Tests.Rules;

namespace NewDay.Modules.Planning.Tests.CutRules;

/// <summary><c>toy.set-preferred-coil</c>: saves <c>toy-preferred-coil/{company}:{item}</c> (a lot of the cut item's materials).</summary>
[ContractName("toy.set-preferred-coil")]
public sealed record SetToyPreferredCoil(Guid CommandId, string ItemNo, string Lot) : Command(CommandId);

/// <summary>The state of <c>toy-preferred-coil/{company}:{item}</c>.</summary>
public sealed record ToyPreferredCoilState(string Lot);

/// <summary><c>toy.set-coil-note</c>: saves <c>toy-coil-note/{company}:{lot}</c>.</summary>
[ContractName("toy.set-coil-note")]
public sealed record SetToyCoilNote(Guid CommandId, string Lot, string Note) : Command(CommandId);

/// <summary>The state of <c>toy-coil-note/{company}:{lot}</c>.</summary>
public sealed record ToyCoilNoteState(string Note);

/// <summary>
/// The X3 providers of G-RULES (docs/specs/planning-extensions.md "Givens (X3)"), registered by <c>toy.planning-rules</c>
/// (<see cref="PlanningRuleToys"/>): <c>toy.cut-cheapest</c>, <c>toy.cut-by-supply-rank</c>, <c>toy.cut-drop</c>,
/// <c>toy.cut-throws</c>, <c>toy.cut-preferred-coil</c> (prefetch: its one record; none with <c>prefetch: false</c>),
/// <c>toy.cut-coil-notes</c> (no prefetch), <c>toy.record-cuts</c> (answers <c>previous</c>, recorded) and the sourcing
/// provider <c>toy.prefer-v1</c>. Every call is recorded in the <see cref="PlanningRuleSpy"/>. The cut providers are
/// registered on <see cref="PlanningRules.CutCandidates"/>.
/// </summary>
public static class CutRuleToys
{
    public const string PreferredCoilCategory = "toy-preferred-coil";

    public const string CoilNoteCategory = "toy-coil-note";

    public const string Cheapest = "toy.cut-cheapest";
    public const string BySupplyRank = "toy.cut-by-supply-rank";
    public const string Drop = "toy.cut-drop";
    public const string Throws = "toy.cut-throws";
    public const string PreferredCoil = "toy.cut-preferred-coil";
    public const string CoilNotes = "toy.cut-coil-notes";
    public const string RecordCuts = "toy.record-cuts";
    public const string PreferV1 = "toy.prefer-v1";

    public const string ThrowSecret = "secret cut provider detail 7d02";

    /// <summary>The cut providers whose answers pass the slot's check on every input (PX107).</summary>
    public static readonly string[] ValidCut = [Cheapest, BySupplyRank, PreferredCoil, CoilNotes, RecordCuts];

    public static StreamId PreferredCoilOf(CompanyId company, string item) =>
        StreamId.For(PreferredCoilCategory, company.Value.ToString("D") + ":" + item);

    public static StreamId CoilNoteOf(CompanyId company, string lot) =>
        StreamId.For(CoilNoteCategory, company.Value.ToString("D") + ":" + lot);

    private static IReadOnlyDictionary<string, string> T(string en) => ModuleTexts.Of(en, en);

    private static RuleProviderDefinition Def(string name, string title) => new(name, T(title), T(title + "."));

    /// <summary>Adds the X3 records, commands and providers to <c>toy.planning-rules</c>.</summary>
    public static IModuleBuilder Register(IModuleBuilder builder, PlanningRuleSpy spy, bool prefetch)
    {
        builder
            .Record<ToyPreferredCoilState>(PreferredCoilCategory)
            .Record<ToyCoilNoteState>(CoilNoteCategory)
            .Handle<SetToyPreferredCoil>((c, reads) => Decision.Save(PreferredCoilOf(reads.Context.Company, c.ItemNo), new ToyPreferredCoilState(c.Lot)))
            .Handle<SetToyCoilNote>((c, reads) => Decision.Save(CoilNoteOf(reads.Context.Company, c.Lot), new ToyCoilNoteState(c.Note)))
            .Rule(PlanningRules.Sourcing, Def(PreferV1, "Prefer V1"), new Sourcing(spy, PreferV1, (r, p) => FirstOf(r, Manufacturing.Tests.ManufacturingTestData.V1) is { } i ? new SourcingChoice(i) : p));

        var slot = PlanningRules.CutCandidates;
        return builder
            .Rule(slot, Def(Cheapest, "Cheapest cut"), new Cut(spy, Cheapest, (r, p, _) => new CutCandidateOrder(ByCost(r, p))))
            .Rule(slot, Def(BySupplyRank, "Cut by supply rank"), new Cut(spy, BySupplyRank, (r, p, _) => new CutCandidateOrder(r.Stage == CutStage.Coils ? BySupply(r, p) : p.Order)))
            .Rule(slot, Def(Drop, "Drop a candidate"), new Cut(spy, Drop, (_, p, _) => new CutCandidateOrder([.. p.Order.Take(Math.Max(0, p.Order.Count - 1))])))
            .Rule(slot, Def(Throws, "Throws"), new Cut(spy, Throws, (_, _, _) => throw new InvalidOperationException(ThrowSecret)))
            .Rule(slot, Def(PreferredCoil, "Preferred coil"), prefetch ? new PreferredPrefetching(spy) : new Preferred(spy))
            .Rule(slot, Def(CoilNotes, "Coil notes"), new Cut(spy, CoilNotes, (r, p, reads) =>
            {
                foreach (var lot in r.Candidates.Where(c => c.Source == CutSourceKind.Lot && c.Lot is not null).Select(c => c.Lot!).Distinct(StringComparer.Ordinal))
                {
                    _ = reads.Get<ToyCoilNoteState>(CoilNoteOf(r.Company, lot));
                }

                return p;
            }))
            .Rule(slot, Def(RecordCuts, "Record cuts"), new Cut(spy, RecordCuts, (_, p, _) => p));
    }

    private static int? FirstOf(SourcingChoiceRequest request, Guid vendor)
    {
        for (var i = 0; i < request.Candidates.Count; i++)
        {
            if (request.Candidates[i].VendorId == vendor)
            {
                return i;
            }
        }

        return null;
    }

    /// <summary><c>toy.cut-cheapest</c>: by <c>CostPerUnit</c>, unknown last; ties in <c>previous</c> order (a stable sort).</summary>
    public static IReadOnlyList<int> ByCost(CutCandidateOrderRequest request, CutCandidateOrder previous) =>
        [.. previous.Order.OrderBy(i => request.Candidates[i].CostPerUnit is null ? 1 : 0).ThenBy(i => request.Candidates[i].CostPerUnit ?? 0m)];

    /// <summary><c>toy.cut-by-supply-rank</c> at stage <c>coils</c>: class rank, then <c>SupplyRank</c> (null last); ties in <c>previous</c> order.</summary>
    public static IReadOnlyList<int> BySupply(CutCandidateOrderRequest request, CutCandidateOrder previous) =>
        [.. previous.Order
            .OrderBy(i => (int)request.Candidates[i].Class)
            .ThenBy(i => request.Candidates[i].SupplyRank is null ? 1 : 0)
            .ThenBy(i => request.Candidates[i].SupplyRank ?? 0)];

    private sealed class Sourcing(PlanningRuleSpy spy, string name, Func<SourcingChoiceRequest, SourcingChoice, SourcingChoice> answer)
        : IChainedProvider<SourcingChoiceRequest, SourcingChoice>
    {
        public SourcingChoice Provide(SourcingChoiceRequest request, SourcingChoice previous, IReadContext reads)
        {
            var result = answer(request, previous);
            spy.Hit(new ToyAsk(name, request, previous, result));
            return result;
        }
    }

    private sealed class Cut(PlanningRuleSpy spy, string name, Func<CutCandidateOrderRequest, CutCandidateOrder, IReadContext, CutCandidateOrder> answer)
        : IChainedProvider<CutCandidateOrderRequest, CutCandidateOrder>
    {
        public CutCandidateOrder Provide(CutCandidateOrderRequest request, CutCandidateOrder previous, IReadContext reads)
        {
            CutCandidateOrder? result = null;
            try
            {
                result = answer(request, previous, reads);
                return result;
            }
            finally
            {
                spy.Hit(new ToyAsk(name, request, previous, result));
            }
        }
    }

    /// <summary><c>toy.cut-preferred-coil</c>: the entries of the lot in <c>toy-preferred-coil/{company}:{ItemNo}</c> first, then <c>previous</c>.</summary>
    private class Preferred(PlanningRuleSpy spy) : IChainedProvider<CutCandidateOrderRequest, CutCandidateOrder>
    {
        protected PlanningRuleSpy Spy => spy;

        public CutCandidateOrder Provide(CutCandidateOrderRequest request, CutCandidateOrder previous, IReadContext reads)
        {
            CutCandidateOrder? result = null;
            try
            {
                var preferred = reads.Get<ToyPreferredCoilState>(PreferredCoilOf(request.Company, request.ItemNo));
                result = preferred is null
                    ? previous
                    : new CutCandidateOrder([.. previous.Order.Where(i => request.Candidates[i].Lot == preferred.Lot), .. previous.Order.Where(i => request.Candidates[i].Lot != preferred.Lot)]);
                return result;
            }
            finally
            {
                spy.Hit(new ToyAsk(PreferredCoil, request, previous, result));
            }
        }
    }

    private sealed class PreferredPrefetching(PlanningRuleSpy spy) : Preferred(spy), IRulePrefetch<CutCandidateOrderRequest>
    {
        public IReadOnlyList<StreamId> Prefetch(CutCandidateOrderRequest request)
        {
            Spy.Prefetched(PreferredCoil);
            return [PreferredCoilOf(request.Company, request.ItemNo)];
        }
    }
}
