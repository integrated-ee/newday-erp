import { useEffect, useId, useMemo, useRef, useState } from 'react';
import type { AnnualReportFiscalYear, AnnualReportMapping, AnnualReportMappingAccount, AnnualReportPreview, AnnualReportsClient } from '../api/annualReports';
import type { CommandResult, TypedError } from '../contracts/types';
import { useI18n } from '../i18n';
import { useSession } from '../shell/session';
import { labelIn, money, periodText } from '../vatReturns/format';
import { oneId, outcomeOf, spendsIds, useBoundIds } from '../views/commandIds';
import { ApprovalNotice } from '../widgets/ApprovalNotice';
import { ScrollBox } from '../widgets/ScrollBox';
import { NO_AUTOFILL } from '../widgets/noAutofill';
import { ConfirmDialog, FailureNotice, failureOf, lineLabels, MessageList, SET_MAPPING, takesAmounts, useUnsaved, type Failure, type OnUnsaved } from './common';

/*
 * The mapping of the accounts to the report's lines (spec docs/specs/annual-report.md AR63): every account with its line,
 * where the line comes from and its amounts. A person with the right changes lines; only the changed rows are simulated,
 * the dialog shows the rows the company will have, and the same command is then executed.
 */

/** The mapping of one account being asked for by an error's button; `n` tells two clicks on the same one apart. */
export interface FocusedAccount {
  account: string;
  n: number;
}

interface Row {
  account: string;
  line: string;
}

/** A mapping simulated and waiting for the person's confirmation. */
interface Pending {
  /** The payload without its id: what its command id is bound to (commandIds.ts). */
  key: string;
  payload: { commandId: string; definition: string; rows: { account: string; line: string | null }[] };
  /** The company's rows as the command would save them; null when it saves nothing. */
  saves: Row[] | null;
  failed: boolean;
}

/** The rows of the mapping version a simulated command would save. */
function savedRows(result: CommandResult): Row[] | null {
  const rows = result.events.find((e) => e.type === 'record.saved')?.data.rows;
  if (!Array.isArray(rows)) return null;
  return rows.flatMap((r: unknown) => {
    const row = r as Partial<Row> | null;
    return typeof row?.account === 'string' && typeof row.line === 'string' ? [{ account: row.account, line: row.line }] : [];
  });
}

const INCOME_STATEMENT: readonly AnnualReportMappingAccount['category'][] = ['income', 'expense'];

export function MappingTab({
  client,
  preview,
  booksPrior,
  focus,
  onSaved,
  onUnsaved,
}: {
  client: AnnualReportsClient;
  preview: AnnualReportPreview;
  /** The prior amounts' fiscal year: the books' own, whatever comparatives were entered; null without one. */
  booksPrior: AnnualReportFiscalYear | null;
  focus: FocusedAccount | null;
  onSaved: () => void;
  onUnsaved: OnUnsaved;
}) {
  const { t, locale } = useI18n();
  const { client: commands, company, permitted } = useSession();
  const filterId = useId();
  const staleId = useId();
  const [mapping, setMapping] = useState<AnnualReportMapping | null>(null);
  const [loadFailure, setLoadFailure] = useState<Failure | null>(null);
  const [reading, setReading] = useState(true);
  const [reads, setReads] = useState(0);
  const [changes, setChanges] = useState<Readonly<Record<string, string | null>>>({});
  const [unmappedOnly, setUnmappedOnly] = useState(false);
  const [pending, setPending] = useState<Pending | null>(null);
  const [refused, setRefused] = useState<readonly TypedError[]>([]);
  const [requestFailed, setRequestFailed] = useState(false);
  const [saved, setSaved] = useState(false);
  /** The mapping change a policy rule held for a person's approval (#812): its approval id; nothing is saved yet. */
  const [waiting, setWaiting] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);
  // What is shown may not be the server's (a save was sent, or the mapping could not be read again): a line chosen by it
  // could undo what was saved without saying so. The choices made before stay, but nothing is chosen or saved until the
  // mapping has been read (#959).
  const blocked = reading || loadFailure !== null;
  const blockedBy = loadFailure !== null ? staleId : undefined;
  // What waits for approval is not lost.
  useUnsaved('mapping', !saved && waiting === null && Object.keys(changes).length > 0, onUnsaved);
  // The same changes saved again while they wait for approval (or after no answer) are the same command (#812).
  const mappingIds = useBoundIds(oneId);
  const pickers = useRef(new Map<string, HTMLSelectElement>());
  const mayChange = permitted?.(SET_MAPPING) ?? true;
  const { definition } = preview;
  const { start } = preview.fiscalYear;

  useEffect(() => {
    const abort = new AbortController();
    // What was read before stays, and so do the choices, until the new answer is here (#959).
    setReading(true);
    client.getAnnualReportMapping(definition, start, company.id, abort.signal).then(
      (read) => {
        if (abort.signal.aborted) return;
        setReading(false);
        setLoadFailure(null);
        setMapping(read);
        // A choice the server now has is saved; one it does not have (the save never arrived) stays to be saved again.
        const now = new Map(read.accounts.map((a) => [a.account, a]));
        setChanges((before) =>
          Object.fromEntries(
            Object.entries(before).filter(([account, line]) => {
              const a = now.get(account);
              return a !== undefined && a.companyLine !== line && a.line !== line;
            }),
          ),
        );
      },
      (error: unknown) => {
        if (abort.signal.aborted) return;
        setReading(false);
        setLoadFailure(failureOf(error));
      },
    );
    return () => abort.abort();
  }, [client, company.id, definition, start, reads]);

  // Choices the server does not have after a save (another change came between) are unsaved again.
  const unsavedLeft = saved && !blocked && Object.keys(changes).length > 0;
  useEffect(() => {
    if (unsavedLeft) setSaved(false);
  }, [unsavedLeft]);

  // An error's button leads to its account (AR60): once per click, and the filter must not hide the row.
  const focused = useRef(0);
  useEffect(() => {
    if (focus === null || mapping === null || blocked || focused.current === focus.n) return;
    const picker = pickers.current.get(focus.account);
    if (picker === undefined && unmappedOnly) {
      setUnmappedOnly(false);
      return;
    }
    focused.current = focus.n;
    picker?.focus();
  }, [focus, mapping, blocked, unmappedOnly]);

  const names = useMemo(() => lineLabels(preview.statements, locale), [preview.statements, locale]);
  // An account goes to a line of its category's statement, never to a total (decision 6).
  const linesOf = useMemo(() => {
    const lines = (kind: 'balance-at-end' | 'change-over-year') =>
      preview.statements.filter((s) => s.kind === kind).flatMap((s) => s.lines.filter(takesAmounts).map((l) => ({ code: l.code, text: labelIn(l.labels, locale, l.code) })));
    const balance = lines('balance-at-end');
    const change = lines('change-over-year');
    return (account: AnnualReportMappingAccount) => (INCOME_STATEMENT.includes(account.category) ? change : balance);
  }, [preview.statements, locale]);

  const retry = () => setReads((n) => n + 1);
  if (loadFailure !== null && (mapping === null || loadFailure.kind === 'forbidden')) return <FailureNotice failure={loadFailure} reading={reading} onRetry={retry} />;
  if (mapping === null) return <p className="muted">{t('app.loading')}</p>;

  const nameOf = (line: string | null) => (line === null ? t('annualReport.mapping.noLine') : (names.get(line) ?? line));
  const accounts = unmappedOnly ? mapping.accounts.filter((a) => a.unmappedWithAmount) : mapping.accounts;
  const accountName = new Map(mapping.accounts.map((a) => [a.account, a.name]));
  const changed = mapping.accounts.filter((a) => changes[a.account] !== undefined);

  function choose(account: AnnualReportMappingAccount, line: string | null) {
    setSaved(false);
    setWaiting(null);
    setChanges((before) => {
      const next = { ...before };
      if (line === account.line) delete next[account.account];
      else next[account.account] = line;
      return next;
    });
  }

  async function simulate() {
    if (busy || blocked || changed.length === 0) return;
    const body = { definition, rows: changed.map((a) => ({ account: a.account, line: changes[a.account] ?? null })) };
    const key = JSON.stringify(body);
    const payload = { commandId: mappingIds.for(key), ...body };
    setRefused([]);
    setRequestFailed(false);
    setBusy(true);
    try {
      const result = await commands.simulate(SET_MAPPING, payload, company.id);
      if (result.status === 'refused') {
        if (spendsIds(result.errors)) mappingIds.spend(key);
        setRefused(result.errors);
      } else setPending({ key, payload, saves: savedRows(result), failed: false });
    } catch {
      setRequestFailed(true);
    } finally {
      setBusy(false);
    }
  }

  async function confirm() {
    if (pending === null || busy) return;
    setBusy(true);
    try {
      mappingIds.send(pending.key);
      const result = await commands.execute(SET_MAPPING, pending.payload, company.id);
      mappingIds.settle(pending.key, outcomeOf(result), result.approvalId);
      setPending(null);
      if (result.status === 'refused') {
        setRefused(result.errors);
        return;
      }
      if (result.status === 'pending-approval') {
        // Held for approval (#812): nothing is saved; the changes stay chosen.
        setWaiting(result.approvalId ?? '');
        return;
      }
      setSaved(true);
      setReading(true);
      setReads((n) => n + 1);
      onSaved();
    } catch {
      // No answer: the same command id is sent again, so the change is saved at most once.
      setPending((p) => p && { ...p, failed: true });
    } finally {
      setBusy(false);
    }
  }

  return (
    <>
      {loadFailure !== null && (
        <FailureNotice
          failure={loadFailure}
          reading={reading}
          stale={[t('annualReport.mapping.stale'), !saved && changed.length > 0 ? t('annualReport.mapping.kept') : ''].filter(Boolean).join(' ')}
          staleId={staleId}
          onRetry={retry}
        />
      )}
      <MessageList tone="danger" messages={refused} preview={preview} actionOf={() => null} />
      {requestFailed && (
        <p className="notice notice-danger" role="alert">
          {t('annualReport.requestFailed')}
        </p>
      )}
      {saved && (
        <p className="notice notice-success" role="status">
          {t('annualReport.mapping.saved')}
        </p>
      )}
      {waiting !== null && <ApprovalNotice approvalId={waiting || undefined} />}
      <div className="annual-report-tools">
        <label className="annual-report-tick" htmlFor={filterId}>
          <input {...NO_AUTOFILL} id={filterId} type="checkbox" checked={unmappedOnly} onChange={(e) => setUnmappedOnly(e.target.checked)} /> {t('annualReport.mapping.unmapped')}
        </label>
        {mayChange && (
          <button type="button" className="button button-primary" disabled={busy || blocked || changed.length === 0} aria-describedby={blockedBy} onClick={() => void simulate()}>
            {t('annualReport.mapping.save')}
          </button>
        )}
      </div>
      <ScrollBox>
        <table className="grid annual-report-mapping" aria-label={t('annualReport.tab.mapping')}>
          <thead>
            <tr>
              <th scope="col">{t('annualReport.mapping.account')}</th>
              <th scope="col">{t('annualReport.line')}</th>
              <th scope="col">{t('annualReport.mapping.source')}</th>
              <th scope="col" data-align="right">
                {periodText(preview.fiscalYear.start, preview.fiscalYear.end, locale)}
              </th>
              {booksPrior !== null && (
                <th scope="col" data-align="right">
                  {periodText(booksPrior.start, booksPrior.end, locale)}
                </th>
              )}
            </tr>
          </thead>
          <tbody>
            {accounts.map((a) => {
              const chosen = changes[a.account] !== undefined ? changes[a.account]! : a.line;
              const lines = linesOf(a);
              return (
                <tr key={a.account} data-changed={changes[a.account] !== undefined || undefined}>
                  <th scope="row">{`${a.account} ${a.name}`}</th>
                  <td>
                    {mayChange ? (
                      <select
                        {...NO_AUTOFILL}
                        ref={(element) => {
                          if (element) pickers.current.set(a.account, element);
                          else pickers.current.delete(a.account);
                        }}
                        className="input"
                        disabled={blocked}
                        aria-describedby={blockedBy}
                        aria-label={t('annualReport.mapping.lineOf', { account: a.account })}
                        value={chosen ?? ''}
                        onChange={(e) => choose(a, e.target.value === '' ? null : e.target.value)}
                      >
                        {/* No line removes the company's row; an account on its default or a rule's line has none to remove. */}
                        {(a.source === 'company' || a.source === 'none') && <option value="">{t('annualReport.mapping.noLine')}</option>}
                        {lines.map((l) => (
                          <option key={l.code} value={l.code}>
                            {l.text}
                          </option>
                        ))}
                        {/* The mapping is the latest version's; the report shown may be of an earlier one without this line. */}
                        {chosen !== null && !lines.some((l) => l.code === chosen) && <option value={chosen}>{nameOf(chosen)}</option>}
                      </select>
                    ) : (
                      nameOf(a.line)
                    )}
                  </td>
                  <td>{t(`annualReport.mapping.source.${a.source}`)}</td>
                  <td data-align="right" className="numeric">
                    {a.current !== null ? money(a.current, locale) : ''}
                  </td>
                  {booksPrior !== null && (
                    <td data-align="right" className="numeric">
                      {a.prior !== null ? money(a.prior, locale) : ''}
                    </td>
                  )}
                </tr>
              );
            })}
          </tbody>
        </table>
      </ScrollBox>

      <ConfirmDialog
        open={pending !== null}
        title={t('annualReport.mapping.title')}
        confirmText={t('annualReport.mapping.confirm')}
        busy={busy}
        failed={pending?.failed ?? false}
        onConfirm={() => void confirm()}
        onClose={() => {
          // Left without an answer: the change may be saved, so the mapping and the report are read again.
          if (pending?.failed) {
            setReads((n) => n + 1);
            onSaved();
          }
          setPending(null);
        }}
      >
        <h3 className="section-title">{t('annualReport.mapping.changes')}</h3>
        <ul className="annual-report-changes">
          {pending?.payload.rows.map((row) => (
            <li key={row.account}>{`${row.account} ${accountName.get(row.account) ?? ''}: ${nameOf(mapping.accounts.find((a) => a.account === row.account)?.line ?? null)} → ${nameOf(row.line)}`}</li>
          ))}
        </ul>
        {pending !== null && pending.saves !== null && (
          <>
            <h3 className="section-title">{t('annualReport.mapping.saves')}</h3>
            {pending.saves.length === 0 ? (
              <p>{t('annualReport.mapping.noRows')}</p>
            ) : (
              <ScrollBox label={t('annualReport.mapping.saves')}>
                <table className="grid">
                  <thead>
                    <tr>
                      <th scope="col">{t('annualReport.mapping.account')}</th>
                      <th scope="col">{t('annualReport.line')}</th>
                    </tr>
                  </thead>
                  <tbody>
                    {pending.saves.map((row) => (
                      <tr key={row.account}>
                        <th scope="row">{`${row.account} ${accountName.get(row.account) ?? ''}`.trim()}</th>
                        <td>{nameOf(row.line)}</td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </ScrollBox>
            )}
          </>
        )}
      </ConfirmDialog>
    </>
  );
}
