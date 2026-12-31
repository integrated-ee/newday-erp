import type { components } from './generated/openapi';

/*
 * The System and modules client (spec docs/specs/system-modules.md §5, #408): `GET /system/modules` with the company
 * header, as the Setup page "System and modules" reads it. The shapes are generated from the C# records
 * (SystemModulesResponse and the records it holds) through contracts/openapi.json into ./generated/openapi (spec
 * generated-module-routes GR27-GR28): camelCase, enums kebab-case, texts by language. Nothing here declares a wire
 * record a second time; the names below are aliases the page uses.
 */

/** The answer of `GET /system/modules`. */
export type SystemModules = components['schemas']['SystemModulesResponse'];

/** Texts by language code, e.g. `{ en: 'VAT return', et: 'Käibedeklaratsioon' }`. */
export type SystemText = SystemModuleInfo['title'];

export type SystemCoreInfo = SystemModules['core'];

export type SystemModuleInfo = SystemModules['modules'][number];

export type SystemModuleKind = SystemModuleInfo['kind'];

export type SystemProvision = SystemModuleInfo['provides'][number];

export type SystemExtensionPointInfo = SystemModules['extensionPoints'][number];

export type SystemCompanyInfo = NonNullable<SystemModules['company']>;

export type SystemCompanyPack = SystemCompanyInfo['packs'][number];

/** A pack row's status (spec auto-pack-updates §7): what, if anything, is left of the latest version. */
export type SystemPackStatus = SystemCompanyPack['status'];

/** The notice of a pack's automatic update (spec auto-pack-updates §7), or null without one. */
export type SystemPackAutoUpdate = NonNullable<SystemCompanyPack['autoUpdate']>;

export type SystemPackAddition = SystemPackAutoUpdate['added'][number];

export type SystemPackReason = SystemPackAutoUpdate['refused'][number];

export type SystemCompanyPoint = SystemCompanyInfo['extensionPoints'][number];

export type SystemPointStatus = SystemCompanyPoint['status'];

export type SystemPointProvider = SystemCompanyPoint['providers'][number];

/** A decision rule of the company (spec rule-bindings §6, #549): who answers it and who else could. */
export type SystemCompanyRule = SystemCompanyInfo['rules'][number];

export type SystemRuleProvider = SystemCompanyRule['providers'][number];

/** Reads the System and modules answer. */
export interface SystemClient {
  /** `GET /system/modules` with `X-Company-Id: companyId`. */
  getSystemModules(companyId: string, signal?: AbortSignal): Promise<SystemModules>;
}

/** True when the client reads the System and modules answer. */
export function isSystemClient(client: unknown): client is SystemClient {
  return typeof client === 'object' && client !== null && typeof (client as SystemClient).getSystemModules === 'function';
}

type Json = Record<string, unknown>;

/** The body was not the record: the page shows a failed read rather than half an answer. */
function invalid(what: string): never {
  throw new Error(`The System and modules answer is not valid: ${what}.`);
}

function obj(raw: unknown, what: string): Json {
  return typeof raw === 'object' && raw !== null && !Array.isArray(raw) ? (raw as Json) : invalid(`${what} is not an object`);
}

function list<T>(raw: unknown, what: string, item: (value: unknown, what: string) => T): T[] {
  return Array.isArray(raw) ? raw.map((value, i) => item(value, `${what}[${i}]`)) : invalid(`${what} is not a list`);
}

function str(raw: unknown, what: string): string {
  return typeof raw === 'string' ? raw : invalid(`${what} is not text`);
}

function nullableStr(raw: unknown, what: string): string | null {
  return raw === null || raw === undefined ? null : str(raw, what);
}

function int(raw: unknown, what: string): number {
  return typeof raw === 'number' && Number.isInteger(raw) ? raw : invalid(`${what} is not a whole number`);
}

function nullableInt(raw: unknown, what: string): number | null {
  return raw === null || raw === undefined ? null : int(raw, what);
}

function bool(raw: unknown, what: string): boolean {
  return typeof raw === 'boolean' ? raw : invalid(`${what} is not true or false`);
}

function oneOf<T extends string>(raw: unknown, values: readonly T[], what: string): T {
  return typeof raw === 'string' && (values as readonly string[]).includes(raw) ? (raw as T) : invalid(`${what} is not one of ${values.join(', ')}`);
}

function texts(raw: unknown, what: string): SystemText {
  const o = obj(raw, what);
  return Object.fromEntries(Object.entries(o).map(([language, value]) => [language, str(value, `${what}.${language}`)]));
}

const KINDS: readonly SystemModuleKind[] = ['module', 'localization', 'plugin'];
const STATUSES: readonly SystemPointStatus[] = ['provided', 'missing'];
const PACK_STATUSES: readonly SystemPackStatus[] = ['up-to-date', 'not-applied', 'update-available', 'needs-confirmation', 'update-refused'];

function core(raw: unknown, what: string): SystemCoreInfo {
  const r = obj(raw, what);
  return {
    version: str(r.version, `${what}.version`),
    commit: nullableStr(r.commit, `${what}.commit`),
    kernelSchemaVersion: int(r.kernelSchemaVersion, `${what}.kernelSchemaVersion`),
    contractVersion: str(r.contractVersion, `${what}.contractVersion`),
  };
}

function provision(raw: unknown, what: string): SystemProvision {
  const r = obj(raw, what);
  return { point: str(r.point, `${what}.point`), title: texts(r.title, `${what}.title`) };
}

function module(raw: unknown, what: string): SystemModuleInfo {
  const r = obj(raw, what);
  return {
    code: str(r.code, `${what}.code`),
    title: texts(r.title, `${what}.title`),
    version: str(r.version, `${what}.version`),
    kind: oneOf(r.kind, KINDS, `${what}.kind`),
    description: texts(r.description, `${what}.description`),
    countryPacks: list(r.countryPacks, `${what}.countryPacks`, str),
    provides: list(r.provides, `${what}.provides`, provision),
  };
}

function point(raw: unknown, what: string): SystemExtensionPointInfo {
  const r = obj(raw, what);
  return {
    code: str(r.code, `${what}.code`),
    module: str(r.module, `${what}.module`),
    title: texts(r.title, `${what}.title`),
    description: texts(r.description, `${what}.description`),
  };
}

function pack(raw: unknown, what: string): SystemCompanyPack {
  const r = obj(raw, what);
  return {
    code: str(r.code, `${what}.code`),
    name: str(r.name, `${what}.name`),
    module: nullableStr(r.module, `${what}.module`),
    forCountry: bool(r.forCountry, `${what}.forCountry`),
    appliedVersion: nullableInt(r.appliedVersion, `${what}.appliedVersion`),
    latestVersion: nullableInt(r.latestVersion, `${what}.latestVersion`),
    updateAvailable: bool(r.updateAvailable, `${what}.updateAvailable`),
    status: oneOf(r.status, PACK_STATUSES, `${what}.status`),
    autoUpdate: autoUpdate(r.autoUpdate, `${what}.autoUpdate`),
  };
}

function addition(raw: unknown, what: string): SystemPackAddition {
  const r = obj(raw, what);
  return { command: str(r.command, `${what}.command`), label: texts(r.label, `${what}.label`), count: int(r.count, `${what}.count`) };
}

function reason(raw: unknown, what: string): SystemPackReason {
  const r = obj(raw, what);
  return {
    code: str(r.code, `${what}.code`),
    field: nullableStr(r.field, `${what}.field`),
    rule: nullableStr(r.rule, `${what}.rule`),
    stepKey: nullableStr(r.stepKey, `${what}.stepKey`),
  };
}

function autoUpdate(raw: unknown, what: string): SystemPackAutoUpdate | null {
  if (raw === null || raw === undefined) return null;
  const r = obj(raw, what);
  return {
    fromVersion: int(r.fromVersion, `${what}.fromVersion`),
    version: int(r.version, `${what}.version`),
    added: list(r.added, `${what}.added`, addition),
    heldCount: int(r.heldCount, `${what}.heldCount`),
    refused: list(r.refused, `${what}.refused`, reason),
    acknowledged: bool(r.acknowledged, `${what}.acknowledged`),
  };
}

function provider(raw: unknown, what: string): SystemPointProvider {
  const r = obj(raw, what);
  return { module: str(r.module, `${what}.module`), title: texts(r.title, `${what}.title`) };
}

function companyPoint(raw: unknown, what: string): SystemCompanyPoint {
  const r = obj(raw, what);
  return {
    point: str(r.point, `${what}.point`),
    status: oneOf(r.status, STATUSES, `${what}.status`),
    providers: list(r.providers, `${what}.providers`, provider),
  };
}

function ruleProvider(raw: unknown, what: string): SystemRuleProvider {
  const r = obj(raw, what);
  return {
    name: str(r.name, `${what}.name`),
    module: str(r.module, `${what}.module`),
    title: texts(r.title, `${what}.title`),
    description: texts(r.description, `${what}.description`),
  };
}

function rule(raw: unknown, what: string): SystemCompanyRule {
  const r = obj(raw, what);
  return {
    slot: str(r.slot, `${what}.slot`),
    module: str(r.module, `${what}.module`),
    title: texts(r.title, `${what}.title`),
    description: texts(r.description, `${what}.description`),
    provider: str(r.provider, `${what}.provider`),
    bindingVersion: nullableInt(r.bindingVersion, `${what}.bindingVersion`),
    providerMissing: bool(r.providerMissing, `${what}.providerMissing`),
    providers: list(r.providers, `${what}.providers`, ruleProvider),
  };
}

function company(raw: unknown, what: string): SystemCompanyInfo | null {
  if (raw === null || raw === undefined) return null;
  const r = obj(raw, what);
  return {
    country: str(r.country, `${what}.country`),
    localizations: list(r.localizations, `${what}.localizations`, str),
    packs: list(r.packs, `${what}.packs`, pack),
    extensionPoints: list(r.extensionPoints, `${what}.extensionPoints`, companyPoint),
    // A server from before decision rules (#549) does not send them: no rules.
    rules: r.rules === undefined ? [] : list(r.rules, `${what}.rules`, rule),
  };
}

/** The server's JSON of `GET /system/modules`, in the server's order; throws when the body is not the record. */
export function adaptSystemModules(raw: unknown): SystemModules {
  const r = obj(raw, 'the answer');
  return {
    core: core(r.core, 'core'),
    modules: list(r.modules, 'modules', module),
    extensionPoints: list(r.extensionPoints, 'extensionPoints', point),
    company: company(r.company, 'company'),
    // Whether the server takes demo data (demo data spec 1.3); a server from before it does not say, and so does not.
    demoDataAllowed: r.demoDataAllowed === undefined ? false : bool(r.demoDataAllowed, 'demoDataAllowed'),
    // A server from before the setting (#1107) does not say: a second person is required.
    secondPersonRequired: r.secondPersonRequired === undefined ? true : bool(r.secondPersonRequired, 'secondPersonRequired'),
  };
}
