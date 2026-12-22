using System.Security.Cryptography;
using System.Xml;
using System.Xml.Linq;
using System.Xml.Schema;

namespace NewDay.Localization.EE.Tests;

/// <summary>
/// The official e-arve 1.2 schema (<c>e-invoice_ver1.2.EN.xsd</c>, 28.08.2018), pinned by its address and SHA-256 (#339,
/// spec e-invoice-channel-seams ES80). It is not committed: its header says "License rules: no". A run reads the local
/// copy <c>NEWDAY_EARVE_XSD</c> names. Without the variable a test that needs the schema is skipped, unless
/// <c>NEWDAY_REQUIRE_SCHEMAS=1</c>, which makes it fail; a copy whose SHA-256 is not the pinned one fails it too. The
/// schema and every file checked against it are read with DTDs prohibited and no resolver, so nothing is fetched.
/// </summary>
public static class EArveSchema
{
    /// <summary>Where the schema is published.</summary>
    public const string Url = "https://wp.itl.ee/files/IoB/uued/e-invoice_ver1.2.EN.xsd";

    /// <summary>The SHA-256 of the published file, lower-case hex.</summary>
    public const string Sha256 = "f62932cd7ad2ebe28f7403d1ecaab13e95dcceb5c8f36993cbaeb5ccafec73c7";

    /// <summary>The variable that names the local copy.</summary>
    public const string PathVariable = "NEWDAY_EARVE_XSD";

    /// <summary>The variable that turns a missing copy from a skip into a failure when it is <c>1</c> (no CI script sets it yet).</summary>
    public const string RequireVariable = "NEWDAY_REQUIRE_SCHEMAS";

    /// <summary>The pinned schema from <see cref="PathVariable"/>; skips the test when it is not set, unless <see cref="RequireVariable"/> is <c>1</c>.</summary>
    public static XmlSchemaSet Official()
    {
        var path = Environment.GetEnvironmentVariable(PathVariable);
        if (string.IsNullOrEmpty(path))
        {
            if (Environment.GetEnvironmentVariable(RequireVariable) == "1")
            {
                Assert.Fail($"{RequireVariable}=1, but {PathVariable} does not name a local copy of {Url} (SHA-256 {Sha256}).");
            }

            Assert.Skip($"{PathVariable} is not set to a local copy of {Url} (SHA-256 {Sha256}).");
        }

        Assert.True(File.Exists(path), $"{PathVariable} names {path}, which does not exist. Download {Url} there.");
        return Load(File.ReadAllBytes(path));
    }

    /// <summary>The schema in <paramref name="xsd"/>, after its SHA-256 is checked against <see cref="Sha256"/>.</summary>
    /// <exception cref="InvalidDataException">The bytes are not the pinned file.</exception>
    public static XmlSchemaSet Load(byte[] xsd)
    {
        ArgumentNullException.ThrowIfNull(xsd);
        var actual = Convert.ToHexStringLower(SHA256.HashData(xsd));
        if (!string.Equals(actual, Sha256, StringComparison.Ordinal))
        {
            throw new InvalidDataException($"The e-arve schema's SHA-256 is {actual}, not the pinned {Sha256}. Download {Url} again.");
        }

        var schemas = new XmlSchemaSet { XmlResolver = null };
        using var stream = new MemoryStream(xsd, writable: false);
        using var reader = XmlReader.Create(stream, SafeSettings());
        schemas.Add(null, reader);
        schemas.Compile();
        return schemas;
    }

    /// <summary>
    /// Every problem <paramref name="schemas"/> finds anywhere in <paramref name="xml"/>, errors and warnings alike, each
    /// with the path of its element; and one more when the root is not known valid (an undeclared root is not "no problem").
    /// </summary>
    public static IReadOnlyList<string> Problems(XmlSchemaSet schemas, byte[] xml)
    {
        ArgumentNullException.ThrowIfNull(schemas);
        ArgumentNullException.ThrowIfNull(xml);
        XDocument document;
        using (var stream = new MemoryStream(xml, writable: false))
        using (var reader = XmlReader.Create(stream, SafeSettings()))
        {
            document = XDocument.Load(reader);
        }

        var problems = new List<string>();
        document.Validate(schemas, (sender, e) => problems.Add($"{e.Severity} at {PathOf(sender)}: {e.Message}"), addSchemaInfo: true);
        var validity = document.Root?.GetSchemaInfo()?.Validity;
        if (validity != XmlSchemaValidity.Valid)
        {
            problems.Add($"The root {document.Root?.Name} is {validity?.ToString() ?? "not validated"}, not valid.");
        }

        return problems;
    }

    private static XmlReaderSettings SafeSettings() => new() { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };

    private static string PathOf(object? sender)
    {
        var element = sender as XElement ?? (sender as XAttribute)?.Parent;
        var path = element is null ? "?" : "/" + string.Join("/", element.AncestorsAndSelf().Reverse().Select(e => e.Name.LocalName));
        return sender is XAttribute attribute ? $"{path}/@{attribute.Name.LocalName}" : path;
    }
}
