using System.Diagnostics;
using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Modules.Purchasing;
using Npgsql;
using static NewDay.Modules.Banking.Tests.BankTestData;

namespace NewDay.Modules.Banking.Tests;

/// <summary>A throwaway PostgreSQL 17 server for the read-ahead tests (Testcontainers; needs Docker).</summary>
public sealed class BankPrefetchPostgres : PostgresFixture, IAsyncLifetime;

/// <summary>
/// #786 (docs/adr/0047-prefetch-hint.md) in the statement import: a debit to a vendor's bank account looks for the one open
/// invoice of that amount (B28) among all the vendor's documents. They are named before they are read, a page at a time: far
/// fewer round trips than documents, and the outcome, the ordered reads and the refusals of the in-memory kernel, whose reads
/// ignore the hint.
/// </summary>
public sealed class BankProposalPrefetchPostgresTests(BankPrefetchPostgres postgres) : IClassFixture<BankPrefetchPostgres>
{
    private const int Many = 230;

    /// <summary>LHV, vendor V with A in effect, and <paramref name="invoices"/> open invoices of 1,001.00, 1,002.00, ...</summary>
    private static async Task GivenAsync(IKernel kernel, DateTimeOffset signedInAt, int invoices)
    {
        var (p, q, r) = (P with { SignedInAt = signedInAt }, Q with { SignedInAt = signedInAt }, R with { SignedInAt = signedInAt });
        (CommandContext Context, Command Command)[] givens =
        [
            (p, NewCompany()),
            (p, ApplyPack()),
            (p, NewLhv()),
            (q, NewVendor(bankAccounts: [new VendorBankAccount(IbanA, BicA)])),
            (p, new SetVendorCallbackPhone(Id(), VendorV, CallbackPhoneAsTyped)),
            (p, new RecordVendorBankAccountCallback(Id(), VendorV, 1, CallbackPhone, new DateTimeOffset(2026, 11, 20, 9, 0, 0, TimeSpan.Zero), CallbackOutcome.Confirmed)),
            (r, new ConfirmVendorBankAccountChange(Id(), VendorV, 1)),
            .. Enumerable.Range(1, invoices).Select(i => (p, (Command)PurchaseInvoice(1000.00m + i, FormattableString.Invariant($"A-{i}")))),
        ];
        foreach (var (context, command) in givens)
        {
            var result = await kernel.ExecuteAsync(context, CommandPlan.Of(command), Ct);
            Assert.True(result.Committed && result.Succeeded, $"{command.GetType().Name}: {Json(result.Errors)}");
        }
    }

    /// <summary>One statement: a debit whose amount is the last invoice's, one that is the first's, one that is nobody's.</summary>
    private static ImportBankStatement Import(int invoices) => Statement(
        "S-PAGES",
        0m,
        Debit(1000.00m + invoices, iban: IbanA),
        Debit(1001.00m, iban: IbanA),
        Debit(5.00m, iban: IbanA));

    private static string Outcome(ExecutionResult result) => Json(new
    {
        result.Committed,
        result.Succeeded,
        result.Errors,
        steps = result.Steps.Select(s => new
        {
            s.Errors,
            events = s.Events.Select(e => new { stream = e.Stream.ToString(), e.Event }).ToArray(),
            reads = s.Reads.Select(r => r.ToString()).ToArray(),
        }).ToArray(),
    });

    [Fact]
    public async Task A_vendor_with_many_documents_is_read_in_pages_with_the_result_and_the_reads_of_the_memory_kernel()
    {
        // [SCENARIO] Modules.Banking.md "a vendor's open items are named before they are read", with B28: 230 open invoices.
        var clock = new FixedClock(DateTimeOffset.UtcNow);
        var import = Import(Many);
        var memory = new InMemoryKernel(ModuleCatalog.Build(AllModules()), clock);
        await GivenAsync(memory, clock.Now, Many);
        var expected = await memory.ExecuteAsync(P with { SignedInAt = clock.Now }, CommandPlan.Of(import), Ct);
        Assert.True(expected.Committed, Json(expected.Errors));
        var proposals = All<BankEntryImported>(expected).Select(e => e.Proposal).ToArray();
        Assert.Equal("PI-" + Many, Assert.Single(proposals[0]!.Applications!).DocumentNo);
        Assert.Equal("PI-1", Assert.Single(proposals[1]!.Applications!).DocumentNo);
        Assert.Null(proposals[2]);

        var database = await postgres.CreateDatabaseAsync();
        await using var kernel = await PostgresKernel.CreateAsync(database, AllModules(), new PostgresKernelOptions { Time = clock }, Ct);
        await GivenAsync(kernel, clock.Now, Many);
        var context = P with { SignedInAt = clock.Now };
        using var statements = new StatementCounter(database);
        var simulated = await kernel.SimulateAsync(context, CommandPlan.Of(import), Ct);
        var count = statements.Count;
        var executed = await kernel.ExecuteAsync(context, CommandPlan.Of(import), Ct);

        Assert.Equal(Outcome(expected), Outcome(executed));
        Assert.Equal(Json(executed.Steps[0].Reads), Json(simulated.Steps[0].Reads));
        Assert.True(executed.Steps[0].Reads.Count > Many, "Control: the import reads every document of the vendor.");
        Assert.InRange(count, 1, Many / 3);
    }

    [Theory]
    [InlineData(150)]
    [InlineData(220)]
    public async Task A_vendor_with_more_documents_than_the_plan_may_touch_is_refused_as_in_memory(int limit)
    {
        // [SCENARIO] ADR 0047 "nothing in the footprint": the plan's footprint limit stops the reads at the same place with
        // the same refusal, whatever was named ahead.
        var clock = new FixedClock(DateTimeOffset.UtcNow);
        var import = Import(Many);
        var full = new InMemoryKernel(ModuleCatalog.Build(AllModules()), clock) { MaxPlanFootprint = limit };
        await GivenAsync(full, clock.Now, Many);
        var expected = await full.ExecuteAsync(P with { SignedInAt = clock.Now }, CommandPlan.Of(import), Ct);
        Assert.False(expected.Committed);

        var database = await postgres.CreateDatabaseAsync();
        await using (var setup = await PostgresKernel.CreateAsync(database, AllModules(), new PostgresKernelOptions { Time = clock }, Ct))
        {
            await GivenAsync(setup, clock.Now, Many);
        }

        await using var kernel = await PostgresKernel.CreateAsync(database, AllModules(), new PostgresKernelOptions { Time = clock, MaxPlanFootprint = limit }, Ct);
        var executed = await kernel.ExecuteAsync(P with { SignedInAt = clock.Now }, CommandPlan.Of(import), Ct);

        Assert.False(executed.Committed);
        Assert.Equal(Json(expected.Errors), Json(executed.Errors));
        Assert.Null(await kernel.GetStateAsync(Tenant, BankStreams.Statement(Company, Lhv, "S-PAGES"), Ct));
    }

    /// <summary>Counts the SQL commands Npgsql sends to one database, through its activity source.</summary>
    private sealed class StatementCounter : IDisposable
    {
        private readonly ActivityListener _listener;
        private int _count;

        public StatementCounter(string connectionString)
        {
            var database = new NpgsqlConnectionStringBuilder(connectionString).Database;
            _listener = new ActivityListener
            {
                ShouldListenTo = source => source.Name.StartsWith("Npgsql", StringComparison.Ordinal),
                Sample = (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllDataAndRecorded,
                ActivityStopped = activity =>
                {
                    var name = activity.GetTagItem("db.namespace") ?? activity.GetTagItem("db.name");
                    var text = activity.GetTagItem("db.query.text") ?? activity.GetTagItem("db.statement");
                    if (string.Equals(name as string, database, StringComparison.Ordinal) && text is not null)
                    {
                        Interlocked.Increment(ref _count);
                    }
                },
            };
            System.Diagnostics.ActivitySource.AddActivityListener(_listener);
        }

        public int Count => Volatile.Read(ref _count);

        public void Dispose() => _listener.Dispose();
    }
}
