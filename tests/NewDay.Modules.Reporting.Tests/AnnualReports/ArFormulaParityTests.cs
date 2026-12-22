using System.Globalization;
using System.Text.Json.Nodes;
using static NewDay.Modules.Reporting.Tests.AnnualReports.ArTestData;

namespace NewDay.Modules.Reporting.Tests.AnnualReports;

/// <summary>
/// docs/specs/annual-report.md AR64 (#89, increment C): the browser computes the comparatives' totals "from the same
/// formulas". The cases in <c>Golden/formula-cases.json</c> are shared with the web app's <c>totals.test.ts</c>; both
/// evaluators must give the amounts written there.
/// </summary>
public sealed class ArFormulaParityTests
{
    private static JsonArray Cases() =>
        Assert.IsType<JsonArray>(JsonNode.Parse(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "AnnualReports", "Golden", "formula-cases.json"))));

    public static TheoryData<string> Names()
    {
        var names = new TheoryData<string>();
        foreach (var item in Cases())
        {
            names.Add(item!["name"]!.GetValue<string>());
        }

        return names;
    }

    private static decimal Amount(JsonNode? node) => decimal.Parse(node!.GetValue<string>(), NumberStyles.Number, CultureInfo.InvariantCulture);

    [Theory]
    [MemberData(nameof(Names))]
    public void AR64_an_entered_column_totals_as_the_shared_cases_say(string name)
    {
        var item = Assert.Single(Cases(), c => (string?)c!["name"] == name)!;
        AnnualReportLine[] lines =
        [
            .. item["lines"]!.AsArray().Select(l => (string?)l!["formula"] is { } formula
                ? new AnnualReportLine(l["code"]!.GetValue<string>(), TestAnnualReportModule.Labels("x", "x"), "t:x", AnnualReportLineKind.Total, Formula: formula)
                : new AnnualReportLine(l["code"]!.GetValue<string>(), TestAnnualReportModule.Labels("x", "x"), "t:x", AnnualReportLineKind.Mapped)),
        ];
        var definition = TestAnnualReportModule.Definition2020() with
        {
            Statements = [new AnnualReportStatement("BS", TestAnnualReportModule.Labels("x", "x"), StatementKind.BalanceAtEnd, lines)],
            Checks = [],
            DefaultMapping = [],
        };
        AnnualReportComparativeAmount[] entered = [.. item["entered"]!.AsObject().Select(e => new AnnualReportComparativeAmount(e.Key, Amount(e.Value)))];
        var none = new AnnualReportLegTotals([], []);

        var computed = AnnualReportComputation.Compute(new AnnualReportComputationInput(
            definition,
            [],
            new Dictionary<string, AnnualReportLineResult>(StringComparer.Ordinal),
            new AnnualReportColumnInput(new AnnualReportYear(Y2026, new DateOnly(2026, 12, 31)), AnnualReportComparativesSource.Books, none, null),
            new AnnualReportColumnInput(new AnnualReportYear(Y2025, new DateOnly(2025, 12, 31)), AnnualReportComparativesSource.Entered, null, entered),
            null));

        var prior = computed.Statements.SelectMany(s => s.Lines).ToDictionary(l => l.Code, l => l.Prior?.Value, StringComparer.Ordinal);
        Assert.All(item["totals"]!.AsObject(), t => Assert.Equal(Amount(t.Value), prior[t.Key]));
    }
}
