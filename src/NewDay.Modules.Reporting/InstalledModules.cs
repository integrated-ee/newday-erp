using NewDay.Kernel;

namespace NewDay.Modules.Reporting;

/// <summary>
/// The one check for what the reporting module offers only together with another module: the home page's key figures
/// (spec docs/specs/home-key-figures.md) and the report catalogue's entries (docs/specs/standard-reports.md decision 16).
/// </summary>
internal static class InstalledModules
{
    /// <summary>The tax returns module's name (it ships no constant of its own).</summary>
    public const string TaxReturns = "tax-returns";

    /// <summary>Whether this server has the module.</summary>
    /// <param name="catalog">The installed modules.</param>
    /// <param name="module">The module's name.</param>
    public static bool Has(this ModuleCatalog catalog, string module) => catalog.Modules.Contains(module, StringComparer.Ordinal);
}
