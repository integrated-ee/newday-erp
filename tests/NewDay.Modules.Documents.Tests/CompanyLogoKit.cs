using System.Net;
using System.Text.RegularExpressions;
using NewDay.Kernel;
using NewDay.Kernel.Testing;
using NewDay.Platform;
using static NewDay.Modules.Documents.Tests.DocumentsTestData;

namespace NewDay.Modules.Documents.Tests;

/// <summary>Givens and readers of the company logo's tests (docs/specs/invoice-logo-and-address.md B, #503).</summary>
internal static class CompanyLogoKit
{
    public static readonly CompanyLogo Logo1 = new(Sha256(LogoFiles.P1), LogoFiles.P1.Length, "image/png", 400, 120);

    public static readonly CompanyLogo Logo2 = new(Sha256(LogoFiles.P2), LogoFiles.P2.Length, "image/png", 300, 100);

    public static readonly CompanyLogo LogoJ = new(Sha256(LogoFiles.J1), LogoFiles.J1.Length, "image/jpeg", 64, 24);

    /// <summary>The logo record's stream.</summary>
    public static StreamId LogoRecord => DocumentStreams.CompanyLogo(Company);

    public static SetCompanyLogo Set(CompanyLogo logo) => new(Id(), logo.Sha256, logo.Length, logo.MediaType, logo.Width, logo.Height);

    public static ClearCompanyLogo Clear() => new(Id());

    public static IssuedLogo Issued(CompanyLogo logo) => new(logo.Sha256, logo.Length, logo.MediaType);

    /// <summary>The logo now; null after a clear and when none was ever set.</summary>
    public static CompanyLogo? Current(InMemoryKernel kernel) => kernel.State<CompanyLogoState>(LogoRecord)?.Logo;

    /// <summary>The logo of every saved version of the record, in order.</summary>
    public static CompanyLogo?[] Versions(InMemoryKernel kernel) =>
        [.. kernel.RecordVersions.Where(v => v.Record == LogoRecord).OrderBy(v => v.Version).Select(v => ((CompanyLogoState)v.State).Logo)];

    /// <summary>A worker whose store has the three files, as the upload route would have left them.</summary>
    public static async Task<WorkerRig> RigAsync(InMemoryKernel kernel)
    {
        var rig = new WorkerRig(kernel);
        foreach (var file in new[] { LogoFiles.P1, LogoFiles.P2, LogoFiles.J1 })
        {
            await rig.Content.PutAsync(Tenant, Company, file, Ct);
        }

        return rig;
    }

    public static BlobKey KeyOf(CompanyLogo logo) => ContentStore.KeyOf(Tenant, Company, logo.Sha256);

    /// <summary>The <c>data:</c> URI of these bytes, made here and not by <c>CompanyLogoImages.DataUri</c>.</summary>
    public static string Uri(byte[] file, string mediaType = "image/png") => $"data:{mediaType};base64,{Convert.ToBase64String(file)}";

    private static readonly Regex Image = new("<img\\b[^>]*>", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>The image tags of a page, as written.</summary>
    public static string[] Images(string html) => [.. Image.Matches(html).Select(m => m.Value)];

    /// <summary>The page without its image tags.</summary>
    public static string WithoutImages(string html) => Image.Replace(html, "");

    /// <summary>An attribute's value, HTML-decoded; null when the tag has none.</summary>
    public static string? Attribute(string tag, string name) =>
        Regex.Match(tag, $"\\s{name}=\"([^\"]*)\"", RegexOptions.IgnoreCase) is { Success: true } m ? WebUtility.HtmlDecode(m.Groups[1].Value) : null;

    /// <summary>The page shows exactly this logo, or none for null.</summary>
    public static void AssertShows(byte[]? file, string html, string mediaType = "image/png")
    {
        if (file is null)
        {
            Assert.Empty(Images(html));
            Assert.DoesNotContain("data:image", html, StringComparison.OrdinalIgnoreCase);
            return;
        }

        Assert.Equal(Uri(file, mediaType), Attribute(Assert.Single(Images(html)), "src"));
    }
}
