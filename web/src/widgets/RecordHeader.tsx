import { Tag } from './Tag';
import type { RecordHeaderProps } from './types';

/** The top of a record or document. */
export function RecordHeader({ kind, title, number, status, facts, actions }: RecordHeaderProps) {
  return (
    <header className="record-header">
      <div className="record-header-main">
        <div className="record-header-heading">
          {kind && <p className="record-kind">{kind}</p>}
          <div className="record-header-title">
            <h1 tabIndex={-1}>{title}</h1>
            {number && <span className="record-number">{number}</span>}
            {status && <Tag tone={status.tone}>{status.label}</Tag>}
          </div>
        </div>
        {actions && <div className="record-header-actions">{actions}</div>}
      </div>
      {facts && facts.length > 0 && (
        <dl className="record-facts">
          {facts.map((fact) => (
            <div key={fact.label} className="record-fact">
              <dt>{fact.label}</dt>
              <dd>{fact.value}</dd>
            </div>
          ))}
        </dl>
      )}
    </header>
  );
}
