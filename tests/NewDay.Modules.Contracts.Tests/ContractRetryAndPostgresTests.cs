using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Modules.Sales;
using static NewDay.Modules.Contracts.Tests.ContractTestData;

namespace NewDay.Modules.Contracts.Tests;

/// <summary>A throwaway PostgreSQL 17 server for this class (Testcontainers; needs Docker).</summary>
public sealed class ContractsPostgres : PostgresFixture, IAsyncLifetime;

/// <summary>Spec contracts C34 in memory: retrying a billing run returns its stored result and writes nothing.</summary>
public sealed class ContractRetryTests
{
    [Fact]
    public void C34_retrying_a_run_with_the_same_command_id_returns_the_stored_result_and_writes_nothing()
    {
        // [SCENARIO] C34
        var kernel = NewKernel(Ct1Contract());
        var run = Run(Nov(1));
        var first = Run(kernel, run);
        var log = kernel.Log.Count;
        var journal = kernel.Journal.Count;

        var again = kernel.Execute(TestContexts.Default, CommandPlan.Of(run));

        Assert.True(again.Committed && again.Duplicate, Json(again.Errors));
        Assert.Equal(["SI-1"], again.Numbers.Select(n => n.Value).ToArray());
        Assert.Equal(first.Numbers, again.Numbers);
        Assert.Equal((log, journal), (kernel.Log.Count, kernel.Journal.Count));
        Assert.Equal(1L, LastInvoiceNo(kernel));
        Assert.Single(Billing(kernel, Ct1)!.Periods);
    }

    [Fact]
    public void C34_retrying_bill_period_and_the_credit_returns_the_stored_results()
    {
        var kernel = NewKernel(Ct1Contract(), Run(Nov(1)));
        var credit = Credit("SI-1", Nov(5));
        var bill = BillPeriod(Ct1, Nov(1), Nov(6));
        Run(kernel, credit);
        Run(kernel, bill);
        var log = kernel.Log.Count;

        var creditAgain = kernel.Execute(TestContexts.Default, CommandPlan.Of(credit));
        var billAgain = kernel.Execute(TestContexts.Default, CommandPlan.Of(bill));

        // The "already invoiced" check never refuses the retry of the command that invoiced the period.
        Assert.True(creditAgain.Duplicate && creditAgain.Committed, Json(creditAgain.Errors));
        Assert.True(billAgain.Duplicate && billAgain.Committed, Json(billAgain.Errors));
        Assert.Equal(log, kernel.Log.Count);
        Assert.Equal(2L, LastInvoiceNo(kernel));
        Assert.Equal([("SI-1", "SC-1"), ("SI-2", (string?)null)], Billing(kernel, Ct1)!.Periods.Select(p => (p.InvoiceNo, p.CreditMemoNo)).ToArray());
    }

    [Fact]
    public void A_run_with_an_id_already_used_for_another_payload_is_refused()
    {
        var kernel = NewKernel(Ct1Contract());
        var id = Guid.NewGuid();
        Run(kernel, Run(Nov(1), commandId: id));

        var other = kernel.Execute(TestContexts.Default, CommandPlan.Of(Run(Dec(1), commandId: id)));

        Assert.False(other.Committed);
        Assert.Equal(1L, LastInvoiceNo(kernel));
    }
}

/// <summary>
/// Spec contracts C35–C36 on the PostgreSQL kernel (needs Docker): concurrent runs invoice each period once, and the
/// contract scenarios give the same events, lines and numbers as in memory.
/// </summary>
public sealed class ContractPostgresTests(ContractsPostgres postgres) : IClassFixture<ContractsPostgres>
{
    private static readonly DateTimeOffset AtNine = new(2026, 11, 1, 9, 0, 0, TimeSpan.Zero);

    // Fixed command ids: ids derive stream versions, plan ids and the audit, so both kernels get the same commands.
    private static Guid Cmd(int n) => new(FormattableString.Invariant($"c7c00000-0000-4000-8000-{n:D12}"));

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private static Command[] Givens() =>
    [
        NewCompany(Cmd(1)),
        ApplyPack(Cmd(2)),
        CustomerCCommand(Cmd(3)),
        CustomerDCommand(Cmd(4)),
        Ct1Contract(commandId: Cmd(5)),
    ];

    /// <summary>C6, C19, C23 and C24 in order.</summary>
    private static Command[] Script() =>
    [
        .. Givens(),
        Run(Nov(1), commandId: Cmd(6)),
        new IndexContractPrices(Cmd(7), Ct1, 3.5m, Dec(1)),
        Run(Dec(1), commandId: Cmd(8)),
        new PostSalesCreditMemo(Cmd(9), "SI-1", Nov(5)),
        new BillContractPeriod(Cmd(10), Ct1, Nov(1), Nov(6)),
    ];

    [Fact]
    public async Task C35_two_runs_for_the_same_day_at_the_same_moment_invoice_november_once()
    {
        // [SCENARIO] C35: both leave the barrier together, so they race for CT-1's billing ledger and the SI series.
        await using var pg = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), AllModules(), cancellationToken: Ct);
        foreach (var command in Givens())
        {
            var given = await pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(command), Ct);
            Assert.True(given.Committed && given.Succeeded, Json(given.Errors));
        }

        using var start = new Barrier(2);
        var results = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => Task.Run(
            () =>
            {
                start.SignalAndWait(Ct);
                return pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(Run(Nov(1))), Ct);
            },
            Ct)));

        // One run invoiced November; the other was rerun on the new state and found nothing due (or was refused).
        Assert.Single(results, r => r.Committed && r.Events.Any(e => e.Event is ContractPeriodInvoiced));
        Assert.Equal(1L, await pg.LastSequenceAsync(Company, SalesNumberSeries.Invoice, Ct));
        Assert.Single(await pg.ReadJournalAsync(Ct));
        var billing = await pg.StateAsync<ContractBillingState>(ContractStreams.Billing(Company, Ct1), Ct);
        Assert.Equal("SI-1", Assert.Single(billing!.Periods).InvoiceNo);
        var ledger = await pg.ReadStreamAsync(Tenant, ContractStreams.Billing(Company, Ct1), Ct);
        Assert.Single(ledger, e => e.Event is ContractPeriodInvoiced);
    }

    [Fact]
    public async Task C35_concurrent_runs_of_many_contracts_keep_invoice_numbers_gapless_and_each_period_billed_once()
    {
        await using var pg = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), AllModules(), cancellationToken: Ct);
        var codes = Enumerable.Range(1, 8).Select(n => FormattableString.Invariant($"CT-{n:D2}")).ToArray();
        foreach (var command in Givens().Take(4).Concat(codes.Select(c => (Command)MonthlyContract(c, Oct(1), Line("Seat", 1m, 10.00m)))))
        {
            Assert.True((await pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(command), Ct)).Committed);
        }

        // Every contract runs on its own and also all together, at once: October and November for each, once.
        var runs = codes.Select(c => Run(Nov(1), c)).Append(Run(Nov(1))).Append(Run(Nov(1))).ToArray();
        await Task.WhenAll(runs.Select(r => Task.Run(() => pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(r), Ct), Ct)));

        // A run that lost every retry to the others may have been refused; one more run afterwards bills what is left.
        var last = await pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(Run(Nov(1))), Ct);
        Assert.True(last.Committed, Json(last.Errors));

        Assert.Equal(16L, await pg.LastSequenceAsync(Company, SalesNumberSeries.Invoice, Ct));
        var invoiced = new List<(string, DateOnly, string)>();
        foreach (var code in codes)
        {
            var billing = await pg.StateAsync<ContractBillingState>(ContractStreams.Billing(Company, code), Ct);
            Assert.Equal([Oct(1), Nov(1)], billing!.Periods.Select(p => p.PeriodStart).Order().ToArray());
            invoiced.AddRange(billing.Periods.Select(p => (code, p.PeriodStart, p.InvoiceNo)));
        }

        Assert.Equal(Enumerable.Range(1, 16).Select(n => FormattableString.Invariant($"SI-{n}")).Order(StringComparer.Ordinal), invoiced.Select(i => i.Item3).Order(StringComparer.Ordinal));
        Assert.Equal(16, (await pg.ReadJournalAsync(Ct)).Count);
    }

    [Fact]
    public async Task C36_the_contract_scenarios_agree_on_postgres_and_in_memory()
    {
        // [SCENARIO] C36: C6, C19, C23, C24.
        var clock = new FixedClock(AtNine);
        var memory = new InMemoryKernel(ModuleCatalog.Build(AllModules()), clock);
        await using var pg = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), AllModules(), new PostgresKernelOptions { Time = clock }, Ct);

        var inMemory = await PlayAsync(memory);
        var onPostgres = await PlayAsync(pg);

        Assert.Equal(["SI-1", "SI-2", "SC-1", "SI-3"], inMemory.Numbers);
        Assert.Equal(inMemory.Numbers, onPostgres.Numbers);
        Assert.Equal(inMemory.Steps, onPostgres.Steps);
        Assert.Equal(
            Json(new ContractBillingState(Ct1, [
                new ContractBilledPeriod(Nov(1), Nov(30), "SI-1", 349.90m, "SC-1"),
                new ContractBilledPeriod(Dec(1), Dec(31), "SI-2", 362.15m),
                new ContractBilledPeriod(Nov(1), Nov(30), "SI-3", 349.90m),
            ])),
            inMemory.Billing);
        Assert.Equal(inMemory.Billing, onPostgres.Billing);
        Assert.Equal(inMemory.Contract, onPostgres.Contract);
    }

    [Fact]
    public async Task C48_bill_period_racing_a_run_for_the_same_period_invoices_it_once()
    {
        // [SCENARIO] C48
        await using var pg = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), AllModules(), cancellationToken: Ct);
        foreach (var command in Givens())
        {
            Assert.True((await pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(command), Ct)).Committed);
        }

        using var start = new Barrier(2);
        Command[] racers = [BillPeriod(Ct1, Nov(1), Nov(1)), Run(Nov(1))];
        var results = await Task.WhenAll(racers.Select(c => Task.Run(
            () =>
            {
                start.SignalAndWait(Ct);
                return pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(c), Ct);
            },
            Ct)));

        Assert.Single(results, r => r.Committed && r.Events.Any(e => e.Event is ContractPeriodInvoiced));
        Assert.All(results.Where(r => !r.Committed), r => Assert.Contains(r.Errors, e => e.Code == ContractErrors.PeriodAlreadyInvoiced));
        Assert.Equal(1L, await pg.LastSequenceAsync(Company, SalesNumberSeries.Invoice, Ct));
        var billing = await pg.StateAsync<ContractBillingState>(ContractStreams.Billing(Company, Ct1), Ct);
        Assert.Equal(("SI-1", Nov(1)), (Assert.Single(billing!.Periods).InvoiceNo, billing.Periods[0].PeriodStart));
        Assert.Single(await pg.ReadJournalAsync(Ct));
    }

    [Fact]
    public async Task C49_a_credit_memo_racing_a_run_is_recorded_and_the_credited_period_is_not_billed_again()
    {
        // [SCENARIO] C49
        await using var pg = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), AllModules(), cancellationToken: Ct);
        foreach (var command in Givens().Append(Run(Nov(1))))
        {
            Assert.True((await pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(command), Ct)).Committed);
        }

        using var start = new Barrier(2);
        Command[] racers = [Credit("SI-1", Nov(5)), Run(Dec(1))];
        var results = await Task.WhenAll(racers.Select(c => Task.Run(
            () =>
            {
                start.SignalAndWait(Ct);
                return pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(c), Ct);
            },
            Ct)));

        Assert.All(results, r => Assert.True(r.Committed && r.Succeeded, Json(r.Errors)));
        var billing = await pg.StateAsync<ContractBillingState>(ContractStreams.Billing(Company, Ct1), Ct);
        Assert.Equal(
            Json(new ContractBillingState(Ct1, [new ContractBilledPeriod(Nov(1), Nov(30), "SI-1", 349.90m, "SC-1"), new ContractBilledPeriod(Dec(1), Dec(31), "SI-2", 349.90m)])),
            Json(billing));
        Assert.Equal(2L, await pg.LastSequenceAsync(Company, SalesNumberSeries.Invoice, Ct));
        Assert.Equal(1L, await pg.LastSequenceAsync(Company, SalesNumberSeries.CreditMemo, Ct));
        var ledger = await pg.ReadStreamAsync(Tenant, ContractStreams.Billing(Company, Ct1), Ct);
        Assert.Single(ledger, e => e.Event is ContractPeriodCredited);
        Assert.Equal(2, ledger.Count(e => e.Event is ContractPeriodInvoiced));
    }

    private sealed record Outcome(string Steps, IReadOnlyList<string> Numbers, string Billing, string Contract);

    private static async Task<Outcome> PlayAsync(IKernel kernel)
    {
        var steps = new List<object>();
        var numbers = new List<string>();
        foreach (var command in Script())
        {
            var result = await kernel.ExecuteAsync(TestContexts.Default, CommandPlan.Of(command), Ct);
            Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())} must commit, but got {Json(result.Errors)}");
            steps.Add(result.Steps.Select(s => new { s.Command, s.Events, s.JournalEntries, s.Numbers, s.Errors, s.Records }).ToArray());
            // Integration of 2 Dec: the document numbers only; #325 also draws customer numbers (C-0001) when the script creates one.
            numbers.AddRange(result.Numbers.Select(n => n.Value).Where(n => !n.StartsWith("C-", StringComparison.Ordinal)));
        }

        var billing = kernel is InMemoryKernel memory
            ? memory.State<ContractBillingState>(ContractStreams.Billing(Company, Ct1))
            : await ((PostgresKernel)kernel).StateAsync<ContractBillingState>(ContractStreams.Billing(Company, Ct1), Ct);
        var contract = kernel is InMemoryKernel m2
            ? m2.State<ContractState>(ContractStreams.Contract(Company, Ct1))
            : await ((PostgresKernel)kernel).StateAsync<ContractState>(ContractStreams.Contract(Company, Ct1), Ct);

        return new Outcome(Json(steps), numbers, Json(billing), Json(contract));
    }
}
