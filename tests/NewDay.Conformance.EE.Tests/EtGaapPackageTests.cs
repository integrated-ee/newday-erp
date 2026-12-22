namespace NewDay.Conformance.EE.Tests;

/// <summary>
/// EE20's last sentence and E7 (docs/specs/annual-report.md): the committed package is the published one, and without it
/// the tests fail with a message that names the file; they never skip.
/// </summary>
[Trait("Category", "Conformance")]
public sealed class EtGaapPackageTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>xUnit reports an exception whose message starts with this as a skipped test.</summary>
    private const string DynamicSkip = "$XunitDynamicSkip$";

    private static string NewFolder() => Directory.CreateTempSubdirectory("newday-et-gaap-test-").FullName;

    [Fact]
    public void The_committed_package_is_the_published_one_with_its_licence_beside_it()
    {
        var folder = NewFolder();
        try
        {
            EtGaapPackage.Unpack(EtGaapPackage.CommittedPath, folder);

            Assert.True(File.Exists(Path.Combine(folder, "et-gaap-cor_2026-01-01.xsd")));
            Assert.Equal(1005, Directory.GetFiles(folder, "*", SearchOption.AllDirectories).Length);
            var licence = File.ReadAllText(Path.Combine(EtGaapPackage.ProjectFolder, "Package", "EUPL-1.1.txt"));
            Assert.StartsWith("European Union Public Licence V. 1.1", licence.TrimStart(), StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void EE20_a_missing_package_is_an_error_that_names_the_file()
    {
        // [SCENARIO] EE20.
        var folder = NewFolder();
        try
        {
            var path = Path.Combine(folder, EtGaapPackage.FileName);

            var error = Assert.Throws<InvalidOperationException>(() => EtGaapPackage.Unpack(path, Path.Combine(folder, "out")));

            Assert.Contains(path, error.Message, StringComparison.Ordinal);
            Assert.DoesNotContain(DynamicSkip, error.Message, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task EE20_a_package_that_differs_by_one_byte_is_an_error_that_names_the_file_and_unpacks_nothing()
    {
        // [SCENARIO] EE20.
        var folder = NewFolder();
        try
        {
            var path = Path.Combine(folder, EtGaapPackage.FileName);
            var bytes = await File.ReadAllBytesAsync(EtGaapPackage.CommittedPath, Ct);
            bytes[bytes.Length / 2] ^= 1;
            await File.WriteAllBytesAsync(path, bytes, Ct);

            var error = Assert.Throws<InvalidOperationException>(() => EtGaapPackage.Unpack(path, Path.Combine(folder, "out")));

            Assert.Contains(path, error.Message, StringComparison.Ordinal);
            Assert.Contains(EtGaapPackage.Sha256, error.Message, StringComparison.Ordinal);
            Assert.DoesNotContain(DynamicSkip, error.Message, StringComparison.Ordinal);
            Assert.False(Directory.Exists(Path.Combine(folder, "out")));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
