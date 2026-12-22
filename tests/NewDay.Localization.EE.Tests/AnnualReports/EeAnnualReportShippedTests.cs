using System.Xml.Linq;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Modules.Finance;
using NewDay.Modules.Reporting;
using static NewDay.Localization.EE.Tests.AnnualReports.EeAnnualReportKit;

namespace NewDay.Localization.EE.Tests.AnnualReports;

/// <summary>
/// The modules as shipped, without the tests' own values (docs/specs/annual-report.md E15 and E18, #822): EE19, the values
/// of the portal's file, typed here from the spec, and EE28, the notice that the register's acceptance is not proven.
/// These tests hold the file to the brief; that the portal accepts it, nothing here shows. EE19's file route is in
/// <see cref="EeAnnualReportRouteTests"/>.
/// </summary>
public sealed class EeAnnualReportShippedTests
{
    public const string AcceptanceUnproven = "localization.ee.annual-report-acceptance-unproven";

    private const string EntityScheme = "http://xbrl.eesti.ee/estonian_commercial_register";

    private static readonly XNamespace Xbrli = "http://www.xbrl.org/2003/instance";

    [Fact]
    public async Task EE19_the_shipped_file_has_the_values_of_the_brief_and_the_givens_facts()
    {
        // [SCENARIO] EE19, the read.
        var preview = await Report(Givens(asShipped: true));

        Assert.Empty(Codes(preview.Errors));
        AssertColumn(preview, Ee2Mapped);
        Assert.NotNull(preview.File);
        Assert.Equal(("aastaaruanne-12345678-2026.xbrl", "application/xml"), (preview.File.FileName, preview.File.MediaType));
        var root = XDocument.Parse(preview.File.Content).Root!;
        Assert.Equal(["CY_END", "CY"], root.Elements(Xbrli + "context").Select(c => (string?)c.Attribute("id")));
        Assert.All(root.Elements(Xbrli + "context"), c =>
        {
            var identifier = Assert.Single(c.Descendants(Xbrli + "identifier"));
            Assert.Equal((EntityScheme, "12345678"), ((string?)identifier.Attribute("scheme"), identifier.Value));
        });
        Assert.Empty(root.Descendants(Xbrli + "scenario"));
        Assert.Empty(root.Descendants(Xbrli + "segment"));
        // Every fact, stated to the euro.
        EeAnnualReportWholeEuroTests.AssertFacts(
            preview.File.Content,
            ("CASH", 6420, null),
            ("CURRENT_ASSETS", 6420, null),
            ("PPE", 800, null),
            ("NONCURRENT_ASSETS", 800, null),
            ("ASSETS", 7220, null),
            ("ST_PAYABLES", 3500, null),
            ("CURRENT_LIABILITIES", 3500, null),
            ("LIABILITIES", 3500, null),
            ("ISSUED_CAPITAL", 2500, null),
            ("YEAR_RESULT", 1220, null),
            ("EQUITY", 3720, null),
            ("LIAB_EQUITY", 7220, null),
            ("REVENUE", 10000, null),
            ("MATERIALS", -3000, null),
            ("STAFF", -5320, null),
            ("DEPRECIATION", -400, null),
            ("OPERATING_PROFIT", 1280, null),
            ("OTHER_FINANCE", -60, null),
            ("PROFIT_BEFORE_TAX", 1220, null),
            ("PROFIT", 1220, null));
    }

    [Fact]
    public async Task EE19_the_filing_of_the_shipped_file_keeps_it_byte_for_byte()
    {
        // [SCENARIO] EE19, annual-report.record-filing with the preview's hash; simulate shows the same event (K3).
        var kernel = Givens(asShipped: true);
        var preview = await Report(kernel);
        Assert.Empty(Codes(preview.Errors));
        var file = preview.File!;
        var filing = CommandPlan.Of(new RecordAnnualReportFiling(Id(), Definition, Y2026, Today, file.Sha256));

        var simulated = kernel.Simulate(TestContexts.SignedInNow, filing);
        var executed = kernel.Execute(TestContexts.SignedInNow, filing);

        Assert.True(executed.Committed, KernelJson.Canonical(executed.Errors));
        var filed = Assert.IsType<AnnualReportFiledByHand>(Assert.Single(executed.Events).Event);
        Assert.Equal((file.FileName, file.MediaType, file.Content, file.Sha256), (filed.FileName, filed.MediaType, filed.Content, filed.Sha256));
        Assert.Contains(EntityScheme, filed.Content, StringComparison.Ordinal);
        Assert.Equal(filed, Assert.Single(simulated.Events).Event);
    }

    [Theory]
    [InlineData("with a file")]
    [InlineData("an account not mapped")]
    [InlineData("books in kronor")]
    public async Task EE28_the_read_says_that_acceptance_is_not_proven_with_and_without_a_file(string books)
    {
        // [SCENARIO] EE28: Givens EE; EE7's account 5000; EE17's company.
        var (kernel, errors) = books switch
        {
            "with a file" => (Givens(asShipped: true), Array.Empty<string>()),
            "an account not mapped" => (WithUnmappedAccount(), [AnnualReportErrors.AccountUnmapped]),
            _ => (EeAnnualReportCurrencyTests.SwedishBooks(asShipped: true), [EeAnnualReportCurrencyTests.CurrencyNotEur]),
        };

        var preview = await Report(kernel);

        Assert.Equal(errors, Codes(preview.Errors));
        Assert.Equal(errors.Length == 0, preview.File is not null);
        var notice = Assert.Single(preview.Warnings, w => w.Code == AcceptanceUnproven);
        Assert.Equal(("definition", "acceptance-proven"), (notice.Field, notice.Rule));
        Assert.True(notice.Args is null or { Count: 0 }, "The notice has no args; got " + KernelJson.Canonical(notice.Args));
        Assert.Null(notice.Suggestion);
        // After the read's own warnings.
        Assert.Equal([AnnualReportErrors.NoComparatives, AnnualReportErrors.YearNotClosed], Codes(preview.Warnings.SkipLast(1)));
        Assert.Equal(AcceptanceUnproven, preview.Warnings[^1].Code);

        static InMemoryKernel WithUnmappedAccount()
        {
            var kernel = Givens(asShipped: true);
            Run(
                kernel,
                new CreateAccount(Id(), "5000", "Projektikulud", AccountCategory.Expense),
                Entry(D(11, 2), "PRJ-1", new("5000", 75.00m), new("1020", -75.00m)));
            return kernel;
        }
    }

    [Fact]
    public void E18_the_notice_has_the_specs_texts_in_english_and_estonian() =>
        EeAnnualReportCurrencyTests.AssertTexts(
            AcceptanceUnproven,
            "It has not been proven yet that the e-Business Register accepts this file.",
            "Ei ole veel tõendatud, et e-äriregister selle faili vastu võtab.",
            "After the upload, compare the portal's figures with this report before signing: the file has whole euros, so a figure can differ by less than one euro. If the portal refuses the file, enter the figures by hand.",
            "Pärast üleslaadimist võrdle enne allkirjastamist portaali arve selle aruandega: fail on täiseurodes, seega võib arv erineda vähem kui ühe euro võrra. Kui portaal faili ei võta, sisesta arvud käsitsi.");
}
