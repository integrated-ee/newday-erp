using System.IO.Compression;
using System.Security.Cryptography;

namespace NewDay.Conformance.EE.Tests;

/// <summary>
/// The official et-gaap 2026 taxonomy package, committed unmodified under <c>Package/</c> (EUPL 1.1, the text beside it).
/// Data only: nothing in it is ever run. It is used only when its SHA-256 is the pinned one; anything else throws, so a
/// test without the right package fails and never skips.
/// </summary>
public static class EtGaapPackage
{
    public const string FileName = "et-gaap_2026-01-01.zip";

    /// <summary>The SHA-256 of the package as published (docs/specs/annual-report.md, errata).</summary>
    public const string Sha256 = "52a715e2d41fa1a701d961b89aab52512e90c56f4b57cfe170e759d737956aaa";

    /// <summary>This test project's folder in the repository.</summary>
    public static string ProjectFolder { get; } = Path.Combine(RepositoryRoot(), "tests", "NewDay.Conformance.EE.Tests");

    /// <summary>Where the package is committed.</summary>
    public static string CommittedPath { get; } = Path.Combine(ProjectFolder, "Package", FileName);

    /// <summary>Unpacks the package at <paramref name="path"/> into <paramref name="folder"/> after checking its SHA-256.</summary>
    /// <exception cref="InvalidOperationException">The file is missing or is not the pinned package; the message names it.</exception>
    public static void Unpack(string path, string folder)
    {
        if (!File.Exists(path))
        {
            throw new InvalidOperationException($"The taxonomy package {path} is missing. It is committed with this test project; restore it with git.");
        }

        var bytes = File.ReadAllBytes(path);
        var actual = Convert.ToHexStringLower(SHA256.HashData(bytes));
        if (actual != Sha256)
        {
            throw new InvalidOperationException($"The taxonomy package {path} is not the pinned one: its SHA-256 is {actual}, expected {Sha256}.");
        }

        using var zip = new ZipArchive(new MemoryStream(bytes), ZipArchiveMode.Read);
        zip.ExtractToDirectory(folder);
    }

    private static string RepositoryRoot()
    {
        for (var folder = new DirectoryInfo(AppContext.BaseDirectory); folder is not null; folder = folder.Parent)
        {
            if (File.Exists(Path.Combine(folder.FullName, "NewDay.slnx")))
            {
                return folder.FullName;
            }
        }

        throw new InvalidOperationException("NewDay.slnx not found above " + AppContext.BaseDirectory);
    }
}
