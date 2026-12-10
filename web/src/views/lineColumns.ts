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

const filled = (value: unknown) => value !== '' && value !== null && value !== undefined;

/** True for a line cell the toggle may hide: tertiary and not required. */
export const isTertiaryCell = (child: FieldMeta) => child.hints?.importance === 'tertiary' && !(child.required && !child.nullable);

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
  const cellPath = new RegExp(`^${linesName.replace(/[.*+?^${}()|[\]\\]/g, '\\$&')}\\[\\d+\\]\\.([^.[#]+)`);
  const withErrors = new Set(errorPaths.flatMap((path) => cellPath.exec(path)?.[1] ?? []));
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
    if (rows.some((row) => filled(row[child.name])) || withErrors.has(child.name)) revealed.add(child.name);
    if (open || revealed.has(child.name)) shown.push(child);
    else hidden.push(child);
  }
  return { shown, hidden, hasTertiary };
}
