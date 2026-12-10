import type { ReactNode } from 'react';
import type { FieldMeta } from '../contracts/types';
import { useI18n } from '../i18n';
import { cellText } from '../widgets/Grid';
import type { GridColumn } from '../widgets/types';
import { useRuleProviderTitle } from './PriceRuleMarker';

// docs/specs/reservation-due-date-numbering-rules.md Model §4 "Record views" (#626): the record reads carry the name of the
// decision rule provider that decided a value, hidden; the record shows its title as a marker under the value.
// - production-order: a component line's `reservedByRule` under its reserved quantity, "Reserved by rule: {title}" (RDN16);
// - sales-invoice and purchase-invoice: `dueDateRule` under the due date, "Due date rule: {title}" (RDN58).
// The title is the provider's on the rule's slot in the UI metadata (`rules[].providers`), or its name when not listed.

/** The decision rule slot of reservations (manufacturing.reserve-material). */
export const RESERVE_MATERIAL_SLOT = 'manufacturing.reserve-material';
/** The decision rule slot of due dates (finance.due-date). */
export const DUE_DATE_SLOT = 'finance.due-date';

function ruleName(value: unknown): string | null {
  return typeof value === 'string' && value !== '' ? value : null;
}

/** "Reserved by rule: {title}" / "Reserveeris reegel: {title}" for the provider `rule` of manufacturing.reserve-material. */
export function ReservedByRuleMarker({ rule }: { rule: string }) {
  const { t } = useI18n();
  const title = useRuleProviderTitle(RESERVE_MATERIAL_SLOT)(rule);
  return <span className="line-marker">{t('form.reservedByRule', { title })}</span>;
}

/** "Due date rule: {title}" / "Maksetähtaja reegel: {title}" for the provider `rule` of finance.due-date. */
export function DueDateRuleMarker({ rule }: { rule: string }) {
  const { t } = useI18n();
  const title = useRuleProviderTitle(DUE_DATE_SLOT)(rule);
  return <span className="line-marker">{t('form.dueDateRule', { title })}</span>;
}

function ReservedCell({ row, column }: { row: Record<string, unknown>; column: GridColumn }) {
  const { locale } = useI18n();
  const shown = cellText(row[column.key], column, locale);
  const rule = ruleName(row.reservedByRule);
  if (!rule) return <>{shown}</>;
  return (
    <span className="line-priced">
      <span>{shown}</span>
      <ReservedByRuleMarker rule={rule} />
    </span>
  );
}

/**
 * The columns of a lines grid with the reservation marker under the reserved quantity, when the lines have a
 * `reservedByRule` member (hidden, so not a column of its own); a line without one shows its quantity alone.
 */
export function withReservedByRuleMarker(columns: GridColumn[], fields: readonly FieldMeta[]): GridColumn[] {
  if (!fields.some((f) => f.name === 'reservedByRule')) return columns;
  return columns.map((column) => (column.key === 'reserved' && !column.render ? { ...column, render: (row) => <ReservedCell row={row} column={column} />, ownClicks: true } : column));
}

/**
 * A header field's value with the due date marker under it: the record's `dueDate` when the record type has a
 * `dueDateRule` member and it is set; the value unchanged otherwise.
 */
export function withDueDateRuleMarker(field: FieldMeta, fields: readonly FieldMeta[], values: Record<string, unknown>, shown: ReactNode): ReactNode {
  if (field.name !== 'dueDate' || !fields.some((f) => f.name === 'dueDateRule')) return shown;
  const rule = ruleName(values.dueDateRule);
  if (!rule) return shown;
  return (
    <span className="field-marked">
      <span>{shown}</span>
      <DueDateRuleMarker rule={rule} />
    </span>
  );
}
