using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using static NewDay.Modules.Reporting.Tests.AnnualReports.ArTestData;
using static NewDay.Modules.Reporting.Tests.ReportingTestData;

namespace NewDay.Modules.Reporting.Tests.AnnualReports;

/// <summary>docs/specs/annual-report.md section 5, "The file" (#89, increment A): AR50–AR52, AR56, AR58.</summary>
public sealed class ArFileTests
{
    private static string GoldenPath => Path.Combine(AppContext.BaseDirectory, "AnnualReports", "Golden", "AR50.xbrl");

    private static string Sha256(byte[] bytes) => "sha256:" + Convert.ToHexStringLower(SHA256.HashData(bytes));

    [Fact]
    public async Task AR50_the_file_equals_the_golden_file_byte_for_byte()
    {
        // [SCENARIO] AR50: canonical XBRL 2.1 (decision 15): UTF-8 without BOM, \n line ends, two-space indentation, the
        // fixed namespace order, CY_END then CY, unit EUR, facts in statement and line order with decimals="2", no zero
        // non-required facts (t:OtherIncome, t:Retained) and no prior facts.
        var preview = await Ar1(Givens());
        var file = preview.File!;
        var golden = await File.ReadAllBytesAsync(GoldenPath, Ct);

        Assert.Equal(("t-TEST-0001-2026.xbrl", "application/xml"), (file.FileName, file.MediaType));
        Assert.False(Bytes(file).AsSpan().StartsWith(new byte[] { 0xEF, 0xBB, 0xBF }), "No BOM.");
        Assert.DoesNotContain('\r', file.Content);
        Assert.Equal(Encoding.UTF8.GetString(golden), file.Content);
        Assert.Equal(golden, Bytes(file));
        Assert.Equal(Sha256(golden), file.Sha256);
    }

    [Fact]
    public async Task AR50a_a_line_with_members_gets_a_numbered_context_after_its_base_and_xbrldi_is_declared()
    {
        // [SCENARIO] AR50a: RESULT carries t:ScopeAxis = t:Separate.
        var preview = await Ar1(Givens(new ArSetup(Module: new ArModuleOptions { ResultMember = true })));
        var content = preview.File!.Content;
        var root = XDocument.Parse(content).Root!;

        Assert.Equal(
            ["xbrli", "link", "xlink", "iso4217", "xbrldi", "t"],
            root.Attributes().Where(a => a.IsNamespaceDeclaration).Select(a => a.Name.LocalName));
        Assert.Equal(
            [("CY_END", "2026-12-31", ""), ("CY_END-2", "2026-12-31", "t:ScopeAxis=t:Separate"), ("CY", "2026-01-01..2026-12-31", "")],
            Contexts(content));
        var scenario = root.Elements(Xbrli + "context").Single(c => (string?)c.Attribute("id") == "CY_END-2").Element(Xbrli + "scenario");
        Assert.NotNull(scenario);
        Assert.Equal(("t:YearResult", "CY_END-2", "400.00"), Assert.Single(Facts(content), f => f.Element == "t:YearResult"));
        Assert.All(Facts(content).Where(f => f.Element != "t:YearResult"), f => Assert.DoesNotContain("-2", f.Context, StringComparison.Ordinal));
    }

    [Fact]
    public async Task AR51_the_same_books_give_byte_identical_files_twice_at_a_later_known_at_and_on_another_instance()
    {
        // [SCENARIO] AR51: nothing is committed after the givens (the last commit is before LaterAt).
        var kernel = Givens();
        var other = Givens();

        var first = await Ar1(kernel);
        var second = await Ar1(kernel);
        var later = await Ar1(kernel, knownAt: LaterAt.AddMinutes(1));
        var laterStill = await Ar1(kernel, knownAt: LaterAt.AddMinutes(2));
        var elsewhere = await Ar1(other);

        foreach (var preview in new[] { second, later, laterStill, elsewhere })
        {
            Assert.Equal(Bytes(first.File!), Bytes(preview.File!));
            Assert.Equal(first.File!.Sha256, preview.File!.Sha256);
        }

        Assert.Equal(Sha256(Bytes(first.File!)), first.File!.Sha256);
        Assert.NotEqual(first.ReadAt, later.ReadAt);
    }

    [Fact]
    public async Task AR52_with_a_prior_column_the_file_has_PY_contexts_and_each_lines_current_fact_before_its_prior()
    {
        // [SCENARIO] AR52: AR6.
        var preview = await Ar1(Givens(new ArSetup(FiscalYear2025: true, Close2025: true)));
        var content = preview.File!.Content;

        Assert.Equal(
            [("CY_END", "2026-12-31", ""), ("CY", "2026-01-01..2026-12-31", ""), ("PY_END", "2025-12-31", ""), ("PY", "2025-01-01..2025-12-31", "")],
            Contexts(content));
        Assert.Equal(
            [
                ("t:Cash", "CY_END", "3040.00"), ("t:Cash", "PY_END", "100.00"),
                ("t:Receivables", "CY_END", "620.00"),
                ("t:Assets", "CY_END", "3660.00"), ("t:Assets", "PY_END", "100.00"),
                ("t:Payables", "CY_END", "660.00"),
                ("t:Capital", "CY_END", "2500.00"),
                ("t:Retained", "CY_END", "100.00"),
                ("t:YearResult", "CY_END", "400.00"), ("t:YearResult", "PY_END", "100.00"),
                ("t:Equity", "CY_END", "3000.00"), ("t:Equity", "PY_END", "100.00"),
                ("t:LiabilitiesAndEquity", "CY_END", "3660.00"), ("t:LiabilitiesAndEquity", "PY_END", "100.00"),
                ("t:Revenue", "CY", "1500.00"),
                ("t:OtherIncome", "PY", "100.00"),
                ("t:Materials", "CY", "-300.00"),
                ("t:Staff", "CY", "-800.00"),
                ("t:Profit", "CY", "400.00"), ("t:Profit", "PY", "100.00"),
            ],
            Facts(content));
    }

    [Fact]
    public async Task AR52_a_required_line_is_written_even_when_zero_in_an_existing_column()
    {
        // Decision 15: a fact is written when its amount is not zero or the line is required. Entered comparatives with
        // nothing on the balance sheet: ASSETS and LIAB_EQ (required) are written as 0.00 on PY_END.
        var kernel = Givens();
        Run(kernel, new SetAnnualReportComparatives(Id(), Definition, Y2026, Y2025, [new AnnualReportComparativeAmount("REVENUE", 50.00m), new AnnualReportComparativeAmount("RESULT", 50.00m), new AnnualReportComparativeAmount("CAPITAL", -50.00m)]));

        var preview = await Ar1(kernel);
        var prior = Facts(preview.File!.Content).Where(f => f.Context is "PY_END" or "PY").ToArray();

        Assert.Empty(preview.Errors);
        Assert.Equal(
            [("t:Assets", "PY_END", "0.00"), ("t:Capital", "PY_END", "-50.00"), ("t:YearResult", "PY_END", "50.00"), ("t:LiabilitiesAndEquity", "PY_END", "0.00"), ("t:Revenue", "PY", "50.00"), ("t:Profit", "PY", "50.00")],
            prior);
    }

    [Fact]
    public async Task AR56_another_companys_books_never_reach_the_report()
    {
        // [SCENARIO] AR56: company B with its own books (as R87).
        var alone = await Ar1(Givens());
        var kernel = Givens();
        var b = TestContexts.Default with { Company = new CompanyId(new Guid("4e900000-0000-4000-8000-0000000000b2")) };
        Run(kernel, b,
            new CreateCompany(Id(), b.Company.Value, "Other", "TEST-0002", "EUR", "EE", Y2026),
            new SetCompanyDetails(Id(), "Other", "TEST-0002"),
            Account(Bank, "Bank", AccountCategory.Asset),
            Account(Capital, "Share capital", AccountCategory.Equity),
            Account(Revenue, "Revenue", AccountCategory.Income));
        Run(kernel, b, Entry(Id(), D(6, 1), "B-1", new(Bank, 999.00m), new(Revenue, -999.00m)));

        var a = await Ar1(kernel);
        var other = await Ar1(kernel, context: b);

        Assert.Equal(Values(alone), Values(a));
        Assert.Equal(alone.File!.Content, a.File!.Content);
        Assert.Equal((999.00m, 999.00m), (Current(other, "CASH"), Current(other, "REVENUE")));
        Assert.Contains("TEST-0002", other.File!.FileName, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AR58_a_company_name_with_markup_characters_gives_well_formed_xml_without_the_name()
    {
        // [SCENARIO] AR58: the test format does not write the company name.
        const string name = "Demo <&>\" OÜ";
        var preview = await Ar1(Givens(new ArSetup(Name: name)));

        var document = XDocument.Parse(preview.File!.Content);

        Assert.NotNull(document.Root);
        Assert.DoesNotContain("Demo", preview.File.Content, StringComparison.Ordinal);
        Assert.Equal(Expected(Ar1Current), CurrentText(preview));
    }
}
