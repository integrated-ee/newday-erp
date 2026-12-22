import type { ReactNode } from 'react';
import type { FieldMeta } from '../contracts/types';
import { useI18n, type MessageKey } from '../i18n';
import { cellText } from '../widgets/Grid';
import type { GridColumn } from '../widgets/types';

// docs/specs/manufacturing.md "Reversal difference" and docs/specs/production-web.md (#910): what the units an order's output
// reversals took cost beyond the values those outputs were posted at. It stays in work in progress until the order is closed
// and that is costed, and the amount says so wherever it is shown (the order record, its unit costs, the work-in-progress
// list): "Booked when the order is closed", and between the close and its costing "Not booked yet".

const FIELD = 'reversalDifference';

/** True for a number other than zero, as the server sends amounts. */
function nonZero(value: unknown): boolean {
  return (typeof value === 'string' || typeof value === 'number') && Number(value) !== 0;
}

/** The text under an amount that is not booked; null for a booked one and for zero. */
function unbooked(values: Record<string, unknown>): MessageKey | null {
  if (typeof values.status !== 'string' || !nonZero(values[FIELD])) return null;
  if (values.status !== 'closed') return 'record.bookedAtClose';
  // Just closed: the amount is in work in progress until the order's cost is brought up to date. A later cost can be pending on
  // a closed order too; the amount shown is booked then, and work in progress is 0.00.
  return values.costPending === true && nonZero(values.wip) ? 'record.notBookedYet' : null;
}

function Marked({ className, marker, children }: { className: string; marker: MessageKey; children: ReactNode }) {
  const { t } = useI18n();
  return (
    <span className={className}>
      <span>{children}</span>
      <span className="line-marker">{t(marker)}</span>
    </span>
  );
}

function AmountCell({ row, values, column }: { row: Record<string, unknown>; values: Record<string, unknown>; column: GridColumn }) {
  const { locale } = useI18n();
  const shown = cellText(row[column.key], column, locale);
  const marker = unbooked(values);
  return marker ? (
    <Marked className="line-priced" marker={marker}>
      {shown}
    </Marked>
  ) : (
    <>{shown}</>
  );
}

/** The order record's reversal difference with the marker under it until it is booked; any other value unchanged. */
export function withReversalDifferenceMarker(field: FieldMeta, values: Record<string, unknown>, shown: ReactNode): ReactNode {
  const marker = field.name === FIELD ? unbooked(values) : null;
  return marker ? (
    <Marked className="field-marked" marker={marker}>
      {shown}
    </Marked>
  ) : (
    shown
  );
}

/**
 * The columns of a list with the marker under each reversal difference that is not booked. `valuesOf` gives a row's amount and
 * its order's `status`, `wip` and `costPending` as the server sent them: a shown row has the status's label.
 */
export function withReversalDifferenceMarkers(columns: GridColumn[], valuesOf: (row: Record<string, unknown>) => Record<string, unknown>): GridColumn[] {
  return columns.map((column) => (column.key === FIELD && !column.render ? { ...column, render: (row) => <AmountCell row={row} values={valuesOf(row)} column={column} />, ownClicks: true } : column));
}
