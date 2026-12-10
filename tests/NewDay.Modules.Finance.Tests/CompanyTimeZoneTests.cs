using System.Text.Json;
using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Finance.Tests.TestData;

namespace NewDay.Modules.Finance.Tests;

/// <summary>
/// A localization-style module that proposes a time zone for new companies of one country through
/// <see cref="CompanyTimeZones.CountryDefault"/> and passes every other country through (spec company-time-zone Z2).
/// </summary>
/// <param name="country">The country it answers for.</param>
/// <param name="zone">The zone it proposes.</param>
public sealed class TestZonePackModule(string country, string zone) : IModule
{
    public string Name => "testzonepack";

    public void Register(IModuleBuilder builder) => builder.Provide(CompanyTimeZones.CountryDefault, new Proposer(country, zone));

    private sealed class Proposer(string country, string zone) : IChainedProvider<CompanyTimeZoneDefaultRequest, string?>
    {
        public string? Provide(CompanyTimeZoneDefaultRequest request, string? previous, IReadContext reads) =>
            request.Country == country ? zone : previous;
    }
}

/// <summary>
/// Spec company-time-zone §1, §2 and §5 in the finance core (country-neutral: the zones come from a fictional pack for
/// country <c>XX</c>): the zone at <c>company.create</c>, <c>company.set-time-zone</c> as a new company version, the
/// typed errors, and schedules defaulting to the company's zone through the kernel slot <see cref="CompanyTime.Zone"/>.
/// </summary>
public sealed class CompanyTimeZoneTests
{
    private const string Tallinn = "Europe/Tallinn";
    private const string Helsinki = "Europe/Helsinki";
    private const string Vilnius = "Europe/Vilnius";

    private static readonly DateOnly YearStart = new(2026, 1, 1);

    private static CompanyCreated Created(string? zone) =>
        new(Company.Value, "Demo Ltd", "12345678", "EUR", 2, Country, YearStart, zone);

    private static CompanyState State(string? zone, long version) =>
        new(Company.Value, "Demo Ltd", "12345678", "EUR", 2, Country, YearStart, version, zone);

    /// <summary>The company as stored, created with <paramref name="zone"/> (null: before #225).</summary>
    private static Scenario WithCompanyIn(string? zone, params IModule[] more) =>
        FinanceScenario(more).Given(FinanceStreams.Company(Company), Created(zone));

    private static SetCompanyTimeZone SetZone(string zone, long? expectedVersion = null) => new(Id(), zone, expectedVersion);

    private static CompanyState? CompanyOf(ScenarioResult result) => result.Kernel.State<CompanyState>(FinanceStreams.Company(Company));

    // --- §1 the zone at creation --------------------------------------------------------------------------------

    [Fact]
    public void Z1_a_company_created_with_a_zone_records_it()
    {
        // [SCENARIO] Z1: country XX, timeZone Europe/Helsinki -> company.created carries it; version 1 has it.
        FinanceScenario()
            .When(NewCompany() with { TimeZone = Helsinki })
            .ThenEventsIn(FinanceStreams.Company(Company), Created(Helsinki))
            .ThenState(FinanceStreams.Company(Company), State(Helsinki, 1));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Z2_without_a_zone_the_pack_of_the_country_proposes_it(string? given)
    {
        // [SCENARIO] Z2: the pack answering for XX proposes Europe/Vilnius; omitted or blank takes it. The scenario also
        // checks the simulation shows the same event as execute.
        var result = FinanceScenario(new TestZonePackModule(Country, Vilnius))
            .When(NewCompany() with { TimeZone = given })
            .ThenEventsIn(FinanceStreams.Company(Company), Created(Vilnius))
            .ThenState(FinanceStreams.Company(Company), State(Vilnius, 1));

        Assert.Equal(Json(Created(Vilnius)), Json(result.Simulated.Steps[0].Events.Select(e => e.Event).OfType<CompanyCreated>().Single()));
    }

    [Fact]
    public void Z2_a_company_created_at_tenant_level_gets_the_proposed_zone_too()
    {
        // [SCENARIO] Z2: identity creates companies with no company in the context; the default still applies.
        FinanceScenario(new TestZonePackModule(Country, Vilnius))
            .As(TenantLevel)
            .When(NewCompany())
            .ThenEvents(Created(Vilnius))
            .ThenState(FinanceStreams.Company(Company), State(Vilnius, 1));
    }

    [Fact]
    public void Z2_a_pack_proposes_only_for_its_own_country()
    {
        // A pack answering for YY does not give an XX company a zone: the request carries the company's country.
        FinanceScenario(new TestZonePackModule("YY", Vilnius))
            .When(NewCompany())
            .ThenEventsIn(FinanceStreams.Company(Company), Created(null))
            .ThenState(FinanceStreams.Company(Company), State(null, 1));
    }

    [Fact]
    public void Z3_a_zone_given_at_creation_wins_over_the_proposal()
    {
        // [SCENARIO] Z3: the pack only proposes.
        FinanceScenario(new TestZonePackModule(Country, Vilnius))
            .When(NewCompany() with { TimeZone = Helsinki })
            .ThenEventsIn(FinanceStreams.Company(Company), Created(Helsinki));
    }

    [Fact]
    public void Z4_without_a_zone_and_without_a_proposal_the_company_has_none()
    {
        // [SCENARIO] Z4, open question 4: accepted; the company works with the fallback (UTC on the server).
        FinanceScenario()
            .When(NewCompany())
            .ThenEventsIn(FinanceStreams.Company(Company), Created(null))
            .ThenState(FinanceStreams.Company(Company), State(null, 1));
    }

    [Theory]
    [InlineData("Mars/Olympus")]
    [InlineData("FLE Standard Time")]
    [InlineData("+02:00")]
    [InlineData("Tallinn")]
    public void Z5_an_invalid_zone_at_creation_is_a_typed_error_and_creates_nothing(string zone)
    {
        // [SCENARIO] Z5: company.time-zone-invalid on timeZone, rule iana-time-zone; no company, no periods.
        var result = FinanceScenario(new TestZonePackModule(Country, Vilnius))
            .When(NewCompany() with { TimeZone = zone })
            .ThenRefused(FinanceErrors.CompanyTimeZoneInvalid, "timeZone");

        Assert.Equal("iana-time-zone", Error(result, FinanceErrors.CompanyTimeZoneInvalid).Rule);
        Assert.Null(CompanyOf(result));
        Assert.Null(result.Kernel.State<PeriodCalendar>(Periods.Calendar(Company)));
    }

    [Fact]
    public void Z5_an_invalid_zone_is_reported_with_the_other_errors_of_the_company()
    {
        // Validation reports every problem at once: a blank name and a bad zone both come back.
        var result = FinanceScenario()
            .When(NewCompany() with { Name = "", TimeZone = "Mars/Olympus" })
            .ThenRefused(FinanceErrors.CompanyTimeZoneInvalid, "timeZone")
            .ThenRefused(FinanceErrors.CompanyNameRequired);

        Assert.Null(CompanyOf(result));
    }

    // --- §2 changing the zone -------------------------------------------------------------------------------------

    [Fact]
    public void Z7_setting_another_zone_is_a_new_company_version()
    {
        // [SCENARIO] Z7: version 1 in Tallinn -> Helsinki: one company.time-zone-changed with the previous zone;
        // version 2 has the new zone and nothing else changed.
        WithCompanyIn(Tallinn)
            .When(SetZone(Helsinki))
            .ThenEvents(new CompanyTimeZoneChanged(Company.Value, Helsinki, Tallinn))
            .ThenEventsIn(FinanceStreams.Company(Company), new CompanyTimeZoneChanged(Company.Value, Helsinki, Tallinn))
            .ThenState(FinanceStreams.Company(Company), State(Helsinki, 2));
    }

    [Fact]
    public void Z8_a_company_without_a_zone_gets_one()
    {
        // [SCENARIO] Z8: a company created before #225 (its event has no timeZone) -> previousTimeZone null.
        WithCompanyIn(null)
            .When(SetZone(Tallinn))
            .ThenEvents(new CompanyTimeZoneChanged(Company.Value, Tallinn, null))
            .ThenState(FinanceStreams.Company(Company), State(Tallinn, 2));
    }

    [Fact]
    public void Z8_a_company_event_stored_before_225_reads_as_no_zone()
    {
        // Existing companies keep working: an event without the timeZone member deserializes to null.
        var stored = JsonSerializer.Deserialize<CompanyCreated>(
            """{"companyId":"00000000-0000-0000-0000-0000000000c1","name":"Demo Ltd","registrationNo":null,"baseCurrency":"EUR","baseCurrencyDecimals":2,"country":"XX","fiscalYearStart":"2026-01-01"}""",
            KernelJson.Options);

        Assert.NotNull(stored);
        Assert.Null(stored.TimeZone);
    }

    [Fact]
    public void Z9_setting_the_zone_the_company_has_saves_nothing() =>
        // [SCENARIO] Z9, open question 6.
        WithCompanyIn(Tallinn)
            .When(SetZone(Tallinn))
            .ThenNoEvents()
            .ThenState(FinanceStreams.Company(Company), State(Tallinn, 1));

    [Theory]
    [InlineData("Mars/Olympus")]
    [InlineData("FLE Standard Time")]
    [InlineData("+02:00")]
    public void Z10_an_invalid_zone_is_refused_and_changes_nothing(string zone)
    {
        // [SCENARIO] Z10.
        var result = WithCompanyIn(Tallinn)
            .When(SetZone(zone))
            .ThenRefused(FinanceErrors.CompanyTimeZoneInvalid, "timeZone");

        Assert.Equal("iana-time-zone", Error(result, FinanceErrors.CompanyTimeZoneInvalid).Rule);
        result.ThenState(FinanceStreams.Company(Company), State(Tallinn, 1));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Z10_a_blank_zone_is_required_not_cleared(string zone)
    {
        // [SCENARIO] Z10, open question 5: a zone cannot be cleared; blank is company.time-zone-required.
        WithCompanyIn(Tallinn)
            .When(SetZone(zone))
            .ThenRefused(FinanceErrors.CompanyTimeZoneRequired, "timeZone")
            .ThenState(FinanceStreams.Company(Company), State(Tallinn, 1));
    }

    [Fact]
    public void Z11_a_stale_expected_version_is_a_version_conflict()
    {
        // [SCENARIO] Z11: version 2 (Tallinn -> Helsinki), then a change made against version 1.
        var result = WithCompanyIn(Tallinn)
            .GivenExecuted(SetZone(Helsinki))
            .When(SetZone("UTC", expectedVersion: 1))
            .ThenRefused(FinanceErrors.CompanyVersionConflict, "expectedVersion");

        Assert.Equal("version-current", Error(result, FinanceErrors.CompanyVersionConflict).Rule);
        result.ThenState(FinanceStreams.Company(Company), State(Helsinki, 2));
    }

    [Fact]
    public void Z11_the_current_expected_version_is_accepted() =>
        WithCompanyIn(Tallinn)
            .GivenExecuted(SetZone(Helsinki))
            .When(SetZone("UTC", expectedVersion: 2))
            .ThenEvents(new CompanyTimeZoneChanged(Company.Value, "UTC", Helsinki))
            .ThenState(FinanceStreams.Company(Company), State("UTC", 3));

    [Fact]
    public void Z12_tenant_wide_the_command_needs_a_company() =>
        // [SCENARIO] Z12.
        WithCompanyIn(Tallinn)
            .As(TenantLevel)
            .When(SetZone(Helsinki))
            .ThenRefused(FinanceErrors.CompanyContextRequired);

    [Fact]
    public void Z12_a_company_not_yet_created_is_not_found() =>
        // [SCENARIO] Z12.
        FinanceScenario()
            .When(SetZone(Helsinki))
            .ThenRefused(FinanceErrors.CompanyNotFound);

    [Fact]
    public void Z14_a_retry_of_the_same_command_is_a_duplicate()
    {
        // [SCENARIO] Z14: the same id again returns the first result as a duplicate; one event, version 2.
        var kernel = new InMemoryKernel(new FinanceModule());
        kernel.Seed(FinanceStreams.Company(Company), Created(Tallinn));
        var command = SetZone(Helsinki);

        var first = kernel.Execute(TestContexts.Default, CommandPlan.Of(command));
        var retry = kernel.Execute(TestContexts.Default, CommandPlan.Of(command));

        Assert.True(first.Committed && first.Succeeded, Json(first.Errors));
        Assert.True(retry.Duplicate);
        Assert.Single(kernel.Log, e => e.Event is CompanyTimeZoneChanged);
        Assert.Equal(State(Helsinki, 2), kernel.State<CompanyState>(FinanceStreams.Company(Company)));
    }

    // --- the kernel slot: finance answers the company's zone ---------------------------------------------------------

    [Fact]
    public void Finance_answers_the_company_zone_slot_from_the_company_state()
    {
        // Spec model "one kernel-level answer": a module that is not finance asks CompanyTime.Zone and gets the zone of
        // the context's company as it is at that moment (after the change in the same plan's earlier step).
        var probe = new ZoneProbeModule();
        var result = WithCompanyIn(Tallinn, probe)
            .When(new ProbeZone(Id()), SetZone(Helsinki), new ProbeZone(Id()));

        Assert.True(result.Executed.Succeeded, Json(result.Executed.Errors));
        Assert.Equal(
            [Tallinn, Helsinki],
            result.Executed.Events.Select(e => e.Event).OfType<ZoneProbed>().Select(e => e.Zone).ToArray());
    }

    [Fact]
    public void A_company_without_a_zone_answers_null()
    {
        var result = WithCompanyIn(null, new ZoneProbeModule())
            .When(new ProbeZone(Id()));

        Assert.True(result.Executed.Succeeded, Json(result.Executed.Errors));
        Assert.Null(Assert.Single(result.Executed.Events.Select(e => e.Event).OfType<ZoneProbed>()).Zone);
    }

    // --- §5 schedules default to the company's zone ----------------------------------------------------------------

    private const string Code = "rates";

    private static JsonElement Arguments() => JsonElement.Parse("""{"source":"XRATE"}""");

    private static CreateSchedule NewSchedule(string? zone) =>
        new(Id(), Code, "Daily rates", [new ScheduledStep("currency.import-rates", Arguments())], new Recurrence("0 17 * * 1-5", zone));

    private static string? ScheduleZone(ScenarioResult result) =>
        result.Kernel.State<ScheduleState>(Schedules.Record(Company, Code))?.Recurrence.TimeZone;

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void Z21_a_schedule_without_a_zone_takes_the_company_zone(string? zone)
    {
        // [SCENARIO] Z21: the defaulter copies the company's zone into the schedule when it is saved.
        var result = WithCompanyIn(Tallinn, new SchedulerModule())
            .When(NewSchedule(zone));

        Assert.True(result.Executed.Succeeded, Json(result.Executed.Errors));
        Assert.Equal(Tallinn, ScheduleZone(result));
    }

    [Fact]
    public void Z22_a_schedule_with_its_own_zone_keeps_it()
    {
        // [SCENARIO] Z22.
        var result = WithCompanyIn(Tallinn, new SchedulerModule())
            .When(NewSchedule("Europe/Berlin"));

        Assert.True(result.Executed.Succeeded, Json(result.Executed.Errors));
        Assert.Equal("Europe/Berlin", ScheduleZone(result));
    }

    [Fact]
    public void Z23_without_a_company_zone_a_schedule_needs_its_own() =>
        // [SCENARIO] Z23: refused as before #225, on recurrence.timeZone.
        WithCompanyIn(null, new SchedulerModule())
            .When(NewSchedule(null))
            .ThenRefused(ScheduleErrorCodes.InvalidTimeZone, "recurrence.timeZone");

    private static UpdateSchedule UpdateTo(string? zone) =>
        new(Id(), Code, "Daily rates", [new ScheduledStep("currency.import-rates", Arguments())], new Recurrence("0 18 * * 1-5", zone));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void Z24_an_update_without_a_zone_keeps_the_schedule_zone(string? zone)
    {
        // [SCENARIO] Z24 (coordinator decision 1 after review): a Berlin schedule in a Tallinn company stays in Berlin
        // when an update omits the zone; the company's zone is not pulled in over the schedule's own.
        var result = WithCompanyIn(Tallinn, new SchedulerModule())
            .GivenExecuted(NewSchedule("Europe/Berlin"))
            .When(UpdateTo(zone));

        Assert.True(result.Executed.Succeeded, Json(result.Executed.Errors));
        Assert.Equal("Europe/Berlin", ScheduleZone(result));
        Assert.Equal("0 18 * * 1-5", result.Kernel.State<ScheduleState>(Schedules.Record(Company, Code))?.Recurrence.Cron);
    }

    [Fact]
    public void Z24_an_update_that_names_a_zone_takes_it()
    {
        var result = WithCompanyIn(Tallinn, new SchedulerModule())
            .GivenExecuted(NewSchedule("Europe/Berlin"))
            .When(UpdateTo("UTC"));

        Assert.True(result.Executed.Succeeded, Json(result.Executed.Errors));
        Assert.Equal("UTC", ScheduleZone(result));
    }

    [Fact]
    public void Z24_a_schedule_that_took_the_company_zone_keeps_it_on_update_after_the_company_moved()
    {
        // Z24 with Z25: created without a zone (so Tallinn), the company then moves to Helsinki, and an update without a
        // zone keeps Tallinn: the schedule's own zone wins over the company's current one.
        var result = WithCompanyIn(Tallinn, new SchedulerModule())
            .GivenExecuted(NewSchedule(null), SetZone(Helsinki))
            .When(UpdateTo(null));

        Assert.True(result.Executed.Succeeded, Json(result.Executed.Errors));
        Assert.Equal(Tallinn, ScheduleZone(result));
    }

    [Fact]
    public void Z25_a_saved_schedule_keeps_its_zone_when_the_company_zone_changes()
    {
        // [SCENARIO] Z25, open question 7.
        var result = WithCompanyIn(Tallinn, new SchedulerModule())
            .GivenExecuted(NewSchedule(null))
            .When(SetZone(Helsinki));

        Assert.True(result.Executed.Succeeded, Json(result.Executed.Errors));
        Assert.Equal(Tallinn, ScheduleZone(result));
        Assert.Equal(Helsinki, CompanyOf(result)?.TimeZone);
    }

    // --- invariants ---------------------------------------------------------------------------------------------------

    private static readonly Guid[] RetryIds = [new("00000000-0000-4000-8000-00000000a001"), new("00000000-0000-4000-8000-00000000a002")];

    private static readonly string[] Zones = [Tallinn, Helsinki, "UTC", "Mars/Olympus", "", " "];

    private static readonly Gen<Command> ZoneCommands = Gen.Select(
        Gen.Frequency((4, Gen.Guid), (1, Gen.OneOf(RetryIds))),
        Gen.OneOf(Zones),
        Gen.OneOf(new long?[] { null, null, 1, 2, 3, 4 }),
        (id, zone, version) => (Command)new SetCompanyTimeZone(id, zone, version));

    [Fact]
    public void Any_sequence_of_zone_changes_is_simulatable_atomic_replayable_and_versioned()
    {
        // [INVARIANT] Simulate equals execute, refused plans change nothing, replay rebuilds identical state (all in
        // KernelProperties.Check); the company's version is 1 plus its company.time-zone-changed events; its zone is
        // the last event's; every event names the zone before it and never "changes" to the same zone.
        KernelProperties.Check(
            () =>
            {
                var kernel = new InMemoryKernel(new FinanceModule());
                kernel.Seed(FinanceStreams.Company(Company), Created(null));
                return kernel;
            },
            ZoneCommands,
            kernel =>
            {
                var stream = FinanceStreams.Company(Company);
                var changes = kernel.Log.Where(e => e.Stream == stream).Select(e => e.Event).OfType<CompanyTimeZoneChanged>().ToArray();
                var company = kernel.State<CompanyState>(stream) ?? throw new InvalidOperationException("The company is gone.");
                Assert.Equal(1 + changes.Length, company.Version);
                Assert.Equal(changes.Length == 0 ? null : changes[^1].TimeZone, company.TimeZone);

                string? before = null;
                foreach (var change in changes)
                {
                    Assert.Equal(before, change.PreviousTimeZone);
                    Assert.NotEqual(before, change.TimeZone);
                    Assert.Contains(change.TimeZone, new[] { Tallinn, Helsinki, "UTC" });
                    before = change.TimeZone;
                }
            },
            iterations: 150);
    }
}

/// <summary>Asks the kernel slot for the context company's zone and records the answer (test only).</summary>
/// <param name="CommandId">The idempotency key.</param>
[ContractName("zoneprobe.probe")]
public sealed record ProbeZone(Guid CommandId) : Command(CommandId);

/// <summary>The zone the slot answered.</summary>
/// <param name="Zone">The answer.</param>
[ContractName("zoneprobe.probed")]
public sealed record ZoneProbed(string? Zone) : Event;

/// <summary>A module that is not finance and reads <see cref="CompanyTime.Zone"/>.</summary>
public sealed class ZoneProbeModule : IModule
{
    public string Name => "zoneprobe";

    public void Register(IModuleBuilder builder) =>
        builder
            .Event<ZoneProbed>()
            .Projection<ZoneProbed>("zoneprobe.answer", (state, e) => e as ZoneProbed ?? state)
            .Handle<ProbeZone>((_, reads) => Decision.Emit(
                new StreamId("zoneprobe.answer", reads.Context.Company.Value.ToString("D")),
                new ZoneProbed(reads.Provide(CompanyTime.Zone, new CompanyTimeZoneRequest(reads.Context.Company)))));
}
