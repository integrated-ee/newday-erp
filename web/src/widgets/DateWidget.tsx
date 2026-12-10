import { useRef, useState } from 'react';
import { formatDate, parseDateInput, todayIso } from '../format/date';
import { useI18n } from '../i18n';
import { FieldShell } from './FieldShell';
import { NO_AUTOFILL } from './noAutofill';
import type { DateWidgetProps } from './types';

/** A calendar date typed day first ("5.11.2026", "5.11", "5"), as ISO, or as a shortcut (`t`, `+3`, `+1m`; #222). */
export function DateWidget({ id, label, value, onChange, required, readOnly, errors, onSuggestion, commandLabel, onCommit, onInputValidity, help, today, labelHidden, placeholderDate }: DateWidgetProps) {
  const { locale, t } = useI18n();
  const [editing, setEditing] = useState<string | null>(null);
  const [problem, setProblem] = useState(false);
  const dirty = useRef(false);
  const formatted = value === '' ? '' : formatDate(value, locale);

  /** Parses what was typed (full dates and shortcuts such as `t`, `+3`, `1511`) and shows it as the full date. */
  const resolve = (typed: string) => {
    if (!dirty.current) {
      if (!problem) setEditing(null);
      return;
    }
    dirty.current = false;
    const parsed = parseDateInput(typed, today ?? todayIso());
    if (parsed === null) {
      setProblem(true);
      onInputValidity?.(false);
      return;
    }
    setProblem(false);
    onInputValidity?.(true);
    setEditing(null);
    if (parsed !== value) onChange(parsed);
    onCommit?.();
  };

  return (
    <FieldShell
      id={id}
      label={label}
      labelHidden={labelHidden}
      required={required}
      help={help}
      errors={errors}
      localError={problem ? t('widget.enterDate') : undefined}
      onSuggestion={onSuggestion}
      commandLabel={commandLabel}
    >
      {(aria) => (
        <input
          {...aria}
          className="input input-date"
          type="text"
          {...NO_AUTOFILL}
          placeholder={placeholderDate ? formatDate(placeholderDate, locale) : locale === 'et' ? 'pp.kk.aaaa' : 'yyyy-mm-dd'}
          readOnly={readOnly}
          value={editing ?? formatted}
          onFocus={() => {
            if (editing === null) setEditing(formatted);
          }}
          onChange={(e) => {
            dirty.current = true;
            setEditing(e.target.value);
          }}
          onBlur={(e) => resolve(e.target.value)}
          onKeyDown={(e) => {
            // Enter resolves a shortcut at once (#222); the field keeps focus.
            if (e.key === 'Enter') resolve(e.currentTarget.value);
          }}
        />
      )}
    </FieldShell>
  );
}
