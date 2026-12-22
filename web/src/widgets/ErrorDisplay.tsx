import { IconAlertCircle } from '@tabler/icons-react';
import { useContext } from 'react';
import { useI18n } from '../i18n';
import { localizeError, ServerTextContext } from '../i18n/serverText';
import { CommandInfoContext } from './commandInfo';
import type { ErrorDisplayProps } from './types';

/** Typed errors with their code and suggested next step (U7). */
export function ErrorDisplay({ errors, variant = 'summary', id, title, onSuggestion, commandLabel }: ErrorDisplayProps) {
  const { t, locale } = useI18n();
  const info = useContext(CommandInfoContext);
  const catalog = useContext(ServerTextContext);
  if (errors.length === 0) return null;
  const label = (command: string) => (commandLabel ?? info?.label)?.(command) ?? command;
  // The next step's button only for a command this user may run here (explain-palette-et E26); its text is told either way.
  const available = (command: string) => info?.isAvailable(command) ?? true;

  const items = errors.map((error, index) => {
    // In the UI language, from the catalogue by the error's code and args (E18); the server's English otherwise.
    const shown = localizeError(error, catalog, locale, { commandLabel: label });
    return (
      <li key={`${error.code}-${index}`} className="error-item">
        <span className="error-message">{shown.message}</span>{' '}
        <span className="error-code">
          <span className="visually-hidden">{t('error.code')}: </span>
          <code>{error.code}</code>
        </span>
        {error.suggestion && (
          <div className="error-next">
            <span className="error-next-label">{t('error.nextStep')}:</span> <span>{shown.nextStep}</span>{' '}
            {available(error.suggestion.command) && (
              <button
                type="button"
                className="button button-small"
                onClick={() => error.suggestion && onSuggestion?.(error.suggestion)}
              >
                {label(error.suggestion.command)}
              </button>
            )}
          </div>
        )}
      </li>
    );
  });

  if (variant === 'inline') {
    return (
      <ul id={id} className="error-list error-list-inline">
        {items}
      </ul>
    );
  }

  return (
    <div id={id} role="alert" className="error-summary" tabIndex={-1}>
      <h2 className="error-summary-title">
        <IconAlertCircle size={16} stroke={1.75} aria-hidden="true" />
        {title ?? t('error.summaryTitle')}
      </h2>
      <ul className="error-list">{items}</ul>
    </div>
  );
}
