import type { ReactNode } from 'react';
import type { SuggestedCommand, TypedError } from '../contracts/types';
import { ErrorDisplay } from './ErrorDisplay';

export interface FieldShellProps {
  id: string;
  label: string;
  required?: boolean;
  /** As in `FieldWidgetProps`. */
  labelHidden?: boolean | string;
  /** At the end of the label's row, but no part of the label: the currency of an amount whose field needs all the width. */
  unit?: ReactNode;
  help?: string;
  errors?: readonly TypedError[];
  /** A message from the widget itself (e.g. "Enter a number."), shown like an error. */
  localError?: string;
  onSuggestion?: (suggestion: SuggestedCommand) => void;
  commandLabel?: (command: string) => string;
  /** Renders the control; receives the aria attributes to spread on it. */
  children: (aria: FieldAria) => ReactNode;
}

export interface FieldAria {
  id: string;
  /** The whole label, where only a part of it is visible. */
  'aria-label'?: string;
  'aria-invalid': boolean;
  'aria-required': boolean | undefined;
  'aria-describedby': string | undefined;
}

/** The id of a field's label (a control that is no input, e.g. a group of check boxes, is labelled by it). */
export const fieldLabelId = (id: string) => `${id}-label`;

/** Label, control, help and inline errors: the common frame of every field widget. */
export function FieldShell({ id, label, required, labelHidden, unit, help, errors, localError, onSuggestion, commandLabel, children }: FieldShellProps) {
  const errorId = `${id}-error`;
  const helpId = `${id}-help`;
  const hasErrors = (errors?.length ?? 0) > 0 || Boolean(localError);
  const describedBy = [hasErrors ? errorId : null, help ? helpId : null].filter(Boolean).join(' ') || undefined;
  const shown = typeof labelHidden === 'string' && label.endsWith(labelHidden) ? label.slice(0, -labelHidden.length) : label;

  return (
    <div className="field" data-invalid={hasErrors || undefined}>
      <div className={labelHidden === true ? 'visually-hidden' : 'field-label-row'}>
        <label className="field-label" htmlFor={id} id={fieldLabelId(id)}>
          {shown}
        </label>
        {required && (
          <span className="field-required" aria-hidden="true">
            *
          </span>
        )}
        {unit}
      </div>
      {children({ id, ...(shown === label ? {} : { 'aria-label': label }), 'aria-invalid': hasErrors, 'aria-required': required || undefined, 'aria-describedby': describedBy })}
      {help && (
        <div id={helpId} className="field-help">
          {help}
        </div>
      )}
      {hasErrors && (
        <div id={errorId} className="field-errors">
          {localError && <div className="field-error-message">{localError}</div>}
          {errors && errors.length > 0 && (
            <ErrorDisplay errors={errors} variant="inline" onSuggestion={onSuggestion} commandLabel={commandLabel} />
          )}
        </div>
      )}
    </div>
  );
}
