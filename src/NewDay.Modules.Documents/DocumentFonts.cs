namespace NewDay.Modules.Documents;

/// <summary>
/// The fonts every rendered page embeds: Roboto 2.138 (Apache-2.0), regular and bold, shipped as resources of this
/// assembly. PDF/A needs every font embedded; Roboto covers Latin Extended-A (õ ä ö ü š ž and the like).
/// </summary>
internal static class DocumentFonts
{
    /// <summary>The font family name the pages use.</summary>
    public const string Family = "Roboto";

    /// <summary>The faces: file name and CSS weight.</summary>
    public static IReadOnlyList<(string FileName, int Weight)> Faces { get; } = [("Roboto-Regular.ttf", 400), ("Roboto-Bold.ttf", 700)];

    /// <summary>The font files, in <see cref="Faces"/> order, loaded once.</summary>
    public static IReadOnlyList<RenderAsset> Assets { get; } = [.. Faces.Select(f => new RenderAsset(f.FileName, "font/ttf", Load(f.FileName)))];

    private static byte[] Load(string fileName)
    {
        var name = "NewDay.Modules.Documents.Fonts." + fileName;
        using var stream = typeof(DocumentFonts).Assembly.GetManifestResourceStream(name)
            ?? throw new InvalidOperationException($"The font resource {name} is missing from the documents module.");
        using var buffer = new MemoryStream();
        stream.CopyTo(buffer);
        return buffer.ToArray();
    }
}
