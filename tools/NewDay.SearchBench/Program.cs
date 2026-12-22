using NewDay.SearchBench;

// The global search benchmark (docs/specs/global-search.md GS81), run by hand, never in CI:
//
//   dotnet run -c Release --project tools/NewDay.SearchBench -- [--customers 70000] [--vendors 20000] [--runs 1000] [--only names] [--memory 1g] [--cpus 1] [--image mcr.microsoft.com/dotnet/sdk:10.0]
//
// 1. Starts a throwaway PostgreSQL 17 (Testcontainers) and creates the parties by customer.create and vendor.create.
// 2. Forgets the search indexes and starts the kernel in a process of its own, as a server's first start after the
//    upgrade: the time of the build and the peak memory of that process. This process goes on committing
//    customer.update and reading a record meanwhile, as a server that is still up: how long they wait.
// 3. The same start in a Linux container limited to --memory (no swap) and --cpus, like a small server. "--memory none"
//    leaves it out.
// 4. Searches: --runs of each kind over all types; p50, p95 and the slowest, and how many found the record looked for.
//    "--only names" runs the searches for names only and leaves out 2 and 3.
//
// Times are of the kernel's search (GlobalSearch over PostgreSQL), without HTTP.

return args is ["start", var database] ? await Benchmark.StartAsync(database) : await Benchmark.RunAsync(args);
