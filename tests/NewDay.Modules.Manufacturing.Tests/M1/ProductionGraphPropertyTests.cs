using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Inventory;
using static NewDay.Modules.Manufacturing.Tests.ManufacturingTestData;

namespace NewDay.Modules.Manufacturing.Tests;

/// <summary>
/// docs/specs/manufacturing.md "Cyclic production" as far as M1 builds the production graph (MF10, MF13): a cycle is a
/// strongly connected set of items that are not standard (a standard item cuts every loop through it, decision 40), a
/// single item made from itself included; its key is the lowest member (ordinal), its members are listed in ordinal order,
/// and it is dated by the certification valid-from of the edge that closed it. The property checks the graph rows against
/// an independent oracle (Tarjan over the non-standard edges) for random graphs, and that the certification order does not
/// change the result. Edges are append-only (§2, "ever created"; review ruling R2): each parent's edges are split over two
/// BOM versions (V1 from 1 Oct, V2 from 2 Oct), the oracle works on the union of every certified version's edges, and
/// closing versions afterwards leaves every graph row as it was.
/// </summary>
public sealed class ProductionGraphPropertyTests
{
    private static readonly string[] Items = ["G1", "G2", "G3", "G4", "G5", "G6"];

    private static ProductionGraphItemRow? Row(InMemoryKernel kernel, string item) =>
        kernel.State<ProductionGraphItemRow>(ManufacturingStreams.GraphItem(Company, item));

    /// <summary>The cycles of the oracle: per item, its cycle's key and members, or null.</summary>
    private static Dictionary<string, (string Key, string[] Members)?> Oracle(bool[] standard, IReadOnlyList<(int Parent, int Component)> edges)
    {
        var n = Items.Length;
        var next = Enumerable.Range(0, n).Select(_ => new List<int>()).ToArray();
        foreach (var (p, c) in edges.Distinct())
        {
            if (!standard[p] && !standard[c])
            {
                next[p].Add(c);
            }
        }

        var index = new int[n];
        var low = new int[n];
        var onStack = new bool[n];
        Array.Fill(index, -1);
        var stack = new Stack<int>();
        var counter = 0;
        var components = new List<List<int>>();

        void Visit(int v)
        {
            index[v] = low[v] = counter++;
            stack.Push(v);
            onStack[v] = true;
            foreach (var w in next[v])
            {
                if (index[w] < 0)
                {
                    Visit(w);
                    low[v] = Math.Min(low[v], low[w]);
                }
                else if (onStack[w])
                {
                    low[v] = Math.Min(low[v], index[w]);
                }
            }

            if (low[v] == index[v])
            {
                var component = new List<int>();
                int w;
                do
                {
                    w = stack.Pop();
                    onStack[w] = false;
                    component.Add(w);
                }
                while (w != v);
                components.Add(component);
            }
        }

        for (var v = 0; v < n; v++)
        {
            if (index[v] < 0)
            {
                Visit(v);
            }
        }

        var result = Items.ToDictionary(i => i, _ => ((string, string[])?)null, StringComparer.Ordinal);
        foreach (var component in components)
        {
            var cyclic = component.Count > 1 || next[component[0]].Contains(component[0]);
            if (!cyclic)
            {
                continue;
            }

            var members = component.Select(i => Items[i]).OrderBy(i => i, StringComparer.Ordinal).ToArray();
            foreach (var member in members)
            {
                result[member] = (members[0], members);
            }
        }

        return result;
    }

    private static string VersionCode(int version) => version == 0 ? V1Code : "V2";

    private static InMemoryKernel Build(bool[] standard, IReadOnlyList<(int Parent, int Component, int Version)> edges, IEnumerable<int> certifyOrder)
    {
        var kernel = MasterKernel([.. Items.Select((item, i) => Item(item, "Graph item " + item, "PCS", Goods, standard[i] ? CostingMethod.Standard : CostingMethod.Average))]);
        var boms = edges.GroupBy(e => (e.Parent, e.Version)).ToDictionary(g => g.Key, g => g.Select(e => e.Component).Distinct().ToArray());
        foreach (var ((parent, version), components) in boms)
        {
            Run(kernel, Bom(Items[parent], VersionCode(version), Oct(1 + version), [.. components.Select(c => Line(Items[c], 1m))]));
        }

        foreach (var parent in certifyOrder)
        {
            foreach (var version in new[] { 0, 1 }.Where(v => boms.ContainsKey((parent, v))))
            {
                Run(kernel, Certify(Items[parent], VersionCode(version)));
            }
        }

        return kernel;
    }

    private static string Rows(InMemoryKernel kernel) => Json(Items.Select(i => Row(kernel, i)));

    [Fact]
    public void Property_the_graph_finds_exactly_the_strongly_connected_sets_of_items_that_are_not_standard_in_any_certification_order()
    {
        var edge = Gen.Select(Gen.Int[0, Items.Length - 1], Gen.Int[0, Items.Length - 1], Gen.Int[0, 1]);
        var cycles = 0;
        var cut = 0;

        Gen.Select(Gen.Bool.Array[Items.Length], edge.Array[1, 10], Gen.Int[0, 1000]).Sample(
            sample =>
            {
                var (standard, edgeArray, seed) = sample;
                var versioned = edgeArray.Select(e => (Parent: e.Item1, Component: e.Item2, Version: e.Item3)).ToList();
                var edges = versioned.Select(e => (e.Parent, e.Component)).ToList(); // the union of every version's edges
                var oracle = Oracle(standard, edges);
                var all = Oracle(new bool[Items.Length], edges);
                cycles += oracle.Values.Count(v => v is not null);
                cut += all.Values.Count(v => v is not null) - oracle.Values.Count(v => v is not null);

                var forward = Build(standard, versioned, Enumerable.Range(0, Items.Length));
                var shuffled = Enumerable.Range(0, Items.Length).OrderBy(i => (i * 7919 + seed) % 13).ToArray();
                var other = Build(standard, versioned, shuffled);

                // Closing versions changes nothing in the graph: every row stays as it was.
                var before = Rows(other);
                foreach (var (parent, version) in versioned.Select(e => (e.Parent, e.Version)).Distinct().Where(pv => ((seed >> pv.Parent) & 1) == 1))
                {
                    Run(other, new CloseBomVersion(Id(), Items[parent], VersionCode(version)));
                }

                Assert.Equal(before, Rows(other));

                foreach (var item in Items)
                {
                    var expected = oracle[item];
                    foreach (var kernel in new[] { forward, other })
                    {
                        var cycle = Row(kernel, item)?.Cycle;
                        if (expected is null)
                        {
                            Assert.Null(cycle);
                        }
                        else
                        {
                            Assert.NotNull(cycle);
                            Assert.Equal(expected.Value.Key, cycle.Key);
                            Assert.Equal(expected.Value.Members, cycle.Members);
                            Assert.Contains(cycle.FormedOn, new[] { Oct(1), Oct(2) });
                        }
                    }

                    var index = Array.IndexOf(Items, item);
                    var madeFrom = edges.Where(e => e.Parent == index).Select(e => Items[e.Component]).Distinct().OrderBy(i => i, StringComparer.Ordinal).ToArray();
                    Assert.Equal(madeFrom, Row(forward, item)?.MadeFrom ?? []);
                    var usedIn = edges.Where(e => e.Component == index).Select(e => Items[e.Parent]).Distinct().OrderBy(i => i, StringComparer.Ordinal).ToArray();
                    Assert.Equal(usedIn, Row(forward, item)?.UsedIn ?? []);
                }

                ReplayAssert.RebuildsIdenticalState(forward);
            },
            iter: 40,
            threads: 1,
            print: sample => Json(new { standard = sample.Item1, edges = sample.Item2.Select(e => $"{Items[e.Item1]}<-{Items[e.Item2]} {VersionCode(e.Item3)}"), seed = sample.Item3 }));

        Assert.True(cycles > 0, "The samples must contain cycles.");
        Assert.True(cut > 0, "The samples must contain loops cut by a standard item.");
    }
}
