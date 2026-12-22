namespace NewDay.Architecture.Tests;

/// <summary>
/// docs/specs/annual-report.md E7 (#89, increment B): the et-gaap taxonomy package (EUPL 1.1) is used by the conformance
/// tests only. It is listed in the third-party notices in a section of its own, and no product project holds it.
/// </summary>
public sealed class EtGaapPackageNoticeTests
{
    private const string PackageFolder = "tests/NewDay.Conformance.EE.Tests/Package";

    [Fact]
    public void The_third_party_notices_list_the_package_with_its_source_version_hash_and_licence()
    {
        var notices = File.ReadAllText(Path.Combine(Repo.Root, "THIRD-PARTY-NOTICES.md"));
        // The section that names the package, from its heading to the next one.
        var section = notices.Split("\n## ").SingleOrDefault(s => s.Contains("et-gaap", StringComparison.Ordinal));

        Assert.True(section is not null, "THIRD-PARTY-NOTICES.md needs one section about the et-gaap package (tools/third-party-notices.py).");
        Assert.Contains("https://xbrl.eesti.ee/", section, StringComparison.Ordinal);
        Assert.Contains("2026-01-01", section, StringComparison.Ordinal);
        Assert.Contains("52a715e2d41fa1a701d961b89aab52512e90c56f4b57cfe170e759d737956aaa", section, StringComparison.Ordinal);
        Assert.Matches("EUPL[- ]1\\.1", section);
        Assert.Contains(PackageFolder + "/EUPL-1.1.txt", section, StringComparison.Ordinal);
    }

    [Fact]
    public void No_product_project_holds_the_package()
    {
        var copies = Directory.GetFiles(Path.Combine(Repo.Root, "src"), "et-gaap*", SearchOption.AllDirectories);

        Assert.Empty(copies);
        Assert.True(File.Exists(Path.Combine(Repo.Root, PackageFolder, "et-gaap_2026-01-01.zip")));
    }
}
