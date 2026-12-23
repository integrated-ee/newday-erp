import * as Dialog from '@radix-ui/react-dialog';
import { ScrollBox } from '../widgets/ScrollBox';
import { useReturnFocus } from '../widgets/useReturnFocus';
import { WarningList } from '../widgets/WarningList';
import { IconArrowLeft, IconX } from '@tabler/icons-react';
import { useContext, useEffect, useRef, useState } from 'react';
import type { ExplainedEntry, ExplainedLine, ExplainTarget, Explanation } from '../contracts/types';
import { formatDate, formatDateTime } from '../format/date';
import { compareDecimals, formatDecimal, isCanonicalDecimal } from '../format/decimal';
import { useI18n } from '../i18n';
import { factLabel, factValue, ServerTextContext } from '../i18n/serverText';
import { ActorName } from './ActorName';
import { formatAmount } from './ExplainableAmount';
import { recordForStreams } from './recordModel';
import type { ExplainPanelProps } from './types';

interface Step {
  target: ExplainTarget;
  title: string;
}

type Load =
  | { status: 'loading' }
  | { status: 'missing' }
  | { status: 'failed' }
  | { status: 'loaded'; explanation: Explanation; more: 'idle' | 'loading' | 'failed' };

const decimalsOf = (value: string) => (value.includes('.') ? value.length - value.indexOf('.') - 1 : 0);
const targetKey = (target: ExplainTarget | null) => (target ? JSON.stringify(target) : '');

/**
 * The explain panel (#119): from a number to the entries behind it, the command that posted each, who
 * issued it (and for whom), when, its evidence, and the source document; a line drills further into
 * the facts modules state about it (E2: VAT category, rate, valid from, base). Read only.
 */
export function ExplainPanel({ target, title, client, companyId, records, commandLabel, onOpenRecord, onClose }: ExplainPanelProps) {
  const { t, locale } = useI18n();
  const [stack, setStack] = useState<Step[]>(target ? [{ target, title }] : []);
  const [load, setLoad] = useState<Load>({ status: 'loading' });
  const opened = useRef(targetKey(target));
  // Closing gives the focus back to the amount that opened the panel (F32).
  const returnFocus = useReturnFocus(target !== null);

  // A new target starts a new explanation (the panel may stay mounted between openings).
  const key = targetKey(target);
  useEffect(() => {
    if (opened.current === key) return;
    opened.current = key;
    setStack(target ? [{ target, title }] : []);
    // eslint-disable-next-line react-hooks/exhaustive-deps -- keyed on the target's value, not its identity
  }, [key]);

  const step = stack[stack.length - 1];
  const stepKey = step ? targetKey(step.target) : '';
  /** Which shown step a response belongs to: a page that answers after a drill or Back is dropped. */
  const shown = useRef(0);
  const subjectRef = useRef<HTMLParagraphElement>(null);
  const moved = useRef(false);
  useEffect(() => {
    if (!step) return;
    const ticket = ++shown.current;
    let live = true;
    setLoad({ status: 'loading' });
    client.explain(step.target, companyId).then(
      (explanation) => {
        if (!live || ticket !== shown.current) return;
        setLoad(explanation ? { status: 'loaded', explanation, more: 'idle' } : { status: 'missing' });
      },
      () => live && ticket === shown.current && setLoad({ status: 'failed' }),
    );
    return () => {
      live = false;
    };
    // eslint-disable-next-line react-hooks/exhaustive-deps -- reload when the shown target changes
  }, [stepKey, stack.length, client, companyId]);

  // After a drill or Back the button that was pressed is gone: keep keyboard focus in the panel, on what it now explains.
  useEffect(() => {
    if (!moved.current) return;
    moved.current = false;
    subjectRef.current?.focus();
  }, [stack.length]);

  const loadMore = () => {
    if (load.status !== 'loaded' || !step) return;
    const current = load.explanation;
    const last = current.entries[current.entries.length - 1];
    if (!last) return;
    const ticket = shown.current;
    setLoad({ ...load, more: 'loading' });
    client.explain(step.target, companyId, { after: last.sequence }).then(
      (next) => {
        if (ticket !== shown.current) return;
        setLoad({
          status: 'loaded',
          more: 'idle',
          explanation: next ? { ...next, entries: [...current.entries, ...next.entries] } : { ...current, truncated: false },
        });
      },
      () => ticket === shown.current && setLoad({ status: 'loaded', explanation: current, more: 'failed' }),
    );
  };

  const back = () => {
    moved.current = true;
    setStack((s) => s.slice(0, -1));
  };

  const drill = (entry: ExplainedEntry, line: ExplainedLine) => {
    moved.current = true;
    setStack((s) => [
      ...s,
      {
        target: { kind: 'line', sequence: entry.sequence, line: line.index },
        title: t('explain.lineTitle', { document: entry.documentNo ?? `#${entry.sequence}`, account: line.account }),
      },
    ]);
  };

  const open = (entity: string, id: string) => {
    onClose();
    onOpenRecord(entity, id);
  };

  const showAmount = step && (step.target.kind === 'balance' || step.target.kind === 'line');
  const subtitleId = 'explain-panel-subject';

  return (
    <Dialog.Root open={target !== null} onOpenChange={(isOpen) => !isOpen && onClose()}>
      <Dialog.Portal>
        <Dialog.Overlay className="overlay" />
        <Dialog.Content className="explain-panel" aria-describedby={subtitleId} onCloseAutoFocus={returnFocus}>
          <div className="explain-panel-header">
            <div>
              <Dialog.Title className="explain-panel-title">{t('explain.title')}</Dialog.Title>
              <p id={subtitleId} ref={subjectRef} tabIndex={-1} className="explain-panel-subject">
                {step?.title}
              </p>
            </div>
            <div className="explain-panel-actions">
              {stack.length > 1 && (
                <button type="button" className="button button-small" onClick={back}>
                  <IconArrowLeft size={14} stroke={1.75} aria-hidden="true" />
                  {t('explain.back')}
                </button>
              )}
              <Dialog.Close className="button button-small button-quiet">
                <IconX size={14} stroke={1.75} aria-hidden="true" />
                {t('explain.close')}
              </Dialog.Close>
            </div>
          </div>

          <div className="explain-panel-body" aria-busy={load.status === 'loading'}>
            {load.status === 'loading' && <p className="muted">{t('app.loading')}</p>}
            {load.status === 'missing' && <p className="notice notice-warning">{t('explain.notFound')}</p>}
            {load.status === 'failed' && (
              <p className="notice notice-danger" role="alert">
                {t('explain.failed')}
              </p>
            )}
            {load.status === 'loaded' && (
              <>
                <dl className="explain-summary">
                  {showAmount && (
                    <div>
                      <dt>{t('explain.amount')}</dt>
                      <dd className="numeric">
                        {step.target.kind === 'line'
                          ? // A line reads as debit or credit, never as a signed number (explain-palette-et E15); a balance keeps its sign.
                            `${t(load.explanation.amount.startsWith('-') ? 'journal.credit' : 'journal.debit')} ${formatAmount(load.explanation.amount.replace(/^-/, ''), locale, 2)}`
                          : formatAmount(load.explanation.amount, locale, 2)}
                        {load.explanation.currency ? ` ${load.explanation.currency}` : ''}
                      </dd>
                    </div>
                  )}
                  <div>
                    <dt>{t('explain.entryCount')}</dt>
                    <dd className="numeric">{load.explanation.entryCount}</dd>
                  </div>
                </dl>
                {load.explanation.entries.length === 0 && <p className="empty">{t('explain.none')}</p>}
                {load.explanation.entries.map((entry) => (
                  <EntryBlock
                    key={entry.sequence}
                    entry={entry}
                    lineTarget={step?.target.kind === 'line'}
                    records={records}
                    commandLabel={commandLabel}
                    onOpen={open}
                    onDrill={drill}
                  />
                ))}
                {load.explanation.truncated && (
                  <div className="form-actions">
                    <button type="button" className="button" disabled={load.more === 'loading'} onClick={loadMore}>
                      {t('explain.more')}
                    </button>
                    {load.more === 'failed' && (
                      <span className="field-error-message" role="alert">
                        {t('explain.failed')}
                      </span>
                    )}
                  </div>
                )}
              </>
            )}
          </div>
        </Dialog.Content>
      </Dialog.Portal>
    </Dialog.Root>
  );
}

function EntryBlock({
  entry,
  lineTarget,
  records,
  commandLabel,
  onOpen,
  onDrill,
}: {
  entry: ExplainedEntry;
  lineTarget: boolean;
  records: ExplainPanelProps['records'];
  commandLabel: (command: string) => string;
  onOpen: (entity: string, id: string) => void;
  onDrill: (entry: ExplainedEntry, line: ExplainedLine) => void;
}) {
  const { t, locale } = useI18n();
  const source = recordForStreams(entry.command.streams, records);
  const currencies = [...new Set(entry.lines.map((l) => l.currency))];
  const currency = currencies.length === 1 ? currencies[0] : undefined;
  const withCurrency = (label: string) => (currency ? `${label} (${currency})` : label);
  const show = (value: string) => (isCanonicalDecimal(value) && compareDecimals(value, '0') !== 0 ? formatAmount(value, locale, 2) : '');
  const command = entry.command;
  const document = entry.documentNo ?? '';

  return (
    <section className="explain-entry" aria-label={`${document || `#${entry.sequence}`} · ${formatDate(entry.postingDate, locale)}`}>
      <dl className="explain-facts">
        <div>
          <dt>{t('explain.date')}</dt>
          <dd className="numeric">{formatDate(entry.postingDate, locale)}</dd>
        </div>
        <div>
          <dt>{t('explain.document')}</dt>
          <dd>
            {source && document ? (
              <a
                href={`/records/${encodeURIComponent(source.entity)}/${encodeURIComponent(source.id)}`}
                onClick={(e) => {
                  e.preventDefault();
                  onOpen(source.entity, source.id);
                }}
              >
                {document}
              </a>
            ) : (
              document
            )}
          </dd>
        </div>
        {entry.description && (
          <div>
            <dt>{t('explain.description')}</dt>
            <dd>{entry.description}</dd>
          </div>
        )}
        <div>
          <dt>{t('explain.command')}</dt>
          <dd>{commandLabel(command.command)}</dd>
        </div>
        <div>
          <dt>{t('explain.by')}</dt>
          <dd>
            <ActorName actor={command.actor} onBehalfOf={command.onBehalfOf} />
          </dd>
        </div>
        <div>
          <dt>{t('explain.committed')}</dt>
          <dd className="numeric">{formatDateTime(command.committedAt, locale)}</dd>
        </div>
        {command.reason && (
          <div>
            <dt>{t('explain.reason')}</dt>
            <dd>{command.reason}</dd>
          </div>
        )}
        {/* What the posting command was accepted despite, as stored with it (spec command-warnings CW96); the text alone. */}
        {(command.warnings ?? []).length > 0 && (
          <div>
            <dt>{t('explain.warnings')}</dt>
            <dd>
              <WarningList warnings={command.warnings ?? []} title={null} variant="inline" commandLabel={commandLabel} />
            </dd>
          </div>
        )}
        {command.sources.length > 0 && (
          <div>
            <dt>{t('explain.evidence')}</dt>
            <dd>
              <ul className="explain-sources">
                {command.sources.map((s) => (
                  <li key={`${s.kind}:${s.id}`}>
                    {s.label ? `${s.label} ` : ''}
                    <span className="muted">
                      {s.kind}: {s.id}
                    </span>
                  </li>
                ))}
              </ul>
            </dd>
          </div>
        )}
      </dl>

      <ScrollBox>
        <table className="grid">
          <caption className="grid-caption">{t('explain.lines')}</caption>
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
            {entry.lines.map((line) => {
              const amountCell = (value: string) => {
                const text = show(value);
                if (!text) return '';
                if (lineTarget) return text;
                return (
                  <button
                    type="button"
                    className="explain-amount"
                    aria-label={t('explain.amountLabel', { label: t('explain.accountLabel', { account: line.account }), amount: text })}
                    onClick={() => onDrill(entry, line)}
                  >
                    {text}
                  </button>
                );
              };
              return (
                <tr key={line.index}>
                  <td>
                    <span className="journal-account">{line.account}</span>
                    {line.accountName && <span className="journal-account-name"> {line.accountName}</span>}
                  </td>
                  <td>{line.description ?? ''}</td>
                  <td data-align="right">
                    {amountCell(line.debit)}
                    {!currency && show(line.debit) ? ` ${line.currency}` : ''}
                  </td>
                  <td data-align="right">
                    {amountCell(line.credit)}
                    {!currency && show(line.credit) ? ` ${line.currency}` : ''}
                  </td>
                </tr>
              );
            })}
          </tbody>
        </table>
      </ScrollBox>

      {lineTarget && entry.lines.map((line) => <FactsTable key={line.index} line={line} />)}
    </section>
  );
}

/**
 * What modules state about a line (E2): label and value in the UI language. Labels and value formats come from the
 * server texts catalogue by the fact's code (explain-palette-et E19); a fact it does not know keeps its own label, and
 * its value reads as a decimal or a date when it looks like one.
 */
function FactsTable({ line }: { line: ExplainedLine }) {
  const { t, locale } = useI18n();
  const catalog = useContext(ServerTextContext);
  if (line.facts.length === 0) return <p className="muted">{t('explain.noFacts')}</p>;
  const value = (fact: ExplainedLine['facts'][number]) => {
    if (catalog?.facts?.[fact.code]) return factValue(fact, catalog, locale);
    const raw = fact.value;
    if (isCanonicalDecimal(raw)) return formatDecimal(raw, locale, decimalsOf(raw) || undefined);
    if (/^\d{4}-\d{2}-\d{2}$/.test(raw)) return formatDate(raw, locale);
    return raw;
  };
  return (
    <ScrollBox>
      <table className="grid explain-fact-table">
        <caption className="grid-caption">{t('explain.facts')}</caption>
        <thead>
          <tr>
            <th scope="col">{t('explain.fact')}</th>
            <th scope="col">{t('explain.value')}</th>
          </tr>
        </thead>
        <tbody>
          {line.facts.map((fact, index) => (
            <tr key={`${fact.code}-${index}`}>
              <td>{factLabel(fact, catalog, locale)}</td>
              <td className="numeric">{value(fact)}</td>
            </tr>
          ))}
        </tbody>
      </table>
    </ScrollBox>
  );
}
