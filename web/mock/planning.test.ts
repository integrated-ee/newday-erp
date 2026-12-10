import { adaptRecord, adaptResult, parseJsonExact } from '../src/api/adapt.ts';
import type { CommandResult, RecordData } from '../src/contracts/types.ts';
import { compareDecimals } from '../src/format/decimal.ts';
import type { ViewDefinition } from '../src/views/viewDefinition.ts';
import { MockServer, type MockResponse } from './handlers.ts';

// docs/specs/planning.md MRP87 (#492): `npm run dev:mock` serves the four planning entries (36, 37, 38, 90) with MRP51's
// rows and proposals, and a set PLN-1 whose acceptance simulation shows MRP73's three follow-ups, for the e2e test
// (e2e/planning-web.spec.ts) and the screenshot run. The mock is not the planner: it answers with canned data of the
// server's wire shape. These tests read its answers the way the browser does (parseJsonExact and the adapters).
//
// Test-first: the planning mock data arrives with the implementation. Wire names follow erratum PE37 (the set record and
// the list) and the generated metadata of planning.requirements and planning.proposals (P1, P2).

type Row = Record<string, unknown>;

const HEADERS = { authorization: 'Bearer dev:admin@dev', 'x-company-id': 'demo', 'content-type': 'application/json' };

function call(server: MockServer, method: string, url: string, body = ''): MockResponse {
  return server.handle({ method, url, headers: HEADERS, body });
}

function wire(res: MockResponse): unknown {
  return typeof res.body === 'string' ? parseJsonExact(res.body) : parseJsonExact(JSON.stringify(res.body ?? null));
}

/** A query's rows, whether the mock answers with the rows or with a page { rows, nextAfter }. */
function rows(server: MockServer, url: string): Row[] {
  const res = call(server, 'GET', url);
  expect(res.status, `${url} must answer 200`).toBe(200);
  const body = wire(res) as Row[] | { rows: Row[] };
  return Array.isArray(body) ? body : body.rows;
}

function record(server: MockServer, entity: string, id: string): RecordData {
  const res = call(server, 'GET', `/records/${entity}/${encodeURIComponent(id)}`);
  expect(res.status, `${entity}/${id} must exist`).toBe(200);
  return adaptRecord(wire(res));
}

let ids = 0;
const newId = () => `00000000-0000-4000-8000-${String(++ids).padStart(12, '0')}`;

function run(server: MockServer, command: string, body: Row, simulate: boolean): { status: number; result: CommandResult } {
  const commandId = newId();
  const res = call(server, 'POST', `/commands/${command}${simulate ? '/simulate' : ''}`, JSON.stringify({ commandId, ...body }));
  return { status: res.status, result: adaptResult(wire(res), simulate ? 'simulated' : 'committed', commandId) };
}

const same = (actual: unknown, expected: string) =>
  expect(compareDecimals(String(actual), expected), `${String(actual)} must equal ${expected}`).toBe(0);

const text = (value: unknown) => (typeof value === 'object' && value !== null ? String((value as { id?: unknown }).id) : String(value));

const REQUIREMENTS = '/queries/planning.requirements?itemNo=DOOR&locationCode=PLANT';
const PROPOSALS = '/queries/planning.proposals?itemNo=DOOR&locationCode=PLANT';

/** The seeded set PLN-1 as the list shows it. */
function pln1(server: MockServer): Row {
  const list = rows(server, '/queries/planning.proposal-set-list');
  const row = list.find((r) => r.no === 'PLN-1');
  expect(row, `the list must show PLN-1; got ${JSON.stringify(list)}`).toBeDefined();
  return row!;
}

/** The save-proposals body the web's Save proposals sends for the read's rows (PE40's mapping), numbers as JSON numbers. */
function saveBody(proposals: Row[]): Row {
  const first = proposals[0]!;
  return {
    locationCode: first.locationCode,
    asOf: first.asOf,
    scope: { itemNo: ['DOOR'], horizonDays: Number(first.horizonDays) },
    basis: first.basis,
    proposals: proposals.map((p) => {
      // price-rules decision 14 (#549): a purchase proposal is sent without its read (sourcing) price; the save defaults it.
      if (p.kind === 'purchase') {
        return { id: p.id, kind: p.kind, itemNo: p.itemNo, dueDate: p.dueDate, orderDate: p.orderDate, vendorId: p.vendorId, currency: p.currency, quantity: Number(p.quantity) };
      }
      const cuts = Array.isArray(p.cuts) ? (p.cuts as Row[]) : [];
      return {
        id: p.id,
        kind: p.kind,
        itemNo: p.itemNo,
        dueDate: p.dueDate,
        startDate: p.startDate ?? null,
        bomAlternative: p.alternative ?? null,
        ...(p.batches !== null && p.batches !== undefined ? { batches: Number(p.batches) } : { quantity: Number(p.quantity) }),
        ...(cuts.length > 0 ? { cuts: cuts.map((c) => ({ batches: Number(c.batches), lot: c.lot })) } : {}),
      };
    }),
  };
}

describe('MRP87: the four planning entries', () => {
  const server = new MockServer();
  // Metadata as the browser reads it: HttpApiClient parses /views with plain JSON.parse (numbers stay numbers).
  const res = call(server, 'GET', '/views');
  const views = JSON.parse(typeof res.body === 'string' ? res.body : JSON.stringify(res.body ?? null)) as ViewDefinition[];
  const entry = (navOrder: number) => {
    const found = views.filter((v) => v.kind === 'grid' && v.section?.id === 'manufacturing' && v.navOrder === navOrder);
    expect(found, `exactly one manufacturing entry at navOrder ${navOrder}`).toHaveLength(1);
    return found[0]!;
  };

  it('36 Material requirements on planning.requirements, no New, item picker and location filters', () => {
    const v = entry(36);
    expect([v.query, v.title, v.create, v.scope]).toEqual(['planning.requirements', { en: 'Material requirements', et: 'Materjalivajadus' }, false, undefined]);
    expect((v.filters ?? []).map((f) => f.field)).toEqual(expect.arrayContaining(['itemNo', 'locationCode']));
  });

  it('37 Planned orders on planning.proposals, no New', () => {
    const v = entry(37);
    expect([v.query, v.title, v.create, v.scope]).toEqual(['planning.proposals', { en: 'Planned orders', et: 'Planeeritud tellimused' }, false, undefined]);
    expect((v.filters ?? []).map((f) => f.field)).toEqual(expect.arrayContaining(['itemNo', 'locationCode']));
  });

  it('38 Planning proposals on planning.proposal-set-list, no New, no scope', () => {
    const v = entry(38);
    expect([v.query, v.title, v.create, v.scope]).toEqual(['planning.proposal-set-list', { en: 'Planning proposals', et: 'Planeerimise ettepanekud' }, false, undefined]);
  });

  it('90 Planning setup, hidden without planning.setup', () => {
    const v = entry(90);
    expect([v.title, v.scope]).toEqual([{ en: 'Planning setup', et: 'Planeerimise seadistus' }, 'planning.setup']);
    expect(v.query).toBe('planning.item-parameter-list');
  });
});

describe("MRP87: MRP51's rows and proposals", () => {
  it("planning.requirements for DOOR at PLANT answers MRP51's six rows with the header members", () => {
    const server = new MockServer();
    const all = rows(server, REQUIREMENTS);
    const brief = all.map((r) => `${String(r.itemNo)} ${String(r.document)} ${String(r.date)} ${String(r.status)}`);
    expect(brief).toEqual(
      expect.arrayContaining([
        'DOOR SO-1/1 2026-12-14 proposed',
        'BLANK MO-1/1 2026-12-09 proposed',
        'BLANK P-1/1 2026-12-12 proposed',
        'COIL-1000 MO-2/1 2026-12-08 covered',
        'COIL-1000 P-2/1 2026-12-08 covered',
        'COIL-2000 P-3/1 2026-12-11 covered',
      ]),
    );
    expect(all).toHaveLength(6);

    const of = (document: string) => all.find((r) => r.document === document)!;
    const parts = (r: Row) => ['quantity', 'reserved', 'stock', 'incoming', 'proposed', 'uncovered'].map((k) => String(r[k]));
    const expectParts = (document: string, expected: string[]) =>
      parts(of(document)).forEach((actual, i) => same(actual, expected[i]!));
    expectParts('SO-1/1', ['10', '0', '2', '4', '4', '0']);
    expectParts('MO-1/1', ['4', '1', '0', '2', '1', '0']);
    expectParts('P-1/1', ['4', '0', '0', '0', '4', '0']);
    expectParts('MO-2/1', ['6', '6', '0', '0', '0', '0']);
    expectParts('P-2/1', ['6', '0', '6', '0', '0', '0']);
    expectParts('P-3/1', ['6', '0', '6', '0', '0', '0']);

    for (const r of all) {
      expect([r.locationCode, r.asOf, String(r.horizonDays)]).toEqual(['PLANT', '2026-12-07', '90']);
      expect(String(r.basis)).toMatch(/^[0-9a-f]{64}$/);
    }
    expect(new Set(all.map((r) => r.basis)).size, 'one read, one basis').toBe(1);
  });

  it('planning.proposals for DOOR at PLANT answers P-1, P-2 and P-3 with MRP51\'s figures and the read\'s basis', () => {
    const server = new MockServer();
    const all = rows(server, PROPOSALS);
    expect(all.map((p) => p.id)).toEqual(['P-1', 'P-2', 'P-3']);
    const [p1, p2, p3] = all as [Row, Row, Row];

    expect([p1.kind, p1.itemNo, p1.startDate, p1.dueDate]).toEqual(['production', 'DOOR', '2026-12-12', '2026-12-14']);
    same(p1.quantity, '4');

    expect([p2.kind, p2.itemNo, p2.alternative, p2.startDate, p2.dueDate]).toEqual(['production', 'BLANK', 'B', '2026-12-08', '2026-12-09']);
    same(p2.batches, '2');
    same(p2.quantity, '2');
    same(p2.excess, '0');
    same(p2.totalCost, '102.00');
    same(p2.costPerUnit, '51.000000');
    const [k23] = p2.cuts as [Row];
    expect([(p2.cuts as Row[]).length, k23.lot, k23.class, k23.endPiece]).toEqual([1, 'K-23', 'remnant', true]);
    same(k23.batches, '2');
    same(k23.lengthUsed, '6');
    same(k23.lengthLeft, '1');

    expect([p3.kind, p3.itemNo, p3.alternative, p3.startDate, p3.dueDate]).toEqual(['production', 'BLANK', 'A', '2026-12-11', '2026-12-12']);
    same(p3.batches, '2');
    same(p3.quantity, '4');
    same(p3.excess, '1');
    same(p3.totalCost, '198.00');
    same(p3.costPerUnit, '49.500000');
    const [k21] = p3.cuts as [Row];
    expect([(p3.cuts as Row[]).length, k21.lot, k21.class]).toEqual([1, 'K-21', 'opened']);
    same(k21.batches, '2');
    same(k21.lengthLeft, '27');

    const basis = rows(server, REQUIREMENTS)[0]!.basis;
    for (const p of all) expect([p.locationCode, p.asOf, String(p.horizonDays), p.basis]).toEqual(['PLANT', '2026-12-07', '90', basis]);
  });
});

describe('MRP87: the set PLN-1 and its acceptance simulation', () => {
  it('the list shows PLN-1 saved at PLANT from a plan; its record has P-1, P-2, P-3 saved and offers its set id', () => {
    const server = new MockServer();
    const row = pln1(server);
    expect([row.status, row.locationCode, row.origin]).toEqual(['saved', 'PLANT', 'plan']);

    const set = record(server, 'planning-proposal-set', String(row.setId));
    expect([set.entity, set.values.setId, set.values.no, set.values.status, text(set.values.locationCode), set.values.asOf]).toEqual([
      'planning-proposal-set',
      row.setId,
      'PLN-1',
      'saved',
      'PLANT',
      '2026-12-07',
    ]);
    const proposals = set.values.proposals as Row[];
    expect(proposals.map((p) => [p.id, p.status])).toEqual([
      ['P-1', 'saved'],
      ['P-2', 'saved'],
      ['P-3', 'saved'],
    ]);
  });

  it("simulating planning.accept-proposals on PLN-1 shows the root and MRP73's three create-order follow-ups, and changes nothing", () => {
    const server = new MockServer();
    const setId = String(pln1(server).setId);
    const ordersBefore = rows(server, '/queries/production.order-list').map((o) => o.orderNo);

    const { status, result } = run(server, 'planning.accept-proposals', { setId, proposalIds: ['P-1', 'P-2', 'P-3'] }, true);

    expect(status).toBe(200);
    expect(result.status).toBe('simulated');
    const types = result.events.map((e) => e.type);
    expect(types).toContain('planning.proposals-accepted');
    expect(types).toContain('planning.acceptance-recorded');
    const accepted = result.events.find((e) => e.type === 'planning.proposals-accepted')!.data;
    const followUps = accepted.followUps as Row[];
    expect(followUps.map((f) => [f.kind, f.proposalIds])).toEqual([
      ['production', ['P-1']],
      ['production', ['P-2']],
      ['production', ['P-3']],
    ]);
    expect(new Set(followUps.map((f) => f.commandId)).size, 'three distinct follow-up ids').toBe(3);

    const created = result.events.filter((e) => e.type === 'production.order-created');
    expect(created.map((e) => e.data.itemNo)).toEqual(['DOOR', 'BLANK', 'BLANK']);
    const orderNumbers = result.numbers.filter((n) => n.series === 'MO');
    expect(orderNumbers).toHaveLength(3);
    expect(orderNumbers.every((n) => n.preview)).toBe(true);
    expect(new Set(orderNumbers.map((n) => n.number)).size).toBe(3);
    expect(created.map((e) => e.data.orderNo)).toEqual(orderNumbers.map((n) => n.number));

    // Simulate writes nothing: the set is still saved and no order was created.
    expect(record(server, 'planning-proposal-set', setId).values.status).toBe('saved');
    expect(rows(server, '/queries/production.order-list').map((o) => o.orderNo)).toEqual(ordersBefore);
  });

  it('executing the acceptance creates the three draft orders the simulation showed and the set is accepted', () => {
    const server = new MockServer();
    const setId = String(pln1(server).setId);
    const simulated = run(server, 'planning.accept-proposals', { setId, proposalIds: ['P-1', 'P-2', 'P-3'] }, true).result;
    const previews = simulated.numbers.filter((n) => n.series === 'MO').map((n) => n.number);

    const { status, result } = run(server, 'planning.accept-proposals', { setId, proposalIds: ['P-1', 'P-2', 'P-3'] }, false);

    expect(status).toBe(200);
    expect(result.status).toBe('committed');
    const drawn = result.numbers.filter((n) => n.series === 'MO').map((n) => n.number);
    expect(drawn).toEqual(previews);
    // The list's own order (newest first) is not the point: the drafts are taken in the order the acceptance drew them.
    const listed = rows(server, '/queries/production.order-list');
    const drafts = drawn.map((no) => listed.find((o) => o.orderNo === no)).filter((o): o is Row => o !== undefined);
    expect(drafts.map((o) => [o.orderNo, o.itemNo, o.status])).toEqual(drawn.map((no, i) => [no, ['DOOR', 'BLANK', 'BLANK'][i], 'draft']));

    const set = record(server, 'planning-proposal-set', setId);
    expect(set.values.status).toBe('accepted');
    expect((set.values.proposals as Row[]).map((p) => p.status)).toEqual(['accepted', 'accepted', 'accepted']);
    expect((set.values.createdOrders as Row[]).map((o) => o.orderNo)).toEqual(drawn);
  });
});

describe("MRP82 on the mock: saving the read's proposals", () => {
  it('the simulation previews a PLN number and the proposals; execute draws that number and the record is saved', () => {
    const server = new MockServer();
    const body = saveBody(rows(server, PROPOSALS));

    const simulated = run(server, 'planning.save-proposals', body, true);
    expect(simulated.status).toBe(200);
    expect(simulated.result.status).toBe('simulated');
    const preview = simulated.result.numbers.find((n) => n.series === 'PLN');
    expect(preview?.preview).toBe(true);
    expect(preview?.number).toMatch(/^PLN-\d+$/);
    const saved = simulated.result.events.find((e) => e.type === 'planning.proposals-saved')!.data;
    expect((saved.proposals as Row[]).map((p) => p.id)).toEqual(['P-1', 'P-2', 'P-3']);
    expect([saved.basis, saved.locationCode, saved.asOf]).toEqual([body.basis, 'PLANT', '2026-12-07']);
    // price-rules decision 14 / PR39 (#549): no purchase proposal is sent with a unitPrice, and the save marks each
    // purchase proposal's price priceDefaulted true; no other proposal is marked. MRP51's read has production proposals
    // only, so on this data the purchase half has nothing to check (PR38's web half is e2e/price-rules.spec.ts).
    for (const p of body.proposals as Row[]) if (p.kind === 'purchase') expect(p).not.toHaveProperty('unitPrice');
    for (const p of saved.proposals as Row[]) expect(p.priceDefaulted ?? null, String(p.id)).toBe(p.kind === 'purchase' ? true : null);
    const listed = rows(server, '/queries/planning.proposal-set-list').length;

    const executed = run(server, 'planning.save-proposals', body, false);
    expect(executed.result.status).toBe('committed');
    expect(executed.result.numbers.find((n) => n.series === 'PLN')?.number).toBe(preview?.number);
    expect(rows(server, '/queries/planning.proposal-set-list')).toHaveLength(listed + 1);

    // No setId was given, so the set is keyed by the command id (D format).
    const setId = String(executed.result.events.find((e) => e.type === 'planning.proposals-saved')!.data.setId);
    expect(setId).toBe(executed.result.commandId);
    const set = record(server, 'planning-proposal-set', setId);
    expect([set.values.no, set.values.status, set.values.basis]).toEqual([preview?.number, 'saved', body.basis]);
  });
});
