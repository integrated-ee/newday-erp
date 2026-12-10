using System.Collections.Concurrent;
using NewDay.Kernel.Tests.Toy;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;
using static NewDay.Kernel.Tests.Toy.ToyModule;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>A failure a test injects through <see cref="KernelTestHooks"/>.</summary>
public sealed class InjectedFailureException : Exception
{
    public InjectedFailureException()
    {
    }

    public InjectedFailureException(string message)
        : base(message)
    {
    }

    public InjectedFailureException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>
/// #25 retry on conflict and K6 / #27 gapless numbering, with real concurrent writers on PostgreSQL.
/// Kept small (2 to 4 writers, about 200 commands) so the suite stays fast.
/// </summary>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class ConcurrencyTests(PostgresServer server)
{
    private static readonly string[] Accounts = ["A", "B", "C", "D"];

    private static Guid Id() => Guid.NewGuid();

    /// <summary>A deterministic pseudo-random number in [0, range) for writer <paramref name="writer"/>, step <paramref name="step"/>.</summary>
    private static int Pick(int writer, int step, int salt, int range) =>
        (int)((((uint)writer * 2654435761u) ^ ((uint)step * 40503u) ^ ((uint)salt * 2246822519u)) % (uint)range);

    [Fact]
    public async Task Four_writers_on_the_same_accounts_all_commit_or_are_refused_for_business_reasons_and_balances_add_up()
    {
        // [SCENARIO] #25: concurrent commands on the same accounts conflict in phase 2; the kernel
        // retries internally, so no conflict escapes to the caller, every command either commits or is
        // refused for a business reason (insufficient funds), and the final balances are exactly the
        // initial balances plus the committed movements. The first command of writers 0 and 1 are held
        // between their phases until both are decided on the same version of A, so at least one rerun
        // is certain rather than left to timing.
        var connectionString = await server.CreateDatabaseAsync();
        var bothDecided = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var arrived = 0;
        var heldPlans = new ConcurrentDictionary<Guid, bool>();
        var hooks = new KernelTestHooks
        {
            BetweenPhases = async (plan, attempt, ct) =>
            {
                if (attempt == 0 && heldPlans.ContainsKey(plan.PlanId))
                {
                    if (Interlocked.Increment(ref arrived) == 2)
                    {
                        bothDecided.TrySetResult();
                    }

                    await bothDecided.Task.WaitAsync(TimeSpan.FromSeconds(30), ct);
                }
            },
        };
        await using var kernel = await PostgresKernel.CreateAsync(connectionString, [new ToyModule()], new PostgresKernelOptions { Hooks = hooks }, Ct);
        await kernel.GivenAsync(new SetFee(Id(), 0.50m));
        foreach (var account in Accounts)
        {
            await kernel.GivenAsync(new OpenAccount(Id(), account, account), new Deposit(Id(), account, 1_000m));
        }

        var scripts = Enumerable.Range(0, 4).Select(writer => Enumerable.Range(0, 50).Select(step =>
        {
            if (step == 0 && writer < 2)
            {
                return (Command)new Deposit(Id(), "A", 1m);
            }

            var from = Accounts[Pick(writer, step, 1, Accounts.Length)];
            var to = Accounts[(Array.IndexOf(Accounts, from) + 1 + Pick(writer, step, 2, Accounts.Length - 1)) % Accounts.Length];
            return Pick(writer, step, 3, 3) == 0
                ? new Deposit(Id(), to, 1 + Pick(writer, step, 4, 100))
                : (Command)new Transfer(Id(), from, to, 1 + Pick(writer, step, 5, 400));
        }).ToArray()).ToArray();
        heldPlans.TryAdd(scripts[0][0].CommandId, true);
        heldPlans.TryAdd(scripts[1][0].CommandId, true);
        var reruns = kernel.Reruns;

        var results = await Task.WhenAll(scripts.Select(script => Task.Run(
            async () =>
            {
                var done = new List<ExecutionResult>();
                foreach (var command in script)
                {
                    done.Add(await kernel.ExecuteAsync(Ctx, CommandPlan.Of(command), Ct));
                }

                return done;
            },
            Ct)));

        var all = results.SelectMany(r => r).ToArray();
        Assert.All(all, r => Assert.True(
            r.Committed || r.Errors.All(e => e.Code == "toy.insufficient-funds"),
            $"Every command must commit or be refused for insufficient funds, but got {Canon.Json(r.Errors)}."));
        Assert.True(kernel.Reruns > reruns, "The two held deposits were decided on the same version of A, so one must have been rerun.");

        var committed = all.Where(r => r.Committed).SelectMany(r => r.Events).Select(e => e.Event).ToArray();
        foreach (var account in Accounts)
        {
            var expected = 1_000m
                + committed.OfType<Deposited>().Where(d => d.AccountNo == account).Sum(d => d.Amount)
                - committed.OfType<Withdrawn>().Where(w => w.AccountNo == account).Sum(w => w.Amount);
            Assert.Equal(expected, (await kernel.StateAsync<ToyAccount>(Account(account), Ct))!.Balance);
        }

        Ledger.AssertBalanced((await kernel.ReadJournalAsync(Ct)).Select(p => new LedgerRow(p.CommandId, p.Entry)).ToArray());
        Assert.Equal(Canon.Streams(await kernel.StreamsAsync(Ct)), Canon.Streams(await kernel.ReplayAsync(Ct)));
    }

    [Fact]
    public async Task K6_two_writers_with_injected_failures_and_retries_issue_SI_1_to_SI_200_without_gaps_or_duplicates()
    {
        // [SCENARIO] K6 / #27: invoice numbers are a legal requirement: gapless and unique per series
        // under concurrency, retries and failures. About 5% of first attempts fail just before COMMIT
        // (rolled back, the caller retries) and about 2% lose the reply after COMMIT (the caller
        // retries the same ids and must get the stored result with the same number). Result: SI-1 to
        // SI-200 exactly once each, in the log, the journal and the series.
        var connectionString = await server.CreateDatabaseAsync();
        var plans = Enumerable.Range(0, 200).Select(i => CommandPlan.Of(new IssueInvoice(Id(), "A", 1m + i))).ToArray();
        var index = plans.Select((p, i) => (p.PlanId, i)).ToDictionary(x => x.PlanId, x => x.i);
        var failedBeforeCommit = new ConcurrentDictionary<Guid, bool>();
        var lostReply = new ConcurrentDictionary<Guid, bool>();
        var hooks = new KernelTestHooks
        {
            BeforeCommit = (plan, attempt, ct) =>
                index.TryGetValue(plan.PlanId, out var i) && i % 20 == 3 && failedBeforeCommit.TryAdd(plan.PlanId, true)
                    ? throw new InjectedFailureException("Injected failure before COMMIT.")
                    : Task.CompletedTask,
            AfterCommit = (plan, ct) =>
                index.TryGetValue(plan.PlanId, out var i) && i % 50 == 11 && lostReply.TryAdd(plan.PlanId, true)
                    ? throw new InjectedFailureException("Injected lost reply after COMMIT.")
                    : Task.CompletedTask,
        };
        await using var kernel = await PostgresKernel.CreateAsync(connectionString, [new ToyModule()], new PostgresKernelOptions { Hooks = hooks }, Ct);
        await kernel.GivenAsync(ToyInvoiceSeries(), new OpenAccount(Id(), "A", "Alice"));

        async Task<ExecutionResult> UntilAnsweredAsync(CommandPlan plan)
        {
            for (var tries = 0; ; tries++)
            {
                try
                {
                    return await kernel.ExecuteAsync(Ctx, plan, Ct);
                }
                catch (InjectedFailureException) when (tries < 5)
                {
                    // The caller does not know whether it committed; it retries the same plan.
                }
            }
        }

        var writers = new[] { plans[..100], plans[100..] }.Select(batch => Task.Run(
            async () =>
            {
                var done = new List<(CommandPlan Plan, ExecutionResult Result)>();
                foreach (var plan in batch)
                {
                    done.Add((plan, await UntilAnsweredAsync(plan)));
                }

                return done;
            },
            Ct));
        var results = (await Task.WhenAll(writers)).SelectMany(r => r).ToArray();

        Assert.Equal(10, failedBeforeCommit.Count);
        Assert.Equal(4, lostReply.Count);
        Assert.All(results, r => Assert.True(r.Result.Committed && r.Result.Succeeded, $"Plan {index[r.Plan.PlanId]} must commit, but got {Canon.Json(r.Result.Errors)}."));
        Assert.All(results.Where(r => failedBeforeCommit.ContainsKey(r.Plan.PlanId)), r => Assert.False(r.Result.Duplicate, "A rolled-back attempt left nothing, so the retry is a first commit."));
        Assert.All(results.Where(r => lostReply.ContainsKey(r.Plan.PlanId)), r => Assert.True(r.Result.Duplicate, "After a lost reply the retry must return the stored result."));

        var expected = Enumerable.Range(1, 200).Select(n => "SI-" + n).Order(StringComparer.Ordinal).ToArray();
        var numbers = results.Select(r => Assert.Single(r.Result.Numbers)).ToArray();
        Assert.Equal(Enumerable.Range(1, 200).Select(n => (long)n), numbers.Select(n => n.Sequence).Order());
        Assert.Equal(expected, numbers.Select(n => n.Value).Order(StringComparer.Ordinal));

        var issued = (await kernel.ReadLogAsync(Ct)).Where(e => e.Event is InvoiceIssued).ToArray();
        Assert.Equal(expected, issued.Select(e => ((InvoiceIssued)e.Event).InvoiceNo).Order(StringComparer.Ordinal));
        var numberByCommand = results.ToDictionary(r => r.Plan.PlanId, r => r.Result.Numbers[0].Value);
        Assert.All(issued, e => Assert.Equal(numberByCommand[e.CommandId], ((InvoiceIssued)e.Event).InvoiceNo));

        var journal = await kernel.ReadJournalAsync(Ct);
        Assert.Equal(expected, journal.Select(j => j.Entry.DocumentNo!).Order(StringComparer.Ordinal));
        Assert.Equal(200, await kernel.LastSequenceAsync(Ctx.Company, InvoiceSeries, Ct));
    }
}
