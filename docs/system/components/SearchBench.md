# SearchBench (`tools/NewDay.SearchBench`)

> The benchmark of the global search, run by hand and never in CI ([global-search](../../specs/global-search.md) GS81). It
> references `NewDay.Server` (for the shipped modules) and Testcontainers. A tool, never shipped.

```
dotnet run -c Release --project tools/NewDay.SearchBench -- [--customers 70000] [--vendors 20000] [--runs 1000] [--only names] [--memory 1g] [--cpus 1] [--image mcr.microsoft.com/dotnet/sdk:10.0]
```

It starts a throwaway PostgreSQL 17 in Docker and creates the parties by `customer.create` and `vendor.create` (about four
minutes for 90,000). Names, numbers and addresses are generated, the same on every run; some three-character groups are much
larger than others, as in a real register. Then it measures:

- **The first start** on a database without search indexes, in a process of its own: how long the build takes and the peak
  memory of that process. A second kernel goes on committing `customer.update` and reading records meanwhile, so the run says
  how long they wait. A commit that times out is sent again and counted. The start is measured twice: on the machine itself,
  and in a Linux container limited to `--memory` without swap and to `--cpus`, like a small server (`--memory none` leaves
  this out). Exit code 137 means the container was killed for memory.
- **Searches**, `--runs` of each kind over all types: p50, p95 and the slowest, how many found the record looked for, and how
  many answers held an empty group with `more`. `--only names` runs the searches for names only and leaves out the first start. Times are of `GlobalSearch` over PostgreSQL, without HTTP.
