import { readFileSync } from 'node:fs';
import { resolve } from 'node:path';
import { adaptCatalog, parseJsonExact } from '../api/adapt';
import { validateView } from './validateView';

// Web.md "Preview lists" (planning MRP82): a form view lists an event's list member in the simulation panel.

const catalog = adaptCatalog(parseJsonExact(readFileSync(resolve(process.cwd(), '../contracts/ui-metadata.json'), 'utf-8')));
const list = {
  label: { en: 'Proposals', et: 'Ettepanekud' },
  event: 'planning.proposals-saved',
  field: 'proposals',
  columns: [{ field: 'id', label: { en: 'Proposal', et: 'Ettepanek' } }],
};
const form = { id: 'f', version: 1, kind: 'form', title: { en: 'F', et: 'F' }, command: 'planning.save-proposals' };

describe('previewLists', () => {
  it('a form view with a complete preview list is valid', () => {
    expect(validateView({ ...form, previewLists: [list] }, catalog)).toEqual([]);
  });

  it('needs its event, member, label and at least one labelled column', () => {
    const issues = validateView({ ...form, previewLists: [{ columns: [{ field: 'id' }] }, { ...list, columns: [] }] }, catalog).map((i) => i.path);
    expect(issues).toEqual(
      expect.arrayContaining(['previewLists[0].event', 'previewLists[0].field', 'previewLists[0].label', 'previewLists[0].columns[0].label', 'previewLists[1].columns']),
    );
  });

  it('only a form view has preview lists', () => {
    const grid = { id: 'g', version: 1, kind: 'grid', title: { en: 'G', et: 'G' }, query: 'planning.proposal-set-list', previewLists: [list] };
    expect(validateView(grid, catalog).map((i) => i.path)).toContain('previewLists');
  });
});
