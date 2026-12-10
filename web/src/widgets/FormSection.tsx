import type { CSSProperties } from 'react';
import type { FormSectionProps } from './types';

/** A group of fields on a column grid. */
export function FormSection({ title, columns, children }: FormSectionProps) {
  const style = { '--form-columns': String(Math.max(1, columns)) } as CSSProperties;
  if (!title) {
    return (
      <div className="form-section" style={style}>
        <div className="form-grid">{children}</div>
      </div>
    );
  }
  return (
    <fieldset className="form-section" style={style}>
      <legend className="form-section-title">{title}</legend>
      <div className="form-grid">{children}</div>
    </fieldset>
  );
}
