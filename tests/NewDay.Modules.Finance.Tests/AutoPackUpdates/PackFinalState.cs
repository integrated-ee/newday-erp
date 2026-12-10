using System.Text.Json.Nodes;
using NewDay.Kernel;
using NewDay.Kernel.Testing;

namespace NewDay.Modules.Finance.Tests;

/// <summary>
/// "The same final state" of docs/specs/auto-pack-updates.md (Scenarios; AP-P3, AP31, AP53): the record and stream states
/// of every stream a pack step or follow-up wrote after a mark, plus the synchronous projection rows those events fold
/// into, compared as canonical JSON. Excluded: <see cref="AppliedSetupPackState.Auto"/>, the order of rows inside
/// projection records (arrays of a synchronous projection's state are compared as sets) and the audit records (not
/// streams). Shared with the EE and host tests (linked file).
/// </summary>
public static class PackFinalState
{
    /// <summary>Where a kernel's history stood before the runs being compared.</summary>
    public readonly record struct Mark(int Log, int Records)
    {
        public static Mark Of(InMemoryKernel kernel) => new(kernel.Log.Count, kernel.RecordVersions.Count);
    }

    /// <summary>The streams written after <paramref name="mark"/>, with the synchronous projection rows they fold into.</summary>
    public static IReadOnlySet<StreamId> Written(InMemoryKernel kernel, Mark mark)
    {
        var streams = new HashSet<StreamId>();
        foreach (var recorded in kernel.Log.Skip(mark.Log))
        {
            streams.Add(recorded.Stream);
            foreach (var row in kernel.Catalog.SyncProjectionRowsOf(recorded.Stream, recorded.Event))
            {
                streams.Add(row);
            }
        }

        foreach (var version in kernel.RecordVersions.Skip(mark.Records))
        {
            streams.Add(version.Record);
        }

        return streams;
    }

    /// <summary>The comparable state of one stream.</summary>
    public static string Normalized(InMemoryKernel kernel, StreamId stream)
    {
        var state = kernel.Load(stream).State;
        if (state is AppliedSetupPackState applied)
        {
            state = applied with { Auto = null };
        }

        var json = KernelJson.Canonical(state);
        return kernel.Catalog.IsSyncProjection(stream.Category) ? SortArrays(json) : json;
    }

    /// <summary>Asserts both kernels end in the same final state over the union of what either wrote after its mark.</summary>
    public static void AssertSame(InMemoryKernel expected, Mark expectedMark, InMemoryKernel actual, Mark actualMark, string what)
    {
        var streams = Written(expected, expectedMark).Union(Written(actual, actualMark)).OrderBy(s => s.ToString(), StringComparer.Ordinal).ToArray();
        Assert.NotEmpty(streams);
        var differences = streams
            .Select(s => (Stream: s, Expected: Normalized(expected, s), Actual: Normalized(actual, s)))
            .Where(x => x.Expected != x.Actual)
            .Select(x => $"{x.Stream}: expected {x.Expected}, actual {x.Actual}")
            .ToArray();
        Assert.True(differences.Length == 0, what + ": the final states differ:\n" + string.Join("\n", differences));
    }

    private static string SortArrays(string json)
    {
        var node = JsonNode.Parse(json);
        return Sort(node)?.ToJsonString() ?? "null";
    }

    private static JsonNode? Sort(JsonNode? node) => node switch
    {
        JsonArray array => new JsonArray([.. array.Select(Sort).OrderBy(n => n?.ToJsonString() ?? "null", StringComparer.Ordinal)]),
        JsonObject obj => new JsonObject(obj.Select(p => KeyValuePair.Create(p.Key, Sort(p.Value)))),
        null => null,
        _ => JsonNode.Parse(node.ToJsonString()),
    };
}
