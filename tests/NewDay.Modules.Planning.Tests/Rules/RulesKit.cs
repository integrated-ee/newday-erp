using System.Collections.Concurrent;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Planning.Tests.PlanningKit;

namespace NewDay.Modules.Planning.Tests.Rules;

/// <summary>A planning kernel with G-RULES installed and the spy its providers record into.</summary>
public sealed record ToyWorld(InMemoryKernel Kernel, GPlanDocs Docs, PlanningRuleSpy Spy, string? So3 = null);

/// <summary>
/// The givens of docs/specs/planning-extensions.md on PlanningKit: G-PLAN with G-RULES (<see cref="PlanningRuleToys"/>)
/// installed after the planning modules, the scenarios MRP10, MRP20 and MRP23 named by PX scenarios, bindings by person P
/// (<c>rule-binding.set</c>), and plan reads whose <see cref="ReadScope.Rules"/> is a rule session over the kernel, as
/// the host gives every read scope (rule-bindings RBE4). <see cref="PlanningKit.ScopeOf"/> leaves <c>Rules</c> null,
/// which is built-in without bindings (rule-bindings decision 13), so the existing planning suite reads unchanged.
/// </summary>
public static class RulesKit
{
    /// <summary>Person P (setup.admin) in Demo OÜ: the planning kit's context.</summary>
    public static CommandContext P => TestContexts.Default;

    public static GPlanOptions WithToys(PlanningRuleSpy spy, GPlanOptions? options = null, bool prefetch = true)
    {
        var o = options ?? new GPlanOptions();
        return o with { ExtraModules = [new PlanningRuleToys(spy, prefetch), .. o.ExtraModules] };
    }

    /// <summary>G-PLAN with G-RULES: MRP10's given.</summary>
    public static ToyWorld Mrp10(GPlanOptions? options = null)
    {
        var spy = new PlanningRuleSpy();
        var (k, d) = GPlan(WithToys(spy, options));
        return new ToyWorld(k, d, spy);
    }

    /// <summary>MRP20's given with G-RULES: MO-2's reservation for no lot, SO-3 COIL-1000 30 requested 9 Dec.</summary>
    public static ToyWorld Mrp20()
    {
        var spy = new PlanningRuleSpy();
        var (k, d) = GPlan(WithToys(spy, new GPlanOptions { Mo2LotReservation = false }));
        var so3 = ReleasedSale(k, Coil1000, 30m, Dec(9));
        return new ToyWorld(k, d, spy, so3);
    }

    /// <summary>MRP23's given with G-RULES: COIL-1000 safety stock 40 and SO-3 C1 COIL-1000 80 requested 20 Dec.</summary>
    public static ToyWorld Mrp23(GPlanOptions? options = null)
    {
        var spy = new PlanningRuleSpy();
        var (k, d) = GPlan(WithToys(spy, options), GPlanParameter(Coil1000, p => p with { SafetyStock = 40m }));
        var so3 = ReleasedSale(k, Coil1000, 80m, Dec(20));
        return new ToyWorld(k, d, spy, so3);
    }

    /// <summary>MRP23's given without G-RULES (the reference plan).</summary>
    public static (InMemoryKernel Kernel, GPlanDocs Docs, string So3) Mrp23Plain()
    {
        var (k, d) = GPlan(more: GPlanParameter(Coil1000, p => p with { SafetyStock = 40m }));
        var so3 = ReleasedSale(k, Coil1000, 80m, Dec(20));
        return (k, d, so3);
    }

    /// <summary>MRP23's rows (docs/specs/planning.md MRP23), as <see cref="PlanningKit.RowText"/>.</summary>
    public static string[] Mrp23Rows(GPlanDocs d, string so3) =>
    [
        $"{Coil1000} safety-stock - 2026-12-07 40: stock K-22 24, stock K-23 7, incoming {d.Po2}/1 2026-12-16 9 late => late",
        $"{Coil1000} production-component {d.Mo2}/1 2026-12-08 6: reserved K-22 6 => covered",
        $"{Coil1000} sales-line {so3}/1 2026-12-20 80: incoming {d.Po2}/1 2026-12-16 21, proposed P-1 59 => proposed",
    ];

    /// <summary>MRP23's proposal P-1: V1, 60, excess 1, order 13 Dec, due 20 Dec.</summary>
    public static string[] Mrp23Proposals(string so3) =>
        [$"P-1 purchase {Coil1000} {V1Name} 16.5 EUR q=60 excess=1 order 2026-12-13 due 2026-12-20 for [{so3}/1 59]"];

    /// <summary>P binds <paramref name="slot"/> to <paramref name="provider"/>; the command must commit.</summary>
    public static void Bind(InMemoryKernel kernel, string slot, string provider, CommandContext? context = null) =>
        Run(kernel, new SetRuleBinding(Id(), slot, provider), context ?? P);

    /// <summary>Sets <c>toy-preferred-vendor/{company}:{item}</c>.</summary>
    public static void Prefer(InMemoryKernel kernel, string item, Guid vendor, CommandContext? context = null) =>
        Run(kernel, new SetToyPreferredVendor(Id(), item, vendor), context ?? P);

    /// <summary>A read scope of the company whose <see cref="ReadScope.Rules"/> is a session over <paramref name="kernel"/> (or <paramref name="ruleStore"/>).</summary>
    public static ReadScope RuleScope(InMemoryKernel kernel, IStateStore? ruleStore = null, CompanyId? company = null, ModuleCatalog? catalog = null)
    {
        var context = P with { Company = company ?? P.Company };
        return ScopeOf(kernel, AsOf, company: company) with { Rules = ReadSideRules.For(catalog ?? kernel.Catalog, ruleStore ?? kernel, context) };
    }

    public static PlanRequest Request(string items, string location = Plant) => new(location, items.Split(','), AsOf);

    /// <summary>The plan of <paramref name="items"/> read with the company's rules; checked as <see cref="PlanningKit.PlanAsync"/>.</summary>
    public static Task<Plan> RulePlanAsync(InMemoryKernel kernel, string items, IStateStore? ruleStore = null, CompanyId? company = null) =>
        PlanInAsync(RuleScope(kernel, ruleStore, company), Request(items));

    /// <summary>The refusal of a plan read with the company's rules: a typed <see cref="QueryRefusedException"/> (erratum PXE2).</summary>
    public static async Task<TypedError> RuleRefusedAsync(InMemoryKernel kernel, string items, IStateStore? ruleStore = null)
    {
        var refused = await Assert.ThrowsAsync<QueryRefusedException>(() => PlanningReads.PlanAsync(RuleScope(kernel, ruleStore), Request(items), PlanningKit.Ct));
        return refused.Error;
    }

    /// <summary>A page of a plan query read with the company's rules.</summary>
    public static Task<QueryPage> RulePageAsync(InMemoryKernel kernel, string query, IReadOnlyDictionary<string, string> filters, string? after = null, int limit = 100) =>
        QueryOf(kernel, query).Read(RuleScope(kernel), new QueryRequest(filters, after, limit), PlanningKit.Ct);

    /// <summary>The refusal of a plan query page read with the company's rules.</summary>
    public static async Task<TypedError> RulePageRefusedAsync(InMemoryKernel kernel, string query, IReadOnlyDictionary<string, string> filters, string? after = null, int limit = 100)
    {
        var refused = await Assert.ThrowsAsync<QueryRefusedException>(() => RulePageAsync(kernel, query, filters, after, limit));
        return refused.Error;
    }

    public static string? ArgOf(TypedError error, string name) => error.Args?.GetValueOrDefault(name);

    /// <summary>Checks a <c>kernel.rule-*</c> refusal: code, slot and provider (rule-bindings §5: field null).</summary>
    public static void AssertRuleRefusal(TypedError error, string code, string slot, string provider)
    {
        Assert.True(error.Code == code, $"Expected {code}, got {ErrorText(error)}");
        Assert.Equal(slot, ArgOf(error, "slot"));
        Assert.Equal(provider, ArgOf(error, "provider"));
        Assert.Null(error.Field);
    }
}

/// <summary>A state store that records which streams a read took through <see cref="GetStateAsync"/>, and how often.</summary>
public sealed class StreamRecordingStore(IStateStore inner) : IStateStore
{
    private readonly ConcurrentDictionary<string, int> _gets = new(StringComparer.Ordinal);

    /// <summary>Reads per stream (<c>category/key</c>).</summary>
    public IReadOnlyDictionary<string, int> Gets => _gets;

    /// <summary>The streams of <paramref name="category"/> read, each with its read count.</summary>
    public IReadOnlyDictionary<string, int> Of(string category) =>
        _gets.Where(g => g.Key.StartsWith(category + "/", StringComparison.Ordinal)).ToDictionary(g => g.Key, g => g.Value, StringComparer.Ordinal);

    public Task<StateRow?> GetStateAsync(TenantId tenant, StreamId stream, CancellationToken cancellationToken = default)
    {
        _gets.AddOrUpdate(stream.ToString(), 1, (_, n) => n + 1);
        return inner.GetStateAsync(tenant, stream, cancellationToken);
    }

    public Task<IReadOnlyList<StateRow>> ListStatesAsync(TenantId tenant, string category, string keyPrefix, string? after, int limit, CancellationToken cancellationToken = default) =>
        inner.ListStatesAsync(tenant, category, keyPrefix, after, limit, cancellationToken);

    public Task<IReadOnlyList<ListIndexRow>> ListIndexAsync(TenantId tenant, ListIndexRead read, CancellationToken cancellationToken = default) =>
        inner.ListIndexAsync(tenant, read, cancellationToken);

    public Task<long?> LastNumberAsync(TenantId tenant, CompanyId company, string series, CancellationToken cancellationToken = default) =>
        inner.LastNumberAsync(tenant, company, series, cancellationToken);
}
