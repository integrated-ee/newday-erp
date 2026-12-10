using static NewDay.Modules.Documents.Tests.DocumentsTestData;

namespace NewDay.Modules.Documents.Tests;

/// <summary>Spec D15: the filters' fixed formats per language, directly and through a template.</summary>
public sealed class FormattingTests
{
    private const string Nbsp = " ";

    [Theory]
    [InlineData(1234.5, "et", "1" + Nbsp + "234,50")]
    [InlineData(1234.5, "en", "1,234.50")]
    [InlineData(1234567.891, "et", "1" + Nbsp + "234" + Nbsp + "567,89")]
    [InlineData(0.005, "en", "0.01")] // half away from zero
    [InlineData(-0.005, "en", "-0.01")]
    [InlineData(-1234.5, "et", "-1" + Nbsp + "234,50")]
    [InlineData(0, "et", "0,00")]
    [InlineData(999.999, "en", "1,000.00")]
    public void D15_money_uses_fixed_separators_and_two_decimals(double amount, string language, string expected) =>
        Assert.Equal(expected, DocumentFormatting.Money((decimal)amount, language));

    [Fact]
    public void D15_money_can_use_other_decimals() =>
        Assert.Equal("1,235", DocumentFormatting.Money(1234.5m, "en", 0));

    [Theory]
    [InlineData(3, "et", "3")]
    [InlineData(1.5, "et", "1,5")]
    [InlineData(1.5, "en", "1.5")]
    [InlineData(0.000001, "en", "0.000001")]
    [InlineData(2.500000, "en", "2.5")]
    public void D15_quantity_drops_trailing_zeros(double value, string language, string expected) =>
        Assert.Equal(expected, DocumentFormatting.Quantity((decimal)value, language));

    [Theory]
    [InlineData(24, "et", "24%")]
    [InlineData(9.5, "et", "9,5%")]
    [InlineData(9.5, "en", "9.5%")]
    [InlineData(0, "en", "0%")]
    public void D15_percent_has_significant_decimals_and_no_space(double value, string language, string expected) =>
        Assert.Equal(expected, DocumentFormatting.Percent((decimal)value, language));

    [Theory]
    [InlineData(1234.5, "et", "1" + Nbsp + "234,5")]
    [InlineData(1234.5, "en", "1,234.5")]
    [InlineData(12, "en", "12")]
    public void D15_number_has_group_separators_and_significant_decimals(double value, string language, string expected) =>
        Assert.Equal(expected, DocumentFormatting.Number((decimal)value, language));

    [Theory]
    [InlineData("et", "05.11.2026")]
    [InlineData("en", "5 Nov 2026")]
    public void D15_dates_have_one_fixed_form_per_language(string language, string expected) =>
        Assert.Equal(expected, DocumentFormatting.Date(Nov5, language));

    [Fact]
    public void D15_english_months_are_abbreviated_for_every_month() =>
        Assert.Equal(
            ["1 Jan 2026", "1 Feb 2026", "1 Mar 2026", "1 Apr 2026", "1 May 2026", "1 Jun 2026", "1 Jul 2026", "1 Aug 2026", "1 Sep 2026", "1 Oct 2026", "1 Nov 2026", "1 Dec 2026"],
            Enumerable.Range(1, 12).Select(m => DocumentFormatting.Date(new DateOnly(2026, m, 1), "en")).ToArray());

    [Theory]
    [InlineData("et", "1" + Nbsp + "234,50|05.11.2026|1,5|24%")]
    [InlineData("en", "1,234.50|5 Nov 2026|1.5|24%")]
    public void D15_template_filters_format_in_the_render_language(string language, string expected)
    {
        var template = new TemplateContent("{{ document.totals.total | money }}|{{ document.document_date | date }}|{{ document.lines[0].quantity | quantity }}|{{ document.lines[0].tax_rate | percent }}");
        var model = V1Model() with
        {
            Totals = V1Model().Totals with { Total = 1234.5m },
            Lines = [V1Model().Lines[0] with { Quantity = 1.5m }],
        };

        var html = RenderOk(template, model, Settings(language));

        // The filter output is HTML-encoded on output (U+00A0 may become an entity); compare the decoded text.
        Assert.Contains(expected.Replace(Nbsp, " ", StringComparison.Ordinal), Text(html.Html), StringComparison.Ordinal);
    }

    [Fact]
    public void D15_formats_do_not_depend_on_the_thread_culture()
    {
        var saved = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("de-DE");
            Assert.Equal("1,234.50", DocumentFormatting.Money(1234.5m, "en"));
            Assert.Equal("5 Nov 2026", DocumentFormatting.Date(Nov5, "en"));
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = saved;
        }
    }
}
