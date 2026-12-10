using CsCheck;
using NewDay.Kernel.Testing;
using NewDay.Kernel.Tests.Toy;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;
using static NewDay.Kernel.Tests.Toy.ToyModule;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>How hard a property is pushed on a kernel.</summary>
/// <param name="Iterations">Random sequences to try.</param>
/// <param name="MaxLength">Most plans in one sequence.</param>
/// <param name="Threads">Sequences run at once (each on its own fresh kernel).</param>
public sealed record PropertyBudget(int Iterations, int MaxLength, int Threads);

/// <summary>
/// #25 and #26 invariants under random command sequences, on both kernels: every entry balances and
/// the trial balance is zero; replay equals state; simulate equals execute and writes nothing; a
/// refused plan changes nothing; invoice numbers are gapless; closed periods refuse postings; and
/// reversals restore balances.
/// </summary>
public abstract class KernelPropertyTests(IKernelFactory factory, PropertyBudget budget)
{
    private static readonly (CompanyId, string)[] OtherSeries = [(TestContexts.Default.Company, "other")];

    /// <summary>Simulates, checks nothing changed, executes, checks both agree and that a refusal changed nothing.</summary>
    private static async Task<ExecutionResult> SimulateThenExecuteAsync(IKernelUnderTest kernel, CommandPlan plan)
    {
        var before = await Canon.StateAsync(kernel, OtherSeries);
        var simulated = await kernel.SimulateAsync(plan);
        Assert.Equal(before, await Canon.StateAsync(kernel, OtherSeries));

        var executed = await kernel.ExecuteAsync(plan);
        Assert.Equal(Canon.Steps(simulated), Canon.Steps(executed));
        Assert.Equal(executed.Succeeded, executed.Committed);
        if (!executed.Committed)
        {
            Assert.Equal(before, await Canon.StateAsync(kernel, OtherSeries));
        }

        return executed;
    }

    private Task SampleAsync(Gen<Command[][]> sequences, Func<Command[][], Task> property) =>
        Check.SampleAsync(sequences, property, iter: budget.Iterations, threads: budget.Threads);

    [Fact]
    public Task Random_toy_sequences_keep_the_ledger_balanced_replayable_simulatable_and_numbers_gapless() =>
        SampleAsync(KernelProperties.Sequences(Generators.Toy, budget.MaxLength, maxPlanSize: 3), async sequence =>
        {
            // [SCENARIO] #25/#26 invariants from CLAUDE.md: every journal entry sums to zero; replaying
            // events rebuilds identical state; simulate and commit are one path; invoice numbers are
            // gapless. Plus "customer deposits on the ledger = sum of account balances", the toy analogue
            // of "inventory account = stock on hand".
            await using var kernel = await factory.StartAsync(new ToyModule(), new ToyPolicyModule());
            await kernel.GivenAsync(ToyInvoiceSeries());

            foreach (var commands in sequence)
            {
                await SimulateThenExecuteAsync(kernel, CommandPlan.Of(commands));
            }

            await Ledger.AssertBalancedAsync(kernel);
            Assert.Equal(Canon.Streams(await kernel.StreamsAsync()), Canon.Streams(await kernel.ReplayAsync()));

            var balances = 0m;
            foreach (var account in Generators.ToyAccounts)
            {
                balances += (await kernel.StateAsync<ToyAccount>(Account(account)))?.Balance ?? 0m;
            }

            Assert.Equal(balances, -Ledger.TrialBalance(await kernel.JournalAsync()).GetValueOrDefault("2000"));

            var numbers = (await kernel.LogAsync()).Select(e => e.Event).OfType<InvoiceIssued>().Select(i => i.InvoiceNo).ToArray();
            Assert.Equal(Enumerable.Range(1, numbers.Length).Select(n => "SI-" + n), numbers);
            Assert.Equal(numbers.Length, await kernel.LastSequenceAsync(Ctx.Company, InvoiceSeries));
        });

    [Fact]
    public Task Random_period_and_posting_sequences_refuse_closed_periods_and_reversals_restore_balances() =>
        SampleAsync(KernelProperties.Sequences(Generators.Ledger, budget.MaxLength, maxPlanSize: 1), async sequence =>
        {
            // [SCENARIO] #26: (1) a posting commits exactly when PeriodCalendar.Check allows its date for
            // its command, and is otherwise refused with the code of the period's status; (2) a reversal
            // posts on the first open date on or after the original date and keeps the original tax
            // date; (3) at the end the trial balance equals that of the un-reversed postings only, so
            // compensation restores balances; plus balance and replay as above.
            await using var kernel = await factory.StartAsync(new LedgerModule());

            foreach (var commands in sequence)
            {
                var command = commands[0];
                var calendar = await kernel.StateAsync<PeriodCalendar>(Periods.Calendar(Ctx.Company));
                var document = command switch
                {
                    PostDocument p => await kernel.StateAsync<LedgerDocument>(LedgerModule.Document(p.DocumentId)),
                    ReverseDocument r => await kernel.StateAsync<LedgerDocument>(LedgerModule.Document(r.DocumentId)),
                    _ => null,
                };

                var result = await SimulateThenExecuteAsync(kernel, CommandPlan.Of(command));

                switch (command)
                {
                    case PostDocument when document is not null:
                        Assert.Equal("ledger-test.document-exists", Assert.Single(result.Errors).Code);
                        break;
                    case PostDocument post:
                        var verdict = PeriodCalendar.Check(calendar, post.PostingDate, LedgerModule.PostDocumentName);
                        if (verdict.Allowed)
                        {
                            Assert.True(result.Committed, $"Posting on {post.PostingDate} is allowed by the calendar and must commit, but got {Canon.Json(result.Errors)}.");
                        }
                        else
                        {
                            var expected = verdict.Status switch
                            {
                                PeriodStatus.Closed => PeriodErrorCodes.Closed,
                                PeriodStatus.SoftClosed => PeriodErrorCodes.SoftClosed,
                                _ => PeriodErrorCodes.NotOpen,
                            };
                            Assert.Equal(expected, Assert.Single(result.Errors).Code);
                        }

                        break;
                    case ReverseDocument when document is null:
                        Assert.Equal("ledger-test.document-not-found", Assert.Single(result.Errors).Code);
                        break;
                    case ReverseDocument when document is { ReversedOn: not null }:
                        Assert.Equal("ledger-test.already-reversed", Assert.Single(result.Errors).Code);
                        break;
                    case ReverseDocument when document is { } posted:
                        var date = PeriodCalendar.FirstOpenOnOrAfter(calendar, posted.PostingDate);
                        if (date is null)
                        {
                            Assert.Equal("ledger-test.no-open-period", Assert.Single(result.Errors).Code);
                            break;
                        }

                        Assert.True(result.Committed, $"A reversal on the first open date must commit, but got {Canon.Json(result.Errors)}.");
                        var reversal = Assert.Single(result.JournalEntries);
                        Assert.Equal(date, reversal.PostingDate);
                        Assert.All(reversal.Lines, l => Assert.Equal(posted.TaxDate ?? posted.PostingDate, l.TaxDate));
                        Assert.Equal(
                            [("1200", -posted.Amount), ("3000", posted.Amount)],
                            reversal.Lines.Select(l => (l.Account, l.Amount.Amount)));
                        break;
                    default:
                        Assert.All(result.Errors, e => Assert.StartsWith("period.", e.Code, StringComparison.Ordinal));
                        break;
                }
            }

            await Ledger.AssertBalancedAsync(kernel);
            Assert.Equal(Canon.Streams(await kernel.StreamsAsync()), Canon.Streams(await kernel.ReplayAsync()));

            var unreversed = 0m;
            foreach (var id in Generators.Documents)
            {
                if (await kernel.StateAsync<LedgerDocument>(LedgerModule.Document(id)) is { ReversedOn: null } open)
                {
                    unreversed += open.Amount;
                }
            }

            var trialBalance = Ledger.TrialBalance(await kernel.JournalAsync());
            Assert.Equal(unreversed, trialBalance.GetValueOrDefault("1200"));
            Assert.Equal(-unreversed, trialBalance.GetValueOrDefault("3000"));
        });
}

public sealed class InMemoryKernelPropertyTests() : KernelPropertyTests(new InMemoryKernelFactory(), new PropertyBudget(Iterations: 100, MaxLength: 25, Threads: Environment.ProcessorCount));

/// <summary>On PostgreSQL every sequence gets its own database, so the budget is small (#24 asks for a fast suite).</summary>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class PostgresKernelPropertyTests(PostgresServer server)
    : KernelPropertyTests(new PostgresKernelFactory(server), new PropertyBudget(Iterations: 12, MaxLength: 12, Threads: 1));
