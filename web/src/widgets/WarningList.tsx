import { useContext, useEffect, useState, type ReactNode } from 'react';
import type { FieldMeta, LocalizedText, SuggestedCommand, TypedError } from '../contracts/types';
import { useI18n } from '../i18n';
import { localizeWarning, ServerTextContext } from '../i18n/serverText';
import { CommandInfoContext } from './commandInfo';
import { Tag } from './Tag';

/**
 * The warnings of a command result, read or plan (spec command-warnings section 9, #324): what was accepted (or would
 * be) despite them. Shared by every place that shows warnings (the form preview, the landing, the result page, Each,
 * explain; the production web reuses it, decision M10). Each warning has the tag *Warning* (not colour alone), an
 * optional label and ": " (a field's label, a row's number), its text in the UI language from the message catalogue by
 * code (else the `message` as sent), and on its own line the catalogue's next step when the code has one. It never takes
 * the focus and never blocks; an empty list renders nothing.
 */
export interface WarningListProps {
  warnings: readonly TypedError[];
  /** The heading; default *Warnings* / *Hoiatused*. Null for none. */
  title?: string | null;
  /** The words before a warning's text ("VAT number", "E-2"), shown with ": "; none when undefined. */
  label?: (warning: TypedError, index: number) => string | undefined;
  /**
   * `list` (default): a `role="status"` region, mounted empty and filled after mount so screen readers announce it.
   * `inline`: the list alone, for a table cell inside a region of its own.
   */
  variant?: 'list' | 'inline';
  /** Names commands inside texts (`{command:…}`); default the app's command labels. */
  commandLabel?: (command: string) => string;
  /**
   * Runs a warning's suggested command (a record's warnings, production-web.md PW114). When given, a warning whose
   * suggestion the user may run (the app's command info) shows it as a button after the next step; otherwise the next
   * step stays text.
   */
  onSuggestion?: (suggestion: SuggestedCommand) => void;
  /** Where a warning leads, on a line of its own after the next step (a link to the record it is about); nothing when undefined. */
  link?: (warning: TypedError, index: number) => ReactNode;
}

export function WarningList({ warnings, title, label, variant = 'list', commandLabel, onSuggestion, link }: WarningListProps) {
  const { t, locale } = useI18n();
  const catalog = useContext(ServerTextContext);
  const info = useContext(CommandInfoContext);
  // Filled after the region is mounted: a live region mounted with its text is often not announced.
  const [mounted, setMounted] = useState(false);
  useEffect(() => setMounted(true), []);
  if (warnings.length === 0) return null;
  const names = { commandLabel: (command: string) => (commandLabel ?? info?.label)?.(command) ?? command };
  const heading = title === undefined ? t('warnings.title') : title;

  const list = (
    <div className="notice notice-warning warning-list">
      {heading !== null && <p className="warning-list-title">{heading}</p>}
      <ul className="warning-items">
        {warnings.map((warning, index) => {
          const shown = localizeWarning(warning, catalog, locale, names);
          const before = label?.(warning, index);
          const target = link?.(warning, index);
          return (
            <li key={`${warning.code}-${index}`} className="warning-item">
              <Tag tone="warning">{t('warnings.tag')}</Tag>{' '}
              <span className="warning-message">
                {before ? `${before}: ` : ''}
                {shown.message}
              </span>
              {shown.nextStep && <div className="warning-next">{shown.nextStep}</div>}
              {onSuggestion && warning.suggestion && info?.isAvailable(warning.suggestion.command) && (
                <div className="warning-next">
                  <button type="button" className="button button-small" onClick={() => warning.suggestion && onSuggestion(warning.suggestion)}>
                    {names.commandLabel(warning.suggestion.command)}
                  </button>
                </div>
              )}
              {target && <div className="warning-next">{target}</div>}
            </li>
          );
        })}
      </ul>
    </div>
  );

  if (variant === 'inline') return list;
  return (
    <div role="status" className="warning-region">
      {mounted ? list : null}
    </div>
  );
}

/**
 * Warnings as their texts alone, one per line, in the UI language (a history or grid cell: no tag, no label, no next
 * step, decision 14). Empty when there are none.
 */
export function WarningTexts({ warnings, commandLabel }: { warnings: readonly TypedError[]; commandLabel?: (command: string) => string }) {
  const { locale } = useI18n();
  const catalog = useContext(ServerTextContext);
  const info = useContext(CommandInfoContext);
  if (warnings.length === 0) return null;
  const names = { commandLabel: (command: string) => (commandLabel ?? info?.label)?.(command) ?? command };
  return (
    <ul className="warning-texts">
      {warnings.map((warning, index) => (
        <li key={`${warning.code}-${index}`}>{localizeWarning(warning, catalog, locale, names).message}</li>
      ))}
    </ul>
  );
}

/**
 * The label of the field a warning names (decision 14): a top-level field of the command, or a field of its lines
 * (`lines[1].quantity`); undefined when the warning names no field of these.
 */
export function warningFieldLabel(fields: readonly FieldMeta[], path: string | null | undefined): LocalizedText | undefined {
  if (!path) return undefined;
  const parts = path.split(/\[\d+\]\.?|\./).filter((p) => p !== '');
  let level: readonly FieldMeta[] | undefined = fields;
  let found: FieldMeta | undefined;
  for (const part of parts) {
    found = level?.find((f) => f.name === part);
    if (!found) return undefined;
    level = found.fields;
  }
  return found?.label;
}

/** A list of warnings as read from a wire value (a grid row's member): typed errors with a code, anything else dropped. */
export function warningsOf(value: unknown): TypedError[] {
  if (!Array.isArray(value)) return [];
  return value.filter(
    (w): w is TypedError => typeof w === 'object' && w !== null && typeof (w as { code?: unknown }).code === 'string' && typeof (w as { message?: unknown }).message === 'string',
  );
}
