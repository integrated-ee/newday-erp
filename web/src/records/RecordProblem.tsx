import { IconAlertCircle } from '@tabler/icons-react';
import { useContext } from 'react';
import type { FieldMeta, StoredError } from '../contracts/types';
import { useI18n } from '../i18n';
import { localizeStoredError, ServerTextContext } from '../i18n/serverText';
import { CommandInfoContext } from '../widgets/commandInfo';
import { formatFieldValue } from './recordModel';

const isObject = (v: unknown): v is Record<string, unknown> => typeof v === 'object' && v !== null && !Array.isArray(v);
const text = (v: unknown) => (typeof v === 'string' && v !== '' ? v : null);

/** The lists of stored errors among a record member's own fields (`hints.storedErrors`, the C# `[StoredErrors]`). */
const errorLists = (field: FieldMeta) => (field.fields ?? []).filter((child) => child.type === 'lines' && child.hints?.storedErrors);

/**
 * True for a record member that is a refusal kept on the record (#748): a record (`object`) whose fields include a list
 * of stored errors, such as a contract's billing problem. The record shows it as a `RecordProblem`, not as a detail.
 */
export const isProblemField = (field: FieldMeta) => field.type === 'object' && errorLists(field).length > 0;

/** The stored errors of a value as the server sends them (code, field, rule, args, suggested command); others are skipped. */
export function storedErrorsOf(value: unknown): StoredError[] {
  if (!Array.isArray(value)) return [];
  return value.filter(isObject).flatMap((raw) => {
    const code = text(raw.code);
    if (code === null) return [];
    const args = isObject(raw.args)
      ? Object.fromEntries(Object.entries(raw.args).filter((entry): entry is [string, string] => typeof entry[1] === 'string'))
      : null;
    return [{ code, field: text(raw.field), rule: text(raw.rule), args, suggestedCommand: text(raw.suggestedCommand) }];
  });
}

export interface RecordProblemProps {
  /** The member (`isProblemField`). */
  field: FieldMeta;
  /** Its value on the record; nothing is shown for an empty one. */
  value: unknown;
  /** Runs an error's suggested command; offered as a button only for a command the user may run here. */
  onSuggestion?: (command: string) => void;
}

/**
 * A refusal the record keeps (#748; spec contracts C54 and C68: a contract's billing problem), above the details: headed
 * by the member's label, each error's catalogue text and next step in the screen's language, filled from its args by the
 * shared filler (dates in the screen's format), with its code; then the member's other values by their labels (the
 * refused period, the first and latest billing date). Not an alert: the page did not just fail, the record says what
 * is wrong. Nothing when the member is empty.
 */
export function RecordProblem({ field, value, onSuggestion }: RecordProblemProps) {
  const { t, text: label, locale } = useI18n();
  const catalog = useContext(ServerTextContext);
  const info = useContext(CommandInfoContext);
  if (!isObject(value)) return null;
  const errors = errorLists(field).flatMap((list) => storedErrorsOf(value[list.name]));
  const facts = (field.fields ?? []).filter((child) => child.type !== 'lines' && child.type !== 'object' && child.type !== 'id' && !child.hints?.hidden);
  const words = { yes: t('widget.yes'), no: t('widget.no') };
  const commandLabel = (command: string) => info?.label(command) ?? command;
  const heading = label(field.label);

  return (
    <section className="error-summary record-problem" aria-label={heading} data-field={field.name}>
      <h2 className="error-summary-title">
        <IconAlertCircle size={16} stroke={1.75} aria-hidden="true" />
        {heading}
      </h2>
      {errors.length > 0 && (
        <ul className="error-list">
          {errors.map((error, index) => {
            const shown = localizeStoredError(error, catalog, locale, { commandLabel });
            const command = error.suggestedCommand;
            return (
              <li key={`${error.code}-${index}`} className="error-item">
                <span className="error-message">{shown.message}</span>{' '}
                <span className="error-code">
                  <span className="visually-hidden">{t('error.code')}: </span>
                  <code>{error.code}</code>
                </span>
                {shown.nextStep && (
                  <div className="error-next">
                    <span className="error-next-label">{t('error.nextStep')}:</span> <span>{shown.nextStep}</span>{' '}
                    {command && onSuggestion && info?.isAvailable(command) && (
                      <button type="button" className="button button-small" onClick={() => onSuggestion(command)}>
                        {commandLabel(command)}
                      </button>
                    )}
                  </div>
                )}
              </li>
            );
          })}
        </ul>
      )}
      {facts.length > 0 && (
        <dl className="record-fields">
          {facts.map((child) => (
            <div key={child.name} className="record-field">
              <dt>{label(child.label)}</dt>
              <dd>{formatFieldValue(child, value[child.name], locale, words) || <span className="muted">—</span>}</dd>
            </div>
          ))}
        </dl>
      )}
    </section>
  );
}
