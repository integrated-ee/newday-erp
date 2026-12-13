using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using NewDay.Modules.Sales;
using static NewDay.Modules.Projects.Tests.ProjectsTestData;

namespace NewDay.Modules.Projects.Tests;

/// <summary>
/// Spec services §12 (#297, J81–J89, J92, J93 in-process): the resource record shows its capacity this month and next,
/// computed on read from its calendar with the public holidays of the calendar's set, asked of the slot
/// <c>finance.public-holidays</c> over committed reads. The record read runs as the read surface runs it: the
/// in-memory kernel as state, read models and committed reads, with the read's today set on the scope. J90, J91 and
/// J93's logged warning are on the host (NewDay.Contracts.Tests ResourceCapacityWireTests).
/// </summary>
public sealed class ResourceCapacityTests
{
    private const string Part4 = "PART4";
    private const string Part3 = "PART3";
    private const string NoSet = "NOSET";
    private const string Half = "HALF";
    private const string T1Cal = "T1CAL";

    private static readonly Guid R3 = new("00000000-0000-4000-8000-0000000000a3");
    private static readonly Guid R4 = new("00000000-0000-4000-8000-0000000000a4");
    private static readonly Guid R5 = new("00000000-0000-4000-8000-0000000000a5");
    private static readonly Guid R6 = new("00000000-0000-4000-8000-0000000000a6");
    private static readonly Guid R7 = new("00000000-0000-4000-8000-0000000000a7");

    /// <summary>The read's today unless a row says otherwise (spec §12 givens).</summary>
    private static readonly DateOnly Dec13 = new(2026, 12, 13);

    private static readonly DayOfWeek[] MonTueWed = [DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday];

    private static CreateCalendar NewPart4() => new(Id(), Part4, "Part-time", MondayToFriday, 4m, EstonianHolidays.SetCode);

    private static CreateCalendar NewPart3() => new(Id(), Part3, "Three days", MonTueWed, 8m, EstonianHolidays.SetCode);

    private static CreateCalendar NewNoSet() => new(Id(), NoSet, "No holidays", MondayToFriday, 8m);

    private static CreateResource NewResource(Guid id, string name, string calendar) => new(Id(), id, name, 30.00m, 80.00m, calendar);

    // ---- reading ----------------------------------------------------------------------------------------------------

    /// <summary>A record row as the spec writes it: {from, to, workingDays, publicHolidays, companyDaysOff, hours}.</summary>
    private static (DateOnly From, DateOnly To, int Days, int Holidays, int DaysOff, decimal Hours) Row(string from, string to, int days, int holidays, int daysOff, decimal hours) =>
        (Day(from), Day(to), days, holidays, daysOff, hours);

    private static (DateOnly From, DateOnly To, int Days, int Holidays, int DaysOff, decimal Hours)[] Rows(ResourceView view)
    {
        Assert.NotNull(view.Capacity);
        return [.. view.Capacity.Select(r => (r.From, r.To, r.WorkingDays, r.PublicHolidays, r.CompanyDaysOff, r.Hours))];
    }

    private static void AssertCapacity(ResourceView view, string? holidaySet, params (DateOnly From, DateOnly To, int Days, int Holidays, int DaysOff, decimal Hours)[] expected)
    {
        Assert.Null(view.CapacityProblem);
        Assert.Equal(holidaySet, view.HolidaySet);
        Assert.Equal(expected, Rows(view));
    }

    private static void AssertNoCapacity(ResourceView view, ResourceCapacityProblem problem, string? holidaySet)
    {
        Assert.Equal(problem, view.CapacityProblem);
        Assert.NotNull(view.Capacity);
        Assert.Empty(view.Capacity);
        Assert.Equal(holidaySet, view.HolidaySet);
    }

    /// <summary>The scope the read surface builds: the kernel as state, read models and committed reads (Tallinn).</summary>
    private static ReadScope Scope(InMemoryKernel kernel, DateOnly today) =>
        new(TestContexts.Default.Tenant, Company, kernel, kernel, new ExplainService(kernel.Catalog, kernel))
        {
            Today = today,
            TimeZone = "Europe/Tallinn",
            Committed = kernel,
        };

    /// <summary>A scope with no committed reads anywhere: neither set, nor the state store, the read models or services.</summary>
    private static ReadScope ScopeWithoutCommittedReads(InMemoryKernel kernel, DateOnly today)
    {
        var plain = new PlainStores(kernel);
        return new ReadScope(TestContexts.Default.Tenant, Company, plain, plain, new ExplainService(kernel.Catalog, kernel)) { Today = today, TimeZone = "Europe/Tallinn" };
    }

    private static RecordReadDefinition Reader(InMemoryKernel kernel) => Assert.Single(kernel.Catalog.RecordReads, r => r.Entity == ProjectReadNames.Resource);

    private static async Task<(RecordSnapshot Snapshot, ResourceView View)> ReadAsync(InMemoryKernel kernel, ReadScope scope, Guid resource)
    {
        var snapshot = await Reader(kernel).Read(scope, resource.ToString("D"), Ct);
        Assert.NotNull(snapshot);
        return (snapshot, Assert.IsType<ResourceView>(snapshot.Values));
    }

    private static async Task<ResourceView> ViewAsync(InMemoryKernel kernel, Guid resource, DateOnly today) =>
        (await ReadAsync(kernel, Scope(kernel, today), resource)).View;

    /// <summary>J66's fields of R1 as created (NewR1): calendar STANDARD, 30.00 / 80.00 today, the creation price row.</summary>
    private static void AssertR1AsJ66(ResourceView view, string calendar = Standard)
    {
        Assert.Equal(R1.ToString("D"), view.ResourceId);
        Assert.Equal(R1Name, view.Name);
        Assert.Equal(calendar, view.CalendarCode);
        Assert.Equal(30.00m, view.UnitCost);
        Assert.Equal(80.00m, view.UnitPrice);
        var price = Assert.Single(view.Prices);
        Assert.Equal(((DateOnly?)null, 30.00m, 80.00m), (price.ValidFrom, price.UnitCost, price.UnitPrice));
    }

    // ==== J81 ==========================================================================================================

    [Fact]
    public async Task J81_R1_on_STANDARD_shows_December_and_January_with_the_Estonian_holidays_and_set_EE()
    {
        // [SCENARIO] J81: today 13 Dec 2026 -> December {21, 2 (24 and 25 Dec; 26 Dec is a Saturday), 0, 168.00} and
        // January 2027 {20, 1 (1 Jan), 0, 160.00}; holidaySet EE; no problem. The rest as J66.
        var kernel = NewKernel();

        var (snapshot, view) = await ReadAsync(kernel, Scope(kernel, Dec13), R1);

        AssertCapacity(
            view,
            EstonianHolidays.SetCode,
            Row("2026-12-01", "2026-12-31", 21, 2, 0, 168.00m),
            Row("2027-01-01", "2027-01-31", 20, 1, 0, 160.00m));
        AssertR1AsJ66(view);
        Assert.Equal(1L, snapshot.Version);
        Assert.Equal(1L, Resource(kernel, R1)!.Version);
    }

    [Fact]
    public async Task J81_a_blocked_R1_shows_the_same_capacity()
    {
        // [SCENARIO] J81: blocking is about new entries, not about what the calendar makes available.
        var kernel = NewKernel(new UpdateResource(Id(), R1, Blocked: true));

        var view = await ViewAsync(kernel, R1, Dec13);

        Assert.True(view.Blocked);
        AssertCapacity(
            view,
            EstonianHolidays.SetCode,
            Row("2026-12-01", "2026-12-31", 21, 2, 0, 168.00m),
            Row("2027-01-01", "2027-01-31", 20, 1, 0, 160.00m));
    }

    [Fact]
    public async Task J81_an_unknown_resource_is_still_not_found()
    {
        // §12 "How the read works" step 1: no resource -> the record is not found, as today (no capacity of nothing).
        var kernel = NewKernel();

        var snapshot = await Reader(kernel).Read(Scope(kernel, Dec13), Guid.NewGuid().ToString("D"), Ct);

        Assert.Null(snapshot);
    }

    [Fact]
    public async Task J81_committed_reads_found_through_the_state_store_also_give_the_capacity()
    {
        // §12 step 2: committed reads come from ReadScope.Committed, else the state store when it is the kernel (as the
        // other reads that ask slots do). The scope of the in-process read in PG14 has no Committed but the kernel as State.
        var kernel = NewKernel();
        var scope = new ReadScope(TestContexts.Default.Tenant, Company, kernel, kernel, new ExplainService(kernel.Catalog, kernel)) { Today = Dec13 };

        var (_, view) = await ReadAsync(kernel, scope, R1);

        AssertCapacity(
            view,
            EstonianHolidays.SetCode,
            Row("2026-12-01", "2026-12-31", 21, 2, 0, 168.00m),
            Row("2027-01-01", "2027-01-31", 20, 1, 0, 160.00m));
    }

    // ==== J82 ==========================================================================================================

    [Fact]
    public async Task J82_today_in_January_March_and_June_2027_shows_that_month_and_the_next()
    {
        // [SCENARIO] J82: 24 Feb is a Wednesday; Good Friday 26 Mar 2027 counts, Easter Sunday does not; 23 and 24 Jun.
        var kernel = NewKernel();

        AssertCapacity(
            await ViewAsync(kernel, R1, new DateOnly(2027, 1, 20)),
            EstonianHolidays.SetCode,
            Row("2027-01-01", "2027-01-31", 20, 1, 0, 160.00m),
            Row("2027-02-01", "2027-02-28", 19, 1, 0, 152.00m));
        AssertCapacity(
            await ViewAsync(kernel, R1, new DateOnly(2027, 3, 10)),
            EstonianHolidays.SetCode,
            Row("2027-03-01", "2027-03-31", 22, 1, 0, 176.00m),
            Row("2027-04-01", "2027-04-30", 22, 0, 0, 176.00m));
        AssertCapacity(
            await ViewAsync(kernel, R1, new DateOnly(2027, 6, 15)),
            EstonianHolidays.SetCode,
            Row("2027-06-01", "2027-06-30", 20, 2, 0, 160.00m),
            Row("2027-07-01", "2027-07-31", 22, 0, 0, 176.00m));
    }

    [Theory]
    [InlineData("2026-12-01")]
    [InlineData("2026-12-31")]
    public async Task J82_the_first_and_the_last_day_of_a_month_belong_to_that_month(string today)
    {
        // The month window's edges: 1 Dec and 31 Dec both read December and January (not November, not February).
        var kernel = NewKernel();

        var view = await ViewAsync(kernel, R1, Day(today));

        Assert.Equal([Day("2026-12-01"), Day("2027-01-01")], view.Capacity!.Select(r => r.From).ToArray());
        Assert.Equal([Day("2026-12-31"), Day("2027-01-31")], view.Capacity!.Select(r => r.To).ToArray());
    }

    // ==== J83 ==========================================================================================================

    [Fact]
    public async Task J83_holidays_on_a_weekend_take_nothing_away_and_no_substitute_day_is_added()
    {
        // [SCENARIO] J83: 1 May 2027 is a Saturday and Pentecost (16 May) a Sunday: May equals NOSET's May. December 2026
        // has publicHolidays 2, not 3, because 26 Dec is a Saturday.
        var kernel = NewKernel(NewNoSet(), NewResource(R5, "No holidays person", NoSet));

        var april = await ViewAsync(kernel, R1, new DateOnly(2027, 4, 15));
        AssertCapacity(
            april,
            EstonianHolidays.SetCode,
            Row("2027-04-01", "2027-04-30", 22, 0, 0, 176.00m),
            Row("2027-05-01", "2027-05-31", 21, 0, 0, 168.00m));
        var noSetMay = (await ViewAsync(kernel, R5, new DateOnly(2027, 4, 15))).Capacity![1];
        Assert.Equal(noSetMay, april.Capacity![1]);

        var december = (await ViewAsync(kernel, R1, Dec13)).Capacity![0];
        Assert.Equal(2, december.PublicHolidays);
        Assert.Equal(21, december.WorkingDays);
    }

    // ==== J84 ==========================================================================================================

    [Fact]
    public async Task J84_a_company_day_off_counts_once_and_never_on_a_public_holiday_or_a_weekend()
    {
        // [SCENARIO] J84: [31 Dec] -> {20, 2, 1, 160.00} (J4); [24 Dec] -> {21, 2, 0, 168.00}: a day that is both a
        // public holiday and a non-working day counts once, as a public holiday; [27 Dec] (Sunday) -> {21, 2, 0, 168.00}.
        var kernel = NewKernel(new UpdateCalendar(Id(), Standard, NonWorkingDays: [Dec31]));
        Assert.Equal(
            Row("2026-12-01", "2026-12-31", 20, 2, 1, 160.00m),
            Rows(await ViewAsync(kernel, R1, Dec13))[0]);

        Run(kernel, new UpdateCalendar(Id(), Standard, NonWorkingDays: [new DateOnly(2026, 12, 24)]));
        Assert.Equal(
            Row("2026-12-01", "2026-12-31", 21, 2, 0, 168.00m),
            Rows(await ViewAsync(kernel, R1, Dec13))[0]);

        Run(kernel, new UpdateCalendar(Id(), Standard, NonWorkingDays: [new DateOnly(2026, 12, 27)]));
        Assert.Equal(
            Row("2026-12-01", "2026-12-31", 21, 2, 0, 168.00m),
            Rows(await ViewAsync(kernel, R1, Dec13))[0]);
    }

    [Fact]
    public async Task J84_a_company_day_off_in_next_month_counts_in_next_month_only()
    {
        // The non-working day is placed in the month it falls in: 4 Jan 2027 (Monday) takes a day from January, not December.
        var kernel = NewKernel(new UpdateCalendar(Id(), Standard, NonWorkingDays: [new DateOnly(2027, 1, 4)]));

        AssertCapacity(
            await ViewAsync(kernel, R1, Dec13),
            EstonianHolidays.SetCode,
            Row("2026-12-01", "2026-12-31", 21, 2, 0, 168.00m),
            Row("2027-01-01", "2027-01-31", 19, 1, 1, 152.00m));
    }

    // ==== J85 ==========================================================================================================

    [Fact]
    public async Task J85_hours_per_day_and_working_weekdays_come_from_the_calendar()
    {
        // [SCENARIO] J85: R3 on PART4 (Mon–Fri, 4 h); R4 on PART3 (Mon, Tue, Wed, 8 h) with today 20 Jan 2027: 1 Jan is a
        // Friday, not a PART3 day, so it takes nothing away; a Mon–Fri 7.5 h calendar: December 157.50.
        var kernel = NewKernel(
            NewPart4(),
            NewPart3(),
            new CreateCalendar(Id(), Half, "Seven and a half", MondayToFriday, 7.5m, EstonianHolidays.SetCode),
            NewResource(R3, "Part-timer", Part4),
            NewResource(R4, "Three-dayer", Part3),
            NewResource(R7, "Seven-and-a-halfer", Half));

        AssertCapacity(
            await ViewAsync(kernel, R3, Dec13),
            EstonianHolidays.SetCode,
            Row("2026-12-01", "2026-12-31", 21, 2, 0, 84.00m),
            Row("2027-01-01", "2027-01-31", 20, 1, 0, 80.00m));
        AssertCapacity(
            await ViewAsync(kernel, R4, new DateOnly(2027, 1, 20)),
            EstonianHolidays.SetCode,
            Row("2027-01-01", "2027-01-31", 12, 0, 0, 96.00m),
            Row("2027-02-01", "2027-02-28", 11, 1, 0, 88.00m));
        var half = await ViewAsync(kernel, R7, Dec13);
        Assert.Equal(Row("2026-12-01", "2026-12-31", 21, 2, 0, 157.50m), Rows(half)[0]);
    }

    [Fact]
    public async Task J85_PART3_counts_a_holiday_on_a_Wednesday_and_not_on_a_Thursday_or_Friday()
    {
        // publicHolidays counts only holidays on a working weekday of the calendar: December 2026 on PART3 has 24 Dec
        // (Thu) and 25 Dec (Fri), neither a PART3 day, so 0; June 2027 has 23 Jun (Wed, counts) and 24 Jun (Thu, not).
        var kernel = NewKernel(NewPart3(), NewResource(R4, "Three-dayer", Part3));

        Assert.Equal(Row("2026-12-01", "2026-12-31", 14, 0, 0, 112.00m), Rows(await ViewAsync(kernel, R4, Dec13))[0]);
        Assert.Equal(Row("2027-06-01", "2027-06-30", 13, 1, 0, 104.00m), Rows(await ViewAsync(kernel, R4, new DateOnly(2027, 6, 1)))[0]);
    }

    // ==== J86 ==========================================================================================================

    [Fact]
    public async Task J86_calendar_and_resource_changes_show_on_the_next_read_for_whole_months()
    {
        // [SCENARIO] J86: each change shows on the next read; nothing is rebuilt or cached. A calendar change in mid-month
        // applies to the whole of both months (decision 25), and the resource's record version does not move with it.
        var kernel = NewKernel(NewPart4());
        var before = await ViewAsync(kernel, R1, Dec13);
        Assert.Equal(168.00m, before.Capacity![0].Hours);

        Run(kernel, new UpdateCalendar(Id(), Standard, HoursPerDay: 6m));
        Assert.Equal(2L, Calendar(kernel)!.Version);
        var (snapshot, sixHours) = await ReadAsync(kernel, Scope(kernel, Dec13), R1);
        AssertCapacity(
            sixHours,
            EstonianHolidays.SetCode,
            Row("2026-12-01", "2026-12-31", 21, 2, 0, 126.00m),
            Row("2027-01-01", "2027-01-31", 20, 1, 0, 120.00m));
        Assert.Equal(1L, snapshot.Version);

        Run(kernel, new UpdateCalendar(Id(), Standard, NonWorkingDays: [new DateOnly(2026, 12, 28)]));
        Assert.Equal(3L, Calendar(kernel)!.Version);
        Assert.Equal(Row("2026-12-01", "2026-12-31", 20, 2, 1, 120.00m), Rows(await ViewAsync(kernel, R1, Dec13))[0]);

        Run(kernel, new UpdateResource(Id(), R1, CalendarCode: Part4));
        var (moved, onPart4) = await ReadAsync(kernel, Scope(kernel, Dec13), R1);
        Assert.Equal(2L, moved.Version);
        Assert.Equal(Part4, onPart4.CalendarCode);
        AssertCapacity(
            onPart4,
            EstonianHolidays.SetCode,
            Row("2026-12-01", "2026-12-31", 21, 2, 0, 84.00m),
            Row("2027-01-01", "2027-01-31", 20, 1, 0, 80.00m));

        Run(kernel, new UpdateCalendar(Id(), Part4, HolidaySet: Optional.Of((string?)null)));
        AssertCapacity(
            await ViewAsync(kernel, R1, Dec13),
            null,
            Row("2026-12-01", "2026-12-31", 23, 0, 0, 92.00m),
            Row("2027-01-01", "2027-01-31", 21, 0, 0, 84.00m));
    }

    // ==== J87 ==========================================================================================================

    [Fact]
    public async Task J87_a_calendar_without_a_set_shows_its_capacity_with_no_holidays_and_no_problem()
    {
        // [SCENARIO] J87: R5 on NOSET -> December {23, 0, 0, 184.00} (J4's 184 h), January {21, 0, 0, 168.00};
        // holidaySet null; capacityProblem null.
        var kernel = NewKernel(NewNoSet(), NewResource(R5, "No holidays person", NoSet));

        AssertCapacity(
            await ViewAsync(kernel, R5, Dec13),
            null,
            Row("2026-12-01", "2026-12-31", 23, 0, 0, 184.00m),
            Row("2027-01-01", "2027-01-31", 21, 0, 0, 168.00m));
    }

    [Fact]
    public async Task J87_on_a_host_with_no_localization_module_a_calendar_without_a_set_still_shows_its_capacity()
    {
        // [SCENARIO] J87: on a host with no holiday provider every calendar is like NOSET (a set is refused, J2), and its
        // capacity needs no slot.
        IModule[] modules = [new FinanceModule(), new SalesModule(), new ProjectsModule()];
        var kernel = new InMemoryKernel(ModuleCatalog.Build(modules));
        Given(kernel, TestContexts.Default, NewCompany(), NewNoSet(), NewResource(R5, "No holidays person", NoSet));

        AssertCapacity(
            await ViewAsync(kernel, R5, Dec13),
            null,
            Row("2026-12-01", "2026-12-31", 23, 0, 0, 184.00m),
            Row("2027-01-01", "2027-01-31", 21, 0, 0, 168.00m));
    }

    [Fact]
    public async Task J87_a_company_that_did_not_apply_the_Estonian_pack_may_name_set_EE_and_gets_J81()
    {
        // [SCENARIO] J87: the holidays come from the set the calendar names, not from the pack the company applied.
        var kernel = new InMemoryKernel(ModuleCatalog.Build(AllModules()));
        Given(kernel, TestContexts.Default, NewCompany(), NewCalendar(), NewR1());

        AssertCapacity(
            await ViewAsync(kernel, R1, Dec13),
            EstonianHolidays.SetCode,
            Row("2026-12-01", "2026-12-31", 21, 2, 0, 168.00m),
            Row("2027-01-01", "2027-01-31", 20, 1, 0, 160.00m));
    }

    // ==== J88 ==========================================================================================================

    /// <summary>T1's holiday: Friday 20 Nov 2026. The test module answers T1 for every year up to 2026 and null after.</summary>
    private static readonly DateOnly T1Holiday = new(2026, 11, 20);

    private static (InMemoryKernel Kernel, TestHolidaySetModule T1) T1Kernel()
    {
        var t1 = new TestHolidaySetModule("T1", lastYear: 2026, [T1Holiday]);
        var kernel = NewKernel(
            [.. AllModules(), t1],
            new CreateCalendar(Id(), T1Cal, "T1 week", MondayToFriday, 8m, "T1"),
            NewResource(R6, "T1 person", T1Cal));
        return (kernel, t1);
    }

    [Fact]
    public async Task J88_both_months_in_years_the_set_answers_are_shown()
    {
        // [SCENARIO] J88: 13 Nov 2026 -> November and December 2026, both answered: November loses Friday 20 Nov.
        var (kernel, _) = T1Kernel();

        AssertCapacity(
            await ViewAsync(kernel, R6, new DateOnly(2026, 11, 13)),
            "T1",
            Row("2026-11-01", "2026-11-30", 20, 1, 0, 160.00m),
            Row("2026-12-01", "2026-12-31", 23, 0, 0, 184.00m));
    }

    [Fact]
    public async Task J88_a_year_the_set_does_not_answer_shows_no_capacity_rather_than_one_without_holidays()
    {
        // [SCENARIO] J88: 13 Dec 2026 -> January 2027 is not answered: capacity [], holidays-unavailable, holidaySet T1;
        // the record still opens with its prices and calendar (decision 24: no capacity rather than a wrong one).
        var (kernel, _) = T1Kernel();

        var (snapshot, view) = await ReadAsync(kernel, Scope(kernel, Dec13), R6);

        AssertNoCapacity(view, ResourceCapacityProblem.HolidaysUnavailable, "T1");
        Assert.Equal(T1Cal, view.CalendarCode);
        Assert.Equal((30.00m, 80.00m), (view.UnitCost, view.UnitPrice));
        Assert.Single(view.Prices);
        Assert.Equal(1L, snapshot.Version);
    }

    [Fact]
    public async Task J88_a_set_whose_module_is_no_longer_installed_shows_holidays_unavailable()
    {
        // [SCENARIO] J88: the same holds for a calendar whose set no installed module answers any more (as EE on a host
        // where Localization.EE is no longer installed): the slot answers null for both years.
        var (kernel, t1) = T1Kernel();
        t1.Installed = false;

        AssertNoCapacity(await ViewAsync(kernel, R6, new DateOnly(2026, 11, 13)), ResourceCapacityProblem.HolidaysUnavailable, "T1");
    }

    [Fact]
    public async Task J88_a_read_scope_without_committed_reads_shows_no_capacity_for_a_calendar_with_a_set()
    {
        // [SCENARIO] J88, §12 step 3: without committed reads the slot cannot be asked, so a calendar with a set gives
        // holidays-unavailable (the calendar comes from scope.State and its set is shown).
        var kernel = NewKernel();

        var (_, view) = await ReadAsync(kernel, ScopeWithoutCommittedReads(kernel, Dec13), R1);

        AssertNoCapacity(view, ResourceCapacityProblem.HolidaysUnavailable, EstonianHolidays.SetCode);
        AssertR1AsJ66(view);
    }

    [Fact]
    public async Task J88_a_calendar_without_a_set_needs_no_slot_and_is_shown_without_committed_reads()
    {
        // [SCENARIO] J88: "A calendar without a set needs no slot and is always shown" (§12 step 3).
        var kernel = NewKernel(NewNoSet(), NewResource(R5, "No holidays person", NoSet));

        var (_, view) = await ReadAsync(kernel, ScopeWithoutCommittedReads(kernel, Dec13), R5);

        AssertCapacity(
            view,
            null,
            Row("2026-12-01", "2026-12-31", 23, 0, 0, 184.00m),
            Row("2027-01-01", "2027-01-31", 21, 0, 0, 168.00m));
    }

    // ==== J89 ==========================================================================================================

    [Fact]
    public async Task J89_a_resource_whose_calendar_has_no_record_opens_with_calendar_not_found()
    {
        // [SCENARIO] J89: seeded state (no command produces it): R1 names GONE. 200; prices and the other fields as J66;
        // capacity []; calendar-not-found; holidaySet null.
        var kernel = NewKernel([.. AllModules(), new PatchCalendarModule()], new PatchResourceCalendar(Id(), R1, "GONE"));

        var (snapshot, view) = await ReadAsync(kernel, Scope(kernel, Dec13), R1);

        AssertNoCapacity(view, ResourceCapacityProblem.CalendarNotFound, null);
        AssertR1AsJ66(view, calendar: "GONE");
        Assert.Equal(2L, snapshot.Version);
    }

    [Fact]
    public async Task J89_without_committed_reads_a_missing_calendar_is_calendar_not_found_too()
    {
        // §12 step 3: without committed reads the calendar comes from scope.State; missing -> calendar-not-found.
        var kernel = NewKernel([.. AllModules(), new PatchCalendarModule()], new PatchResourceCalendar(Id(), R1, "GONE"));

        var (_, view) = await ReadAsync(kernel, ScopeWithoutCommittedReads(kernel, Dec13), R1);

        AssertNoCapacity(view, ResourceCapacityProblem.CalendarNotFound, null);
    }

    // ==== J92 ==========================================================================================================

    [Fact]
    public async Task J92_two_reads_at_the_same_today_give_the_same_rows_and_write_nothing()
    {
        // [SCENARIO] J92: no event, record version or audit record from a read.
        var kernel = NewKernel();
        var before = Snapshot(kernel);
        var logBefore = kernel.Log.Count;
        var auditBefore = kernel.Audit.Count;

        var (first, firstView) = await ReadAsync(kernel, Scope(kernel, Dec13), R1);
        var (second, secondView) = await ReadAsync(kernel, Scope(kernel, Dec13), R1);

        Assert.Equal(Json(firstView.Capacity), Json(secondView.Capacity));
        Assert.Equal(2, firstView.Capacity!.Count);
        Assert.Equal((1L, 1L), (first.Version, second.Version));
        Assert.Equal(before, Snapshot(kernel));
        Assert.Equal((logBefore, auditBefore), (kernel.Log.Count, kernel.Audit.Count));
        Assert.Equal(1L, Resource(kernel, R1)!.Version);
        Assert.Equal(1L, Calendar(kernel)!.Version);
    }

    [Fact]
    public void J92_the_resource_record_actions_keep_exactly_their_prefill_maps()
    {
        // [SCENARIO] J92: Edit and Set price prefill nothing of the capacity.
        var reader = Reader(NewKernel());

        var update = Assert.Single(reader.Actions, a => a.Command == "resource.update");
        var setPrice = Assert.Single(reader.Actions, a => a.Command == "resource.set-price");

        Assert.Equal(
            new SortedDictionary<string, string>(StringComparer.Ordinal)
            {
                ["calendarCode"] = "calendarCode",
                ["expectedVersion"] = "$version",
                ["name"] = "name",
                ["postingGroup"] = "postingGroup",
                ["resourceId"] = "$self",
                ["roleCode"] = "roleCode",
            },
            new SortedDictionary<string, string>(update.Prefill.ToDictionary(), StringComparer.Ordinal));
        Assert.Equal(
            new SortedDictionary<string, string>(StringComparer.Ordinal) { ["resourceId"] = "$self", ["validFrom"] = "$today" },
            new SortedDictionary<string, string>(setPrice.Prefill.ToDictionary(), StringComparer.Ordinal));
    }

    [Fact]
    public void J92_no_command_and_no_projects_or_calendar_state_carries_capacity()
    {
        // [SCENARIO] J92: capacity is shown, never decided on: no command record and no state type (ResourceState,
        // CalendarState, every projects.* state) has a capacity member, so no posting, costing or numbering can use it.
        var catalog = ModuleCatalog.Build(AllModules());
        var states = catalog.Projections.Concat(catalog.Records).Concat(catalog.SyncProjections)
            .Where(c => c.Key.StartsWith("projects.", StringComparison.Ordinal) || c.Key == FinanceStreams.CalendarCategory)
            .Select(c => c.Value)
            .ToArray();
        Assert.Contains(typeof(ResourceState), states);
        Assert.Contains(typeof(CalendarState), states);

        foreach (var type in catalog.Commands.Keys.Concat(states))
        {
            foreach (var (path, memberType) in Members(type))
            {
                Assert.False(
                    memberType == typeof(ResourceCapacityView) || memberType == typeof(ResourceCapacityProblem),
                    $"{type.Name}.{path} is of a capacity type.");
                if (type.Namespace is "NewDay.Modules.Projects" || states.Contains(type))
                {
                    Assert.DoesNotContain("capacity", path, StringComparison.OrdinalIgnoreCase);
                }
            }
        }
    }

    /// <summary>Every public property of a type and of the record types it holds (lists unwrapped), by dotted path.</summary>
    private static IEnumerable<(string Path, Type Type)> Members(Type type, string prefix = "", HashSet<Type>? seen = null)
    {
        seen ??= [];
        if (!seen.Add(type))
        {
            yield break;
        }

        foreach (var property in type.GetProperties(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance))
        {
            var memberType = Nullable.GetUnderlyingType(property.PropertyType) ?? property.PropertyType;
            if (memberType.IsGenericType && memberType.GetGenericArguments() is [var element] && typeof(System.Collections.IEnumerable).IsAssignableFrom(memberType))
            {
                memberType = Nullable.GetUnderlyingType(element) ?? element;
            }

            var path = prefix + property.Name;
            yield return (path, memberType);
            if (memberType.Namespace?.StartsWith("NewDay.", StringComparison.Ordinal) == true && memberType.IsClass)
            {
                foreach (var nested in Members(memberType, path + ".", seen))
                {
                    yield return nested;
                }
            }
        }
    }

    // ==== J93 (in-process; the logged warning is on the host) =========================================================

    [Fact]
    public async Task J93_a_throwing_holiday_provider_never_fails_the_read_it_shows_holidays_unavailable()
    {
        // [SCENARIO] J93: a module on finance.public-holidays that throws for set EE -> 200, prices and the rest as J66,
        // capacity [], holidays-unavailable, holidaySet EE (the calendar was read).
        var thrower = new ThrowingHolidaysModule();
        var kernel = NewKernel([.. AllModules(), thrower]);
        thrower.Armed = true;

        var (snapshot, view) = await ReadAsync(kernel, Scope(kernel, Dec13), R1);

        AssertNoCapacity(view, ResourceCapacityProblem.HolidaysUnavailable, EstonianHolidays.SetCode);
        AssertR1AsJ66(view);
        Assert.Equal(1L, snapshot.Version);
    }

    [Fact]
    public async Task J93_throwing_committed_reads_show_holidays_unavailable_and_no_set_when_the_calendar_was_not_read()
    {
        // [SCENARIO] J93: committed reads that throw -> the same, except holidaySet null (the calendar was not read).
        var kernel = NewKernel();
        var scope = Scope(kernel, Dec13) with { Committed = new ThrowingCommittedReads(new InvalidOperationException("The committed read failed (test).")) };

        var (_, view) = await ReadAsync(kernel, scope, R1);

        AssertNoCapacity(view, ResourceCapacityProblem.HolidaysUnavailable, null);
        AssertR1AsJ66(view);
    }

    [Fact]
    public async Task J93_a_cancelled_read_is_cancelled_not_answered()
    {
        // [SCENARIO] J93: OperationCanceledException is rethrown, never turned into holidays-unavailable.
        var kernel = NewKernel();
        var scope = Scope(kernel, Dec13) with { Committed = new ThrowingCommittedReads(new OperationCanceledException("Cancelled (test).")) };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Reader(kernel).Read(scope, R1.ToString("D"), Ct));
    }

    // ---- test doubles -----------------------------------------------------------------------------------------------

    /// <summary>The kernel's state and read models without its committed reads (a store that is not the kernel).</summary>
    private sealed class PlainStores(InMemoryKernel kernel) : IStateStore, IReadModelStore
    {
        private IStateStore State => kernel;

        private IReadModelStore Models => kernel;

        public Task<StateRow?> GetStateAsync(TenantId tenant, StreamId stream, CancellationToken cancellationToken = default) =>
            State.GetStateAsync(tenant, stream, cancellationToken);

        public Task<IReadOnlyList<StateRow>> ListStatesAsync(TenantId tenant, string category, string keyPrefix, string? after, int limit, CancellationToken cancellationToken = default) =>
            State.ListStatesAsync(tenant, category, keyPrefix, after, limit, cancellationToken);

        public Task<IReadOnlyList<ListIndexRow>> ListIndexAsync(TenantId tenant, ListIndexRead read, CancellationToken cancellationToken = default) =>
            State.ListIndexAsync(tenant, read, cancellationToken);

        public Task<long?> LastNumberAsync(TenantId tenant, CompanyId company, string series, CancellationToken cancellationToken = default) =>
            State.LastNumberAsync(tenant, company, series, cancellationToken);

        public Task<TRow?> GetAsync<TRow>(string model, string key, CancellationToken cancellationToken = default)
            where TRow : class => Models.GetAsync<TRow>(model, key, cancellationToken);

        public Task<IReadOnlyList<ReadModelRow<TRow>>> ListAsync<TRow>(string model, string? after = null, int limit = 100, CancellationToken cancellationToken = default)
            where TRow : class => Models.ListAsync<TRow>(model, after, limit, cancellationToken);

        public Task<ReadModelStatus> StatusAsync(string model, CancellationToken cancellationToken = default) => Models.StatusAsync(model, cancellationToken);
    }

    /// <summary>Committed reads that always throw <paramref name="exception"/>.</summary>
    private sealed class ThrowingCommittedReads(Exception exception) : ICommittedReads
    {
        public Task<T> ReadCommittedAsync<T>(CommandContext context, Func<IReadContext, T> read, CancellationToken cancellationToken = default) => throw exception;
    }

    [ContractName("test.patch-resource-calendar")]
    private sealed record PatchResourceCalendar(Guid CommandId, Guid ResourceId, string CalendarCode) : Command(CommandId);

    /// <summary>Seeds J89's state: a resource naming a calendar that has no record (no real command can).</summary>
    private sealed class PatchCalendarModule : IModule
    {
        public string Name => "test-patch-resource-calendar";

        public void Register(IModuleBuilder builder) =>
            builder.Handle<PatchResourceCalendar>((c, reads) =>
            {
                var stream = ProjectStreams.Resource(reads.Context.Company, c.ResourceId);
                var current = reads.Get<ResourceState>(stream)!;
                return Decision.Save(stream, current with { CalendarCode = c.CalendarCode, Version = current.Version + 1 });
            });
    }
}

/// <summary>
/// A test module on <c>finance.public-holidays</c> (spec services J88): answers its set for every year up to
/// <c>lastYear</c> with the given dates of that year, and null after; passes other sets on. <see cref="Installed"/> false
/// makes it answer as if it were not installed.
/// </summary>
public sealed class TestHolidaySetModule(string set, int lastYear, IReadOnlyList<DateOnly> holidays) : IModule
{
    public string Set { get; } = set;

    public int LastYear { get; } = lastYear;

    public IReadOnlyList<DateOnly> Holidays { get; } = holidays;

    public bool Installed { get; set; } = true;

    public string Name => "testholidays";

    public void Register(IModuleBuilder builder) => builder.Provide(WorkingCalendars.PublicHolidays, new Provider(this));

    private sealed class Provider(TestHolidaySetModule owner) : IChainedProvider<PublicHolidayRequest, IReadOnlyList<PublicHoliday>?>
    {
        public IReadOnlyList<PublicHoliday>? Provide(PublicHolidayRequest request, IReadOnlyList<PublicHoliday>? previous, IReadContext reads)
        {
            if (!owner.Installed || request.HolidaySet != owner.Set)
            {
                return previous;
            }

            return request.Year <= owner.LastYear ? [.. owner.Holidays.Where(d => d.Year == request.Year).Select(d => new PublicHoliday(d, "Test holiday"))] : null;
        }
    }
}

/// <summary>A test module on <c>finance.public-holidays</c> that throws for set EE once <see cref="Armed"/> (spec services J93).</summary>
public sealed class ThrowingHolidaysModule : IModule
{
    public bool Armed { get; set; }

    public string Name => "throwingholidays";

    public void Register(IModuleBuilder builder) => builder.Provide(WorkingCalendars.PublicHolidays, new Thrower(this));

    private sealed class Thrower(ThrowingHolidaysModule owner) : IChainedProvider<PublicHolidayRequest, IReadOnlyList<PublicHoliday>?>
    {
        public IReadOnlyList<PublicHoliday>? Provide(PublicHolidayRequest request, IReadOnlyList<PublicHoliday>? previous, IReadContext reads) =>
            owner.Armed && request.HolidaySet == EstonianHolidays.SetCode
                ? throw new InvalidOperationException("The holiday provider failed (test).")
                : previous;
    }
}
