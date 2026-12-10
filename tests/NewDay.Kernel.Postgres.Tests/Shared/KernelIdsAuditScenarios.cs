using CsCheck;
using NewDay.Kernel.Testing;
using NewDay.Kernel.Tests.Toy;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;
using static NewDay.Kernel.Tests.Toy.ToyModule;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>Posts a journal entry without appending any event (spec kernel-ids-audit K22), beside <see cref="LedgerLinesModule"/>.</summary>
[ContractName("quiet-ledger.post")]
public sealed record PostLedgerLinesQuietly(Guid CommandId, string DocumentNo, DateOnly PostingDate, IReadOnlyList<LedgerLineInput> Lines) : Command(CommandId);

/// <summary>A posting command whose step appends no events, so a stored result cannot take its cut-off from its own events.</summary>
public sealed class QuietLedgerModule : IModule
{
    /// <inheritdoc />
    public string Name => "quiet-ledger";

    /// <inheritdoc />
    public void Register(IModuleBuilder builder) => builder
        .Handle<PostLedgerLinesQuietly>((c, _) => Decision.Post(new JournalEntry(
            c.PostingDate,
            [.. c.Lines.Select(l => new JournalLine(l.Account, new Money(l.Amount, LedgerLinesModule.Eur), Dimensions.None))],
            c.DocumentNo,
            "Quiet " + c.DocumentNo)));
}

/// <summary>
/// Spec docs/specs/kernel-ids-audit.md on both kernels: plans with a legacy id (K9, K10, #254), audit reads at the
/// observed version with the in-plan step (K14, #252, and its property), and retried commands returning their first
/// result with account names (K20–K22, #259, and its property). Every scenario runs on the in-memory kernel and on
/// PostgreSQL; the parity scenarios at the end compare the two.
/// </summary>
public abstract class KernelIdsAuditScenarios(IKernelFactory factory, PropertyBudget budget)
{
    private static readonly DateOnly Nov1 = new(2026, 11, 1);

    private static Guid Id() => Guid.NewGuid();

    private static string Json(object? value) => KernelJson.Canonical(value);

    private static string Names(StepResult step) => Json(step.AccountNames.OrderBy(n => n.Key, StringComparer.Ordinal).ToArray());

    private static async Task<ExecutionResult> CommitAsync(IKernelUnderTest kernel, CommandPlan plan)
    {
        var result = await kernel.ExecuteAsync(plan);
        Assert.True(result.Committed && result.Succeeded, Json(result.Errors));
        return result;
    }

    // --- #254: CommandPlan.LegacyId (K9, K10) -------------------------------------------------------------------------

    [Fact]
    public async Task K9_a_plan_whose_legacy_id_was_committed_is_a_duplicate_of_that_plan()
    {
        // [SCENARIO] K9: a dev database committed plan P under the old id L. The seed now submits Q (new id N, new
        // command ids, LegacyId L): it is P's duplicate and nothing runs. A kernel that ignored LegacyId would deposit
        // a second time; one that compared fingerprints would refuse with kernel.command-id-reused.
        await using var kernel = await factory.StartAsync(new ToyModule());
        await kernel.GivenAsync(new OpenAccount(Id(), "A", "Alice"));
        var legacyId = Id();
        var p = new CommandPlan(legacyId, [new Deposit(Id(), "A", 10m)]);
        var first = await CommitAsync(kernel, p);
        var log = (await kernel.LogAsync()).Count;
        var q = new CommandPlan(Id(), [new Deposit(Id(), "A", 10m)]) { LegacyId = legacyId };

        var again = await kernel.ExecuteAsync(q);

        Assert.True(again.Committed && again.Duplicate, Json(again.Errors));
        Assert.Equal(legacyId, again.PlanId);
        Assert.Equal(first.Steps.Select(s => s.Command.CommandId), again.Steps.Select(s => s.Command.CommandId));
        Assert.Equal(log, (await kernel.LogAsync()).Count);
        Assert.Empty(await kernel.History.FindAuditAsync(Ctx.Tenant, [q.Commands[0].CommandId], Ct));
        Assert.Equal(10m, (await kernel.StateAsync<ToyAccount>(Account("A")))!.Balance);
    }

    [Fact]
    public async Task K10_without_a_plan_under_the_legacy_id_the_plan_runs_under_its_own_id_only()
    {
        // [SCENARIO] K10: nothing was committed under L. Q commits under N, a retry is N's duplicate, and L stays free
        // (the legacy id is never stored as an alias).
        await using var kernel = await factory.StartAsync(new ToyModule());
        await kernel.GivenAsync(new OpenAccount(Id(), "A", "Alice"));
        var legacyId = Id();
        var q = new CommandPlan(Id(), [new Deposit(Id(), "A", 10m)]) { LegacyId = legacyId };

        var first = await kernel.ExecuteAsync(q);
        var again = await kernel.ExecuteAsync(q);
        var underLegacy = await kernel.ExecuteAsync(new CommandPlan(legacyId, [new Deposit(Id(), "A", 1m)]));

        Assert.True(first.Committed && !first.Duplicate);
        Assert.Equal(q.PlanId, first.PlanId);
        Assert.Equal(q.PlanId, Assert.Single(await kernel.History.FindAuditAsync(Ctx.Tenant, [q.Commands[0].CommandId], Ct)).PlanId);
        Assert.True(again.Duplicate);
        Assert.Equal(q.PlanId, again.PlanId);
        Assert.True(underLegacy.Committed && !underLegacy.Duplicate, "Nothing may be stored under the legacy id.");
        Assert.Equal(11m, (await kernel.StateAsync<ToyAccount>(Account("A")))!.Balance);
    }

    // --- #252: audit reads at the observed version (K14 and the property) ----------------------------------------------

    [Fact]
    public async Task K14_the_stored_audit_reads_the_versions_each_step_observed_with_the_plan_step()
    {
        // [SCENARIO] K14 on both kernels, read back from the kernel's audit store (PostgreSQL stores PlanStep too).
        await using var kernel = await factory.StartAsync(new ToyModule());
        await kernel.GivenAsync(new OpenAccount(Id(), "A", "Alice"));
        Command[] deposits = [new Deposit(Id(), "A", 10m), new Deposit(Id(), "A", 20m), new Deposit(Id(), "A", 30m)];

        await CommitAsync(kernel, CommandPlan.Of(deposits));

        var audit = await kernel.History.FindAuditAsync(Ctx.Tenant, [.. deposits.Select(d => d.CommandId)], Ct);
        Assert.Equal(
            new (long?, int?)[] { (1, null), (2, 0), (3, 1) },
            deposits.Select(d => Assert.Single(Assert.Single(audit, a => a.CommandId == d.CommandId).Reads, r => r.Kind == AuditReadKind.Version && r.Stream == Account("A")))
                .Select(r => (r.Version, r.PlanStep))
                .ToArray());
    }

    /// <summary>Mostly committing commands on opened accounts, so plans often read a stream an earlier step wrote.</summary>
    private static readonly Gen<Command> DepositsAndTransfers = Gen.OneOf<Command>(
        Gen.Select(Gen.Guid, Gen.OneOf(Generators.ToyAccounts.ToArray()), Gen.Int[1, 100_000], (id, a, cents) => (Command)new Deposit(id, a, cents / 100m)),
        Gen.Select(Gen.Guid, Gen.OneOf(Generators.ToyAccounts.ToArray()), Gen.OneOf(Generators.ToyAccounts.ToArray()), Gen.Int[1, 5_000], (id, f, t, cents) => (Command)new Transfer(id, f, t, cents / 100m)),
        Gen.Select(Gen.Guid, Gen.OneOf(Generators.ToyAccounts.ToArray()), Gen.Int[1, 5_000], (id, a, cents) => (Command)new IssueInvoice(id, a, cents / 100m)),
        Generators.Toy);

    [Fact]
    public Task Random_plans_audit_every_version_read_at_the_version_observed_and_keep_the_committed_version_for_phase_2() =>
        Check.SampleAsync(
            KernelProperties.Sequences(DepositsAndTransfers, budget.MaxLength, maxPlanSize: 4),
            async sequence =>
            {
                // [SCENARIO] Invariant "audit = observed" (spec §4): in every committed plan, step k's version read of S
                // has committed version = S before the plan, observed version = that plus the events steps 0..k-1
                // appended to S, plan step = the last of those steps; the audit stores the observed version and step;
                // simulate and execute agree.
                await using var kernel = await factory.StartAsync(new ToyModule());
                await kernel.GivenAsync(ToyInvoiceSeries());
                await kernel.GivenAsync([.. Generators.ToyAccounts.SelectMany(a => new Command[] { new OpenAccount(Id(), a, "Name " + a), new Deposit(Id(), a, 1_000_000m) })]);

                foreach (var commands in sequence)
                {
                    var before = await kernel.StreamsAsync();
                    var plan = CommandPlan.Of(commands);
                    var simulated = await kernel.SimulateAsync(plan);
                    var executed = await kernel.ExecuteAsync(plan);
                    if (!executed.Committed)
                    {
                        continue;
                    }

                    var audit = await kernel.History.FindAuditAsync(Ctx.Tenant, [.. commands.Select(c => c.CommandId)], Ct);
                    for (var k = 0; k < executed.Steps.Count; k++)
                    {
                        var step = executed.Steps[k];
                        var record = Assert.Single(audit, a => a.CommandId == step.Command.CommandId);
                        foreach (var read in step.Reads.OfType<VersionRead>())
                        {
                            var committed = before.TryGetValue(read.Stream, out var snapshot) ? snapshot.Version : 0;
                            var writers = Enumerable.Range(0, k).Where(j => executed.Steps[j].Events.Any(e => e.Stream == read.Stream)).ToArray();
                            var observed = committed + Enumerable.Range(0, k).Sum(j => executed.Steps[j].Events.Count(e => e.Stream == read.Stream));
                            int? planStep = writers.Length == 0 ? null : writers[^1];

                            Assert.Equal((committed, observed, planStep), (read.Version, read.ObservedVersion, read.PlanStep));
                            Assert.Contains(new AuditRead(AuditReadKind.Version, read.Stream, observed, PlanStep: planStep), record.Reads);
                        }
                    }

                    static string Marks(ExecutionResult r) => Json(r.Steps.Select(s => s.Reads.OfType<VersionRead>().Select(v => new { Stream = v.Stream.ToString(), v.Version, v.ObservedVersion, v.PlanStep }).ToArray()).ToArray());
                    Assert.Equal(Marks(simulated), Marks(executed));
                }
            },
            iter: budget.Iterations,
            threads: budget.Threads);

    // --- #259: a retry returns the first result, names included (K20–K22 and the property) ------------------------------

    private static PostLedgerLines Post(string doc) => new(Id(), doc, Nov1, [new("1200", 10m), new("3000", -10m)]);

    [Fact]
    public async Task K20_a_retried_posting_returns_the_names_of_its_first_execution_not_todays()
    {
        // [SCENARIO] K20: 1200 named "Receivables", 3000 without a record. P posts; 1200 is renamed; P is retried.
        await using var kernel = await factory.StartAsync(new LedgerLinesModule());
        await kernel.GivenAsync(new NameLedgerAccount(Id(), "1200", "Receivables"));
        var p = Post("E1");
        var first = await CommitAsync(kernel, CommandPlan.Of(p));
        await kernel.GivenAsync(new NameLedgerAccount(Id(), "1200", "Trade receivables"));

        var retry = await kernel.ExecuteAsync(CommandPlan.Of(p));

        Assert.True(retry.Duplicate);
        Assert.Equal(Json(new[] { new KeyValuePair<string, string>("1200", "Receivables") }), Names(first.Steps[0]));
        Assert.Equal(Names(first.Steps[0]), Names(retry.Steps[0]));
    }

    [Fact]
    public async Task K21_a_rename_earlier_in_the_plan_names_the_posting_on_every_retry()
    {
        // [SCENARIO] K21: plan [rename 1200, post P]; retry the plan; retry P alone.
        await using var kernel = await factory.StartAsync(new LedgerLinesModule());
        await kernel.GivenAsync(new NameLedgerAccount(Id(), "1200", "Receivables"));
        var p = Post("E1");
        var plan = CommandPlan.Of(new NameLedgerAccount(Id(), "1200", "Trade receivables"), p);

        var first = await CommitAsync(kernel, plan);
        var planRetry = await kernel.ExecuteAsync(plan);
        var stepRetry = await kernel.ExecuteAsync(CommandPlan.Of(p));

        var expected = Json(new[] { new KeyValuePair<string, string>("1200", "Trade receivables") });
        Assert.Equal(expected, Names(first.Steps[1]));
        Assert.True(planRetry.Duplicate && stepRetry.Duplicate);
        Assert.Equal(expected, Names(planRetry.Steps[1]));
        Assert.Equal(expected, Names(Assert.Single(stepRetry.Steps)));
    }

    [Fact]
    public async Task K22_a_posting_without_events_keeps_the_name_it_saw_when_a_later_step_renames()
    {
        // [SCENARIO] K22: plan [post P without events, rename 1200]. P's cut-off is not its own last event (it has
        // none) and not the plan's end (that includes the rename); a commit-time fallback would show the new name.
        await using var kernel = await factory.StartAsync(new LedgerLinesModule(), new QuietLedgerModule());
        await kernel.GivenAsync(new NameLedgerAccount(Id(), "1200", "Receivables"));
        var p = new PostLedgerLinesQuietly(Id(), "Q1", Nov1, [new("1200", 10m), new("3000", -10m)]);
        // Its own plan id: CommandPlan.Of would reuse P's id, and retrying P alone would then be another plan under that id.
        var plan = new CommandPlan(Id(), [p, new NameLedgerAccount(Id(), "1200", "Trade receivables")]);

        var first = await CommitAsync(kernel, plan);
        var planRetry = await kernel.ExecuteAsync(plan);
        var stepRetry = await kernel.ExecuteAsync(CommandPlan.Of(p));

        var expected = Json(new[] { new KeyValuePair<string, string>("1200", "Receivables") });
        Assert.Empty(first.Steps[0].Events);
        Assert.Equal(expected, Names(first.Steps[0]));
        Assert.Equal(expected, Names(planRetry.Steps[0]));
        Assert.Equal(expected, Names(Assert.Single(stepRetry.Steps)));
    }

    [Fact]
    public async Task K22_a_posting_without_events_after_a_rename_in_its_plan_keeps_the_new_name_on_retry()
    {
        await using var kernel = await factory.StartAsync(new LedgerLinesModule(), new QuietLedgerModule());
        await kernel.GivenAsync(new NameLedgerAccount(Id(), "1200", "Receivables"));
        var p = new PostLedgerLinesQuietly(Id(), "Q1", Nov1, [new("1200", 10m), new("3000", -10m)]);
        var plan = CommandPlan.Of(new NameLedgerAccount(Id(), "1200", "Trade receivables"), p);

        var first = await CommitAsync(kernel, plan);
        await kernel.GivenAsync(new NameLedgerAccount(Id(), "1200", "Debtors"));
        var stepRetry = await kernel.ExecuteAsync(CommandPlan.Of(p));

        var expected = Json(new[] { new KeyValuePair<string, string>("1200", "Trade receivables") });
        Assert.Equal(expected, Names(first.Steps[1]));
        Assert.Equal(expected, Names(Assert.Single(stepRetry.Steps)));
    }

    private static readonly string[] NamedAccounts = ["1200", "3000", "1000"];

    private static readonly Gen<Command> RenameOrPost = Gen.OneOf<Command>(
        Gen.Select(Gen.Guid, Gen.OneOf(NamedAccounts), Gen.OneOf("Receivables", "Trade receivables", "Revenue", "Cash"), (id, a, n) => (Command)new NameLedgerAccount(id, a, n)),
        Gen.Select(Gen.Guid, Gen.OneOf(NamedAccounts), Gen.OneOf(NamedAccounts), Gen.Int[1, 9999], (id, a, b, cents) =>
            (Command)new PostLedgerLines(id, "E", Nov1, [new(a, cents / 100m), new(b, -cents / 100m)])),
        Gen.Select(Gen.Guid, Gen.OneOf(NamedAccounts), Gen.OneOf(NamedAccounts), Gen.Int[1, 9999], (id, a, b, cents) =>
            (Command)new PostLedgerLinesQuietly(id, "Q", Nov1, [new(a, cents / 100m), new(b, -cents / 100m)])));

    [Fact]
    public Task Random_renames_and_postings_retried_return_the_first_results_with_their_names() =>
        Check.SampleAsync(
            KernelProperties.Sequences(RenameOrPost, budget.MaxLength, maxPlanSize: 3),
            async sequence =>
            {
                // [SCENARIO] Invariant "idempotent retries" (spec §4, #259): after any history of renames and postings,
                // retrying every committed plan, and every committed posting alone, returns the first result: same
                // steps and the same account names.
                await using var kernel = await factory.StartAsync(new LedgerLinesModule(), new QuietLedgerModule());
                var committed = new List<(CommandPlan Plan, ExecutionResult Result)>();
                foreach (var commands in sequence)
                {
                    // Its own plan id, so retrying the first command alone is that command's retry, not another plan.
                    var plan = new CommandPlan(Guid.NewGuid(), commands);
                    var result = await kernel.ExecuteAsync(plan);
                    if (result.Committed)
                    {
                        committed.Add((plan, result));
                    }
                }

                foreach (var (plan, first) in committed)
                {
                    var retry = await kernel.ExecuteAsync(plan);
                    Assert.True(retry.Duplicate);
                    Assert.Equal(Canon.Steps(first), Canon.Steps(retry));
                    Assert.Equal(first.Steps.Select(Names), retry.Steps.Select(Names));

                    foreach (var step in first.Steps.Where(s => s.JournalEntries.Count > 0))
                    {
                        var alone = await kernel.ExecuteAsync(CommandPlan.Of(step.Command));
                        Assert.Equal(Names(step), Names(Assert.Single(alone.Steps)));
                    }
                }
            },
            iter: budget.Iterations,
            threads: budget.Threads);
}

public sealed class InMemoryKernelIdsAuditScenarios()
    : KernelIdsAuditScenarios(new InMemoryKernelFactory(), new PropertyBudget(Iterations: 100, MaxLength: 12, Threads: Environment.ProcessorCount));

/// <summary>On PostgreSQL every sequence gets its own database, so the budget is small.</summary>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class PostgresKernelIdsAuditScenarios(PostgresServer server)
    : KernelIdsAuditScenarios(new PostgresKernelFactory(server), new PropertyBudget(Iterations: 8, MaxLength: 8, Threads: 1));

/// <summary>Spec K14 and K20–K22: both kernels give identical results (#259: "both kernels give identical results").</summary>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class KernelIdsAuditParityTests(PostgresServer server)
{
    private static Guid Id() => Guid.NewGuid();

    [Fact]
    public async Task A_retried_posting_and_its_audit_reads_are_identical_on_both_kernels()
    {
        // [SCENARIO] K20 + K14 parity: the same commands on both kernels; the first result, the retry's result (names
        // included) and the audit reads agree exactly.
        await using var memory = await new InMemoryKernelFactory().StartAsync(new LedgerLinesModule(), new QuietLedgerModule());
        await using var postgres = await new PostgresKernelFactory(server).StartAsync(new LedgerLinesModule(), new QuietLedgerModule());
        Command[] givens = [new NameLedgerAccount(Id(), "1200", "Receivables"), new NameLedgerAccount(Id(), "3000", "Revenue")];
        var plan = CommandPlan.Of(
            new NameLedgerAccount(Id(), "1200", "Trade receivables"),
            new PostLedgerLines(Id(), "E1", new DateOnly(2026, 11, 1), [new("1200", 10m), new("3000", -10m)]),
            new PostLedgerLinesQuietly(Id(), "Q1", new DateOnly(2026, 11, 1), [new("1000", 1m), new("3000", -1m)]));
        var rename = new NameLedgerAccount(Id(), "3000", "Sales");

        var outcomes = new List<string>();
        foreach (var kernel in new[] { memory, postgres })
        {
            await kernel.GivenAsync(givens);
            var first = await kernel.ExecuteAsync(plan);
            await kernel.GivenAsync(rename);
            var retry = await kernel.ExecuteAsync(plan);
            var audit = await kernel.History.FindAuditAsync(Ctx.Tenant, [.. plan.Commands.Select(c => c.CommandId)], Ct);

            Assert.True(first.Committed && retry.Duplicate);
            outcomes.Add(KernelJson.Canonical(new
            {
                First = first.Steps.Select(s => s.AccountNames.OrderBy(n => n.Key, StringComparer.Ordinal).ToArray()).ToArray(),
                Retry = retry.Steps.Select(s => s.AccountNames.OrderBy(n => n.Key, StringComparer.Ordinal).ToArray()).ToArray(),
                Reads = audit.OrderBy(a => a.Step).Select(a => a.Reads).ToArray(),
            }));
        }

        Assert.Contains("Trade receivables", outcomes[0], StringComparison.Ordinal);
        Assert.Equal(outcomes[0], outcomes[1]);
    }
}
