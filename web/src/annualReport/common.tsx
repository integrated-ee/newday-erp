import * as Dialog from '@radix-ui/react-dialog';
import { useEffect, useId, useLayoutEffect, useRef, type ReactNode } from 'react';
import { useNavigate } from 'react-router';
import { AnnualReportRequestError, type AnnualReportPreview, type AnnualReportStatement } from '../api/annualReports';
import { ApiError } from '../api/http';
import type { Locale, SuggestedCommand, TypedError } from '../contracts/types';
import { formatDate } from '../format/date';
import { useI18n } from '../i18n';
import { localizeWarning } from '../i18n/serverText';
import { useSession } from '../shell/session';
import { NO_AUTOFILL } from '../widgets/noAutofill';
import { useReturnFocus } from '../widgets/useReturnFocus';
import { labelIn, periodText } from '../vatReturns/format';

/*
 * What the parts of the Annual report page share (spec docs/specs/annual-report.md section 7, #89): the names of lines,
 * the errors and warnings with their next step, why a read failed, and the dialog that confirms a simulated command.
 */

export const SET_MAPPING = 'annual-report.set-mapping';
export const SET_COMPARATIVES = 'annual-report.set-comparatives';
export const RECORD_FILING = 'annual-report.record-filing';

export type Column = 'current' | 'prior';

/** The lines an amount can be put on, or typed on: every line but the totals and the headings. */
export const takesAmounts = (line: AnnualReportStatement['lines'][number]): boolean => line.kind === 'mapped' || line.kind === 'year-result';

/** The label of each line, by code. */
export function lineLabels(statements: readonly AnnualReportStatement[], locale: Locale): ReadonlyMap<string, string> {
  return new Map(statements.flatMap((s) => s.lines.map((l) => [l.code, labelIn(l.labels, locale, l.code)] as const)));
}

/** A column's heading in a statement: the day of a balance, the period of a change; empty without a column. */
export function columnText(statement: AnnualReportStatement, start: string | null, end: string | null, locale: Locale): string {
  if (end === null) return '';
  return statement.kind === 'balance-at-end' || start === null ? formatDate(end, locale) : periodText(start, end, locale);
}

/**
 * `error` with the report form's codes as a person reads them: the line's and the statement's label, and a check as the two
 * lines it compares (a definition gives a check no name). The words of the other fixed values are in the text catalogue.
 */
function readable(error: TypedError, preview: AnnualReportPreview, locale: Locale): TypedError {
  if (!error.args) return error;
  const args = { ...error.args };
  if (args.line !== undefined) args.line = lineLabels(preview.statements, locale).get(args.line) ?? args.line;
  const statement = preview.statements.find((s) => s.code === args.statement);
  if (statement) args.statement = labelIn(statement.labels, locale, statement.code);
  const check = preview.checks.find((c) => c.code === args.check);
  if (check) {
    const names = lineLabels(preview.statements, locale);
    args.check = `${names.get(check.left) ?? check.left} = ${names.get(check.right) ?? check.right}`;
  }
  return { ...error, args };
}

/** What a message's button does: its words and the action. */
export interface NextAction {
  text: string;
  run: () => void;
}

/**
 * Errors or warnings of the report as a list, each with its next step and, when it suggests something the person can do,
 * a button (AR60). `actionOf` gives the button of what the page itself handles; any other suggested command opens its form.
 */
export function MessageList({
  tone,
  messages,
  preview,
  actionOf,
}: {
  tone: 'danger' | 'warning';
  messages: readonly TypedError[];
  preview: AnnualReportPreview;
  actionOf: (message: TypedError) => NextAction | null;
}) {
  const { t, locale } = useI18n();
  const { catalog, commandLabel, permitted } = useSession();
  const navigate = useNavigate();
  if (messages.length === 0) return null;
  const formOf = (suggestion: SuggestedCommand | null | undefined): NextAction | null =>
    suggestion && (permitted?.(suggestion.command) ?? true)
      ? { text: commandLabel(suggestion.command), run: () => navigate(`/commands/${encodeURIComponent(suggestion.command)}`) }
      : null;
  return (
    <div className={`notice notice-${tone} warning-list`} role={tone === 'danger' ? 'alert' : 'status'}>
      {tone === 'warning' && <p className="warning-list-title">{t('warnings.title')}</p>}
      <ul className="warning-items">
        {messages.map((message, i) => {
          const shown = localizeWarning(readable(message, preview, locale), catalog.messages, locale, { commandLabel });
          const action = actionOf(message) ?? formOf(message.suggestion);
          return (
            <li key={`${message.code}-${i}`} className="warning-item">
              <span>{shown.message}</span>
              {(shown.nextStep !== null || action !== null) && (
                <div className="warning-next annual-report-next">
                  {shown.nextStep !== null && <span>{shown.nextStep}</span>}
                  {action !== null && (
                    <button type="button" className="button button-small" onClick={action.run}>
                      {action.text}
                    </button>
                  )}
                </div>
              )}
            </li>
          );
        })}
      </ul>
    </div>
  );
}

/** Why the report or its mapping could not be shown. */
export type Failure = { kind: 'forbidden' } | { kind: 'refused'; errors: TypedError[] } | { kind: 'failed' };

export function failureOf(error: unknown): Failure {
  if (error instanceof AnnualReportRequestError) return error.status === 403 ? { kind: 'forbidden' } : { kind: 'refused', errors: error.errors };
  if (error instanceof ApiError && error.status === 403) return { kind: 'forbidden' };
  return { kind: 'failed' };
}

/** The tabs a person changes something in. */
export type Work = 'mapping' | 'comparatives';
export type OnUnsaved = (work: Work, unsaved: boolean) => void;

/** Tells the page whether a tab has work that is not saved, so that it asks before that is lost (#988). `onUnsaved` is stable. */
export function useUnsaved(work: Work, unsaved: boolean, onUnsaved: OnUnsaved) {
  useEffect(() => {
    onUnsaved(work, unsaved);
    return () => onUnsaved(work, false);
  }, [work, unsaved, onUnsaved]);
}

/** The person may not read annual reports. */
export function ForbiddenNotice() {
  const { t } = useI18n();
  return (
    <p className="notice notice-warning" role="alert">
      {t('annualReport.noPermission')}
    </p>
  );
}

interface FailureNoticeProps {
  failure: Failure;
  reading: boolean;
  stale?: string;
  staleId?: string;
  onRetry: () => void;
}

/**
 * Why a read failed: the server's reason in the UI language when it gave one (also 503 `read.not-available`), or that it
 * could not be loaded, with *Try again* beside it (#959). `stale` says what is still shown below from before the failure;
 * a control that is off for that reason points to it by `staleId`.
 */
export function FailureNotice({ failure, ...rest }: FailureNoticeProps) {
  // Apart, so that a retry answered with 403 also takes the button's notice away, which moves the focus.
  return failure.kind === 'forbidden' ? <ForbiddenNotice /> : <RetryNotice failure={failure} {...rest} />;
}

function RetryNotice({ failure, reading, stale, staleId, onRetry }: FailureNoticeProps & { failure: Exclude<Failure, { kind: 'forbidden' }> }) {
  const { t, locale } = useI18n();
  const { catalog } = useSession();
  const reasonId = useId();
  const button = useRef<HTMLButtonElement>(null);
  // Once the read succeeds the notice goes, and the focus on its button goes to the tab or the page it was about.
  useLayoutEffect(() => {
    const element = button.current;
    const place = element?.closest<HTMLElement>('[role=tabpanel]') ?? element?.closest('.page')?.querySelector<HTMLElement>('h1');
    return () => {
      if (element !== null && document.activeElement === element) place?.focus();
    };
  }, []);
  return (
    <div className="notice notice-danger annual-report-failure">
      {/* While it reads again the reason makes way, so that the same reason is announced once more. */}
      <div id={reasonId} role="alert">
        {reading ? (
          <p>{t('app.loading')}</p>
        ) : failure.kind === 'failed' ? (
          <p>{t('annualReport.failed')}</p>
        ) : (
          failure.errors.map((error, i) => {
            const shown = localizeWarning(error, catalog.messages, locale);
            return <p key={`${error.code}-${i}`}>{[shown.message, shown.nextStep].filter(Boolean).join(' ')}</p>;
          })
        )}
      </div>
      {stale !== undefined && <p id={staleId}>{stale}</p>}
      {/* Not `disabled`: a button that is loses the focus. */}
      <button ref={button} type="button" className="button button-small" aria-disabled={reading || undefined} aria-describedby={reasonId} onClick={() => !reading && onRetry()}>
        {t('app.retry')}
      </button>
    </div>
  );
}

/** A simulated command waiting for the person's confirmation; `children` say what it will do. */
export function ConfirmDialog({
  open,
  title,
  confirmText,
  confirmDisabled = false,
  busy,
  failed,
  onConfirm,
  onClose,
  children,
}: {
  open: boolean;
  title: string;
  confirmText: string;
  /** Something the dialog asks for is still missing. */
  confirmDisabled?: boolean;
  busy: boolean;
  /** The last attempt got no answer: the same command can be sent again. */
  failed: boolean;
  onConfirm: () => void;
  onClose: () => void;
  children: ReactNode;
}) {
  const { t } = useI18n();
  const returnFocus = useReturnFocus(open);
  return (
    <Dialog.Root open={open} onOpenChange={(next) => !next && !busy && onClose()}>
      <Dialog.Portal>
        <Dialog.Overlay className="overlay" />
        <Dialog.Content className="explain-panel" aria-describedby={undefined} onCloseAutoFocus={returnFocus}>
          <div className="explain-panel-header">
            <Dialog.Title className="explain-panel-title">{title}</Dialog.Title>
          </div>
          <div className="explain-panel-body">
            {children}
            {failed && (
              <p className="notice notice-danger" role="alert">
                {t('form.requestFailed')}
              </p>
            )}
            <div className="button-row">
              <button type="button" className="button button-primary" disabled={busy || confirmDisabled} onClick={onConfirm}>
                {confirmText}
              </button>
              <Dialog.Close className="button" disabled={busy}>
                {t('annualReport.cancel')}
              </Dialog.Close>
            </div>
          </div>
        </Dialog.Content>
      </Dialog.Portal>
    </Dialog.Root>
  );
}

/** A labelled select above the tabs. */
export function SelectField({ label, value, options, onChange }: { label: string; value: string; options: readonly { value: string; text: string }[]; onChange: (value: string) => void }) {
  const id = useId();
  return (
    <div className="field">
      <label className="field-label" htmlFor={id}>
        {label}
      </label>
      <select {...NO_AUTOFILL} id={id} className="input" value={value} onChange={(e) => onChange(e.target.value)}>
        {options.map((o) => (
          <option key={o.value} value={o.value}>
            {o.text}
          </option>
        ))}
      </select>
    </div>
  );
}
