import { formatDecimal, isCanonicalDecimal } from '../format/decimal';
import { useI18n } from '../i18n';
import type { ExplainableAmountProps } from './types';

const decimalsOf = (value: string) => (value.includes('.') ? value.length - value.indexOf('.') - 1 : 0);

/** The amount as display text: padded to `scale`, never rounded. */
export function formatAmount(value: string, locale: 'et' | 'en', scale?: number): string {
  if (!isCanonicalDecimal(value)) return value;
  return formatDecimal(value, locale, scale === undefined ? undefined : Math.max(scale, decimalsOf(value)));
}

/** An amount that can be explained: clicking it opens the explain panel (U5). */
export function ExplainableAmount({ value, label, scale, currency, onExplain, tabIndex }: ExplainableAmountProps) {
  const { t, locale } = useI18n();
  if (value === '') return null;
  const text = formatAmount(value, locale, scale);
  return (
    <button
      type="button"
      className="explain-amount"
      aria-label={t('explain.amountLabel', { label, amount: currency ? `${text} ${currency}` : text })}
      onClick={onExplain}
      {...(tabIndex !== undefined ? { tabIndex } : {})}
    >
      {text}
    </button>
  );
}
