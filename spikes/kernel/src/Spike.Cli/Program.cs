using System.Globalization;
using Spike.Harness;
using Spike.Paths;
using Spike.Paths.Costing;
using Spike.Paths.MartenStore;
using Spike.Paths.OwnTables;
using Spike.Simulate;

// Usage: dotnet run --project src/Spike.Cli -- <workload> [--path baseline] [--duration 60] [--conn "<connection string>"] [--seed 42] [--no-network-faults]
//        dotnet run --project src/Spike.Cli -c Release -- q8 [--count 2000] [--warmup 200] [--background] [--conn "<connection string>"] [--seed 42]
// Without --conn a throwaway PostgreSQL 17 container is started (Docker must be running).

var paths = new Dictionary<string, Func<IPostingPath>>(StringComparer.OrdinalIgnoreCase)
{
    ["baseline"] = () => new BaselinePath(),
    ["own-tables"] = () => new OwnTablesPath(),
    ["own-tables-hotlock"] = () => new OwnTablesPath(HotStreams.LockFirst),
    [MartenPath.PathName] = () => new MartenPath(),
    ["own-tables-costing"] = () => new CostingPath(CostingMode.Deferred),
    ["own-tables-costing-rowlock"] = () => new CostingPath(CostingMode.DeferredOnStockRow),
    ["own-tables-fifo-inline"] = () => new CostingPath(CostingMode.Inline),
    ["own-tables-costing-hotlock"] = () => new CostingPath(CostingMode.Deferred, HotStreams.LockFirst),
    ["own-tables-fifo-inline-hotlock"] = () => new CostingPath(CostingMode.Inline, HotStreams.LockFirst),
    ["own-tables-costing-hotlock-worker-after-load"] = () => new CostingPath(CostingMode.Deferred, HotStreams.LockFirst, workerAfterLoad: true),
};

if (args.Length == 0 || args[0] is "-h" or "--help")
{
    Console.WriteLine($"""
        Kernel spike load runner.
          workload:   {string.Join(" | ", Workloads.Names)} | all | q8
          --path      {string.Join(" | ", paths.Keys)} (default baseline)
          --duration  seconds, overrides the workload's default for timed workloads
          --conn      PostgreSQL connection string; default is a throwaway postgres:17 container
          --seed      random seed (default 42)
          --no-network-faults  faults workload without the TCP fault proxy (needed when the server requires TLS, e.g. Azure):
                      only constraint-violation and backend-kill faults, no connection drops or lost replies
        q8: simulate one 3-line sales invoice through hooks (incl. the Rust Extism validator), CEL policy and the
            own-tables posting path, then roll back; each simulate is followed by a commit of the same command.
          --count     measured simulates (default 2000)   --warmup  unmeasured first simulates (default 200)
          --background  run the steady mix (50 commands/s) into the same database meanwhile
        """);
    return 0;
}

string? Opt(string name) => args.SkipWhile(a => a != name).Skip(1).FirstOrDefault();
bool Flag(string name) => args.Contains(name);
var resultsDir = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "results");
if (Opt("--results") is { } r) resultsDir = r;
Directory.CreateDirectory(resultsDir);
if (args[0] == "q8")
{
    using var q8Cts = new CancellationTokenSource();
    Console.CancelKeyPress += (_, e) => { e.Cancel = true; q8Cts.Cancel(); };
    var options = new SimulateOptions(
        Count: Opt("--count") is { } n ? int.Parse(n, CultureInfo.InvariantCulture) : 2_000,
        Warmup: Opt("--warmup") is { } w ? int.Parse(w, CultureInfo.InvariantCulture) : 200,
        Background: Flag("--background"),
        Seed: Opt("--seed") is { } q8Seed ? int.Parse(q8Seed, CultureInfo.InvariantCulture) : 42);
    await using var q8Server = await PostgresServer.StartAsync(Opt("--conn"), q8Cts.Token);
    var q8Db = await q8Server.CreateDatabaseAsync("spike_q8", q8Cts.Token);
    var q8 = await SimulateBench.RunAsync(q8Db, options, q8Cts.Token);
    Console.WriteLine(SimulateBench.ToText(q8));
    var q8File = Path.Combine(resultsDir, $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-q8{(options.Background ? "-background" : "")}.json");
    await File.WriteAllTextAsync(q8File, SimulateBench.ToJson(q8), q8Cts.Token);
    Console.WriteLine($"Saved {Path.GetFullPath(q8File)}");
    return q8.AllPassed ? 0 : 1;
}

var workloadNames = args[0] == "all" ? Workloads.Standard : [args[0]];
var pathName = Opt("--path") ?? "baseline";
var duration = Opt("--duration") is { } d ? TimeSpan.FromSeconds(double.Parse(d, CultureInfo.InvariantCulture)) : (TimeSpan?)null;
var seed = Opt("--seed") is { } s ? int.Parse(s, CultureInfo.InvariantCulture) : 42;
if (!paths.TryGetValue(pathName, out var createPath))
{
    Console.Error.WriteLine($"Unknown path '{pathName}'. Known: {string.Join(", ", paths.Keys)}");
    return 2;
}

using var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };

await using var server = await PostgresServer.StartAsync(Opt("--conn"), cts.Token);
var allPassed = true;

foreach (var name in workloadNames)
{
    var spec = Workloads.Get(name, duration);
    Console.WriteLine($"Running '{name}' on '{pathName}'...");
    var db = await server.CreateDatabaseAsync($"spike_{pathName}_{name}", cts.Token);
    var result = await WorkloadRunner.RunAsync(createPath, db, spec, seed, networkFaults: !Flag("--no-network-faults"), cts.Token);
    Console.WriteLine(Report.ToText(result));
    var file = Path.Combine(resultsDir, $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-{pathName}-{name}.json");
    await File.WriteAllTextAsync(file, Report.ToJson(result), cts.Token);
    Console.WriteLine($"Saved {Path.GetFullPath(file)}");
    allPassed &= result.Verification.AllPassed;
}

return allPassed ? 0 : 1;
