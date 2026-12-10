using System.Reflection;
using System.Text.RegularExpressions;

namespace NewDay.Kernel;

/// <summary>
/// What the modules say about themselves for the System and modules page (spec <c>docs/specs/system-modules.md</c> §1,
/// #408): their version, title and description, the extension points they declare and fill, and the company country
/// pack reader. Every fact comes from a module's own registration; the host keeps no list.
/// </summary>
public sealed partial class ModuleCatalog
{
    private readonly Dictionary<string, Type> _moduleTypes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ModuleAbout> _abouts = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _packModules = new(StringComparer.Ordinal);
    private readonly List<RegisteredExtensionPoint> _extensionPoints = [];
    private readonly List<(string Module, ExtensionPointProvision Provision)> _provisions = [];
    private (string Module, ICompanyCountryPacks Reader)? _companyCountryPacks;
    private List<InstalledModule>? _installedModules;

    /// <summary>The installed modules as the System and modules page shows them, in registration order (spec system-modules §1).</summary>
    public IReadOnlyList<InstalledModule> InstalledModules => _installedModules ?? [];

    /// <summary>The declared extension points: module order, then declaration order (spec system-modules §1).</summary>
    public IReadOnlyList<RegisteredExtensionPoint> ExtensionPoints => _extensionPoints;

    /// <summary>How a company's country and applied packs are read; null when no module registers it (spec system-modules §1).</summary>
    public ICompanyCountryPacks? CompanyCountryPacks => _companyCountryPacks?.Reader;

    [GeneratedRegex(@"^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)(-[0-9A-Za-z-]+(\.[0-9A-Za-z-]+)*)?(\+[0-9A-Za-z-]+(\.[0-9A-Za-z-]+)*)?\z", RegexOptions.CultureInvariant)]
    private static partial Regex SemVerPattern();

    private static bool HasEnglish(IReadOnlyDictionary<string, string>? texts) =>
        texts is not null && texts.TryGetValue("en", out var en) && !string.IsNullOrWhiteSpace(en);

    private void DeclareAbout(string module, ModuleAbout about)
    {
        ArgumentNullException.ThrowIfNull(about);
        if (module == KernelModule.ModuleName)
        {
            return;
        }

        if (_abouts.ContainsKey(module))
        {
            _problems.Add($"Module '{module}' declares About twice; a module says what it is once.");
            return;
        }

        if (about.Version is { } version && !SemVerPattern().IsMatch(version))
        {
            _problems.Add($"Module '{module}' declares version '{version}', which is not SemVer 2.0 (MAJOR.MINOR.PATCH, optional -pre-release and +build).");
        }

        if (!HasEnglish(about.Title))
        {
            _problems.Add($"Module '{module}' declares a title without a non-blank 'en' text.");
        }

        if (!HasEnglish(about.Description))
        {
            _problems.Add($"Module '{module}' declares a description without a non-blank 'en' text.");
        }

        _abouts[module] = about;
    }

    private void DeclareExtensionPoint(string module, ExtensionPointDefinition point)
    {
        ArgumentNullException.ThrowIfNull(point);
        if (!ContractNameAttribute.IsValid(point.Code))
        {
            _problems.Add($"Module '{module}' declares extension point '{point.Code}', whose code does not look like a contract name (e.g. 'tax-returns.vat-return').");
            return;
        }

        if (_extensionPoints.FirstOrDefault(p => string.Equals(p.Point.Code, point.Code, StringComparison.Ordinal)) is { } existing)
        {
            _problems.Add($"Module '{module}' declares extension point '{point.Code}', which module '{existing.Module}' already declares.");
            return;
        }

        if (!HasEnglish(point.Title))
        {
            _problems.Add($"Module '{module}' declares extension point '{point.Code}' without a non-blank 'en' title.");
        }

        _extensionPoints.Add(new RegisteredExtensionPoint(module, point));
    }

    private void DeclareProvision(string module, ExtensionPointProvision provision)
    {
        ArgumentNullException.ThrowIfNull(provision);
        if (_provisions.Any(p => p.Module == module && string.Equals(p.Provision.Point, provision.Point, StringComparison.Ordinal)))
        {
            _problems.Add($"Module '{module}' provides extension point '{provision.Point}' twice.");
            return;
        }

        if (!HasEnglish(provision.Title))
        {
            _problems.Add($"Module '{module}' provides extension point '{provision.Point}' without a non-blank 'en' title.");
        }

        _provisions.Add((module, provision));
    }

    private void DeclareCompanyCountryPacks(string module, ICompanyCountryPacks reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        if (_companyCountryPacks is { } existing)
        {
            _problems.Add($"Module '{module}' registers the company country pack reader, but module '{existing.Module}' already does.");
            return;
        }

        _companyCountryPacks = (module, reader);
    }

    /// <summary>Composes <see cref="InstalledModules"/> after every module registered: provisions of undeclared points become notices.</summary>
    private void BuildInstalledModules()
    {
        var declared = _extensionPoints.Select(p => p.Point.Code).ToHashSet(StringComparer.Ordinal);
        foreach (var (module, provision) in _provisions.Where(p => !declared.Contains(p.Provision.Point)))
        {
            _notices.Add($"Module '{module}' provides extension point '{provision.Point}', which no installed module declares; the provision is left out.");
        }

        _installedModules = [.. _modules.Select(name =>
        {
            var about = _abouts.GetValueOrDefault(name);
            var packs = _countryPacks.Where(p => _packModules.GetValueOrDefault(p.Code) == name).Select(p => p.Code).ToArray();
            return new InstalledModule(
                name,
                about?.Version ?? AssemblyVersion(_moduleTypes[name].Assembly),
                packs.Length > 0 ? ModuleKind.Localization : ModuleKind.Module,
                about?.Title ?? new Dictionary<string, string>(StringComparer.Ordinal) { ["en"] = name },
                about?.Description ?? new Dictionary<string, string>(StringComparer.Ordinal),
                packs,
                _provisions.Where(p => p.Module == name && declared.Contains(p.Provision.Point)).Select(p => p.Provision).ToArray());
        })];
    }

    /// <summary>An assembly's informational version up to the first <c>+</c> (the commit is build metadata).</summary>
    private static string AssemblyVersion(Assembly assembly)
    {
        var informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? assembly.GetName().Version?.ToString(3)
            ?? "0.0.0";
        var plus = informational.IndexOf('+', StringComparison.Ordinal);
        return plus < 0 ? informational : informational[..plus];
    }
}
