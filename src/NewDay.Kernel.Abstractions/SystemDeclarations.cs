namespace NewDay.Kernel;

/// <summary>What kind of module an installed module is (spec <c>docs/specs/system-modules.md</c>, #408).</summary>
public enum ModuleKind
{
    /// <summary>A module of the core distribution or a trusted in-process module.</summary>
    Module,

    /// <summary>A module that declares at least one country pack.</summary>
    Localization,

    /// <summary>A partner module the WebAssembly plugin host loads (not in release 1).</summary>
    Plugin,
}

/// <summary>
/// What a module says about itself for the System and modules page (spec system-modules §1): its version, title and
/// description. Declared with <see cref="IModuleBuilder.About"/>.
/// </summary>
/// <param name="Version">The module's SemVer version; null when it ships with the core (its assembly's version is used).</param>
/// <param name="Title">The module's display name by language code; <c>en</c> required.</param>
/// <param name="Description">What the module does, by language code; <c>en</c> required.</param>
public sealed record ModuleAbout(string? Version, IReadOnlyDictionary<string, string> Title, IReadOnlyDictionary<string, string> Description);

/// <summary>
/// A capability the core asks modules for, e.g. the VAT return (spec system-modules §1). Declared once, by the module
/// that owns it, with <see cref="IModuleBuilder.ExtensionPoint"/>.
/// </summary>
/// <param name="Code">The point's stable code, shaped like a contract name, e.g. <c>tax-returns.vat-return</c>.</param>
/// <param name="Title">Its display name by language code; <c>en</c> required.</param>
/// <param name="Description">What it is for, by language code.</param>
public sealed record ExtensionPointDefinition(string Code, IReadOnlyDictionary<string, string> Title, IReadOnlyDictionary<string, string> Description);

/// <summary>
/// The declaring module fills an extension point (spec system-modules §1), e.g. a localization fills the VAT return
/// with its return. Declared with <see cref="IModuleBuilder.Provides"/>.
/// </summary>
/// <param name="Point">The extension point's code.</param>
/// <param name="Title">What this module provides there, by language code; <c>en</c> required.</param>
public sealed record ExtensionPointProvision(string Point, IReadOnlyDictionary<string, string> Title);

/// <summary>
/// Reads a company's country and the country packs applied to it (spec system-modules §1). Registered by the module
/// that owns companies and packs with <see cref="IModuleBuilder.CompanyCountryPacks"/>. Reads only.
/// </summary>
public interface ICompanyCountryPacks
{
    /// <summary>The scope's company's country and applied packs; null when the company has no record.</summary>
    /// <param name="scope">The caller's tenant and company and the stores to read.</param>
    /// <param name="cancellationToken">Cancels the read.</param>
    Task<CompanyCountryPacks?> ReadAsync(ReadScope scope, CancellationToken cancellationToken = default);
}

/// <summary>A company's country and the packs applied to it.</summary>
/// <param name="Country">The company's ISO 3166-1 alpha-2 country code.</param>
/// <param name="Applied">The applied packs, in the order they were first applied.</param>
public sealed record CompanyCountryPacks(string Country, IReadOnlyList<AppliedCountryPack> Applied);

/// <summary>A pack applied to a company and the latest version applied.</summary>
/// <param name="Code">The pack code.</param>
/// <param name="Version">The latest version applied in full.</param>
public sealed record AppliedCountryPack(string Code, int Version)
{
    /// <summary>The open or last automatic update of the pack (spec auto-pack-updates §7), or null when there was none.</summary>
    public AppliedPackAutoUpdate? Auto { get; init; }

    /// <summary>
    /// How many steps of the installed version are missing and would wait for a person now (the planner run on the
    /// company's current state); null when the pack is not installed or is applied at or above the installed version.
    /// </summary>
    public int? HeldNow { get; init; }
}

/// <summary>The automatic updates of a pack since an admin last read the notice, merged (spec auto-pack-updates §3, §7).</summary>
/// <param name="FromVersion">The version the company was at before the first unread run.</param>
/// <param name="Version">The version the last run was for.</param>
/// <param name="Added">The pack's own steps the runs added, counted by command contract name, in first-seen order.</param>
/// <param name="Held">The keys of the steps the last run left for a person.</param>
/// <param name="Refused">The reasons of a refused run; empty when it was not refused.</param>
/// <param name="Acknowledged">True when an admin marked the notice as read.</param>
public sealed record AppliedPackAutoUpdate(int FromVersion, int Version, IReadOnlyList<PackAddition> Added, IReadOnlyList<string> Held, IReadOnlyList<PackReason> Refused, bool Acknowledged);

/// <summary>How many records of one command an automatic pack update added.</summary>
/// <param name="Command">The command's contract name, e.g. <c>account.create</c>.</param>
/// <param name="Count">How many.</param>
public sealed record PackAddition(string Command, int Count);

/// <summary>One reason an automatic pack update was refused: a typed error's code, field and rule, and the step it came from.</summary>
/// <param name="Code">The error code, e.g. <c>countrypack.additions-failed</c>.</param>
/// <param name="Field">The error's field, or null.</param>
/// <param name="Rule">The error's rule, or null.</param>
/// <param name="StepKey">The key of the pack step that was refused, or null for the update command's own error.</param>
public sealed record PackReason(string Code, string? Field, string? Rule, string? StepKey);

/// <summary>Builds the <c>en</c> and <c>et</c> texts of a module's declarations (spec system-modules §4).</summary>
public static class ModuleTexts
{
    /// <summary>The texts <c>{ en, et }</c>, compared ordinally by language code.</summary>
    /// <param name="en">The English text.</param>
    /// <param name="et">The <c>et</c> text.</param>
    public static IReadOnlyDictionary<string, string> Of(string en, string et) =>
        new Dictionary<string, string>(StringComparer.Ordinal) { ["en"] = en, ["et"] = et };

    /// <summary>A module's <see cref="ModuleAbout"/> with <c>en</c> and <c>et</c> title and description.</summary>
    /// <param name="version">The module's own SemVer version; null when it ships with the core.</param>
    /// <param name="titleEn">The English title.</param>
    /// <param name="titleEt">The <c>et</c> title.</param>
    /// <param name="descriptionEn">The English description.</param>
    /// <param name="descriptionEt">The <c>et</c> description.</param>
    public static ModuleAbout About(string? version, string titleEn, string titleEt, string descriptionEn, string descriptionEt) =>
        new(version, Of(titleEn, titleEt), Of(descriptionEn, descriptionEt));
}
