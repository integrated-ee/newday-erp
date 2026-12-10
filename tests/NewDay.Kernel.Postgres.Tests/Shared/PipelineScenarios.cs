using NewDay.Kernel.Tests.Toy;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;
using static NewDay.Kernel.Tests.Toy.ToyModule;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// Slice 1 kernel scenarios K1, K2, K3, K4, K9 and K10, written once and run on both kernels: the
/// in-memory kernel and the PostgreSQL kernel share the pure decision path and must behave
/// identically for a single caller.
/// </summary>
public abstract class PipelineScenarios(IKernelFactory factory)
{
    private static Guid Id() => Guid.NewGuid();

    private Task<IKernelUnderTest> ToyAsync() => factory.StartAsync(new ToyModule(), new ToyPolicyModule());

    // ---- K1: one pipeline -------------------------------------------------------------------

    [Fact]
    public async Task K1_a_plan_runs_defaulters_validators_handler_number_draw_and_contributors_and_commits_what_it_reports()
    {
        // [SCENARIO] K1: every command goes through one pipeline. The policy module defaults the empty
        // account name, its contributor flags a deposit of 10 000 or more, the invoice draws SI-000001
        // (prefix SI-, width 6), and what the result reports is exactly what is committed.
        await using var kernel = await ToyAsync();
        await kernel.GivenAsync(ToyInvoiceSeries(width: 6));
        var open = new OpenAccount(Id(), "A1", "");
        var deposit = new Deposit(Id(), "A1", 20_000m);
        var invoice = new IssueInvoice(Id(), "A1", 120m);

        var result = await kernel.ExecuteAsync(open, deposit, invoice);

        Assert.True(result.Committed, "A plan whose steps all succeed must commit.");
        Assert.False(result.Duplicate, "A first execution is not a duplicate.");
        Assert.Equal(ExecutionMode.Execute, result.Mode);
        Assert.Equal(3, result.Steps.Count);

        Assert.Equal(open with { Name = "Account A1" }, result.Steps[0].Command);
        Assert.Equal([new EmittedEvent(Account("A1"), new AccountOpened("A1", "Account A1"))], result.Steps[0].Events);

        Assert.Equal(
            [new EmittedEvent(Account("A1"), new Deposited("A1", 20_000m)), new EmittedEvent(StreamId.For("toy-policy.flags", "all"), new LargeDepositFlagged("A1", 20_000m))],
            result.Steps[1].Events);
        var depositEntry = Assert.Single(result.Steps[1].JournalEntries);
        Assert.Equal([("1000", 20_000m), ("2000", -20_000m)], depositEntry.Lines.Select(l => (l.Account, l.Amount.Amount)));

        Assert.Equal([new DrawnNumber(InvoiceSeries, 1, "SI-000001")], result.Steps[2].Numbers);
        Assert.Equal([new EmittedEvent(Invoice("SI-000001"), new InvoiceIssued("SI-000001", "A1", 120m))], result.Steps[2].Events);
        var invoiceEntry = Assert.Single(result.Steps[2].JournalEntries);
        Assert.Equal("SI-000001", invoiceEntry.DocumentNo);

        var planIds = new HashSet<Guid> { open.CommandId, deposit.CommandId, invoice.CommandId };
        var committedEvents = (await kernel.LogAsync()).Where(e => planIds.Contains(e.CommandId)).Select(e => new EmittedEvent(e.Stream, e.Event));
        Assert.Equal(result.Events, committedEvents);
        var journal = await kernel.JournalAsync();
        Assert.Equal(Canon.Json(result.JournalEntries), Canon.Json(journal.Where(j => planIds.Contains(j.CommandId)).Select(j => j.Entry).ToArray()));
        Assert.Equal(1, await kernel.LastSequenceAsync(Ctx.Company, InvoiceSeries));
        Assert.Equal(new ToyAccount("A1", "Account A1", 20_000m), await kernel.StateAsync<ToyAccount>(Account("A1")));
    }

    [Fact]
    public async Task K1_sync_reactor_follow_ups_are_further_steps_of_the_same_atomic_plan()
    {
        // [SCENARIO] K1: a sync reactor's follow-up command (the welcome bonus) runs as a step of the
        // same plan, so the account and its bonus commit together.
        await using var kernel = await factory.StartAsync(new ToyModule(), new WelcomeBonusModule());

        var result = await kernel.ExecuteAsync(new OpenAccount(Id(), "A1", "Alice"));

        Assert.True(result.Committed);
        Assert.Equal(2, result.Steps.Count);
        Assert.Contains(result.Steps, s => s.Command is Deposit d && d.CommandId == WelcomeBonusModule.BonusId("A1"));
        Assert.Equal(WelcomeBonusModule.Bonus, (await kernel.StateAsync<ToyAccount>(Account("A1")))!.Balance);
    }

    // ---- K2: idempotency --------------------------------------------------------------------

    [Fact]
    public async Task K2_the_same_plan_id_again_returns_the_stored_result_and_writes_nothing()
    {
        // [SCENARIO] K2: callers retry with the same id after a lost reply; the retry must return the
        // original result (same invoice number) and must not post or number anything again.
        await using var kernel = await ToyAsync();
        await kernel.GivenAsync(ToyInvoiceSeries(), new OpenAccount(Id(), "A1", "Alice"));
        var plan = new CommandPlan(Id(), [new Deposit(Id(), "A1", 50m), new IssueInvoice(Id(), "A1", 10m)]);
        var first = await kernel.ExecuteAsync(plan);
        var before = await Canon.StateAsync(kernel);

        var again = await kernel.ExecuteAsync(plan);

        Assert.True(again.Duplicate, "A re-executed committed plan must be reported as a duplicate.");
        Assert.True(again.Committed, "A duplicate of a committed plan reports Committed = true.");
        Assert.Equal(plan.PlanId, again.PlanId);
        Assert.Equal(Canon.Steps(first), Canon.Steps(again));
        Assert.Equal(before, await Canon.StateAsync(kernel));
    }

    [Fact]
    public async Task K2_simulating_a_committed_plan_reports_a_duplicate_that_is_not_committed()
    {
        // [SCENARIO] K2: a simulation of an already committed plan shows the stored result, flagged as
        // a duplicate, in simulate mode, and writes nothing.
        await using var kernel = await ToyAsync();
        var plan = CommandPlan.Of(new OpenAccount(Id(), "A1", "Alice"));
        var first = await kernel.ExecuteAsync(plan);
        var before = await Canon.StateAsync(kernel);

        var simulated = await kernel.SimulateAsync(plan);

        Assert.True(simulated.Duplicate);
        Assert.False(simulated.Committed, "A simulation never reports Committed.");
        Assert.Equal(ExecutionMode.Simulate, simulated.Mode);
        Assert.Equal(Canon.Steps(first), Canon.Steps(simulated));
        Assert.Equal(before, await Canon.StateAsync(kernel));
    }

    [Fact]
    public async Task K2_the_same_command_id_with_a_different_payload_is_refused_and_writes_nothing()
    {
        // [SCENARIO] K2: an id is one intent. Reusing it for another payload is a caller bug and must
        // not silently return the old result or apply the new one.
        await using var kernel = await ToyAsync();
        var id = Id();
        await kernel.GivenAsync(new OpenAccount(id, "A1", "Alice"));
        var before = await Canon.StateAsync(kernel);

        var reused = await kernel.ExecuteAsync(new OpenAccount(id, "A1", "Bob"));

        Assert.False(reused.Committed);
        Assert.False(reused.Duplicate, "A payload mismatch is not a duplicate.");
        var error = Assert.Single(reused.Errors);
        Assert.Equal(KernelErrorCodes.CommandIdReused, error.Code);
        Assert.Equal("commandId", error.Field);
        Assert.Equal(before, await Canon.StateAsync(kernel));
    }

    [Fact]
    public async Task K2_a_command_that_committed_inside_a_plan_retried_alone_returns_only_its_own_step()
    {
        // [SCENARIO] K2: every committed command id is an idempotency key too (ADR 0001 point 6), so a
        // caller retrying one command of a larger plan gets that step back and nothing is applied twice.
        await using var kernel = await ToyAsync();
        var deposit = new Deposit(Id(), "A1", 5m);
        await kernel.ExecuteAsync(new OpenAccount(Id(), "A1", "Alice"), deposit);
        var before = await Canon.StateAsync(kernel);

        var retry = await kernel.ExecuteAsync(deposit);

        Assert.True(retry.Duplicate);
        Assert.True(retry.Committed);
        var step = Assert.Single(retry.Steps);
        Assert.Equal(deposit, step.Command);
        Assert.Equal([new Deposited("A1", 5m)], step.Events.Select(e => e.Event));
        Assert.Equal(before, await Canon.StateAsync(kernel));
    }

    [Fact]
    public async Task K2_a_refused_plan_is_not_stored_so_retrying_its_id_runs_it_again()
    {
        // [SCENARIO] K2: refusals are not stored (ADR 0001 point 6). After the caller fixes the cause
        // (opens the account), the same command id must run and commit, not replay the refusal.
        await using var kernel = await ToyAsync();
        var deposit = new Deposit(Id(), "A1", 5m);
        var refused = await kernel.ExecuteAsync(deposit);
        Assert.False(refused.Committed);

        await kernel.GivenAsync(new OpenAccount(Id(), "A1", "Alice"));
        var retried = await kernel.ExecuteAsync(deposit);

        Assert.True(retried.Committed, "A retried refused id must run again and commit once the cause is fixed.");
        Assert.False(retried.Duplicate);
        Assert.Equal(5m, (await kernel.StateAsync<ToyAccount>(Account("A1")))!.Balance);
    }

    // ---- K3: simulate equals execute ---------------------------------------------------------

    [Fact]
    public async Task K3_simulate_returns_exactly_what_execute_then_writes_and_writes_nothing_itself()
    {
        // [SCENARIO] K3 (design rule 3): a person or agent approves a simulation and then executes it;
        // execution must produce exactly the events, lines and numbers that were shown.
        await using var kernel = await ToyAsync();
        await kernel.GivenAsync(
            ToyInvoiceSeries(lastSequence: 41),
            new OpenAccount(Id(), "A1", "Alice"),
            new OpenAccount(Id(), "B1", "Bob"),
            new Deposit(Id(), "A1", 100m),
            new SetFee(Id(), 1.50m));
        var plan = new CommandPlan(Id(), [new Transfer(Id(), "A1", "B1", 20m), new IssueInvoice(Id(), "B1", 30m), new Deposit(Id(), "B1", 12_000m)]);
        var before = await Canon.StateAsync(kernel);

        var simulated = await kernel.SimulateAsync(plan);

        Assert.Equal(before, await Canon.StateAsync(kernel));
        Assert.Equal(ExecutionMode.Simulate, simulated.Mode);
        Assert.False(simulated.Committed);
        Assert.Equal([new DrawnNumber(InvoiceSeries, 42, "SI-42")], simulated.Numbers);

        var executed = await kernel.ExecuteAsync(plan);

        Assert.True(executed.Committed);
        Assert.Equal(Canon.Steps(simulated), Canon.Steps(executed));
    }

    [Fact]
    public async Task K3_a_simulation_previews_the_next_number_without_consuming_it()
    {
        // [SCENARIO] K3 / #27: numbers are gapless, so a preview must not burn one. Two simulations show
        // the same number and the next execution gets it.
        await using var kernel = await ToyAsync();
        await kernel.GivenAsync(ToyInvoiceSeries(), new OpenAccount(Id(), "A1", "Alice"));

        var first = await kernel.SimulateAsync(new IssueInvoice(Id(), "A1", 1m));
        var second = await kernel.SimulateAsync(new IssueInvoice(Id(), "A1", 2m));

        Assert.Equal("SI-1", Assert.Single(first.Numbers).Value);
        Assert.Equal("SI-1", Assert.Single(second.Numbers).Value);
        Assert.Equal(0, await kernel.LastSequenceAsync(Ctx.Company, InvoiceSeries));

        var executed = await kernel.ExecuteAsync(new IssueInvoice(Id(), "A1", 3m));

        Assert.Equal("SI-1", Assert.Single(executed.Numbers).Value);
        Assert.Equal(1, await kernel.LastSequenceAsync(Ctx.Company, InvoiceSeries));
    }

    [Fact]
    public async Task K3_simulating_a_refused_plan_writes_nothing_and_shows_the_same_refusal_as_execute()
    {
        // [SCENARIO] K3: simulate and execute are one code path for refusals too.
        await using var kernel = await ToyAsync();
        await kernel.GivenAsync(new OpenAccount(Id(), "A1", "Alice"));
        var plan = CommandPlan.Of(new Transfer(Id(), "A1", "B9", 10m));
        var before = await Canon.StateAsync(kernel);

        var simulated = await kernel.SimulateAsync(plan);
        Assert.Equal(before, await Canon.StateAsync(kernel));
        var executed = await kernel.ExecuteAsync(plan);

        Assert.Equal(before, await Canon.StateAsync(kernel));
        Assert.Equal(Canon.Steps(simulated), Canon.Steps(executed));
        Assert.Equal("toy.account-not-found", Assert.Single(executed.Errors).Code);
    }

    // ---- K4: unbalanced entries ----------------------------------------------------------------

    [Fact]
    public async Task K4_a_handler_that_builds_an_unbalanced_entry_is_refused_and_nothing_of_the_plan_is_written()
    {
        // [SCENARIO] K4: a posting rule bug that makes lines sum to 0.01 must never reach the ledger.
        // The spec names the code ledger.unbalanced; the shipped kernel constant is
        // KernelErrorCodes.UnbalancedEntry (open question). The earlier, valid step of the same plan
        // must not commit either: a plan is atomic.
        await using var kernel = await factory.StartAsync(new LedgerModule());
        var before = await Canon.StateAsync(kernel);

        var result = await kernel.ExecuteAsync(
            new PostDocument(Id(), "D1", new DateOnly(2026, 11, 5), 100m),
            new PostUnbalanced(Id(), new DateOnly(2026, 11, 5)));

        Assert.False(result.Committed);
        Assert.False(result.Succeeded);
        var error = Assert.Single(result.Errors);
        Assert.Equal(KernelErrorCodes.UnbalancedEntry, error.Code);
        Assert.Equal("entry-balances", error.Rule);
        Assert.Equal(before, await Canon.StateAsync(kernel));
    }

    // ---- K9: typed errors --------------------------------------------------------------------

    [Fact]
    public async Task K9_a_handler_refusal_is_a_typed_error_with_code_field_rule_and_suggested_next_command()
    {
        // [SCENARIO] K9: agents and UIs react to refusals without parsing text, so every refusal carries
        // a stable code, the offending field, the broken rule and a command that would resolve it.
        await using var kernel = await ToyAsync();
        var before = await Canon.StateAsync(kernel);

        var result = await kernel.ExecuteAsync(new Deposit(Id(), "A1", 10m));

        Assert.False(result.Committed);
        var error = Assert.Single(result.Errors);
        Assert.Equal("toy.account-not-found", error.Code);
        Assert.Equal("accountNo", error.Field);
        Assert.Equal("account-exists", error.Rule);
        Assert.Equal("toy.open-account", error.Suggestion?.Command);
        Assert.Equal(before, await Canon.StateAsync(kernel));
    }

    [Fact]
    public async Task K9_a_validator_refusal_stops_the_command_before_its_handler_runs()
    {
        // [SCENARIO] K9: validators run before the handler and, if any refuses, the handler does not
        // run. The account does not exist either, so a handler error here would mean the order is wrong.
        await using var kernel = await ToyAsync();
        var before = await Canon.StateAsync(kernel);

        var result = await kernel.ExecuteAsync(new Deposit(Id(), "NOPE", 0m));

        Assert.False(result.Committed);
        var error = Assert.Single(result.Errors);
        Assert.Equal("toy-policy.amount-not-positive", error.Code);
        Assert.Equal("amount", error.Field);
        Assert.Equal("amount-positive", error.Rule);
        Assert.Equal(before, await Canon.StateAsync(kernel));
    }

    // ---- K10: replay -------------------------------------------------------------------------

    [Fact]
    public async Task K10_replaying_the_event_log_rebuilds_identical_state()
    {
        // [SCENARIO] K10: events are the source of truth; folding the log from scratch must give every
        // stream (toy accounts, invoices, settings, series definitions, period calendar) the same state
        // and version the kernel keeps.
        await using var kernel = await factory.StartAsync(new ToyModule(), new ToyPolicyModule(), new LedgerModule());
        await kernel.GivenAsync(
            ToyInvoiceSeries(),
            new OpenAccount(Id(), "A1", "Alice"),
            new OpenAccount(Id(), "B1", ""),
            new Deposit(Id(), "A1", 15_000m),
            new SetFee(Id(), 0.25m),
            new Transfer(Id(), "A1", "B1", 100m),
            new IssueInvoice(Id(), "B1", 10m),
            new OpenPeriod(Id(), new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 30)),
            new PostDocument(Id(), "D1", new DateOnly(2026, 11, 3), 40m),
            new ReverseDocument(Id(), "D1"));

        var streams = await kernel.StreamsAsync();
        var replayed = await kernel.ReplayAsync();

        Assert.Equal(Canon.Streams(streams), Canon.Streams(replayed));
        Assert.Equal(14_899.75m, (await kernel.StateAsync<ToyAccount>(Account("A1")))!.Balance);
    }
}

public sealed class InMemoryPipelineScenarios() : PipelineScenarios(new InMemoryKernelFactory());

[Collection(PostgresCollectionDefinition.Name)]
public sealed class PostgresPipelineScenarios(PostgresServer server) : PipelineScenarios(new PostgresKernelFactory(server));
