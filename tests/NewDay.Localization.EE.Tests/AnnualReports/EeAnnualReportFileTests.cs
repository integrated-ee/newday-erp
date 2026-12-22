using System.Text;
using System.Xml.Linq;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using NewDay.Modules.Reporting;
using static NewDay.Localization.EE.Tests.AnnualReports.EeAnnualReportKit;

namespace NewDay.Localization.EE.Tests.AnnualReports;

/// <summary>
/// The file of the format <c>ee-xbrl</c> (docs/specs/annual-report.md section 6): EE3, EE5, EE15, the format's part of EE22,
/// EE4, EE12 and EE13. NewDay.Conformance.EE.Tests validates the same files against the taxonomy with Arelle.
/// </summary>
public sealed class EeAnnualReportFileTests
{
    private static readonly XNamespace Xbrli = "http://www.xbrl.org/2003/instance";

    private static readonly XNamespace Link = "http://www.xbrl.org/2003/linkbase";

    private static readonly XNamespace Xlink = "http://www.w3.org/1999/xlink";

    private static AnnualReportFormatResult Write(AnnualReportFormatInput input, EstonianAnnualReportPortalValues? portal) =>
        new EstonianAnnualReportFormat(portal).Write(input);

    [Fact]
    public async Task EE3_the_file_is_an_instance_of_the_2026_taxonomy_with_the_givens_facts()
    {
        // [SCENARIO] EE3.
        var file = (await Report(Givens())).File;

        Assert.NotNull(file);
        Assert.Equal(("aastaaruanne-12345678-2026.xbrl", "application/xml"), (file.FileName, file.MediaType));
        var root = XDocument.Parse(file.Content).Root!;
        Assert.Equal(Xbrli + "xbrl", root.Name);
        Assert.Equal(SchemaRef, (string?)Assert.Single(root.Elements(Link + "schemaRef")).Attribute(Xlink + "href"));
        Assert.Equal(
            ["xbrli", "link", "xlink", "iso4217", "et-gaap"],
            root.Attributes().Where(a => a.IsNamespaceDeclaration).Select(a => a.Name.LocalName));
        Assert.Equal(Namespace, root.GetNamespaceOfPrefix("et-gaap")?.NamespaceName);
        Assert.Empty(root.Descendants(Xbrli + "scenario"));
        Assert.Empty(root.Descendants(Xbrli + "segment"));
        Assert.Equal(["CY_END", "CY"], root.Elements(Xbrli + "context").Select(c => (string?)c.Attribute("id")));
        Assert.All(
            root.Descendants(Xbrli + "identifier"),
            i => Assert.Equal(("http://example.test/registry", "12345678"), ((string?)i.Attribute("scheme"), i.Value)));
        Assert.Equal(ExpectedFacts(Ee2Mapped), Facts(file.Content));
        Assert.DoesNotContain("Näidis", file.Content, StringComparison.Ordinal);
    }

    [Fact]
    public async Task EE5_closing_the_year_does_not_change_the_file()
    {
        // [SCENARIO] EE5: year-end.close moves the result to 2990; decision 7 reports the balances before it.
        var open = (await Report(Givens())).File;
        var closedBooks = Closed2026();
        var closed = await Report(closedBooks);

        Assert.NotNull(open);
        Assert.Equal(-1220.00m, closedBooks.Journal.SelectMany(e => e.Entry.Lines).Where(l => l.Account == "2990").Sum(l => l.Amount.Amount));
        Assert.Equal([AnnualReportErrors.NoComparatives, EeAnnualReportShippedTests.AcceptanceUnproven], Codes(closed.Warnings));
        Assert.Equal(new UTF8Encoding(false).GetBytes(open.Content), new UTF8Encoding(false).GetBytes(closed.File!.Content));
        Assert.Equal(open.Sha256, closed.File.Sha256);
    }

    /// <summary>
    /// EE15's account per mapped line: one of the EE chart that takes journals; an account the test adds inside the
    /// line's default range where the chart has none (or only control accounts); an account outside every range, mapped by
    /// the company, for a line without a default.
    /// </summary>
    private static readonly Dictionary<string, string> InRange = new(StringComparer.Ordinal)
    {
        ["CASH"] = "1000",
        ["ST_RECEIVABLES"] = "1300",
        ["INVENTORIES"] = "+1550",
        ["LT_INVESTMENTS"] = "+1600",
        ["LT_RECEIVABLES"] = "+1650",
        ["PPE"] = "1700",
        ["INTANGIBLES"] = "+1800",
        ["ST_LOANS"] = "2000",
        ["ST_PAYABLES"] = "2200",
        ["LT_LOANS"] = "2500",
        ["LT_PAYABLES"] = "+2600",
        ["LT_PROVISIONS"] = "+2700",
        ["ISSUED_CAPITAL"] = "2800",
        ["STATUTORY_RESERVE"] = "2850",
        ["RETAINED"] = "2900",
        ["REVENUE"] = "3000",
        ["OTHER_INCOME"] = "3100",
        ["INVENTORY_CHANGE"] = "4400",
        ["MATERIALS"] = "4000",
        ["OTHER_OPEX"] = "4100",
        ["STAFF"] = "4200",
        ["DEPRECIATION"] = "4300",
        ["OTHER_EXPENSES"] = "4900",
        ["OTHER_FINANCE"] = "3500",
        ["INCOME_TAX"] = "4800",
    };

    public static TheoryData<string> MappedLines => [.. EeAnnualReportTable.Mapped.Select(r => r.Code)];

    [Theory]
    [MemberData(nameof(MappedLines))]
    public async Task EE15_one_entry_on_a_line_gives_that_lines_fact_on_its_element(string code)
    {
        // [SCENARIO] EE15, once per mapped line: a swapped element, sign or default shows here.
        var row = EeAnnualReportTable.Row(code);
        var debited = row.Sign == AnnualReportSign.Debit || Negative.Contains(code);
        var counter = code == "CASH" ? "2800" : "1020";
        var kernel = NewCompany();
        Assert.Equal(row.Selectors.Count > 0, InRange.ContainsKey(code));
        var account = InRange.GetValueOrDefault(code, "+9001");
        if (account[0] == '+')
        {
            account = account[1..];
            var category = row.Statement == "BS"
                ? row.Sign == AnnualReportSign.Debit ? AccountCategory.Asset : code.Contains("CAPITAL", StringComparison.Ordinal) || code is "SHARE_PREMIUM" or "TREASURY_SHARES" or "OTHER_RESERVES" or "OTHER_EQUITY" ? AccountCategory.Equity : AccountCategory.Liability
                : debited ? AccountCategory.Expense : AccountCategory.Income;
            Run(kernel, new CreateAccount(Id(), account, "Lisatud konto", category));
        }

        if (account == "9001")
        {
            Run(kernel, new SetAnnualReportMapping(Id(), Definition, [new AnnualReportMappingRowInput(account, code)]));
        }

        var amount = debited ? 10.00m : -10.00m;
        Run(kernel, Entry(D(6, 15), "ONE", new(account, amount), new(counter, -amount)));

        var preview = await Report(kernel);

        Assert.Empty(Codes(preview.Errors));
        var mapped = new Dictionary<string, decimal>(StringComparer.Ordinal) { [code] = Negative.Contains(code) ? -10.00m : 10.00m };
        var counterLine = code == "CASH" ? "ISSUED_CAPITAL" : "CASH";
        mapped[counterLine] = code == "CASH" ? 10.00m : -amount;
        Assert.Equal(ExpectedFacts(mapped), Facts(preview.File!.Content));
        // The spec's own words: the line's fact is 10 (or -10), and no other mapped line but the counter's has one.
        var mappedElements = EeAnnualReportTable.Mapped.ToDictionary(r => "et-gaap:" + r.Element, r => r.Code, StringComparer.Ordinal);
        var facts = Facts(preview.File.Content).Select(f => (Element: f.Split('@')[0], Value: f.Split('=')[1])).Where(f => mappedElements.ContainsKey(f.Element)).ToArray();
        Assert.Equal(new[] { code, counterLine }.Order(StringComparer.Ordinal), facts.Select(f => mappedElements[f.Element]).Order(StringComparer.Ordinal));
        Assert.Equal(Negative.Contains(code) ? "-10" : "10", facts.Single(f => mappedElements[f.Element] == code).Value);
    }

    [Fact]
    public async Task EE22_a_non_zero_amount_on_every_line_gives_every_fact_in_both_columns()
    {
        // [SCENARIO] EE22, the part without Arelle: 60 lines in two columns, in statement and line order, current first.
        var (input, current, prior) = await EveryLine();

        var result = Write(input, TestPortal);

        Assert.Empty(result.Errors);
        var facts = Facts(result.File!.Content);
        Assert.Equal(120, facts.Length);
        Assert.Equal(ExpectedFacts(current, prior), facts);
        Assert.Equal(result.File, Write(input, TestPortal).File);
    }

    [Fact]
    public async Task The_portal_values_are_the_ones_passed_in()
    {
        // Spec "The ee-xbrl format": scheme, media type and extension are the constructor argument, never fixed in code.
        var input = Input(await OfferedDefinition(), Ee2Mapped);

        var file = Write(input, new EstonianAnnualReportPortalValues("urn:example:other", "text/xml", "xml")).File;

        Assert.NotNull(file);
        Assert.Equal(("aastaaruanne-12345678-2026.xml", "text/xml"), (file.FileName, file.MediaType));
        Assert.All(XDocument.Parse(file.Content).Descendants(Xbrli + "identifier"), i => Assert.Equal("urn:example:other", (string?)i.Attribute("scheme")));
    }

    [Theory]
    [InlineData("2024-12-31", false)]
    [InlineData("2025-01-01", true)]
    [InlineData("2025-01-02", true)]
    public async Task EE13_the_first_day_the_taxonomy_applies_to_is_1_january_2025(string start, bool written)
    {
        // [SCENARIO] EE13, the boundary (E8).
        var first = DateOnly.ParseExact(start, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture);
        var input = Input(await OfferedDefinition(), Ee2Mapped, year: new AnnualReportYear(first, first.AddYears(1).AddDays(-1)));

        var result = Write(input, TestPortal);

        Assert.Equal(written, result.File is not null);
        Assert.Equal(written ? [] : [EeAnnualReportTests.YearBeforeTaxonomy], Codes(result.Errors));
    }

    [Fact]
    public async Task The_format_reports_all_the_errors_that_apply()
    {
        // Spec "EE checks", last sentence.
        var definition = await OfferedDefinition();
        var year = new AnnualReportYear(new DateOnly(2024, 1, 1), new DateOnly(2024, 12, 31));

        var without = Write(Input(definition, Ee2Mapped, registryCode: null, year: year), null);
        Assert.Null(without.File);
        Assert.Equal([EeAnnualReportTests.FormatUnconfirmed, EeAnnualReportTests.RegistryCodeRequired, EeAnnualReportTests.YearBeforeTaxonomy], Codes(without.Errors));

        var invalid = Write(Input(definition, Ee2Mapped, registryCode: "1234", year: year), null);
        Assert.Null(invalid.File);
        Assert.Equal([EeAnnualReportTests.FormatUnconfirmed, EeAnnualReportTests.RegistryCodeInvalid, EeAnnualReportTests.YearBeforeTaxonomy], Codes(invalid.Errors));
    }

    [Fact]
    public async Task EE4_digits_of_another_script_are_not_a_registry_code()
    {
        // [SCENARIO] EE4, an edge: eight Arabic-Indic digits are digits to char.IsDigit but no registry code.
        var result = Write(Input(await OfferedDefinition(), Ee2Mapped, registryCode: "\u0661\u0662\u0663\u0664\u0665\u0666\u0667\u0668"), TestPortal);

        Assert.Null(result.File);
        Assert.Equal([EeAnnualReportTests.RegistryCodeInvalid], Codes(result.Errors));
    }

    [Fact]
    public async Task A_fiscal_year_from_july_to_june_is_named_by_the_year_it_ends_in_and_keeps_its_own_dates()
    {
        var year = new AnnualReportYear(new DateOnly(2026, 7, 1), new DateOnly(2027, 6, 30));

        var result = Write(Input(await OfferedDefinition(), Ee2Mapped, Ee2Mapped, year: year), TestPortal);

        Assert.Empty(Codes(result.Errors));
        Assert.NotNull(result.File);
        Assert.Equal("aastaaruanne-12345678-2027.xbrl", result.File.FileName);
        Assert.Equal(
            ["CY 2026-07-01 2027-06-30", "CY_END 2027-06-30", "PY 2025-07-01 2026-06-30", "PY_END 2026-06-30"],
            XDocument.Parse(result.File.Content).Root!.Elements(Xbrli + "context")
                .Select(c => $"{(string?)c.Attribute("id")} {string.Join(' ', c.Element(Xbrli + "period")!.Elements().Select(e => e.Value))}")
                .Order(StringComparer.Ordinal));
    }

    [Fact]
    public async Task Spaces_around_a_registry_code_are_not_written()
    {
        var result = Write(Input(await OfferedDefinition(), Ee2Mapped, registryCode: " 12345678 "), TestPortal);

        Assert.Empty(Codes(result.Errors));
        Assert.NotNull(result.File);
        Assert.Equal("aastaaruanne-12345678-2026.xbrl", result.File.FileName);
        var identifiers = XDocument.Parse(result.File.Content, LoadOptions.PreserveWhitespace).Descendants(Xbrli + "identifier").ToArray();
        Assert.Equal(2, identifiers.Length);
        Assert.All(identifiers, i => Assert.Equal("12345678", i.Value));
    }

    [Theory]
    [InlineData(null, EeAnnualReportTests.RegistryCodeRequired, "registry-code-required")]
    [InlineData("", EeAnnualReportTests.RegistryCodeRequired, "registry-code-required")]
    [InlineData("   ", EeAnnualReportTests.RegistryCodeRequired, "registry-code-required")]
    [InlineData("1234567", EeAnnualReportTests.RegistryCodeInvalid, "registry-code-valid")]
    [InlineData("1234567X", EeAnnualReportTests.RegistryCodeInvalid, "registry-code-valid")]
    public async Task EE4_a_blank_registry_code_is_missing_and_each_error_has_its_rule(string? registryCode, string code, string rule)
    {
        // [SCENARIO] EE4, the rules and the blank codes.
        var result = Write(Input(await OfferedDefinition(), Ee2Mapped, registryCode: registryCode), TestPortal);

        Assert.Null(result.File);
        var error = Assert.Single(result.Errors);
        Assert.Equal((code, "registrationNumber", rule), (error.Code, error.Field, error.Rule));
    }

    [Fact]
    public async Task EE12_missing_portal_values_are_separated_by_a_comma_and_a_space()
    {
        // [SCENARIO] EE12, with two of the three values missing, in the spec's order.
        var result = Write(Input(await OfferedDefinition(), Ee2Mapped), new EstonianAnnualReportPortalValues("", "application/xml", ""));

        Assert.Null(result.File);
        var error = Assert.Single(result.Errors);
        Assert.Equal(EeAnnualReportTests.FormatUnconfirmed, error.Code);
        Assert.Equal("entity-scheme, extension", Arg(error, "missing"));
    }
}
