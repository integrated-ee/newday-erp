import { useId, useMemo, useRef, useState } from 'react';
import type { AnnualReportPreview } from '../api/annualReports';
import type { Locale, TypedError } from '../contracts/types';
import { ambiguousDecimal, compareDecimals, formatDecimal, parseDecimalInput } from '../format/decimal';
import { useI18n } from '../i18n';
import { DateField } from '../reports/common';
import { useSession } from '../shell/session';
import { labelIn, money } from '../vatReturns/format';
import { oneId, outcomeOf, spendsIds, useBoundIds } from '../views/commandIds';
import { ApprovalNotice } from '../widgets/ApprovalNotice';
import { ScrollBox } from '../widgets/ScrollBox';
import { NO_AUTOFILL } from '../widgets/noAutofill';
import { lineLabels, MessageList, SET_COMPARATIVES, takesAmounts, useUnsaved, type OnUnsaved } from './common';
import { computeTotals } from './totals';

/*
 * The prior year as it was filed elsewhere (spec docs/specs/annual-report.md AR64): the person types the lines' amounts;
 * the totals and the checks follow at once, computed in the browser from the definition's own formulas, and come again
 * from the server after saving. This is the one place of the page that computes: nothing here is posted or filed.
 */

/** What stands in an amount's field: the text, and the last number it was read as ("" for none). */
interface Entry {
  text: string;
  value: string;
  invalid: boolean;
}

const EMPTY: Entry = { text: '', value: '', invalid: false };

const shown = (value: string, locale: Locale): Entry => ({ text: money(value, locale), value, invalid: false });

/** The same day a year earlier, the usual start of the prior year. */
function yearBefore(date: string): string {
  const [y, m, d] = date.split('-').map(Number) as [number, number, number];
  return new Date(Date.UTC(y - 1, m - 1, d)).toISOString().slice(0, 10);
}

export function ComparativesTab({ preview, onSaved, onUnsaved }: { preview: AnnualReportPreview; onSaved: () => void; onUnsaved: OnUnsaved }) {
  const { t, locale } = useI18n();
  const { client, company, permitted } = useSession();
  const id = useId();
  const mayChange = permitted?.(SET_COMPARATIVES) ?? true;
  const { definition, fiscalYear, priorYear, statements, checks } = preview;

  const [entries, setEntries] = useState<Readonly<Record<string, Entry>>>(() =>
    Object.fromEntries(
      statements.flatMap((s) =>
        s.lines
          .filter((l) => takesAmounts(l) && priorYear.source === 'entered' && l.prior !== null && compareDecimals(l.prior.value, '0') !== 0)
          .map((l) => [l.code, shown(l.prior!.value, locale)]),
      ),
    ),
  );
  const [priorStart, setPriorStart] = useState(priorYear.start ?? yearBefore(fiscalYear.start));
  /** The figures as last saved or sent for approval: other ones are lost when the page is left. An empty one counts as zero. */
  const [kept, setKept] = useState({ entries, priorStart });
  const [refused, setRefused] = useState<readonly TypedError[]>([]);
  const [requestFailed, setRequestFailed] = useState(false);
  const [unanswered, setUnanswered] = useState(false);
  const [saved, setSaved] = useState(false);
  /** The save a policy rule held for a person's approval (#812): its approval id; nothing is saved yet. */
  const [waiting, setWaiting] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  const inputs = useRef(new Map<string, HTMLInputElement>());
  /**
   * The command ids bound to the figures sent (#812, commandIds.ts): saving the same figures again while they wait for
   * approval, or after no answer, sends the same command id; other figures a new one.
   */
  const saveIds = useBoundIds(oneId);

  const names = useMemo(() => lineLabels(statements, locale), [statements, locale]);
  const typed = Object.fromEntries(Object.entries(entries).flatMap(([code, e]) => (e.value === '' ? [] : [[code, e.value]])));
  const totals = computeTotals(statements, checks, typed);

  function type(code: string, text: string) {
    setSaved(false);
    setWaiting(null);
    const parsed = parseDecimalInput(text, locale);
    // Half a number ("-", "9.") is not an amount yet: the totals keep the last one until the text reads as a number.
    setEntries((before) => ({ ...before, [code]: { text, value: parsed ?? before[code]?.value ?? '', invalid: false } }));
  }

  function leave(code: string) {
    setEntries((before) => {
      const entry = before[code];
      if (entry === undefined) return before;
      if (unreadable(entry)) return { ...before, [code]: { ...entry, invalid: true } };
      return { ...before, [code]: entry.value === '' ? EMPTY : shown(entry.value, locale) };
    });
  }

  /** True when the text of a field is not an amount; the text the field shows for its own number always is. */
  const unreadable = (entry: Entry) => parseDecimalInput(entry.text, locale) === null && entry.text !== money(entry.value, locale);

  const amountOf = (from: Readonly<Record<string, Entry>>, code: string) => from[code]?.value || '0';
  const changed = Object.entries(entries).some(([code, entry]) => unreadable(entry) || compareDecimals(amountOf(entries, code), amountOf(kept.entries, code)) !== 0);
  useUnsaved('comparatives', changed || priorStart !== kept.priorStart, onUnsaved);

  /** Why the text of a field is not an amount. */
  function problemOf(entry: Entry): string {
    const ambiguous = ambiguousDecimal(entry.text, locale);
    return ambiguous ? t('widget.ambiguousNumber', { small: formatDecimal(ambiguous.small, locale), large: ambiguous.large }) : t('widget.enterNumber');
  }

  async function save() {
    if (busy) return;
    const lines = statements.flatMap((s) => s.lines.filter(takesAmounts));
    const wrong = lines.filter((l) => unreadable(entries[l.code] ?? EMPTY));
    setSaved(false);
    setWaiting(null);
    setRefused([]);
    setRequestFailed(false);
    setUnanswered(false);
    if (wrong.length > 0 || priorStart === '') {
      setEntries((before) => ({ ...before, ...Object.fromEntries(wrong.map((l) => [l.code, { ...before[l.code]!, invalid: true }])) }));
      if (wrong.length > 0) inputs.current.get(wrong[0]!.code)?.focus();
      return;
    }
    const body = {
      definition,
      fiscalYearStart: fiscalYear.start,
      priorStart,
      amounts: lines.flatMap((l) => {
        const value = entries[l.code]?.value ?? '';
        return value === '' ? [] : [{ line: l.code, amount: value }];
      }),
    };
    const key = JSON.stringify(body);
    // Sent before and held, or never answered: a retry of that command, not simulated again.
    const again = saveIds.isBound(key);
    const payload = { commandId: saveIds.for(key), ...body };
    let sent = again;
    setBusy(true);
    try {
      if (!again) {
        const simulated = await client.simulate(SET_COMPARATIVES, payload, company.id);
        if (simulated.status === 'refused') {
          if (spendsIds(simulated.errors)) saveIds.spend(key);
          setRefused(simulated.errors);
          return;
        }
      }
      saveIds.send(key);
      sent = true;
      const result = await client.execute(SET_COMPARATIVES, payload, company.id);
      saveIds.settle(key, outcomeOf(result), result.approvalId);
      if (result.status === 'pending-approval') {
        // Held for approval (#812): nothing is saved, the figures stay entered. Saving the same figures again sends the
        // same command id, so it asks about the same approval (policy-engine PE30).
        setWaiting(result.approvalId ?? '');
        setKept({ entries, priorStart });
        return;
      }
      if (result.status === 'refused') {
        setRefused(result.errors);
        return;
      }
      setSaved(true);
      setKept({ entries, priorStart });
      onSaved();
    } catch {
      if (sent) setUnanswered(true);
      else setRequestFailed(true);
    } finally {
      setBusy(false);
    }
  }

  return (
    <>
      <MessageList tone="danger" messages={refused} preview={preview} actionOf={() => null} />
      {(requestFailed || unanswered) && (
        <p className="notice notice-danger" role="alert">
          {t(unanswered ? 'form.requestFailed' : 'annualReport.requestFailed')}
        </p>
      )}
      {saved && (
        <p className="notice notice-success" role="status">
          {t('annualReport.comparatives.saved')}
        </p>
      )}
      {waiting !== null && <ApprovalNotice approvalId={waiting || undefined} />}
      {mayChange && <p className="muted">{t('annualReport.comparatives.help')}</p>}
      {mayChange && priorYear.source === 'books' && <p className="notice">{t('annualReport.comparatives.replaces')}</p>}
      <div className="report-parameters">
        {mayChange && (
          <>
            <DateField
              id={`${id}-start`}
              label={t('annualReport.comparatives.priorStart')}
              value={priorStart}
              missing={priorStart === ''}
              onChange={(value) => {
                setSaved(false);
                setWaiting(null);
                setPriorStart(value);
              }}
            />
            <button type="button" className="button button-primary" disabled={busy} onClick={() => void save()}>
              {t('annualReport.comparatives.save')}
            </button>
          </>
        )}
      </div>
      {mayChange && totals.checks.length > 0 && (
        <ul className="annual-report-checks">
          {totals.checks.map((check) => {
            const sides = { left: names.get(check.left) ?? check.left, right: names.get(check.right) ?? check.right };
            return (
              <li key={check.code} className={check.holds ? 'notice' : 'notice notice-warning'}>
                {check.holds ? t('annualReport.comparatives.holds', sides) : t('annualReport.comparatives.fails', { ...sides, difference: money(check.difference.replace(/^-/, ''), locale) })}
              </li>
            );
          })}
        </ul>
      )}
      {statements.map((statement) => {
        const titleId = `${id}-${statement.code}`;
        return (
          <section key={statement.code}>
            <h2 id={titleId} className="section-title">
              {labelIn(statement.labels, locale, statement.code)}
            </h2>
            <ScrollBox>
              <table className="grid report-table annual-report-entry" aria-labelledby={titleId}>
                <thead>
                  <tr>
                    <th scope="col">{t('annualReport.line')}</th>
                    <th scope="col" data-align="right">
                      {t('annualReport.comparatives.amount')}
                    </th>
                  </tr>
                </thead>
                <tbody>
                  {statement.lines.map((line) => {
                    const label = labelIn(line.labels, locale, line.code);
                    if (line.kind === 'heading') {
                      return (
                        <tr key={line.code} data-level="1" data-heading="true">
                          <th scope="row" colSpan={2}>
                            {label}
                          </th>
                        </tr>
                      );
                    }
                    const entry = entries[line.code] ?? EMPTY;
                    const errorId = `${id}-${line.code}-error`;
                    return (
                      <tr key={line.code} data-level={line.kind === 'total' ? '1' : '2'} {...(line.kind === 'total' ? { 'data-total': 'true' } : {})}>
                        <th scope="row">{label}</th>
                        <td data-align="right" className="numeric">
                          {!mayChange ? (
                            line.prior !== null && money(line.prior.value, locale)
                          ) : takesAmounts(line) ? (
                            <>
                              <input
                                {...NO_AUTOFILL}
                                ref={(element) => {
                                  if (element) inputs.current.set(line.code, element);
                                  else inputs.current.delete(line.code);
                                }}
                                className="input input-number"
                                type="text"
                                inputMode="decimal"
                                aria-label={label}
                                aria-invalid={entry.invalid || undefined}
                                aria-describedby={entry.invalid ? errorId : undefined}
                                value={entry.text}
                                onChange={(e) => type(line.code, e.target.value)}
                                onBlur={() => leave(line.code)}
                              />
                              {entry.invalid && (
                                <div id={errorId} className="field-error-message" role="alert">
                                  {problemOf(entry)}
                                </div>
                              )}
                            </>
                          ) : (
                            money(totals.amounts[line.code] ?? '0.00', locale)
                          )}
                        </td>
                      </tr>
                    );
                  })}
                </tbody>
              </table>
            </ScrollBox>
          </section>
        );
      })}
    </>
  );
}
