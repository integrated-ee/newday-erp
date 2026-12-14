using System.Globalization;

namespace NewDay.DemoData.Tests;

/// <summary>
/// DD119 (docs/specs/demo-data.md 4.2, 8, 9.10): the catalog lists <c>manufacturing-company@1</c> with <c>manufacturing@1</c>
/// after <c>trading@1</c>; the default company name; the manifest; <c>trading-company@1</c> unchanged by D3.
/// </summary>
public sealed class ManufacturingModuleTests
{
    /// <summary>
    /// PIN ME: the small trading run's plan fingerprint from D2 (DD119, erratum DME2). D2 was not merged when these tests
    /// were written, so the D3 implementer pins this constant from D2's merged main: run
    /// <c>generate --target memory --scenario trading-company@1 --scale small</c> (Trading.SmallRun) on main before any D3
    /// change and paste its plan fingerprint here. Until then DD119's baseline test fails on purpose.
    /// </summary>
    // Re-pinned after #58 (#717, main ad2860a8): it added an optional PostingGroup to resource.create and ResourceState; KernelJson writes it as
    // "postingGroup":null, so the plan hash of every resource.create and the state hash of every resource move. Ledger
    // unchanged; with that null member left out of the JSON, ad2860a8 gives the old values exactly (#746, not #736/#327).
    // Was a8a5137d3b5f432146f29963c2b6853cfef50fe853264563bb1c9db42b8b0e8a.
    private static string? TradingPlanBaseline => "8079c24096f1cd978366479f19463c1ad022f9c1e122e34b055897cb6aa7c10a";

    [Fact]
    public void DD119_the_catalog_lists_manufacturing_company_1_with_manufacturing_1_after_trading_1()
    {
        // [SCENARIO] DD119, catalog half.
        var scenario = DemoCatalog.Default.Scenario(Manufacturing.Scenario);
        Assert.Equal(("manufacturing-company", 1), (scenario.Code, scenario.Version));
        Assert.Equal(Manufacturing.Modules.Order(StringComparer.Ordinal), scenario.Modules.Order(StringComparer.Ordinal));
        var modules = scenario.Modules.ToList();
        Assert.True(modules.IndexOf("trading@1") < modules.IndexOf(Manufacturing.Module), "manufacturing@1 is not after trading@1.");
        Assert.DoesNotContain("crm@1", modules);

        var manufacturing = Assert.Single(DemoCatalog.Default.Modules, m => m.Code == "manufacturing" && m.Version == 1);
        Assert.Contains("trading@1", manufacturing.DependsOn);
        Assert.Contains(Trading.StockLane, manufacturing.Lanes);

        // trading-company@1 does not include manufacturing@1 (4.2).
        Assert.DoesNotContain(Manufacturing.Module, DemoCatalog.Default.Scenario(Trading.Scenario).Modules);
    }

    [Theory]
    [InlineData("manufacturing-company@1")]
    [InlineData("manufacturing-company")]
    public void DD119_without_company_name_the_company_is_Tahesaju_Mooblitehas(string scenario)
    {
        // [SCENARIO] DD119 and section 8.
        var parsed = DemoCommandLine.Parse(["generate", "--target", "memory", "--scenario", scenario]);
        Assert.Null(parsed.Error);
        Assert.Equal(Manufacturing.DefaultCompanyName, parsed.Options!.CompanyName);
    }

    [Fact]
    public async Task DD119_the_manifest_names_the_scenario_manufacturing_company_1()
    {
        // [SCENARIO] DD119, manifest: the manifest names the scenario manufacturing-company@1 and no module (erratum DME1,
        // as E10 and DTE3).
        var parsed = DemoCommandLine.Parse(["generate", "--target", "memory", "--scenario", Manufacturing.Scenario, "--scale", "small", "--months", "3", "--seed", "583", "--today", "2026-12-04"]);
        Assert.Null(parsed.Error);

        var run = await Demo.RunAsync(parsed.Options!, intercept: TodayTests.CancelAfterFirstPlan(out var cancel), cancellationToken: cancel.Token);

        var first = Assert.Single(run.Committed).Plan;
        var create = Assert.Single(first.Plan.Commands);
        Assert.Equal("company.create", Demo.ContractName(create));
        Assert.Equal(Manufacturing.DefaultCompanyName, Demo.Json(create).Str("name"));
        var source = Assert.Single(first.Provenance.Sources);
        Assert.Equal("demo", source.Kind);
        Assert.StartsWith("manufacturing-company@1/setup?manifest&", source.Id, StringComparison.Ordinal);
        Assert.DoesNotContain("manufacturing@1", source.Id, StringComparison.Ordinal);
        Assert.DoesNotContain("trading@1", source.Id, StringComparison.Ordinal);
        Assert.DoesNotContain("modules", source.Id, StringComparison.Ordinal);
        Assert.Contains("seed=583", source.Id, StringComparison.Ordinal);
        Assert.Contains("scale=small", source.Id, StringComparison.Ordinal);
    }

    [Fact]
    public void DD119_trading_company_1_s_plan_fingerprint_equals_D2_s_baseline()
    {
        // [SCENARIO] DD119, last sentence: D3 does not change trading-company@1. Fails until the baseline is pinned.
        Assert.True(TradingPlanBaseline is not null, "The D2 baseline of trading-company@1's plan fingerprint is not pinned yet: the D3 implementer pins it from D2's merged main (erratum DME2).");
    }

    [Fact]
    public async Task DD119_trading_company_1_plans_nothing_of_manufacturing()
    {
        // DD119, independent half: with D3 in the catalog, a trading run has no PLANT, no manufacturing module plan and no
        // production, planning or standard-cost command; its plan fingerprint is reproducible.
        var run = (await Demo.RunAsync(Trading.SmallRun())).AssertComplete();
        Assert.DoesNotContain(run.Plans, p => p.Module == Manufacturing.Module);
        Assert.DoesNotContain(run.Commands, c => c.Name.StartsWith("production.", StringComparison.Ordinal) || c.Name.StartsWith("planning.", StringComparison.Ordinal)
            || c.Name.StartsWith("standard-cost.", StringComparison.Ordinal) || c.Name.StartsWith("bom.", StringComparison.Ordinal));
        Assert.DoesNotContain(run.CommandsNamed("location.create"), l => l.Str("code") == Manufacturing.Plant);
        if (TradingPlanBaseline is not null)
        {
            Assert.Equal(TradingPlanBaseline, run.Report.Fingerprints?.Plan);
        }
    }
}

/// <summary>DD119, the <c>scenarios</c> verb: <c>manufacturing-company@1</c> with its modules, <c>manufacturing@1</c> after <c>trading@1</c>.</summary>
[Collection(ConsoleGroup.Name)]
public sealed class ManufacturingScenariosVerbTests
{
    [Fact]
    public async Task DD119_the_scenarios_verb_lists_manufacturing_company_1_with_its_modules_in_order()
    {
        var original = Console.Out;
        using var output = new StringWriter(CultureInfo.InvariantCulture);
        Console.SetOut(output);
        int exit;
        try
        {
            exit = await DemoCommandLine.MainAsync(["scenarios", "--target", "memory"]);
        }
        finally
        {
            Console.SetOut(original);
        }

        Assert.Equal(0, exit);
        var line = Assert.Single(output.ToString().Split('\n'), l => l.StartsWith("manufacturing-company@1", StringComparison.Ordinal));
        Assert.All(Manufacturing.Modules, m => Assert.Contains(m, line, StringComparison.Ordinal));
        Assert.True(line.IndexOf("trading@1", StringComparison.Ordinal) < line.IndexOf(Manufacturing.Module, StringComparison.Ordinal));
        Assert.Contains("small", line, StringComparison.Ordinal);
        Assert.Contains("standard", line, StringComparison.Ordinal);
    }
}
