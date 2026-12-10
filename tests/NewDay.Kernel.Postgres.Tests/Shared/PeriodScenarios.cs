using System.Globalization;
using NewDay.Kernel.Tests.Toy;
using static NewDay.Kernel.Postgres.Tests.KernelTestExtensions;

namespace NewDay.Kernel.Postgres.Tests;

/// <summary>
/// #26 periods (K8) and compensation by reversal, on both kernels. The kernel checks every journal
/// entry of every command against the company's calendar, whatever module posts it.
/// </summary>
public abstract class PeriodScenarios(IKernelFactory factory)
{
    private static readonly DateOnly Oct1 = new(2026, 10, 1);
    private static readonly DateOnly Oct15 = new(2026, 10, 15);
    private static readonly DateOnly Oct31 = new(2026, 10, 31);
    private static readonly DateOnly Nov1 = new(2026, 11, 1);
    private static readonly DateOnly Nov5 = new(2026, 11, 5);
    private static readonly DateOnly Nov30 = new(2026, 11, 30);

    private static Guid Id() => Guid.NewGuid();

    /// <summary>A kernel with the toy and ledger modules, October and November open in the default company.</summary>
    private async Task<IKernelUnderTest> OctoberAndNovemberAsync()
    {
        var kernel = await factory.StartAsync(new ToyModule(), new LedgerModule());
        await kernel.GivenAsync(new OpenPeriod(Id(), Oct1, Oct31), new OpenPeriod(Id(), Nov1, Nov30));
        return kernel;
    }

    private static void AssertPeriodRefusal(ExecutionResult result, string code, string suggestion)
    {
        Assert.False(result.Committed, "A posting refused by the period rule must not commit.");
        var error = Assert.Single(result.Errors);
        Assert.Equal(code, error.Code);
        Assert.Equal("postingDate", error.Field);
        Assert.Equal("period-open", error.Rule);
        Assert.Equal(suggestion, error.Suggestion?.Command);
    }

    // ---- K8: the posting rule ----------------------------------------------------------------

    [Fact]
    public async Task A_company_without_periods_may_post_on_any_date()
    {
        // [SCENARIO] #26: periods are opt-in; a company that never opened one has no restriction.
        await using var kernel = await factory.StartAsync(new LedgerModule());

        var result = await kernel.ExecuteAsync(new PostDocument(Id(), "D1", new DateOnly(1999, 12, 31), 10m));

        Assert.True(result.Committed);
    }

    [Fact]
    public async Task A_posting_into_an_open_period_commits()
    {
        // [SCENARIO] #26: the positive case, so the refusals below are not just "always refuse".
        await using var kernel = await OctoberAndNovemberAsync();

        var result = await kernel.ExecuteAsync(new PostDocument(Id(), "D1", Oct15, 10m));

        Assert.True(result.Committed);
    }

    [Fact]
    public async Task K8_posting_into_a_closed_period_is_refused_with_period_reopen_naming_the_first_open_date()
    {
        // [SCENARIO] K8: October is closed, so an October posting is refused period.closed. The caller
        // (often an agent) is told what to do next: reopen October, or post on 1 November, the first
        // open date. Nothing is written.
        await using var kernel = await OctoberAndNovemberAsync();
        await kernel.GivenAsync(new ClosePeriod(Id(), Oct1));
        var before = await Canon.StateAsync(kernel);

        var result = await kernel.ExecuteAsync(new PostDocument(Id(), "D1", Oct15, 10m));

        AssertPeriodRefusal(result, PeriodErrorCodes.Closed, "period.reopen");
        var reason = Assert.Single(result.Errors).Suggestion!.Reason;
        Assert.True(
            reason.Contains("2026-11-01", StringComparison.Ordinal) || reason.Contains(Nov1.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal),
            $"The suggestion must name the first open date 2026-11-01, but says: {reason}");
        Assert.Equal(before, await Canon.StateAsync(kernel));
    }

    [Fact]
    public async Task The_period_rule_applies_to_every_module_including_one_that_knows_nothing_about_periods()
    {
        // [SCENARIO] K8: the toy module posts deposits on 2026-11-05 and never looks at periods; the
        // kernel still refuses the entry once November is closed.
        await using var kernel = await OctoberAndNovemberAsync();
        await kernel.GivenAsync(new OpenAccount(Id(), "A1", "Alice"), new ClosePeriod(Id(), Nov1));
        var before = await Canon.StateAsync(kernel);

        var result = await kernel.ExecuteAsync(new Deposit(Id(), "A1", 10m));

        AssertPeriodRefusal(result, PeriodErrorCodes.Closed, "period.reopen");
        Assert.Equal(before, await Canon.StateAsync(kernel));
    }

    [Fact]
    public async Task Every_entry_of_a_command_is_checked_not_just_the_first()
    {
        // [SCENARIO] K8: a command that posts one entry in November (open) and one in October (closed)
        // is refused as a whole.
        await using var kernel = await OctoberAndNovemberAsync();
        await kernel.GivenAsync(new ClosePeriod(Id(), Oct1));
        var before = await Canon.StateAsync(kernel);

        var result = await kernel.ExecuteAsync(new PostSplit(Id(), "S1", Nov5, Oct15, 10m));

        AssertPeriodRefusal(result, PeriodErrorCodes.Closed, "period.reopen");
        Assert.Equal(before, await Canon.StateAsync(kernel));
    }

    [Fact]
    public async Task A_plan_with_one_posting_into_a_closed_period_commits_none_of_its_steps()
    {
        // [SCENARIO] K8 with plan atomicity: the November step was fine, but the plan stops at the
        // October step and nothing commits.
        await using var kernel = await OctoberAndNovemberAsync();
        await kernel.GivenAsync(new ClosePeriod(Id(), Oct1));
        var before = await Canon.StateAsync(kernel);

        var result = await kernel.ExecuteAsync(new PostDocument(Id(), "D1", Nov5, 10m), new PostDocument(Id(), "D2", Oct15, 10m));

        Assert.False(result.Committed);
        Assert.Equal(PeriodErrorCodes.Closed, Assert.Single(result.Errors).Code);
        Assert.Equal(before, await Canon.StateAsync(kernel));
    }

    [Fact]
    public async Task A_soft_closed_period_accepts_only_the_listed_commands()
    {
        // [SCENARIO] #26: during closing, accountants soft-close a month so only adjustments (here the
        // listed ledger-test.post-document) may still post; anything else is refused period.soft-closed
        // with the suggestion to reopen.
        await using var kernel = await OctoberAndNovemberAsync();
        await kernel.GivenAsync(new SoftClosePeriod(Id(), Oct1, [LedgerModule.PostDocumentName]));
        var before = await Canon.StateAsync(kernel);

        var unlisted = await kernel.ExecuteAsync(new PostSplit(Id(), "S1", Oct15, Oct15, 10m));

        AssertPeriodRefusal(unlisted, PeriodErrorCodes.SoftClosed, "period.reopen");
        Assert.Equal(before, await Canon.StateAsync(kernel));

        var listed = await kernel.ExecuteAsync(new PostDocument(Id(), "D1", Oct15, 10m));
        Assert.True(listed.Committed, "A command listed on a soft-closed period may still post into it.");
    }

    [Fact]
    public async Task Once_a_company_has_periods_a_date_outside_all_of_them_is_refused_period_not_open()
    {
        // [SCENARIO] #26: with October and November defined, a December posting has no period; the
        // caller is pointed at period.open.
        await using var kernel = await OctoberAndNovemberAsync();
        var before = await Canon.StateAsync(kernel);

        var result = await kernel.ExecuteAsync(new PostDocument(Id(), "D1", new DateOnly(2026, 12, 5), 10m));

        AssertPeriodRefusal(result, PeriodErrorCodes.NotOpen, "period.open");
        Assert.Equal(before, await Canon.StateAsync(kernel));
    }

    [Fact]
    public async Task Commands_that_post_nothing_are_not_affected_by_closed_periods()
    {
        // [SCENARIO] #26: the period rule is about journal entries; master data and settings changes
        // still run when every period is closed.
        await using var kernel = await OctoberAndNovemberAsync();
        await kernel.GivenAsync(new ClosePeriod(Id(), Oct1), new ClosePeriod(Id(), Nov1));

        var result = await kernel.ExecuteAsync(new OpenAccount(Id(), "A1", "Alice"), new SetFee(Id(), 1m));

        Assert.True(result.Committed);
    }

    [Fact]
    public async Task Reopening_a_closed_period_makes_posting_possible_again()
    {
        // [SCENARIO] #26: period.reopen is the suggested way out of period.closed, so it must work.
        await using var kernel = await OctoberAndNovemberAsync();
        await kernel.GivenAsync(new ClosePeriod(Id(), Oct1), new ReopenPeriod(Id(), Oct1));

        var result = await kernel.ExecuteAsync(new PostDocument(Id(), "D1", Oct15, 10m));

        Assert.True(result.Committed);
    }

    [Fact]
    public async Task Periods_are_per_company()
    {
        // [SCENARIO] #26: closing October in one company does not restrict another company of the same
        // tenant, which has no periods at all.
        await using var kernel = await OctoberAndNovemberAsync();
        await kernel.GivenAsync(new ClosePeriod(Id(), Oct1));

        var result = await kernel.ExecuteAsync(OtherCompany(), new PostDocument(Id(), "OTHER-D1", Oct15, 10m));

        Assert.True(result.Committed);
    }

    // ---- period commands -----------------------------------------------------------------------

    [Fact]
    public async Task Period_commands_emit_their_events_to_the_company_calendar_and_fold_it_ordered_by_start()
    {
        // [SCENARIO] #26: the calendar is one stream per company, changed only by period.* commands;
        // its state lists the periods by start date with their status and allowed commands.
        await using var kernel = await factory.StartAsync(new LedgerModule());
        var calendar = Periods.Calendar(Ctx.Company);

        var opened = await kernel.ExecuteAsync(new OpenPeriod(Id(), Nov1, Nov30));
        await kernel.GivenAsync(new OpenPeriod(Id(), Oct1, Oct31));
        var softClosed = await kernel.ExecuteAsync(new SoftClosePeriod(Id(), Nov1, [LedgerModule.PostDocumentName]));
        var closed = await kernel.ExecuteAsync(new ClosePeriod(Id(), Oct1));

        Assert.Equal([new EmittedEvent(calendar, new PeriodOpened(Nov1, Nov30))], opened.Events);
        var softEvent = Assert.Single(softClosed.Events);
        Assert.Equal(calendar, softEvent.Stream);
        Assert.Equal(Canon.Json(new PeriodSoftClosed(Nov1, [LedgerModule.PostDocumentName])), Canon.Json(softEvent.Event));
        Assert.Equal([new EmittedEvent(calendar, new PeriodClosed(Oct1))], closed.Events);

        var expected = new PeriodCalendar(
        [
            new AccountingPeriod(Oct1, Oct31, PeriodStatus.Closed, []),
            new AccountingPeriod(Nov1, Nov30, PeriodStatus.SoftClosed, [LedgerModule.PostDocumentName]),
        ]);
        Assert.Equal(Canon.Json(expected), Canon.Json(await kernel.StateAsync<PeriodCalendar>(calendar)));
    }

    [Fact]
    public async Task Reopening_a_soft_closed_period_makes_it_open_with_no_allowed_commands()
    {
        // [SCENARIO] #26: reopen works on soft-closed as well as closed periods and clears the list.
        await using var kernel = await factory.StartAsync(new LedgerModule());
        await kernel.GivenAsync(new OpenPeriod(Id(), Oct1, Oct31), new SoftClosePeriod(Id(), Oct1, ["x.y"]));

        var result = await kernel.ExecuteAsync(new ReopenPeriod(Id(), Oct1));

        Assert.Equal([new EmittedEvent(Periods.Calendar(Ctx.Company), new PeriodReopened(Oct1))], result.Events);
        var expected = new PeriodCalendar([new AccountingPeriod(Oct1, Oct31, PeriodStatus.Open, [])]);
        Assert.Equal(Canon.Json(expected), Canon.Json(await kernel.StateAsync<PeriodCalendar>(Periods.Calendar(Ctx.Company))));
    }

    [Fact]
    public async Task Opening_a_period_that_ends_before_it_starts_is_refused()
    {
        // [SCENARIO] #26: period.invalid-range.
        await using var kernel = await factory.StartAsync(new LedgerModule());

        var result = await kernel.ExecuteAsync(new OpenPeriod(Id(), Oct31, Oct1));

        Assert.False(result.Committed);
        Assert.Equal(PeriodErrorCodes.InvalidRange, Assert.Single(result.Errors).Code);
    }

    [Fact]
    public async Task Opening_a_period_that_overlaps_another_is_refused_but_an_adjacent_one_is_not()
    {
        // [SCENARIO] #26: periods never overlap, otherwise a date would have two statuses. A period
        // starting the day after another ends does not overlap.
        await using var kernel = await factory.StartAsync(new LedgerModule());
        await kernel.GivenAsync(new OpenPeriod(Id(), Oct1, Oct31));

        var overlapping = await kernel.ExecuteAsync(new OpenPeriod(Id(), Oct15, Nov30));
        var sameEndDay = await kernel.ExecuteAsync(new OpenPeriod(Id(), Oct31, Nov30));
        var adjacent = await kernel.ExecuteAsync(new OpenPeriod(Id(), Nov1, Nov30));

        Assert.Equal(PeriodErrorCodes.Overlaps, Assert.Single(overlapping.Errors).Code);
        Assert.Equal(PeriodErrorCodes.Overlaps, Assert.Single(sameEndDay.Errors).Code);
        Assert.True(adjacent.Committed);
    }

    [Fact]
    public async Task Closing_soft_closing_or_reopening_a_date_no_period_starts_on_is_refused_period_not_found()
    {
        // [SCENARIO] #26: periods are addressed by their start date; 2 October starts none.
        await using var kernel = await factory.StartAsync(new LedgerModule());
        await kernel.GivenAsync(new OpenPeriod(Id(), Oct1, Oct31), new ClosePeriod(Id(), Oct1));
        var notAStart = new DateOnly(2026, 10, 2);

        var close = await kernel.ExecuteAsync(new ClosePeriod(Id(), notAStart));
        var softClose = await kernel.ExecuteAsync(new SoftClosePeriod(Id(), notAStart, []));
        var reopen = await kernel.ExecuteAsync(new ReopenPeriod(Id(), notAStart));

        Assert.Equal(PeriodErrorCodes.NotFound, Assert.Single(close.Errors).Code);
        Assert.Equal(PeriodErrorCodes.NotFound, Assert.Single(softClose.Errors).Code);
        Assert.Equal(PeriodErrorCodes.NotFound, Assert.Single(reopen.Errors).Code);
    }

    [Fact]
    public async Task Closing_a_closed_period_or_reopening_an_open_one_is_refused()
    {
        // [SCENARIO] #26: period.already-closed and period.already-open keep the calendar's history
        // free of no-op events.
        await using var kernel = await factory.StartAsync(new LedgerModule());
        await kernel.GivenAsync(new OpenPeriod(Id(), Oct1, Oct31), new OpenPeriod(Id(), Nov1, Nov30), new ClosePeriod(Id(), Oct1));

        var closeAgain = await kernel.ExecuteAsync(new ClosePeriod(Id(), Oct1));
        var reopenOpen = await kernel.ExecuteAsync(new ReopenPeriod(Id(), Nov1));

        Assert.Equal(PeriodErrorCodes.AlreadyClosed, Assert.Single(closeAgain.Errors).Code);
        Assert.Equal(PeriodErrorCodes.AlreadyOpen, Assert.Single(reopenOpen.Errors).Code);
    }

    // ---- compensation ------------------------------------------------------------------------

    [Fact]
    public async Task A_reversal_in_an_open_period_posts_on_the_original_date_and_restores_every_balance()
    {
        // [SCENARIO] #26 / design rule 4: corrections by reversal. The reversing entry mirrors the
        // original line by line, so every account is back to zero.
        await using var kernel = await OctoberAndNovemberAsync();
        await kernel.GivenAsync(new PostDocument(Id(), "D1", Oct15, 123.45m));

        var result = await kernel.ExecuteAsync(new ReverseDocument(Id(), "D1"));

        Assert.True(result.Committed);
        Assert.Equal(Oct15, Assert.Single(result.JournalEntries).PostingDate);
        Assert.All(Ledger.TrialBalance(await kernel.JournalAsync()), b => Assert.Equal(0m, b.Value));
        Assert.Equal(Oct15, (await kernel.StateAsync<LedgerDocument>(LedgerModule.Document("D1")))!.ReversedOn);
    }

    [Fact]
    public async Task A_reversal_of_an_entry_in_a_closed_period_posts_on_the_first_open_date_and_keeps_the_original_tax_date()
    {
        // [SCENARIO] #26: October is closed after D1 (posted 15 October, no tax date) and D2 (tax date
        // 10 October) were posted. Their reversals post on 1 November, the first open date, while each
        // line keeps its original tax date so the VAT return of October is corrected, not November's.
        await using var kernel = await OctoberAndNovemberAsync();
        var oct10 = new DateOnly(2026, 10, 10);
        await kernel.GivenAsync(
            new PostDocument(Id(), "D1", Oct15, 100m),
            new PostDocument(Id(), "D2", Oct15, 50m, oct10),
            new ClosePeriod(Id(), Oct1));

        var first = await kernel.ExecuteAsync(new ReverseDocument(Id(), "D1"));
        var second = await kernel.ExecuteAsync(new ReverseDocument(Id(), "D2"));

        var reversal1 = Assert.Single(first.JournalEntries);
        Assert.Equal(Nov1, reversal1.PostingDate);
        Assert.All(reversal1.Lines, l => Assert.Equal(Oct15, l.TaxDate));
        var reversal2 = Assert.Single(second.JournalEntries);
        Assert.Equal(Nov1, reversal2.PostingDate);
        Assert.All(reversal2.Lines, l => Assert.Equal(oct10, l.TaxDate));
        Assert.All(Ledger.TrialBalance(await kernel.JournalAsync()), b => Assert.Equal(0m, b.Value));
    }
}

public sealed class InMemoryPeriodScenarios() : PeriodScenarios(new InMemoryKernelFactory());

[Collection(PostgresCollectionDefinition.Name)]
public sealed class PostgresPeriodScenarios(PostgresServer server) : PeriodScenarios(new PostgresKernelFactory(server));
