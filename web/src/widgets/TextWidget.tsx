import { useLayoutEffect, useRef } from 'react';
import { FieldShell } from './FieldShell';
import { NO_AUTOFILL } from './noAutofill';
import type { TextWidgetProps } from './types';

export function TextWidget({ id, label, value, onChange, required, readOnly, errors, onSuggestion, commandLabel, onCommit, help, maxLength, labelHidden, wrap }: TextWidgetProps) {
  const dirty = useRef(false);
  const area = useRef<HTMLTextAreaElement>(null);

  // A wrapping single-line text grows with its content (#239, F28): the whole description stays visible
  // in a narrow column, so the lines table keeps beside the Simulation panel.
  useLayoutEffect(() => {
    const element = area.current;
    if (!element) return;
    element.style.height = 'auto';
    element.style.height = `${element.scrollHeight}px`;
  }, [value, wrap]);

  const common = {
    value,
    readOnly,
    maxLength,
    ...NO_AUTOFILL,
    onBlur: () => {
      if (dirty.current) {
        dirty.current = false;
        onCommit?.();
      }
    },
  };
  return (
    <FieldShell id={id} label={label} labelHidden={labelHidden} required={required} help={help} errors={errors} onSuggestion={onSuggestion}
      commandLabel={commandLabel}>
      {(aria) =>
        wrap ? (
          <textarea
            {...aria}
            {...common}
            ref={area}
            className="input input-wrap"
            rows={1}
            onChange={(e) => {
              dirty.current = true;
              // Single-line text: a pasted line break becomes a space.
              onChange(e.target.value.replace(/\r?\n/g, ' '));
            }}
            onKeyDown={(e) => {
              // Enter never adds a line break; the form moves on (F26).
              if (e.key === 'Enter') e.preventDefault();
            }}
          />
        ) : (
          <input
            {...aria}
            {...common}
            className="input"
            type="text"
            onChange={(e) => {
              dirty.current = true;
              onChange(e.target.value);
            }}
          />
        )
      }
    </FieldShell>
  );
}
