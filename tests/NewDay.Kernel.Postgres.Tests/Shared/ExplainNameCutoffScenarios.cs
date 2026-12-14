using CsCheck;
using NewDay.Kernel.Testing;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// #270, spec docs/specs/kernel-ids-audit.md §3 (K20–K22) and ADR 0013 item 4: explain names a posting's accounts as the
/// posting step saw them, with the same cut-off as the command result and a retry (<c>AccountNameCutoff.ForStep</c>). The
/// cut-off is a position in the log, never a commit time: for a step that appended no events it is the last event of an
/// earlier step of its plan, or else the last event before the plan. Every scenario runs on the in-memory kernel and on
/// PostgreSQL, explained through <see cref="ExplainService"/> over the kernel's history.
/// </summary>
public abstract class ExplainNameCutoffScenarios(IKernelFactory factory, IKernelFactory fixedClockFactory, PropertyBudget budget)
{
    /// <summary>The one instant every commit gets under <c>fixedClockFactory</c>.</summary>
    protected static readonly DateTimeOffset Instant = new(2026, 11, 2, 9, 0, 0, TimeSpan.Zero);

    private static readonly DateOnly Nov1 = new(2026, 11, 1);

    private static Guid Id() => Guid.NewGuid();

    private static string Json(object? value) => KernelJson.Canonical(value);

    private static KeyValuePair<string, string> Name(string account, string name) => new(account, name);

    /// <summary>A command result's names, sorted by account.</summary>
    private static string Names(StepResult step) => Json(step.AccountNames.OrderBy(n => n.Key, StringComparer.Ordinal).ToArray());

    /// <summary>The names explain gives an entry's lines, as the same map: unnamed lines left out, sorted by account.</summary>
    private static string Names(ExplainedEntry entry) => Json(entry.Lines
        .Where(l => l.AccountName is not null)
        .Select(l => Name(l.Line.Account, l.AccountName!))
        .Distinct()
        .OrderBy(n => n.Key, StringComparer.Ordinal)
        .ToArray());

    private static PostLedgerLinesQuietly Quiet(string doc, string debit = "1200", string credit = "3000") =>
        new(Id(), doc, Nov1, [new(debit, 10m), new(credit, -10m)]);

    private static PostLedgerLines Loud(string doc) => new(Id(), doc, Nov1, [new("1200", 10m), new("3000", -10m)]);

    private static async Task<IKernelUnderTest> StartAsync(IKernelFactory kernels) =>
        await kernels.StartAsync(new LedgerLinesModule(), new QuietLedgerModule());

    private static async Task<ExecutionResult> CommitAsync(IKernelUnderTest kernel, CommandPlan plan)
    {
        var result = await kernel.ExecuteAsync(plan);
        Assert.True(result.Committed && result.Succeeded, Json(result.Errors));
        return result;
    }

    private static async Task<long> SequenceOfAsync(IKernelUnderTest kernel, Command posting) =>
        Assert.Single(await kernel.PostedEntriesAsync(), e => e.CommandId == posting.CommandId).Sequence;

    private static async Task<ExplainedEntry> ExplainEntryAsync(IKernelUnderTest kernel, Command posting)
    {
        var sequence = await SequenceOfAsync(kernel, posting);
        var explained = await new ExplainService(kernel.Catalog, kernel.History).ExplainAsync(Ctx, new ExplainRequest(new EntryTarget(sequence)), Ct);
        Assert.NotNull(explained);
        return Assert.Single(explained.Entries);
    }

    private static async Task<ExplainedLine> ExplainLineAsync(IKernelUnderTest kernel, Command posting, int line)
    {
        var sequence = await SequenceOfAsync(kernel, posting);
        var explained = await new ExplainService(kernel.Catalog, kernel.History).ExplainAsync(Ctx, new ExplainRequest(new JournalLineTarget(sequence, line)), Ct);
        Assert.NotNull(explained);
        return Assert.Single(Assert.Single(explained.Entries).Lines);
    }

    private static async Task<IReadOnlyList<(string? DocumentNo, string? Name)>> ExplainBalanceAsync(IKernelUnderTest kernel, string account)
    {
        var explained = await new ExplainService(kernel.Catalog, kernel.History).ExplainAsync(Ctx, new ExplainRequest(new BalanceTarget(account)), Ct);
        Assert.NotNull(explained);
        return [.. explained.Entries.SelectMany(e => e.Lines.Select(l => (e.DocumentNo, l.AccountName)))];
    }

    private static async Task<IReadOnlyList<(string Account, string? Name)>> ExplainDocumentAsync(IKernelUnderTest kernel, string documentNo)
    {
        var explained = await new ExplainService(kernel.Catalog, kernel.History).ExplainAsync(Ctx, new ExplainRequest(new DocumentTarget(documentNo)), Ct);
        Assert.NotNull(explained);
        return [.. Assert.Single(explained.Entries).Lines.Select(l => (l.Line.Account, l.AccountName))];
    }

    // --- K22 through explain: a posting without events, a rename later in its plan -----------------------------------

    [Fact]
    public async Task K22_explain_names_a_posting_without_events_as_it_saw_them_not_as_a_later_step_of_its_plan_renamed()
    {
        // [SCENARIO] K22 via explain (#270): 1200 named "Receivables", 3000 unnamed. Plan [post P without events,
        // rename 1200 "Trade receivables"]. The command result, a retry of the plan and a retry of P alone all say
        // {1200: Receivables}; explain must say the same for the entry, the line, the account's balance and the document.
        // A commit-time cut-off (both steps commit at the same instant) shows "Trade receivables".
        await using var kernel = await StartAsync(factory);
        await kernel.GivenAsync(new NameLedgerAccount(Id(), "1200", "Receivables"));
        var p = Quiet("Q1");
        // Its own plan id: CommandPlan.Of would reuse P's id, and retrying P alone would then be another plan under that id.
        var plan = new CommandPlan(Id(), [p, new NameLedgerAccount(Id(), "1200", "Trade receivables")]);

        var first = await CommitAsync(kernel, plan);
        var planRetry = await kernel.ExecuteAsync(plan);
        var stepRetry = await kernel.ExecuteAsync(CommandPlan.Of(p));
        var entry = await ExplainEntryAsync(kernel, p);
        var line0 = await ExplainLineAsync(kernel, p, 0);
        var line1 = await ExplainLineAsync(kernel, p, 1);

        Assert.Empty(first.Steps[0].Events);
        Assert.True(planRetry.Duplicate && stepRetry.Duplicate);
        Assert.Equal([("1200", "Receivables"), ("3000", null)], entry.Lines.Select(l => (l.Line.Account, l.AccountName)).ToArray());
        Assert.Equal("Receivables", line0.AccountName);
        Assert.Null(line1.AccountName);
        Assert.Equal([("Q1", "Receivables")], await ExplainBalanceAsync(kernel, "1200"));
        Assert.Equal([("1200", "Receivables"), ("3000", null)], await ExplainDocumentAsync(kernel, "Q1"));

        var expected = Json(new[] { Name("1200", "Receivables") });
        Assert.Equal(expected, Names(first.Steps[0]));
        Assert.Equal(Names(first.Steps[0]), Names(entry));
        Assert.Equal(Names(planRetry.Steps[0]), Names(entry));
        Assert.Equal(Names(Assert.Single(stepRetry.Steps)), Names(entry));
    }

    [Fact]
    public async Task Explain_leaves_an_account_unnamed_that_got_its_first_name_later_in_the_plan_of_a_posting_without_events()
    {
        // [SCENARIO] K22 via explain, the record's absence (#270): 1000 has no record when P (no events) posts to it;
        // the next step of P's plan names it "Cash". As P saw it, 1000 had no name: the result leaves it out and
        // explain's line name is null, not "Cash".
        await using var kernel = await StartAsync(factory);
        await kernel.GivenAsync(new NameLedgerAccount(Id(), "1200", "Receivables"));
        var p = Quiet("Q1", "1200", "1000");
        var plan = new CommandPlan(Id(), [p, new NameLedgerAccount(Id(), "1000", "Cash")]);

        var first = await CommitAsync(kernel, plan);
        var entry = await ExplainEntryAsync(kernel, p);

        Assert.Equal(Json(new[] { Name("1200", "Receivables") }), Names(first.Steps[0]));
        Assert.Equal([("1200", "Receivables"), ("1000", null)], entry.Lines.Select(l => (l.Line.Account, l.AccountName)).ToArray());
        Assert.Equal(Names(first.Steps[0]), Names(entry));
    }

    [Fact]
    public async Task Explain_names_a_posting_without_events_between_two_renames_of_its_plan_by_the_earlier_one()
    {
        // [SCENARIO] K21 + K22 via explain (#270): plan [rename 1200 "Trade receivables", post P without events, rename
        // 1200 "Debtors"]. P's cut-off is the last event of step 0, so P saw "Trade receivables": neither the name
        // before the plan nor the plan's end.
        await using var kernel = await StartAsync(factory);
        await kernel.GivenAsync(new NameLedgerAccount(Id(), "1200", "Receivables"));
        var p = Quiet("Q1");
        var plan = new CommandPlan(Id(), [new NameLedgerAccount(Id(), "1200", "Trade receivables"), p, new NameLedgerAccount(Id(), "1200", "Debtors")]);

        var first = await CommitAsync(kernel, plan);
        var stepRetry = await kernel.ExecuteAsync(CommandPlan.Of(p));
        var entry = await ExplainEntryAsync(kernel, p);

        var expected = Json(new[] { Name("1200", "Trade receivables") });
        Assert.Equal(expected, Names(first.Steps[1]));
        Assert.Equal(expected, Names(Assert.Single(stepRetry.Steps)));
        Assert.Equal(expected, Names(entry));
        Assert.Equal("Trade receivables", (await ExplainLineAsync(kernel, p, 0)).AccountName);
    }

    // --- Controls: today's behaviour that must keep passing ------------------------------------------------------------

    [Fact]
    public async Task Control_explain_names_a_posting_with_events_as_of_that_posting_when_a_later_step_renames()
    {
        // [SCENARIO] K22's control with events (#270): plan [post E with events, rename 1200]. E's own last event is the
        // cut-off: "Receivables", in the result, a retry and explain.
        await using var kernel = await StartAsync(factory);
        await kernel.GivenAsync(new NameLedgerAccount(Id(), "1200", "Receivables"));
        var e = Loud("E1");
        var plan = new CommandPlan(Id(), [e, new NameLedgerAccount(Id(), "1200", "Trade receivables")]);

        var first = await CommitAsync(kernel, plan);
        var stepRetry = await kernel.ExecuteAsync(CommandPlan.Of(e));
        var entry = await ExplainEntryAsync(kernel, e);

        var expected = Json(new[] { Name("1200", "Receivables") });
        Assert.NotEmpty(first.Steps[0].Events);
        Assert.Equal(expected, Names(first.Steps[0]));
        Assert.Equal(expected, Names(Assert.Single(stepRetry.Steps)));
        Assert.Equal(expected, Names(entry));
        Assert.Equal([("E1", "Receivables")], await ExplainBalanceAsync(kernel, "1200"));
    }

    [Fact]
    public async Task Control_explain_names_a_posting_without_events_by_a_rename_earlier_in_its_plan()
    {
        // [SCENARIO] K21 with a posting without events, via explain (#270): plan [rename 1200 "Trade receivables", post P
        // without events]; a later command renames 1200 "Debtors". P saw "Trade receivables": not the name before the
        // plan, and not today's.
        await using var kernel = await StartAsync(factory);
        await kernel.GivenAsync(new NameLedgerAccount(Id(), "1200", "Receivables"));
        var p = Quiet("Q1");
        var plan = new CommandPlan(Id(), [new NameLedgerAccount(Id(), "1200", "Trade receivables"), p]);

        var first = await CommitAsync(kernel, plan);
        await kernel.GivenAsync(new NameLedgerAccount(Id(), "1200", "Debtors"));
        var stepRetry = await kernel.ExecuteAsync(CommandPlan.Of(p));
        var entry = await ExplainEntryAsync(kernel, p);

        var expected = Json(new[] { Name("1200", "Trade receivables") });
        Assert.Equal(expected, Names(first.Steps[1]));
        Assert.Equal(expected, Names(Assert.Single(stepRetry.Steps)));
        Assert.Equal(expected, Names(entry));
    }

    // --- Edge: the cut-off is a log position, not a time ---------------------------------------------------------------

    [Fact]
    public async Task Explain_does_not_name_a_posting_without_events_by_a_later_plans_rename_committed_at_the_same_instant()
    {
        // [SCENARIO] §3 cut-off for a plan that appended no events: "everything committed before it". Under a clock that
        // gives every commit the same instant, a later plan's rename has P's commit time; a time cut-off would include it.
        // The result, a retry and explain all name 1200 "Receivables".
        await using var kernel = await StartAsync(fixedClockFactory);
        await kernel.GivenAsync(new NameLedgerAccount(Id(), "1200", "Receivables"));
        var p = Quiet("Q1");

        var first = await CommitAsync(kernel, CommandPlan.Of(p));
        await kernel.GivenAsync(new NameLedgerAccount(Id(), "1200", "Trade receivables"));
        var retry = await kernel.ExecuteAsync(CommandPlan.Of(p));
        var entry = await ExplainEntryAsync(kernel, p);

        var expected = Json(new[] { Name("1200", "Receivables") });
        Assert.Empty(first.Steps[0].Events);
        Assert.Equal(expected, Names(first.Steps[0]));
        Assert.Equal(expected, Names(Assert.Single(retry.Steps)));
        Assert.Equal(expected, Names(entry));
    }

    [Fact]
    public async Task Explain_names_a_posting_without_events_by_the_rename_before_it_not_the_one_after_all_at_the_same_instant()
    {
        // [SCENARIO] The other side of the same edge: a rename committed before P is in its cut-off, one after it is not,
        // though all three commits have the same instant.
        await using var kernel = await StartAsync(fixedClockFactory);
        await kernel.GivenAsync(new NameLedgerAccount(Id(), "1200", "Receivables"), new NameLedgerAccount(Id(), "1200", "Trade receivables"));
        var p = Quiet("Q1");

        var first = await CommitAsync(kernel, CommandPlan.Of(p));
        await kernel.GivenAsync(new NameLedgerAccount(Id(), "1200", "Debtors"));
        var entry = await ExplainEntryAsync(kernel, p);

        var expected = Json(new[] { Name("1200", "Trade receivables") });
        Assert.Equal(expected, Names(first.Steps[0]));
        Assert.Equal(expected, Names(entry));
    }

    // --- Property: explain's names = the command result's = a retry's ------------------------------------------------

    private static readonly string[] NamedAccounts = ["1200", "3000", "1000"];

    private static readonly Gen<Command> RenameOrPost = Gen.OneOf<Command>(
        Gen.Select(Gen.Guid, Gen.OneOf(NamedAccounts), Gen.OneOf("Receivables", "Trade receivables", "Revenue", "Cash"), (id, a, n) => (Command)new NameLedgerAccount(id, a, n)),
        Gen.Select(Gen.Guid, Gen.OneOf(NamedAccounts), Gen.OneOf(NamedAccounts), Gen.Int[1, 9999], (id, a, b, cents) =>
            (Command)new PostLedgerLines(id, "E", Nov1, [new(a, cents / 100m), new(b, -cents / 100m)])),
        Gen.Select(Gen.Guid, Gen.OneOf(NamedAccounts), Gen.OneOf(NamedAccounts), Gen.Int[1, 9999], (id, a, b, cents) =>
            (Command)new PostLedgerLinesQuietly(id, "Q", Nov1, [new(a, cents / 100m), new(b, -cents / 100m)])));

    [Fact]
    public Task Random_renames_and_postings_explain_every_entry_with_the_names_of_its_command_result_and_retries() =>
        Check.SampleAsync(
            KernelProperties.Sequences(RenameOrPost, budget.MaxLength, maxPlanSize: 3),
            async sequence =>
            {
                // [SCENARIO] Invariant (spec §4 "idempotent retries", extended to explain by #270): after any history of
                // renames and postings with and without events, explaining a committed posting's entry names every
                // line as the posting's first result did, which is what a retry of its plan and of the posting alone
                // return too. A line whose account had no record at the posting is unnamed.
                await using var kernel = await StartAsync(factory);
                var committed = new List<(CommandPlan Plan, ExecutionResult Result)>();
                foreach (var commands in sequence)
                {
                    var plan = new CommandPlan(Guid.NewGuid(), commands);
                    var result = await kernel.ExecuteAsync(plan);
                    if (result.Committed)
                    {
                        committed.Add((plan, result));
                    }
                }

                var explain = new ExplainService(kernel.Catalog, kernel.History);
                var entries = await kernel.PostedEntriesAsync();
                foreach (var (plan, first) in committed)
                {
                    var retry = await kernel.ExecuteAsync(plan);
                    Assert.True(retry.Duplicate);
                    for (var k = 0; k < first.Steps.Count; k++)
                    {
                        var step = first.Steps[k];
                        if (step.JournalEntries.Count == 0)
                        {
                            continue;
                        }

                        var alone = await kernel.ExecuteAsync(CommandPlan.Of(step.Command));
                        foreach (var posted in entries.Where(e => e.CommandId == step.Command.CommandId))
                        {
                            var explained = await explain.ExplainAsync(Ctx, new ExplainRequest(new EntryTarget(posted.Sequence)), Ct);
                            Assert.NotNull(explained);
                            var entry = Assert.Single(explained.Entries);
                            foreach (var line in entry.Lines)
                            {
                                Assert.Equal(step.AccountNames.GetValueOrDefault(line.Line.Account), line.AccountName);
                            }

                            Assert.Equal(Names(step), Names(entry));
                            Assert.Equal(Names(retry.Steps[k]), Names(entry));
                            Assert.Equal(Names(Assert.Single(alone.Steps)), Names(entry));
                        }
                    }
                }
            },
            iter: budget.Iterations,
            threads: budget.Threads);
}

public sealed class InMemoryExplainNameCutoffScenarios()
    : ExplainNameCutoffScenarios(
        new InMemoryKernelFactory(),
        new InMemoryKernelFactory(new FixedTime(Instant)),
        new PropertyBudget(Iterations: 100, MaxLength: 12, Threads: Environment.ProcessorCount));

/// <summary>On PostgreSQL every sequence gets its own database, so the budget is small.</summary>
[Collection(PostgresCollectionDefinition.Name)]
public sealed class PostgresExplainNameCutoffScenarios(PostgresServer server)
    : ExplainNameCutoffScenarios(
        new PostgresKernelFactory(server),
        new PostgresKernelFactory(server, new PostgresKernelOptions { Time = new FixedTime(Instant) }),
        new PropertyBudget(Iterations: 8, MaxLength: 8, Threads: 1));
