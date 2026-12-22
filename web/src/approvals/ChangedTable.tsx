/*
 * What changed since the effect was shown (spec docs/specs/approval-review-card.md, "When the effect differs", RV42, RV49,
 * RVA22; #116): a row for each value, by its label, as it was and as it is now, and one for each step, event, record,
 * journal line or warning that was added or is gone.
 */
import { useContext, type ReactNode } from 'react';
import { adaptError, adaptLine } from '../api/adapt';
import type { ContractSchema } from '../contracts/types';
import { formatDate } from '../format/date';
import { useI18n } from '../i18n';
import { localizeWarning, ServerTextContext } from '../i18n/serverText';
import { recordForStreams } from '../records/recordModel';
import type { EffectDifference, EffectStep, Place } from './compareEffects';
import { ChangedRecord, madeBy, stepsRun, visibleProblem, type ShownEffect } from './Effect';
import { textOf, type Contract } from './labels';
import { Empty, InTable, itemOf, MOST, numberShown, Said, useCard, useCut, Value, visible } from './values';

/** An effect that is no longer the one that was shown. */
export interface Changed {
  before: ShownEffect;
  now: ShownEffect;
  changes: readonly EffectDifference[];
}

export function ChangedTable({ changed, commandId }: { changed: Changed; commandId: string }) {
  const { t } = useI18n();
  const rows = useRows(changed, commandId);
  const cut = useCut(rows.length, MOST.rows);
  const cell = ({ show }: Row, side: unknown) => <td>{side === undefined ? <Empty /> : show(side)}</td>;
  return (
    <InTable.Provider value={true}>
      <div className="grid-scroll">
        <table className="grid">
          <caption className="visually-hidden">{t('card.changedTable')}</caption>
          <thead>
            <tr>
              <th scope="col">{t('card.field')}</th>
              <th scope="col">{t('card.before')}</th>
              <th scope="col">{t('card.now')}</th>
            </tr>
          </thead>
          <tbody>
            {rows.slice(0, cut.shown).map((row, i) => (
              <tr key={i} {...cut.item(i)}>
                <th scope="row">
                  <bdi>{visible(row.labels.join(' · '))}</bdi>
                </th>
                {cell(row, row.sides[0])}
                {cell(row, row.sides[1])}
              </tr>
            ))}
          </tbody>
        </table>
      </div>
      {cut.button}
    </InTable.Provider>
  );
}

interface Row {
  labels: readonly string[];
  /** Before and now; undefined where it is missing. */
  sides: readonly [unknown, unknown];
  show: (side: unknown) => ReactNode;
}

type Entry = EffectStep['journalEntries'][number];

/** The contracts describe no journal entry: which of its values are money or dates. */
const LINE: ContractSchema = { properties: { amount: { 'x-money': true }, sourceAmount: { 'x-money': true }, taxDate: { format: 'date' } } };
const ENTRY: ContractSchema = { properties: { postingDate: { format: 'date' }, lines: { items: LINE } } };

function useRows({ before, now, changes }: Changed, commandId: string): Row[] {
  const { t, locale } = useI18n();
  const { contracts, records, company, commandLabel } = useCard();
  const texts = useContext(ServerTextContext);
  const [madeBefore, madeNow] = [madeBy(before.steps), madeBy(now.steps)];
  const made = (key: string) => madeBefore(key) || madeNow(key);
  const several = Math.max(stepsRun(before.steps, commandId).length, stepsRun(now.steps, commandId).length) > 1;
  /** For what no contract describes: only the labels of like-named fields. */
  const product = contracts.record(undefined);

  /** A value inside something a contract describes: `lines[0].unitPrice` is "Line 1 · Unit price". */
  const value = (labels: readonly string[], sides: Row['sides'], place: Place, contract: Contract, whole = contract.schema): Row => {
    const path: string[] = [];
    let [name, schema] = ['', whole];
    for (const part of place) {
      if (typeof part === 'number') {
        const list = path.pop();
        path.push(name === 'lines' || list === undefined ? t('form.line', { n: part + 1 }) : `${list} ${part + 1}`);
        schema = itemOf(schema);
      } else {
        [name, schema] = [part, schema?.properties?.[part]];
        path.push(contracts.label(part, schema, contract, locale));
      }
    }
    return { labels: [...labels, ...path], sides, show: (side) => <Value name={name} value={side} schema={schema} contract={contract} /> };
  };

  const said = (labels: readonly string[], sides: Row['sides']): Row => ({ labels, sides, show: (text) => <Said text={String(text)} /> });

  const problemOf = (steps: readonly EffectStep[], place: Place | null) => {
    const problem = place && adaptError(steps[place[1] as number]!.warnings[place[3] as number]);
    return problem ? localizeWarning(visibleProblem(problem), texts, locale, { commandLabel }).message : undefined;
  };

  const lineText = (line: Record<string, unknown>, currency: string) => {
    const { account, accountName, debit, credit, description } = adaptLine({ currency, ...line });
    const [side, amount] = /[1-9]/.test(credit) ? [t('journal.credit'), credit] : [t('journal.debit'), debit];
    return [[account, accountName].filter(Boolean).join(' '), `${side} ${numberShown(amount, { 'x-money': true }, locale)} ${currency}`, description].filter(Boolean).join(', ');
  };

  const rowOf = ({ was, is, before: old, after: current }: EffectDifference): Row => {
    const [, index, part, at = 0, ...rest] = (is ?? was) as readonly ['steps', number, keyof EffectStep | undefined, number | undefined, ...Place];
    const step = (is ? now : before).steps[index]!;
    const sides = [old, current] as const;
    if (part === undefined) return { labels: [t('history.command')], sides, show: (side) => <Said text={commandLabel((side as EffectStep).command)} /> };

    const command = several || (index === 0 && step.commandId === commandId) ? [commandLabel(step.command)] : [];
    switch (part) {
      case 'events': {
        const event = step.events[at]!;
        const label = contracts.eventLabel(event.type, locale);
        if (rest.length === 0) return { labels: [...command, label], sides, show: (side) => <ChangedRecord of={(side as typeof event).stream} data={(side as typeof event).data} made={made} /> };
        if (rest[0] === 'stream') return { labels: [...command, label], sides, show: (key) => <ChangedRecord of={String(key)} made={made} /> };
        return rest[0] === 'data' && rest.length > 1 ? value(command, sides, rest.slice(1), contracts.event(event.type)) : value([...command, label], sides, rest, product);
      }
      case 'records': {
        const record = step.records[at]!;
        const entity = recordForStreams([record.record], records, company.id)?.entity;
        const label = textOf(records.find((r) => r.entity === entity)?.label, locale) ?? record.record.split('/')[0]!;
        if (rest.length === 0) return { labels: [...command, label], sides, show: (side) => <ChangedRecord of={(side as typeof record).record} data={(side as typeof record).data} made={made} /> };
        if (rest[0] === 'record') return { labels: [...command, label], sides, show: (key) => <ChangedRecord of={String(key)} made={made} /> };
        if (rest[0] === 'version') return said([...command, label, t('history.version')], sides);
        return rest[0] === 'data' && rest.length > 1 ? value(command, sides, rest.slice(1), contracts.record(entity)) : value([...command, label], sides, rest, product);
      }
      case 'journalEntries': {
        const entry = step.journalEntries[at]!;
        const label = [...command, ...(rest.length === 0 || step.journalEntries.length > 1 ? [t('card.entry', { of: formatDate(entry.postingDate, locale) })] : [])];
        if (rest.length === 0) {
          const text = (side: Entry | undefined) => side && [side.documentNo, side.description, ...side.lines.map((line) => lineText(line, side.currency))].filter(Boolean).join('; ');
          return said(label, [text(old as Entry | undefined), text(current as Entry | undefined)]);
        }
        if (rest[0] !== 'lines' || rest.length !== 2) return value(label, sides, rest, product, ENTRY);
        const text = (side: unknown) => side && lineText(side as Record<string, unknown>, entry.currency);
        return said([...label, t('form.line', { n: Number(rest[1]) + 1 })], [text(old), text(current)]);
      }
      case 'numbers':
        return { labels: [...command, t('preview.number')], sides, show: (side) => <Said text={typeof side === 'string' ? side : (side as EffectStep['numbers'][number]).value} /> };
      case 'warnings': {
        const problems = [problemOf(before.steps, was), problemOf(now.steps, is)] as const;
        // One row for the warning, whatever of it changed; the member only when the text does not say it.
        return problems[0] === problems[1] ? value([...command, t('warnings.tag')], sides, rest, product) : said([...command, t('warnings.tag')], problems);
      }
      default:
        return value(command, sides, [part, ...(rest.length > 0 ? [at, ...rest] : [])], product);
    }
  };

  // Rows that read the same are one: the due date is in the event, in the document and in its open item.
  const rows = new Map(changes.map(rowOf).map((row) => [JSON.stringify([row.labels, row.sides]), row]));
  return [...rows.values()];
}
