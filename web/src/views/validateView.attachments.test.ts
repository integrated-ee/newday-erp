import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { adaptCatalog, parseJsonExact } from '../api/adapt';
import { validateView, type ViewDefinition, type ViewIssue } from './viewDefinition';

// Spec docs/specs/file-upload.md FU17 (#371): a form view may take source documents with `attachments: true` (the
// shipped purchase.invoice view does). A view is untrusted data: the member must be a boolean and only a form view may
// have it; anything else is refused as view.invalid-shape at `attachments`, like any other malformed member.

const catalog = adaptCatalog(parseJsonExact(readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8')));

/* eslint-disable @typescript-eslint/no-explicit-any */
type Json = any;

const codes = (issues: ViewIssue[]) => issues.map((i) => `${i.code} @ ${i.path}`);

const invoiceForm: ViewDefinition = {
  id: 'purchase.invoice',
  version: 1,
  kind: 'form',
  title: { en: 'New purchase invoice', et: 'Uus ostuarve' },
  command: 'purchase.post-invoice',
  attachments: true,
};

const invoiceList: ViewDefinition = {
  id: 'purchase.invoice-list',
  version: 1,
  kind: 'grid',
  title: { en: 'Purchase invoices', et: 'Ostuarved' },
  query: 'purchase.invoice-list',
};

describe('validateView: attachments on a form view (FU17)', () => {
  it('a form view with attachments true or false is valid', () => {
    expect(validateView(invoiceForm, catalog)).toEqual([]);
    expect(validateView({ ...invoiceForm, attachments: false }, catalog)).toEqual([]);
  });

  it.each([['yes'], [1], [null], [{ en: 'x' }]])('attachments %j is refused', (value) => {
    expect(codes(validateView({ ...invoiceForm, attachments: value } as Json, catalog))).toContain('view.invalid-shape @ attachments');
  });

  it('a grid view with attachments is refused', () => {
    expect(codes(validateView({ ...invoiceList, attachments: true } as Json, catalog))).toContain('view.invalid-shape @ attachments');
  });
});
