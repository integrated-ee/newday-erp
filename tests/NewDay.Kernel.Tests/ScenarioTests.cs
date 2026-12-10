using NewDay.Kernel.Testing;
using NewDay.Kernel.Tests.Toy;
using static NewDay.Kernel.Tests.Toy.ToyModule;

namespace NewDay.Kernel.Tests;

/// <summary>Scenarios over the toy module: they prove the DSL and the kernel pipeline work end to end.</summary>
public sealed class ScenarioTests
{
    private static Guid Id() => Guid.NewGuid();

    private static Scenario Toy() => Scenario.For(new ToyModule());

    [Fact]
    public void Opening_an_account_emits_AccountOpened_and_builds_state() =>
        Toy()
            .When(new OpenAccount(Id(), "A1", "Alice"))
            .ThenEvents(new AccountOpened("A1", "Alice"))
            .ThenState(Account("A1"), new ToyAccount("A1", "Alice", 0m));

    [Fact]
    public void Opening_an_existing_account_is_refused_with_a_typed_error() =>
        Toy()
            .Given(Account("A1"), new AccountOpened("A1", "Alice"))
            .When(new OpenAccount(Id(), "A1", "Again"))
            .ThenRefused("toy.account-exists", field: "accountNo");

    [Fact]
    public void A_deposit_emits_an_event_and_posts_a_balanced_entry() =>
        Toy()
            .Given(Account("A1"), new AccountOpened("A1", "Alice"))
            .When(new Deposit(Id(), "A1", 100m))
            .ThenEventsIn(Account("A1"), new Deposited("A1", 100m))
            .ThenLines(("1000", 100m), ("2000", -100m))
            .ThenLedgerBalances()
            .ThenState(Account("A1"), new ToyAccount("A1", "Alice", 100m));

    [Fact]
    public void A_posted_entry_carries_dimensions() =>
        Toy()
            .Given(Account("A1"), new AccountOpened("A1", "Alice"))
            .When(new Deposit(Id(), "A1", 100m))
            .ThenJournal(new JournalEntryBuilder(new DateOnly(2026, 11, 5), Eur)
                .Debit("1000", 100m)
                .Credit("2000", 100m, new Dimensions(Global1: "A1"))
                .Build());

    [Fact]
    public void A_transfer_beyond_the_balance_is_refused_with_field_rule_and_suggestion()
    {
        var result = Toy()
            .Given(Account("A1"), new AccountOpened("A1", "Alice"), new Deposited("A1", 50m))
            .Given(Account("B1"), new AccountOpened("B1", "Bob"))
            .When(new Transfer(Id(), "A1", "B1", 80m))
            .ThenRefused("toy.insufficient-funds", field: "amount");

        var error = Assert.Single(result.Executed.Errors);
        Assert.Equal("balance-covers-amount-and-fee", error.Rule);
        Assert.Equal("toy.deposit", error.Suggestion?.Command);
        Assert.Empty(result.Kernel.Journal);
        Assert.Equal(3, result.Kernel.Log.Count); // only the givens
    }

    [Fact]
    public void A_transfer_with_a_fee_reads_the_fee_as_a_value_and_posts_it() =>
        Toy()
            .Given(Account("A1"), new AccountOpened("A1", "Alice"), new Deposited("A1", 50m))
            .Given(Account("B1"), new AccountOpened("B1", "Bob"))
            .Given(Settings, new FeeSet(1.50m))
            .When(new Transfer(Id(), "A1", "B1", 20m))
            .ThenEvents(new Withdrawn("A1", 21.50m), new Deposited("B1", 20m))
            .ThenLines(("2000", 1.50m), ("4000", -1.50m))
            .ThenState(Account("A1"), new ToyAccount("A1", "Alice", 28.50m));

    [Fact]
    public void Invoice_numbers_are_drawn_in_sequence_without_gaps()
    {
        var result = Toy()
            .Given(Account("A1"), new AccountOpened("A1", "Alice"))
            .GivenNumberSeries(InvoiceSeries, "SI-", 6, lastSequence: 41)
            .GivenExecuted(new IssueInvoice(Id(), "A1", 10m))
            .When(new IssueInvoice(Id(), "A1", 20m))
            .ThenNumbers("SI-000043")
            .ThenEvents(new InvoiceIssued("SI-000043", "A1", 20m))
            .ThenLines(("3000", -20m), ("1100", 20m));

        Assert.Equal("SI-000043", result.Executed.JournalEntries.Single().DocumentNo);
        Assert.Equal(43, result.Kernel.LastSequence(InvoiceSeries));
    }

    [Fact]
    public void A_plan_of_two_invoices_draws_consecutive_numbers() =>
        Toy()
            .Given(Account("A1"), new AccountOpened("A1", "Alice"))
            .GivenNumberSeries(InvoiceSeries, "SI-")
            .When(new IssueInvoice(Id(), "A1", 10m), new IssueInvoice(Id(), "A1", 20m))
            .ThenNumbers("SI-1", "SI-2");

    [Fact]
    public void A_missing_number_series_is_a_typed_error() =>
        Toy()
            .Given(Account("A1"), new AccountOpened("A1", "Alice"))
            .When(new IssueInvoice(Id(), "A1", 10m))
            .ThenRefused(KernelErrorCodes.UnknownNumberSeries);

    [Fact]
    public void A_command_no_module_handles_is_refused() =>
        Scenario.For(new QuoteModule())
            .When(new OpenAccount(Id(), "A1", "Alice"))
            .ThenRefused(KernelErrorCodes.UnknownCommand);

    [Fact]
    public void Later_steps_of_a_plan_see_earlier_steps() =>
        Toy()
            .When(new OpenAccount(Id(), "A1", "Alice"), new Deposit(Id(), "A1", 25m))
            .ThenEvents(new AccountOpened("A1", "Alice"), new Deposited("A1", 25m))
            .ThenState(Account("A1"), new ToyAccount("A1", "Alice", 25m));

    [Fact]
    public void A_plan_commits_nothing_when_a_later_step_is_refused()
    {
        var result = Toy()
            .When(new OpenAccount(Id(), "A1", "Alice"), new Deposit(Id(), "NOPE", 25m))
            .ThenRefused("toy.account-not-found", field: "accountNo");

        Assert.False(result.Executed.Committed);
        Assert.Equal(2, result.Executed.Steps.Count);
        Assert.True(result.Executed.Steps[0].Succeeded);
        Assert.Empty(result.Kernel.Log);
        Assert.Null(result.Kernel.State<ToyAccount>(Account("A1")));
    }

    [Fact]
    public void Simulation_previews_a_number_without_consuming_it()
    {
        var kernel = new InMemoryKernel(new ToyModule())
            .DefineNumberSeries(new NumberSeriesDefinition(InvoiceSeries, "SI-", 0))
            .Seed(Account("A1"), new AccountOpened("A1", "Alice"));
        var command = new IssueInvoice(Id(), "A1", 10m);

        var simulated = kernel.Simulate(TestContexts.Default, CommandPlan.Of(command));
        var again = kernel.Simulate(TestContexts.Default, CommandPlan.Of(command));
        var executed = kernel.Execute(TestContexts.Default, CommandPlan.Of(command));

        Assert.Equal(ExecutionMode.Simulate, simulated.Mode);
        Assert.False(simulated.Committed);
        Assert.Equal("SI-1", simulated.Numbers.Single().Value);
        Assert.Equal("SI-1", again.Numbers.Single().Value);
        Assert.Equal("SI-1", executed.Numbers.Single().Value);
        Assert.True(executed.Committed);
        Assert.Single(kernel.Journal);
    }

    [Fact]
    public async Task Resubmitting_a_command_id_returns_the_stored_result_without_running_again()
    {
        IKernel kernel = new InMemoryKernel(new ToyModule()).Seed(Account("A1"), new AccountOpened("A1", "Alice"));
        var deposit = new Deposit(Id(), "A1", 10m);

        var first = await kernel.ExecuteAsync(TestContexts.Default, deposit, TestContext.Current.CancellationToken);
        var retry = await kernel.ExecuteAsync(TestContexts.Default, deposit, TestContext.Current.CancellationToken);

        Assert.True(first.Committed);
        Assert.False(first.Duplicate);
        Assert.True(retry.Duplicate);
        Assert.Equal(first.Events, retry.Events);
        Assert.Equal(10m, ((InMemoryKernel)kernel).State<ToyAccount>(Account("A1"))!.Balance);
    }

    [Fact]
    public void Reusing_a_command_id_for_another_payload_is_refused()
    {
        var kernel = new InMemoryKernel(new ToyModule()).Seed(Account("A1"), new AccountOpened("A1", "Alice"));
        var id = Id();
        kernel.Execute(TestContexts.Default, CommandPlan.Of(new Deposit(id, "A1", 10m)));

        var reused = kernel.Execute(TestContexts.Default, CommandPlan.Of(new Deposit(id, "A1", 99m)));

        Assert.Equal(KernelErrorCodes.CommandIdReused, Assert.Single(reused.Errors).Code);
        Assert.Equal(10m, kernel.State<ToyAccount>(Account("A1"))!.Balance);
    }

    [Fact]
    public void A_refused_command_can_be_retried_with_the_same_id_after_the_cause_is_fixed()
    {
        var kernel = new InMemoryKernel(new ToyModule());
        var deposit = new Deposit(Id(), "A1", 10m);
        Assert.False(kernel.Execute(TestContexts.Default, CommandPlan.Of(deposit)).Succeeded);

        kernel.Execute(TestContexts.Default, CommandPlan.Of(new OpenAccount(Id(), "A1", "Alice")));

        Assert.True(kernel.Execute(TestContexts.Default, CommandPlan.Of(deposit)).Committed);
    }

    [Fact]
    public void Validators_from_another_module_refuse_before_the_handler_runs() =>
        Scenario.For(new ToyModule(), new ToyPolicyModule())
            .Given(Account("A1"), new AccountOpened("A1", "Alice"))
            .When(new Deposit(Id(), "A1", -5m))
            .ThenRefused("toy-policy.amount-not-positive", field: "amount");

    [Fact]
    public void Defaulters_fill_in_fields_before_the_handler_runs()
    {
        var result = Scenario.For(new ToyModule(), new ToyPolicyModule())
            .When(new OpenAccount(Id(), "A1", ""))
            .ThenEvents(new AccountOpened("A1", "Account A1"));

        Assert.Equal("Account A1", ((OpenAccount)result.Executed.Steps[0].Command).Name);
    }

    [Fact]
    public void Contributors_add_events_to_the_handlers_decision() =>
        Scenario.For(new ToyModule(), new ToyPolicyModule())
            .Given(Account("A1"), new AccountOpened("A1", "Alice"))
            .When(new Deposit(Id(), "A1", 20_000m))
            .ThenEvents(new Deposited("A1", 20_000m), new LargeDepositFlagged("A1", 20_000m))
            .ThenState(StreamId.For("toy-policy.flags", "all"), new FlagLog(["A1"]));

    [Fact]
    public void Sync_reactors_add_follow_up_commands_to_the_same_atomic_plan()
    {
        var result = Scenario.For(new ToyModule(), new WelcomeBonusModule())
            .When(new OpenAccount(Id(), "A1", "Alice"))
            .ThenEvents(new AccountOpened("A1", "Alice"), new Deposited("A1", WelcomeBonusModule.Bonus))
            .ThenState(Account("A1"), new ToyAccount("A1", "Alice", WelcomeBonusModule.Bonus));

        Assert.Equal(WelcomeBonusModule.BonusId("A1"), result.Executed.Steps[1].Command.CommandId);
    }

    [Fact]
    public void Exclusive_and_chained_provider_slots_are_filled_by_other_modules() =>
        Scenario.For(new QuoteModule(), new QuoteProviderModule("a"), new LabelOnlyModule())
            .When(new Quote(Id(), 250m))
            .ThenEvents(new Quoted(250m, 2.50m, "base+a!"));

    [Fact]
    public void An_exclusive_slot_without_a_provider_is_a_typed_error() =>
        Scenario.For(new QuoteModule(), new LabelOnlyModule())
            .When(new Quote(Id(), 250m))
            .ThenRefused(KernelErrorCodes.NoProvider);

    [Fact]
    public void Two_providers_for_an_exclusive_slot_are_refused_at_startup() =>
        Assert.Throws<ModuleCatalogException>(() =>
            Scenario.For(new QuoteModule(), new QuoteProviderModule("a"), new QuoteProviderModule("b")));

    [Fact]
    public void The_DSL_reports_wrong_expected_events()
    {
        var failure = Assert.Throws<ScenarioFailedException>(() =>
            Toy().When(new OpenAccount(Id(), "A1", "Alice")).ThenEvents(new AccountOpened("A1", "Bob")));

        Assert.Contains("Bob", failure.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void The_DSL_reports_an_unexpected_refusal() =>
        Assert.Throws<ScenarioFailedException>(() =>
            Toy().When(new Deposit(Id(), "NOPE", 1m)).ThenEvents(new Deposited("NOPE", 1m)));
}
