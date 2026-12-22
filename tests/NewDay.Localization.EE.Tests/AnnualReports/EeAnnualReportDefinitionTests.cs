using System.Globalization;
using CsCheck;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using NewDay.Modules.Reporting;
using static NewDay.Localization.EE.Tests.AnnualReports.EeAnnualReportKit;

namespace NewDay.Localization.EE.Tests.AnnualReports;

/// <summary>
/// The definition <c>EE-ANNUAL</c>, version 2026-01-01 (docs/specs/annual-report.md section 6, EE14, E2-E5, E12), as the
/// slot <c>reporting.annual-report-definitions</c> offers it.
/// </summary>
public sealed class EeAnnualReportDefinitionTests
{
    /// <summary>The definition computed over a chart without books, which gives each total's operand lines.</summary>
    private static AnnualReportComputed Compute(AnnualReportDefinition definition, IReadOnlyDictionary<string, decimal> entered) =>
        AnnualReportComputation.Compute(new AnnualReportComputationInput(
            definition,
            [],
            new Dictionary<string, AnnualReportLineResult>(),
            new AnnualReportColumnInput(
                new AnnualReportYear(Y2026, D(12, 31)),
                AnnualReportComparativesSource.Entered,
                null,
                [.. entered.Select(e => new AnnualReportComparativeAmount(e.Key, e.Value))]),
            null,
            null));

    [Fact]
    public async Task EE14_the_definition_is_the_specs_table_line_by_line()
    {
        // [SCENARIO] EE14: order, code, kind, sign, required flag, element, both labels, operands and default mapping of
        // the 60 rows. Arelle cannot see a swap of two lines of one sum (EE22); this test can.
        var definition = await OfferedDefinition();
        var operands = Compute(definition, new Dictionary<string, decimal>()).Statements.SelectMany(s => s.Lines).ToDictionary(l => l.Code, l => l.Operands, StringComparer.Ordinal);

        Assert.Equal(60, EeAnnualReportTable.Rows.Count);
        var expected = EeAnnualReportTable.Rows.Select(r => string.Join(
            " | ",
            r.Statement,
            r.Code,
            r.Kind,
            r.Sign?.ToString() ?? "-",
            r.Required,
            "et-gaap:" + r.Element,
            r.Et,
            r.En,
            string.Join(" + ", r.Operands),
            string.Join(", ", r.Selectors.Order(StringComparer.Ordinal))));
        var actual = definition.Statements.SelectMany(s => s.Lines.Select(l => string.Join(
            " | ",
            s.Code,
            l.Code,
            l.Kind,
            l.Kind == AnnualReportLineKind.Total ? "-" : l.Sign.ToString(),
            l.Required,
            l.Element,
            l.Labels.GetValueOrDefault("et"),
            l.Labels.GetValueOrDefault("en"),
            string.Join(" + ", operands[l.Code]),
            string.Join(", ", definition.DefaultMapping
                .Where(m => m.Line == l.Code)
                .SelectMany(m => m.Selector.Split(',', StringSplitOptions.TrimEntries))
                .Order(StringComparer.Ordinal)))));
        Assert.Equal(string.Join(Environment.NewLine, expected), string.Join(Environment.NewLine, actual));
        Assert.All(definition.Statements.SelectMany(s => s.Lines), l => Assert.Equal(["en", "et"], l.Labels.Keys.Order(StringComparer.Ordinal)));
        // No default row names a line the table does not have.
        Assert.All(definition.DefaultMapping, m => Assert.Equal(AnnualReportLineKind.Mapped, EeAnnualReportTable.Row(m.Line).Kind));
    }

    [Fact]
    public async Task EE14_the_definitions_head_statements_and_checks_are_the_specs()
    {
        var definition = await OfferedDefinition();

        Assert.Equal((V2026, "et-gaap 2026-01-01", "ee-xbrl"), (definition.ValidFrom, definition.Taxonomy, definition.FormatCode));
        Assert.Equal([("BS", StatementKind.BalanceAtEnd), ("IS", StatementKind.ChangeOverYear)], definition.Statements.Select(s => (s.Code, s.Kind)));
        Assert.All(definition.Statements, s => Assert.Equal(["en", "et"], s.Labels.Where(l => !string.IsNullOrWhiteSpace(l.Value)).Select(l => l.Key).Order(StringComparer.Ordinal)));
        Assert.Equal(
            [new AnnualReportCheck("balance-sheet-balances", "ASSETS", "LIAB_EQUITY"), new AnnualReportCheck("result-matches", "YEAR_RESULT", "PROFIT")],
            definition.Checks);
        // E5: no dimensions.
        Assert.All(definition.Statements.SelectMany(s => s.Lines), l => Assert.Empty(l.Members));
    }

    [Fact]
    public async Task Only_an_estonian_company_is_offered_the_definition()
    {
        var kernel = new InMemoryKernel(ModulesWith(TestPortal));

        Assert.Equal([Definition], (await Offered(kernel)).Select(d => d.Code));
        Assert.Empty(await Offered(kernel, "LV"));
    }

    [Fact]
    public async Task Every_account_number_gets_the_line_of_the_tables_ranges()
    {
        // The default mapping's behaviour, not its text: the single accounts 3510, 3520, 4510 and 4520 win over the ranges
        // of OTHER_FINANCE that contain them (E12), the range ends are inclusive, and the gaps stay unmapped.
        var definition = await OfferedDefinition();

        var wrong = new List<string>();
        for (var number = 1000; number <= 9999; number++)
        {
            var account = number.ToString(CultureInfo.InvariantCulture);
            var category = number switch
            {
                < 2000 => AccountCategory.Asset,
                < 2800 => AccountCategory.Liability,
                < 3000 => AccountCategory.Equity,
                < 4000 => AccountCategory.Income,
                _ => AccountCategory.Expense,
            };
            var expected = EeAnnualReportTable.DefaultLine(number);
            var actual = AnnualReportVersions.DefaultLine(definition, account, category);
            if (expected != actual)
            {
                wrong.Add($"{account}: expected {expected ?? "none"}, got {actual ?? "none"}");
            }
        }

        Assert.Empty(wrong);
        Assert.Equal(
            ("OTHER_INCOME", "OTHER_INCOME", "OTHER_EXPENSES", "OTHER_EXPENSES", "OTHER_FINANCE", "OTHER_FINANCE"),
            (EeAnnualReportTable.DefaultLine(3510), EeAnnualReportTable.DefaultLine(3520), EeAnnualReportTable.DefaultLine(4510), EeAnnualReportTable.DefaultLine(4520), EeAnnualReportTable.DefaultLine(3511), EeAnnualReportTable.DefaultLine(4500)));
    }

    [Fact]
    public async Task Every_total_is_the_plain_sum_of_its_operands_for_any_amounts()
    {
        // [INVARIANT] Every total equals its formula over its operand lines (AR103), with weight +1 for every operand (E3,
        // E4): the operand list of EE14 does not show a minus or a factor.
        var definition = await OfferedDefinition();
        var lines = EeAnnualReportTable.Mapped.Select(r => r.Code).Append("YEAR_RESULT").ToArray();

        Gen.Int[-100_000_000, 100_000_000].Array[lines.Length].Sample(cents =>
        {
            var entered = lines.Select((code, i) => (code, amount: cents[i] / 100m)).ToDictionary(x => x.code, x => x.amount, StringComparer.Ordinal);
            var expected = new Dictionary<string, decimal>(entered, StringComparer.Ordinal);
            foreach (var row in EeAnnualReportTable.Rows.Where(r => r.Kind == AnnualReportLineKind.Total))
            {
                expected[row.Code] = row.Operands.Sum(o => expected[o]);
            }

            var computed = Compute(definition, entered).Statements.SelectMany(s => s.Lines);
            Assert.Equal(EeAnnualReportTable.Rows.Select(r => $"{r.Code} {Text(expected[r.Code])}"), computed.Select(l => $"{l.Code} {Text(l.Current?.Value)}"));
        }, iter: 100);
    }
}
