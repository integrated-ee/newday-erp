import { addDecimals, compareDecimals, formatDecimal, isCanonicalDecimal } from '../format/decimal';
import { useI18n } from '../i18n';
import { ScrollBox } from './ScrollBox';
import { Tag } from './Tag';
import type { JournalLinesTableProps } from './types';

const amount = (value: string) => (isCanonicalDecimal(value) ? value : '0');
const decimalsOf = (value: string) => (value.includes('.') ? value.length - value.indexOf('.') - 1 : 0);
const UNREADABLE = '—';

/**
 * Journal lines with exact debit and credit totals and a balanced check. The totals only display
 * what the server returned: when an amount cannot be read exactly, or lines mix currencies, no total
 * and no balanced verdict is shown rather than a wrong one.
 */
export function JournalLinesTable({ caption, lines, shown = lines.length, text = (said) => said, details, row }: JournalLinesTableProps) {
  const { locale, t } = useI18n();
  const currencies = [...new Set(lines.map((l) => l.currency))];
  const currency = currencies.length === 1 ? currencies[0] : undefined;
  const readable = lines.every((l) => isCanonicalDecimal(l.debit) && isCanonicalDecimal(l.credit));
  const summable = readable && currencies.length <= 1;
  const debit = addDecimals('0.00', ...lines.map((l) => amount(l.debit)));
  const credit = addDecimals('0.00', ...lines.map((l) => amount(l.credit)));
  const balanced = compareDecimals(debit, credit) === 0;
  const total = (value: string) => (summable ? formatDecimal(value, locale, Math.max(2, decimalsOf(value))) : UNREADABLE);
  const show = (value: string) => {
    if (!isCanonicalDecimal(value)) return UNREADABLE;
    return compareDecimals(value, '0') === 0 ? '' : formatDecimal(value, locale, Math.max(2, decimalsOf(value)));
  };
  const withCurrency = (label: string) => (currency ? `${label} (${currency})` : label);

  return (
    <div className="journal-lines">
      {lines.length > 0 && summable && (
        <div className="journal-lines-status">
          <Tag tone={balanced ? 'success' : 'danger'}>{balanced ? t('journal.balanced') : t('journal.notBalanced')}</Tag>
        </div>
      )}
      <ScrollBox>
        <table className="grid">
          <caption className="grid-caption">{caption}</caption>
          <thead>
            <tr>
              <th scope="col">{t('journal.account')}</th>
              <th scope="col">{t('journal.description')}</th>
              <th scope="col" data-align="right">
                {withCurrency(t('journal.debit'))}
              </th>
              <th scope="col" data-align="right">
                {withCurrency(t('journal.credit'))}
              </th>
            </tr>
          </thead>
          <tbody>
            {lines.slice(0, shown).map((line, index) => (
              <tr key={`${line.account}-${index}`} {...row?.(index)}>
                <td>
                  <span className="journal-account">{line.account}</span>
                  {line.accountName && <span className="journal-account-name"> {text(line.accountName)}</span>}
                </td>
                <td>
                  {line.description && text(line.description)}
                  {details?.(index)}
                </td>
                <td data-align="right">
                  {show(line.debit)}
                  {!currency && compareDecimals(amount(line.debit), '0') !== 0 && ` ${line.currency}`}
                </td>
                <td data-align="right">
                  {show(line.credit)}
                  {!currency && compareDecimals(amount(line.credit), '0') !== 0 && ` ${line.currency}`}
                </td>
              </tr>
            ))}
          </tbody>
          <tfoot>
            <tr>
              <th scope="row" colSpan={2}>
                {t('journal.total')}
              </th>
              <td data-align="right">{total(debit)}</td>
              <td data-align="right">{total(credit)}</td>
            </tr>
          </tfoot>
        </table>
      </ScrollBox>
    </div>
  );
}
