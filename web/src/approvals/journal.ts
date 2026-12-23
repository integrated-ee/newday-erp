/*
 * What a journal entry says besides the accounts, texts and amounts of its lines (spec docs/specs/approval-review-card.md,
 * RVA42; #116). No contract of a command, an event or a record describes an entry, so its members have their labels here. They
 * are the server's members: one that is new there does not compile until it has a label.
 */
import { numberText } from '../api/exactJson';
import type { ContractSchema } from '../contracts/types';
import { formatDate } from '../format/date';
import { useI18n } from '../i18n';
import type { EffectStep } from './compareEffects';
import { numberShown } from './values';

export type Entry = EffectStep['journalEntries'][number];
type Line = Entry['lines'][number];

const DATE: ContractSchema = { format: 'date' };
const MONEY: ContractSchema = { 'x-money': true };

/** What the members of an entry and of its lines are called, and which are dates or money. */
export function useEntrySchema(): ContractSchema {
  const { t, locale } = useI18n();
  const called = (label: string, schema: ContractSchema = {}): ContractSchema => ({ ...schema, 'x-labels': { [locale]: label } });
  const dimensions: Record<keyof NonNullable<Line['dimensions']>, ContractSchema> = {
    global1: called(t('journal.dimension', { n: 1 })),
    global2: called(t('journal.dimension', { n: 2 })),
    global3: called(t('journal.dimension', { n: 3 })),
    global4: called(t('journal.dimension', { n: 4 })),
    dimensionSetId: called(t('journal.dimensionSet')),
  };
  const line: Record<keyof Line, ContractSchema> = {
    account: called(t('journal.account')),
    accountName: called(t('journal.accountName')),
    description: called(t('journal.description')),
    amount: called(t('journal.amount'), MONEY),
    dimensions: called(t('journal.dimensions'), { properties: dimensions }),
    taxDate: called(t('journal.taxDate'), DATE),
    sourceAmount: called(t('journal.sourceAmount'), MONEY),
    sourceCurrency: called(t('journal.sourceCurrency')),
    ledger: called(t('journal.ledger')),
  };
  const entry: Record<keyof Entry, ContractSchema> = {
    postingDate: called(t('journal.postingDate'), DATE),
    documentNo: called(t('journal.documentNo')),
    description: called(t('journal.description')),
    currency: called(t('journal.currency')),
    lines: called(t('explain.lines'), { items: { properties: line } }),
    closing: called(t('journal.closing')),
    kind: called(t('journal.kind')),
  };
  return { properties: entry };
}

/** What a line has besides its account, text and amount, each value by its label; nothing of what is empty. */
export function useLineDetails(): (line: Line) => string[] {
  const { t, locale } = useI18n();
  return ({ dimensions, taxDate, sourceAmount, sourceCurrency, ledger }) => {
    const { global1, global2, global3, global4, dimensionSetId = 0 } = dimensions ?? {};
    const amount = sourceAmount == null ? '' : numberShown(numberText(sourceAmount), MONEY, locale);
    const details: [label: string, value: string | null | undefined][] = [
      ...[global1, global2, global3, global4].map((value, i): [string, typeof value] => [t('journal.dimension', { n: i + 1 }), value]),
      // The set of all the dimensions of the line, 0 when it has none. No read says what is in a set.
      [t('journal.dimensionSet'), numberText(dimensionSetId) === '0' ? '' : numberText(dimensionSetId)],
      [t('journal.taxDate'), taxDate && formatDate(taxDate, locale)],
      [t('journal.sourceAmount'), [amount, sourceCurrency].filter(Boolean).join(' ')],
      [t('journal.ledger'), ledger],
    ];
    return details.flatMap(([label, value]) => (value ? [`${label}: ${value}`] : []));
  };
}
