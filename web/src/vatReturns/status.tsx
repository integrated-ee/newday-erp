import type { TaxPeriodSummary } from '../api/vatReturns';
import { useI18n } from '../i18n';
import { Tag } from '../widgets';

/** What the status of a period shows. */
export interface PeriodStanding {
  status: TaxPeriodSummary['status'];
  overdue: boolean;
  filingPending: boolean;
  lateDocuments: number;
}

/** Where a period stands, as tags: Open (and Overdue), Filed or Amended (and waiting, amendment due). */
export function PeriodStatus({ period }: { period: PeriodStanding }) {
  const { t } = useI18n();
  const tags: { key: string; text: string; tone: 'neutral' | 'warning' | 'danger' | 'success' }[] = [];
  if (period.status === 'open') tags.push({ key: 'open', text: t('vat.status.open'), tone: 'neutral' });
  if (period.status === 'filed') tags.push({ key: 'filed', text: t('vat.status.filed'), tone: 'success' });
  if (period.status === 'amended') tags.push({ key: 'amended', text: t('vat.status.amended'), tone: 'success' });
  if (period.overdue) tags.push({ key: 'overdue', text: t('vat.status.overdue'), tone: 'danger' });
  if (period.filingPending) tags.push({ key: 'waiting', text: t('vat.status.waiting'), tone: 'warning' });
  if (period.status !== 'open' && period.lateDocuments > 0) tags.push({ key: 'late', text: t('vat.status.amendmentDue'), tone: 'warning' });
  return (
    <span className="vat-status">
      {tags.map((tag, i) => (
        <span key={tag.key}>
          {i > 0 ? ' ' : ''}
          <Tag tone={tag.tone}>{tag.text}</Tag>
        </span>
      ))}
    </span>
  );
}
