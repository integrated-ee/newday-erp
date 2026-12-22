/*
 * Why a request is rejected, or one's own is withdrawn (spec docs/specs/approval-review-card.md, decision 18, RV60 to RV65;
 * #116). The reasons and their words are the contract's, and what a reason needs beside it is the server's to say.
 */
import { useEffect, useId, useRef, useState, type FormEvent } from 'react';
import type { TypedError } from '../contracts/types';
import { useI18n } from '../i18n';
import { ErrorDisplay } from '../widgets';
import { FieldShell } from '../widgets/FieldShell';
import { NO_AUTOFILL } from '../widgets/noAutofill';
import { visibleProblem } from './Effect';
import { fieldOf } from './labels';
import { useCard } from './values';

export interface Rejection {
  reason: string;
  /** As it was typed. */
  note: string;
}

interface RejectQuestionProps {
  own: boolean;
  /** Nothing can be sent now: something is on its way, or nobody knows what became of it. */
  busy: boolean;
  /** Answers what the server refused it with. */
  onSend: (rejection: Rejection) => Promise<readonly TypedError[]>;
  onCancel: () => void;
}

export function RejectQuestion({ own, busy, onSend, onCancel }: RejectQuestionProps) {
  const { t, text } = useI18n();
  const { catalog } = useCard();
  const id = useId();
  const [reason, setReason] = useState('');
  const [note, setNote] = useState('');
  const [unanswered, setUnanswered] = useState(false);
  const [errors, setErrors] = useState<readonly TypedError[]>([]);
  const question = useRef<HTMLFieldSetElement>(null);
  const noteField = useRef<HTMLTextAreaElement>(null);
  const refusal = useRef<HTMLDivElement>(null);
  const noteLabel = fieldOf(catalog, 'approval.reject', 'note')?.label;
  const ofNote = errors.filter((e) => e.field === 'note');
  const others = errors.filter((e) => e.field !== 'note').map(visibleProblem);

  useEffect(() => question.current?.focus(), []);
  useEffect(() => {
    if (errors.length > 0) (errors.some((e) => e.field === 'note') ? noteField : refusal).current?.focus();
  }, [errors]);

  const send = async (event: FormEvent) => {
    event.preventDefault();
    setErrors([]);
    setUnanswered(reason === '');
    if (reason === '') question.current?.querySelector('input')?.focus();
    else setErrors(await onSend({ reason, note }));
  };

  return (
    <form
      className="card-question"
      noValidate
      onSubmit={(event) => void send(event)}
      onKeyDown={(event) => {
        if (event.key === 'Escape' && !busy) onCancel();
      }}
    >
      <fieldset ref={question} tabIndex={-1} role="radiogroup" className="card-reasons" aria-describedby={unanswered ? `${id}-choose` : undefined}>
        <legend className="section-subtitle">{t(own ? 'card.withdrawWhy' : 'card.rejectWhy')}</legend>
        {fieldOf(catalog, 'approval.reject', 'reason')?.options?.map(({ value, label }) => (
          <label key={value} className="card-reason">
            <input
              {...NO_AUTOFILL}
              type="radio"
              name={`${id}-reason`}
              value={value}
              checked={reason === value}
              onChange={() => {
                setReason(value);
                setUnanswered(false);
              }}
            />{' '}
            {text(label)}
          </label>
        ))}
        {unanswered && (
          <p id={`${id}-choose`} className="field-errors">
            {t('card.chooseReason')}
          </p>
        )}
      </fieldset>
      <FieldShell id={`${id}-note`} label={noteLabel ? text(noteLabel) : t('card.note')} errors={ofNote}>
        {(aria) => <textarea {...aria} {...NO_AUTOFILL} ref={noteField} className="input" rows={3} value={note} onChange={(event) => setNote(event.target.value)} />}
      </FieldShell>
      {others.length > 0 && (
        <div ref={refusal} tabIndex={-1} role="alert" className="notice notice-danger">
          <ErrorDisplay variant="inline" errors={others} />
        </div>
      )}
      <div className="button-row">
        <button type="submit" className="button button-primary" disabled={busy}>
          {t(own ? 'card.withdrawRequest' : 'card.rejectRequest')}
        </button>
        <button type="button" className="button" disabled={busy} onClick={onCancel}>
          {t('system.cancel')}
        </button>
      </div>
    </form>
  );
}
