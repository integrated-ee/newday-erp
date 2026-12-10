using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using static NewDay.Localization.EE.Tests.EstonianHistoryKit;

namespace NewDay.Localization.EE.Tests;

/// <summary>
/// docs/specs/vat-returns-history.md, "EE pack v20 (#498, #499)", decisions E5–E8 and scenarios PP1, PP2, PP4–PP8 (#499):
/// EMTA dates the press 5 % rate from 1 Aug 2022, not 1 Jan 2022. Version 20's PRESS table is 9 % from 2009-01-01, 5 %
/// from 2022-08-01, 9 % from 2025-01-01. A company on 19 or earlier gets it through two Modifying steps a person confirms:
/// the rate row from 2022-08-01 and the correction of its row from 2022-01-01 to 9 %. Posting (PP3, PP9) is in the tax
/// returns tests; PP10 is AP53 in <see cref="EstonianAutoUpdatePropertyTests"/>; PP11 is in the fingerprint and fixture tests.
/// </summary>
public sealed class EstonianPressRateTests
{
    private const string Press = EstonianTaxCategories.Press;

    private static readonly DateOnly Jan2022 = new(2022, 1, 1);

    private static readonly DateOnly Aug2022 = new(2022, 8, 1);

    private static SetupStep Step(string key) => Assert.Single(EstonianSetup.Pack.Steps, s => s.Key == key);

    private static string Json(object value) => KernelJson.Canonical(value);

    private static TaxCategoryState PressOf(InMemoryKernel kernel) =>
        kernel.State<TaxCategoryState>(FinanceStreams.TaxCategory(Company, Press)) ?? throw new InvalidOperationException("No PRESS category.");

    private static (DateOnly, decimal)[] Rows(InMemoryKernel kernel) => [.. PressOf(kernel).Rates.Select(r => (r.ValidFrom, r.Percent))];

    private static CountryPackAdditionsApplied AdditionsApplied(ExecutionResult result) =>
        Assert.Single(result.Events.Select(e => e.Event).OfType<CountryPackAdditionsApplied>());

    /// <summary>A company on <paramref name="version"/> (no optional modules) after <paramref name="tenant"/>'s own changes to PRESS.</summary>
    private static InMemoryKernel On(int version, params Command[] tenant)
    {
        var kernel = OnVersion(version, "none", rename1500: false);
        Given(kernel, Person, tenant);
        return kernel;
    }

    private static ExecutionResult PersonApplies(InMemoryKernel kernel) =>
        Run(kernel, Person, CommandPlan.Of(new ApplyCountryPack(Guid.NewGuid(), Ee)));

    // ---------------------------------------------------------------- PP1: the shipped pack

    [Fact]
    public void PP1_version_20_dates_the_press_5_percent_row_from_2022_08_01()
    {
        // [SCENARIO] PP1.
        Assert.Equal((22, 144), (EstonianSetup.Version, EstonianSetup.Pack.Steps.Count));

        var category = Assert.IsType<CreateTaxCategory>(Step("tax-category:" + Press).Create(Guid.Empty));
        Assert.Equal(
            [(new DateOnly(2009, 1, 1), 9m), (Aug2022, 5m), (new DateOnly(2025, 1, 1), 9m)],
            category.Rates.Select(r => (r.ValidFrom, r.Percent)));

        // The rate rows follow the category in date order; the 2022-01-01 row is gone.
        var keys = EstonianSetup.Pack.Steps.Select(s => s.Key).ToList();
        var at = keys.IndexOf("tax-category:" + Press);
        Assert.Equal(["tax-rate:PRESS:2009-01-01", "tax-rate:PRESS:2022-08-01", "tax-rate:PRESS:2025-01-01"], keys.Skip(at + 1).Take(3));
        Assert.DoesNotContain("tax-rate:PRESS:2022-01-01", keys);
        var row = Step("tax-rate:PRESS:2022-08-01");
        Assert.Equal(PackStepKind.Modifying, row.Kind);
        Assert.Equal(Json(new SetTaxRate(Guid.Empty, Press, Aug2022, 5m)), Json(row.Create(Guid.Empty)));
    }

    [Fact]
    public void PP1_the_correction_of_the_2022_01_01_row_is_the_last_step_modifying_and_requires_the_new_row()
    {
        // [SCENARIO] PP1, decision E6.
        // The last step of version 20 (v21 appends only the planning series after it; v22's steps come after the PRODUCTS group).
        var correction = EstonianPackHistory.At(20).Steps[^1];

        Assert.Equal("tax-rate-correction:PRESS:2022-01-01", correction.Key);
        Assert.Equal(PackStepKind.Modifying, correction.Kind);
        Assert.Equal(["tax-rate:PRESS:2022-08-01"], correction.Requires);
        Assert.Null(correction.Completes);
        Assert.Equal(Json(new SetTaxRate(Guid.Empty, Press, Jan2022, 9m)), Json(correction.Create(Guid.Empty)));
    }

    // ---------------------------------------------------------------- PP2: a new company

    [Fact]
    public void PP2_a_company_created_on_20_has_exactly_the_three_rows_and_neither_v20_step_runs()
    {
        // [SCENARIO] PP2.
        var kernel = OnVersion(20, "none", rename1500: false);

        Assert.Equal([(new DateOnly(2009, 1, 1), 9m), (Aug2022, 5m), (new DateOnly(2025, 1, 1), 9m)], Rows(kernel));
        var press = PressOf(kernel);
        foreach (var (day, percent) in new[]
        {
            (new DateOnly(2021, 12, 31), 9m), (Jan2022, 9m), (new DateOnly(2022, 7, 31), 9m),
            (Aug2022, 5m), (new DateOnly(2024, 12, 31), 5m), (new DateOnly(2025, 1, 1), 9m),
        })
        {
            Assert.True(press.RateOn(day)?.Percent == percent, $"PRESS on {day:yyyy-MM-dd}: expected {percent}, got {press.RateOn(day)?.Percent}");
        }

        Assert.Empty(kernel.Log.Select(r => r.Event).OfType<TaxRateSet>());
    }

    // ---------------------------------------------------------------- PP4–PP6: a company on 19

    [Fact]
    public async Task PP4_the_workers_run_from_19_adds_nothing_and_holds_both_press_steps()
    {
        // [SCENARIO] PP4, decision E6: both steps write the existing PRESS stream, so they are Modifying and wait.
        var kernel = On(19);
        var before = Json(PressOf(kernel));

        var result = Run(kernel, SystemRun(19, 22), Additions());

        Assert.True(result.Committed, Json(result.Errors));
        var applied = AdditionsApplied(result);
        Assert.Equal((Ee, 22, 19), (applied.PackCode, applied.Version, applied.FromVersion));
        Assert.Empty(applied.Added);
        Assert.Equal(["tax-rate:PRESS:2022-08-01", "tax-rate-correction:PRESS:2022-01-01"], applied.Held);
        Assert.Single(result.Steps); // only apply-additions; no step command runs
        Assert.Equal(before, Json(PressOf(kernel)));
        Assert.Equal(5m, PressOf(kernel).RateOn(new DateOnly(2022, 3, 15))!.Percent);

        var state = Applied(kernel)!;
        Assert.Equal(19, state.Version);
        Assert.Equal((19, 22, false), (state.Auto!.FromVersion, state.Auto.Version, state.Auto.Acknowledged));
        Assert.Equal(19, await kernel.ReadCommittedAsync(Person, reads => SetupPacks.EffectiveVersion(Company, Ee, reads), TestContext.Current.CancellationToken));
        Assert.Equal(
            [("tax-rate:PRESS:2022-08-01", false), ("tax-rate-correction:PRESS:2022-01-01", false)],
            await PlanAsync(kernel));
    }

    [Fact]
    public void PP5_a_person_applying_20_sets_the_2022_08_01_row_then_corrects_the_2022_01_01_row_to_9_percent()
    {
        // [SCENARIO] PP5.
        var kernel = On(19);
        Assert.True(Run(kernel, SystemRun(19, 22), Additions()).Committed);
        var apply = CommandPlan.Of(new ApplyCountryPack(Guid.NewGuid(), Ee));

        var preview = kernel.Simulate(Person, apply);

        Assert.True(preview.Succeeded, Json(preview.Errors));
        Assert.Contains(preview.Steps[0].Events, e => e.Event is CountryPackApplied { Version: 22 });
        Assert.Equal(
            Json(new object[] { new { Category = Press, ValidFrom = Aug2022, Percent = 5m }, new { Category = Press, ValidFrom = Jan2022, Percent = 9m } }),
            Json(preview.Steps.Skip(1).Select(s => (SetTaxRate)s.Command).Select(c => new { c.Category, c.ValidFrom, c.Percent }).ToArray()));

        var executed = PersonApplies(kernel);

        Assert.True(executed.Committed, Json(executed.Errors));
        Assert.Equal(
            [(new DateOnly(2009, 1, 1), 9m), (Jan2022, 9m), (Aug2022, 5m), (new DateOnly(2025, 1, 1), 9m)],
            Rows(kernel));
        Assert.Equal(22, Applied(kernel)!.Version);
        Assert.All(executed.Steps, s => Assert.Empty(s.JournalEntries));
    }

    [Fact]
    public void PP6_after_the_update_the_press_rate_equals_a_new_companys_on_every_day_from_2009_to_2026()
    {
        // [SCENARIO] PP6 (property over every day).
        var updated = On(19);
        Assert.True(PersonApplies(updated).Committed);
        var fresh = OnVersion(20, "none", rename1500: false);
        var a = PressOf(updated);
        var b = PressOf(fresh);

        var differ = new List<string>();
        for (var day = new DateOnly(2009, 1, 1); day <= new DateOnly(2026, 12, 31); day = day.AddDays(1))
        {
            if (a.RateOn(day)?.Percent != b.RateOn(day)?.Percent)
            {
                differ.Add($"{day:yyyy-MM-dd}: {a.RateOn(day)?.Percent} vs {b.RateOn(day)?.Percent}");
            }
        }

        Assert.True(differ.Count == 0, "The updated company's PRESS rate differs from a new company's on: " + string.Join(", ", differ.Take(5)));
        Assert.Equal(9m, a.RateOn(new DateOnly(2022, 3, 15))!.Percent);
    }

    // ---------------------------------------------------------------- PP7, PP8: the tenant's own rows

    [Fact]
    public void PP7_a_company_on_19_that_fixed_press_itself_holds_nothing_and_reaches_20()
    {
        // [SCENARIO] PP7: both steps are moot; nothing waits, so the run brings the company to 20.
        var kernel = On(19, new SetTaxRate(Guid.NewGuid(), Press, Jan2022, 9m), new SetTaxRate(Guid.NewGuid(), Press, Aug2022, 5m));
        var rows = Rows(kernel);

        var result = Run(kernel, SystemRun(19, 22), Additions());

        Assert.True(result.Committed, Json(result.Errors));
        Assert.Empty(AdditionsApplied(result).Held);
        Assert.DoesNotContain(result.Steps, s => s.Command is SetTaxRate);
        Assert.Equal(rows, Rows(kernel));
        Assert.Equal(22, Applied(kernel)!.Version);
    }

    [Fact]
    public void PP8_the_correction_never_overwrites_a_rate_the_tenant_set_on_2022_01_01()
    {
        // [SCENARIO] PP8: the tenant made the 2022-01-01 row 7 %; only the 2022-08-01 row runs.
        var kernel = On(19, new SetTaxRate(Guid.NewGuid(), Press, Jan2022, 7m));

        var result = PersonApplies(kernel);

        Assert.True(result.Committed, Json(result.Errors));
        var set = result.Steps.Select(s => s.Command).OfType<SetTaxRate>().ToArray();
        Assert.Equal([(Aug2022, 5m)], set.Select(c => (c.ValidFrom, c.Percent)));
        Assert.Equal(7m, PressOf(kernel).RateOn(Jan2022)!.Percent);
        Assert.Equal(5m, PressOf(kernel).RateOn(Aug2022)!.Percent);
        Assert.Equal(22, Applied(kernel)!.Version);
    }

    [Fact]
    public void PP8_a_tenant_row_already_on_2022_08_01_is_kept_and_only_the_correction_runs()
    {
        // The builder's rate row never overwrites a row on its date; the correction still fixes January–July 2022.
        var kernel = On(19, new SetTaxRate(Guid.NewGuid(), Press, Aug2022, 6m));

        var result = PersonApplies(kernel);

        Assert.True(result.Committed, Json(result.Errors));
        Assert.Equal([(Jan2022, 9m)], result.Steps.Select(s => s.Command).OfType<SetTaxRate>().Select(c => (c.ValidFrom, c.Percent)));
        Assert.Equal((9m, 6m), (PressOf(kernel).RateOn(new DateOnly(2022, 7, 31))!.Percent, PressOf(kernel).RateOn(Aug2022)!.Percent));
    }
}
