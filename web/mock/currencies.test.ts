import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { adaptCatalog, adaptRecord, parseJsonExact } from '../src/api/adapt.ts';
import type { ContractCatalog, RecordData } from '../src/contracts/types.ts';
import { compareDecimals } from '../src/format/decimal.ts';
import type { ViewDefinition } from '../src/views/viewDefinition.ts';
import { MockServer, type MockResponse } from './handlers.ts';

// Slice 2 currencies spec X60-X64 (docs/specs/slice-2/currencies.md §6) on the mock API the e2e tests run
// against. The server generates the currency and schedule record types and their lists into
// contracts/ui-metadata.json (design rule 5: one contract), so the mock must serve exactly those, not a
// hand-written second definition, and seed a consistent story: USD and GBP with ECB rates, and the ecb-rates
// schedule whose last run succeeded.

const HEADERS = { authorization: 'Bearer dev:admin@dev', 'x-company-id': 'demo', 'content-type': 'application/json' };

const call = (server: MockServer, method: string, url: string): MockResponse => server.handle({ method, url, headers: HEADERS, body: '' });

const wire = (res: MockResponse): unknown =>
  typeof res.body === 'string' ? parseJsonExact(res.body) : parseJsonExact(JSON.stringify(res.body ?? null));

const metadata = (res: MockResponse): unknown => JSON.parse(typeof res.body === 'string' ? res.body : JSON.stringify(res.body ?? null));

const same = (actual: unknown, expected: string) =>
  expect(compareDecimals(String(actual), expected), `${String(actual)} must equal ${expected}`).toBe(0);

function record(server: MockServer, entity: string, id: string): RecordData {
  const res = call(server, 'GET', `/records/${entity}/${id}`);
  expect(res.status, `${entity}/${id} must exist`).toBe(200);
  return adaptRecord(wire(res));
}

function rows(server: MockServer, query: string, filter = ''): Record<string, unknown>[] {
  const res = call(server, 'GET', `/queries/${query}${filter}`);
  expect(res.status, `query ${query} must exist`).toBe(200);
  return wire(res) as Record<string, unknown>[];
}

const uiMetadataText = readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8');
const generated: ContractCatalog = adaptCatalog(parseJsonExact(uiMetadataText));
const served = (server: MockServer): ContractCatalog => adaptCatalog(metadata(call(server, 'GET', '/contracts')));

describe('mock: currencies and schedules are the generated contracts (X60-X63)', () => {
  const server = new MockServer();
  const catalog = served(server);

  it.each(['currency', 'schedule'])('the %s record type is the one the server generates', (entity) => {
    const expected = generated.records?.find((r) => r.entity === entity);
    expect(expected, `contracts/ui-metadata.json must have the ${entity} record`).toBeDefined();
    expect(catalog.records?.find((r) => r.entity === entity)).toEqual(expected);
  });

  it.each(['currency.list', 'schedule.list', 'schedule.run-list'])('the %s query is the one the server generates', (name) => {
    const expected = generated.queries.find((q) => q.name === name);
    expect(expected, `contracts/ui-metadata.json must have the ${name} query`).toBeDefined();
    expect(catalog.queries.find((q) => q.name === name)).toEqual(expected);
  });

  it('the Currencies and Schedules grids are views over their lists, titled in both languages', () => {
    const views = metadata(call(server, 'GET', '/views')) as ViewDefinition[];
    const currencies = views.find((v) => v.id === 'currency.list');
    const schedules = views.find((v) => v.id === 'schedule.list');
    expect(currencies).toMatchObject({ kind: 'grid', query: 'currency.list', title: { en: 'Currencies', et: 'Valuutad' } });
    expect(schedules).toMatchObject({ kind: 'grid', query: 'schedule.list', title: { en: 'Schedules', et: 'Ajakavad' } });
  });
});

describe('mock: seeded currencies (X60, X61)', () => {
  it('X60: the list has USD and GBP by code with their latest ECB rate, date and source', () => {
    const list = rows(new MockServer(), 'currency.list');

    expect(list.map((r) => r['code'])).toEqual(['GBP', 'USD']);
    for (const row of list) {
      expect(row['id']).toBe(row['code']);
      expect(row['source']).toBe('ECB');
      expect(String(row['rateDate'])).toMatch(/^\d{4}-\d{2}-\d{2}$/);
      expect(compareDecimals(String(row['rate']), '0'), 'a rate is positive').toBe(1);
    }
  });

  it('X61: USD shows its rates newest first, each with its source, and its latest rate matches the list', () => {
    const server = new MockServer();
    const usd = record(server, 'currency', 'USD');
    const listed = rows(server, 'currency.list').find((r) => r['code'] === 'USD')!;

    expect(usd.entity).toBe('currency');
    expect(usd.values['code']).toBe('USD');
    const rates = usd.values['rates'] as { validFrom: string; rate: unknown; source: string | null }[];
    expect(rates.length).toBeGreaterThanOrEqual(2);
    expect([...rates].map((r) => r.validFrom)).toEqual([...rates].map((r) => r.validFrom).sort().reverse());
    expect(rates.every((r) => r.source === 'ECB' || r.source === null)).toBe(true);
    same(usd.values['rate'], String(rates[0]!.rate));
    expect(usd.values['rateDate']).toBe(rates[0]!.validFrom);
    same(listed['rate'], String(rates[0]!.rate));
    expect(usd.version, 'every rate is a version of the currency').toBeGreaterThanOrEqual(1 + rates.length);
  });

  it('a currency the company has not created is 404', () => {
    expect(call(new MockServer(), 'GET', '/records/currency/JPY').status).toBe(404);
  });
});

describe('mock: the seeded ECB schedule (X62, X63)', () => {
  it('X62: the list shows ecb-rates running currency.import-rates at 17:00 Berlin on weekdays, last run Succeeded', () => {
    const row = rows(new MockServer(), 'schedule.list').find((r) => r['code'] === 'ecb-rates');

    expect(row).toMatchObject({
      id: 'ecb-rates',
      name: 'ECB exchange rates',
      commands: 'currency.import-rates',
      cron: '0 17 * * 1-5',
      timeZone: 'Europe/Berlin',
      enabled: true,
      lastOutcome: 'succeeded',
    });
    expect(row?.['lastRunAt']).toBeTruthy();
  });

  it('X63: the record shows its step and its runs newest first, the last one Succeeded', () => {
    const server = new MockServer();
    const schedule = record(server, 'schedule', 'ecb-rates');
    const runs = rows(server, 'schedule.run-list', '?schedule=ecb-rates');

    expect(schedule.values).toMatchObject({ code: 'ecb-rates', enabled: true, lastOutcome: 'succeeded' });
    const steps = schedule.values['steps'] as { command: string; arguments: string }[];
    expect(steps.map((s) => s.command)).toEqual(['currency.import-rates']);
    expect(JSON.parse(steps[0]!.arguments)).toEqual({ source: 'ECB' });
    expect(runs.length).toBeGreaterThanOrEqual(1);
    expect(runs[0]).toMatchObject({ schedule: 'ecb-rates', outcome: 'succeeded' });
    expect(runs.map((r) => String(r['occurrence']))).toEqual(runs.map((r) => String(r['occurrence'])).sort().reverse());
    expect(rows(server, 'schedule.run-list', '?schedule=other')).toEqual([]);
  });
});
