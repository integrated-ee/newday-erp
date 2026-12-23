import { formatDateTime } from '../format/date';
import { useI18n } from '../i18n';
import { ScrollBox } from '../widgets/ScrollBox';
import { WarningTexts } from '../widgets/WarningList';
import { ActorName } from './ActorName';
import { fieldLabel, formatFieldValue } from './recordModel';
import type { HistoryTableProps } from './types';

/**
 * The History tab: every change of a record, oldest first, with the version it made, who, when, which command
 * and what changed (C2); with `onRestore`, every row but the current version offers "Restore this version".
 */
export function HistoryTable({ history, meta, commandLabel, onRestore }: HistoryTableProps) {
  const { t, text, locale } = useI18n();
  const words = { yes: t('widget.yes'), no: t('widget.no') };
  if (history.changes.length === 0) return <p className="empty">{t('history.empty')}</p>;

  // Only what the record shows (ADR 0009 item 10): internal state (a version counter, the record's own
  // id, a posted document's raw state) is left out.
  const shown = new Set(meta.fields.filter((f) => !f.hints?.hidden).map((f) => f.name));
  const isShown = (path: string) => shown.has(path.split(/[.[]/)[0] ?? path);
  // The stored warnings of each change's command (spec command-warnings CW93), in a column only when some change has any.
  const hasWarnings = history.changes.some((c) => (c.warnings ?? []).length > 0);

  /** A changed value as the record shows it (money padded, quantities without trailing zeros, dates in the UI language). */
  const value = (path: string, raw: string | null) => {
    if (raw === null) return '';
    const top = path.split(/[.[]/)[0] ?? path;
    const field = path === top ? meta.fields.find((f) => f.name === top) : undefined;
    return formatFieldValue(field, raw, locale, words) || raw;
  };

  return (
    <ScrollBox>
      <table className="grid history">
        <caption className="visually-hidden">{t('history.caption')}</caption>
        <thead>
          <tr>
            <th scope="col">{t('history.version')}</th>
            <th scope="col">{t('history.when')}</th>
            <th scope="col">{t('history.who')}</th>
            <th scope="col">{t('history.command')}</th>
            <th scope="col">{t('history.changes')}</th>
            <th scope="col">{t('history.reason')}</th>
            {hasWarnings && <th scope="col">{t('history.warnings')}</th>}
            {onRestore && (
              <th scope="col">
                <span className="visually-hidden">{t('history.restore')}</span>
              </th>
            )}
          </tr>
        </thead>
        <tbody>
          {history.changes.map((change) => {
            const created = change.fromVersion === 0;
            const fields = change.fields.filter((f) => isShown(f.field));
            return (
              <tr key={`${change.fromVersion}-${change.toVersion}`}>
                <td className="numeric">{change.toVersion}</td>
                <td className="numeric nowrap">{formatDateTime(change.at, locale)}</td>
                <td>
                  <ActorName actor={change.actor} onBehalfOf={change.onBehalfOf} />
                </td>
                <td>{change.command ? commandLabel(change.command) : t('history.noCommand')}</td>
                <td>
                  {fields.length === 0 && <span className="muted">—</span>}
                  {fields.length > 0 && (
                  <ul className="history-changes">
                    {fields.map((f) => {
                      const label = text(fieldLabel(meta, f.field));
                      const after = value(f.field, f.after);
                      return (
                        <li key={f.field}>
                          {created || f.before === null ? `${label}: ${after}` : `${label}: ${value(f.field, f.before)} → ${after}`}
                        </li>
                      );
                    })}
                  </ul>
                  )}
                </td>
                <td>{change.reason ?? ''}</td>
                {hasWarnings && (
                  <td>
                    <WarningTexts warnings={change.warnings ?? []} commandLabel={commandLabel} />
                  </td>
                )}
                {onRestore && (
                  <td>
                    {/* Restoring the current version would change nothing (slice-1-hardening H17). */}
                    {change.toVersion !== history.version && (
                      <button type="button" className="button button-small" onClick={() => onRestore(change.toVersion)}>
                        {t('history.restore')}
                      </button>
                    )}
                  </td>
                )}
              </tr>
            );
          })}
        </tbody>
      </table>
    </ScrollBox>
  );
}
