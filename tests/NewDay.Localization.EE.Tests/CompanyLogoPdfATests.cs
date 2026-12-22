using NewDay.Modules.Documents;
using NewDay.Modules.Documents.Tests;
using UglyToad.PdfPig;

namespace NewDay.Localization.EE.Tests;

/// <summary>
/// Spec <c>docs/specs/invoice-logo-and-address.md</c> CL32 and "Not verified" (#503): the Estonian invoice with a logo is
/// a valid PDF/A-3b, and the browser that makes the PDF really draws the files that the logo check accepts. Needs Docker.
/// </summary>
[Collection(RenderContainersGroup.Name)]
public sealed class CompanyLogoPdfATests(RenderContainers containers)
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static string Uri(byte[] file) => $"data:{(file[0] == 0x89 ? "image/png" : "image/jpeg")};base64,{Convert.ToBase64String(file)}";

    private static SalesInvoiceDocument Invoice(byte[] logo) => new(
        DocumentContract.Version, "SI-1", new DateOnly(2026, 11, 5), new DateOnly(2026, 11, 5), new DateOnly(2026, 11, 5), null, new DateOnly(2026, 11, 19),
        "EUR", "EUR", 1m, null, "13",
        new DocumentCompany("Demo OÜ", "12345678", "EE123456780", "Narva mnt 5, 10117 Tallinn", null, null, null, [], Uri(logo)),
        new DocumentParty(Guid.NewGuid(), "Acme OÜ", "10000001", "EE100000001", "Tartu mnt 1, Tallinn", 1),
        [new DocumentLine(1, "Konsultatsioon", 3m, 100.00m, 300.00m, EstonianTaxCategories.Standard, 24m, 72.00m)],
        [new DocumentTaxLine(EstonianTaxCategories.Standard, "Standardmäär", TaxTreatmentNormal, 24m, 300.00m, 72.00m, 72.00m, null)],
        new DocumentTotals(300.00m, 72.00m, 372.00m, 72.00m, 372.00m),
        []);

    private const Modules.Finance.TaxTreatment TaxTreatmentNormal = Modules.Finance.TaxTreatment.Normal;

    private async Task<byte[]> RenderAsync(byte[] logo)
    {
        var template = Assert.Single(EstonianDocumentTemplates.All, t => t.Code == EstonianDocumentTemplates.SalesInvoiceEt);
        var html = DocumentTemplateEngine.Render(template.Content, Invoice(logo), new RenderSettings(template.Language, DateTimeOffset.UnixEpoch));
        Assert.True(html.Succeeded);
        return (await containers.RenderAsync(html.Html!, Ct)).Content;
    }

    /// <summary>The boxes of the images on the pages, in points.</summary>
    private static (double Width, double Height)[] Images(byte[] pdf)
    {
        using var document = PdfDocument.Open(pdf);
        return [.. document.GetPages().SelectMany(p => p.GetImages()).Select(i => (Math.Round((double)i.BoundingBox.Width, 1), Math.Round((double)i.BoundingBox.Height, 1)))];
    }

    [Theory]
    [InlineData("a transparent PNG")]
    [InlineData("a grey JPEG")]
    [InlineData("J1")]
    public async Task CL32_an_invoice_with_a_logo_is_a_valid_pdf_a_3b_that_shows_it(string logo)
    {
        // [SCENARIO] CL32
        var file = logo switch
        {
            "a transparent PNG" => TestPng.Create(400, 120, TestPng.Rgba, seed: 9),
            "a grey JPEG" => TestJpeg.Create(components: 1),
            _ => LogoFiles.J1,
        };

        var pdf = await RenderAsync(file);

        Assert.NotEmpty(Images(pdf));
        var report = await containers.ValidateAsync(pdf, "3b");
        Assert.True(report.Contains("isCompliant=\"true\"", StringComparison.Ordinal), report);
    }

    [Fact]
    public async Task Decision_10_a_large_logo_is_printed_within_180_by_48_points_and_a_small_one_is_not_enlarged()
    {
        // 1,600 x 200 pixels meet the width first: 180 x 22.5 points; 300 x 300 the height: 48 x 48. 64 x 24 pixels are
        // 48 x 18 points as they are (96 pixels to the inch), so nothing changes them.
        foreach (var (file, width, height) in new[] { (TestPng.Create(1_600, 200), 180.0, 22.5), (TestPng.Create(300, 300), 48.0, 48.0), (LogoFiles.J1, 48.0, 18.0) })
        {
            var image = Assert.Single(Images(await RenderAsync(file)));

            Assert.InRange(image.Width, width - 1, width + 1);
            Assert.InRange(image.Height, height - 1, height + 1);
        }
    }

    [Fact]
    public async Task Every_kind_of_file_the_check_accepts_is_drawn_by_the_browser()
    {
        // "Not verified" in the spec: a file that Check accepts and the browser leaves out would be an invoice without a logo.
        // Drawn is read from the PDF: a broken image leaves no image there.
        List<(string What, byte[] File)> files =
        [
            .. TestPng.Formats.Select(f => ($"png {f.Colour}/{f.Depth}", TestPng.Create(40, 12, f.Colour, f.Depth, seed: 7))),
            .. TestPng.Formats.Select(f => ($"png {f.Colour}/{f.Depth} interlaced", TestPng.Create(40, 12, f.Colour, f.Depth, interlace: 1, seed: 7))),
            .. new[] { TestJpeg.Sof0, TestJpeg.Sof1, TestJpeg.Sof2 }.SelectMany(f => new[] { 1, 3 }.Select(c => ($"jpeg {f:X2}/{c}", TestJpeg.Create(components: c, frame: f)))),
            ("jpeg with exif", TestJpeg.With(TestJpeg.Exif())),
            ("jpeg with a fill byte", [.. TestJpeg.Start, 0xFF, .. TestJpeg.Create()[2..]]),
        ];
        var notDrawn = new List<string>();
        foreach (var (what, file) in files)
        {
            Assert.Null(CompanyLogoImages.Check(file).Error);
            var pdf = await containers.RenderAsync(new RenderedHtml($"<html><body><p>x</p><img src=\"{Uri(file)}\"></body></html>", null, null, []), Ct);
            if (Images(pdf.Content).Length != 1)
            {
                notDrawn.Add(what);
            }
        }

        Assert.True(notDrawn.Count == 0, "Not drawn: " + string.Join(", ", notDrawn));
    }
}
