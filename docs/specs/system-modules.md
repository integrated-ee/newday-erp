# System and modules: what runs, which modules are installed, what each company's localization provides

**Goal.** A person (and an agent) can see which core version runs, which modules and localizations are installed with
their versions and what each provides, and for the selected company: its country, its active localization, its
country pack version against the latest (with an *Update pack* action that previews before it applies), and which
extension points are filled or missing. Villem's case (3 Dec 2026): a German prospect does not need Estonia's KMD
INF A/B; the page must show that KMD comes from `Localization.EE`, not from the core, and that a German company has
no VAT return provider.

**Status.** Decided by the orchestrator under Villem's delegation of 3 Dec 2026 (logged on #194): drafted by the test
author from #408 and the orchestrator's brief; open questions 1–7 are decided as the test author's choices below, and
the amendments under *Amended approved tests* and *Amended approved spec text* are the orchestrator's decisions.

**Issues.** #408. Builds on `docs/specs/generated-module-routes.md` (#376: `EndpointContract` with `Operation` and
`AgentReadable`, `MapContract`, MCP read tools, the generated web types of GR28), `docs/specs/ui-permissions.md`
(`GET /me/commands`, `permitted`), `docs/specs/reports-and-navigation-ui.md` (page views, the Setup section) and the
country pack command `countrypack.apply` / event `countrypack.applied` (finance, `SetupPacks.cs`).

Notation as in `docs/specs/slice-1.md`: **Given** modules, declarations or data · **When** build, request, tool call
or click · **Then** an answer, problems, an HTTP outcome or a typed error (`code`, field, rule). Ids start at SM1.
"Toy" modules exist only in tests. "The shipped modules" are `NewDay.Server.Distribution.Modules()`.

## Model (public surface)

### 1. What a module declares (kernel abstractions, `NewDay.Kernel`)

Every fact on the page comes from a module's own registration through `IModuleBuilder`; the host keeps no list of
modules, versions, countries or extension points (design rules 5 and 8).

```csharp
public enum ModuleKind { Module, Localization, Plugin }

// About the module: shown on the page. Version null = the module ships with the core (its assembly's version).
public sealed record ModuleAbout(string? Version, IReadOnlyDictionary<string, string> Title, IReadOnlyDictionary<string, string> Description);

// A capability the core asks modules for, e.g. "VAT return". Declared once, by the module that owns it.
public sealed record ExtensionPointDefinition(string Code, IReadOnlyDictionary<string, string> Title, IReadOnlyDictionary<string, string> Description);

// This module fills an extension point, e.g. localization.ee fills tax-returns.vat-return with "KMD with INF A/B".
public sealed record ExtensionPointProvision(string Point, IReadOnlyDictionary<string, string> Title);

// The country and applied packs of a company (registered by the module that owns companies and packs: finance).
public interface ICompanyCountryPacks
{
    Task<CompanyCountryPacks?> ReadAsync(ReadScope scope, CancellationToken cancellationToken = default);
}
public sealed record CompanyCountryPacks(string Country, IReadOnlyList<AppliedCountryPack> Applied);
public sealed record AppliedCountryPack(string Code, int Version)
{
    public AppliedPackAutoUpdate? Auto { get; init; }   // auto-pack-updates §7 (#505)
    public int? HeldNow { get; init; }                  // auto-pack-updates §7 (#505)
}

// IModuleBuilder gains:
IModuleBuilder About(ModuleAbout about);
IModuleBuilder ExtensionPoint(ExtensionPointDefinition point);
IModuleBuilder Provides(ExtensionPointProvision provision);
IModuleBuilder CompanyCountryPacks(ICompanyCountryPacks reader);

// CountryPack gains an init-only member: the version of the pack's setup content, null when it has none.
public sealed record CountryPack(string Code, string Name, IReadOnlyList<string> DependsOn) { public int? Version { get; init; } }
```

Texts are dictionaries by language code; `en` is required, `et` is given by every shipped module.

**What the catalog makes of it** (`ModuleCatalog`, in `NewDay.Kernel`):

```csharp
public sealed record InstalledModule(
    string Name, string Version, ModuleKind Kind,
    IReadOnlyDictionary<string, string> Title, IReadOnlyDictionary<string, string> Description,
    IReadOnlyList<string> CountryPacks, IReadOnlyList<ExtensionPointProvision> Provides);
public sealed record RegisteredExtensionPoint(string Module, ExtensionPointDefinition Point);

public IReadOnlyList<InstalledModule> InstalledModules { get; }          // registration order, one per module
public IReadOnlyList<RegisteredExtensionPoint> ExtensionPoints { get; }   // module order, then declaration order
public ICompanyCountryPacks? CompanyCountryPacks { get; }                 // null when no module registers one
```

- **Version.** `About.Version` when given. Otherwise (no `About`, or `Version` null) the module's assembly's
  `AssemblyInformationalVersionAttribute` up to the first `+` (the `+commit` build metadata is dropped). Never a
  hand list in the host. A localization ships with its own version (rule 8), so every shipped localization gives one.
- **Title and description.** From `About`; without it, title `{ en: <module name> }` and an empty description.
- **Kind.** `Localization` when the module declares at least one `CountryPack`; otherwise `Module`. `Plugin` is for
  modules the WebAssembly plugin host loads (not in release 1; the value exists so the wire does not change later).
- **CountryPacks.** The codes of the packs the module declares, in declaration order.
- **Provides.** The module's provisions in declaration order. Resolved after every module registered, so a
  localization may register before the module that declares the point. A provision of a point no installed module
  declares is left out with a catalog **notice** naming the module and the point (the module that owns the point may
  not be installed, as `ExtendRecord` does).

**Catalog problems** (`ModuleCatalogException`, each naming the module and the culprit): `About` given twice by one
module; an `About.Version` that is not SemVer 2.0 (`MAJOR.MINOR.PATCH`, optional `-pre-release` and `+build`); a
title or description without a non-blank `en`; an extension point code that does not look like a contract name
(`ContractNameAttribute.IsValid`) or is declared twice (by any modules); an extension point title without `en`; one
module providing the same point twice; a provision title without `en`; a `CountryPack.Version` below 1; two modules
registering `CompanyCountryPacks`.

### 2. The read: `GET /system/modules` (hosted route, agent-readable)

Declared by a new hosted module **`system`** (`NewDay.Host.SystemModule : IHostedModule`, listed in
`Distribution.Modules()` after identity) through `IModuleBuilder.Endpoint` and mapped with `MapContract` (open
question 1):

| Member | Value |
| --- | --- |
| Method, path | `GET /system/modules` |
| Operation id | `get_system_modules` (the MCP read tool's name) |
| Tag | `system` |
| `Operation` | `system.read` (a **member operation**, see Permissions) |
| `AgentReadable` | true |
| Parameters, query, body | none; the company is the caller's `X-Company-Id` |
| 200 | `SystemModulesResponse` |
| Refusals | 400 `auth.company-required`; 401 `auth.unauthenticated`; 403 `auth.no-membership`, `auth.not-permitted` |

The handler composes the answer with a pure function in `NewDay.Kernel` (so it is tested without a host):

```csharp
public static class SystemOverview
{
    // Splits an informational version "1.4.0+3f2a9c1" into version "1.4.0" and commit "3f2a9c1" (null without '+').
    public static SystemCoreInfo Core(string informationalVersion, int kernelSchemaVersion, string contractVersion);

    public static SystemModulesResponse Build(SystemCoreInfo core, ModuleCatalog catalog, CompanyCountryPacks? company);
}
```

The host passes: the `NewDay.Kernel` assembly's informational version, `KernelSchema.CurrentVersion`, the served
`ContractSet.Version` (the `info.version` of `GET /openapi/v1.json` and the MCP server version), the catalog, and
what `catalog.CompanyCountryPacks` reads for the caller's company (null when there is no reader or no company record).

**The answer** (wire: camelCase, enums kebab-case, texts as `{ "en": …, "et": … }`; in the OpenAPI only
`SystemModulesResponse` is a component schema, the records it holds are inlined under it):

```csharp
public sealed record SystemModulesResponse(SystemCoreInfo Core, IReadOnlyList<SystemModuleInfo> Modules,
    IReadOnlyList<SystemExtensionPointInfo> ExtensionPoints, SystemCompanyInfo? Company);
public sealed record SystemCoreInfo(string Version, string? Commit, int KernelSchemaVersion, string ContractVersion);
public sealed record SystemModuleInfo(string Code, IReadOnlyDictionary<string, string> Title, string Version, ModuleKind Kind,
    IReadOnlyDictionary<string, string> Description, IReadOnlyList<string> CountryPacks, IReadOnlyList<SystemProvision> Provides);
public sealed record SystemProvision(string Point, IReadOnlyDictionary<string, string> Title);
public sealed record SystemExtensionPointInfo(string Code, string Module, IReadOnlyDictionary<string, string> Title,
    IReadOnlyDictionary<string, string> Description);
public sealed record SystemCompanyInfo(string Country, IReadOnlyList<string> Localizations,
    IReadOnlyList<SystemCompanyPack> Packs, IReadOnlyList<SystemCompanyPoint> ExtensionPoints);
public sealed record SystemCompanyPack(string Code, string Name, string? Module, bool ForCountry,
    int? AppliedVersion, int? LatestVersion, bool UpdateAvailable,
    SystemPackStatus Status, SystemPackAutoUpdate? AutoUpdate);   // Status and AutoUpdate: auto-pack-updates §7 (#505)
public sealed record SystemCompanyPoint(string Point, SystemPointStatus Status, IReadOnlyList<SystemPointProvider> Providers);
public enum SystemPointStatus { Provided, Missing }
public sealed record SystemPointProvider(string Module, IReadOnlyDictionary<string, string> Title);
```

**Rules of `Build`:**
- `Modules`: `catalog.InstalledModules` in order, `Code` = module name.
- `ExtensionPoints`: `catalog.ExtensionPoints` in order.
- `Company` is null when `company` is null. Otherwise:
  - **Active localizations** (`Localizations`, module names in catalog order): a localization module is active for the
    company when one of its packs is applied to the company, or is a dependency (`DependsOn`, transitively) of an
    applied pack.
  - **Packs**, in catalog order of `catalog.CountryPacks`: the installed pack whose code equals the company's country
    (`ForCountry` true), its dependencies (transitively), and every applied pack; each once. Then the applied packs no
    installed module declares, in the order they were **first applied** (the commit of each pack's first application;
    packs first applied in the same commit by code), with `Module` null, `Name` = code, `LatestVersion` null.
    `AppliedVersion` = the applied version or null; `LatestVersion` = `CountryPack.Version`;
    `UpdateAvailable` = latest is not null and (applied is null or applied < latest). *Amended by auto-pack-updates
    §7 (#505): each pack has a `Status` and its `AutoUpdate` notice; `UpdateAvailable` is true for every status but
    `UpToDate`, so it is false when the automatic update left nothing to confirm.*
  - **Extension points**: every `catalog.ExtensionPoints` entry in order; `Providers` = the provisions for that point
    of every module that is either not a localization or an active localization, in module order; `Status` =
    `Provided` when there is at least one, else `Missing`.
- **Deterministic.** No clock, no randomness, no I/O in `Build`: the same build, catalog and company state give the
  same answer, byte for byte. Nothing in the answer is a time.

### 3. Permissions

- **`system.read` is a member operation** (ADR 0031, `docs/adr/0031-member-operations.md`). Member operations are the
  route operations listed in `MemberOperations.All` (`src/NewDay.Host/Identity/ScopeCatalog.cs`), shared with #403:
  today `home.read`, `system.read` and `documents.read` (the last from [mcp-parity](mcp-parity.md) decision 6, #578). The identity policy decides them like any read of the company (`DecideRead`):
  no caller 401 `auth.unauthenticated`; no membership in the tenant 403 `auth.no-membership`; no company named 400
  `auth.company-required`; no role in the company 403 `auth.not-permitted` (rule `company-member`); otherwise
  permitted, with no scope, no role pattern and no agent command ceiling (an agent acts through the person it acts
  for). No scope covers a member operation (`scopeFor("system.read")` is null), so the OpenAPI has `x-operation` but
  no `x-scope`. `GET /me/commands` lists `system.read` for every member (open question 2). A token with no scope at all
  reads it; an MCP agent in a company where its owner has no role neither lists nor runs the tool. No command contract
  may be named like a member operation, and each member operation is the operation of a declared route (SM31 guards
  both).
- **Updating a pack** is `countrypack.apply`, which needs `setup.admin` as before; the server stays the judge. The page
  offers *Update pack* only when `permitted('countrypack.apply')`.

### 4. Shipped declarations

Every shipped module calls `About` with `en` and `et` title and description. Core modules give no version (they ship
with the core); `localization.ee` and `localization.eu` give their own SemVer version.

Extension points (owner, code, title en / et; the core's Estonian titles avoid country terms such as *e-arve*, which
the architecture test bans in core):

| Owner | Code | en | et |
| --- | --- | --- | --- |
| finance | `finance.setup-pack` | Country setup pack | Riigipakett |
| finance | `finance.public-holidays` | Public holidays | Riigipühad |
| finance | `finance.exchange-rates` | Exchange rates | Valuutakursid |
| tax-returns | `tax-returns.vat-return` | VAT return | Käibedeklaratsioon |
| tax-returns | `tax-returns.filing-channel` | Tax return filing | Deklaratsioonide esitamine |
| payments | `payments.reference` | Payment reference | Viitenumber |
| bank | `bank.file-format` | Bank statement and payment file formats | Pangaväljavõtete ja maksefailide vormingud |
| e-invoicing | `e-invoicing.format` | E-invoice format | Elektroonilise arve vorming |

Provisions (titles are the localization's; the tests pin only the words in **bold**):
- `localization.ee`: `finance.setup-pack` (Estonian chart of accounts, VAT categories and number series),
  `finance.public-holidays` (Estonian public holidays), `payments.reference` (Estonian reference number **7-3-1**),
  `tax-returns.vat-return` (**KMD** with INF A/B, VD), `tax-returns.filing-channel` (e-MTA),
  `e-invoicing.format` (**e-arve** 1.2).
- `localization.eu`: `finance.setup-pack` (ECB rate schedule), `finance.exchange-rates` (**ECB** reference rates),
  `e-invoicing.format` (**Peppol** BIS Billing 3.0), `bank.file-format` (ISO 20022 **camt.053** and pain.001).

Packs: `EE` has `Version = EstonianSetup.Version` (11 today), `EU` has `Version = EuLocalizationModule.PackVersion`
(1): the same constants the setup content is built with, so the latest version shown is the version
`countrypack.apply` records. Finance registers `CompanyCountryPacks` (country from the company record, applied packs
from the `AppliedSetupPackState` streams).

The core never names a country: `SystemModule`, `SystemOverview` and the web page contain no country code, authority
or format; the existing architecture test covers them. A localization declares itself.

### 5. The web page: Setup → System and modules

- **Page view** `system.modules` registered by `SystemModule`: kind `page`, page `system-modules`, title
  *System and modules* / *Süsteem ja moodulid*, section `setup` (*Setup* / *Seadistus*, order 90), `navOrder` 120 (last in Setup, after
  `schedule.list` 100 and `activity.list` 110), **no
  `scope`** (every member sees it). `APP_PAGES['system-modules']` = `/setup/system`; route `/setup/system`.
- **Client** (`web/src/api/system.ts`): `SystemClient.getSystemModules(companyId, signal?)` = `GET /system/modules`
  with `X-Company-Id`; `isSystemClient`; `adaptSystemModules(json)` refuses a body that is not the record (throws).
  The wire types are the generated ones (GR28): `system.ts` declares none by hand once the route is generated.
- **Page** (`web/src/system/SystemModulesPage.tsx`, export `SystemModulesPage`), asks once per company:
  - `h1` *System and modules* / *Süsteem ja moodulid*.
  - Table **Core** / **Tuum**, rows (header cell, value): *Version* / *Versioon*; *Commit* / *Kommit* (`—` when null);
    *Kernel schema* / *Tuuma skeem*; *Contract version* / *Liideste versioon*.
  - Table **Installed modules** / **Paigaldatud moodulid**, columns *Module, Kind, Version, Provides* / *Moodul, Liik,
    Versioon, Pakub*; the module cell shows the title in the UI language (`en` when missing) and the code; kind
    *Module, Localization, Plugin* / *Moodul, Lokaliseering, Plugin*; *Provides* lists the provision titles.
  - `h2` *Company: {name}* / *Ettevõte: {name}*; a line *Country: {country}* / *Riik: {country}*; a line
    *Localization: {titles}* / *Lokaliseering: {titles}* (*none* / *puudub* when none).
  - Table **Country packs** / **Riigipaketid**, columns *Pack, Applied, Latest, Status* / *Pakett, Rakendatud, Uusim,
    Olek*, one row per pack in the server's order: the code; the applied and latest versions (`—` when null); the
    status *Up to date* / *Ajakohane* when no update is available, *Not applied* / *Rakendamata* when applied is null,
    otherwise *Update available* / *Uuendus saadaval*, followed by the update button when the person may run it.
    *Amended by auto-pack-updates §7 (#505): the status is the server's `status` (adding *Needs confirmation* /
    *Vajab kinnitamist* and *Automatic update refused* / *Automaatne uuendus tagasi lükatud*), and an unread automatic
    update has a notice under the table with *Mark as read* and a link to the activity log.*
    No pack at all: *No country pack is installed for {country}.* / *Riigile {country} ei ole riigipaketti
    paigaldatud.*
  - Table **Extension points** / **Laienduspunktid**, columns *Extension point, Provider* / *Laienduspunkt, Pakkuja*:
    the providers' titles with their module code; a missing one *No provider* / *Pakkuja puudub*.
  - **Update.** When `updateAvailable` and `permitted('countrypack.apply')`: a button *Update pack* / *Uuenda paketti*
    (applied) or *Apply pack* / *Rakenda pakett* (not applied). Click: `simulate('countrypack.apply', { commandId,
    packCode }, companyId)` with a new UUID; a region **Update preview** / **Uuenduse eelvaade** lists the simulated
    events grouped by type in first-seen order, `{label} × {count}` (the catalogue's event label, the type when it has
    none), with buttons *Apply* / *Rakenda* and *Cancel* / *Loobu*. *Apply* runs `execute` with **the same payload**
    (same `commandId`), once; when it commits the page reads `/system/modules` again and, only when the result carries
    a `countrypack.applied` event, shows *Pack {code} is now at version {version}.* / *Pakett {code} on nüüd versioonil
    {version}.* with that event's version. A result without it (refused, or held for approval) claims no version. When
    `execute` gives no answer (a network failure) the preview stays and *Apply* sends the same payload again (same
    `commandId`, so the retry is the same command). *Cancel* closes the preview and runs nothing. A refused simulation shows its errors (localized as elsewhere) and no *Apply*.
  - A failed read: *Could not load the system information.* / *Süsteemi andmeid ei õnnestunud laadida.*
- **Mock** (`web/mock`): answers `GET /system/modules` for the demo company with the EE pack at 10 (latest 11), so the
  update flow can be shown; `countrypack.apply` (setup.admin) moves it to 11. *Amended by auto-pack-updates AP68
  (#505): the demo company is at 11 (latest 17), updated automatically with two changes waiting.*

## Scenarios

### 1. Declarations (no Docker; `ModuleCatalog.Build` of toy modules)

| # | Given | When | Then |
| --- | --- | --- | --- |
| SM1 | Toy `toy.books` with `About("2.3.1", {en Books, et Raamatud}, {en Keeps books, et Peab raamatuid})` | Build | `InstalledModules` has `toy.books`: version `2.3.1`, kind `Module`, the title and description as given, no packs, no provisions |
| SM2 | Toy `toy.plain` without `About`; toy `toy.titled` with `About(null, {en Titled}, {en …})` | Build | Both versions are the module assembly's informational version before `+`; `toy.plain` title `{en: toy.plain}`, empty description; `toy.titled` keeps its title |
| SM3 | Toy localization `toy.localization.xl`: `CountryPack("XL", "Toyland", []) { Version = 3 }`, `Provides(toy.vat-return, {en Toy VAT return})`; `toy.tax` declaring `toy.vat-return` | Build | The localization's kind `Localization`, packs `[XL]`, provides `[toy.vat-return]` with its title; `CountryPacks` has XL with version 3 |
| SM4 | `toy.tax` declares `toy.vat-return` then `toy.filing`; `toy.bank` declares `toy.bank-format` | Build | `ExtensionPoints` = `toy.vat-return`, `toy.filing` (module `toy.tax`), `toy.bank-format` (`toy.bank`), in that order |
| SM5 | The localization of SM3 registered **before** `toy.tax` | Build | Its provision of `toy.vat-return` is kept (resolved after all modules) |
| SM6 | The localization of SM3 without `toy.tax` installed | Build | Builds; a notice names `toy.localization.xl` and `toy.vat-return`; its `Provides` is empty |
| SM7 | Each, in a toy module: `About` twice; versions `1.2`, `v1.2.3`; title without `en`; description without `en`; point code `Bad Code`; one point declared by two modules; point title without `en`; the same point provided twice by one module; provision title without `en`; `CountryPack.Version = 0`; `CompanyCountryPacks` by two modules | Build | `ModuleCatalogException` whose problems name the module and the culprit. Valid neighbours build |
| SM8 | Any toy modules | Build | `InstalledModules` names equal `Modules`, in order (property) |
| SM9 | A toy module registering a `CompanyCountryPacks` reader; none | Build | `CompanyCountryPacks` is that reader; null |

### 2. The answer (no Docker; `SystemOverview`)

The toy catalog: `toy.tax` (points `toy.vat-return`, `toy.filing`), `toy.bank` (point `toy.bank-format`, and it
provides it itself: *Toy CSV*), the regional localization `toy.localization.xr` (pack `XR` v2, provides `toy.filing`
*Toy e-filing*), and `toy.localization.xl` (pack `XL` v3 depending on `XR`, provides `toy.vat-return` *Toy VAT return*).

| # | Given | When | Then |
| --- | --- | --- | --- |
| SM10 | `"1.4.0+3f2a9c1"`, `"1.4.0"`, `"1.4.0+"`; schema 9; contract `sha256:abc` | `Core` | Version `1.4.0` with commit `3f2a9c1`, null, null; schema 9; contract version as given |
| SM11 | The toy catalog | `Build` with no company | `Modules` mirror `InstalledModules` (code, title, version, kind, description, packs, provides); `ExtensionPoints` mirror the catalog's; `Company` null |
| SM12 | Company XL, applied `XL` 2 and `XR` 2 | `Build` | `Localizations` [`toy.localization.xr`, `toy.localization.xl`]; packs `XR` (for country false, 2/2, no update), `XL` (for country, 2/3, update available); `toy.vat-return` provided by `toy.localization.xl` *Toy VAT return*; `toy.filing` by `toy.localization.xr`; `toy.bank-format` by `toy.bank` |
| SM13 | Company XL with nothing applied | `Build` | `Localizations` empty; packs `XR` (null/2, update) and `XL` (null/3, update, for country); `toy.vat-return` and `toy.filing` missing (a localization counts only when its pack is applied); `toy.bank-format` provided (a non-localization's provision counts for every company) |
| SM14 | Company XL, applied `XL` 3 (only) | `Build` | `XL` 3/3 no update; `XR` (dependency, not applied) listed with null/2 and update; `toy.localization.xr` active through the dependency, so `toy.filing` provided |
| SM15 | Company of country `DE` (no installed pack), nothing applied | `Build` | Country `DE`; packs empty; localizations empty; `toy.vat-return` `Missing` with no providers |
| SM16 | Company XL that applied `ZZ` 1, then `XL` 3, then `YY` 2; `ZZ` and `YY` are packs no installed module declares | `Build` | Packs `XR`, `XL`, then `ZZ`, `YY` (first-applied order, not alphabetical): `ZZ` with module null, name `ZZ`, applied 1, latest null, no update, not for country; `YY` likewise with applied 2. Finance's reader returns the applied packs in first-applied order (EU then EE, or EE then EU) |
| SM17 | A third localization `toy.localization.xq` also providing `toy.vat-return`, pack `XQ` applied with `XL` | `Build` | `toy.vat-return` providers in module order |
| SM18 | The same inputs | `Build` twice | Identical JSON (`ContractJson`): deterministic |

### 3. The contract (no Docker; shipped modules)

| # | Given | When | Then |
| --- | --- | --- | --- |
| SM19 | The shipped modules | Generate OpenAPI | `GET /system/modules` only (no other method), operation id `get_system_modules`, tag `system`, `x-operation` `system.read`, **no** `x-scope`, no parameters, no body; 200 `$ref` `SystemModulesResponse`; 400, 401, 403 `ErrorResponse`, 403 naming `auth.no-membership` |
| SM20 | The shipped modules | Generate | `SystemModulesResponse` properties `core, modules, extensionPoints, company`; the nested records are inlined under it (as the endpoint schema generator does for `ReportResult`), not separate `components.schemas` entries: `core` has `version, commit, kernelSchemaVersion, contractVersion`, `modules[].kind` enum `module, localization, plugin`, `company.extensionPoints[].status` enum `provided, missing`, and the members of `company.packs[]` as in §2 |
| SM21 | The shipped modules | `ToMcpTools()` | `get_system_modules` after `explain`, read-only, input schema with no properties and nothing required |
| SM22 | The checked-in `contracts/` | Read | `openapi.json` has the path and schema; `mcp-tools.json` the tool |
| SM23 | The shipped modules | Build | `system` is installed (after `identity`); its views include `system.modules` as specified in §5 (page, setup section, `navOrder` 120, no scope) |

### 4. The shipped declarations (no Docker)

| # | Given | When | Then |
| --- | --- | --- | --- |
| SM24 | The shipped modules | Build | Every module has `en` and `et` title and description (no fallback title); every version is SemVer; `localization.ee` and `localization.eu` are `Localization` with packs `[EE]`, `[EU]`; every other module is `Module` |
| SM25 | The shipped modules | Build | The eight extension points of §4 exist with their owners and en/et titles |
| SM26 | The shipped modules | Build | `localization.ee` provides the six points of §4 (vat-return title contains `KMD`, e-invoicing.format `e-arve`, payments.reference `7-3-1`); `localization.eu` the four (`ECB`, `Peppol`, `camt.053`) |
| SM27 | The shipped modules | Build | Pack `EE` version = `EstonianSetup.Version` = `EstonianSetup.Pack.Version`; `EU` = `EuLocalizationModule.PackVersion` = `EuLocalizationModule.Pack.Version`; `CompanyCountryPacks` is registered (by finance) |

### 5. The host (Docker; the shipped distribution)

| # | Given | When | Then |
| --- | --- | --- | --- |
| SM28 | **The real case.** The demo EE company (EE pack applied, EU plan applied) like a real company after an upgrade to v11; accountant@dev | `GET /system/modules` | 200. Core: version and commit split from the `NewDay.Kernel` assembly's informational version; `kernelSchemaVersion` = `KernelSchema.CurrentVersion`; `contractVersion` = `info.version` of `GET /openapi/v1.json`. Modules: the catalog's names in order, `system` among them. Company: country `EE`; localizations [`localization.eu`, `localization.ee`]; packs `EU` 1/1 and `EE` 11/11 (`EstonianSetup.Version`), no update; `tax-returns.vat-return` provided by `localization.ee` (title contains `KMD`); `e-invoicing.format` by `localization.eu` (Peppol) then `localization.ee` (e-arve) |
| SM29 | A company of country `DE`, created with `company.create`, nothing applied; admin@dev | `GET /system/modules` in it | Country `DE`; packs empty; localizations empty; `tax-returns.vat-return` missing (*no VAT return provider*); every shipped extension point missing |
| SM30 | **Update preview.** An EE company created without its pack; admin@dev | Read; `POST /commands/countrypack.apply/simulate` `{packCode: EE}`; read; `POST /commands/countrypack.apply`; read | First read: `EE` applied null, latest 11, update available, for country; `EU` listed (dependency) not applied; vat-return missing. Simulation: not committed, succeeded, its first step's first event `countrypack.applied` with version 11, more steps follow (what it adds). The read after the simulation equals the first (nothing written). After the execution: `EE` 11/11, no update; `localization.ee` active; vat-return provided |
| SM31 | accountant@dev (Bookkeeping, no `setup.admin`) in demo; the same person in a company where she has no role; no token; a token without `X-Company-Id` | `GET /system/modules`; `GET /me/commands`; `countrypack.apply` | Demo: 200; `/me/commands` lists `system.read`, not `countrypack.apply`; `countrypack.apply` 403 `auth.missing-scope` rule `setup.admin`. The other company: 403 (`auth.not-permitted` or `auth.no-membership`), `/me/commands` there lacks `system.read`. No token: 401. No company: 400 `auth.company-required`. A token of the accountant with no scope at all (only `openid`): 200, `/me/commands` lists `system.read`. No command contract of the distribution is named like a member operation |
| SM32 | The accountant's MCP agent | `tools/list`; `tools/call get_system_modules` | Listed, read-only; the structured content deep-equals the REST answer for the same company. The same agent in a company where the accountant has no role: not listed; the call is an error result with `auth.no-membership` or `auth.not-permitted` |
| SM33 | The demo company | `GET /system/modules` twice | Deep-equal answers (deterministic) |

### 6. The web app (vitest; Playwright on the mock)

| # | Given | When | Then |
| --- | --- | --- | --- |
| SM34 | `HttpApiClient` | `getSystemModules('co-7')` | `GET /api/system/modules`, `X-Company-Id` co-7, the bearer token; the adapted answer keeps modules, points and packs in the server's order. A body without `core` or `modules` is refused (throws) |
| SM35 | The page view of SM23 | Navigation for a person with no scopes | Listed in the Setup section; links to `/setup/system` |
| SM36 | The EE answer (EE 11/11, EU 1/1), English | Open `/setup/system` | `getSystemModules` asked once with the company id; the Core table shows the version, commit, schema and contract version; the modules table has *Localization EE* with code `localization.ee`, kind *Localization*, its version and the provision titles; *Country: EE*; packs table rows `EU` and `EE` *Up to date*; the extension points table shows *VAT return* → *KMD with INF A/B, VD* (`localization.ee`); no *Update pack* button |
| SM37 | The DE answer | Open | *No country pack is installed for DE.*; *VAT return* → *No provider*; *Localization: none* |
| SM38 | EE applied 10, latest 11; `permitted('countrypack.apply')` true; then false; then EE not applied (permitted) | Open | The EE row: *Update available* with an *Update pack* button; then *Update available* and no button; then *Not applied* with an *Apply pack* button. The EU row (up to date) never has a button |
| SM39 | As SM38 (permitted) | Click *Update pack*; then *Apply* | `simulate('countrypack.apply', {commandId: UUID, packCode: 'EE'}, company)` once; the *Update preview* region lists *Country pack applied × 1*, *Account created × 2*, *Tax category created × 1*; `execute` not yet called. *Apply*: `execute` once with the same payload; the page reads again (2 calls) and shows *Pack EE is now at version 11.*; the preview is gone. An `execute` refused or committed without `countrypack.applied` shows no such line; an `execute` without an answer keeps the preview, and *Apply* again sends the same payload |
| SM40 | As SM39 | *Cancel* in the preview | `execute` never called; the preview is gone; the button is back |
| SM41 | The simulation refused with `countrypack.already-applied` | Click *Update pack* | The error is shown; no *Apply* button; `execute` never called |
| SM42 | The EE and DE answers, Estonian | Open | *Süsteem ja moodulid*, *Tuum*, *Paigaldatud moodulid*, *Riigipaketid*, *Laienduspunktid*, *Ajakohane*, *Pakkuja puudub*, *Uuenda paketti*, *Uuenduse eelvaade*; and *Vajab kinnitamist* (auto-pack-updates, #505) |
| SM43 | The read fails | Open | *Could not load the system information.* |
| SM44 | Mock (Playwright): admin@dev; accountant@dev | Sidebar Setup → *System and modules*; *Update pack*; *Apply* | Admin: the page shows *Localization EE*, *KMD*; the EE row has *Update pack*; the preview appears; after *Apply* the EE row says *Up to date*. Accountant: the page opens, no *Update pack* |

## Amended approved tests

- **RN60** (`docs/specs/reports-and-navigation-ui.md`, `NavigationSectionsContractTests`): its table gains
  `system.modules` in `setup` at `navOrder` 120 with no scope, so every shipped grid and page view keeps a place and
  RN61's unique `navOrder` per section holds.
- **U48** (`docs/specs/ui-polish.md`, `web/e2e/ui-polish.spec.ts`): the accountant (no `setup.admin`) no longer has no
  Setup section; it holds exactly *System and modules* (every member sees it, §5, SM35, SM44) and none of the
  `setup.admin` lists. The admin's part is unchanged.

## Amended approved spec text

- **`docs/specs/generated-module-routes.md`, *Serving* (line 83) and GR10:** a declared route operation that runs in a
  company refuses a caller without a company with **400** `auth.company-required`; every other refusal of the policy is
  **403** with exactly the policy's error; no caller is 401 `auth.unauthenticated`. An MCP read tool refuses the same
  way (the error result carries the same `ErrorResponse`). Previously the text said every refusal is 403; SM31 needs
  the 400 (`GET /system/modules` without `X-Company-Id`).

## Invariants touched (property-tested)

- **Replay equals state; simulate equals commit**: SM30 — the simulation's `countrypack.applied` version equals what
  the execution records and what the read then reports; the simulation writes nothing (the read is unchanged).
- **Idempotent retries**: SM39 — simulate and execute carry the same `commandId`, so a retried *Apply* is the same
  command.
- **Determinism**: SM18, SM33 — the answer depends on the build, the catalog and the company's state only.
- **One contract**: SM19–SM22 — REST, MCP and the web types come from the same C# records.

## Not in this increment

- Plugins (`ModuleKind.Plugin`): no plugin host in release 1.
- Registry lookup, holidays of other countries, VAT number checks as extension points: added when a module provides
  them (open question 5).
- Offering regional packs to companies of other countries (a DE company applying the EU pack from the page; open
  question 4). `countrypack.apply` already works through the generic command form.
- Upgrading modules (installing a new version) from the page: the page shows; deployments install.

## Open questions (with the test author's choices)

1. **Hosted route or query?** A hosted route declared through `EndpointContract` (`AgentReadable`), because queries
   (`GET /queries/{name}`) are lists of rows and are not MCP tools, while declared routes become read tools and
   generated web types (#376). It lives in a new `system` hosted module in `NewDay.Host` (the host owns the core
   version, the schema version and the contract set), listed in `Distribution.Modules()`; not added implicitly by the
   host, so the toy hosts of earlier specs (U65's exact `/me/commands`) do not change.
2. **Members or admins?** Members: versions are not sensitive, and a person seeing "no VAT return provider" is the
   point. A *member operation* (any role in the company, no scope), as `home.read` already is (#403); the alternative (a new scope such as
   `system.read` every role carries) would need a token change for every user. Choice: member operation, listed in
   `MemberOperations.All` with #403's `home.read` (ADR 0031).
3. **Where the latest pack version comes from.** Declared on `CountryPack.Version` (the same constant the setup
   content is built with; SM27 pins they agree) rather than evaluating the finance setup pack slot outside a command.
4. **Which packs a company sees.** Its country's pack, its dependencies and what it applied. A DE company sees no pack,
   not the regional EU pack; offering regional packs needs a rule the declarations do not carry yet (is a pack code a
   country or a group?). Proposal: a follow-up adds `CountryPack.Countries` (null = every country).
5. **Extension points are declared, not derived from provider slots.** Slots are technical (25 today, many internal)
   and some capabilities are not slots (bank file formats are `IBankFileFormats`, e-invoice formats
   `IEInvoiceProviderSource`). A declaration can drift from what the code does; proposal for a follow-up: an
   extension point names its slots and the catalog checks a provider registers one of them.
6. **When a localization counts for a company.** When its pack (or a pack depending on it) is applied, not by country
   alone: applying the pack is what makes a company use the localization's setup. A new EE company without its pack
   shows *missing* until it applies it (SM30).
7. **Commit in Docker builds.** The informational version carries `+<commit>` only when the build sees the git
   repository (SourceLink); the server image build may need `SourceRevisionId` passed in. Proposal: the image build
   passes it; until then the page shows `—`.
