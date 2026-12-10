using System.Text.Json;
using NewDay.Contracts;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using static NewDay.Modules.Reporting.Tests.ReportingTestData;

namespace NewDay.Modules.Reporting.Tests;

/// <summary>
/// Spec docs/specs/reports-and-navigation-ui.md section 1 (#365): the report catalogue the web app's Reports page lists
/// (RN1, RN2) and the translations a result carries so an Estonian page shows the definition's own captions (RN4).
/// In memory, the framework chart of the reporting spec.
/// </summary>
public sealed class CatalogTests
{
    private static readonly CompanyId CompanyB = IsolationTests.CompanyB;

    private static Task<IReadOnlyList<ReportCatalogEntry>> Catalog(InMemoryKernel kernel) => Reports(kernel).CatalogAsync(Ct);

    private static (ReportCatalogKind Kind, string? Code, string Name, ReportParameterKind Parameters) Shape(ReportCatalogEntry e) => (e.Kind, e.Code, e.Name, e.Parameters);

    private static string? Et(IReadOnlyList<ReportText>? translations) => translations?.SingleOrDefault(t => t.Language == "et")?.Text;

    private static void GivenInB(InMemoryKernel kernel, params Command[] commands)
    {
        var context = TestContexts.Default with { Company = CompanyB };
        foreach (var command in commands)
        {
            var result = kernel.Execute(context, CommandPlan.Of(command));
            Assert.True(result.Committed && result.Succeeded, $"{ContractNameAttribute.Of(command.GetType())} must commit in B: {KernelJson.Canonical(result.Errors)}");
        }
    }

    // ---- RN1 the catalogue ----------------------------------------------------------------------------------------

    [Fact]
    public async Task RN1_the_standard_six_in_their_order_then_the_company_s_saved_definitions_never_another_company_s()
    {
        // [SCENARIO] RN1: the Reports page lists exactly what the company can run, standard ones first.
        var kernel = WithChart();
        Given(kernel, Pl(name: "Profit and loss"));
        GivenInB(kernel, IsolationTests.CompanyBCommands());
        GivenInB(kernel, Define("XYZ", [AccountsRow("A", "1*")], [Column("C")], name: "Other company's report"));

        var catalog = await Catalog(kernel);

        Assert.Equal(
            [
                (ReportCatalogKind.Statement, (string?)"TB", "Trial balance", ReportParameterKind.Period),
                (ReportCatalogKind.Statement, "BS", "Balance sheet", ReportParameterKind.AsOf),
                (ReportCatalogKind.Statement, "IS", "Income statement", ReportParameterKind.Period),
                (ReportCatalogKind.GlDetail, null, "G/L detail", ReportParameterKind.Period),
                (ReportCatalogKind.AgedReceivables, null, "Aged receivables", ReportParameterKind.AsOf),
                (ReportCatalogKind.AgedPayables, null, "Aged payables", ReportParameterKind.AsOf),
                (ReportCatalogKind.Statement, "PL", "Profit and loss", ReportParameterKind.Period),
            ],
            catalog.Select(Shape).ToArray());
        Assert.DoesNotContain(catalog, e => e.Code == "XYZ");
    }

    [Fact]
    public async Task RN1_every_standard_entry_has_its_estonian_name_and_a_saved_definition_without_translations_has_none()
    {
        var kernel = WithChart();
        Given(kernel, Pl(name: "Profit and loss"));

        var catalog = await Catalog(kernel);

        Assert.Equal(
            ["Proovibilanss", "Bilanss", "Kasumiaruanne", "Pearaamatu kanded", "Nõuete vanuseline analüüs", "Võlgade vanuseline analüüs"],
            catalog.Take(6).Select(e => Et(e.Translations)).ToArray());
        var pl = Assert.Single(catalog, e => e.Code == "PL");
        Assert.NotNull(pl.Translations);
        Assert.Empty(pl.Translations);
    }

    [Fact]
    public async Task RN1_a_company_with_no_saved_definitions_lists_only_the_standard_six()
    {
        var kernel = WithChart();
        GivenInB(kernel, IsolationTests.CompanyBCommands());
        GivenInB(kernel, Define("XYZ", [AccountsRow("A", "1*")], [Column("C")]));

        var catalog = await Catalog(kernel);

        Assert.Equal(6, catalog.Count);
        Assert.Equal(["TB", "BS", "IS"], catalog.Where(e => e.Kind == ReportCatalogKind.Statement).Select(e => e.Code).ToArray());
    }

    // ---- RN2 parameters and order of saved definitions -------------------------------------------------------------

    [Fact]
    public async Task RN2_a_definition_of_balances_only_asks_for_one_date_formula_columns_do_not_count_any_other_asks_for_a_period()
    {
        // [SCENARIO] RN2: BAL (Balance, Balance prior year, Formula) is as-of; MIX (Balance, NetChange) is a period.
        var kernel = WithChart();
        Given(
            kernel,
            Define("QQ", [AccountsRow("A", "1*")], [Column("N")], name: "Quarter") with { Translations = [new ReportText("et", "Kvartal")] },
            Define("MIX", [AccountsRow("A", "1*")], [Column("B", ReportColumnType.Balance), Column("N", ReportColumnType.NetChange)]),
            Define("BAL", [AccountsRow("A", "1*")], [Column("B", ReportColumnType.Balance), Column("P", ReportColumnType.Balance, ReportPeriod.PriorYear), FormulaColumn("D", "B - P")]));

        var catalog = await Catalog(kernel);
        var saved = catalog.Skip(6).ToArray();

        Assert.Equal(["BAL", "MIX", "QQ"], saved.Select(e => e.Code).ToArray());
        Assert.All(saved, e => Assert.Equal(ReportCatalogKind.Statement, e.Kind));
        Assert.Equal(
            [ReportParameterKind.AsOf, ReportParameterKind.Period, ReportParameterKind.Period],
            saved.Select(e => e.Parameters).ToArray());
        Assert.Equal("Kvartal", Et(saved[2].Translations));
        Assert.Equal("Quarter", saved[2].Name);
    }

    [Fact]
    public async Task RN2_saved_codes_sort_ordinally_and_a_new_version_does_not_list_a_code_twice()
    {
        var kernel = WithChart();
        Given(
            kernel,
            Define("B-2", [AccountsRow("A", "1*")], [Column("N")]),
            Define("A_1", [AccountsRow("A", "1*")], [Column("N")]),
            Define("B-10", [AccountsRow("A", "1*")], [Column("N")]),
            Define("A_1", [AccountsRow("A", "1*")], [Column("N")], name: "Second version"));

        var saved = (await Catalog(kernel)).Skip(6).ToArray();

        // Ordinal: '-' (0x2D) < '1' (0x31) < '_' (0x5F); "B-10" < "B-2" as text.
        Assert.Equal(["A_1", "B-10", "B-2"], saved.Select(e => e.Code).ToArray());
        Assert.Equal("Second version", saved[0].Name);
    }

    [Fact]
    public async Task RN1_the_catalogue_serializes_with_kebab_case_kinds_and_parameters()
    {
        // RN3 on the record: the JSON the REST route answers, as the web app reads it.
        var kernel = WithChart();

        var json = JsonSerializer.SerializeToElement(await Catalog(kernel), ContractJson.Options);
        var gl = json.EnumerateArray().ElementAt(3);
        var bs = json.EnumerateArray().ElementAt(1);

        Assert.Equal("gl-detail", gl.GetProperty("kind").GetString());
        Assert.Equal(JsonValueKind.Null, gl.GetProperty("code").ValueKind);
        Assert.Equal("period", gl.GetProperty("parameters").GetString());
        Assert.Equal(("statement", "BS", "as-of"), (bs.GetProperty("kind").GetString(), bs.GetProperty("code").GetString(), bs.GetProperty("parameters").GetString()));
        Assert.Equal("Bilanss", bs.GetProperty("translations").EnumerateArray().Single(t => t.GetProperty("language").GetString() == "et").GetProperty("text").GetString());
    }

    // ---- RN4 translations on results ------------------------------------------------------------------------------

    [Fact]
    public async Task RN4_a_trial_balance_carries_the_estonian_captions_of_its_name_columns_and_total_row_not_of_account_rows()
    {
        // [SCENARIO] RN4: the Estonian page shows Algsaldo, Deebet, ... from the built-in definition, not English.
        var kernel = WithEntries();

        var tb = await Run(kernel, StandardReports.TrialBalance, March());

        Assert.Equal("Proovibilanss", Et(tb.Translations));
        Assert.Equal(
            ["Algsaldo", "Deebet", "Kreedit", "Muutus", "Lõppsaldo"],
            tb.Columns.Select(c => Et(c.Translations)).ToArray());
        Assert.Equal("Kokku", Et(tb.Rows.Single(r => r.Code == "ACCOUNTS").Translations));
        var accountRows = tb.Rows.Where(r => r.Parent is not null).ToArray();
        Assert.NotEmpty(accountRows);
        Assert.All(accountRows, r => Assert.Empty(r.Translations));
    }

    [Fact]
    public async Task RN4_a_saved_definition_s_translations_reach_its_result_and_captions_without_them_stay_empty()
    {
        var kernel = WithEntries();
        Given(kernel, Define(
            "PL",
            [
                AccountsRow("REV", "3*", flip: true) with { Translations = [new ReportText("et", "Tulud")] },
                AccountsRow("EXP", "4*"),
                FormulaRow("NET", "REV - EXP"),
            ],
            [Column("P") with { Translations = [new ReportText("et", "Periood")] }],
            name: "Profit") with { Translations = [new ReportText("et", "Kasum")] });

        var pl = await Run(kernel, "PL", March());

        Assert.Equal("Kasum", Et(pl.Translations));
        Assert.Equal("Periood", Et(Assert.Single(pl.Columns).Translations));
        Assert.Equal("Tulud", Et(pl.Rows.Single(r => r.Code == "REV").Translations));
        Assert.Empty(pl.Rows.Single(r => r.Code == "EXP").Translations);
        Assert.Empty(pl.Rows.Single(r => r.Code == "NET").Translations);
    }

    [Fact]
    public async Task RN4_the_income_statement_and_balance_sheet_carry_their_estonian_captions_too()
    {
        var kernel = WithEntries();

        var income = await Run(kernel, StandardReports.IncomeStatement, April());
        var balance = await Run(kernel, StandardReports.BalanceSheet, Period(null, D(4, 30)));

        Assert.Equal("Kasumiaruanne", Et(income.Translations));
        Assert.Equal(["Periood", "Aasta algusest"], income.Columns.Select(c => Et(c.Translations)).ToArray());
        Assert.Equal("Perioodi tulem", Et(income.Rows.Single(r => r.Code == "RESULT").Translations));
        Assert.Equal("Bilanss", Et(balance.Translations));
        Assert.Equal(["Saldo", "Eelmine aasta"], balance.Columns.Select(c => Et(c.Translations)).ToArray());
        Assert.Equal("Kohustused ja omakapital", Et(balance.Rows.Single(r => r.Code == "LIAB_EQUITY").Translations));
    }

    [Fact]
    public async Task RN4_over_rest_json_the_member_is_translations_with_language_and_text()
    {
        var kernel = WithEntries();

        var json = JsonSerializer.SerializeToElement(await Run(kernel, StandardReports.TrialBalance, March()), ContractJson.Options);

        var et = json.GetProperty("translations").EnumerateArray().Single(t => t.GetProperty("language").GetString() == "et");
        Assert.Equal("Proovibilanss", et.GetProperty("text").GetString());
        Assert.Equal("Algsaldo", json.GetProperty("columns")[0].GetProperty("translations")[0].GetProperty("text").GetString());
        var accountRow = json.GetProperty("rows").EnumerateArray().First(r => r.GetProperty("parent").ValueKind == JsonValueKind.String);
        Assert.Equal(0, accountRow.GetProperty("translations").GetArrayLength());
    }
}
