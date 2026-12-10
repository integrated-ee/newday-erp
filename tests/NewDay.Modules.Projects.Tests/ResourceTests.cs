using NewDay.Kernel;
using NewDay.Localization.EE;
using NewDay.Modules.Finance;
using static NewDay.Modules.Projects.Tests.ProjectsTestData;

namespace NewDay.Modules.Projects.Tests;

/// <summary>Spec services §2 (J6–J10, #73): resources with a calendar and a dated price list; capacity from the calendar.</summary>
public sealed class ResourceTests
{
    private static Kernel.Testing.Scenario WithCalendar() => WithPack().GivenExecuted(NewCalendar());

    [Fact]
    public void J6_a_resource_is_a_versioned_record_with_its_creation_price_row()
    {
        var result = WithCalendar().When(NewR1());

        result.ThenNoEvents();
        var saved = Assert.Single(result.Executed.Records);
        Assert.Equal((ProjectStreams.Resource(Company, R1), 1L), (saved.Record, saved.Version));
        var expected = new ResourceState(R1, R1Name, Standard, "mari@dev", false, [new ResourcePrice(null, 30.00m, 80.00m)], 1);
        Assert.Equal(Json(expected), Json(Resource(result.Kernel, R1)));
    }

    [Fact]
    public void J7_every_resource_error_of_one_command_comes_together()
    {
        var result = WithCalendar().When(new CreateResource(Id(), Guid.Empty, " ", -1m, -0.01m, "NONE"));

        result.ThenRefused(ProjectErrors.ResourceIdRequired, "resourceId")
            .ThenRefused(ProjectErrors.ResourceNameRequired, "name")
            .ThenRefused(ProjectErrors.ResourceUnitCostInvalid, "unitCost")
            .ThenRefused(ProjectErrors.ResourceUnitPriceInvalid, "unitPrice")
            .ThenRefused(FinanceErrors.CalendarNotFound, "calendarCode");
        Assert.Equal("calendar.create", Error(result, FinanceErrors.CalendarNotFound).Suggestion?.Command);
    }

    [Fact]
    public void J7_unit_costs_and_prices_take_at_most_6_decimals_and_0_is_valid()
    {
        WithCalendar().When(NewR1() with { UnitCost = 30.1234567m }).ThenRefused(ProjectErrors.ResourceUnitCostInvalid, "unitCost");
        WithCalendar().When(NewR1() with { UnitPrice = 80.1234567m }).ThenRefused(ProjectErrors.ResourceUnitPriceInvalid, "unitPrice");
        var free = WithCalendar().When(NewR1() with { UnitCost = 0m, UnitPrice = 0.123456m });
        Assert.Equal(0.123456m, Assert.Single(Resource(free.Kernel, R1)!.Prices).UnitPrice);
    }

    [Fact]
    public void J7_an_existing_resource_is_refused_suggesting_resource_update()
    {
        var result = WithCalendar().GivenExecuted(NewR1()).When(NewR1());

        result.ThenRefused(ProjectErrors.ResourceExists, "resourceId");
        Assert.Equal("resource.update", Error(result, ProjectErrors.ResourceExists).Suggestion?.Command);
    }

    [Fact]
    public void J8_a_dated_price_is_added_and_the_same_date_again_replaces_it()
    {
        var nov16 = new DateOnly(2026, 11, 16);
        var result = WithCalendar()
            .GivenExecuted(NewR1(), new SetResourcePrice(Id(), R1, nov16, 32.00m, 85.00m))
            .When(new SetResourcePrice(Id(), R1, nov16, 33.00m, 86.00m));

        Assert.Equal(3L, Assert.Single(result.Executed.Records).Version);
        var state = Resource(result.Kernel, R1)!;
        Assert.Equal(
            Json(new[] { new ResourcePrice(null, 30.00m, 80.00m), new ResourcePrice(nov16, 33.00m, 86.00m) }),
            Json(state.Prices));
    }

    [Fact]
    public void J8_dated_rows_are_kept_in_date_order()
    {
        var result = WithCalendar()
            .GivenExecuted(NewR1(), new SetResourcePrice(Id(), R1, new DateOnly(2027, 1, 1), 35.00m, 90.00m))
            .When(new SetResourcePrice(Id(), R1, new DateOnly(2026, 11, 16), 32.00m, 85.00m));

        Assert.Equal(
            [null, new DateOnly(2026, 11, 16), new DateOnly(2027, 1, 1)],
            Resource(result.Kernel, R1)!.Prices.Select(p => p.ValidFrom).ToArray());
    }

    [Fact]
    public void J8_prices_of_an_unknown_resource_are_refused_and_bad_prices_too()
    {
        var unknown = WithCalendar().When(new SetResourcePrice(Id(), R2, Nov2, 1m, 1m));
        unknown.ThenRefused(ProjectErrors.ResourceNotFound, "resourceId");
        Assert.Equal("resource.create", Error(unknown, ProjectErrors.ResourceNotFound).Suggestion?.Command);

        WithCalendar().GivenExecuted(NewR1()).When(new SetResourcePrice(Id(), R1, Nov2, -1m, 1m)).ThenRefused(ProjectErrors.ResourceUnitCostInvalid, "unitCost");
    }

    [Fact]
    public void J9_an_update_renames_blocks_and_clears_the_user_but_keeps_the_prices()
    {
        var result = WithCalendar()
            .GivenExecuted(NewR1())
            .When(new UpdateResource(Id(), R1, Name: "Mari Kask", UserId: Optional.Clear<string?>(), Blocked: true, ExpectedVersion: 1));

        var expected = new ResourceState(R1, "Mari Kask", Standard, null, true, [new ResourcePrice(null, 30.00m, 80.00m)], 2);
        Assert.Equal(Json(expected), Json(Resource(result.Kernel, R1)));
    }

    [Fact]
    public void J9_a_left_out_user_is_kept_and_an_update_that_changes_nothing_saves_nothing()
    {
        var kept = WithCalendar().GivenExecuted(NewR1()).When(new UpdateResource(Id(), R1, Name: "Mari Kask"));
        Assert.Equal("mari@dev", Resource(kept.Kernel, R1)!.UserId);

        var nothing = WithCalendar().GivenExecuted(NewR1()).When(new UpdateResource(Id(), R1, Name: R1Name, CalendarCode: Standard));
        Assert.Empty(nothing.Executed.Records);
    }

    [Fact]
    public void J9_stale_version_unknown_resource_and_unknown_calendar_are_refused()
    {
        WithCalendar()
            .GivenExecuted(NewR1(), new UpdateResource(Id(), R1, Name: "Mari Kask"))
            .When(new UpdateResource(Id(), R1, Blocked: true, ExpectedVersion: 1))
            .ThenRefused(ProjectErrors.ResourceVersionConflict, "expectedVersion");
        WithCalendar().When(new UpdateResource(Id(), R1, Name: "x")).ThenRefused(ProjectErrors.ResourceNotFound, "resourceId");
        WithCalendar().GivenExecuted(NewR1()).When(new UpdateResource(Id(), R1, CalendarCode: "NONE")).ThenRefused(FinanceErrors.CalendarNotFound, "calendarCode");
        WithCalendar().GivenExecuted(NewR1()).When(new UpdateResource(Id(), R1, Name: "")).ThenRefused(ProjectErrors.ResourceNameRequired, "name");
    }

    [Fact]
    public void J10_a_resources_capacity_is_its_calendars_working_hours()
    {
        // [SCENARIO] J10: R1 on STANDARD has 168 h in November 2026 and 168 h in December 2026 (EE holidays), computed
        // from the calendar the resource names, not from a fixed 8 h × weekdays.
        var kernel = NewKernel();
        var calendar = Calendar(kernel, Resource(kernel, R1)!.CalendarCode)!;
        var holidays = EstonianHolidays.For(2026).Select(h => h.Date).ToArray();

        Assert.Equal(168m, WorkingCalendars.WorkingHours(calendar, holidays, new DateOnly(2026, 11, 1), Nov30));
        Assert.Equal(168m, WorkingCalendars.WorkingHours(calendar, holidays, new DateOnly(2026, 12, 1), Dec31));
    }
}
