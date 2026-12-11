import { useContext } from 'react';
import type { FieldMeta } from '../contracts/types';
import { useI18n } from '../i18n';
import { RuleProvidersContext } from '../i18n/serverText';
import { formatDecimal, isCanonicalDecimal, trimDecimal } from '../format/decimal';
import { cellText } from '../widgets/Grid';
import type { GridColumn } from '../widgets/types';

// docs/specs/price-rules.md "Web and agents": an order line priced by a bound price rule carries the provider's name in
// `priceRule`; the record and the form's simulated line show "Price rule: {provider title}" under the unit price
// (PR55, PR56). A line without one shows nothing extra.

/**
 * The title of a rule provider in the UI language, or its name when the metadata does not list it. With `slot`, only a
 * provider of that slot counts (docs/specs/reservation-due-date-numbering-rules.md #626: a provider of the same name on
 * another slot is not used); without it, the first provider of that name (the price-rule marker, PR55).
 */
export function useRuleProviderTitle(slot?: string): (name: string) => string {
  const providers = useContext(RuleProvidersContext);
  const { text } = useI18n();
  return (name) => {
    const provider = providers.find((p) => p.name === name && (slot === undefined || p.slot === slot));
    return provider ? text(provider.label) : name;
  };
}

/** "Price rule: {title}" / "Hinnareegel: {title}" for the provider `rule`. */
export function PriceRuleMarker({ rule }: { rule: string }) {
  const { t } = useI18n();
  const title = useRuleProviderTitle()(rule);
  return <span className="line-marker">{t('form.priceRule', { title })}</span>;
}

function UnitPriceCell({ row, column }: { row: Record<string, unknown>; column: GridColumn }) {
  const { locale } = useI18n();
  const rule = typeof row.priceRule === 'string' && row.priceRule !== '' ? row.priceRule : null;
  // A unit price reads as a price: at least two decimals, more only when it has them (20.00, 12.3456), never rounded.
  const raw = row[column.key];
  const exact = typeof raw === 'number' ? String(raw) : typeof raw === 'string' ? raw : '';
  const trimmed = isCanonicalDecimal(exact) ? trimDecimal(exact) : '';
  const shown = trimmed ? formatDecimal(trimmed, locale, Math.max(2, trimmed.includes('.') ? trimmed.length - trimmed.indexOf('.') - 1 : 0)) : cellText(raw, column, locale);
  if (!rule) return <>{shown}</>;
  return (
    <span className="line-priced">
      <span>{shown}</span>
      <PriceRuleMarker rule={rule} />
    </span>
  );
}

/**
 * The columns of a lines grid with the price rule marker under the unit price, when the lines have a `priceRule` member
 * (hidden, so not a column of its own); the columns unchanged otherwise.
 */
export function withPriceRuleMarker(columns: GridColumn[], fields: readonly FieldMeta[]): GridColumn[] {
  if (!fields.some((f) => f.name === 'priceRule')) return columns;
  return columns.map((column) => (column.key === 'unitPrice' && !column.render ? { ...column, render: (row) => <UnitPriceCell row={row} column={column} />, ownClicks: true } : column));
}
