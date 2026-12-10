import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { adaptCatalog, parseJsonExact } from '../api/adapt';
import { validateView, type ViewDefinition, type ViewIssue } from './viewDefinition';

// Spec ui-polish U39 and U48: a view is untrusted data, so the new members are validated before a view reaches the
// sidebar or a form. A grid view may name its navigation section and the scope that shows it; a form's field hint may
// scope a picker with lookupFilter, naming only fields the command has. Runs on the REAL generated metadata, so the
// shipped payment view's field paths are the ones checked.

const catalog = adaptCatalog(parseJsonExact(readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8')));

/* eslint-disable @typescript-eslint/no-explicit-any */
type Json = any;

const codes = (issues: ViewIssue[]) => issues.map((i) => `${i.code} @ ${i.path}`);

const setupGrid: ViewDefinition = {
  id: 'customer.list.setup',
  version: 1,
  kind: 'grid',
  title: { en: 'Customers', et: 'Kliendid' },
  query: 'customer.list',
  section: { id: 'setup', title: { en: 'Setup', et: 'Seadistus' } },
  scope: 'setup.admin',
};

const receiveForm: ViewDefinition = {
  id: 'payment.receive',
  version: 1,
  kind: 'form',
  title: { en: 'Record payment', et: 'Registreeri laekumine' },
  command: 'payment.record-received',
  fieldHints: { 'applications[].documentNo': { lookupFilter: { partyId: '$customerId' } } },
};

describe('validateView: navigation section and scope (U48)', () => {
  it('a grid view with a section and a scope is valid', () => {
    expect(validateView(setupGrid, catalog)).toEqual([]);
  });

  it('a section title must be in both languages', () => {
    const view: Json = { ...setupGrid, section: { id: 'setup', title: { en: 'Setup' } } };

    expect(codes(validateView(view, catalog))).toContain('view.invalid-shape @ section.title');
  });

  it('a section needs an id', () => {
    const view: Json = { ...setupGrid, section: { title: { en: 'Setup', et: 'Seadistus' } } };

    expect(codes(validateView(view, catalog))).toContain('view.invalid-shape @ section.id');
  });

  it('only a grid view is in the navigation: a form with a section or a scope is refused', () => {
    const form: Json = { ...receiveForm, section: setupGrid.section, scope: 'setup.admin' };

    expect(codes(validateView(form, catalog))).toEqual(expect.arrayContaining(['view.invalid-shape @ section', 'view.invalid-shape @ scope']));
  });

  it('a scope must be a non-empty text', () => {
    expect(codes(validateView({ ...setupGrid, scope: '' } as Json, catalog))).toContain('view.invalid-shape @ scope');
    expect(codes(validateView({ ...setupGrid, scope: 7 } as Json, catalog))).toContain('view.invalid-shape @ scope');
  });
});

describe('validateView: lookupFilter (U39)', () => {
  it('a lookupFilter on the open-item reference of a line, from a top-level field, is valid without a lookup of its own', () => {
    expect(validateView(receiveForm, catalog)).toEqual([]);
  });

  it('a literal value is valid', () => {
    const view: Json = { ...receiveForm, fieldHints: { 'applications[].documentNo': { lookupFilter: { partyOf: 'PR-1' } } } };

    expect(validateView(view, catalog)).toEqual([]);
  });

  it('a filter name the lookup does not publish is view.unknown-filter at the filter (open-item has partyId and partyOf)', () => {
    const undeclared: Json = { ...receiveForm, fieldHints: { 'applications[].documentNo': { lookupFilter: { status: 'open' } } } };
    const wrongCase: Json = { ...receiveForm, fieldHints: { 'applications[].documentNo': { lookupFilter: { partyID: '$customerId' } } } };

    expect(codes(validateView(undeclared, catalog))).toEqual(['view.unknown-filter @ fieldHints.applications[].documentNo.lookupFilter.status']);
    expect(codes(validateView(wrongCase, catalog))).toEqual(['view.unknown-filter @ fieldHints.applications[].documentNo.lookupFilter.partyID']);
  });

  it('a $field the command does not have is view.unknown-field at the filter', () => {
    const view: Json = { ...receiveForm, fieldHints: { 'applications[].documentNo': { lookupFilter: { partyId: '$vendorId' } } } };

    expect(codes(validateView(view, catalog))).toEqual(['view.unknown-field @ fieldHints.applications[].documentNo.lookupFilter.partyId']);
  });

  it('a lookupFilter on a field without a lookup is view.invalid-shape', () => {
    const view: Json = { ...receiveForm, fieldHints: { reference: { lookupFilter: { partyId: '$customerId' } } } };

    expect(codes(validateView(view, catalog))).toContain('view.invalid-shape @ fieldHints.reference.lookupFilter');
  });

  it('a lookupFilter that is not an object of texts is view.invalid-shape', () => {
    const notObject: Json = { ...receiveForm, fieldHints: { 'applications[].documentNo': { lookupFilter: ['partyId'] } } };
    const notText: Json = { ...receiveForm, fieldHints: { 'applications[].documentNo': { lookupFilter: { partyId: 1 } } } };

    expect(codes(validateView(notObject, catalog))).toContain('view.invalid-shape @ fieldHints.applications[].documentNo.lookupFilter');
    expect(codes(validateView(notText, catalog))).toContain('view.invalid-shape @ fieldHints.applications[].documentNo.lookupFilter.partyId');
  });

  it('a lookupFilter beside the hint\'s own lookup is valid', () => {
    const view: Json = {
      ...receiveForm,
      fieldHints: { reference: { lookup: 'open-item', lookupFilter: { partyId: '$customerId' } } },
    };

    expect(validateView(view, catalog)).toEqual([]);
  });
});
