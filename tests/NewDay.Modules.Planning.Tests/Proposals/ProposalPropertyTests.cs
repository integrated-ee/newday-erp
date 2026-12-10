using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Manufacturing.Tests.M2Data;
using static NewDay.Modules.Manufacturing.Tests.M3Data;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;
using static NewDay.Modules.Planning.Tests.PlanningKit;
using static NewDay.Modules.Planning.Tests.Proposals.ProposalKit;

namespace NewDay.Modules.Planning.Tests.Proposals;

/// <summary>
/// The P3 invariants of docs/specs/planning.md ("Invariants": Cut feasibility, No writes, Supersession) and
/// planning-extensions PX105 (one acceptance path), over random commands on copies of MRP51's state:
/// <list type="bullet">
/// <item>supersession: of the sets saved at a location with one acceptance version, at most one is accepted; the
/// acceptance stream counts the acceptances; only an acceptance draws order numbers, one per follow-up; the follow-up ids
/// are the derived ids; replaying the log gives the same set records;</item>
/// <item>cut feasibility: a saved cut is feasible exactly when an independent oracle of G-PLAN's lots says so, and a
/// refused one names the oracle's first broken rule;</item>
/// <item>PX105: saving with a basis and without one gives the same validation, the same stored proposals and the same
/// follow-ups, ids included.</item>
/// </list>
/// </summary>
public sealed class ProposalPropertyTests
{
    private static readonly Lazy<InMemoryKernel> Base = new(() => Mrp51().Kernel);

    /// <summary>A fresh copy of MRP51's state.</summary>
    private static InMemoryKernel Fresh() => Base.Value.Replay();

    /// <summary>The proposals a random set draws from (ids fixed per proposal, so subsets never clash).</summary>
    private static readonly ProposalInput[] Menu =
    [
        DoorP1("P-1"),
        BlankBFromK23("P-2"),
        CutProposal("P-3", "A", Dec(11), Dec(12), LotCut("K-21", 2m)),
        Purchase("P-4", Coil1000, V1, 30m, Dec(7), Dec(17), 16.00m, "EUR"),
        Purchase("P-5", Coil1000, V2, 30m, Dec(20), Jan(10), 16.20m, Usd),
        Purchase("P-6", Coil1000, null, 30m, Dec(7), Dec(17)),
        CutProposal("P-7", "B", Dec(18), Dec(19), PurchaseCut("P-4", 5m)),
        Production("P-8", Door, "1", Dec(15), Dec(16), quantity: 2m),
    ];

    private static readonly Gen<ProposalInput[]> Proposals =
        Gen.Int[1, (1 << Menu.Length) - 1].Select(mask => Menu.Where((_, i) => (mask & (1 << i)) != 0).ToArray());

    private abstract record Op;

    private sealed record SaveOp(ProposalInput[] Proposals, bool External, bool Store) : Op;

    private sealed record AcceptOp(int Set, bool ByAgent, int[] Subset) : Op;

    private sealed record DiscardOp(int Set) : Op;

    private static readonly Gen<Op> Ops = Gen.Frequency(
        (4, Gen.Select(Proposals, Gen.Bool, Gen.Int[0, 5]).Select(t => (Op)new SaveOp(t.Item1, t.Item2, t.Item3 == 0))),
        (3, Gen.Select(Gen.Int[0, 9], Gen.Int[0, 4], Gen.Int[0, 3].Array[0, 3]).Select(t => (Op)new AcceptOp(t.Item1, t.Item2 == 0, t.Item3))),
        (1, Gen.Int[0, 9].Select(i => (Op)new DiscardOp(i))));

    [Fact]
    public void Supersession_no_writes_and_replay_over_random_saves_acceptances_and_discards()
    {
        // [SCENARIO] Invariants: Supersession (MRP74b), No writes (MRP47, MRP70, MRP73), replay rebuilds identical state.
        var acceptances = 0;
        var saves = 0;
        Ops.Array[3, 10].Sample(
            ops =>
            {
                var k = Fresh();
                var mo = k.LastSequence(Company, MoSeries);
                var po = k.LastSequence(Company, "PO");
                var sets = new List<(string Id, ProposalInput[] Proposals)>();
                foreach (var op in ops)
                {
                    switch (op)
                    {
                        case SaveOp s:
                            var id = "R" + sets.Count.ToString(System.Globalization.CultureInfo.InvariantCulture);
                            var save = Save(s.Proposals, setId: id, location: s.Store ? Store : Plant, source: s.External ? "acme-aps" : null);
                            if (k.Execute(s.External ? AcmeAps : G, CommandPlan.Of(save)).Committed)
                            {
                                sets.Add((id, s.Proposals));
                            }

                            break;
                        case AcceptOp a when sets.Count > 0:
                            var (setId, proposals) = sets[a.Set % sets.Count];
                            IReadOnlyList<string>? ids = a.Subset.Length == 0 ? null : [.. a.Subset.Select(i => proposals[i % proposals.Length].Id).Distinct()];
                            var accepted = k.Execute(a.ByAgent ? G : P, CommandPlan.Of(new AcceptProposals(Id(), setId, ids)));
                            Assert.False(a.ByAgent && accepted.Committed, "An agent's acceptance committed.");
                            break;
                        case DiscardOp d when sets.Count > 0:
                            k.Execute(PWithReason("re-plan"), CommandPlan.Of(new DiscardProposals(Id(), sets[d.Set % sets.Count].Id)));
                            break;
                    }
                }

                var saved = LogOf<ProposalsSaved>(k);
                var accepts = LogOf<ProposalsAccepted>(k);
                Interlocked.Add(ref saves, saved.Length);
                Interlocked.Add(ref acceptances, accepts.Length);

                // Supersession: per location and acceptance version, at most one accepted set; each set accepted once.
                Assert.Equal(accepts.Length, accepts.Select(a => a.SetId).Distinct().Count());
                foreach (var group in saved.GroupBy(s => (s.LocationCode, s.AcceptanceVersion)))
                {
                    Assert.True(group.Count(s => accepts.Any(a => a.SetId == s.SetId)) <= 1, $"Two sets of {group.Key} were accepted.");
                }

                foreach (var location in new[] { Plant, Store })
                {
                    var here = saved.Where(s => s.LocationCode == location).Select(s => s.SetId).ToHashSet(StringComparer.Ordinal);
                    Assert.Equal(accepts.Count(a => here.Contains(a.SetId)), AcceptanceVersion(k, location));
                }

                // No writes: only acceptances draw order numbers, one per follow-up of their kind; the ids are derived.
                var followUps = accepts.SelectMany(a => a.FollowUps).ToArray();
                Assert.Equal(followUps.Count(f => f.Kind == ProposalKind.Production), k.LastSequence(Company, MoSeries) - mo);
                Assert.Equal(followUps.Count(f => f.Kind == ProposalKind.Purchase), k.LastSequence(Company, "PO") - po);
                foreach (var a in accepts)
                {
                    foreach (var f in a.FollowUps.Where(f => f.Kind == ProposalKind.Production))
                    {
                        Assert.Equal(ProductionFollowUp(a.SetId, Assert.Single(f.ProposalIds)), f.CommandId);
                    }
                }

                // Replay rebuilds identical state.
                var replayed = k.Replay();
                foreach (var s in saved)
                {
                    Assert.Equal(Json(k.Load(SetStream(s.SetId)).State), Json(replayed.Load(SetStream(s.SetId)).State));
                    Assert.Equal(k.Load(SetStream(s.SetId)).Version, replayed.Load(SetStream(s.SetId)).Version);
                }

                Assert.Equal((AcceptanceVersion(k), AcceptanceVersion(k, Store)), (AcceptanceVersion(replayed), AcceptanceVersion(replayed, Store)));
            },
            iter: 25);

        // Not vacuous: the random runs saved and accepted sets.
        Assert.True(saves > 0 && acceptances > 0, $"The runs saved {saves} and accepted {acceptances} sets.");
    }

    // ---- cut feasibility ---------------------------------------------------------------------------------------------------

    /// <summary>G-PLAN's lots: item, width, available length (on hand − reserved).</summary>
    private static readonly Dictionary<string, (string Item, decimal Width, decimal Available)> Lots = new(StringComparer.Ordinal)
    {
        ["K-21"] = (Coil2000, 2000m, 33m),
        ["K-22"] = (Coil1000, 1000m, 24m),
        ["K-23"] = (Coil1000, 1000m, 7m),
        ["K-24"] = (Coil1250, 1250m, 24m),
        ["K-25"] = (Coil2000, 1000m, 12m),
    };

    /// <summary>G-PATTERNS: alternative → input item and used width; ℓ is 3 for all.</summary>
    private static readonly Dictionary<string, (string Input, decimal UsedWidth)> Patterns = new(StringComparer.Ordinal)
    {
        ["A"] = (Coil2000, 2000m),
        ["B"] = (Coil1000, 1000m),
        ["C"] = (Coil1250, 1250m),
    };

    private static readonly Gen<(string Alternative, (string Lot, int Batches)[] Cuts)[]> CutSets =
        Gen.Select(
                Gen.OneOf("A", "B", "C"),
                Gen.Select(Gen.OneOf([.. Lots.Keys]), Gen.Int[1, 12]).Array[1, 3])
            .Array[1, 3];

    /// <summary>The oracle: the first broken rule as (code, field), or null when every cut fits.</summary>
    private static (string Code, string Field)? Oracle((string Alternative, (string Lot, int Batches)[] Cuts)[] proposals)
    {
        var used = new Dictionary<string, decimal>(StringComparer.Ordinal);
        for (var i = 0; i < proposals.Length; i++)
        {
            var (input, usedWidth) = Patterns[proposals[i].Alternative];
            for (var j = 0; j < proposals[i].Cuts.Length; j++)
            {
                var (lot, batches) = proposals[i].Cuts[j];
                var (item, width, available) = Lots[lot];
                if (item != input)
                {
                    return (CutLotWrongItem, $"proposals[{i}].cuts[{j}].lot");
                }

                if (width < usedWidth)
                {
                    return (CutTooNarrow, $"proposals[{i}].cuts[{j}].lot");
                }

                used[lot] = used.GetValueOrDefault(lot) + (batches * 3m);
                if (used[lot] > available)
                {
                    return (CutOverLength, $"proposals[{i}].cuts[{j}].batches");
                }
            }
        }

        return null;
    }

    [Fact]
    public void Cut_feasibility_a_saved_cut_fits_its_lot_by_item_width_and_length_exactly_when_the_oracle_says_so()
    {
        // [SCENARIO] Invariants: Cut feasibility (MRP61, MRP72) for saved cuts, by simulation only (simulate = validate).
        var k = Fresh();
        CutSets.Sample(
            proposals =>
            {
                var inputs = proposals.Select((p, i) => CutProposal($"C-{i + 1}", p.Alternative, Dec(8), Dec(9), [.. p.Cuts.Select(c => LotCut(c.Lot, c.Batches))])).ToArray();
                var result = k.Simulate(G, CommandPlan.Of(Save(inputs, setId: "CUT")));
                var expected = Oracle(proposals);

                if (expected is null)
                {
                    Assert.True(result.Succeeded, $"Feasible cuts were refused: {string.Join("; ", result.Errors.Select(ErrorText))}");
                    var saved = Assert.Single(EventsOf<ProposalsSaved>(result));
                    // PE25: a cut's lengthLeft is what its lot has left after the whole plan, not after that cut.
                    var left = Lots.ToDictionary(l => l.Key, l => l.Value.Available, StringComparer.Ordinal);
                    foreach (var c in proposals.SelectMany(p => p.Cuts))
                    {
                        left[c.Lot] -= c.Batches * 3m;
                    }

                    foreach (var (p, s) in proposals.Zip(saved.Proposals))
                    {
                        Assert.Equal(p.Cuts.Sum(c => c.Batches), s.Batches);
                        foreach (var (c, cut) in p.Cuts.Zip(s.Cuts.Select(x => WireJson(x))))
                        {
                            Assert.Equal((c.Lot, c.Batches * 3m, left[c.Lot]), (Opt(cut, "lot"), Num(cut, "lengthUsed"), Num(cut, "lengthLeft")));
                        }
                    }
                }
                else
                {
                    Assert.False(result.Succeeded, $"Infeasible cuts were saved; the oracle says {expected}.");
                    Assert.Contains(result.Errors, e => e.Code == expected.Value.Code && e.Field == expected.Value.Field);
                }

                Assert.Equal(0L, k.LastSequence(Company, PlnSeries));
            },
            iter: 80);
    }

    // ---- PX105 --------------------------------------------------------------------------------------------------------------

    [Fact]
    public void PX105_saving_with_and_without_a_basis_validates_stores_and_accepts_the_same()
    {
        // [SCENARIO] PX105
        var accepted = 0;
        Proposals.Sample(
            proposals =>
            {
                var withBasis = Fresh();
                var without = Fresh();
                var a = withBasis.Execute(G, CommandPlan.Of(Save(proposals, setId: "Z", basis: "basis-of-a-read", scope: new ProposalScope([Door], 90))));
                var b = without.Execute(AcmeAps, CommandPlan.Of(Save(proposals, setId: "Z", source: "acme-aps")));

                Assert.Equal(a.Committed, b.Committed);
                Assert.DoesNotContain(a.Errors, e => e.Code.StartsWith("kernel.", StringComparison.Ordinal));
                Assert.Equal(a.Errors.Select(ErrorText), b.Errors.Select(ErrorText));
                Assert.Equal(a.Warnings.Select(ErrorText), b.Warnings.Select(ErrorText));
                if (!a.Committed)
                {
                    return;
                }

                var sa = Assert.Single(EventsOf<ProposalsSaved>(a));
                var sb = Assert.Single(EventsOf<ProposalsSaved>(b));
                Assert.Equal(Json(sa.Proposals), Json(sb.Proposals));
                Assert.Equal((sa.FollowUps, sa.AcceptanceVersion), (sb.FollowUps, sb.AcceptanceVersion));
                Assert.Equal(Json(sa.Skipped), Json(sb.Skipped));

                var ra = withBasis.Execute(P, CommandPlan.Of(new AcceptProposals(Id(), "Z")));
                var rb = without.Execute(P, CommandPlan.Of(new AcceptProposals(Id(), "Z")));
                Assert.Equal(ra.Committed, rb.Committed);
                Assert.Equal(ra.Steps.Skip(1).Select(StepText), rb.Steps.Skip(1).Select(StepText));
                Assert.Equal(ra.Errors.Select(ErrorText), rb.Errors.Select(ErrorText));
                if (ra.Committed)
                {
                    Interlocked.Increment(ref accepted);
                }
            },
            iter: 25);

        Assert.True(accepted > 0, "No random set was accepted: the property compared nothing.");
    }
}
