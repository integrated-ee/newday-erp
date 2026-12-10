using System.Globalization;
using System.Text.Json;
using NewDay.Kernel;
using NewDay.Kernel.Testing;

namespace NewDay.DemoData.Tests;

/// <summary>
/// A finished run: its target, report and every send the engine made. The readers below read the kernel's own log,
/// journal and audit trail (the truth), and the engine's plans (the commands before sealing), never the engine's
/// opinion of them.
/// </summary>
internal sealed class RecordedRun(MemoryTarget target, DemoOptions options, DemoRunReport report, IReadOnlyList<Sent> sends)
{
    public MemoryTarget Target { get; } = target;

    public DemoOptions Options { get; } = options;

    public DemoRunReport Report { get; } = report;

    public IReadOnlyList<Sent> Sends { get; } = sends;

    public InMemoryKernel Kernel => Target.Kernel;

    /// <summary>The executions, in send order.</summary>
    public IReadOnlyList<Sent> Executions => Sends.Where(s => s.Mode == ExecutionMode.Execute).ToArray();

    /// <summary>The executions that committed (duplicates included), in send order.</summary>
    public IReadOnlyList<Sent> Committed => Executions.Where(s => s.Result.Committed).ToArray();

    /// <summary>The engine's plans that committed, in send order.</summary>
    public IReadOnlyList<DemoPlan> Plans => Committed.Select(s => s.Plan).ToArray();

    public IReadOnlySet<Guid> PlanIds => Plans.Select(p => p.Plan.PlanId).ToHashSet();

    /// <summary>Audit records of the engine's plans (the identity given to the target is not one), in commit order.</summary>
    public IReadOnlyList<AuditRecord> Audit
    {
        get
        {
            var ids = PlanIds;
            return Kernel.Audit.Where(a => ids.Contains(a.PlanId)).ToArray();
        }
    }

    /// <summary>Every command the engine put into a committed plan, with its plan, as contract JSON.</summary>
    public IReadOnlyList<(DemoPlan Plan, Command Command, string Name, JsonElement Json)> Commands =>
        Plans.SelectMany(p => p.Plan.Commands.Select(c => (p, c, Demo.ContractName(c), Demo.Json(c)))).ToArray();

    public IReadOnlyList<JsonElement> CommandsNamed(string contract) =>
        Commands.Where(c => c.Name == contract).Select(c => c.Json).ToArray();

    /// <summary>The committed plans' commands, for the checks every target shares.</summary>
    public PlanLog Log => new(Plans);

    /// <summary>Committed events with this contract name, in log order, as contract JSON.</summary>
    public IReadOnlyList<JsonElement> Events(string contract) =>
        Kernel.Log.Where(e => e.ContractName == contract).Select(e => Demo.Json(e.Event)).ToArray();

    /// <summary>Committed events with this contract name with their log record.</summary>
    public IReadOnlyList<(RecordedEvent Recorded, JsonElement Json)> EventsWithLog(string contract) =>
        Kernel.Log.Where(e => e.ContractName == contract).Select(e => (e, Demo.Json(e.Event))).ToArray();

    /// <summary>The audit index (commit order) of each command id.</summary>
    public IReadOnlyDictionary<Guid, int> CommitOrder
    {
        get
        {
            var order = new Dictionary<Guid, int>();
            var audit = Kernel.Audit;
            for (var i = 0; i < audit.Count; i++)
            {
                order.TryAdd(audit[i].CommandId, i);
            }

            return order;
        }
    }

    /// <summary>Fails with the run's error unless it completed.</summary>
    public RecordedRun AssertComplete()
    {
        Assert.True(
            Report.Status == DemoRunStatus.Complete,
            $"The run ended {Report.Status}: {(Report.Error is null ? "no error" : Demo.Canonical(Report.Error))}");
        return this;
    }
}

/// <summary>
/// The engine's committed plans and their commands as contract JSON (before sealing), whatever the target: the checks
/// of the plan log (DD40 counts, DD50, DD51) read this, so the small run on <c>memory</c> and the standard run on
/// <c>local</c> share them.
/// </summary>
internal sealed class PlanLog
{
    public PlanLog(IReadOnlyList<DemoPlan> plans)
    {
        Plans = plans;
        Commands = plans.SelectMany(p => p.Plan.Commands.Select(c => (p, Demo.ContractName(c), Demo.Json(c)))).ToArray();
    }

    public IReadOnlyList<DemoPlan> Plans { get; }

    public IReadOnlyList<(DemoPlan Plan, string Name, JsonElement Json)> Commands { get; }

    public IReadOnlyList<JsonElement> CommandsNamed(string contract) =>
        Commands.Where(c => c.Name == contract).Select(c => c.Json).ToArray();
}

/// <summary>Readers of contract JSON by member name.</summary>
internal static class J
{
    public static JsonElement Get(this JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) ? v : throw new KeyNotFoundException($"No member '{name}' in {e}");

    public static bool Has(this JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind is not JsonValueKind.Null and not JsonValueKind.Undefined;

    public static string Str(this JsonElement e, string name) => e.Get(name).GetString() ?? throw new InvalidOperationException($"'{name}' is null in {e}");

    public static string? StrOrNull(this JsonElement e, string name) => e.Has(name) ? e.Get(name).GetString() : null;

    public static decimal Dec(this JsonElement e, string name) => e.Get(name).GetDecimal();

    public static Guid Id(this JsonElement e, string name) => e.Get(name).GetGuid();

    public static DateOnly Date(this JsonElement e, string name) =>
        DateOnly.ParseExact(e.Str(name)[..10], "yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static IReadOnlyList<JsonElement> Arr(this JsonElement e, string name) =>
        e.Has(name) ? e.Get(name).EnumerateArray().ToArray() : [];

    public static IReadOnlyList<Guid> Ids(this JsonElement e, string name) => e.Arr(name).Select(x => x.GetGuid()).ToArray();

    public static IReadOnlyList<string> Strs(this JsonElement e, string name) => e.Arr(name).Select(x => x.GetString()!).ToArray();

    /// <summary>Every string value under <paramref name="e"/> whose member name is one of <paramref name="names"/>, at any depth.</summary>
    public static IEnumerable<string> Find(this JsonElement e, params string[] names)
    {
        switch (e.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var p in e.EnumerateObject())
                {
                    if (names.Contains(p.Name, StringComparer.Ordinal) && p.Value.ValueKind == JsonValueKind.String)
                    {
                        yield return p.Value.GetString()!;
                    }

                    foreach (var inner in p.Value.Find(names))
                    {
                        yield return inner;
                    }
                }

                break;
            case JsonValueKind.Array:
                foreach (var item in e.EnumerateArray())
                {
                    foreach (var inner in item.Find(names))
                    {
                        yield return inner;
                    }
                }

                break;
            default:
                break;
        }
    }
}
