using System.Globalization;
using NewDay.Kernel;
using NewDay.Modules.Inventory;

namespace NewDay.DemoData.Tests;

/// <summary>
/// The engine's guards for the stock stage and the scenario's place in the catalog (docs/specs/demo-data.md 2.3, 4.2, 4.6,
/// 8, 14): DD92 (<c>demo.insufficient-stock</c> before sending), the 360-plans-a-day guard of 2.3 (<c>demo.plan-too-large</c>,
/// rule <c>max-stock-plans-a-day</c>) and DD97 (the catalog, the default company name and the manifest). On <c>memory</c>.
/// </summary>
public sealed class TradingModuleTests
{
    private static Func<DemoRunSettings, DemoRunSettings> With(IDemoModule module) => s => s with { Catalog = s.Catalog.With(module) };

    [Fact]
    public async Task DD92_a_module_taking_one_unit_more_than_the_model_holds_stops_before_the_plan_is_sent()
    {
        // [SCENARIO] DD92. The test version of trading@1 is an add-on in lane stock after it (erratum DTE12): on the run's first
        // working day it receives 5 units of STO-001 at SHOP (not a SHOP item, so nothing else is there); on its third
        // working day it issues 6. The model holds 5, so the issue is one unit more than the model holds.
        // "Its third day" is the third working day (erratum DTE13).
        Assert.Equal(Trading.NthWorkingDay(Trading.Start, 3), OverIssueModule.IssueDay);
        var module = new OverIssueModule();
        var options = Trading.SmallRun() with { Modules = ["over-issue@1"] };

        var run = await Demo.RunAsync(options, configure: With(module));

        Assert.NotNull(module.Received);
        Assert.NotNull(module.Issue);
        Assert.Equal(DemoRunStatus.Failed, run.Report.Status);
        var error = Assert.IsType<TypedError>(run.Report.Error);
        Assert.Equal("demo.insufficient-stock", error.Code);
        var args = error.Args ?? new Dictionary<string, string>();
        Assert.Equal("STO-001", args["item"]);
        Assert.Equal("SHOP", args["location"]);
        Assert.True(args.ContainsKey("bin") && string.IsNullOrEmpty(args["bin"]), "Arg bin is missing or not empty at a location without bins.");
        Assert.True(args.ContainsKey("lot") && string.IsNullOrEmpty(args["lot"]), "Arg lot is missing or not empty for an untracked item.");
        Assert.Equal(6m, decimal.Parse(args["requested"], CultureInfo.InvariantCulture));
        Assert.Equal(5m, decimal.Parse(args["available"], CultureInfo.InvariantCulture));

        // The receipt committed; the issue's plan was never sent, nothing of it committed, and nothing later was sent.
        Assert.Contains(run.Committed, s => s.Plan.Plan.Commands.Any(c => c.CommandId == module.Received));
        Assert.DoesNotContain(run.Sends, s => s.Plan.Plan.Commands.Any(c => c.CommandId == module.Issue));
        Assert.DoesNotContain(run.Kernel.Audit, a => a.CommandId == module.Issue);
        Assert.DoesNotContain(run.Sends, s => s.Plan.BusinessDate > OverIssueModule.IssueDay);
        Assert.DoesNotContain(run.Sends, s => s.Plan.BusinessDate == OverIssueModule.IssueDay && s.Plan.Stage is DemoStage.Bank or DemoStage.Close);
    }

    [Fact]
    public async Task A_stock_stage_of_more_than_360_plans_a_day_is_refused_before_the_stage_is_sent()
    {
        // 2.3 and section 14: demo.plan-too-large, rule max-stock-plans-a-day, args day and plans.
        var module = new FloodModule();
        var run = await Demo.RunAsync(Trading.SmallRun() with { Modules = ["flood@1"] }, configure: With(module));

        Assert.Equal(DemoRunStatus.Failed, run.Report.Status);
        var error = Assert.IsType<TypedError>(run.Report.Error);
        Assert.Equal(("demo.plan-too-large", "max-stock-plans-a-day"), (error.Code, error.Rule));
        Assert.Equal(Demo.Iso(FloodModule.Day), error.Args?["day"]);
        Assert.True(int.Parse(error.Args!["plans"], CultureInfo.InvariantCulture) > 360);
        Assert.DoesNotContain(run.Sends, s => s.Plan.BusinessDate == FloodModule.Day && s.Plan.Lane == Trading.StockLane);
        Assert.DoesNotContain(run.Sends, s => s.Plan.BusinessDate > FloodModule.Day);
    }

    [Fact]
    public void DD97_the_catalog_lists_trading_company_1_with_its_modules_and_no_crm()
    {
        // [SCENARIO] DD97, catalog half.
        var scenario = DemoCatalog.Default.Scenario(Trading.Scenario);
        Assert.Equal(("trading-company", 1), (scenario.Code, scenario.Version));
        Assert.Equal(Trading.Modules.Order(StringComparer.Ordinal), scenario.Modules.Order(StringComparer.Ordinal));
        Assert.DoesNotContain("crm@1", scenario.Modules);
        var trading = Assert.Single(DemoCatalog.Default.Modules, m => m.Code == "trading" && m.Version == 1);
        Assert.Contains(Trading.StockLane, trading.Lanes);
        Assert.All(scenario.Modules, m => Assert.Contains(DemoCatalog.Default.Modules, x => $"{x.Code}@{x.Version}" == m));

        // projects-company@2 is still the default and unchanged (4.2).
        Assert.Equal("projects-company@2", new DemoOptions { Target = DemoTargetKind.Memory }.Scenario);
        Assert.DoesNotContain("trading@1", DemoCatalog.Default.Scenario("projects-company@2").Modules);
    }

    [Theory]
    [InlineData("trading-company@1", "Tähesaju Kontorikaup OÜ")]
    [InlineData("trading-company", "Tähesaju Kontorikaup OÜ")]
    [InlineData("projects-company@2", "Põhjatäht Konsultatsioonid OÜ")]
    public void DD97_without_company_name_the_company_is_the_scenario_s_default(string scenario, string expected)
    {
        // [SCENARIO] DD97 and section 8: the default company name is per scenario.
        var parsed = DemoCommandLine.Parse(["generate", "--target", "memory", "--scenario", scenario]);
        Assert.Null(parsed.Error);
        Assert.Equal(expected, parsed.Options!.CompanyName);

        var named = DemoCommandLine.Parse(["generate", "--target", "memory", "--scenario", scenario, "--company-name", "Minu OÜ"]);
        Assert.Equal("Minu OÜ", named.Options!.CompanyName);
    }

    [Fact]
    public async Task DD97_the_manifest_of_a_trading_company_names_trading_company_1_and_no_module()
    {
        // [SCENARIO] DD97, manifest half: generate --scenario trading-company@1 without --company-name. The first plan is
        // company.create alone with the manifest; the run stops after it. The manifest names the scenario, never its
        // modules (erratum E10, DTE3).
        var parsed = DemoCommandLine.Parse(["generate", "--target", "memory", "--scenario", "trading-company@1", "--scale", "small", "--months", "3", "--seed", "583", "--today", "2026-12-04"]);
        Assert.Null(parsed.Error);

        var run = await Demo.RunAsync(parsed.Options!, intercept: TodayTests.CancelAfterFirstPlan(out var cancel), cancellationToken: cancel.Token);

        var first = Assert.Single(run.Committed).Plan;
        var create = Assert.Single(first.Plan.Commands);
        Assert.Equal("company.create", Demo.ContractName(create));
        Assert.Equal(Trading.DefaultCompanyName, Demo.Json(create).Str("name"));
        Assert.Equal(DemoIds.Company(Trading.DefaultCompanyName), Demo.Json(create).Id("companyId"));
        var source = Assert.Single(first.Provenance.Sources);
        Assert.Equal("demo", source.Kind);
        Assert.StartsWith("trading-company@1/setup?manifest&", source.Id, StringComparison.Ordinal);
        Assert.DoesNotContain("trading@1", source.Id, StringComparison.Ordinal);
        Assert.DoesNotContain("modules", source.Id, StringComparison.Ordinal);
        Assert.Contains("seed=583", source.Id, StringComparison.Ordinal);
        Assert.Contains("today=2026-12-04", source.Id, StringComparison.Ordinal);
        Assert.Contains("scale=small", source.Id, StringComparison.Ordinal);
        Assert.Contains("months=3", source.Id, StringComparison.Ordinal);
    }

    /// <summary>DD92's test version of trading@1, as an add-on: a receipt of 5 at SHOP, then an issue of 6 there.</summary>
    private sealed class OverIssueModule() : EmptyModule("over-issue", 1, Trading.Module)
    {
        public static readonly DateOnly ReceiptDay = new(2026, 9, 1);
        public static readonly DateOnly IssueDay = new(2026, 9, 3);

        public Guid? Received { get; private set; }

        public Guid? Issue { get; private set; }

        public override IReadOnlyList<string> Lanes { get; } = [Trading.StockLane];

        public override void PlanDay(DemoModuleContext context, DateOnly day)
        {
            if (day == ReceiptDay)
            {
                var receipt = new PostStockReceipt(context.Id("receipt"), day, "SHOP", [new StockReceiptLine("STO-001", 5m, 10.00m, OffsetAccount: "4000")]);
                Received = receipt.CommandId;
                context.Plan("receipt", Trading.StockLane, Trading.StockStage, DemoActorRole.Owner, "receipt", "Sample stock for the shop window", [receipt]);
            }
            else if (day == IssueDay)
            {
                var issue = new PostStockIssue(context.Id("issue"), day, "SHOP", [new StockIssueLine("STO-001", 6m, OffsetAccount: "4000")]);
                Issue = issue.CommandId;
                context.Plan("issue", Trading.StockLane, Trading.StockStage, DemoActorRole.Owner, "issue", "Shop window samples written off", [issue]);
            }
        }
    }

    /// <summary>An add-on that plans 361 stock plans on Wed 2 Sep 2026, one more than a day's stock stage may hold.</summary>
    private sealed class FloodModule() : EmptyModule("flood", 1, Trading.Module)
    {
        public static readonly DateOnly Day = new(2026, 9, 2);

        public override IReadOnlyList<string> Lanes { get; } = [Trading.StockLane];

        public override void PlanDay(DemoModuleContext context, DateOnly day)
        {
            if (day != Day)
            {
                return;
            }

            for (var i = 0; i < 361; i++)
            {
                var receipt = new PostStockReceipt(context.Id($"r{i}"), day, "SHOP", [new StockReceiptLine("STO-001", 1m, 10.00m, OffsetAccount: "4000")]);
                context.Plan($"r{i}", Trading.StockLane, Trading.StockStage, DemoActorRole.Owner, "receipt", "One sample", [receipt]);
            }
        }
    }
}

/// <summary>
/// DD97, the <c>scenarios</c> verb: its output lists <c>trading-company@1</c> with its modules and its scales. Not run in
/// parallel with other tests, because it captures the console.
/// </summary>
[Collection(ConsoleGroup.Name)]
public sealed class TradingScenariosVerbTests
{
    [Fact]
    public async Task DD97_the_scenarios_verb_lists_trading_company_1_with_its_modules_and_scales()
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
        var line = Assert.Single(output.ToString().Split('\n'), l => l.StartsWith("trading-company@1", StringComparison.Ordinal));
        Assert.All(Trading.Modules, m => Assert.Contains(m, line, StringComparison.Ordinal));
        Assert.DoesNotContain("crm@1", line, StringComparison.Ordinal);
        Assert.Contains("small", line, StringComparison.Ordinal);
        Assert.Contains("standard", line, StringComparison.Ordinal);
    }
}

/// <summary>Tests that redirect the console run alone.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class ConsoleGroup
{
    /// <summary>The collection's name.</summary>
    public const string Name = "console";
}
