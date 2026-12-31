/*
 * Example answers of `GET /system/modules` (spec docs/specs/system-modules.md §2 and §4, #408), as the server writes
 * them (ContractJson: camelCase, enums kebab-case, texts by language). Shared by the page tests (SM34-SM43) and the
 * mock (SM44). The module and provision titles follow the shipped declarations of spec §4.
 */

type Text = Record<string, string>;

const t = (en: string, et: string): Text => ({ en, et });

const CORE = { version: '1.4.0', commit: '3f2a9c1', kernelSchemaVersion: 9, contractVersion: 'sha256:1595b36d17ce1239' };

const EE_PROVIDES = [
  { point: 'finance.setup-pack', title: t('Estonian chart of accounts, VAT categories and number series', 'Eesti kontoplaan, käibemaksukategooriad ja numbriseeriad') },
  { point: 'finance.public-holidays', title: t('Estonian public holidays', 'Eesti riigipühad') },
  { point: 'payments.reference', title: t('Estonian reference number 7-3-1', 'Eesti viitenumber 7-3-1') },
  { point: 'tax-returns.vat-return', title: t('KMD with INF A/B, VD', 'KMD koos INF A/B-ga, VD') },
  { point: 'tax-returns.filing-channel', title: t('e-MTA', 'e-MTA') },
  { point: 'e-invoicing.format', title: t('e-arve 1.2', 'e-arve 1.2') },
];

const EU_PROVIDES = [
  { point: 'finance.setup-pack', title: t('ECB rate schedule', 'EKP kursside ajakava') },
  { point: 'finance.exchange-rates', title: t('ECB reference rates', 'EKP viitekursid') },
  { point: 'e-invoicing.format', title: t('Peppol BIS Billing 3.0', 'Peppol BIS Billing 3.0') },
  { point: 'bank.file-format', title: t('ISO 20022 camt.053 and pain.001', 'ISO 20022 camt.053 ja pain.001') },
];

const MODULES = [
  { code: 'finance', title: t('Finance', 'Finants'), version: '1.4.0', kind: 'module', description: t('Companies, accounts, periods and setup packs.', 'Ettevõtted, kontod, perioodid ja seadistuspaketid.'), countryPacks: [], provides: [] },
  { code: 'tax-returns', title: t('Tax returns', 'Maksudeklaratsioonid'), version: '1.4.0', kind: 'module', description: t('VAT returns and their filing.', 'Käibedeklaratsioonid ja nende esitamine.'), countryPacks: [], provides: [] },
  { code: 'payments', title: t('Payments', 'Maksed'), version: '1.4.0', kind: 'module', description: t('Payments received and made.', 'Laekumised ja väljamaksed.'), countryPacks: [], provides: [] },
  { code: 'bank', title: t('Bank', 'Pank'), version: '1.4.0', kind: 'module', description: t('Bank statements and payment files.', 'Pangaväljavõtted ja maksefailid.'), countryPacks: [], provides: [] },
  { code: 'e-invoicing', title: t('E-invoicing', 'E-arveldus'), version: '1.4.0', kind: 'module', description: t('Sending and receiving e-invoices.', 'E-arvete saatmine ja vastuvõtmine.'), countryPacks: [], provides: [] },
  { code: 'localization.eu', title: t('Localization EU', 'Lokaliseering EL'), version: '1.1.0', kind: 'localization', description: t('Rules shared by EU member states.', 'EL liikmesriikide ühised reeglid.'), countryPacks: ['EU'], provides: EU_PROVIDES },
  { code: 'localization.ee', title: t('Localization EE', 'Lokaliseering EE'), version: '2.3.0', kind: 'localization', description: t('Estonian accounting, tax and payment rules.', 'Eesti raamatupidamise, maksu- ja maksereeglid.'), countryPacks: ['EE'], provides: EE_PROVIDES },
  { code: 'identity', title: t('Identity', 'Identiteet'), version: '1.4.0', kind: 'module', description: t('People, roles and sign-in.', 'Inimesed, rollid ja sisselogimine.'), countryPacks: [], provides: [] },
  { code: 'system', title: t('System', 'Süsteem'), version: '1.4.0', kind: 'module', description: t('What runs and what each module provides.', 'Mis töötab ja mida iga moodul pakub.'), countryPacks: [], provides: [] },
];

const POINTS = [
  { code: 'finance.setup-pack', module: 'finance', title: t('Country setup pack', 'Riigipakett'), description: t('The chart of accounts and setup a country pack applies.', 'Riigipaketi kontoplaan ja seadistus.') },
  { code: 'finance.public-holidays', module: 'finance', title: t('Public holidays', 'Riigipühad'), description: t('Public holidays for calendars and due dates.', 'Riigipühad kalendrite ja tähtaegade jaoks.') },
  { code: 'finance.exchange-rates', module: 'finance', title: t('Exchange rates', 'Valuutakursid'), description: t('Where exchange rates come from.', 'Kust valuutakursid tulevad.') },
  { code: 'tax-returns.vat-return', module: 'tax-returns', title: t('VAT return', 'Käibedeklaratsioon'), description: t('The VAT return a company files.', 'Ettevõtte käibedeklaratsioon.') },
  { code: 'tax-returns.filing-channel', module: 'tax-returns', title: t('Tax return filing', 'Deklaratsioonide esitamine'), description: t('How returns reach the tax authority.', 'Kuidas deklaratsioonid maksuametisse jõuavad.') },
  { code: 'payments.reference', module: 'payments', title: t('Payment reference', 'Viitenumber'), description: t('The structured payment reference.', 'Struktureeritud viitenumber.') },
  { code: 'bank.file-format', module: 'bank', title: t('Bank statement and payment file formats', 'Pangaväljavõtete ja maksefailide vormingud'), description: t('The bank file formats read and written.', 'Loetavad ja kirjutatavad pangafailide vormingud.') },
  { code: 'e-invoicing.format', module: 'e-invoicing', title: t('E-invoice format', 'E-arve vorming'), description: t('The e-invoice formats sent and received.', 'Saadetavad ja vastuvõetavad e-arve vormingud.') },
];

const provisionsOf = (code: string) => MODULES.find((m) => m.code === code)!.provides;

/**
 * An answer for a company: the country, the applied versions of the packs EE and EU (null = not applied) and the latest
 * EE version. Localizations count when their pack (or a pack depending on them) is applied (spec open question 6); EE
 * depends on EU.
 */
/** The notice of an automatic update (spec auto-pack-updates §7, #505), as `SystemPackAutoUpdate` writes it. */
export type AutoUpdateFixture = {
  fromVersion: number;
  version: number;
  added: { command: string; label: Text; count: number }[];
  heldCount: number;
  refused: { code: string; field: string | null; rule: string | null; stepKey: string | null }[];
  acknowledged: boolean;
};

/** The status of a pack row (spec auto-pack-updates §7): from the applied and latest versions and the notice. */
function statusOf(applied: number | null, latest: number, auto: AutoUpdateFixture | null) {
  if (applied === null) return 'not-applied';
  if (applied >= latest) return 'up-to-date';
  if (auto !== null && auto.version === latest && auto.refused.length > 0) return 'update-refused';
  if (auto !== null && auto.version === latest) return auto.heldCount > 0 ? 'needs-confirmation' : 'up-to-date';
  return 'update-available';
}

export function systemAnswer(company: { country: string; ee: number | null; eu: number | null; eeLatest?: number; eeAuto?: AutoUpdateFixture | null } | null) {
  if (company === null) return { core: CORE, modules: MODULES, extensionPoints: POINTS, company: null, demoDataAllowed: false, secondPersonRequired: true };
  const eeLatest = company.eeLatest ?? 11;
  const estonian = company.country === 'EE';
  const euActive = company.eu !== null || company.ee !== null;
  const eeActive = company.ee !== null;
  const localizations = [...(euActive ? ['localization.eu'] : []), ...(eeActive ? ['localization.ee'] : [])];
  const pack = (code: string, module: string, name: string, forCountry: boolean, applied: number | null, latest: number, auto: AutoUpdateFixture | null = null) => {
    const status = statusOf(applied, latest, auto);
    return {
      code,
      name,
      module,
      forCountry,
      appliedVersion: applied,
      latestVersion: latest,
      updateAvailable: status !== 'up-to-date',
      status,
      autoUpdate: auto,
    };
  };
  const packs = estonian || company.ee !== null || company.eu !== null
    ? [pack('EU', 'localization.eu', 'European Union', false, company.eu, 1), pack('EE', 'localization.ee', 'Estonia', estonian, company.ee, eeLatest, company.eeAuto ?? null)]
    : [];
  const extensionPoints = POINTS.map((p) => {
    const providers = localizations.flatMap((module) =>
      provisionsOf(module)
        .filter((v) => v.point === p.code)
        .map((v) => ({ module, title: v.title })),
    );
    return { point: p.code, status: providers.length > 0 ? 'provided' : 'missing', providers };
  });
  return { core: CORE, modules: MODULES, extensionPoints: POINTS, company: { country: company.country, localizations, packs, extensionPoints }, demoDataAllowed: false, secondPersonRequired: true };
}

/** SM36: the demo company after today's upgrade, EE 11/11 and EU 1/1. */
export const SYSTEM_EE_JSON = JSON.stringify(systemAnswer({ country: 'EE', ee: 11, eu: 1 }));

/** SM38: EE applied 10, latest 11; EU 1/1. */
export const SYSTEM_EE_BEHIND_JSON = JSON.stringify(systemAnswer({ country: 'EE', ee: 10, eu: 1 }));

/** SM38: EE not applied (EU applied 1/1). */
export const SYSTEM_EE_NOT_APPLIED_JSON = JSON.stringify(systemAnswer({ country: 'EE', ee: null, eu: 1 }));

/** SM37: a German company, nothing applied: no pack, no localization, every point missing. */
export const SYSTEM_DE_JSON = JSON.stringify(systemAnswer({ country: 'DE', ee: null, eu: null }));

// ---- #505: automatic additive pack updates (spec docs/specs/auto-pack-updates.md §7, AP62-AP68) ------------------------

/** What the automatic run of EE 11 → 17 added in Villem's case (spec §8), as counted per command with its labels. */
export const EE_AUTO_ADDED = [
  { command: 'number-series.define', label: t('Define number series', 'Määra numbriseeria'), count: 11 },
  { command: 'account.create', label: t('Create G/L account', 'Loo pearaamatu konto'), count: 10 },
  { command: 'inventory.set-posting-setup', label: t('Set inventory posting setup', 'Määra varude konteerimine'), count: 1 },
];

/** EE 11 → 17 run automatically; the 1500 update and the GOODS setup wait (2); not read. EU 1/1. */
export const EE_AUTO_NEEDS_CONFIRMATION: AutoUpdateFixture = { fromVersion: 11, version: 17, added: EE_AUTO_ADDED, heldCount: 2, refused: [], acknowledged: false };

/** AP62: EE needs confirmation (11 → 17, 2 waiting), the notice not read. */
export const SYSTEM_EE_NEEDS_CONFIRMATION_JSON = JSON.stringify(systemAnswer({ country: 'EE', ee: 11, eu: 1, eeLatest: 17, eeAuto: EE_AUTO_NEEDS_CONFIRMATION }));

/** AP64: the same after Mark as read: still needs confirmation, the notice read. */
export const SYSTEM_EE_NEEDS_CONFIRMATION_READ_JSON = JSON.stringify(systemAnswer({ country: 'EE', ee: 11, eu: 1, eeLatest: 17, eeAuto: { ...EE_AUTO_NEEDS_CONFIRMATION, acknowledged: true } }));

/** AP63: the automatic run of EE 17 was refused (a code without a catalogue text, shown as the code). */
export const SYSTEM_EE_REFUSED_JSON = JSON.stringify(
  systemAnswer({
    country: 'EE',
    ee: 11,
    eu: 1,
    eeLatest: 17,
    eeAuto: { fromVersion: 11, version: 17, added: [], heldCount: 2, refused: [{ code: 'toy.blocked', field: 'no', rule: 'toy-blocked', stepKey: 'account:2000' }], acknowledged: false },
  }),
);

/** After Update pack: EE 17/17 up to date; the notice of the automatic run is still unread (nothing waits now). */
export const SYSTEM_EE_UPDATED_UNREAD_JSON = JSON.stringify(systemAnswer({ country: 'EE', ee: 17, eu: 1, eeLatest: 17, eeAuto: { ...EE_AUTO_NEEDS_CONFIRMATION, heldCount: 0 } }));

/** After Update pack and Mark as read: EE 17/17, the notice read. */
export const SYSTEM_EE_UPDATED_READ_JSON = JSON.stringify(systemAnswer({ country: 'EE', ee: 17, eu: 1, eeLatest: 17, eeAuto: { ...EE_AUTO_NEEDS_CONFIRMATION, heldCount: 0, acknowledged: true } }));
