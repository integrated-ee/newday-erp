using NewDay.Kernel;

namespace NewDay.DemoData.Tests;

/// <summary>DD19 and the option validation of docs/specs/demo-data.md 8.</summary>
public sealed class CommandLineTests
{
    private static DemoParsed Parse(params string[] args) => DemoCommandLine.Parse(args);

    private static TypedError Refused(DemoParsed parsed)
    {
        Assert.Null(parsed.Options);
        return Assert.IsType<TypedError>(parsed.Error);
    }

    private static void AssertError(DemoParsed parsed, string code, string field, string? rule = null)
    {
        var error = Refused(parsed);
        Assert.Equal(code, error.Code);
        Assert.Equal(field, error.Field);
        if (rule is not null)
        {
            Assert.Equal(rule, error.Rule);
        }
    }

    [Fact]
    public void The_small_run_parses_to_its_options()
    {
        var parsed = Parse(
            "generate", "--scenario", "projects-company@2", "--scale", "small", "--months", "3", "--seed", "406",
            "--today", "2026-12-04", "--company-name", "Testimise Konsult OÜ", "--target", "memory");

        Assert.Null(parsed.Error);
        Assert.Equal(DemoVerb.Generate, parsed.Verb);
        var expected = Demo.SmallRun();
        Assert.Empty(parsed.Options!.Modules);
        Assert.Equal(expected, parsed.Options with { Modules = expected.Modules });
    }

    [Fact]
    public void Every_option_but_the_target_has_the_spec_s_default()
    {
        var options = Parse("generate", "--target", "memory").Options!;

        Assert.Equal(DemoVerb.Verify, Parse("verify", "--target", "api", "--url", "http://localhost:5199").Verb);
        Assert.Equal("projects-company@2", options.Scenario); // #508: the latest version
        Assert.Equal(1, options.Seed);
        Assert.Equal("Põhjatäht Konsultatsioonid OÜ", options.CompanyName);
        Assert.Null(options.Today);
        Assert.Equal(24, options.Months);
        // Section 8: the default scale is standard from D1 part 2 on (part 1 defaulted to small).
        Assert.Equal(DemoScale.Standard, options.Scale);
        Assert.Equal(DemoScale.Standard, new DemoOptions { Target = DemoTargetKind.Memory }.Scale);
        Assert.Equal(4, options.Parallel);
        Assert.False(options.CheckSimulate);
        Assert.Null(options.ReportPath);
    }

    [Fact]
    public void A_scenario_without_a_version_is_its_latest_version()
    {
        Assert.Equal("projects-company@2", Parse("generate", "--target", "memory", "--scenario", "projects-company").Options!.Scenario); // #508
    }

    [Fact]
    public void The_remaining_options_parse()
    {
        var options = Parse(
            "generate", "--target", "api", "--url", "http://localhost:5199", "--parallel", "16",
            "--check-simulate", "--report", "run.json", "--months", "120").Options!;

        Assert.Equal(DemoTargetKind.Api, options.Target);
        Assert.Equal(new Uri("http://localhost:5199"), options.Url);
        // absolute-url: an absolute http or https address (localhost:5199 alone is refused below).
        Assert.Equal(16, options.Parallel);
        Assert.Empty(options.Modules);
        Assert.True(options.CheckSimulate);
        Assert.Equal("run.json", options.ReportPath);
        Assert.Equal(120, options.Months);
        Assert.Equal("Host=localhost", Parse("generate", "--target", "local", "--connection-string", "Host=localhost").Options!.ConnectionString);
    }

    [Theory]
    [InlineData("Testimise\nKonsult OÜ")]
    [InlineData("Testimise\rKonsult OÜ")]
    [InlineData("Testimise\tKonsult OÜ")]
    [InlineData("Testimise\u0000Konsult")]
    [InlineData("Testimise\u0085Konsult")]
    public void DD19_a_company_name_with_a_control_character_is_refused(string name)
    {
        // [SCENARIO] DD19: the name is joined into id names with \n, so no control character may be in it.
        AssertError(Parse("generate", "--target", "memory", "--company-name", name), "demo.invalid-option", "--company-name", "plain-text");
    }

    [Fact]
    public void DD19_a_company_name_of_101_characters_is_refused_and_100_pass()
    {
        AssertError(Parse("generate", "--target", "memory", "--company-name", new string('a', 101)), "demo.invalid-option", "--company-name", "plain-text");
        Assert.Equal(new string('ä', 100), Parse("generate", "--target", "memory", "--company-name", new string('ä', 100)).Options!.CompanyName);
    }

    [Fact]
    public void An_empty_company_name_is_refused()
    {
        // 1–100 characters (section 8); the rule for an empty name is not named by the spec.
        AssertError(Parse("generate", "--target", "memory", "--company-name", string.Empty), "demo.invalid-option", "--company-name");
    }

    [Fact]
    public async Task DD19_the_engine_refuses_a_bad_name_given_in_code_too_and_sends_nothing()
    {
        var target = new MemoryTarget();
        var before = Counts.Of(target.Kernel);

        var run = await Demo.RunAsync(Demo.SmallRun(companyName: "Kaks\nrida OÜ"), target);

        Assert.Equal(DemoRunStatus.Failed, run.Report.Status);
        Assert.Equal("demo.invalid-option", run.Report.Error?.Code);
        Assert.Equal("--company-name", run.Report.Error?.Field);
        Assert.Equal("plain-text", run.Report.Error?.Rule);
        Assert.Empty(run.Sends);
        Assert.Equal(before, Counts.Of(target.Kernel));
    }

    [Fact]
    public void The_standard_scale_is_accepted_from_part_2_on()
    {
        // Section 8, D1 part 1 note: --scale standard is no longer refused in part 2.
        var parsed = Parse("generate", "--target", "memory", "--scale", "standard");
        Assert.Null(parsed.Error);
        Assert.Equal(DemoScale.Standard, parsed.Options!.Scale);
        Assert.Equal(DemoScale.Small, Parse("generate", "--target", "memory", "--scale", "small").Options!.Scale);
    }

    [Fact]
    public void Add_on_modules_are_a_comma_separated_list_of_code_at_version()
    {
        // Section 8: --modules <code@v,…>; no longer refused in part 2.
        var parsed = Parse("generate", "--target", "memory", "--modules", "toy-coffee@1,toy-tea@2");
        Assert.Null(parsed.Error);
        Assert.Equal(["toy-coffee@1", "toy-tea@2"], parsed.Options!.Modules);
    }

    [Fact]
    public void Verify_on_its_own_against_memory_is_refused_because_a_fresh_kernel_has_nothing_to_verify()
    {
        AssertError(Parse("verify", "--target", "memory"), "demo.invalid-option", "--target", "memory-needs-generate");
        Assert.Null(Parse("generate", "--target", "memory").Error);
    }

    [Fact]
    public async Task The_engine_no_longer_refuses_the_standard_scale_given_in_code()
    {
        // The part 1 refusal (rule not-yet-available) is gone: the standard scale starts like any run. Cancelled after
        // its first plan, the run committed company.create with a manifest naming scale=standard.
        var options = Demo.SmallRun() with { Scale = DemoScale.Standard, Months = 24 };

        var run = await Demo.RunAsync(options, intercept: TodayTests.CancelAfterFirstPlan(out var cancel), cancellationToken: cancel.Token);

        Assert.NotEqual("not-yet-available", run.Report.Error?.Rule);
        Assert.Equal(DemoRunStatus.Cancelled, run.Report.Status);
        var source = Assert.Single(Assert.Single(run.Committed).Plan.Provenance.Sources);
        Assert.Contains("scale=standard", source.Id, StringComparison.Ordinal);
        Assert.Contains("months=24", source.Id, StringComparison.Ordinal);
    }

    [Fact]
    public void The_target_is_required()
    {
        AssertError(Parse("generate", "--seed", "1"), "demo.option-required", "--target");
    }

    [Theory]
    [InlineData("--today", "2026-02-30", "date")]
    [InlineData("--today", "4.12.2026", "date")]
    [InlineData("--seed", "abc", "integer")]
    [InlineData("--seed", "1.5", "integer")]
    [InlineData("--months", "x", "integer")]
    [InlineData("--months", "2", "range")]
    [InlineData("--months", "121", "range")]
    [InlineData("--parallel", "0", "range")]
    [InlineData("--parallel", "17", "range")]
    [InlineData("--scale", "big", "one-of")]
    [InlineData("--url", "localhost:5199", "absolute-url")]
    [InlineData("--url", "/plans", "absolute-url")]
    public void A_malformed_value_is_refused_with_its_rule(string option, string value, string rule)
    {
        AssertError(Parse("generate", "--target", "memory", option, value), "demo.invalid-option", option, rule);
    }

    [Fact]
    public void An_unknown_target_is_refused()
    {
        AssertError(Parse("generate", "--target", "production"), "demo.invalid-option", "--target", "one-of");
    }

    [Theory]
    [InlineData("--token")]
    [InlineData("--password")]
    [InlineData("--sead")]
    public void An_unknown_option_is_refused_so_a_token_never_comes_from_the_command_line(string option)
    {
        AssertError(Parse("generate", "--target", "memory", option, "secret"), "demo.unknown-option", option);
    }

    [Fact]
    public void A_repeated_option_is_refused()
    {
        AssertError(Parse("generate", "--target", "memory", "--seed", "1", "--seed", "2"), "demo.duplicate-option", "--seed");
    }

    [Fact]
    public void Months_3_and_120_are_the_bounds()
    {
        Assert.Equal(3, Parse("generate", "--target", "memory", "--months", "3").Options!.Months);
        Assert.Equal(120, Parse("generate", "--target", "memory", "--months", "120").Options!.Months);
    }
}

/// <summary>DD18 on <c>memory</c>, the default Today and Start (docs/specs/demo-data.md 1.3, 2.4).</summary>
public sealed class TodayTests
{
    [Fact]
    public async Task DD18_a_Today_one_day_after_the_system_date_is_refused_and_nothing_is_sent()
    {
        // [SCENARIO] DD18 (memory): Today 4 Dec 2026 on a system date of 3 Dec.
        var target = new MemoryTarget();
        var before = Counts.Of(target.Kernel);

        var run = await Demo.RunAsync(Demo.SmallRun(), target, systemDate: Demo.Today.AddDays(-1));

        Assert.Equal(DemoRunStatus.Failed, run.Report.Status);
        Assert.Equal("demo.today-in-future", run.Report.Error?.Code);
        Assert.Equal("--today", run.Report.Error?.Field);
        Assert.Empty(run.Sends);
        Assert.Equal(before, Counts.Of(target.Kernel));
        Assert.Null(run.Report.Fingerprints);
    }

    [Fact]
    public async Task Today_equal_to_the_system_date_passes_the_guard()
    {
        var run = await Demo.RunAsync(Demo.SmallRun(), systemDate: Demo.Today, intercept: CancelAfterFirstPlan(out var cancel), cancellationToken: cancel.Token);

        Assert.NotEqual("demo.today-in-future", run.Report.Error?.Code);
        Assert.NotEmpty(run.Committed);
    }

    [Fact]
    public async Task Without_today_the_run_uses_the_system_date()
    {
        var run = await Demo.RunAsync(Demo.SmallRun() with { Today = null }, systemDate: new DateOnly(2026, 11, 17), intercept: CancelAfterFirstPlan(out var cancel), cancellationToken: cancel.Token);

        Assert.Equal(new DateOnly(2026, 11, 17), run.Report.Today);
        Assert.Equal(new DateOnly(2026, 8, 1), run.Report.Start);
    }

    [Theory]
    [InlineData("2026-12-04", 3, "2026-09-01")]
    [InlineData("2026-12-04", 24, "2024-12-01")]
    [InlineData("2026-01-31", 3, "2025-10-01")]
    [InlineData("2026-03-01", 120, "2016-03-01")]
    public async Task Start_is_the_first_of_the_month_months_before_Today_s_month(string today, int months, string start)
    {
        // 2.4: Today 4 Dec 2026 → Start 1 Dec 2024 for 24 months, 1 Sep 2026 for 3.
        var options = Demo.SmallRun(today: DateOnly.Parse(today, System.Globalization.CultureInfo.InvariantCulture)) with { Months = months };

        var run = await Demo.RunAsync(options, intercept: CancelAfterFirstPlan(out var cancel), cancellationToken: cancel.Token);

        Assert.Equal(DateOnly.Parse(start, System.Globalization.CultureInfo.InvariantCulture), run.Report.Start);
        Assert.Equal(DemoRunStatus.Cancelled, run.Report.Status);
    }

    [Fact]
    public async Task The_first_plan_is_company_create_alone_with_the_manifest()
    {
        // 2.6: company.create runs alone in the first plan; its demo source carries the manifest.
        var run = await Demo.RunAsync(Demo.SmallRun(), intercept: CancelAfterFirstPlan(out var cancel), cancellationToken: cancel.Token);

        var first = run.Committed[0].Plan;
        var command = Assert.Single(first.Plan.Commands);
        Assert.Equal("company.create", Demo.ContractName(command));
        Assert.Equal(DemoIds.Company(Demo.CompanyName), Demo.Json(command).Id("companyId"));
        Assert.Equal(DemoActorRole.Owner, first.Actor);
        var source = Assert.Single(first.Provenance.Sources);
        Assert.Equal("demo", source.Kind);
        Assert.StartsWith("projects-company@2/setup?manifest&", source.Id, StringComparison.Ordinal);
        Assert.Contains("seed=406", source.Id, StringComparison.Ordinal);
        Assert.Contains("today=2026-12-04", source.Id, StringComparison.Ordinal);
        Assert.Contains("scale=small", source.Id, StringComparison.Ordinal);
        Assert.Contains("months=3", source.Id, StringComparison.Ordinal);
        Assert.True(source.Id.Length <= 200);
        Assert.True(first.Provenance.Vouched);
    }

    /// <summary>Cancels the run as soon as its first plan has committed.</summary>
    internal static DemoPlanInterceptor CancelAfterFirstPlan(out CancellationTokenSource cancel)
    {
        var source = CancellationTokenSource.CreateLinkedTokenSource(Demo.Ct);
        cancel = source;
        return async (plan, mode, next, ct) =>
        {
            var result = await next(plan, mode, ct);
            if (mode == ExecutionMode.Execute && result.Committed)
            {
                await source.CancelAsync();
            }

            return result;
        };
    }
}
