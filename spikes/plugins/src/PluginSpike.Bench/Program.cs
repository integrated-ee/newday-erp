// Q6/Q7 measurements. Run in Release:
//   dotnet run -c Release --project spikes/plugins/src/PluginSpike.Bench [-- plugins|policy|all]
// Prints markdown tables for docs/spikes/results/q6-q7-extism-policy.md.

using System.Diagnostics;
using System.Globalization;
using System.Text.Json.Nodes;
using PluginSpike.Host;
using PluginSpike.Policy;

var what = args.Length > 0 ? args[0] : "all";
CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;

Console.WriteLine($"Machine: {Environment.ProcessorCount} logical CPUs, {System.Runtime.InteropServices.RuntimeInformation.OSDescription}, .NET {Environment.Version}");
Console.WriteLine($"Extism runtime {Extism.Sdk.Plugin.ExtismVersion()}");
Console.WriteLine();

if (what is "plugins" or "all")
{
    Plugins.Run();
}

if (what is "policy" or "all")
{
    Policies.Run();
}

internal static class Stats
{
    public static string Row(string name, List<double> micros, double seconds)
    {
        micros.Sort();
        double P(double q) => micros[Math.Min(micros.Count - 1, (int)Math.Ceiling(q * micros.Count) - 1)];
        return $"| {name} | {micros.Count} | {P(0.50):F1} | {P(0.95):F1} | {P(0.99):F1} | {micros.Count / seconds:F0} |";
    }

    public const string Header = "| Case | Calls | p50 µs | p95 µs | p99 µs | calls/s (1 thread) |\n|---|---|---|---|---|---|";

    public static (List<double> Micros, double Seconds) Measure(int warmup, int count, Action action)
    {
        for (var i = 0; i < warmup; i++)
        {
            action();
        }

        var micros = new List<double>(count);
        var total = Stopwatch.StartNew();
        for (var i = 0; i < count; i++)
        {
            var t = Stopwatch.GetTimestamp();
            action();
            micros.Add(Stopwatch.GetElapsedTime(t).TotalMicroseconds);
        }

        return (micros, total.Elapsed.TotalSeconds);
    }
}

internal static class Plugins
{
    public static void Run()
    {
        var parties = SampleData.Parties();
        var json = SampleData.ToJson(SampleData.Invoice());
        Console.WriteLine($"## Q6 Extism call cost (input {System.Text.Encoding.UTF8.GetByteCount(json)} bytes of JSON)");
        Console.WriteLine();
        Console.WriteLine(Stats.Header);

        foreach (var (file, wasi, n) in new[] { ("validator_rust.wasm", false, 20_000), ("validator_js.wasm", true, 5_000) })
        {
            foreach (var mode in new[] { InstanceMode.Reuse, InstanceMode.FreshPerCall })
            {
                // Every row runs with the default limits on: 50 M fuel, 2 s timeout, 16 MiB.
                using var host = PluginHost.FromFile(file, parties, PluginLimits.Default, mode, wasi);
                foreach (var fn in new[] { "noop", "validate" })
                {
                    var (m, s) = Stats.Measure(n / 10, n, () =>
                    {
                        var c = host.Call(fn, json);
                        if (!c.Ok)
                        {
                            throw new InvalidOperationException(c.Error!.ToString());
                        }
                    });
                    Console.WriteLine(Stats.Row($"{file} {mode} {fn}", m, s));
                }
            }
        }

        Console.WriteLine();
        Parallel();
        Console.WriteLine();
        FuelBudget(parties, json);
    }

    private static void Parallel()
    {
        var parties = SampleData.Parties();
        var json = SampleData.ToJson(SampleData.Invoice());
        var threads = Environment.ProcessorCount;
        Console.WriteLine($"## Q6 throughput, {threads} threads, one host per thread, validate, 3 s");
        Console.WriteLine();
        Console.WriteLine("| Plugin | Mode | calls/s |");
        Console.WriteLine("|---|---|---|");
        foreach (var (file, wasi) in new[] { ("validator_rust.wasm", false), ("validator_js.wasm", true) })
        {
            foreach (var mode in new[] { InstanceMode.Reuse, InstanceMode.FreshPerCall })
            {
                var hosts = Enumerable.Range(0, threads).Select(_ => PluginHost.FromFile(file, parties, PluginLimits.Default, mode, wasi)).ToList();
                long calls = 0;
                var until = Stopwatch.StartNew();
                System.Threading.Tasks.Parallel.ForEach(hosts, new ParallelOptions { MaxDegreeOfParallelism = threads }, h =>
                {
                    while (until.Elapsed < TimeSpan.FromSeconds(3))
                    {
                        if (!h.Call("validate", json).Ok)
                        {
                            throw new InvalidOperationException("call failed");
                        }

                        Interlocked.Increment(ref calls);
                    }
                });
                Console.WriteLine($"| {file} | {mode} | {calls / until.Elapsed.TotalSeconds:F0} |");
                hosts.ForEach(h => h.Dispose());
            }
        }
    }

    /// <summary>Fuel used by one validate call (smallest budget that succeeds), and whether a reused instance gets a fresh budget per call.</summary>
    private static void FuelBudget(InMemoryPartyDirectory parties, string json)
    {
        Console.WriteLine("## Q6 fuel");
        Console.WriteLine();
        Console.WriteLine("| Plugin | Fuel for one validate (fresh instance) | Calls that succeed on one reused instance with 10x that budget |");
        Console.WriteLine("|---|---|---|");
        foreach (var (file, wasi) in new[] { ("validator_rust.wasm", false), ("validator_js.wasm", true) })
        {
            long lo = 1, hi = 1_000_000_000;
            while (lo < hi)
            {
                var mid = (lo + hi) / 2;
                using var h = PluginHost.FromFile(file, parties, new PluginLimits(mid, null, null), withWasi: wasi);
                if (h.Validate(json).Ok)
                {
                    hi = mid;
                }
                else
                {
                    lo = mid + 1;
                }
            }

            using var reuse = PluginHost.FromFile(file, parties, new PluginLimits(lo * 10, null, null), InstanceMode.Reuse, wasi);
            var ok = 0;
            while (ok < 1000 && reuse.Validate(json).Ok)
            {
                ok++;
            }

            Console.WriteLine($"| {file} | {lo:N0} | {(ok >= 1000 ? "1000+ (refilled per call)" : ok.ToString(CultureInfo.InvariantCulture))} |");
        }
    }
}

internal static class Policies
{
    public static void Run()
    {
        Console.WriteLine("## Q7 policy evaluation (one decision = every policy for the command type)");
        Console.WriteLine();
        Console.WriteLine(Stats.Header);

        var invoice = CommandSchema.ToJson(new CommandEnvelope<PostPurchaseInvoice>(
            CommandTypes.PostPurchaseInvoice, "ND01",
            new Actor(ActorKind.Agent, "agent:invoice-matching", Autonomy.AutoRunWithNotice),
            new Provenance(InputSource.Document, "doc:7f3a"),
            new PostPurchaseInvoice("V-300", "INV-88812", new DateOnly(2026, 11, 2), "EUR", 6_250.00m, 1.4m)));

        foreach (IConditionLanguage language in new IConditionLanguage[] { new CelLanguage(), new JsonLogicLanguage() })
        {
            var compile = Stopwatch.StartNew();
            var engine = new PolicyEngine(language, PolicyCatalog.All);
            var compileMs = compile.Elapsed.TotalMilliseconds;
            var (m, s) = Stats.Measure(2_000, 50_000, () => engine.Decide(CommandTypes.PostPurchaseInvoice, invoice));
            Console.WriteLine(Stats.Row($"{language.Name} decide purchase.post-invoice (compile all: {compileMs:F0} ms, first)", m, s));

            var (cm, cs) = Stats.Measure(5, 100, () => _ = new PolicyEngine(language, PolicyCatalog.All));
            Console.WriteLine(Stats.Row($"{language.Name} generate 3 schemas + compile + check all {PolicyCatalog.All.Count} policies (warm)", cm, cs));
        }

        var raw = JsonNode.Parse(PolicyCatalog.PurchaseInvoiceApproval.JsonLogic)!;
        var (jm, js) = Stats.Measure(2_000, 50_000, () => Json.Logic.JsonLogic.Apply(raw, invoice));
        Console.WriteLine(Stats.Row("JsonLogic.Apply(node) one rule, no engine, rule parsed once", jm, js));
    }
}
