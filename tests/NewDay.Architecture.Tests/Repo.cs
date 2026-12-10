using System.Xml.Linq;

namespace NewDay.Architecture.Tests;

/// <summary>The repository layout the architecture rules are about.</summary>
public static class Repo
{
    /// <summary>The executable composition root: the one product project allowed to name country packs.</summary>
    public const string CompositionRoot = "NewDay.Server";

    /// <summary>
    /// Projects that compose the product and so may depend on country packs: the server, and the Aspire
    /// app host that runs it. The app host's own source must still be country-neutral.
    /// </summary>
    public static readonly string[] CompositionRoots = [CompositionRoot, "NewDay.AppHost"];

    /// <summary>Prefix of localization projects.</summary>
    public const string LocalizationPrefix = "NewDay.Localization.";

    /// <summary>The repository root: the folder holding NewDay.slnx.</summary>
    public static string Root { get; } = FindRoot();

    /// <summary>Every product project under src/.</summary>
    public static IReadOnlyList<string> ProductProjects { get; } =
        Directory.GetFiles(Path.Combine(Root, "src"), "*.csproj", SearchOption.AllDirectories).Order(StringComparer.Ordinal).ToArray();

    /// <summary>
    /// Core projects: every product project except localizations and composition roots. They may not
    /// reference a localization. This covers Kernel*, Host, ServiceDefaults and every Modules.* project.
    /// </summary>
    public static IReadOnlyList<string> CoreProjects { get; } = ProductProjects
        .Where(p => !IsLocalization(p) && !CompositionRoots.Contains(Name(p)))
        .ToArray();

    /// <summary>Projects whose source must name no country: everything but localizations and the server.</summary>
    public static IReadOnlyList<string> NeutralSourceProjects { get; } = ProductProjects
        .Where(p => !IsLocalization(p) && Name(p) != CompositionRoot)
        .ToArray();

    /// <summary>True for a NewDay.Localization.* project.</summary>
    public static bool IsLocalization(string csproj) => Name(csproj).StartsWith(LocalizationPrefix, StringComparison.Ordinal);

    /// <summary>The project name of a .csproj path.</summary>
    public static string Name(string csproj) => Path.GetFileNameWithoutExtension(csproj);

    /// <summary>Absolute paths of the projects a project references directly.</summary>
    public static IEnumerable<string> ProjectReferences(string csproj) =>
        XDocument.Load(csproj).Descendants("ProjectReference")
            .Select(r => Path.GetFullPath(Path.Combine(Path.GetDirectoryName(csproj)!, r.Attribute("Include")!.Value.Replace('\\', Path.DirectorySeparatorChar))));

    /// <summary>Every project a project depends on, directly or transitively.</summary>
    public static IReadOnlySet<string> TransitiveReferences(string csproj)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var queue = new Queue<string>([csproj]);
        while (queue.TryDequeue(out var current))
        {
            foreach (var reference in ProjectReferences(current).Where(seen.Add))
            {
                queue.Enqueue(reference);
            }
        }

        return seen;
    }

    /// <summary>Source and project files of a project, without build output.</summary>
    public static IEnumerable<string> SourceFiles(string csproj)
    {
        var folder = Path.GetDirectoryName(csproj)!;
        string[] extensions = [".cs", ".csproj", ".json", ".props", ".targets", ".xml", ".md"];
        return Directory.GetFiles(folder, "*", SearchOption.AllDirectories)
            .Where(f => extensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase))
            .Where(f => !Path.GetRelativePath(folder, f).Split(Path.DirectorySeparatorChar).Any(part => part is "bin" or "obj"));
    }

    private static string FindRoot()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "NewDay.slnx")))
            {
                return dir.FullName;
            }
        }

        throw new InvalidOperationException("NewDay.slnx not found above " + AppContext.BaseDirectory);
    }
}
