import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { adaptCatalog, parseJsonExact } from '../api/adapt';
import type { CommandMeta } from '../contracts/types';
import { buildPayload, initialValues, ROW_KEY } from './formValues';

// Issues #391 and #360 (item 1), on the REAL generated contracts (contracts/ui-metadata.json). No spec row covers them
// yet; the scenarios, stated here so the PR can quote them:
//
// UL-B1 Given an update form opened without a value for an optional list (Ctrl+K "Change recurring journal", "Change
//       project", "Change contract": nothing prefilled but the record picked). When it is submitted with that list still
//       empty. Then the payload has NO member for the list: it is left out ("keep the stored lines"), the same way an
//       optional nullClears scalar that was empty on opening is left out (buildPayload's own rule, review B1 of #255,
//       FormRenderer.nullClears.test.tsx). Before, the empty grid went out as [] and the server read it as "replace with
//       nothing": journal.update-recurring refused it with journal.no-lines (#391), project.update cleared the budget,
//       resource prices and dimensions without warning (#360).
// UL-B2 Given the same blank form where the person fills in one list. Then that list is sent and the others are still
//       left out.
// UL-B3 Given a form opened WITH lines in the list (a record's Edit, spec services J76/J77, recurring-journal-ui RJ48).
//       When the person removes every line. Then the list IS sent, as []: emptying a list that had lines is a deliberate
//       "replace with nothing" (the server then answers, e.g. journal.no-lines or contract.lines-required). Unchanged, it
//       is sent whole (J77, RJ48).
// UL-B4 A REQUIRED list (contract.create's lines) left empty is still sent as [], so the server names it
//       (contract.lines-required on `lines`, spec slice-4/contracts C2), as a required yes/no is (formValues.test.ts).
//
// `initial` is given here as the values the form was opened with (the prefill); a list that was not given is empty on
// opening. Deliberately not covered: a list prefilled EMPTY from a record (WEB-1's billing plan); the existing #352 test
// (shell/projectEdit.test.tsx, J77) expects it sent as [].

const catalog = adaptCatalog(parseJsonExact(readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8')));

function command(name: string): CommandMeta {
  const found = catalog.commands.find((c) => c.name === name);
  if (!found) throw new Error(`the real metadata has no command ${name}`);
  return found;
}

const ids = { commandId: '00000000-0000-4000-8000-000000000c01' };

/** The five lists project.update takes; each replaces the stored one when given (UpdateProject's doc). */
const projectLists = ['tasks', 'budget', 'billingPlan', 'resourcePrices', 'dimensions'] as const;

describe('UL-B1: an optional list that was empty when the form opened and is still empty is left out (#391, #360)', () => {
  it('the real metadata: these lists are optional lines fields of their update commands (sanity)', () => {
    for (const [name, lists] of [
      ['journal.update-recurring', ['lines']],
      ['contract.update', ['lines']],
      ['project.update', [...projectLists]],
    ] as const) {
      for (const list of lists) {
        const field = command(name).fields.find((f) => f.name === list);
        expect(field, `${name}.${list}`).toMatchObject({ type: 'lines', required: false });
      }
    }
  });

  it('journal.update-recurring opened blank, only the description changed: no lines member (the #391 failure)', () => {
    const update = command('journal.update-recurring');
    const opened = { code: 'RENT' };
    const values = { ...initialValues(update, opened), description: 'Office and parking rent', lines: [] };

    const payload = buildPayload(update, values, ids, opened);

    expect(payload).toMatchObject({ code: 'RENT', description: 'Office and parking rent' });
    expect(Object.hasOwn(payload, 'lines'), `lines: ${JSON.stringify(payload['lines'])} would replace the template's lines with nothing`).toBe(false);
  });

  it('project.update opened blank, only the name changed: none of the five lists is sent', () => {
    const update = command('project.update');
    const opened = { projectCode: 'WEB-1' };
    const values = { ...initialValues(update, opened), name: 'Acme web shop 2026', ...Object.fromEntries(projectLists.map((l) => [l, []])) };

    const payload = buildPayload(update, values, ids, opened);

    expect(payload).toMatchObject({ projectCode: 'WEB-1', name: 'Acme web shop 2026' });
    for (const list of projectLists) {
      expect(Object.hasOwn(payload, list), `${list}: ${JSON.stringify(payload[list])} would replace the project's ${list}`).toBe(false);
    }
  });

  it('contract.update opened blank, only the description changed: no lines member', () => {
    const update = command('contract.update');
    const opened = { code: 'CT-1' };
    const values = { ...initialValues(update, opened), description: 'Hosting, support and backups', lines: [] };

    const payload = buildPayload(update, values, ids, opened);

    expect(payload).toMatchObject({ code: 'CT-1', description: 'Hosting, support and backups' });
    expect(Object.hasOwn(payload, 'lines'), `lines: ${JSON.stringify(payload['lines'])} would replace the contract's lines`).toBe(false);
  });
});

describe('UL-B2: on a blank form the list the person filled in is sent, the others are still left out (#360)', () => {
  it('project.update opened blank with one task typed: tasks is sent, budget, billing plan, prices and dimensions are not', () => {
    const update = command('project.update');
    const opened = { projectCode: 'WEB-1' };
    const values = {
      ...initialValues(update, opened),
      ...Object.fromEntries(projectLists.map((l) => [l, []])),
      tasks: [{ [ROW_KEY]: 'row-1', code: 'TEST', name: 'Testing', billable: true }],
    };

    const payload = buildPayload(update, values, ids, opened);

    expect(payload['tasks']).toEqual([{ code: 'TEST', name: 'Testing', billable: true }]);
    for (const list of ['budget', 'billingPlan', 'resourcePrices', 'dimensions']) {
      expect(Object.hasOwn(payload, list), `${list} was never shown with a line: sending it clears the project's ${list} without warning`).toBe(false);
    }
  });
});

describe('UL-B3: a list that had lines when the form opened (Edit) is sent: emptied as [], unchanged whole (#360, #391)', () => {
  const rentLines = [
    { account: '4100', amount: '500.00' },
    { account: '1020', amount: '-500.00' },
  ];

  it('journal.update-recurring opened with RENT\'s two lines, both removed: lines is sent as []', () => {
    const update = command('journal.update-recurring');
    const opened = { code: 'RENT', description: 'Office rent', lines: rentLines };
    const values = { ...initialValues(update, opened), lines: [] };

    const payload = buildPayload(update, values, ids, opened);

    expect(Object.hasOwn(payload, 'lines'), 'the person removed every line: that is sent, not dropped').toBe(true);
    expect(payload['lines']).toEqual([]);
  });

  it('journal.update-recurring opened with RENT\'s two lines, unchanged: both are sent as they are', () => {
    const update = command('journal.update-recurring');
    const opened = { code: 'RENT', description: 'Office rent', lines: rentLines };
    const values = { ...initialValues(update, opened), lines: rentLines.map((l, i) => ({ [ROW_KEY]: `row-${i}`, ...l })) };

    const payload = buildPayload(update, values, ids, opened);

    const sent = payload['lines'] as Record<string, unknown>[];
    expect(sent.map((l) => [l['account'], l['amount']])).toEqual([
      ['4100', '500.00'],
      ['1020', '-500.00'],
    ]);
  });

  it('project.update opened with one resource price, that line removed: resourcePrices is sent as [] and the tasks whole', () => {
    const update = command('project.update');
    const tasks = [{ code: 'ANALYSIS', name: 'Analysis', billable: true }];
    const opened = { projectCode: 'WEB-1', tasks, resourcePrices: [{ resourceId: '00000000-0000-4000-8000-0000000000a1', unitPrice: '85.00' }] };
    const values = { ...initialValues(update, opened), resourcePrices: [] };

    const payload = buildPayload(update, values, ids, opened);

    expect(Object.hasOwn(payload, 'resourcePrices')).toBe(true);
    expect(payload['resourcePrices']).toEqual([]);
    expect(payload['tasks']).toEqual(tasks);
  });

  it('contract.update opened with CT-1\'s lines, both removed: lines is sent as [] (the server answers contract.lines-required)', () => {
    const update = command('contract.update');
    const opened = {
      code: 'CT-1',
      lines: [
        { description: 'Hosting', quantity: '1', unitPrice: '49.90', productGroup: 'SERVICES', taxCategory: 'STANDARD' },
        { description: 'Support hours', quantity: '5', unitPrice: '60.00', productGroup: 'SERVICES', taxCategory: 'STANDARD' },
      ],
    };
    const values = { ...initialValues(update, opened), lines: [] };

    const payload = buildPayload(update, values, ids, opened);

    expect(Object.hasOwn(payload, 'lines')).toBe(true);
    expect(payload['lines']).toEqual([]);
  });
});

describe('UL-B4: a required list left empty is still sent as [], so the server names it', () => {
  it('contract.create opened blank with no line: lines is sent as [] (contract.lines-required on lines, C2)', () => {
    const create = command('contract.create');
    expect(create.fields.find((f) => f.name === 'lines'), 'sanity: contract.create requires its lines').toMatchObject({ type: 'lines', required: true });
    const opened = {};
    const values = { ...initialValues(create, opened), code: 'CT-9', description: 'Nothing yet', lines: [] };

    const payload = buildPayload(create, values, ids, opened);

    expect(Object.hasOwn(payload, 'lines'), 'leaving a required list out would hide contract.lines-required behind a malformed body').toBe(true);
    expect(payload['lines']).toEqual([]);
  });
});
