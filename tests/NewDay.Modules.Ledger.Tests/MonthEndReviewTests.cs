using System.Text.Json;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using static NewDay.Modules.Ledger.Tests.LedgerTestData;

namespace NewDay.Modules.Ledger.Tests;

/// <summary>
/// The scenarios added after the code review of the month-end stream (spec decisions 16–20): journals are
/// person-only (G52–G55), control accounts are remembered (G19), a reversal keeps the original dimensions (G18) and
/// is refused on or after the automatic reversal (G17), the recurring reversal day's refusal says so (G29), a
/// revaluation over two currencies (G45, G46) and the ledger setup refuses control accounts (G47).
/// </summary>
public sealed class MonthEndReviewTests
{
    // --- G19 control accounts are remembered -----------------------------------------------------------------------

    private static Scenario WithMovedControlAccounts() =>
        WithPack().GivenExecuted(
            new CreateAccount(Id(), "2412", "Käibemaks (uus)", AccountCategory.Liability),
            new CreateAccount(Id(), "1301", "Ekspordinõuded", AccountCategory.Asset),
            // 2410 is the payable account of four categories; all move, so no category names it any more.
            new UpdateTaxCategory(Id(), Localization.EE.EstonianTaxCategories.Standard, PayableAccount: "2412"),
            new UpdateTaxCategory(Id(), Localization.EE.EstonianTaxCategories.Accommodation, PayableAccount: "2412"),
            new UpdateTaxCategory(Id(), Localization.EE.EstonianTaxCategories.Reduced9, PayableAccount: "2412"),
            new UpdateTaxCategory(Id(), Localization.EE.EstonianTaxCategories.Press, PayableAccount: "2412"),
            new CreateCustomerPostingGroup(Id(), "EXPORT2", "Export customers 2", OtherReceivables),
            new UpdateCustomerPostingGroup(Id(), "EXPORT2", ReceivablesAccount: "1301"));

    [Theory]
    [InlineData(VatPayable)]
    [InlineData(OtherReceivables)]
    [InlineData("2412")]
    [InlineData("1301")]
    public void G19_an_account_a_group_or_category_ever_named_stays_refused_after_the_setup_moves_on(string account)
    {
        // [SCENARIO] G19: 2410 and 1300 (direct posting on) are no longer named by anything, yet stay control accounts.
        var result = WithMovedControlAccounts()
            .When(Journal(account, Bank, 10.00m))
            .ThenRefused(LedgerErrors.ControlAccount, "lines[0].account");

        Assert.Equal(account, Error(result, LedgerErrors.ControlAccount).Args?["account"]);
    }

    [Fact]
    public void G19_an_account_no_setup_ever_named_still_posts() =>
        WithMovedControlAccounts()
            .When(Journal(Expenses, Bank, 10.00m))
            .ThenNumbers("GJ-1");

    // --- G17 and G18 reversals ---------------------------------------------------------------------------------------

    [Theory]
    [InlineData(1)]
    [InlineData(5)]
    public void G17_reversing_on_or_after_the_automatic_reversal_is_refused(int day)
    {
        // [SCENARIO] G17
        var result = WithPack()
            .GivenExecuted(RentAccrual(reverseOn: Dec1))
            .When(new ReverseJournal(Id(), "GJ-1", Dec(day)))
            .ThenRefused(LedgerErrors.ReverseAfterAutomaticReversal, "postingDate");

        var error = Error(result, LedgerErrors.ReverseAfterAutomaticReversal);
        Assert.Equal(("GJ-1", "2026-12-01"), (error.Args?["no"], error.Args?["reverseOn"]));
        Assert.Equal(2, Entries(result.Kernel, "GJ-1").Length);
    }

    [Fact]
    public void G17_a_journal_without_automatic_reversal_is_still_reversed_on_any_later_date() =>
        WithPack()
            .GivenExecuted(RentAccrual())
            .When(new ReverseJournal(Id(), "GJ-1", Dec(5)))
            .ThenLines((Expenses, -500.00m), (Loans, 500.00m));

    [Fact]
    public void G18_a_reversal_keeps_the_original_dimensions_after_the_global_dimensions_change()
    {
        // [SCENARIO] G18
        var sales = new DimensionValueRef("DEPT", "SALES");
        var result = WithPack()
            .GivenExecuted(
                new CreateDimension(Id(), "DEPT", "Department"),
                new CreateDimensionValue(Id(), "DEPT", "SALES", "Sales"),
                new CreateDimension(Id(), "PROJECT", "Project"),
                new CreateDimensionValue(Id(), "PROJECT", "P1", "Project 1"),
                new SetGlobalDimensions(Id(), "DEPT", null, null, null),
                new PostJournal(Id(), Nov30, "Sales department rent", [L(Expenses, 500.00m, null, sales), L(Loans, -500.00m)]),
                new SetGlobalDimensions(Id(), "PROJECT", null, null, null))
            .When(new ReverseJournal(Id(), "GJ-1", Nov30));

        var entries = Entries(result.Kernel, "GJ-1");
        Assert.Equal(2, entries.Length);
        var original = new Dimensions("SALES", null, null, null, DimensionSets.IdOf([sales]));
        Assert.Equal(original, entries[0].Lines[0].Dimensions);
        Assert.Equal(original, entries[1].Lines[0].Dimensions);
        Assert.All(
            entries.SelectMany(e => e.Lines).GroupBy(l => (l.Account, l.Dimensions.Global1, l.Dimensions.DimensionSetId)),
            g => Assert.Equal(0m, g.Sum(l => l.Amount.Amount)));
    }

    // --- G29 the recurring reversal day --------------------------------------------------------------------------------

    [Fact]
    public void G29_a_closed_reversal_day_of_a_recurring_journal_is_refused_saying_it_is_the_next_day()
    {
        // [SCENARIO] G29: the command has only postingDate; the message and args name the reversal day.
        var result = WithPack()
            .GivenExecuted(RentTemplate(reverseNextDay: true), new ClosePeriod(Id(), Dec1))
            .When(PostRent(Nov30))
            .ThenRefused(PeriodErrorCodes.Closed, "postingDate");

        var error = Error(result, PeriodErrorCodes.Closed);
        Assert.Equal("2026-12-01", error.Args?["date"]);
        Assert.Contains("automatic reversal on 2026-12-01, the day after the posting date", error.Message, StringComparison.Ordinal);
        Assert.Equal(0, result.Kernel.LastSequence(Company, LedgerNumberSeries.Journal));
    }

    // --- G45 and G46 two currencies ----------------------------------------------------------------------------------

    private const string Gbp = "GBP";

    private static Scenario WithUsdAndGbp(params Command[] gbpRates) =>
        WithUsd(UsdRate(Nov30, 0.95m))
            .GivenExecuted([new CreateCurrency(Id(), Gbp, "Pound sterling", 2), .. gbpRates])
            .GivenExecuted(SalesInvoice(), SalesInvoice(currency: Gbp));

    [Fact]
    public void G45_each_currency_is_revalued_at_its_own_rate_and_ordered_by_currency()
    {
        // [SCENARIO] G45: SI-2 is 100.00 + 24.00 GBP at 1.15 = 115.00 + 27.60 = 142.60; at 1.12 it is 138.88.
        var result = WithUsdAndGbp(new SetExchangeRate(Id(), Gbp, Nov(1), 1.15m), new SetExchangeRate(Id(), Gbp, Nov30, 1.12m))
            .When(new PostRevaluation(Id(), Nov30))
            .ThenLines(
                (Receivables, -3.72m), (Receivables, 3.72m), (UnrealizedGains, -3.72m), (UnrealizedLosses, 3.72m),
                (Receivables, 3.72m), (Receivables, -3.72m), (UnrealizedGains, 3.72m), (UnrealizedLosses, -3.72m))
            .ThenNumbers("RV-1");

        var posted = Assert.Single(EventsOf<RevaluationPosted>(result.Executed));
        Assert.Equal(
            Json(new[]
            {
                new RevaluedItem("SI-2", C, Receivables, Gbp, 124.00m, 142.60m, 1.12m, 138.88m, -3.72m),
                new RevaluedItem("SI-1", C, Receivables, Usd, 124.00m, 114.08m, 0.95m, 117.80m, 3.72m),
            }),
            Json(posted.Items));
        Assert.Equal((3.72m, 3.72m), (posted.Gains, posted.Losses));
        Assert.Equal(new Money(0.00m, new Currency(Gbp, 2)), result.Executed.JournalEntries[0].Lines[0].SourceAmount);
    }

    [Fact]
    public void G46_one_currency_without_a_usable_rate_refuses_the_whole_run()
    {
        // [SCENARIO] G46: GBP came from the ECB import of 5 Nov only; the ECB published again from 6 Nov, so on
        // 30 Nov the GBP rate is outdated. USD alone would revalue, but nothing posts.
        var result = WithUsdAndGbp(new ImportExchangeRates(Id(), "ECB", Nov(5), Eur, [new ImportedRate(Gbp, 0.87m)]))
            .When(new PostRevaluation(Id(), Nov30))
            .ThenRefused(FinanceErrors.CurrencyRateOutdated);

        Assert.Equal(0, result.Kernel.LastSequence(Company, LedgerNumberSeries.Revaluation));
        Assert.Empty(result.Executed.JournalEntries);
    }

    // --- G47 the ledger setup ----------------------------------------------------------------------------------------------

    [Theory]
    [InlineData(VatPayable, null, "unrealizedGainsAccount")]
    [InlineData(Receivables, null, "unrealizedGainsAccount")]
    [InlineData(null, Payables, "unrealizedLossesAccount")]
    public void G47_the_ledger_setup_refuses_control_accounts(string? gains, string? losses, string field)
    {
        // [SCENARIO] G47
        var result = WithPack()
            .When(new SetLedgerSetup(Id(), gains, losses))
            .ThenRefused(LedgerErrors.SetupControlAccount, field);

        Assert.Equal(gains ?? losses, Error(result, LedgerErrors.SetupControlAccount).Args?["account"]);
    }

    // --- G52–G55 person-only journals ----------------------------------------------------------------------------------

    private static readonly CommandContext PlainAgent = TestContexts.Default with { Actor = new Actor("test-agent", ActorKind.Agent), OnBehalfOf = null };

    /// <summary>What an agent is refused. Spec agent-journals (#1105): journal.post and journal.reverse wait for a person instead (AgentJournalTests).</summary>
    public static TheoryData<string> AgentCommands() => ["journal.post-recurring", "journal.create-recurring", "journal.update-recurring"];

    public static TheoryData<string> PersonCommands() => ["journal.post", "journal.reverse", "journal.post-recurring", "journal.create-recurring", "journal.update-recurring"];

    private static Command AgentCommand(string contract) => contract switch
    {
        "journal.post" => RentAccrual(amount: 7.00m),
        "journal.reverse" => new ReverseJournal(Id(), "GJ-1", Nov30),
        // An agent must not shape what a person's schedule later posts as that person.
        "journal.create-recurring" => RentTemplate(code: "PARKING", amount: 50.00m),
        "journal.update-recurring" => new UpdateRecurringJournal(Id(), "RENT", Lines: [L(Expenses, 5_000.00m), L(Bank, -5_000.00m)]),
        _ => PostRent(Nov30),
    };

    [Theory]
    [MemberData(nameof(AgentCommands))]
    public void G52_an_agent_cannot_post_a_recurring_journal_or_shape_its_template_even_for_a_person(string contract)
    {
        // [SCENARIO] G52: simulate runs the same path, so it refuses too.
        foreach (var context in new[] { TestContexts.AgentForUser, PlainAgent })
        {
            var kernel = NewKernel(RentTemplate(), RentAccrual());
            var log = kernel.Log.Count;
            var command = AgentCommand(contract);

            var simulated = kernel.Simulate(context, CommandPlan.Of(command));
            var executed = kernel.Execute(context, CommandPlan.Of(command));

            Assert.Contains(simulated.Errors, e => e.Code == LedgerErrors.PersonOnly);
            Assert.Contains(executed.Errors, e => e.Code == LedgerErrors.PersonOnly);
            Assert.False(executed.Committed);
            Assert.Equal(log, kernel.Log.Count);
            Assert.Equal(1, kernel.LastSequence(Company, LedgerNumberSeries.Journal));
            Assert.Null(kernel.State<RecurringJournalState>(LedgerStreams.RecurringJournal(Company, "PARKING")));
            Assert.Equal(500.00m, kernel.State<RecurringJournalState>(LedgerStreams.RecurringJournal(Company, "RENT"))?.Lines[0].Amount);
        }
    }

    [Theory]
    [MemberData(nameof(PersonCommands))]
    public void G52_a_person_can(string contract)
    {
        var kernel = NewKernel(RentTemplate(), RentAccrual());
        Assert.True(kernel.Execute(TestContexts.Default, CommandPlan.Of(AgentCommand(contract))).Succeeded);
    }

    private static CreateSchedule MonthlyRent() =>
        new(Id(), "rent", "Monthly rent", [new ScheduledStep("journal.post-recurring", JsonElement.Parse("""{"code":"RENT"}"""))], new Recurrence("0 6 1 * *", "Europe/Tallinn"));

    private static async Task<(InMemoryKernel Kernel, ScheduleRunReport Report)> RunMonthlyRentAsync(CommandContext savedBy)
    {
        var clock = new ManualClock(new DateTimeOffset(2026, 11, 30, 10, 0, 0, TimeSpan.Zero));
        var catalog = ModuleCatalog.Build([.. AllModules(), new SchedulerModule()]);
        var kernel = new InMemoryKernel(catalog, clock);
        foreach (var command in new Command[] { NewCompany(), ApplyPack(), RentTemplate() })
        {
            _ = Run(kernel, command);
        }

        var saved = kernel.Execute(savedBy, CommandPlan.Of(MonthlyRent()));
        Assert.True(saved.Succeeded, Json(saved.Errors));
        clock.Now = new DateTimeOffset(2026, 12, 1, 4, 0, 30, TimeSpan.Zero);
        var runner = new ScheduleRunner(kernel, catalog, kernel, kernel, new AllowAll(), clock, [new RecurringJournalInput()]);
        return (kernel, Assert.Single(await runner.RunDueAsync(TestContexts.Default.Tenant, Ct)));
    }

    [Fact]
    public async Task G53_a_schedule_saved_by_a_person_runs_as_that_person_and_posts()
    {
        // [SCENARIO] G53
        var (kernel, report) = await RunMonthlyRentAsync(TestContexts.Default);

        Assert.True(report.Outcome == ScheduleRunOutcome.Succeeded, Json(report.Errors));
        var audit = Assert.Single(kernel.Audit, a => a.CommandName == "journal.post-recurring");
        Assert.Equal(new Actor("test-user", ActorKind.Person), audit.Actor);
        Assert.Equal("GJ-1", Assert.Single(kernel.Log.Select(e => e.Event).OfType<JournalPosted>()).No);
    }

    [Fact]
    public async Task G54_a_schedule_saved_by_an_agent_runs_as_the_agent_and_is_refused()
    {
        // [SCENARIO] G54
        var (kernel, report) = await RunMonthlyRentAsync(TestContexts.AgentForUser);

        Assert.Equal(ScheduleRunOutcome.Refused, report.Outcome);
        Assert.Contains(report.Errors, e => e.Code == LedgerErrors.PersonOnly);
        Assert.Empty(kernel.Log.Select(e => e.Event).OfType<JournalPosted>());
    }

    [Fact]
    public void G55_an_agent_may_revalue()
    {
        // [SCENARIO] G55
        var kernel = NewKernel(NewCustomer(), NewVendor(), CreateUsd(), UsdRate(Nov(1), 0.92m), UsdRate(Nov30, 0.95m), SalesInvoice(), PurchaseInvoice(1000.00m));

        var result = kernel.Execute(TestContexts.AgentForUser, CommandPlan.Of(new PostRevaluation(Id(), Nov30)));

        Assert.True(result.Succeeded, Json(result.Errors));
        Assert.Equal("RV-1", Assert.Single(result.Numbers).Value);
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
