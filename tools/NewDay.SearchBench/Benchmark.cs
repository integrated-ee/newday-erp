using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;
using NewDay.Server;
using Npgsql;
using Testcontainers.PostgreSql;

namespace NewDay.SearchBench;

/// <summary>The benchmark (see Program.cs): the run, and the start it measures in a process of its own.</summary>
internal static class Benchmark
{
    public static async Task<int> StartAsync(string database)
    {
        var baseline = Process.GetCurrentProcess().WorkingSet64;
        var clock = Stopwatch.StartNew();
        await using var kernel = await PostgresKernel.CreateAsync(database, Distribution.Modules());
        var elapsed = clock.Elapsed.TotalSeconds;
        using var self = Process.GetCurrentProcess();
        Console.WriteLine(JsonSerializer.Serialize(new Start(elapsed, Mb(self.PeakWorkingSet64), Mb(baseline), Mb(GC.GetTotalAllocatedBytes()), Mb(GC.GetGCMemoryInfo().TotalAvailableMemoryBytes))));
        return 0;

        static long Mb(long bytes) => bytes / 1024 / 1024;
    }

    public static async Task<int> RunAsync(string[] args)
    {
        var customers = Number(args, "--customers", 70_000);
        var vendors = Number(args, "--vendors", 20_000);
        var runs = Number(args, "--runs", 1_000);
        var namesOnly = Option(args, "--only") == "names";
        var memory = Option(args, "--memory") ?? "1g";
        var cpus = Option(args, "--cpus") ?? "1";
        var image = Option(args, "--image") ?? "mcr.microsoft.com/dotnet/sdk:10.0";

        var context = new CommandContext(
            new TenantId(new Guid("00000000-0000-0000-0000-000000000081")),
            new CompanyId(new Guid("00000000-0000-0000-0000-000000000c81")),
            new Actor("bench", ActorKind.Person),
            Provenance: new Provenance("search benchmark"));
        var parties = Parties.Generate(customers, vendors);

        await using var postgres = new PostgreSqlBuilder("postgres:17").Build();
        Console.WriteLine("Starting PostgreSQL 17 in Docker…");
        await postgres.StartAsync();
        var database = postgres.GetConnectionString();

        await using var kernel = await PostgresKernel.CreateAsync(database, Distribution.Modules());
        await CommitAsync(new CreateCompany(Guid.NewGuid(), context.Company.Value, "Näidis OÜ", "90000000", "EUR", "EE", new DateOnly(2026, 1, 1)));
        await CommitAsync(new ApplyCountryPack(Guid.NewGuid(), EstonianLocalizationModule.PackCode));
        var seeding = Stopwatch.StartNew();
        foreach (var batch in parties.Chunk(20))
        {
            await CommitAsync([.. batch.Select(p => p.Vendor ? (Command)p.AsVendor() : p.AsCustomer())]);
            if (batch[^1].No % 10_000 < 20)
            {
                Console.WriteLine($"  {batch[^1].No} parties after {seeding.Elapsed.TotalSeconds:F0} s");
            }
        }

        await using var data = NpgsqlDataSource.Create(database);
        await SqlAsync("VACUUM ANALYZE");
        var entries = await ScalarAsync("SELECT count(*) FROM list_index_entry WHERE index_name LIKE 'search.%'");
        var size = await ScalarAsync("SELECT coalesce(sum(pg_column_size(e.*)), 0)::bigint FROM list_index_entry e WHERE index_name LIKE 'search.%'");
        Console.WriteLine($"{parties.Count} parties, {entries} search entries ({(double)entries / parties.Count:F1} per party, {size / 1024 / 1024} MB of rows)");

        if (!namesOnly)
        {
            await MeasureStartAsync("this machine", "dotnet", [Path.Combine(AppContext.BaseDirectory, "NewDay.SearchBench.dll"), "start", database]);
        }

        if (!namesOnly && memory != "none")
        {
            var inside = new NpgsqlConnectionStringBuilder(database) { Host = "127.0.0.1", Port = 5432 }.ConnectionString;
            await MeasureStartAsync($"container, {memory} memory, {cpus} CPU", "docker",
            [
                "run", "--rm", "--memory", memory, "--memory-swap", memory, "--cpus", cpus, "--network", "container:" + postgres.Id,
                "-v", AppContext.BaseDirectory.TrimEnd('\\', '/') + ":/bench:ro", image, "dotnet", "/bench/NewDay.SearchBench.dll", "start", inside,
            ]);
        }

        await SqlAsync("VACUUM ANALYZE");
        await SearchAsync();
        return 0;

        async Task CommitAsync(params Command[] commands)
        {
            var result = await kernel.ExecuteAsync(context, CommandPlan.Of(commands));
            if (!result.Committed || !result.Succeeded)
            {
                throw new InvalidOperationException(string.Join("; ", result.Errors.Select(e => $"{e.Code}: {e.Message}")));
            }
        }

        async Task SqlAsync(string sql)
        {
            await using var command = data.CreateCommand(sql);
            command.CommandTimeout = 0;
            await command.ExecuteNonQueryAsync();
        }

        async Task<long> ScalarAsync(string sql)
        {
            await using var command = data.CreateCommand(sql);
            command.CommandTimeout = 0;
            return (long)(await command.ExecuteScalarAsync())!;
        }

        // The first start on a database without search indexes, while this kernel goes on working.
        async Task MeasureStartAsync(string where, string file, string[] arguments)
        {
            await SqlAsync("DELETE FROM list_index_entry WHERE index_name LIKE 'search.%'; DELETE FROM list_index WHERE name LIKE 'search.%'");
            using var stop = new CancellationTokenSource();
            var timeouts = 0;
            var commits = Task.Run(() => LoopAsync(CommitUntilDoneAsync));
            var reads = Task.Run(() => LoopAsync(async n => _ = await kernel.StateAsync<CustomerState>(Stream(parties[n % customers]))));
            await Task.Delay(TimeSpan.FromSeconds(3));

            using var process = new Process { StartInfo = new ProcessStartInfo(file, arguments) { RedirectStandardOutput = true, RedirectStandardError = true } };
            process.Start();
            var output = process.StandardOutput.ReadToEndAsync();
            var errors = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            await stop.CancelAsync();
            var (commit, read) = (await commits, await reads);

            Console.WriteLine();
            Console.WriteLine($"First start, {where}:");
            if (process.ExitCode != 0)
            {
                Console.WriteLine($"  FAILED with exit code {process.ExitCode} (137: killed for memory). {string.Join(' ', (await errors).Split('\n').Take(4))}");
            }
            else
            {
                var start = JsonSerializer.Deserialize<Start>(await output)!;
                Console.WriteLine($"  build {start.Seconds:F1} s, peak memory {start.PeakMb} MB ({start.BaselineMb} MB before it), allocated {start.AllocatedMb} MB, the runtime sees {start.AvailableMb} MB");
            }

            Console.WriteLine($"  customer.update meanwhile: {commit.Count} commits, p50 {At(commit, 0.5):F0} ms, longest {commit[^1]:F0} ms, {timeouts} timed out and were sent again");
            Console.WriteLine($"  record reads meanwhile: {read.Count}, p50 {At(read, 0.5):F0} ms, longest {read[^1]:F0} ms");

            // As a person or a client does: a commit that times out is sent again with the same command id.
            async Task CommitUntilDoneAsync(int n)
            {
                var command = new UpdateCustomer(Guid.NewGuid(), parties[n % customers].Id, City: Optional.Of("Linn " + Text(n)));
                while (true)
                {
                    try
                    {
                        await CommitAsync(command);
                        return;
                    }
                    catch (NpgsqlException e) when (e.InnerException is TimeoutException)
                    {
                        timeouts++;
                    }
                }
            }

            async Task<List<double>> LoopAsync(Func<int, Task> work)
            {
                var times = new List<double>();
                for (var n = 0; !stop.IsCancellationRequested; n++)
                {
                    var clock = Stopwatch.StartNew();
                    await work(n);
                    times.Add(clock.Elapsed.TotalMilliseconds);
                    await Task.Delay(20);
                }

                times.Sort();
                return times;
            }
        }

        async Task SearchAsync()
        {
            var scope = new ReadScope(context.Tenant, context.Company, kernel, kernel.ReadModels, new ExplainService(kernel.Catalog, kernel)) { Committed = kernel };
            var groups = parties.GroupBy(p => ListKeys.SearchFold(p.Name)[..3], StringComparer.Ordinal).OrderByDescending(g => g.Count()).ToArray();
            var largest = groups[0].ToArray();
            var companies = parties.Where(p => !p.Natural).ToArray();
            var mailed = parties.Where(p => p.Email is not null).ToArray();
            Console.WriteLine();
            Console.WriteLine($"Searches over all types, limit {GlobalSearch.DefaultLimit}, {runs} of each kind. {groups.Length} three-character groups of names; the largest ({groups[0].Key}) has {largest.Length} parties.");
            Console.WriteLine("| kind | p50 ms | p95 ms | longest ms | found the record | an empty group with more |");
            Console.WriteLine("| --- | --- | --- | --- | --- | --- |");
            await KindAsync("(warm-up)", parties, p => Task.FromResult(p.Name));
            await KindAsync("a three-character party name", parties, p => Task.FromResult(p.Name[..3]));
            await KindAsync("a whole party name", parties, p => Task.FromResult(p.Name));
            await KindAsync("a whole party name in the largest group", largest, p => Task.FromResult(p.Name));
            await KindAsync("the second word of a name", parties, p => Task.FromResult(p.Name.Split(' ')[1]));
            await KindAsync("a name nobody has in the largest group", largest, p => Task.FromResult(p.Name[..3] + "zz"));
            if (!namesOnly)
            {
                await KindAsync("a party number", parties, NumberAsync);
                await KindAsync("a party number prefix", parties, async p => (await NumberAsync(p))[..^2]);
                await KindAsync("a registration number, legal person", companies, p => Task.FromResult(p.Registration));
                await KindAsync("an e-mail address", mailed, p => Task.FromResult(p.Email!));
            }

            async Task KindAsync(string kind, IReadOnlyList<Party> from, Func<Party, Task<string>> text)
            {
                var random = new Random(kind.Length);
                var times = new List<double>();
                var (found, empty) = (0, 0);
                for (var n = 0; n < runs; n++)
                {
                    var party = from[random.Next(from.Count)];
                    var q = await text(party);
                    var clock = Stopwatch.StartNew();
                    var answer = await GlobalSearch.SearchAsync(scope, kernel.Catalog.Searches, kernel.Catalog.RecordReads, new SearchRequest(q, null, GlobalSearch.DefaultLimit), _ => true);
                    times.Add(clock.Elapsed.TotalMilliseconds);
                    found += answer.Groups.Any(g => g.Entity == party.Entity && g.Hits.Any(h => h.Id == party.Id.ToString("D"))) ? 1 : 0;
                    empty += answer.Groups.Any(g => g.Hits.Count == 0 && g.More) ? 1 : 0;
                }

                times.Sort();
                Console.WriteLine($"| {kind} | {At(times, 0.5):F1} | {At(times, 0.95):F1} | {times[^1]:F1} | {100d * found / runs:F1} % | {100d * empty / runs:F1} % |");
            }
        }

        async Task<string> NumberAsync(Party party) => party.Vendor
            ? (await kernel.StateAsync<NewDay.Modules.Purchasing.VendorState>(Stream(party)))!.Number!
            : (await kernel.StateAsync<CustomerState>(Stream(party)))!.Number!;

        StreamId Stream(Party party) => party.Vendor
            ? NewDay.Modules.Purchasing.PurchaseStreams.Vendor(context.Company, party.Id)
            : SalesStreams.Customer(context.Company, party.Id);

    }

    private static string Text(int n) => n.ToString(CultureInfo.InvariantCulture);

    private static string? Option(string[] args, string name)
    {
        var index = Array.IndexOf(args, name);
        return index >= 0 && index + 1 < args.Length ? args[index + 1] : null;
    }

    private static int Number(string[] args, string name, int otherwise) =>
        Option(args, name) is { } value ? int.Parse(value, CultureInfo.InvariantCulture) : otherwise;

    private static double At(List<double> sorted, double share) => sorted[Math.Min(sorted.Count - 1, (int)(sorted.Count * share))];
}

/// <summary>What a start measured of itself.</summary>
internal sealed record Start(double Seconds, long PeakMb, long BaselineMb, long AllocatedMb, long AvailableMb);
