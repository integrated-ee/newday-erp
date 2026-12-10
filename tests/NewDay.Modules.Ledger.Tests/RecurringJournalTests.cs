using System.Text.Json;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using static NewDay.Modules.Ledger.Tests.LedgerTestData;

namespace NewDay.Modules.Ledger.Tests;

/// <summary>
/// Spec month-end §3, G20–G28: recurring journal templates are versioned records; posting one is a general journal,
/// at most once per template and date (unless reversed); a schedule posts it, the scheduler's input filling the
/// posting date with the occurrence's date.
/// </summary>
public sealed class RecurringJournalTests
{
    private static readonly StreamId Rent = LedgerStreams.RecurringJournal(Company, "RENT");

    [Fact]
    public void G20_creating_a_template_saves_version_1_and_posts_nothing()
    {
        // [SCENARIO] G20
        var result = WithPack()
            .When(RentTemplate())
            .ThenNoEvents()
            .ThenState(Rent, new RecurringJournalState("RENT", "Office rent", [L(Expenses, 500.00m), L(Bank, -500.00m)], false));

        Assert.Empty(result.Executed.JournalEntries);
        Assert.Empty(result.Executed.Numbers);
        Assert.Equal(1, Assert.Single(result.Kernel.RecordVersions, v => v.Record == Rent).Version);
    }

    [Theory]
    [InlineData("")]
    [InlineData("rent")]
    [InlineData("RE NT")]
    [InlineData("ABCDEFGHIJKLMNOPQRSTU")]
    public void G21_a_code_that_is_not_1_to_20_upper_case_letters_digits_and_hyphens_is_refused(string code) =>
        WithPack()
            .When(RentTemplate(code: code))
            .ThenRefused(LedgerErrors.CodeInvalid, "code");

    [Fact]
    public void G21_a_code_with_digits_and_hyphens_of_20_characters_is_accepted() =>
        WithPack()
            .When(RentTemplate(code: "DEPR-2026-OFFICE-001"))
            .ThenNoEvents();

    [Fact]
    public void G21_a_second_template_with_the_same_code_is_refused() =>
        WithPack()
            .GivenExecuted(RentTemplate())
            .When(RentTemplate(amount: 600.00m))
            .ThenRefused(LedgerErrors.RecurringExists, "code");

    [Fact]
    public void G21_a_template_must_balance() =>
        WithPack()
            .When(new CreateRecurringJournal(Id(), "RENT", "Office rent", [L(Expenses, 500.00m), L(Bank, -499.00m)]))
            .ThenRefused(LedgerErrors.Unbalanced, "lines");

    [Fact]
    public void G21_a_template_may_not_name_a_control_account() =>
        WithPack()
            .When(new CreateRecurringJournal(Id(), "RENT", "Office rent", [L(Receivables, 500.00m), L(Bank, -500.00m)]))
            .ThenRefused(LedgerErrors.ControlAccount, "lines[0].account");

    [Fact]
    public void G21_a_template_needs_a_description() =>
        WithPack()
            .When(new CreateRecurringJournal(Id(), "RENT", "", [L(Expenses, 500.00m), L(Bank, -500.00m)]))
            .ThenRefused(LedgerErrors.DescriptionRequired, "description");

    [Fact]
    public void G22_updating_the_lines_saves_version_2_keeps_the_description_and_version_1_in_the_history()
    {
        // [SCENARIO] G22
        var result = WithPack()
            .GivenExecuted(RentTemplate())
            .When(new UpdateRecurringJournal(Id(), "RENT", Lines: [L(Expenses, 550.00m), L(Bank, -550.00m)]))
            .ThenNoEvents()
            .ThenState(Rent, new RecurringJournalState("RENT", "Office rent", [L(Expenses, 550.00m), L(Bank, -550.00m)], false));

        var versions = result.Kernel.RecordVersions.Where(v => v.Record == Rent).OrderBy(v => v.Version).ToArray();
        Assert.Equal(new long[] { 1, 2 }, versions.Select(v => v.Version).ToArray());
        Assert.Equal(500.00m, Assert.IsType<RecurringJournalState>(versions[0].State).Lines[0].Amount);
    }

    [Fact]
    public void G22_updating_an_unknown_template_is_refused() =>
        WithPack()
            .When(new UpdateRecurringJournal(Id(), "NOPE", Description: "x"))
            .ThenRefused(LedgerErrors.RecurringNotFound, "code");

    [Fact]
    public void G22_an_update_is_checked_like_a_create() =>
        WithPack()
            .GivenExecuted(RentTemplate())
            .When(new UpdateRecurringJournal(Id(), "RENT", Lines: [L(Expenses, 550.00m), L(VatPayable, -550.00m)]))
            .ThenRefused(LedgerErrors.ControlAccount, "lines[1].account");

    [Fact]
    public void G23_posting_RENT_posts_the_current_version_as_GJ_1_naming_the_template()
    {
        // [SCENARIO] G23
        var result = WithPack()
            .GivenExecuted(RentTemplate(), new UpdateRecurringJournal(Id(), "RENT", Lines: [L(Expenses, 550.00m), L(Bank, -550.00m)]))
            .When(PostRent(Nov30))
            .ThenEventsIn(
                LedgerStreams.Journal(Company, "GJ-1"),
                new JournalPosted("GJ-1", Nov30, "Office rent", [L(Expenses, 550.00m), L(Bank, -550.00m)], null, "RENT"))
            .ThenLines((Expenses, 550.00m), (Bank, -550.00m))
            .ThenNumbers("GJ-1")
            .ThenLedgerBalances();

        var entry = Assert.Single(result.Executed.JournalEntries);
        Assert.Equal((Nov30, "GJ-1", "Office rent"), (entry.PostingDate, entry.DocumentNo, entry.Description));
        Assert.All(entry.Lines, l => Assert.Equal("Office rent", l.Description));
    }

    [Fact]
    public void G23_posting_an_unknown_template_is_refused() =>
        WithPack()
            .When(PostRent(Nov30, code: "NOPE"))
            .ThenRefused(LedgerErrors.RecurringNotFound, "code");

    [Fact]
    public void G24_posting_the_same_template_for_the_same_date_again_is_refused_naming_GJ_1()
    {
        // [SCENARIO] G24: a manual run and a scheduled run of one day have different command ids.
        var result = WithPack()
            .GivenExecuted(RentTemplate(), PostRent(Nov30))
            .When(PostRent(Nov30))
            .ThenRefused(LedgerErrors.RecurringAlreadyPosted, "postingDate");

        Assert.Equal("GJ-1", Error(result, LedgerErrors.RecurringAlreadyPosted).Args?["no"]);
        Assert.Equal(1, result.Kernel.LastSequence(Company, LedgerNumberSeries.Journal));
        Assert.Equal(500.00m, Balance(result.Kernel, Expenses));
    }

    [Fact]
    public void G24_the_template_posts_again_on_another_date() =>
        WithPack()
            .GivenExecuted(RentTemplate(), PostRent(Nov30))
            .When(PostRent(Dec(31)))
            .ThenNumbers("GJ-2");

    [Fact]
    public void G24_after_reversing_GJ_1_the_template_posts_again_for_the_same_date_as_GJ_2() =>
        WithPack()
            .GivenExecuted(RentTemplate(), PostRent(Nov30), new ReverseJournal(Id(), "GJ-1", Nov30))
            .When(PostRent(Nov30))
            .ThenNumbers("GJ-2")
            .ThenLines((Expenses, 500.00m), (Bank, -500.00m));

    [Fact]
    public void G24_another_template_posts_on_the_same_date() =>
        WithPack()
            .GivenExecuted(RentTemplate(), RentTemplate(code: "PARKING", amount: 50.00m), PostRent(Nov30))
            .When(PostRent(Nov30, code: "PARKING"))
            .ThenNumbers("GJ-2")
            .ThenLines((Expenses, 50.00m), (Bank, -50.00m));

    [Fact]
    public void G25_a_template_that_reverses_next_day_posts_its_reversal_on_1_Dec()
    {
        // [SCENARIO] G25
        var result = WithPack()
            .GivenExecuted(RentTemplate(reverseNextDay: true))
            .When(PostRent(Nov30))
            .ThenLines((Expenses, 500.00m), (Bank, -500.00m), (Expenses, -500.00m), (Bank, 500.00m))
            .ThenNumbers("GJ-1");

        Assert.Equal(new[] { Nov30, Dec1 }, result.Executed.JournalEntries.Select(e => e.PostingDate).ToArray());
        Assert.Equal(Dec1, Assert.Single(EventsOf<JournalPosted>(result.Executed)).ReverseOn);
    }

    [Fact]
    public void G26_an_account_blocked_after_the_template_was_saved_refuses_the_posting() =>
        WithPack()
            .GivenExecuted(RentTemplate(), new UpdateAccount(Id(), Expenses, Blocked: true))
            .When(PostRent(Nov30))
            .ThenRefused(FinanceErrors.AccountBlocked, "lines[0].account");

    [Fact]
    public void G26_a_closed_period_refuses_the_posting() =>
        WithPack()
            .GivenExecuted(RentTemplate(), new ClosePeriod(Id(), Nov(1)))
            .When(PostRent(Nov30))
            .ThenRefused(PeriodErrorCodes.Closed, "postingDate");

    // --- the schedule ---------------------------------------------------------------------------------------------

    private static JsonElement Arguments(string json) => JsonElement.Parse(json);

    private static CreateSchedule MonthlyRent(string arguments = """{"code":"RENT"}""") =>
        new(Id(), "rent", "Monthly rent", [new ScheduledStep("journal.post-recurring", Arguments(arguments))], new Recurrence("0 6 1 * *", "Europe/Tallinn"));

    private static Scenario WithScheduler() =>
        Scenario.For([.. AllModules(), new SchedulerModule()]).GivenExecuted(NewCompany(), ApplyPack(), RentTemplate());

    [Fact]
    public void G27_a_schedule_of_journal_post_recurring_needs_only_the_code() =>
        // [SCENARIO] G27: the posting date is filled at run time by the scheduler's input.
        WithScheduler().When(MonthlyRent()).ThenNoEvents();

    [Fact]
    public void G27_a_schedule_without_the_code_is_refused_at_save() =>
        WithScheduler().When(MonthlyRent("{}")).ThenRefused(ScheduleErrorCodes.StepInvalid, "steps[0].arguments");

    [Fact]
    public void G28_the_input_prepares_journal_post_recurring() =>
        Assert.Equal("journal.post-recurring", new RecurringJournalInput().Command);

    [Fact]
    public async Task G28_the_input_fills_the_posting_date_with_the_occurrences_local_date_and_keeps_id_and_code()
    {
        // [SCENARIO] G28: 1 Dec 2026 06:00 in Tallinn is 04:00 UTC.
        var partial = new PostRecurringJournal(Id(), "RENT", default);
        var request = new ScheduledInputRequest(TestContexts.Default, "rent", 0, new DateTimeOffset(2026, 12, 1, 4, 0, 0, TimeSpan.Zero), Dec1, partial);

        var result = await new RecurringJournalInput().PrepareAsync(request, Ct);

        Assert.Empty(result.Errors);
        var command = Assert.IsType<PostRecurringJournal>(result.Command);
        Assert.Equal((partial.CommandId, "RENT", Dec1), (command.CommandId, command.Code, command.PostingDate));
    }

    [Fact]
    public async Task G28_the_input_uses_the_local_date_not_the_UTC_date()
    {
        // 1 Dec 00:30 in Tallinn is still 30 Nov in UTC: the occurrence's local date decides.
        var partial = new PostRecurringJournal(Id(), "RENT", default);
        var request = new ScheduledInputRequest(TestContexts.Default, "rent", 0, new DateTimeOffset(2026, 11, 30, 22, 30, 0, TimeSpan.Zero), Dec1, partial);

        var result = await new RecurringJournalInput().PrepareAsync(request, Ct);

        Assert.Equal(Dec1, Assert.IsType<PostRecurringJournal>(result.Command).PostingDate);
    }

    [Fact]
    public async Task G28_the_monthly_schedule_posts_RENT_on_1_Dec()
    {
        // [SCENARIO] G28 end to end: the schedule is saved on 30 Nov and runs on 1 Dec 06:00 Tallinn time.
        var clock = new ManualClock(new DateTimeOffset(2026, 11, 30, 10, 0, 0, TimeSpan.Zero));
        var catalog = ModuleCatalog.Build([.. AllModules(), new SchedulerModule()]);
        var kernel = new InMemoryKernel(catalog, clock);
        foreach (var command in new Command[] { NewCompany(), ApplyPack(), RentTemplate(), MonthlyRent() })
        {
            _ = Run(kernel, command);
        }

        clock.Now = new DateTimeOffset(2026, 12, 1, 4, 0, 30, TimeSpan.Zero);
        var runner = new ScheduleRunner(kernel, catalog, kernel, kernel, new AllowAll(), clock, [new RecurringJournalInput()]);
        var report = Assert.Single(await runner.RunDueAsync(TestContexts.Default.Tenant, Ct));

        Assert.True(report.Outcome == ScheduleRunOutcome.Succeeded, Json(report.Errors));
        var posted = Assert.Single(kernel.Log.Select(e => e.Event).OfType<JournalPosted>());
        Assert.Equal(("GJ-1", Dec1, "RENT"), (posted.No, posted.PostingDate, posted.RecurringCode));
        Assert.Equal(500.00m, BalanceOn(kernel, Expenses, Dec1));
    }

    private sealed class ManualClock(DateTimeOffset start) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = start;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class AllowAll : ISchedulePrincipals
    {
        public Task<AccessDecision> AuthorizeAsync(TenantId tenant, CompanyId company, Actor runAs, Actor? onBehalfOf, string contractName, CancellationToken cancellationToken = default) =>
            Task.FromResult(AccessDecision.Allow(new CommandContext(tenant, company, runAs, OnBehalfOf: onBehalfOf)));
    }
}
