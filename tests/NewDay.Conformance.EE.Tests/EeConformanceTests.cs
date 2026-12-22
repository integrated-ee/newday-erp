using System.Globalization;
using System.Xml.Linq;
using NewDay.Localization.EE;
using static NewDay.Localization.EE.Tests.AnnualReports.EeAnnualReportKit;

namespace NewDay.Conformance.EE.Tests;

/// <summary>
/// docs/specs/annual-report.md EE20-EE22 (#89, increment B): the Estonian annual report files against the official et-gaap
/// 2026 taxonomy, validated by Arelle. The entity identifier scheme, media type and extension are test values: this
/// conformance says nothing about what the portal accepts (E6).
/// </summary>
[Trait("Category", "Conformance")]
public sealed class EeConformanceTests(ArelleValidator arelle) : IClassFixture<ArelleValidator>
{
    private const string CalculationInconsistency = "xbrl.5.2.5.2:calcInconsistency";

    private static async Task<string> FileAsync(string scenario)
    {
        var preview = scenario switch
        {
            "EE2" => await Report(Givens()),
            "EE5" => await Report(Closed2026()),
            "EE6" => await Report(With2027(), Y2027, new DateOnly(2028, 3, 15)),
            "EE9" => await Report(MovedInDecember(Y2026, summaries: true)),
            _ => throw new ArgumentOutOfRangeException(nameof(scenario), scenario, null),
        };
        Assert.Empty(Codes(preview.Errors));
        Assert.NotNull(preview.File);
        return preview.File.Content;
    }

    [Theory]
    [InlineData("EE2")]
    [InlineData("EE5")]
    [InlineData("EE6")]
    [InlineData("EE9")]
    public async Task EE20_the_scenarios_files_have_no_xbrl_dimensions_or_calculation_errors(string scenario)
    {
        // [SCENARIO] EE20.
        var report = await arelle.ValidateAsync(await FileAsync(scenario), Ct);

        Assert.True(report.Findings.Count == 0, report.ToString());
    }

    [Fact]
    public async Task EE20_the_validator_has_no_network() =>
        Assert.Equal(["lo"], await arelle.NetworkInterfacesAsync(Ct));

    [Theory]
    [InlineData("TotalProfitLoss", "TotalProfitLoss", "TotalProfitLossBeforeTax")]
    [InlineData("Assets", "Assets")]
    public async Task EE21_a_total_that_is_off_by_one_euro_is_a_calculation_inconsistency(string altered, params string[] reported)
    {
        // [SCENARIO] EE21: the validator is really checking, and the linkbases were loaded (E7).
        var instance = Altered(await FileAsync("EE2"), altered, value => value.Value = (decimal.Parse(value.Value, CultureInfo.InvariantCulture) + 1.00m).ToString("0.00", CultureInfo.InvariantCulture));

        var report = await arelle.ValidateAsync(instance, Ct);

        Assert.True(report.Findings.All(f => f.Code == CalculationInconsistency), report.ToString());
        Assert.Equal(
            reported.Select(element => "et-gaap:" + element).Order(StringComparer.Ordinal),
            report.Findings.Select(f => f.Concept).Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task EE22_a_file_with_every_line_in_both_columns_has_no_errors()
    {
        // [SCENARIO] EE22: every element exists with its statement's period type, and every total is the taxonomy's sum.
        var (input, _, _) = await EveryLine();
        var result = new EstonianAnnualReportFormat(TestPortal).Write(input);
        Assert.Empty(Codes(result.Errors));
        Assert.Equal(120, Facts(result.File!.Content).Length);

        var report = await arelle.ValidateAsync(result.File.Content, Ct);

        Assert.True(report.Findings.Count == 0, report.ToString());
    }

    [Fact]
    public async Task EE22_the_validator_reports_an_element_the_taxonomy_does_not_have_and_a_wrong_period_type()
    {
        // What EE22 relies on: both mistakes are findings.
        var instance = await FileAsync("EE2");

        var unknown = await arelle.ValidateAsync(Altered(instance, "PropertyPlantAndEquipment", fact => fact.Name = fact.Name.Namespace + "PropertyPlantAndEquipments"), Ct);
        Assert.True(unknown.Findings.Any(f => f.Text.Contains("PropertyPlantAndEquipments", StringComparison.Ordinal)), unknown.ToString());

        var wrongPeriod = await arelle.ValidateAsync(Altered(instance, "Revenue", fact => fact.SetAttributeValue("contextRef", "CY_END")), Ct);
        Assert.True(wrongPeriod.Findings.Any(f => f.Text.Contains("et-gaap:Revenue", StringComparison.Ordinal)), wrongPeriod.ToString());
    }

    /// <summary>The instance with its one fact on <paramref name="element"/> changed.</summary>
    private static string Altered(string instance, string element, Action<XElement> change)
    {
        var document = XDocument.Parse(instance, LoadOptions.PreserveWhitespace);
        change(Assert.Single(document.Root!.Elements(XName.Get(element, Namespace))));
        return document.Declaration + "\n" + document.ToString(SaveOptions.DisableFormatting);
    }
}
