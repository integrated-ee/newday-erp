import type { ReactNode } from 'react';
import type { FieldMeta } from '../contracts/types';
import { useI18n } from '../i18n';
import { cellText } from '../widgets/Grid';
import type { GridColumn } from '../widgets/types';

// docs/specs/manufacturing.md "Reversal difference" and docs/specs/production-web.md (#910): what the units an order's output
// reversals took cost beyond the values those outputs were posted at. It stays in work in progress while the order is open,
// and the amount says so wherever it is shown (the order record, its unit costs, the work-in-progress list): "Booked when the
// order is closed".

const FIELD = 'reversalDifference';

/** True while the amount waits for the close: the order is not closed and the amount is not zero. */
function waitsForClose(values: Record<string, unknown>): boolean {
  const amount = values[FIELD];
  return typeof values.status === 'string' && values.status !== 'closed' && (typeof amount === 'string' || typeof amount === 'number') && Number(amount) !== 0;
}

function Marked({ className, children }: { className: string; children: ReactNode }) {
  const { t } = useI18n();
  return (
    <span className={className}>
      <span>{children}</span>
      <span className="line-marker">{t('record.bookedAtClose')}</span>
    </span>
  );
}

function AmountCell({ row, values, column }: { row: Record<string, unknown>; values: Record<string, unknown>; column: GridColumn }) {
  const { locale } = useI18n();
  const shown = cellText(row[column.key], column, locale);
  return waitsForClose(values) ? <Marked className="line-priced">{shown}</Marked> : <>{shown}</>;
}

/** The order record's reversal difference with the marker under it while it waits for the close; any other value unchanged. */
export function withReversalDifferenceMarker(field: FieldMeta, values: Record<string, unknown>, shown: ReactNode): ReactNode {
  return field.name === FIELD && waitsForClose(values) ? <Marked className="field-marked">{shown}</Marked> : shown;
}

/**
 * The columns of a list with the marker under each reversal difference that waits for the close. `valuesOf` gives a row's
 * amount and its order's status as the server sent them: a shown row has the status's label.
 */
export function withReversalDifferenceMarkers(columns: GridColumn[], valuesOf: (row: Record<string, unknown>) => Record<string, unknown>): GridColumn[] {
  return columns.map((column) => (column.key === FIELD && !column.render ? { ...column, render: (row) => <AmountCell row={row} values={valuesOf(row)} column={column} />, ownClicks: true } : column));
}
