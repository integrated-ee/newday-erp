import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import type { CommandMeta, FieldMeta, QueryMeta, RecordMeta } from '../contracts/types';
import { adaptCatalog, parseJsonExact } from './adapt';

// Spec docs/specs/year-end-close.md section 9 "Web and MCP" and its Labels table (#71, increment B) on the REAL
// generated contracts (contracts/ui-metadata.json, read as the browser reads GET /contracts): the three year-end
// commands with their labels, scope and reason; the fiscal year list (Finance, "Fiscal years" / "Majandusaastad") with
// its columns and status options; the fiscal-year record with Close / Reopen / Hard close offered by status and
// prefilled with the year's start; the ledger setup's year-end result account with a posting-account picker and its
// hint; no year-end.reverse-closing anywhere; the year-end refusals in both languages. Fails until increment B ships
// and the contracts are regenerated.

const catalog = adaptCatalog(parseJsonExact(readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8')));

function command(name: string): CommandMeta {
  const c = catalog.commands.find((x) => x.name === name);
  if (!c) throw new Error(`the real metadata has no command ${name}`);
  return c;
}
function field(fields: FieldMeta[], name: string, owner: string): FieldMeta {
  const f = fields.find((x) => x.name === name);
  if (!f) throw new Error(`${owner} has no field ${name}; it has ${fields.map((x) => x.name).join(', ')}`);
  return f;
}
function query(name: string): QueryMeta {
  const q = catalog.queries.find((x) => x.name === name);
  if (!q) throw new Error(`the real metadata has no query ${name}`);
  return q;
}
function record(entity: string): RecordMeta {
  const r = (catalog.records ?? []).find((x) => x.entity === entity);
  if (!r) throw new Error(`the real metadata has no record ${entity}`);
  return r;
}

describe('real contracts: the year-end commands (labels table)', () => {
  it.each([
    ['year-end.close', 'Close fiscal year', 'Sulge majandusaasta', false],
    ['year-end.reopen', 'Reopen fiscal year', 'Ava majandusaasta uuesti', true],
    ['year-end.hard-close', 'Hard-close fiscal year', 'Lukusta majandusaasta', true],
  ])('%s is "%s" / "%s", setup.admin, simulated, start a required date, reason required: %s', (name, en, et, reason) => {
    const c = command(name);
    expect(c.label).toEqual({ en, et });
    expect(c.module).toBe('ledger');
    expect(c.scopes).toEqual(['setup.admin']);
    expect(c.simulate).toBe(true);
    expect(field(c.fields, 'start', name)).toMatchObject({ type: 'date', required: true });
    expect(c.requiresReason === true).toBe(reason);
  });

  it('year-end.reverse-closing is internal: the web never sees it', () => {
    expect(catalog.commands.map((c) => c.name)).not.toContain('year-end.reverse-closing');
    for (const r of catalog.records ?? []) {
      expect((r.actions ?? []).map((a) => a.command), r.entity).not.toContain('year-end.reverse-closing');
    }
  });
});

describe('real contracts: the fiscal year list', () => {
  it('fiscal-year.list is "Fiscal years" / "Majandusaastad" over fiscal-year rows, filtered by status', () => {
    const q = query('fiscal-year.list');
    expect(q.label).toEqual({ en: 'Fiscal years', et: 'Majandusaastad' });
    expect(q.entity).toBe('fiscal-year');
    expect(q.filters).toContain('status');
  });

  it('has the columns of section 9 with their labels and types', () => {
    const columns = query('fiscal-year.list').columns;
    const c = (name: string) => field(columns, name, 'fiscal-year.list');
    expect(c('start')).toMatchObject({ type: 'date', label: { en: 'Start', et: 'Algus' } });
    expect(c('end')).toMatchObject({ type: 'date', label: { en: 'End', et: 'Lõpp' } });
    expect(c('documentNo').label).toEqual({ en: 'Closing entry', et: 'Sulgemiskanne' });
    expect(c('result')).toMatchObject({ type: 'money', label: { en: 'Result', et: 'Tulem' } });
    c('closedAt');
    c('closedBy');
  });

  it('status has Open, Closed and Hard-closed in both languages', () => {
    const status = field(query('fiscal-year.list').columns, 'status', 'fiscal-year.list');
    expect(status.type).toBe('enum');
    expect(status.options).toEqual([
      expect.objectContaining({ value: 'open', label: { en: 'Open', et: 'Avatud' } }),
      expect.objectContaining({ value: 'closed', label: { en: 'Closed', et: 'Suletud' } }),
      expect.objectContaining({ value: 'hard-closed', label: { en: 'Hard-closed', et: 'Lõplikult suletud' } }),
    ]);
  });
});

describe('real contracts: the fiscal-year record and its actions', () => {
  it('lives on the ledger.year-end stream, shows its status and history', () => {
    const r = record('fiscal-year');
    expect(r.stream).toBe('ledger.year-end');
    expect(r.statusField).toBe('status');
    expect(r.history).toBe(true);
    for (const name of ['start', 'end', 'status', 'documentNo', 'result', 'closedAt', 'closedBy']) field(r.fields, name, 'fiscal-year');
  });

  it.each([
    ['year-end.close', 'Close year', 'Sulge majandusaasta', 'open'],
    ['year-end.reopen', 'Reopen year', 'Ava majandusaasta uuesti', 'closed'],
    ['year-end.hard-close', 'Hard close', 'Lukusta majandusaasta', 'closed'],
  ])('offers %s ("%s" / "%s") while the status is %s, with start = the year', (name, en, et, status) => {
    const actions = record('fiscal-year').actions ?? [];
    const action = actions.find((a) => a.command === name);
    expect(action, `fiscal-year offers ${name}`).toBeDefined();
    expect(action!.label).toEqual({ en, et });
    expect(action!.when).toEqual({ field: 'status', equals: status });
    expect(['$self', 'start']).toContain(action!.prefill.start);
  });

  it('offers nothing on a hard-closed year', () => {
    const actions = record('fiscal-year').actions ?? [];
    expect(actions.filter((a) => a.when?.equals === 'hard-closed')).toEqual([]);
    expect(actions.every((a) => a.when !== undefined)).toBe(true);
  });
});

describe('real contracts: the ledger setup field', () => {
  it('yearEndResultAccount is a posting-account picker with its label and hint', () => {
    const f = field(command('ledger-setup.set').fields, 'yearEndResultAccount', 'ledger-setup.set');
    expect(f.label).toEqual({ en: 'Year-end result account', et: 'Aruandeaasta tulemuse konto' });
    expect(f.reference?.entity).toBe('posting-account');
    expect(f.help).toEqual({
      en: "Equity account that receives the year's result",
      et: 'Omakapitali konto, kuhu kantakse aasta tulem',
    });
    expect(f.required).toBe(false);
  });
});

describe('real contracts: the year-end refusals in English and Estonian', () => {
  it.each([
    [
      'year-end.close-blocked',
      'The fiscal year {from:date}–{to:date} cannot be closed yet: {count} step(s) are not done.',
      'Majandusaastat {from:date}–{to:date} ei saa veel sulgeda: {count} sammu on tegemata.',
    ],
    [
      'year-end.periods-not-closed',
      '{count} period(s) of the fiscal year {from:date}–{to:date} are not closed, the first starting {first:date}.',
      'Majandusaasta {from:date}–{to:date} {count} perioodi on sulgemata, esimene algab {first:date}.',
    ],
    [
      'year-end.year-closed',
      'The fiscal year {from:date}–{to:date} is closed; its periods cannot be reopened.',
      'Majandusaasta {from:date}–{to:date} on suletud; selle perioode ei saa uuesti avada.',
    ],
    [
      'year-end.year-hard-closed',
      'The fiscal year {from:date}–{to:date} is hard-closed and can never be reopened.',
      'Majandusaasta {from:date}–{to:date} on lõplikult suletud ja seda ei saa enam avada.',
    ],
  ])('%s has the texts of the labels table', (code, en, et) => {
    expect(catalog.messages?.errors[code]?.message).toEqual({ en, et });
  });

  it.each([
    'year-end.year-not-found',
    'year-end.already-closed',
    'year-end.not-closed',
    'year-end.previous-year-open',
    'year-end.previous-year-not-hard-closed',
    'year-end.later-year-closed',
    'year-end.last-period-closed',
    'year-end.last-period-soft-closed',
    'year-end.no-result-account',
    'ledger-setup.result-account-not-equity',
    'year-end.person-only',
    'year-end.nothing-to-reverse',
  ])('%s has a text and a next step in both languages', (code) => {
    const entry = catalog.messages?.errors[code];
    expect(entry?.message.en, code).toBeTruthy();
    expect(entry?.message.et, code).toBeTruthy();
    expect(entry?.nextStep?.en, code).toBeTruthy();
    expect(entry?.nextStep?.et, code).toBeTruthy();
  });
});
