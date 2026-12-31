namespace NewDay.Kernel;

/// <summary>An installed module as the System and modules page shows it (spec <c>docs/specs/system-modules.md</c> §1).</summary>
/// <param name="Name">The module's name, e.g. <c>localization.ee</c>.</param>
/// <param name="Version">Its declared version, or its assembly's informational version before <c>+</c>.</param>
/// <param name="Kind">Localization when it declares a country pack, otherwise Module.</param>
/// <param name="Title">Its display name by language code.</param>
/// <param name="Description">What it does, by language code.</param>
/// <param name="CountryPacks">The codes of the packs it declares, in declaration order.</param>
/// <param name="Provides">The extension points it fills, in declaration order.</param>
public sealed record InstalledModule(
    string Name,
    string Version,
    ModuleKind Kind,
    IReadOnlyDictionary<string, string> Title,
    IReadOnlyDictionary<string, string> Description,
    IReadOnlyList<string> CountryPacks,
    IReadOnlyList<ExtensionPointProvision> Provides);

/// <summary>An extension point with the module that declared it.</summary>
/// <param name="Module">The declaring module's name.</param>
/// <param name="Point">The extension point.</param>
public sealed record RegisteredExtensionPoint(string Module, ExtensionPointDefinition Point);

/// <summary>The answer of <c>GET /system/modules</c> (spec system-modules §2).</summary>
/// <param name="Core">The core's version, kernel schema version and contract version.</param>
/// <param name="Modules">The installed modules, in registration order.</param>
/// <param name="ExtensionPoints">The declared extension points, in catalog order.</param>
/// <param name="Company">The caller's company's localization, or null when it has no record.</param>
/// <param name="DemoDataAllowed">
/// Whether this server takes demo data (docs/specs/demo-data.md 1.3): the demo data generator refuses a server that
/// answers false or does not answer the field, and the gateway refuses every request with a <c>demo</c> source here.
/// </param>
/// <param name="SecondPersonRequired">Whether the caller's company needs a second person (docs/specs/second-person-setting.md decision 9); true when it has not said otherwise.</param>
public sealed record SystemModulesResponse(
    SystemCoreInfo Core,
    IReadOnlyList<SystemModuleInfo> Modules,
    IReadOnlyList<SystemExtensionPointInfo> ExtensionPoints,
    SystemCompanyInfo? Company,
    bool DemoDataAllowed = false,
    bool SecondPersonRequired = true);

/// <summary>The core's versions.</summary>
/// <param name="Version">The core's informational version before <c>+</c>, e.g. <c>1.0.0</c>.</param>
/// <param name="Commit">The commit after <c>+</c>, or null when the build did not record one.</param>
/// <param name="KernelSchemaVersion">The kernel schema version this build runs on.</param>
/// <param name="ContractVersion">The served contract set's version, e.g. <c>sha256:1595b36d17ce1239</c>.</param>
public sealed record SystemCoreInfo(string Version, string? Commit, int KernelSchemaVersion, string ContractVersion);

/// <summary>One installed module.</summary>
/// <param name="Code">The module's name.</param>
/// <param name="Title">Its display name by language code.</param>
/// <param name="Version">Its version.</param>
/// <param name="Kind">Module, localization or plugin.</param>
/// <param name="Description">What it does, by language code.</param>
/// <param name="CountryPacks">The packs it declares.</param>
/// <param name="Provides">The extension points it fills.</param>
public sealed record SystemModuleInfo(
    string Code,
    [AgentVisible(TrustReasons.CompanyText)] IReadOnlyDictionary<string, string> Title,
    string Version,
    ModuleKind Kind,
    [AgentVisible(TrustReasons.CompanyText)] IReadOnlyDictionary<string, string> Description,
    IReadOnlyList<string> CountryPacks,
    IReadOnlyList<SystemProvision> Provides);

/// <summary>An extension point a module fills.</summary>
/// <param name="Point">The point's code.</param>
/// <param name="Title">What the module provides there, by language code.</param>
public sealed record SystemProvision(string Point, [AgentVisible(TrustReasons.CompanyText)] IReadOnlyDictionary<string, string> Title);

/// <summary>A declared extension point.</summary>
/// <param name="Code">The point's code.</param>
/// <param name="Module">The module that declares it.</param>
/// <param name="Title">Its display name by language code.</param>
/// <param name="Description">What it is for, by language code.</param>
public sealed record SystemExtensionPointInfo(string Code, string Module, [AgentVisible(TrustReasons.CompanyText)] IReadOnlyDictionary<string, string> Title, [AgentVisible(TrustReasons.CompanyText)] IReadOnlyDictionary<string, string> Description);

/// <summary>The caller's company: its country, active localizations, packs and extension points.</summary>
/// <param name="Country">The company's country code.</param>
/// <param name="Localizations">The active localization modules, in catalog order.</param>
/// <param name="Packs">The packs that concern the company.</param>
/// <param name="ExtensionPoints">Every declared extension point with its providers for this company.</param>
public sealed record SystemCompanyInfo(
    string Country,
    IReadOnlyList<string> Localizations,
    IReadOnlyList<SystemCompanyPack> Packs,
    IReadOnlyList<SystemCompanyPoint> ExtensionPoints)
{
    /// <summary>The decision rules and who answers each for the company, in catalog order (docs/specs/rule-bindings.md §6).</summary>
    public IReadOnlyList<SystemCompanyRule> Rules { get; init; } = [];
}

/// <summary>A decision rule as it stands for the company (docs/specs/rule-bindings.md §6).</summary>
/// <param name="Slot">The rule's slot name.</param>
/// <param name="Module">The module that declared it.</param>
/// <param name="Title">The rule's title by language code.</param>
/// <param name="Description">What it decides, by language code.</param>
/// <param name="Provider">The bound provider's name, or <c>built-in</c> when there is no record.</param>
/// <param name="BindingVersion">The binding record's version, or null when there is none.</param>
/// <param name="ProviderMissing">True when the bound provider is not registered.</param>
/// <param name="Providers">The slot's registered rule providers, in module order and then registration order.</param>
public sealed record SystemCompanyRule(string Slot, string Module, [AgentVisible(TrustReasons.CompanyText)] IReadOnlyDictionary<string, string> Title,
    [AgentVisible(TrustReasons.CompanyText)] IReadOnlyDictionary<string, string> Description, string Provider, long? BindingVersion, bool ProviderMissing,
    IReadOnlyList<SystemRuleProvider> Providers);

/// <summary>A named rule provider on the System page.</summary>
/// <param name="Name">The provider's name.</param>
/// <param name="Module">The module that registered it.</param>
/// <param name="Title">Its title by language code.</param>
/// <param name="Description">What it decides, by language code.</param>
public sealed record SystemRuleProvider([AgentVisible(TrustReasons.CompanyText)] string Name, string Module, [AgentVisible(TrustReasons.CompanyText)] IReadOnlyDictionary<string, string> Title,
    [AgentVisible(TrustReasons.CompanyText)] IReadOnlyDictionary<string, string> Description);

/// <summary>A company's binding record as the System page's loader read it (docs/specs/rule-bindings.md §6).</summary>
/// <param name="Slot">The slot name.</param>
/// <param name="Provider">The bound provider's name (or <c>built-in</c>).</param>
/// <param name="Version">The record's version.</param>
public sealed record RuleBindingVersion(string Slot, string Provider, long Version);

/// <summary>A country pack as it stands for the company.</summary>
/// <param name="Code">The pack code.</param>
/// <param name="Name">The pack's English name (the code when no installed module declares it).</param>
/// <param name="Module">The module that declares it, or null when none installed does.</param>
/// <param name="ForCountry">True when the pack is the company's country's.</param>
/// <param name="AppliedVersion">The version applied to the company, or null.</param>
/// <param name="LatestVersion">The installed pack's version, or null.</param>
/// <param name="UpdateAvailable">
/// True for every status but <see cref="SystemPackStatus.UpToDate"/>: something of the latest version is left to apply
/// (spec auto-pack-updates §7, amending system-modules' "applied &lt; latest").
/// </param>
/// <param name="Status">The pack's status for the company, from the planner's answer (spec auto-pack-updates §7).</param>
/// <param name="AutoUpdate">The open or last automatic update of the pack, or null when there was none.</param>
public sealed record SystemCompanyPack(string Code, [AgentVisible(TrustReasons.CompanyText)] string Name, string? Module, bool ForCountry, int? AppliedVersion, int? LatestVersion, bool UpdateAvailable, SystemPackStatus Status, SystemPackAutoUpdate? AutoUpdate);

/// <summary>A pack's status for the company (spec auto-pack-updates §7); the first rule that applies wins.</summary>
public enum SystemPackStatus
{
    /// <summary>Nothing of the latest version is left to apply (or no installed module declares the pack).</summary>
    UpToDate,

    /// <summary>The pack was never applied to the company.</summary>
    NotApplied,

    /// <summary>The company is behind and the pack update worker has not run for the latest version yet.</summary>
    UpdateAvailable,

    /// <summary>The automatic update added what it could; steps that change existing data wait for a person.</summary>
    NeedsConfirmation,

    /// <summary>The automatic update of the latest version was refused; nothing was changed.</summary>
    UpdateRefused,
}

/// <summary>The notice of a pack's automatic update (spec auto-pack-updates §7). Carries no time; the activity log has it.</summary>
/// <param name="FromVersion">The version the company was at before the first unread run.</param>
/// <param name="Version">The version the last run was for.</param>
/// <param name="Added">The pack's own steps the runs added, counted by command, in first-seen order.</param>
/// <param name="HeldCount">How many steps of the installed version wait for a person now (the planner's answer).</param>
/// <param name="Refused">The reasons of a refused run; empty when it was not refused.</param>
/// <param name="Acknowledged">True when an admin marked the notice as read.</param>
public sealed record SystemPackAutoUpdate(int FromVersion, int Version, IReadOnlyList<SystemPackAddition> Added, int HeldCount, IReadOnlyList<PackReason> Refused, bool Acknowledged);

/// <summary>How many records of one command an automatic update added.</summary>
/// <param name="Command">The command's contract name, e.g. <c>account.create</c>.</param>
/// <param name="Label">The command's label by language code (the contract name when it has none).</param>
/// <param name="Count">How many.</param>
public sealed record SystemPackAddition(string Command, [AgentVisible(TrustReasons.CompanyText)] IReadOnlyDictionary<string, string> Label, int Count);

/// <summary>An extension point for the company: who fills it, or that nobody does.</summary>
/// <param name="Point">The point's code.</param>
/// <param name="Status">Provided or missing.</param>
/// <param name="Providers">The modules that fill it for the company, in module order.</param>
public sealed record SystemCompanyPoint(string Point, SystemPointStatus Status, IReadOnlyList<SystemPointProvider> Providers);

/// <summary>Whether an extension point is filled for a company.</summary>
public enum SystemPointStatus
{
    /// <summary>At least one module fills it.</summary>
    Provided,

    /// <summary>No module fills it.</summary>
    Missing,
}

/// <summary>A module that fills an extension point for a company.</summary>
/// <param name="Module">The module's name.</param>
/// <param name="Title">What it provides there, by language code.</param>
public sealed record SystemPointProvider(string Module, [AgentVisible(TrustReasons.CompanyText)] IReadOnlyDictionary<string, string> Title);

/// <summary>Composes the System and modules answer (spec system-modules §2). Pure: no clock, no I/O.</summary>
public static class SystemOverview
{
    /// <summary>Splits an informational version such as <c>1.4.0+3f2a9c1</c> into version and commit (null without one).</summary>
    /// <param name="informationalVersion">The assembly's informational version.</param>
    /// <param name="kernelSchemaVersion">The kernel schema version.</param>
    /// <param name="contractVersion">The served contract set's version.</param>
    public static SystemCoreInfo Core(string informationalVersion, int kernelSchemaVersion, string contractVersion)
    {
        ArgumentNullException.ThrowIfNull(informationalVersion);
        ArgumentNullException.ThrowIfNull(contractVersion);
        var plus = informationalVersion.IndexOf('+', StringComparison.Ordinal);
        return plus < 0
            ? new SystemCoreInfo(informationalVersion, null, kernelSchemaVersion, contractVersion)
            : new SystemCoreInfo(
                informationalVersion[..plus],
                plus == informationalVersion.Length - 1 ? null : informationalVersion[(plus + 1)..],
                kernelSchemaVersion,
                contractVersion);
    }

    /// <summary>The answer for the catalog and the company (null for none).</summary>
    /// <param name="core">The core's versions.</param>
    /// <param name="catalog">The installed modules.</param>
    /// <param name="company">The company's country and applied packs, or null.</param>
    /// <param name="demoDataAllowed">Whether the server takes demo data (the host's rule, docs/specs/demo-data.md 1.3).</param>
    public static SystemModulesResponse Build(SystemCoreInfo core, ModuleCatalog catalog, CompanyCountryPacks? company, bool demoDataAllowed = false) =>
        Build(core, catalog, company, [], demoDataAllowed);

    /// <summary>
    /// The answer for the catalog, the company (null for none) and the company's binding records (docs/specs/rule-bindings.md
    /// §6): every decision rule with the provider that answers it.
    /// </summary>
    /// <param name="core">The core's versions.</param>
    /// <param name="catalog">The installed modules.</param>
    /// <param name="company">The company's country and applied packs, or null.</param>
    /// <param name="bindings">The company's binding records (any order).</param>
    /// <param name="demoDataAllowed">Whether the server takes demo data.</param>
    public static SystemModulesResponse Build(SystemCoreInfo core, ModuleCatalog catalog, CompanyCountryPacks? company, IReadOnlyCollection<RuleBindingVersion> bindings, bool demoDataAllowed = false)
    {
        ArgumentNullException.ThrowIfNull(bindings);
        ArgumentNullException.ThrowIfNull(core);
        ArgumentNullException.ThrowIfNull(catalog);
        var modules = catalog.InstalledModules
            .Select(m => new SystemModuleInfo(
                m.Name, m.Title, m.Version, m.Kind, m.Description, m.CountryPacks,
                [.. m.Provides.Select(p => new SystemProvision(p.Point, p.Title))]))
            .ToArray();
        var points = catalog.ExtensionPoints
            .Select(p => new SystemExtensionPointInfo(p.Point.Code, p.Module, p.Point.Title, p.Point.Description))
            .ToArray();
        return new SystemModulesResponse(core, modules, points, company is null ? null : Company(catalog, company) with { Rules = Rules(catalog, bindings) }, demoDataAllowed);
    }

    /// <summary>
    /// The company's decision rules (docs/specs/rule-bindings.md §6) in catalog order: the bound provider (built-in when
    /// the company has no record), the record's version, whether the bound provider is installed, and the providers.
    /// Bindings of slots that are not rules are left out; of two bindings of one slot the later version counts.
    /// </summary>
    private static SystemCompanyRule[] Rules(ModuleCatalog catalog, IReadOnlyCollection<RuleBindingVersion> bindings)
    {
        var bySlot = bindings
            .GroupBy(b => b.Slot, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.MaxBy(b => b.Version)!, StringComparer.Ordinal);
        return [.. catalog.DecisionRules.Select(rule =>
        {
            var binding = bySlot.GetValueOrDefault(rule.Point.Code);
            var provider = binding?.Provider ?? RuleBindings.BuiltIn;
            var missing = !string.Equals(provider, RuleBindings.BuiltIn, StringComparison.Ordinal)
                && !rule.Providers.Any(p => string.Equals(p.Definition.Name, provider, StringComparison.Ordinal));
            return new SystemCompanyRule(
                rule.Point.Code,
                rule.Module,
                rule.Point.Title,
                rule.Point.Description,
                provider,
                binding?.Version,
                missing,
                [.. rule.Providers.Select(p => new SystemRuleProvider(p.Definition.Name, p.Module, p.Definition.Title, p.Definition.Description))]);
        })];
    }

    private static SystemCompanyInfo Company(ModuleCatalog catalog, CompanyCountryPacks company)
    {
        var installed = catalog.CountryPacks.ToDictionary(p => p.Code, StringComparer.Ordinal);
        var applied = new Dictionary<string, int>(StringComparer.Ordinal);
        var records = new Dictionary<string, AppliedCountryPack>(StringComparer.Ordinal);
        foreach (var pack in company.Applied)
        {
            applied[pack.Code] = pack.Version;
            records[pack.Code] = pack;
        }

        // Active: the applied installed packs and what they depend on (transitively).
        var active = Closure(installed, applied.Keys.Where(installed.ContainsKey));

        // Listed: the country's pack and its dependencies, and every applied pack.
        var listed = Closure(installed, installed.ContainsKey(company.Country) ? [company.Country] : []);
        listed.UnionWith(applied.Keys.Where(installed.ContainsKey));

        var owners = catalog.InstalledModules
            .SelectMany(m => m.CountryPacks.Select(code => (Code: code, Module: m.Name)))
            .ToDictionary(p => p.Code, p => p.Module, StringComparer.Ordinal);

        var packs = catalog.CountryPacks
            .Where(p => listed.Contains(p.Code))
            .Select(p =>
            {
                int? appliedVersion = applied.TryGetValue(p.Code, out var v) ? v : null;
                var record = records.GetValueOrDefault(p.Code);
                var status = Status(appliedVersion, p.Version, record);
                return new SystemCompanyPack(
                    p.Code,
                    p.Name,
                    owners.GetValueOrDefault(p.Code),
                    string.Equals(p.Code, company.Country, StringComparison.Ordinal),
                    appliedVersion,
                    p.Version,
                    status != SystemPackStatus.UpToDate,
                    status,
                    AutoUpdate(catalog, record, status));
            })
            .Concat(company.Applied
                .Where(a => !installed.ContainsKey(a.Code))
                .Select(a => a.Code)
                .Distinct(StringComparer.Ordinal)
                .Select(code => new SystemCompanyPack(code, code, null, string.Equals(code, company.Country, StringComparison.Ordinal), applied[code], null, false, SystemPackStatus.UpToDate, AutoUpdate(catalog, records[code], SystemPackStatus.UpToDate))))
            .ToArray();

        var localizations = catalog.InstalledModules
            .Where(m => m.Kind == ModuleKind.Localization && m.CountryPacks.Any(active.Contains))
            .Select(m => m.Name)
            .ToArray();
        var counted = catalog.InstalledModules
            .Where(m => m.Kind != ModuleKind.Localization || localizations.Contains(m.Name, StringComparer.Ordinal))
            .ToArray();
        var companyPoints = catalog.ExtensionPoints
            .Select(point =>
            {
                var providers = counted
                    .SelectMany(m => m.Provides
                        .Where(p => string.Equals(p.Point, point.Point.Code, StringComparison.Ordinal))
                        .Select(p => new SystemPointProvider(m.Name, p.Title)))
                    .ToArray();
                // A decision rule's point is always provided: the built-in rule counts (docs/specs/rule-bindings.md §6).
                var provided = providers.Length > 0 || catalog.DescribeSlot(point.Point.Code)?.IsRule == true;
                return new SystemCompanyPoint(point.Point.Code, provided ? SystemPointStatus.Provided : SystemPointStatus.Missing, providers);
            })
            .ToArray();

        return new SystemCompanyInfo(company.Country, localizations, packs, companyPoints);
    }

    /// <summary>
    /// The status rules of spec auto-pack-updates §7, the first that applies: never applied; no latest or at it; the latest
    /// version's automatic update refused; the latest version's automatic update done, with steps waiting now or not;
    /// otherwise behind.
    /// </summary>
    private static SystemPackStatus Status(int? applied, int? latest, AppliedCountryPack? record)
    {
        if (applied is null)
        {
            return SystemPackStatus.NotApplied;
        }

        if (latest is null || applied >= latest)
        {
            return SystemPackStatus.UpToDate;
        }

        if (record?.Auto is { } auto && auto.Version == latest)
        {
            if (auto.Refused.Count > 0)
            {
                return SystemPackStatus.UpdateRefused;
            }

            return HeldCount(record) > 0 ? SystemPackStatus.NeedsConfirmation : SystemPackStatus.UpToDate;
        }

        return SystemPackStatus.UpdateAvailable;
    }

    /// <summary>
    /// How many steps wait for a person: the planner's answer now (<see cref="AppliedCountryPack.HeldNow"/>), or, when the
    /// reader could not plan (no committed reads), the held keys the last run stored.
    /// </summary>
    private static int HeldCount(AppliedCountryPack record) => record.HeldNow ?? record.Auto?.Held.Count ?? 0;

    /// <summary>
    /// The notice of the pack's automatic update with the catalogue's command labels; null without one, and null for a
    /// refusal once the pack is up to date (a person applied the version: nothing is left to say; review m9 of #511).
    /// </summary>
    private static SystemPackAutoUpdate? AutoUpdate(ModuleCatalog catalog, AppliedCountryPack? record, SystemPackStatus status) =>
        record?.Auto is not { } auto || (auto.Refused.Count > 0 && status == SystemPackStatus.UpToDate)
            ? null
            : new SystemPackAutoUpdate(
                auto.FromVersion,
                auto.Version,
                [.. auto.Added.Select(a => new SystemPackAddition(a.Command, CommandLabel(catalog, a.Command), a.Count))],
                HeldCount(record),
                auto.Refused,
                auto.Acknowledged);

    /// <summary>A command's labels by language, from its record's <see cref="LabelAttribute"/>s; the contract name in English without one.</summary>
    private static SortedDictionary<string, string> CommandLabel(ModuleCatalog catalog, string command)
    {
        var labels = new SortedDictionary<string, string>(StringComparer.Ordinal);
        if (catalog.CommandType(command) is { } type)
        {
            foreach (var label in type.GetCustomAttributes(typeof(LabelAttribute), inherit: false).Cast<LabelAttribute>())
            {
                labels.TryAdd(label.Language, label.Text);
            }
        }

        labels.TryAdd("en", command);
        return labels;
    }

    /// <summary>The packs and their dependencies, transitively (installed packs only).</summary>
    private static HashSet<string> Closure(Dictionary<string, CountryPack> installed, IEnumerable<string> roots)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Stack<string>(roots);
        while (pending.Count > 0)
        {
            var code = pending.Pop();
            if (!seen.Add(code) || !installed.TryGetValue(code, out var pack))
            {
                continue;
            }

            foreach (var dependency in pack.DependsOn)
            {
                pending.Push(dependency);
            }
        }

        seen.IntersectWith(installed.Keys);
        return seen;
    }
}
