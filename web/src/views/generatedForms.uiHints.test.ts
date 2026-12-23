import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { adaptCatalog, parseJsonExact } from '../api/adapt';
import type { FormSnapshot, ItemSnapshot } from '../test/formSnapshot';
import { catalogSnapshot } from '../test/formSnapshot';

// Spec docs/specs/slice-4/ui-hints.md UH30 (#199): the forms generated from the real contracts are unchanged or better
// once the hints come from the C# records instead of the adapter's guesses and the views' hints.
//
// __fixtures__/generated-forms.before.json was captured from contracts/ui-metadata.json with main's adapter before
// #199 (every command's generated form at 1280 px: sections, placed fields with widget, type, span, reference,
// currency field and line fields, the hidden ids and the palette words). Never regenerate it: it is the "before".
// The comparison is per field that existed before, so commands and fields added later by other work do not break it.

type Change = { money: string | null } | { newId: true } | { reference: string };

/**
 * The improvements #199 makes (UH31, UH32, UH34), by command and path: an amount becomes money (in the command's
 * `currency`, or the base currency: null), an id becomes a hidden id the client draws. Everything else stays.
 */
const IMPROVEMENTS: Record<string, Record<string, Change>> = {
  'bank-statement.import': { openingBalance: { money: 'currency' }, closingBalance: { money: 'currency' }, 'lines[].amount': { money: 'currency' } },
  // #1014 (docs/specs/slice-4/parties.md P67): the country is picked from the lookup of the country codes.
  'company.create': { country: { reference: 'country' } },
  'crm.create-opportunity': { amount: { money: 'currency' } },
  'crm.update-opportunity': { amount: { money: 'currency' } },
  'payment.record-made': { amount: { money: 'currency' }, 'applications[].amount': { money: 'currency' } },
  'payment.record-received': { amount: { money: 'currency' }, 'applications[].amount': { money: 'currency' } },
  'purchase.post-invoice': { 'lines[].unitPrice': { money: 'currency' } },
  'sales.post-invoice': { 'lines[].unitPrice': { money: 'currency' } },
  'sales.create-quote': { 'lines[].unitPrice': { money: 'currency' } },
  'sales.update-quote': { 'lines[].unitPrice': { money: 'currency' } },
  'project-entry.record-expense': { amount: { money: null }, billableAmount: { money: null }, entryId: { newId: true } },
  'project-entry.record-time': { entryId: { newId: true } },
  'project.create': {
    'budget[].unitCost': { money: null },
    'budget[].unitPrice': { money: null },
    'billingPlan[].amount': { money: null },
    'resourcePrices[].unitPrice': { money: null },
  },
  'project.update': {
    'budget[].unitCost': { money: null },
    'budget[].unitPrice': { money: null },
    'billingPlan[].amount': { money: null },
    'resourcePrices[].unitPrice': { money: null },
  },
  'resource.create': { unitCost: { money: null }, unitPrice: { money: null } },
  'resource.set-price': { unitCost: { money: null }, unitPrice: { money: null } },
  'identity.invite-person': { invitationId: { newId: true } },
  'payment-file.create': { fileId: { newId: true } },
};

/**
 * docs/specs/production-web.md (#517) mechanism 1, "Forms this newly affects": an array of scalars that the before
 * snapshot showed as an empty lines grid is now a text list, a group of enum check boxes, or hidden (a uuid array with
 * no lookup). Other fields of these forms stay as they were.
 */
type ListChange = { list: 'text-list' | 'date-list' | 'enum' } | { hidden: true };
const PRODUCTION_WEB: Record<string, Record<string, ListChange>> = {
  'calendar.create': { workingDays: { list: 'enum' }, nonWorkingDays: { list: 'date-list' } },
  'calendar.update': { workingDays: { list: 'enum' }, nonWorkingDays: { list: 'date-list' } },
  'identity.assign-role': { companies: { hidden: true } },
  'identity.define-permission-set': { commands: { list: 'text-list' } },
  'identity.define-role': { permissionSets: { list: 'text-list' } },
  'project-entry.approve': { entryIds: { hidden: true } },
  'project.invoice-billing-plan': { lineCodes: { list: 'text-list' } },
  'project.invoice-time-and-expenses': { entryIds: { hidden: true } },
};

/** The before snapshot with the improvements applied: what the forms must look like now. */
function expected(before: FormSnapshot): FormSnapshot {
  const lists = PRODUCTION_WEB[before.name] ?? {};
  const changes = IMPROVEMENTS[before.name] ?? {};
  const asMoney = <T extends { type: string; currencyField?: string; scale?: number }>(item: T, currency: string | null): T => {
    const { scale: _scale, currencyField: _currency, ...rest } = item;
    return { ...(rest as T), type: 'money', ...(currency ? { currencyField: currency } : {}) };
  };
  const newIds = Object.entries(changes).filter(([, c]) => 'newId' in c).map(([path]) => path);
  return {
    ...before,
    hidden: [...before.hidden, ...newIds],
    sections: before.sections.map((section) => ({
      ...section,
      items: section.items
        .filter((item) => !newIds.includes(item.path))
        .filter((item) => !(lists[item.path] && 'hidden' in lists[item.path]!))
        .map((item): ItemSnapshot => {
          const list = lists[item.path];
          if (list && 'list' in list) {
            // A text list is one text input, a date list a date picker; enum check boxes keep the enum widget; none spans the
            // row as the grid did.
            const { fields: _fields, ...rest } = item;
            const widget = { 'text-list': 'text', 'date-list': 'date', enum: 'lookup' }[list.list];
            return { ...rest, type: list.list, widget, span: 1 } as ItemSnapshot;
          }
          const own = changes[item.path];
          let next: ItemSnapshot = own && 'money' in own ? { ...asMoney(item, own.money), widget: 'money' } : item;
          if (own && 'reference' in own) next = { ...item, type: 'reference', reference: own.reference, widget: 'lookup' };
          if (next.fields) {
            next = {
              ...next,
              fields: next.fields.map((child) => {
                const change = changes[`${item.path}[].${child.name}`];
                return change && 'money' in change ? asMoney(child, change.money) : child;
              }),
            };
          }
          return next;
        }),
    })),
  };
}

/**
 * Integration of 2 Dec: what other work removed on purpose since the snapshot. #319 made the worker-only commands
 * internal (no surface offers them); #323 moved the seller out of the document profile (its legacy members are refused
 * and not offered). Those commands and fields are left out of the comparison; everything else still must hold.
 */
const REMOVED_BY_OTHER_WORK: Record<string, string[] | 'command'> = {
  'documents.record-render-failure': 'command',
  'documents.record-rendering': 'command',
  'vat.record-filing-result': 'command',
  'documents.set-company-profile': ['address', 'vatNumber', 'email', 'phone', 'website', 'bankAccounts'],
};

const before: FormSnapshot[] = (JSON.parse(readFileSync(resolve(process.cwd(), 'src/views/__fixtures__/generated-forms.before.json'), 'utf-8')) as FormSnapshot[])
  .filter((s) => REMOVED_BY_OTHER_WORK[s.name] !== 'command')
  .map((s) => {
    const removed = REMOVED_BY_OTHER_WORK[s.name];
    return Array.isArray(removed)
      ? { ...s, sections: s.sections.map((section) => ({ ...section, items: section.items.filter((item) => !removed.includes(item.path)) })) }
      : s;
  });
const now = catalogSnapshot(adaptCatalog(parseJsonExact(readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8'))));
const nowByName = new Map(now.map((s) => [s.name, s]));

/** Where each placed field is now: section id and item, by path. */
function placed(snapshot: FormSnapshot): Map<string, { section: string; item: ItemSnapshot; index: number }> {
  const result = new Map<string, { section: string; item: ItemSnapshot; index: number }>();
  let index = 0;
  for (const section of snapshot.sections) for (const item of section.items) result.set(item.path, { section: section.id, item, index: index++ });
  return result;
}

describe('UH30 generated forms from the real contracts: unchanged or better', () => {
  it('the before snapshot covers the shipped commands (sanity)', () => {
    expect(before.length).toBeGreaterThan(100);
    expect(before.find((s) => s.name === 'sales.post-invoice')).toBeDefined();
  });

  it.each(before.map((s) => [s.name, s] as const))('%s', (name, snapshot) => {
    const after = nowByName.get(name);
    expect(after, `${name} is gone from the contracts`).toBeDefined();
    const want = expected(snapshot);
    const got = placed(after!);
    const wanted = placed(want);

    for (const [path, { section, item }] of wanted) {
      const actual = got.get(path);
      expect(actual, `${name}: ${path} is no longer placed in the generated form`).toBeDefined();
      expect(actual!.section, `${name}: ${path} moved to another section`).toBe(section);
      const { fields: wantFields, ...wantItem } = item;
      const { fields: gotFields, ...gotItem } = actual!.item;
      expect(gotItem, `${name}: ${path}`).toEqual(wantItem);
      for (const child of wantFields ?? []) {
        expect(
          (gotFields ?? []).find((f) => f.name === child.name),
          `${name}: ${path}[].${child.name}`,
        ).toEqual(child);
      }
    }

    // The fields placed before keep their relative order.
    const order = [...wanted.keys()].map((path) => got.get(path)!.index);
    expect(order, `${name}: the fields placed before are in another order`).toEqual([...order].sort((a, b) => a - b));

    // Ids hidden before (and the new ones) are hidden now; a hidden id is never placed.
    for (const path of want.hidden) {
      expect(after!.hidden, `${name}: ${path} must be a hidden id`).toContain(path);
      expect(got.has(path), `${name}: ${path} is hidden, it must not be placed`).toBe(false);
    }

    // The palette still finds the command by every word it found it by.
    for (const language of ['en', 'et'] as const) {
      for (const word of want.words[language]) expect(after!.words[language], `${name}: palette word "${word}" (${language})`).toContain(word);
    }
  });
});
