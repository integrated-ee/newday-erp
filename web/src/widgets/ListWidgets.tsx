import { useState } from 'react';
import { formatDate } from '../format/date';
import { useI18n } from '../i18n';
import { DateWidget } from './DateWidget';
import { FieldShell, fieldLabelId } from './FieldShell';
import { NO_AUTOFILL } from './noAutofill';
import type { FieldWidgetProps } from './types';

// The list widgets of docs/specs/production-web.md mechanism 1 (#517): a group of check boxes for an enum list and a date
// list that adds each picked day as a removable chip. A text list is the text widget (values separated by commas,
// spaces or line breaks; the serializer splits them).

export interface CheckboxGroupWidgetProps extends FieldWidgetProps {
  /** The options in contract order, labels already localized. */
  options: readonly { value: string; label: string }[];
  /** The ticked values. */
  value: readonly string[];
  onChange: (value: string[]) => void;
}

/** An enum list: one check box per option; the ticked values are sent in option order. */
export function CheckboxGroupWidget({ id, label, required, labelHidden, help, errors, onSuggestion, commandLabel, options, value, onChange, onCommit, readOnly }: CheckboxGroupWidgetProps) {
  const ticked = new Set(value);
  return (
    <FieldShell id={id} label={label} required={required} labelHidden={labelHidden} help={help} errors={errors} onSuggestion={onSuggestion} commandLabel={commandLabel}>
      {(aria) => (
        <div role="group" aria-label={aria['aria-label']} aria-labelledby={aria['aria-label'] ? undefined : fieldLabelId(id)} aria-describedby={aria['aria-describedby']} aria-invalid={aria['aria-invalid']} className="checkbox-group" id={aria.id}>
          {options.map((option) => (
            <label key={option.value} className="checkbox-option">
              <input
                {...NO_AUTOFILL}
                type="checkbox"
                checked={ticked.has(option.value)}
                disabled={readOnly}
                onChange={(event) => {
                  const next = new Set(ticked);
                  if (event.target.checked) next.add(option.value);
                  else next.delete(option.value);
                  onChange(options.map((o) => o.value).filter((v) => next.has(v)));
                  onCommit?.();
                }}
              />{' '}
              {option.label}
            </label>
          ))}
        </div>
      )}
    </FieldShell>
  );
}

export interface DateListWidgetProps extends FieldWidgetProps {
  /** The picked days, ISO yyyy-MM-dd, in picked order. */
  value: readonly string[];
  onChange: (value: string[]) => void;
  today?: string;
}

/** A date list: a date picker whose each picked day is added as a removable chip, in picked order. */
export function DateListWidget({ id, label, required, labelHidden, help, errors, onSuggestion, commandLabel, value, onChange, onCommit, onInputValidity, today, readOnly }: DateListWidgetProps) {
  const { t, locale } = useI18n();
  const [draft, setDraft] = useState('');
  return (
    <div className="date-list">
      <DateWidget
        id={id}
        label={label}
        required={required}
        labelHidden={labelHidden}
        help={help}
        errors={errors}
        onSuggestion={onSuggestion}
        commandLabel={commandLabel}
        onInputValidity={onInputValidity}
        readOnly={readOnly}
        value={draft}
        today={today}
        onChange={(picked) => {
          if (picked === '') {
            setDraft('');
            return;
          }
          if (!value.includes(picked)) onChange([...value, picked]);
          // The picker empties again for the next day.
          setDraft('');
          onCommit?.();
        }}
      />
      {value.length > 0 && (
        <ul className="chip-list" aria-label={label}>
          {value.map((day) => (
            <li key={day} className="chip">
              {formatDate(day, locale)}{' '}
              {!readOnly && (
                <button type="button" className="button button-small" aria-label={t('lookup.remove', { label: formatDate(day, locale) })} onClick={() => onChange(value.filter((d) => d !== day))}>
                  ×
                </button>
              )}
            </li>
          ))}
        </ul>
      )}
    </div>
  );
}
