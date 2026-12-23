using System.Text.Json;
using Microsoft.Extensions.Configuration;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using NewDay.Modules.Finance.Tests;
using NewDay.Server;

namespace NewDay.Localization.EU.Tests;

/// <summary>
/// Spec X56: applying the regional setup pack <c>EU</c> gives a company in euros the daily ECB import
/// schedule, running as the person who applied it; and X57: the server registers the real ECB source only
/// when its URL is configured, otherwise a fixed local source under the same code.
/// </summary>
public sealed class EuPackTests
{
    private static readonly CompanyId Company = TestContexts.Default.Company;

    private static readonly StreamId EcbSchedule = Schedules.Record(Company, "ecb-rates");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static CreateCompany NewCompany(string baseCurrency = "EUR") =>
        new(Guid.NewGuid(), Company.Value, "Demo SA", "12345678", baseCurrency, "XX", new DateOnly(2026, 1, 1));

    private static Scenario WithEu() => Scenario.For(new FinanceModule(), new MadeUpCountries(), new EuLocalizationModule());

    private static ApplyCountryPack ApplyEu() => new(Guid.NewGuid(), EuLocalizationModule.PackCode);

    private static JsonElement Json(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }

    // --- X56 the EU pack ----------------------------------------------------------------------------------------------

    [Fact]
    public void X56_applying_the_eu_pack_creates_the_ecb_schedule_running_as_the_person_who_applied_it()
    {
        var result = WithEu().GivenExecuted(NewCompany()).When(ApplyEu());

        // Simulate shows the schedule as a step of the pack, as every pack record is.
        Assert.Contains(result.Simulated.Steps, s => s.Command is CreateSchedule { Code: "ecb-rates" });
        result.ThenState(FinanceStreams.SetupPack(Company, "EU"), new AppliedSetupPackState("EU", EuLocalizationModule.PackVersion));

        var state = result.Kernel.State<ScheduleState>(EcbSchedule);
        Assert.NotNull(state);
        Assert.Equal(("ecb-rates", "ECB exchange rates", true), (state.Code, state.Name, state.Enabled));
        // Decision 17: hourly 17:00-22:00 Berlin on weekdays, so the later runs retry a failed or late publication.
        Assert.Equal(new Recurrence("0 17-22 * * 1-5", "Europe/Berlin"), state.Recurrence);
        var step = Assert.Single(state.Steps);
        Assert.Equal("currency.import-rates", step.Command);
        Assert.True(JsonElement.DeepEquals(Json("""{"source":"ECB"}"""), step.Arguments), $"Arguments were {step.Arguments}.");
        Assert.Equal((TestContexts.Default.Actor, (Actor?)null), (state.RunAs, state.RunAsOnBehalfOf));
    }

    [Fact]
    public void X56_the_schedule_runs_as_whoever_applied_the_pack_an_agent_for_its_person_included()
    {
        var result = WithEu().GivenExecuted(NewCompany()).As(TestContexts.AgentForUser).When(ApplyEu());

        var state = result.Kernel.State<ScheduleState>(EcbSchedule);
        Assert.NotNull(state);
        Assert.Equal((TestContexts.AgentForUser.Actor, TestContexts.AgentForUser.OnBehalfOf), (state.RunAs, state.RunAsOnBehalfOf));
    }

    [Fact]
    public void X56_a_company_in_another_base_currency_gets_no_ecb_schedule()
    {
        // [SCENARIO] ECB rates are euro rates; a USD company would need cross rates (not in this slice).
        var result = WithEu().GivenExecuted(NewCompany("USD")).When(ApplyEu());

        Assert.True(result.Executed.Succeeded, string.Join("; ", result.Executed.Errors.Select(e => e.Code)));
        Assert.Null(result.Kernel.State<ScheduleState>(EcbSchedule));
        Assert.DoesNotContain(result.Executed.Steps, s => s.Command is CreateSchedule);
    }

    [Fact]
    public void X56_a_company_that_already_has_an_ecb_rates_schedule_keeps_it()
    {
        // [SCENARIO] Pack data merges with the company's own setup: an existing record is skipped, never overwritten
        // and never a duplicate refusal.
        var own = new CreateSchedule(Guid.NewGuid(), "ecb-rates", "Our ECB import", [new ScheduledStep("currency.import-rates", Json("""{"source":"ECB"}"""))], new Recurrence("30 17 * * 1-5", "Europe/Tallinn"));

        var result = WithEu().GivenExecuted(NewCompany(), own).When(ApplyEu());

        Assert.True(result.Executed.Succeeded, string.Join("; ", result.Executed.Errors.Select(e => e.Code)));
        var state = result.Kernel.State<ScheduleState>(EcbSchedule);
        Assert.Equal(("Our ECB import", new Recurrence("30 17 * * 1-5", "Europe/Tallinn")), (state!.Name, state.Recurrence));
    }

    [Fact]
    public void X56_the_pack_is_regional_version_1_and_ships_only_the_schedule()
    {
        var pack = EuLocalizationModule.Pack;

        Assert.Equal(("EU", 1, (string?)null), (pack.Code, pack.Version, pack.Country));
        var command = Assert.IsType<CreateSchedule>(Assert.Single(pack.Steps).Create(Guid.NewGuid()));
        Assert.Equal((EuLocalizationModule.EcbScheduleCode, EuLocalizationModule.EcbScheduleName, EuLocalizationModule.EcbRecurrence), (command.Code, command.Name, command.Recurrence));
        Assert.Equal(new Recurrence("0 17-22 * * 1-5", "Europe/Berlin"), EuLocalizationModule.EcbRecurrence);
    }

    // --- X57 the server's sources ----------------------------------------------------------------------------------------

    [Theory]
    [InlineData("Staging")]
    [InlineData("Production")]
    [InlineData("Testing")]
    public void X57_without_an_ecb_url_outside_development_startup_fails_naming_both_settings(string environment)
    {
        // [SCENARIO] X57, decision 21 (reverses open question 8): a forgotten URL on a real deployment must not quietly
        // book fixed rates as if they were the ECB's.
        var configuration = new ConfigurationBuilder().Build();
        using var http = new HttpClient(new FakeEcbHandler());

        var error = Assert.Throws<InvalidOperationException>(() => Distribution.ExchangeRateSources(configuration, http, new FakeEnvironment(environment)));

        Assert.Contains(Distribution.EcbUrlKey, error.Message, StringComparison.Ordinal);
        Assert.Contains(Distribution.UseFixedKey, error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void X57_use_fixed_false_outside_development_still_fails() =>
        Assert.Throws<InvalidOperationException>(() => Distribution.ExchangeRateSources(
            new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { [Distribution.UseFixedKey] = "false" }).Build(),
            new HttpClient(new FakeEcbHandler()),
            new FakeEnvironment("Staging")));

    [Theory]
    [InlineData("Development", null)]
    [InlineData("Staging", "true")]
    public async Task X57_fixed_rates_where_allowed_answer_the_ecb_source_code_with_the_fixed_local_rates(string environment, string? useFixed)
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(useFixed is null ? [] : new Dictionary<string, string?> { [Distribution.UseFixedKey] = useFixed })
            .Build();
        var handler = new FakeEcbHandler();
        using var http = new HttpClient(handler);

        var source = Assert.Single(Distribution.ExchangeRateSources(configuration, http, new FakeEnvironment(environment)));

        Assert.Equal("ECB", source.Code);
        var publication = await source.FetchAsync(new DateOnly(2026, 11, 7), Ct);
        Assert.NotNull(publication);
        Assert.Equal(new DateOnly(2026, 11, 6), publication.RateDate);
        Assert.Equal(
            FixedExchangeRateSource.LocalRates.Select(r => (r.Currency, r.Rate)).ToArray(),
            publication.Rates.Select(r => (r.Currency, r.Rate)).ToArray());
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public void X57_with_an_ecb_url_the_server_reads_that_feed_and_its_90_day_feed_beside_it()
    {
        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string?> { [Distribution.EcbUrlKey] = FakeDailyText })
            .Build();
        using var http = new HttpClient(new FakeEcbHandler());

        var source = Assert.IsType<EcbExchangeRateSource>(Assert.Single(Distribution.ExchangeRateSources(configuration, http, new FakeEnvironment("Production"))));

        Assert.Equal(EcbFeeds.FakeDaily, source.DailyFeed);
        Assert.Equal(EcbFeeds.FakeNinetyDay, source.NinetyDayFeed);
    }

    private static string FakeDailyText => EcbFeeds.FakeDaily.ToString();
}

/// <summary>A host environment with a chosen name.</summary>
internal sealed class FakeEnvironment(string name) : Microsoft.Extensions.Hosting.IHostEnvironment
{
    public string EnvironmentName { get; set; } = name;

    public string ApplicationName { get; set; } = "NewDay.Localization.EU.Tests";

    public string ContentRootPath { get; set; } = AppContext.BaseDirectory;

    public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = new Microsoft.Extensions.FileProviders.NullFileProvider();
}
