import type { FieldMeta } from '../contracts/types';

/**
 * Which cells of a lines grid are columns (#478). A line field the contract marks tertiary (`x-ui.importance`, from
 * `[Importance(FieldImportance.Tertiary)]` on the C# line record, e.g. a sales line's shipment and supply date) is
 * not a column by default, so a line typed by hand keeps a narrow table beside the Simulation panel. It is a column
 * when the grid's "More line fields" toggle is open, when any line has a value or an error in it, or once it has been
 * shown for one of those reasons on this form (`revealed`): a column never vanishes under the cursor when its last
 * value is cleared. A cell the server requires is always a column.
 */
export interface LineColumns {
  /** The cells shown as columns, in contract order. */
  readonly shown: readonly FieldMeta[];
  /** The tertiary cells that are currently not shown. */
  readonly hidden: readonly FieldMeta[];
  /** True when the grid has tertiary cells at all, so it offers the toggle. */
  readonly hasTertiary: boolean;
}

const filled = (value: unknown) => value !== '' && value !== null && value !== undefined && !(Array.isArray(value) && value.length === 0);

/** True for a line cell the toggle may hide: tertiary and not required. */
export const isTertiaryCell = (child: FieldMeta) => child.hints?.importance === 'tertiary' && !(child.required && !child.nullable);

/** What the form paths say after the line's own part, e.g. `shipmentNo` of `lines[0].shipmentNo`: of every line of `linesName`, or of one. */
const inLines = (linesName: string, paths: readonly string[], index?: number): string[] =>
  paths.flatMap((path) => {
    const [, name, line, rest] = /^(.+?)\[(\d+)\]\.(.+)$/.exec(path) ?? [];
    return name === linesName && (index === undefined || Number(line) === index) ? [rest!] : [];
  });

/** Whether one of them is about a cell: about the cell or a part of it, or about the object whose member it is (`lotAttributes` of `lotAttributes.width`). */
const about = (cell: string, inLine: readonly string[]) =>
  inLine.some((path) => path === cell || (path.startsWith(cell) && '.[#'.includes(path[cell.length]!)) || cell.startsWith(`${path}.`));

/**
 * The columns of the lines field `linesName`.
 * @param children The line's fields.
 * @param rows The lines' values.
 * @param errorPaths The form paths that carry errors, e.g. `lines[0].shipmentNo`.
 * @param open Whether the grid's "More line fields" toggle is open.
 * @param revealed Tertiary cells shown before on this form; the cells shown now are added to it.
 */
export function lineColumns(
  linesName: string,
  children: readonly FieldMeta[],
  rows: readonly Record<string, unknown>[],
  errorPaths: readonly string[],
  open: boolean,
  revealed: Set<string>,
): LineColumns {
  const withErrors = inLines(linesName, errorPaths);
  const shown: FieldMeta[] = [];
  const hidden: FieldMeta[] = [];
  let hasTertiary = false;
  for (const child of children) {
    // A hidden cell (`[Hidden]`, e.g. an order line's priceRule, price-rules PR2) is never a column: the server sets it.
    if (child.hints?.hidden) continue;
    if (!isTertiaryCell(child)) {
      shown.push(child);
      continue;
    }
    hasTertiary = true;
    if (rows.some((row) => filled(row[child.name])) || about(child.name, withErrors)) revealed.add(child.name);
    if (open || revealed.has(child.name)) shown.push(child);
    else hidden.push(child);
  }
  return { shown, hidden, hasTertiary };
}

/** How many cells of a line are in view on its card, whatever they hold (spec form-usability decision 15). */
const CARD_CELLS = 5;

/** What the card of one line shows on a phone. */
export interface LineCard {
  /** The cells shown now, in contract order. */
  readonly shown: readonly FieldMeta[];
  /** The cells that its "More line fields" button shows and hides again; the card has no button when there are none. */
  readonly rest: readonly FieldMeta[];
}

/**
 * The card of the line `linesName[index]` (spec form-usability section 7, #950). In view are the first five cells that are not
 * tertiary, those the line must have (`required`), and those with a value or an error; they stay in view (`seen`, one set
 * for each line, to which they are added). The rest is behind the card's button, unless that is a single cell.
 */
export function lineCard(
  linesName: string,
  index: number,
  children: readonly FieldMeta[],
  row: Record<string, unknown>,
  errorPaths: readonly string[],
  required: (child: FieldMeta) => boolean,
  open: boolean,
  seen: Set<string>,
): LineCard {
  const cells = children.filter((child) => !child.hints?.hidden);
  const first = cells.filter((child) => !isTertiaryCell(child)).slice(0, CARD_CELLS);
  const withErrors = inLines(linesName, errorPaths, index);
  for (const cell of cells) if (first.includes(cell) || required(cell) || filled(row[cell.name]) || about(cell.name, withErrors)) seen.add(cell.name);
  const unseen = cells.filter((cell) => !seen.has(cell.name));
  const rest = unseen.length > 1 ? unseen : [];
  return { shown: open ? cells : cells.filter((cell) => !rest.includes(cell)), rest };
}
