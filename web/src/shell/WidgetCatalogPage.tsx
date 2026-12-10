import { useState, type ReactNode } from 'react';
import type { JournalLine } from '../contracts/types';
import { useI18n } from '../i18n';
import { WIDGET_CATALOG } from '../views/catalog';
import {
  DateWidget,
  ErrorDisplay,
  FormSection,
  Grid,
  JournalLinesTable,
  LookupWidget,
  MoneyWidget,
  NumberWidget,
  RecordHeader,
  Tag,
  TextWidget,
  type LookupOption,
} from '../widgets';

const lines: JournalLine[] = [
  { account: '1200', accountName: 'Receivables', description: 'SI-1', debit: '434.00', credit: '0.00', currency: 'EUR' },
  { account: '3000', accountName: 'Revenue', description: 'SI-1', debit: '0.00', credit: '350.00', currency: 'EUR' },
  { account: '2410', accountName: 'VAT payable', description: 'SI-1', debit: '0.00', credit: '84.00', currency: 'EUR' },
];

const options: LookupOption[] = [
  { id: 'c-1', label: 'Põhja Puit OÜ', detail: '10293847' },
  { id: 'c-2', label: 'Aknad ja Uksed AS', detail: '11223344' },
];

/** /catalog — every widget of the catalog with sample data, for review and visual checks (#115). */
export function WidgetCatalogPage() {
  const { t } = useI18n();
  const [text, setText] = useState('Põhja Puit OÜ');
  const [quantity, setQuantity] = useState('3');
  const [price, setPrice] = useState('100.00');
  const [date, setDate] = useState('2026-11-05');
  const [lookup, setLookup] = useState<LookupOption | null>(options[0]!);

  const search = (q: string) => Promise.resolve(options.filter((o) => o.label.toLowerCase().includes(q.toLowerCase())));
  const section = (name: keyof typeof WIDGET_CATALOG, body: ReactNode) => (
    <section className="catalog-entry" aria-labelledby={`catalog-${name}`}>
      <h2 id={`catalog-${name}`} className="section-title">
        <code>{name}</code>
      </h2>
      {body}
    </section>
  );

  return (
    <div className="page">
      <h1 className="page-title">{t('catalog.title')}</h1>
      {section(
        'record-header',
        <RecordHeader
          title="Põhja Puit OÜ"
          number="C-0001"
          status={{ label: 'Active', tone: 'success' }}
          facts={[
            { label: 'Registration number', value: '10293847' },
            { label: 'Balance', value: '434.00 EUR' },
          ]}
        />,
      )}
      {section(
        'form-section',
        <FormSection title="Form section" columns={2}>
          {section('text', <TextWidget id="cat-text" label="Name" required value={text} onChange={setText} />)}
          {section('number', <NumberWidget id="cat-number" label="Quantity" value={quantity} onChange={setQuantity} scale={3} />)}
          {section('money', <MoneyWidget id="cat-money" label="Unit price" value={price} onChange={setPrice} currency="EUR" />)}
          {section('date', <DateWidget id="cat-date" label="Posting date" value={date} onChange={setDate} />)}
          {section('lookup', <LookupWidget id="cat-lookup" label="Customer" value={lookup} onChange={setLookup} search={search} />)}
        </FormSection>,
      )}
      {section(
        'grid',
        <Grid
          caption="Customers"
          columns={[
            { key: 'name', label: 'Name', kind: 'text' },
            { key: 'terms', label: 'Payment terms', kind: 'number' },
            { key: 'balance', label: 'Balance', kind: 'money', currency: 'EUR' },
          ]}
          rows={[
            { id: '1', name: 'Põhja Puit OÜ', terms: '14', balance: '434.00' },
            { id: '2', name: 'Aknad ja Uksed AS', terms: '21', balance: '0.00' },
          ]}
          rowKey={(r) => String(r.id)}
        />,
      )}
      {section('journal-lines', <JournalLinesTable caption={t('preview.journalLines')} lines={lines} />)}
      {section(
        'error-display',
        <ErrorDisplay
          errors={[
            {
              code: 'period.closed',
              message: 'The period of 2026-10-15 is closed.',
              field: 'postingDate',
              suggestion: { command: 'period.reopen', reason: 'Reopen the period, or post on 2026-11-01 or later.' },
            },
          ]}
        />,
      )}
      {section(
        'tag',
        <p className="catalog-tags">
          <Tag>Neutral</Tag> <Tag tone="accent">Accent</Tag> <Tag tone="success">Posted</Tag> <Tag tone="warning">Waiting</Tag>{' '}
          <Tag tone="danger">Refused</Tag> <Tag>{t('tag.agent')} · Intake</Tag>
        </p>,
      )}
    </div>
  );
}
