import type { FieldMeta } from '../contracts/types';
import { lineCard, lineColumns } from './lineColumns';

// Spec docs/specs/form-usability.md section 7, "In view" (#950), written with the implementation: which cells of a line its card
// shows on a phone, and which are behind its button.

const cell = (name: string, hints?: FieldMeta['hints']): FieldMeta => ({ name, type: 'text', required: false, nullable: true, label: { en: name, et: name }, hints });
/** Eight plain cells, a tertiary one after the second, and one that is never shown. */
const CELLS = [cell('a'), cell('b'), cell('t', { importance: 'tertiary' }), cell('c'), cell('h', { hidden: true }), cell('d'), cell('e'), cell('f'), cell('g'), cell('i')];

interface Given {
  errors?: string[];
  required?: string;
  open?: boolean;
  seen?: Set<string>;
  cells?: readonly FieldMeta[];
}

/** The names of the cells shown and of the rest, for the second line. */
function card(row: Record<string, unknown> = {}, { errors = [], required = '', open = false, seen = new Set(), cells = CELLS }: Given = {}) {
  const { shown, rest } = lineCard('lines', 1, cells, row, errors, (child) => required.includes(child.name), open, seen);
  return [shown, rest].map((list) => list.map(({ name }) => name).join(''));
}

it('shows the first five cells that are not tertiary, and has a button for the rest', () => {
  expect(card()).toEqual(['abcde', 'tfgi']);
  expect(card({}, { open: true })).toEqual(['abtcdefgi', 'tfgi']);
});

it('shows every cell that the line must have, or that has a value or a mistake', () => {
  expect(card({}, { required: 'g' })).toEqual(['abcdeg', 'tfi']);
  expect(card({ t: 'SH-1', f: '', g: null })).toEqual(['abtcde', 'fgi']);
  expect(card({}, { errors: ['lines[1].f'] })).toEqual(['abcdef', 'tgi']);
  expect(card({}, { errors: ['lines[1].t.text', 'lines[1].f[0]'] })).toEqual(['abtcdef', 'gi']);
});

it('takes no notice of a mistake in another line, in another list or on the line as a whole', () => {
  expect(card({}, { errors: ['lines[0].f', 'lines[11].g', 'otherLines[1].t', 'lines[1]', 'f'] })).toEqual(['abcde', 'tfgi']);
});

it('finds the cell of a mistake by its whole name, which may have a dot; one in the object itself shows all its cells', () => {
  const cells = [...CELLS.slice(0, 7), cell('o.w'), cell('o.l'), cell('ow')];
  const shown = (...errors: string[]) => card({}, { cells, errors })[0];
  expect(shown()).toBe('abcde');
  expect(shown('lines[1].o.w')).toBe('abcdeo.w');
  expect(shown('lines[1].o')).toBe('abcdeo.wo.l');
  expect(shown('lines[1].ow[2].x')).toBe('abcdeow');
  expect(shown('lines[1].o.x', 'lines[1].w')).toBe('abcde');
});

it('the table finds them the same way, in any line', () => {
  const cells = ['o.w', 'o.l', 'ow'].map((name) => cell(name, { importance: 'tertiary' }));
  const shown = (error: string) => lineColumns('lines', cells, [{}, {}], [error], false, new Set()).shown.map(({ name }) => name);
  expect(shown('lines[1].o.w')).toEqual(['o.w']);
  expect(shown('lines[0].o')).toEqual(['o.w', 'o.l']);
  expect(shown('lines[0].ow#credit')).toEqual(['ow']);
  expect(shown('otherLines[0].ow')).toEqual([]);
});

it('keeps a cell that has been in view', () => {
  const seen = new Set<string>();
  card({ f: 'x' }, { errors: ['lines[1].t'], seen });
  expect(card({ f: '' }, { seen })).toEqual(['abtcdef', 'gi']);
});

it('has no button for a single cell: that one is in view too', () => {
  expect(card({}, { cells: CELLS.slice(0, 7) })).toEqual(['abtcde', '']);
  expect(card({ t: 'x', f: 'x', g: 'x' })).toEqual(['abtcdefgi', '']);
});

it('for any line: what it holds, must have or gets wrong is in view, and nothing is lost', () => {
  const names = CELLS.filter(({ hints }) => !hints?.hidden).map(({ name }) => name);
  // Each cell has a value, a mistake, is required, or none of these: a different one for each digit of `n`.
  for (let n = 0; n < 4 ** names.length; n += 53) {
    const state = new Map(names.map((name, i) => [name, Math.floor(n / 4 ** i) % 4] as const));
    const of = (kind: number) => names.filter((name) => state.get(name) === kind);
    const seen = new Set<string>();
    const [shown, rest] = card(Object.fromEntries(of(1).map((name) => [name, 'x'])), { errors: of(2).map((name) => `lines[1].${name}`), required: of(3).join(''), seen });
    for (const name of names) if (state.get(name) !== 0) expect(shown, `${n}: ${name}`).toContain(name);
    expect([...shown!, ...rest!].sort(), `${n}`).toEqual([...names].sort());
    expect(rest, `${n}`).not.toHaveLength(1);
    // Emptied and put right, the line keeps its cells.
    expect(card({}, { seen })[0], `${n}`).toBe(shown);
  }
});
