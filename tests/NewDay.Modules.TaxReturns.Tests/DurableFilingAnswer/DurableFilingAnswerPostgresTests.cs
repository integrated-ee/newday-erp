using NewDay.Kernel;
using NewDay.Kernel.Postgres;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using static NewDay.Modules.TaxReturns.Tests.Settlement.SettlementTestData;
using static NewDay.Modules.TaxReturns.Tests.TaxReturnTestData;

namespace NewDay.Modules.TaxReturns.Tests.DurableFilingAnswer;

/// <summary>
/// Spec durable-filing-answer DF28 and DF29 on the PostgreSQL kernel (Testcontainers; needs Docker): a real restart (a
/// new kernel on the same database and a new worker) records the authority's answer without submitting again, and a
/// void answer with no open period commits and its reversal posts when December is reopened.
/// </summary>
public sealed class DurableFilingAnswerPostgresTests(TaxReturnsPostgres postgres) : IClassFixture<TaxReturnsPostgres>
{
    private static readonly TenantId Tenant = TestContexts.Default.Tenant;

    private static async Task<ExecutionResult> ExecAsync(PostgresKernel kernel, Command command, CommandContext? context = null)
    {
        var result = await kernel.ExecuteAsync(context ?? TestContexts.Default, CommandPlan.Of(command), Ct);
        Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())} must commit, but got {Json(result.Errors)}");
        return result;
    }

    private static async Task GivensAsync(PostgresKernel kernel, params Command[] more)
    {
        foreach (var command in new Command[] { NewCompany(), ApplyPack() }.Concat(Parties()).Concat(more))
        {
            await ExecAsync(kernel, command);
        }
    }

    private static async Task<TaxPeriodState?> PeriodAsync(PostgresKernel kernel, string returnCode) =>
        (await kernel.GetStateAsync(Tenant, TaxReturnStreams.Period(Company, returnCode, November), Ct))?.State as TaxPeriodState;

    [Fact]
    public async Task DF28_a_restart_on_postgres_records_the_answer_without_a_second_submission()
    {
        // [SCENARIO] DF28: the process stops after the authority accepted and before the record commits; a new kernel on
        // the same database and a new worker handle the redelivered event.
        var database = await postgres.CreateDatabaseAsync();
        var channel = FakeFilingChannel.Accepting("R-1");
        RecordedEvent trigger;
        await using (var first = await PostgresKernel.CreateAsync(database, CoreModules(), new PostgresKernelOptions(), Ct))
        {
            await GivensAsync(first, File(Test, November, TestReturnModule.FakeChannel));
            trigger = (await first.ReadStreamAsync(Tenant, TaxReturnStreams.Period(Company, Test, November), Ct)).Last(e => e.Event is TaxReturnFiled);

            var crash = await Record.ExceptionAsync(() => new TaxFilingWorker(new CrashingKernel(first, CrashPoint.BeforeRecord), first, [channel], Tenant).HandleAsync(trigger, Ct));

            Assert.IsType<ProcessCrashedException>(crash);
            Assert.Single(channel.Submissions);
            Assert.Equal(TaxFilingStatus.Pending, (await PeriodAsync(first, Test))!.Filings.Single().Status);
        }

        await using var restarted = await PostgresKernel.CreateAsync(database, CoreModules(), new PostgresKernelOptions(), Ct);
        var outcome = await new TaxFilingWorker(restarted, restarted, [channel], Tenant).HandleAsync(trigger, Ct);

        Assert.Equal(TaxFilingOutcome.Accepted, outcome);
        Assert.Single(channel.Submissions);
        var stream = await restarted.ReadStreamAsync(Tenant, TaxReturnStreams.Period(Company, Test, November), Ct);
        Assert.Equal(
            Json(new TaxFilingResultRecorded(Test, November, 1, TaxFilingOutcome.Accepted, "R-1", [])),
            Json(Assert.Single(stream.Select(e => e.Event).OfType<TaxFilingResultRecorded>())));
        var filing = (await PeriodAsync(restarted, Test))!.Filings.Single();
        Assert.Equal((TaxFilingStatus.Accepted, "R-1"), (filing.Status, filing.Reference));

        // A further redelivery (another restart) changes nothing.
        Assert.Null(await new TaxFilingWorker(restarted, restarted, [channel], Tenant).HandleAsync(trigger, Ct));
        Assert.Single(channel.Submissions);
    }

    [Fact]
    public async Task DF29_a_void_answer_with_no_open_period_commits_on_postgres_and_reopening_posts_the_reversal()
    {
        // [SCENARIO] DF29: DF1 and DF2 on PostgreSQL.
        await using var pg = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), EstonianModules(), new PostgresKernelOptions(), Ct);
        await GivensAsync(pg, [.. NovemberDocuments(), File(Kmd, November, KmdReturn.ChannelCode), new ClosePeriod(Id(), December), new ClosePeriod(Id(), November)]);

        var answer = await pg.ExecuteAsync(As(ActorKind.System), CommandPlan.Of(new RecordTaxFilingResult(Id(), Kmd, November, 1, TaxFilingOutcome.Rejected, null, ["x"])), Ct);

        Assert.True(answer.Committed && answer.Succeeded, Json(answer.Errors));
        Assert.Equal(["vat.filing-result-recorded", "vat.settlement-reversal-pending"], Names(answer));
        Assert.Empty(answer.JournalEntries);
        Assert.Single(await pg.FindEntriesAsync(Tenant, Company, new EntryQuery(DocumentNo: "KMD-2026-11-1"), 100, null, Ct));
        Assert.True(Assert.Single((await PeriodAsync(pg, Kmd))!.Settlements!).ReversalPending);
        var pendingRow = (await pg.GetStateAsync(Tenant, TaxReturnStreams.PendingReversals(Company), Ct))?.State as TaxPendingReversals;
        Assert.Equal([new TaxPendingReversal(Kmd, November, 1)], pendingRow?.Reversals ?? []);

        var reopen = await ExecAsync(pg, new ReopenPeriod(Id(), December));

        Assert.Equal((Dec(1), "KMD-2026-11-1"), (Reversed(reopen).PostingDate, Reversed(reopen).DocumentNo));
        Assert.Equal(2, (await pg.FindEntriesAsync(Tenant, Company, new EntryQuery(DocumentNo: "KMD-2026-11-1"), 100, null, Ct)).Count);
        var balances = await pg.SummarizeAccountBalancesAsync(Tenant, Company, [Input, Output, SelfAssessed, Authority], null, Ct);
        Assert.Equal(
            (609.60m, -585.00m, -312.00m, 0.00m),
            (balances.GetValueOrDefault(Input), balances.GetValueOrDefault(Output), balances.GetValueOrDefault(SelfAssessed), balances.GetValueOrDefault(Authority)));
        var settlement = Assert.Single((await PeriodAsync(pg, Kmd))!.Settlements!);
        Assert.Equal((false, true), (settlement.ReversalPending, settlement.Reversed));
    }

    [Fact]
    public async Task DF29a_an_answer_and_a_reopening_committing_at_once_never_leave_a_reversal_pending()
    {
        // [SCENARIO] DF29a: the reactor reads the per-company pending-reversals row with a version read, so a recorded
        // answer and a reopening that race either see each other or conflict. Repeated on fresh databases; at quiescence
        // nothing is pending while 1 Dec is open, and the reversal posted exactly once.
        for (var round = 0; round < 8; round++)
        {
            await using var pg = await PostgresKernel.CreateAsync(await postgres.CreateDatabaseAsync(), EstonianModules(), new PostgresKernelOptions(), Ct);
            await GivensAsync(pg, SaleToD(Nov(10), 100.00m), File(Kmd, November, KmdReturn.ChannelCode), new ClosePeriod(Id(), December), new ClosePeriod(Id(), November));
            var go = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var answer = Task.Run(
                async () =>
                {
                    await go.Task;
                    return await pg.ExecuteAsync(As(ActorKind.System), CommandPlan.Of(new RecordTaxFilingResult(Id(), Kmd, November, 1, TaxFilingOutcome.Rejected, null, ["x"])), Ct);
                },
                Ct);
            var reopen = Task.Run(
                async () =>
                {
                    await go.Task;
                    return await pg.ExecuteAsync(TestContexts.Default, CommandPlan.Of(new ReopenPeriod(Id(), December)), Ct);
                },
                Ct);
            go.SetResult();
            var results = await Task.WhenAll(answer, reopen);

            Assert.All(results, r => Assert.True(r.Committed && r.Succeeded, Json(r.Errors)));
            var row = (await pg.GetStateAsync(Tenant, TaxReturnStreams.PendingReversals(Company), Ct))?.State as TaxPendingReversals;
            Assert.Empty(row?.Reversals ?? []);
            var stream = await pg.ReadStreamAsync(Tenant, TaxReturnStreams.Period(Company, Kmd, November), Ct);
            var reversed = Assert.Single(stream.Select(e => e.Event).OfType<TaxSettlementReversed>());
            Assert.Equal(Dec(1), reversed.PostingDate);
            Assert.Equal(2, (await pg.FindEntriesAsync(Tenant, Company, new EntryQuery(DocumentNo: "KMD-2026-11-1"), 100, null, Ct)).Count);
            var balances = await pg.SummarizeAccountBalancesAsync(Tenant, Company, [Authority], null, Ct);
            Assert.Equal(0.00m, balances.GetValueOrDefault(Authority));
            Assert.Equal((false, true), (Assert.Single((await PeriodAsync(pg, Kmd))!.Settlements!).ReversalPending, Assert.Single((await PeriodAsync(pg, Kmd))!.Settlements!).Reversed));
        }
    }
}
