using System.Collections.Concurrent;
using NewDay.Kernel;

namespace NewDay.Modules.Planning.Tests.Rules;

/// <summary>One call of a toy rule provider: its request, the result before it and its answer.</summary>
public sealed record ToyAsk(string Provider, object Request, object Previous, object? Result);

/// <summary>Counts and records every call of the toy providers of <see cref="PlanningRuleToys"/>.</summary>
public sealed class PlanningRuleSpy
{
    private readonly ConcurrentQueue<ToyAsk> _asks = new();
    private readonly ConcurrentDictionary<string, int> _prefetches = new(StringComparer.Ordinal);

    /// <summary>Every provider call, in call order.</summary>
    public IReadOnlyList<ToyAsk> Asks => [.. _asks];

    /// <summary>Calls of one provider (prefetch calls not included).</summary>
    public int this[string provider] => _asks.Count(a => a.Provider == provider);

    /// <summary>Calls of every toy provider together.</summary>
    public int AllCalls => _asks.Count;

    /// <summary>Calls of one provider's prefetch.</summary>
    public int Prefetches(string provider) => _prefetches.GetValueOrDefault(provider);

    /// <summary>The calls of <paramref name="provider"/> whose request is a <typeparamref name="TRequest"/>, typed (other slots' calls are left out).</summary>
    public IReadOnlyList<(TRequest Request, TResult Previous, TResult? Result)> Of<TRequest, TResult>(string provider) =>
        [.. _asks.Where(a => a.Provider == provider && a.Request is TRequest).Select(a => ((TRequest)a.Request, (TResult)a.Previous, (TResult?)a.Result))];

    public void Hit(ToyAsk ask) => _asks.Enqueue(ask);

    public void Prefetched(string provider) => _prefetches.AddOrUpdate(provider, 1, (_, n) => n + 1);

    public void Reset()
    {
        _asks.Clear();
        _prefetches.Clear();
    }
}

/// <summary><c>toy.set-preferred-vendor</c>: saves <c>toy-preferred-vendor/{company}:{item}</c>.</summary>
[ContractName("toy.set-preferred-vendor")]
public sealed record SetToyPreferredVendor(Guid CommandId, string ItemNo, Guid VendorId) : Command(CommandId);

/// <summary>The state of <c>toy-preferred-vendor/{company}:{item}</c>.</summary>
public sealed record ToyPreferredVendorState(Guid VendorId);

/// <summary><c>toy.set-vendor-note</c>: saves <c>toy-vendor-note/{company}:{item}:{index}</c>.</summary>
[ContractName("toy.set-vendor-note")]
public sealed record SetToyVendorNote(Guid CommandId, string ItemNo, int Index, string Note) : Command(CommandId);

/// <summary>The state of <c>toy-vendor-note/{company}:{item}:{index}</c>.</summary>
public sealed record ToyVendorNoteState(string Note);

/// <summary>
/// G-RULES of docs/specs/planning-extensions.md: the test module <c>toy.planning-rules</c> with the rule providers the
/// scenarios name, plus test-only providers (erratum PXE10): <c>toy.sourcing-throws</c> (PX26) and the recorders
/// <c>toy.record-sourcing</c>, <c>toy.record-demands</c>, <c>toy.record-supplies</c>, <c>toy.record-lots</c>, which
/// answer <c>previous</c> (PX15, PX24). Every provider records its calls in a <see cref="PlanningRuleSpy"/>. With
/// <paramref name="prefetch"/> false, <c>toy.preferred-vendor</c> and <c>toy.preferred-vendor-3</c> have no prefetch
/// (PX103: the same answers without prefetches).
/// </summary>
public sealed class PlanningRuleToys(PlanningRuleSpy spy, bool prefetch = true) : IModule
{
    public const string ModuleName = "toy.planning-rules";

    public const string ThrowSecret = "secret planning provider detail 41c9";

    public const string PreferredVendorCategory = "toy-preferred-vendor";

    public const string VendorNoteCategory = "toy-vendor-note";

    /// <summary>G-SOURCING's second vendor (orders.md V2 "Supplier Inc").</summary>
    public static Guid V2 => PlanningKit.V2;

    /// <summary>The providers of G-RULES whose results pass their slot's check on every input.</summary>
    public static readonly (string Slot, string Provider)[] Valid =
    [
        (PlanningRules.SourcingChoiceSlot, "toy.prefer-v2"),
        (PlanningRules.SourcingChoiceSlot, "toy.decline"),
        (PlanningRules.SourcingChoiceSlot, "toy.preferred-vendor"),
        (PlanningRules.DemandOrderSlot, "toy.sales-first"),
        (PlanningRules.SupplyOrderSlot, "toy.reverse-lots"),
        (PlanningRules.LotSizeSlot, "toy.exact"),
    ];

    /// <summary>The providers of G-RULES (and PX26) that may fail.</summary>
    public static readonly (string Slot, string Provider)[] Invalid =
    [
        (PlanningRules.SourcingChoiceSlot, "toy.index-out"),
        (PlanningRules.SourcingChoiceSlot, "toy.sourcing-throws"),
        (PlanningRules.DemandOrderSlot, "toy.demand-dup"),
        (PlanningRules.SupplyOrderSlot, "toy.supply-drop"),
        (PlanningRules.LotSizeSlot, "toy.short"),
        (PlanningRules.LotSizeSlot, "toy.huge"),
        (PlanningRules.LotSizeSlot, "toy.half-batch"),
    ];

    /// <summary>G-RULES' <c>toy.join-any</c> (C1, #610): the last candidate, whatever <c>JoinDraftOrders</c> and the window.</summary>
    public const string JoinAny = "toy.join-any";

    /// <summary>G-RULES' <c>toy.join-never</c> (C1): <c>null</c>.</summary>
    public const string JoinNever = "toy.join-never";

    /// <summary>G-RULES' <c>toy.join-out</c> (C1): <c>Candidates.Count</c>, which the check refuses.</summary>
    public const string JoinOut = "toy.join-out";

    /// <summary>Test-only (as erratum PXE10's recorders): records each draft-order-join request and answers <c>previous</c>, the built-in's answer.</summary>
    public const string RecordJoin = "toy.record-join";

    /// <summary>G-RULES' <c>toy.sourcing-minimum</c> (#600).</summary>
    public const string SourcingMinimum = "toy.sourcing-minimum";

    /// <summary>
    /// <c>toy.sourcing-minimum</c>: when <c>SourcingMinimumQuantity</c> is set, <c>Served</c> raised to the sourcing's
    /// minimum when it is &gt; 0, else to <c>ItemMinimumQuantity</c>, then up to a whole <c>OrderMultiple</c>, batches null;
    /// otherwise <c>previous</c>.
    /// </summary>
    public static LotSize SourcingMinimumSize(LotSizeRequest request, LotSize previous)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.SourcingMinimumQuantity is not { } sourcingMinimum)
        {
            return previous;
        }

        var quantity = Math.Max(request.Served, sourcingMinimum > 0m ? sourcingMinimum : request.ItemMinimumQuantity);
        if (request.OrderMultiple > 0m)
        {
            quantity = Math.Ceiling(quantity / request.OrderMultiple) * request.OrderMultiple;
        }

        return new LotSize(quantity, null);
    }

    public static StreamId PreferredVendor(CompanyId company, string item) =>
        StreamId.For(PreferredVendorCategory, company.Value.ToString("D") + ":" + item);

    public static StreamId VendorNote(CompanyId company, string item, int index) =>
        StreamId.For(VendorNoteCategory, company.Value.ToString("D") + ":" + item + ":" + index.ToString(System.Globalization.CultureInfo.InvariantCulture));

    public string Name => ModuleName;

    private static IReadOnlyDictionary<string, string> T(string en) => ModuleTexts.Of(en, en);

    private static RuleProviderDefinition Def(string name, string title) => new(name, T(title), T(title + "."));

    public void Register(IModuleBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder
            .Record<ToyPreferredVendorState>(PreferredVendorCategory)
            .Record<ToyVendorNoteState>(VendorNoteCategory)
            .Handle<SetToyPreferredVendor>((c, reads) => Decision.Save(PreferredVendor(reads.Context.Company, c.ItemNo), new ToyPreferredVendorState(c.VendorId)))
            .Handle<SetToyVendorNote>((c, reads) => Decision.Save(VendorNote(reads.Context.Company, c.ItemNo, c.Index), new ToyVendorNoteState(c.Note)))

            // planning.sourcing-choice
            .Rule(PlanningRules.Sourcing, Def("toy.prefer-v2", "Prefer V2"), new Sourcing(spy, "toy.prefer-v2", (r, p, _) =>
                FirstOf(r, V2) is { } i ? new SourcingChoice(i) : p))
            .Rule(PlanningRules.Sourcing, Def("toy.decline", "Decline"), new Sourcing(spy, "toy.decline", (_, _, _) => new SourcingChoice(null)))
            .Rule(PlanningRules.Sourcing, Def("toy.index-out", "Index out"), new Sourcing(spy, "toy.index-out", (r, _, _) => new SourcingChoice(r.Candidates.Count)))
            .Rule(PlanningRules.Sourcing, Def("toy.sourcing-throws", "Throws"), new Sourcing(spy, "toy.sourcing-throws", (_, _, _) => throw new InvalidOperationException(ThrowSecret)))
            .Rule(PlanningRules.Sourcing, Def("toy.preferred-vendor", "Preferred vendor"), prefetch ? new PreferredPrefetching(spy, "toy.preferred-vendor", 1) : new Preferred(spy, "toy.preferred-vendor", 1))
            .Rule(PlanningRules.Sourcing, Def("toy.preferred-vendor-3", "Preferred vendor with notes"), prefetch ? new PreferredPrefetching(spy, "toy.preferred-vendor-3", 3) : new Preferred(spy, "toy.preferred-vendor-3", 3))
            .Rule(PlanningRules.Sourcing, Def("toy.record-sourcing", "Record sourcing"), new Sourcing(spy, "toy.record-sourcing", (_, p, _) => p))

            // planning.demand-order
            .Rule(PlanningRules.Demands, Def("toy.sales-first", "Sales first"), new Demands(spy, "toy.sales-first", (r, p) =>
                new DemandOrder([.. p.Order.Where(i => r.Demands[i].Kind == RequirementKind.SalesLine), .. p.Order.Where(i => r.Demands[i].Kind != RequirementKind.SalesLine)])))
            .Rule(PlanningRules.Demands, Def("toy.demand-dup", "Duplicate demand"), new Demands(spy, "toy.demand-dup", (_, p) =>
            {
                var order = p.Order.ToArray();
                if (order.Length > 0)
                {
                    order[^1] = order[0];
                }

                return new DemandOrder(order);
            }))
            .Rule(PlanningRules.Demands, Def("toy.record-demands", "Record demands"), new Demands(spy, "toy.record-demands", (_, p) => p))

            // planning.supply-order
            .Rule(PlanningRules.Supplies, Def("toy.reverse-lots", "Reverse lots"), new Supplies(spy, "toy.reverse-lots", (r, p) =>
                new SupplyOrder([.. p.Order.Where(i => r.Supplies[i].Source == CoverageSource.Stock).Reverse(), .. p.Order.Where(i => r.Supplies[i].Source != CoverageSource.Stock)])))
            .Rule(PlanningRules.Supplies, Def("toy.supply-drop", "Drop a supply"), new Supplies(spy, "toy.supply-drop", (_, p) => new SupplyOrder([.. p.Order.Take(Math.Max(0, p.Order.Count - 1))])))
            .Rule(PlanningRules.Supplies, Def("toy.record-supplies", "Record supplies"), new Supplies(spy, "toy.record-supplies", (_, p) => p))

            // planning.lot-size
            .Rule(PlanningRules.LotSizing, Def("toy.exact", "Exact"), new Lots(spy, "toy.exact", (r, p) => r.OutputPerBatch is null ? new LotSize(r.Served, null) : p))
            .Rule(PlanningRules.LotSizing, Def("toy.short", "Short"), new Lots(spy, "toy.short", (r, p) => p with { Quantity = r.Served - 1m }))
            .Rule(PlanningRules.LotSizing, Def("toy.half-batch", "Half batch"), new Lots(spy, "toy.half-batch", (r, p) => r.OutputPerBatch is not null && p.Batches is { } b ? p with { Batches = b - 0.5m } : p))
            .Rule(PlanningRules.LotSizing, Def("toy.huge", "Huge"), new Lots(spy, "toy.huge", (_, p) => p with { Quantity = 100_000_000_000_000_000_000m }))
            .Rule(PlanningRules.LotSizing, Def("toy.record-lots", "Record lots"), new Lots(spy, "toy.record-lots", (_, p) => p))

            // #600 (planning-extensions "planning.lot-size and the two minimums"): the sourcing's minimum wins, as before #600.
            .Rule(PlanningRules.LotSizing, Def(SourcingMinimum, "Sourcing minimum"), new Lots(spy, SourcingMinimum, SourcingMinimumSize))

            // C1 (#610, planning-extensions "C1: planning.draft-order-join"): the last candidate whatever JoinDraftOrders
            // and the window; never; one past the last (invalid); and the test-only recorder answering previous.
            .Rule(PlanningRules.DraftOrderJoins, Def(JoinAny, "Join any"), new Joins(spy, JoinAny, (r, _) => new DraftOrderJoin(r.Candidates.Count == 0 ? null : r.Candidates.Count - 1)))
            .Rule(PlanningRules.DraftOrderJoins, Def(JoinNever, "Join never"), new Joins(spy, JoinNever, (_, _) => new DraftOrderJoin(null)))
            .Rule(PlanningRules.DraftOrderJoins, Def(JoinOut, "Join out"), new Joins(spy, JoinOut, (r, _) => new DraftOrderJoin(r.Candidates.Count)))
            .Rule(PlanningRules.DraftOrderJoins, Def(RecordJoin, "Record joins"), new Joins(spy, RecordJoin, (_, p) => p));

        // X3 (#549): the cut providers and toy.prefer-v1 (planning-extensions.md "Givens (X3)").
        CutRules.CutRuleToys.Register(builder, spy, prefetch);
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

    private sealed class Sourcing(PlanningRuleSpy spy, string name, Func<SourcingChoiceRequest, SourcingChoice, IReadContext, SourcingChoice> answer)
        : IChainedProvider<SourcingChoiceRequest, SourcingChoice>
    {
        public SourcingChoice Provide(SourcingChoiceRequest request, SourcingChoice previous, IReadContext reads)
        {
            SourcingChoice? result = null;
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

    /// <summary>
    /// <c>toy.preferred-vendor</c> (one stream per item) and <c>toy.preferred-vendor-3</c> (also the notes :1 and :2):
    /// the record's vendor's first candidate, else <c>previous</c>.
    /// </summary>
    private class Preferred(PlanningRuleSpy spy, string name, int streams) : IChainedProvider<SourcingChoiceRequest, SourcingChoice>
    {
        protected PlanningRuleSpy Spy => spy;

        protected string ProviderName => name;

        protected IReadOnlyList<StreamId> Streams(SourcingChoiceRequest request) =>
            [PreferredVendor(request.Company, request.ItemNo), .. Enumerable.Range(1, streams - 1).Select(i => VendorNote(request.Company, request.ItemNo, i))];

        public SourcingChoice Provide(SourcingChoiceRequest request, SourcingChoice previous, IReadContext reads)
        {
            SourcingChoice? result = null;
            try
            {
                var preferred = reads.Get<ToyPreferredVendorState>(PreferredVendor(request.Company, request.ItemNo));
                for (var i = 1; i < streams; i++)
                {
                    _ = reads.Get<ToyVendorNoteState>(VendorNote(request.Company, request.ItemNo, i));
                }

                result = preferred is not null && FirstOf(request, preferred.VendorId) is { } index ? new SourcingChoice(index) : previous;
                return result;
            }
            finally
            {
                spy.Hit(new ToyAsk(name, request, previous, result));
            }
        }
    }

    private sealed class PreferredPrefetching(PlanningRuleSpy spy, string name, int streams) : Preferred(spy, name, streams), IRulePrefetch<SourcingChoiceRequest>
    {
        public IReadOnlyList<StreamId> Prefetch(SourcingChoiceRequest request)
        {
            Spy.Prefetched(ProviderName);
            return Streams(request);
        }
    }

    private sealed class Demands(PlanningRuleSpy spy, string name, Func<DemandOrderRequest, DemandOrder, DemandOrder> answer) : IChainedProvider<DemandOrderRequest, DemandOrder>
    {
        public DemandOrder Provide(DemandOrderRequest request, DemandOrder previous, IReadContext reads)
        {
            var result = answer(request, previous);
            spy.Hit(new ToyAsk(name, request, previous, result));
            return result;
        }
    }

    private sealed class Supplies(PlanningRuleSpy spy, string name, Func<SupplyOrderRequest, SupplyOrder, SupplyOrder> answer) : IChainedProvider<SupplyOrderRequest, SupplyOrder>
    {
        public SupplyOrder Provide(SupplyOrderRequest request, SupplyOrder previous, IReadContext reads)
        {
            var result = answer(request, previous);
            spy.Hit(new ToyAsk(name, request, previous, result));
            return result;
        }
    }

    private sealed class Joins(PlanningRuleSpy spy, string name, Func<DraftOrderJoinRequest, DraftOrderJoin, DraftOrderJoin> answer) : IChainedProvider<DraftOrderJoinRequest, DraftOrderJoin>
    {
        public DraftOrderJoin Provide(DraftOrderJoinRequest request, DraftOrderJoin previous, IReadContext reads)
        {
            var result = answer(request, previous);
            spy.Hit(new ToyAsk(name, request, previous, result));
            return result;
        }
    }

    private sealed class Lots(PlanningRuleSpy spy, string name, Func<LotSizeRequest, LotSize, LotSize> answer) : IChainedProvider<LotSizeRequest, LotSize>
    {
        public LotSize Provide(LotSizeRequest request, LotSize previous, IReadContext reads)
        {
            var result = answer(request, previous);
            spy.Hit(new ToyAsk(name, request, previous, result));
            return result;
        }
    }
}
