using NewDay.Host.Identity;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Reporting.Tests.AnnualReports.ArTestData;
using static NewDay.Modules.Reporting.Tests.ReportingTestData;

namespace NewDay.Modules.Reporting.Tests.AnnualReports;

/// <summary>docs/specs/annual-report.md section 2, "Mapping" (#89, increment A): AR20–AR27 and AR57.</summary>
public sealed class ArMappingTests
{
    private const string LineSlot = "reporting.annual-report-line";

    private static StreamId MappingRecord => AnnualReportStreams.Mapping(Company, Definition);

    private static StoredRecordVersion[] Versions(InMemoryKernel kernel) => [.. kernel.RecordVersions.Where(v => v.Record == MappingRecord).OrderBy(v => v.Version)];

    private static SetAnnualReportMapping Map(params (string Account, string? Line)[] rows) =>
        new(Id(), Definition, [.. rows.Select(r => new AnnualReportMappingRowInput(r.Account, r.Line))]);

    private static AnnualReportMappingAccount Account(AnnualReportMappingView view, string account) => Assert.Single(view.Accounts, a => a.Account == account);

    [Fact]
    public void AR_the_record_keys_are_the_specs()
    {
        Assert.Equal($"annual-report.mapping/{Company.Value:D}:T-AR", AnnualReportStreams.Mapping(Company, "T-AR").ToString());
        Assert.Equal($"annual-report.comparatives/{Company.Value:D}:T-AR:2026-01-01", AnnualReportStreams.Comparatives(Company, "T-AR", Y2026).ToString());
    }

    [Fact]
    public async Task AR20_set_mapping_saves_version_1_and_the_mapping_read_shows_company_and_default_sources()
    {
        // [SCENARIO] AR20.
        var kernel = Givens();

        var result = SimulateThenExecute(kernel, Map((Retained, "CAPITAL")));

        Assert.True(result.Committed && result.Succeeded, Json(result.Errors));
        var saved = Assert.Single(result.Records);
        Assert.Equal((MappingRecord, 1L), (saved.Record, saved.Version));
        var version = Assert.Single(Versions(kernel));
        Assert.Equal(Json(new AnnualReportMappingState([new AnnualReportMappingRow(Retained, "CAPITAL")])), Json(version.State));

        var view = await Mapping(kernel);
        Assert.Equal((Retained, "CAPITAL", AnnualReportLineSource.Company, "CAPITAL"), (Account(view, Retained).Account, Account(view, Retained).Line, Account(view, Retained).Source, Account(view, Retained).CompanyLine));
        Assert.Equal(("CASH", AnnualReportLineSource.Default, (string?)null), (Account(view, Bank).Line, Account(view, Bank).Source, Account(view, Bank).CompanyLine));
        // Every account of the chart, in account order, with its 2026 amount from the books.
        Assert.Equal(["1000", "1200", "2100", "2410", "2900", "2950", "3000", "3100", "4000", "4100"], view.Accounts.Select(a => a.Account));
        Assert.Equal(2940.00m, Account(view, Bank).Current);
        Assert.DoesNotContain(view.Accounts, a => a.UnmappedWithAmount);
    }

    [Fact]
    public void AR21_setting_the_same_row_again_saves_nothing_and_its_simulation_writes_nothing()
    {
        // [SCENARIO] AR21.
        var kernel = Givens();
        Run(kernel, Map((Retained, "CAPITAL")));

        var simulated = kernel.Simulate(TestContexts.Default, CommandPlan.Of(Map((Retained, "CAPITAL"))));
        var executed = kernel.Execute(TestContexts.Default, CommandPlan.Of(Map((Retained, "CAPITAL"))));

        Assert.True(simulated.Succeeded, Json(simulated.Errors));
        Assert.Empty(simulated.Records);
        Assert.True(executed.Succeeded, Json(executed.Errors));
        Assert.Empty(executed.Records);
        Assert.Single(Versions(kernel));
    }

    [Fact]
    public async Task AR22_a_null_line_removes_the_row_back_to_the_default_as_version_2()
    {
        // [SCENARIO] AR22: record.versions lists versions 1 and 2 with their commands and times.
        var clock = new TestClock(SetupAt);
        var kernel = Givens(clock: clock);
        var first = Map((Retained, "CAPITAL"));
        var second = Map((Retained, null));
        clock.Now = LaterAt;
        Run(kernel, first);
        clock.Now = LaterAt.AddHours(1);

        var result = SimulateThenExecute(kernel, second);

        Assert.True(result.Committed, Json(result.Errors));
        var versions = Versions(kernel);
        Assert.Equal([1L, 2L], versions.Select(v => v.Version));
        Assert.Equal([first.CommandId, second.CommandId], versions.Select(v => v.CommandId));
        Assert.Equal([LaterAt, LaterAt.AddHours(1)], versions.Select(v => v.CommittedAt));
        Assert.Equal(Json(new AnnualReportMappingState([])), Json(versions[1].State));
        var view = await Mapping(kernel);
        Assert.Equal(("RETAINED", AnnualReportLineSource.Default, (string?)null), (Account(view, Retained).Line, Account(view, Retained).Source, Account(view, Retained).CompanyLine));
    }

    [Fact]
    public void AR23_every_bad_row_is_refused_and_nothing_is_saved()
    {
        // [SCENARIO] AR23.
        var kernel = Givens();

        var result = SimulateThenExecute(kernel, Map(("3000", "CASH"), ("1000", "REVENUE"), ("9999", "CASH"), ("1200", "ASSETS"), ("1200", "CASH"), ("2100", "NOPE")));

        Assert.False(result.Committed);
        Assert.Equal(
            new[]
            {
                (AnnualReportErrors.MappingWrongStatement, "rows[0].line"),
                (AnnualReportErrors.MappingWrongStatement, "rows[1].line"),
                ("account.not-found", "rows[2].account"),
                (AnnualReportErrors.LineUnknown, "rows[3].line"),
                (AnnualReportErrors.MappingDuplicateAccount, "rows[4].account"),
                (AnnualReportErrors.LineUnknown, "rows[5].line"),
            }.Order(),
            result.Errors.Select(e => (e.Code, e.Field!)).Order());
        AssertError(Assert.Single(result.Errors, e => e.Field == "rows[0].line"), AnnualReportErrors.MappingWrongStatement, "rows[0].line", "mapping-fits-statement",
            ("account", "3000"), ("category", "income"), ("line", "CASH"), ("statement", "BS"));
        AssertError(Assert.Single(result.Errors, e => e.Field == "rows[1].line"), AnnualReportErrors.MappingWrongStatement, "rows[1].line", "mapping-fits-statement",
            ("account", "1000"), ("category", "asset"), ("line", "REVENUE"), ("statement", "IS"));
        AssertError(Assert.Single(result.Errors, e => e.Field == "rows[3].line"), AnnualReportErrors.LineUnknown, "rows[3].line", "line-mappable", ("line", "ASSETS"), ("definition", Definition));
        AssertError(Assert.Single(result.Errors, e => e.Field == "rows[4].account"), AnnualReportErrors.MappingDuplicateAccount, "rows[4].account", "mapping-rows", ("account", "1200"));
        Assert.Empty(Versions(kernel));
    }

    [Fact]
    public void AR23_an_unknown_definition_is_refused()
    {
        var kernel = Givens();

        var result = SimulateThenExecute(kernel, new SetAnnualReportMapping(Id(), "NOPE", [new AnnualReportMappingRowInput(Retained, "CAPITAL")]));

        AssertError(Assert.Single(result.Errors), AnnualReportErrors.DefinitionUnknown, "definition", "definition-offered", ("definition", "NOPE"));
    }

    [Fact]
    public void AR23_more_than_2000_rows_after_the_change_is_refused()
    {
        // set-mapping: at most 2000 rows in the record after the change; the chart has the accounts, so only the count fails.
        var kernel = Givens();
        var accounts = Enumerable.Range(0, 2001).Select(i => (13000 + i).ToString(System.Globalization.CultureInfo.InvariantCulture)).ToArray();
        Run(kernel, [.. accounts.Select(a => (Command)ReportingTestData.Account(a, "Receivable " + a, Finance.AccountCategory.Asset))]);

        var result = SimulateThenExecute(kernel, Map([.. accounts.Select(a => (a, (string?)"RECEIVABLES"))]));

        var error = Assert.Single(result.Errors);
        AssertError(error, AnnualReportErrors.MappingTooManyRows, "rows", "mapping-rows", ("count", "2001"));
        Assert.Empty(Versions(kernel));
    }

    [Fact]
    public void AR24_the_two_commands_need_reporting_admin()
    {
        // [SCENARIO] AR24: a member without reporting.admin gets 403 auth.missing-scope; the host refuses by this catalog
        // (the generic scope check is tested in NewDay.Host.Tests).
        Assert.Equal("reporting.admin", ScopeCatalog.Default.ScopeFor("annual-report.set-mapping"));
        Assert.Equal("reporting.admin", ScopeCatalog.Default.ScopeFor("annual-report.set-comparatives"));
        Assert.Contains("annual-report.set-mapping", ScopeCatalog.Default.CommandsOf("reporting.admin"));
        Assert.Contains("annual-report.set-comparatives", ScopeCatalog.Default.CommandsOf("reporting.admin"));
        Assert.Contains("reporting.define-report", ScopeCatalog.Default.CommandsOf("reporting.admin"));
    }

    [Fact]
    public async Task AR25_an_agent_with_reporting_admin_may_set_the_mapping()
    {
        // [SCENARIO] AR25: commits as AR20.
        var kernel = Givens();

        var result = SimulateThenExecute(kernel, Map((Retained, "CAPITAL")), TestContexts.AgentForUser);

        Assert.True(result.Committed && result.Succeeded, Json(result.Errors));
        Assert.Equal(Json(new AnnualReportMappingState([new AnnualReportMappingRow(Retained, "CAPITAL")])), Json(Assert.Single(Versions(kernel)).State));
        Assert.Equal(AnnualReportLineSource.Company, Account(await Mapping(kernel), Retained).Source);
    }

    [Fact]
    public async Task AR26_a_bound_outside_rule_answers_and_the_mapping_read_shows_source_rule()
    {
        // [SCENARIO] AR26: t.by-name maps accounts named "Bank" to CASH and passes the rest on.
        var plain = await Ar1(Givens());
        var kernel = Givens(new ArSetup(Extra: [new TestLineRuleModule()]));
        Run(kernel, new SetRuleBinding(Id(), LineSlot, TestLineRuleModule.Provider));

        var preview = await Ar1(kernel);
        var view = await Mapping(kernel);

        Assert.Equal(Values(plain), Values(preview));
        Assert.Equal(plain.File!.Content, preview.File!.Content);
        Assert.Equal(("CASH", AnnualReportLineSource.Rule), (Account(view, Bank).Line, Account(view, Bank).Source));
        Assert.Equal(("RECEIVABLES", AnnualReportLineSource.Default), (Account(view, Receivables).Line, Account(view, Receivables).Source));
    }

    [Fact]
    public async Task AR27_a_rule_answer_on_the_wrong_statement_refuses_the_read()
    {
        // [SCENARIO] AR27: the provider maps 3000 (income) to CASH; the slot's check refuses it on the provider step.
        var kernel = Givens(new ArSetup(Extra: [new TestLineRuleModule(mapRevenueToCash: true)]));
        Run(kernel, new SetRuleBinding(Id(), LineSlot, TestLineRuleModule.Provider));

        var errors = await RefusedAsync(() => Ar1(kernel));

        var error = Assert.Single(errors);
        AssertError(error, KernelErrorCodes.RuleResultInvalid, error.Field, args: [("slot", LineSlot), ("provider", TestLineRuleModule.Provider)]);
        Assert.Equal("rule-binding.set", error.Suggestion?.Command);
    }

    [Fact]
    public async Task AR57_simulating_set_mapping_returns_the_version_and_writes_nothing()
    {
        // [SCENARIO] AR57: reads see committed state only.
        var kernel = Givens();

        var simulated = kernel.Simulate(TestContexts.Default, CommandPlan.Of(Map((Retained, "CAPITAL"))));

        Assert.True(simulated.Succeeded, Json(simulated.Errors));
        Assert.False(simulated.Committed);
        var record = Assert.Single(simulated.Records);
        Assert.Equal((MappingRecord, 1L), (record.Record, record.Version));
        Assert.Equal(Json(new AnnualReportMappingState([new AnnualReportMappingRow(Retained, "CAPITAL")])), Json(record.State));
        Assert.Empty(Versions(kernel));
        Assert.Equal(("RETAINED", AnnualReportLineSource.Default), (Account(await Mapping(kernel), Retained).Line, Account(await Mapping(kernel), Retained).Source));
    }
}
