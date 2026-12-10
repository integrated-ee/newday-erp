import type { ReactNode } from 'react';
import type { SuggestedCommand, TypedError } from '../contracts/types';
import { ErrorDisplay } from './ErrorDisplay';

export interface FieldShellProps {
  id: string;
  label: string;
  required?: boolean;
  labelHidden?: boolean;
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
  'aria-invalid': boolean;
  'aria-required': boolean | undefined;
  'aria-describedby': string | undefined;
}

/** The id of a field's label (a control that is no input, e.g. a group of check boxes, is labelled by it). */
export const fieldLabelId = (id: string) => `${id}-label`;

/** Label, control, help and inline errors: the common frame of every field widget. */
export function FieldShell({ id, label, required, labelHidden, help, errors, localError, onSuggestion, commandLabel, children }: FieldShellProps) {
  const errorId = `${id}-error`;
  const helpId = `${id}-help`;
  const hasErrors = (errors?.length ?? 0) > 0 || Boolean(localError);
  const describedBy = [hasErrors ? errorId : null, help ? helpId : null].filter(Boolean).join(' ') || undefined;

  return (
    <div className="field" data-invalid={hasErrors || undefined}>
      <div className={labelHidden ? 'visually-hidden' : 'field-label-row'}>
        <label className="field-label" htmlFor={id} id={fieldLabelId(id)}>
          {label}
        </label>
        {required && (
          <span className="field-required" aria-hidden="true">
            *
          </span>
        )}
      </div>
      {children({ id, 'aria-invalid': hasErrors, 'aria-required': required || undefined, 'aria-describedby': describedBy })}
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
